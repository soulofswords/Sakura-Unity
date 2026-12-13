using System;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    /// <summary>Frame-by-frame translation of the window you pick. Nothing is saved.</summary>
    internal sealed class SakuraReaderPanel
    {
        internal const string CardName = "companion-reader";
        private const string WindowsEndpoint = "/api/reader/windows";
        private const string TargetEndpoint = "/api/reader/target";
        private const string StartEndpoint = "/api/reader/live/start";
        private const string StatusEndpoint = "/api/reader/live/status";
        private const string StopEndpoint = "/api/reader/live/stop";

        private readonly SakuraBackend backend;
        private readonly Label status;
        private readonly ScrollView lines, windows;
        private readonly Button pick, start, ai;
        private IVisualElementScheduledItem poll;
        private bool live, targetPicked, startAfterPick, polling, starting, closed;

        public SakuraReaderPanel(SakuraBackend backend, VisualElement parent, Action openAiSettings = null)
        {
            this.backend = backend;
            var card = new VisualElement { name = CardName };
            card.AddToClassList("card");
            parent.Add(card);

            var title = new Label("Manga translation");
            title.AddToClassList("card-title");
            card.Add(title);

            var description = new Label(
                "Pick the window your manga is in and start. Sakura reads it frame by frame and writes " +
                "the English on top of the page as you scroll. Only that window is read, never your whole " +
                "desktop, and nothing is saved.");
            description.AddToClassList("description");
            card.Add(description);

            pick = new Button(ShowWindows) { text = "Choose reader window" };
            card.Add(pick);

            windows = new ScrollView();
            windows.style.maxHeight = 220;
            windows.style.display = DisplayStyle.None;
            card.Add(windows);

            start = new Button(StartLive) { text = "Start live translation" };
            start.SetEnabled(false);
            card.Add(start);
            card.Add(new Button(StopReader) { text = "Stop" });

            status = new Label("No reader window picked.");
            status.style.whiteSpace = WhiteSpace.Normal;
            card.Add(status);
            if (openAiSettings != null)
            {
                ai = new Button(openAiSettings) { text = "Open AI settings" };
                ai.style.display = DisplayStyle.None;
                card.Add(ai);
            }

            lines = new ScrollView();
            card.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                closed = true;
                if (live || starting) StopReader();
            });
            lines.AddToClassList("panel-scroll");
            lines.style.maxHeight = 280;
            card.Add(lines);
        }

        internal void ChooseAndStart()
        {
            startAfterPick = true;
            ShowWindows();
        }

        /// <summary>The open windows, the way a share picker lists them.</summary>
        private void ShowWindows()
        {
            windows.Clear();
            windows.style.display = DisplayStyle.Flex;
            status.text = "Looking for windows…";
            backend.Api(WindowsEndpoint, new JObject().ToString(), (json, error) =>
            {
                if (closed) return;
                if (!string.IsNullOrEmpty(error))
                {
                    status.text = "Could not list windows: " + error;
                    return;
                }
                var reply = Parse(json);
                var rows = reply["windows"] as JArray;
                windows.Clear();
                if (rows == null || rows.Count == 0)
                {
                    status.text = "No open windows to read. Open your manga and try again.";
                    return;
                }
                foreach (var row in rows)
                {
                    string name = row["title"]?.ToString() ?? "Window";
                    var handle = row["handle"]?.Value<long>() ?? 0;
                    string size = (row["width"]?.ToString() ?? "0") + "×" + (row["height"]?.ToString() ?? "0");
                    var label = name.Length > 30 ? name.Substring(0, 30) + "…" : name;
                    var button = new Button(() => Choose(handle, name)) { text = label + "   " + size };
                    button.style.unityTextAlign = TextAnchor.MiddleLeft;
                    button.style.flexShrink = 0;
                    windows.Add(button);
                }
                status.text = rows.Count + " windows open. Pick the one your manga is in.";
            });
        }

        private void Choose(long handle, string title)
        {
            windows.Clear();
            windows.style.display = DisplayStyle.None;
            status.text = "Reading \"" + title + "\"…";
            backend.Api(TargetEndpoint, new JObject { ["handle"] = handle }.ToString(), (json, error) =>
            {
                if (closed) return;
                if (!string.IsNullOrEmpty(error))
                {
                    startAfterPick = false;
                    status.text = "Could not pick that window: " + error;
                    return;
                }
                var reply = Parse(json);
                var problem = reply["error"]?.ToString();
                if (!string.IsNullOrEmpty(problem))
                {
                    startAfterPick = false;
                    status.text = problem;
                    return;
                }
                targetPicked = true;
                start.SetEnabled(true);
                status.text = "Reading \"" + title + "\".";
                if (startAfterPick) { startAfterPick = false; StartLive(); }
            });
        }

        /// <summary>One press: choose the window if none is chosen, then go live.</summary>
        private void StartLive()
        {
            if (live || starting || closed) return;
            if (!targetPicked) { startAfterPick = true; ShowWindows(); return; }
            starting = true;
            status.text = "Checking the vision model…";
            if (ai != null) ai.style.display = DisplayStyle.None;
            backend.Api("/api/unity/start-services", "{}", (_, serviceError) =>
            {
                if (!starting || closed) return;
                if (serviceError != null)
                {
                    starting = false;
                    status.text = serviceError;
                    return;
                }
                backend.Api(StartEndpoint, new JObject().ToString(), OnStarted);
            });
        }

        private void OnStarted(string json, string error)
        {
            if (!starting)
            {
                backend.Api(StopEndpoint, new JObject().ToString(), null);
                return;
            }
            starting = false;
            var problem = error ?? Parse(json)["error"]?.ToString();
            if (!string.IsNullOrEmpty(problem))
            {
                status.text = problem;
                if (ai != null) ai.style.display = DisplayStyle.Flex;
                return;
            }
            live = true;
            start.text = "Live";
            status.text = "Live. Scroll or turn the page to refresh the English overlay.";
            if (poll == null) poll = status.schedule.Execute(PollStatus).Every(700);
            poll.Resume();
        }

        private void PollStatus()
        {
            if (!live || polling) return;
            polling = true;
            backend.Api(StatusEndpoint, new JObject().ToString(), (json, error) =>
            {
                polling = false;
                if (!string.IsNullOrEmpty(error)) return;
                var reply = Parse(json);
                if (!(reply["running"]?.Value<bool>() ?? false))
                {
                    live = false;
                    start.text = "Start live translation";
                    if (poll != null) poll.Pause();
                    string stopped = reply["error"]?.ToString();
                    status.text = string.IsNullOrEmpty(stopped) ? "Live stopped. Nothing is kept." : stopped;
                    lines.Clear();
                    return;
                }
                int count = reply["lines"]?.Value<int>() ?? 0;
                int frames = reply["updates"]?.Value<int>() ?? 0;
                string title = reply["title"]?.ToString() ?? "";
                string note = reply["error"]?.ToString();
                if (string.IsNullOrEmpty(note)) note = reply["note"]?.ToString() ?? "";
                status.text = count + " lines on screen · " + frames + (frames == 1 ? " frame read" : " frames read") +
                              (note.Length == 0 ? "" : "\n" + note);
                var preview = reply["preview"] as JArray;
                lines.Clear();
                if (preview != null)
                {
                    foreach (var item in preview)
                    {
                        string translated = item?.ToString() ?? "";
                        if (translated.Length == 0) continue;
                        var label = new Label(translated);
                        label.style.whiteSpace = WhiteSpace.Normal;
                        lines.Add(label);
                    }
                }
            });
        }

        private void StopReader()
        {
            startAfterPick = false;
            starting = false;
            targetPicked = false;
            live = false;
            start.text = "Start live translation";
            start.SetEnabled(false);
            if (poll != null) poll.Pause();
            windows.Clear();
            windows.style.display = DisplayStyle.None;
            lines.Clear();
            status.text = "Stopped. Nothing is kept.";
            backend.Api(StopEndpoint, new JObject().ToString(), null);
        }

        private static JObject Parse(string json)
        {
            try { return JObject.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json); }
            catch (Exception) { return new JObject(); }
        }
    }
}