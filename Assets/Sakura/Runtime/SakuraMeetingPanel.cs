using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    internal sealed class SakuraMeetingPanel
    {
        internal const string CardName = "companion-meeting-notes";
        private const string Endpoint = "/api/unity/meetings";
        private readonly SakuraBackend backend;
        private readonly VisualElement card, library;
        private readonly Label status;
        private readonly TextField search, transcript;
        private readonly Toggle computer, microphone;
        private readonly DropdownField device;
        private readonly Button start, stop;
        private readonly Action<bool> recordingChanged;
        private bool pending, changing, active;
        private string viewing;
        private string[] archiveNames = Array.Empty<string>();
        private string lastStatus = "";

        public SakuraMeetingPanel(SakuraBackend backend, VisualElement parent, Action<bool> recordingChanged)
        {
            this.backend = backend;
            this.recordingChanged = recordingChanged;
            card = new VisualElement { name = CardName }; card.AddToClassList("card"); parent.Add(card);
            var title = new Label("Meeting notes"); title.AddToClassList("card-title"); card.Add(title);
            var description = new Label("Ask participants before recording. Notes stay on this PC. Only the transcript is saved. Recording ends when you leave Companion mode or close Sakura.");
            description.AddToClassList("description"); card.Add(description);
            computer = new Toggle("Computer audio") { value = true }; card.Add(computer);
            microphone = new Toggle("Microphone"); card.Add(microphone);
            device = new DropdownField("Microphone device"); device.SetEnabled(false); card.Add(device);
            microphone.RegisterValueChangedCallback(evt => device.SetEnabled(evt.newValue && !active));
            status = new Label("Meeting recording is off."); status.style.whiteSpace = WhiteSpace.Normal; card.Add(status);
            start = new Button(Start) { text = "Start recording" }; card.Add(start);
            stop = new Button(() => Control(new JObject { ["action"] = "stop" })) { text = "Stop recording" };
            stop.SetEnabled(false); card.Add(stop);
            search = new TextField("Search saved meetings") { isDelayed = true }; card.Add(search);
            search.RegisterValueChangedCallback(_ => { viewing = null; archiveNames = Array.Empty<string>(); library?.Clear(); Poll(); });
            library = new VisualElement(); card.Add(library);
            transcript = new TextField("Transcript") { multiline = true, isReadOnly = true, verticalScrollerVisibility = ScrollerVisibility.Auto };
            transcript.Q(className: "unity-text-field__input").style.whiteSpace = WhiteSpace.Normal;
            transcript.style.minHeight = 130; transcript.style.maxHeight = 290; card.Add(transcript);
            card.Add(new Button(() => GUIUtility.systemCopyBuffer = transcript.value ?? "") { text = "Copy visible notes" });
            backend.Api("/api/screen-audio/sources", null, (json, error) =>
            {
                if (error != null || card.panel == null) return;
                try
                {
                    device.choices = (JObject.Parse(json)["sources"] as JArray ?? new JArray()).OfType<JObject>()
                        .Where(item => (string)item["kind"] == "input").Select(item => (string)item["id"]).ToList();
                    if (device.choices.Count > 0) device.index = 0;
                }
                catch (Newtonsoft.Json.JsonException) { }
            });
            card.schedule.Execute(Poll).Every(2000);
        }

        private void Start()
        {
            if (changing || active) return;
            if (!computer.value && !microphone.value) { status.text = "Choose at least one audio source."; return; }
            SetChanging(true);
            viewing = null;
            status.text = "Preparing local transcription…";
            var request = new JObject { ["action"] = "start", ["system"] = computer.value,
                ["microphone"] = microphone.value, ["device"] = device.value ?? "" };
            Control(request);
        }

        private void Control(JObject request)
        {
            SetChanging(true);
            backend.Api(Endpoint, request.ToString(Newtonsoft.Json.Formatting.None), (json, error) =>
            {
                SetChanging(false);
                if (error != null) { lastStatus = status.text = error; return; }
                ShowStatus(json);
                Poll();
            });
        }

        private void SetChanging(bool value)
        {
            changing = value;
            start.SetEnabled(!value && !active); stop.SetEnabled(!value && active);
            computer.SetEnabled(!value && !active); microphone.SetEnabled(!value && !active);
            device.SetEnabled(!value && !active && microphone.value);
        }

        private void Poll()
        {
            if (pending || changing || card.panel == null || backend.Mode != "Companion") return;
            pending = true;
            backend.Api(Endpoint + "?q=" + Uri.EscapeDataString(search.value ?? ""), null, (json, error) =>
            {
                pending = false;
                if (card.panel == null || changing) return;
                if (error != null) { status.text = error; return; }
                ShowStatus(json);
            });
        }

        private void ShowStatus(string json)
        {
            try
            {
                var data = JObject.Parse(json);
                string state = (string)data["state"];
                active = state == "recording" || state == "finishing";
                recordingChanged(active && backend.Mode == "Companion");
                SetChanging(false);
                stop.SetEnabled(state == "recording");
                string warning = (string)data["warning"] ?? "";
                status.text = state == "recording" ? "Recording · transcript saved locally as speech is recognised."
                    : state == "finishing" ? "Finishing transcription…" : "Meeting recording is off.";
                if (lastStatus.Length > 0 && !active) status.text += " " + lastStatus;
                if (warning.Length > 0) status.text += " " + warning;
                if (active) lastStatus = "";
                if (viewing == null) transcript.SetValueWithoutNotify(Lines(data["lines"]));
                if (!(data["files"] is JArray files)) return;
                string[] names = files.Values<string>().ToArray();
                if (archiveNames.SequenceEqual(names)) return;
                archiveNames = names;
                library.Clear();
                foreach (string name in names)
                    library.Add(new Button(() => Read(name)) { text = name });
            }
            catch (Newtonsoft.Json.JsonException) { status.text = "Could not read the meeting status."; }
        }

        private void Read(string name)
        {
            viewing = name;
            backend.Api(Endpoint + "/" + Uri.EscapeDataString(name), null, (json, error) =>
            {
                if (viewing != name) return;
                if (error != null) { transcript.SetValueWithoutNotify(error); return; }
                try
                {
                    var data = JObject.Parse(json);
                    string actions = Lines(data["action_candidates"]);
                    transcript.SetValueWithoutNotify((actions.Length == 0 ? "" : "Possible action items\n" + actions + "\n\n")
                        + Lines(data["lines"]));
                }
                catch (Newtonsoft.Json.JsonException) { transcript.SetValueWithoutNotify("Could not read the saved transcript."); }
            });
        }

        private static string Lines(JToken data) => data is JArray lines ? string.Join("\n", lines.Values<string>()) : "";
    }
}
