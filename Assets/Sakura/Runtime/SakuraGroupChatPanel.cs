using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    internal sealed class SakuraGroupChatPanel
    {
        private const int HistoryLimit = 48;
        private const int ContextLimit = 12;
        private readonly SakuraBackend backend;
        private readonly VisualElement card = new();
        private readonly VisualElement cast = new();
        private readonly ScrollView conversation = new();
        private readonly Label status = new() { enableRichText = false };
        private readonly TextField composer = new() { maxLength = 1200 };
        private readonly Button send;
        private readonly Button clear;
        private readonly List<JObject> history = new();
        private readonly List<string> available = new();
        private readonly HashSet<string> selected = new(StringComparer.Ordinal) { "sakura", "nagi" };
        private bool waiting;

        internal SakuraGroupChatPanel(SakuraBackend backend)
        {
            this.backend = backend;
            card.AddToClassList("card");
            var heading = new Label("Group chat");
            heading.AddToClassList("card-title");
            card.Add(heading);
            card.Add(new Label("Choose two to four companions. Each takes a turn responding to your message.")
                { style = { whiteSpace = WhiteSpace.Normal } });
            card.Add(cast);
            card.Add(new Button(LoadCast) { text = "Refresh cast" });

            conversation.AddToClassList("panel-scroll");
            conversation.style.maxHeight = 300;
            conversation.style.minHeight = 120;
            card.Add(conversation);
            status.style.whiteSpace = WhiteSpace.Normal;
            card.Add(status);
            composer.label = "Message";
            composer.RegisterCallback<KeyDownEvent>(input =>
            {
                if (input.keyCode != KeyCode.Return && input.keyCode != KeyCode.KeypadEnter) return;
                input.StopPropagation();
                Send();
            }, TrickleDown.TrickleDown);
            card.Add(composer);
            send = new Button(Send) { text = "Send to group" };
            card.Add(send);
            clear = new Button(() =>
            {
                history.Clear();
                conversation.Clear();
                status.text = "Started a new conversation.";
                UpdateControls();
            }) { text = "New conversation" };
            card.Add(clear);
            UpdateControls();
        }

        internal void Attach(VisualElement parent)
        {
            parent.Add(card);
            if (!waiting) LoadCast();
        }

        private void LoadCast()
        {
            status.text = "Loading companions…";
            backend.Api("/api/companion/group", null, (json, error) =>
            {
                if (error != null)
                {
                    status.text = error;
                    return;
                }
                try
                {
                    if (JObject.Parse(json)["items"] is not JArray items)
                        throw new JsonException("Missing companion list.");
                    cast.Clear();
                    available.Clear();
                    foreach (var item in items)
                    {
                        string id = (string)item["id"];
                        string name = (string)item["name"];
                        available.Add(id);
                        var choice = new Toggle(name) { value = selected.Contains(id) };
                        choice.RegisterValueChangedCallback(change =>
                        {
                            if (change.newValue) selected.Add(id);
                            else selected.Remove(id);
                            UpdateControls();
                        });
                        cast.Add(choice);
                    }
                    status.text = "Import more companions from Persona cards in Settings.";
                }
                catch (JsonException)
                {
                    status.text = "Sakura could not read the companion list.";
                }
                UpdateControls();
            });
        }

        private void UpdateControls()
        {
            int count = available.Count(selected.Contains);
            send.SetEnabled(!waiting && count >= 2 && count <= 4);
            clear.SetEnabled(!waiting && history.Count != 0);
            composer.SetEnabled(!waiting);
            cast.SetEnabled(!waiting);
            if (!waiting && count > 4) status.text = "Choose up to four companions.";
        }

        private void Send()
        {
            if (!send.enabledSelf) return;
            string message = composer.value?.Trim() ?? "";
            if (message.Length == 0)
            {
                status.text = "Type a message for the group.";
                return;
            }
            var request = new JObject
            {
                ["participants"] = new JArray(available.Where(selected.Contains)),
                ["text"] = message,
                ["history"] = new JArray(history.Skip(Math.Max(0, history.Count - ContextLimit)))
            };
            status.text = "The group is replying…";
            waiting = true;
            UpdateControls();
            backend.Api("/api/companion/group/turn", request.ToString(Formatting.None), (json, error) =>
            {
                waiting = false;
                if (error != null)
                {
                    status.text = error;
                    UpdateControls();
                    return;
                }
                try
                {
                    if (JObject.Parse(json)["replies"] is not JArray replies)
                        throw new JsonException("Missing replies.");
                    Append("user", "You", message);
                    foreach (var reply in replies)
                        Append((string)reply["id"], (string)reply["name"], (string)reply["text"]);
                    composer.value = "";
                    status.text = "";
                    conversation.schedule.Execute(() => conversation.verticalScroller.value =
                        conversation.verticalScroller.highValue);
                }
                catch (JsonException)
                {
                    status.text = "Sakura could not read the group reply.";
                }
                UpdateControls();
            });
        }

        private void Append(string id, string name, string text)
        {
            history.Add(new JObject { ["id"] = id, ["text"] = text });
            var line = new Label(name + "\n" + text) { enableRichText = false };
            line.style.whiteSpace = WhiteSpace.Normal;
            line.style.marginBottom = 8;
            line.selection.isSelectable = true;
            conversation.Add(line);
            if (history.Count <= HistoryLimit) return;
            history.RemoveAt(0);
            conversation.contentContainer.RemoveAt(0);
        }
    }
}
