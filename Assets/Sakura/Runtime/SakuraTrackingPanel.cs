using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed class SakuraTrackingPanel
    {
        public SakuraTrackingPanel(SakuraTracking tracking, VisualElement parent, bool phoneOnly = false)
        {
            var owner = new VisualElement(); parent.Add(owner);
            var status = new Label(tracking.Status); status.AddToClassList("description"); status.AddToClassList("tracking-status");
            DropdownField source = null;
            Toggle hands = null;
            string[] sources = { "Off", "Mouse cursor", "Sakura Mobile", "NVIDIA Broadcast Tracker", "Sakura native RTX tracker", "VBridger / VMC", "Webcam" };
            var phone = new Foldout { text = "Connect Sakura Mobile", value = phoneOnly };
            if (!phoneOnly)
            {
                var card = Card("Tracking", owner);
                card.name = "tracking-camera-card";
                var cameras = WebCamTexture.devices.Select(device => device.name).ToList(); cameras.Add("Sakura Mobile");
                var camera = new DropdownField("Camera", cameras, tracking.Source == SakuraTracking.InputSource.Phone ? cameras.Count - 1 : Math.Max(0, cameras.IndexOf(tracking.SelectedCamera))); card.Add(camera);
                camera.RegisterValueChangedCallback(_ =>
                {
                    if (camera.value == "Sakura Mobile") tracking.SetSource(SakuraTracking.InputSource.Phone);
                    else if (tracking.Source != SakuraTracking.InputSource.NvidiaAR && tracking.Source != SakuraTracking.InputSource.Webcam)
                        tracking.SetSource(SakuraTracking.InputSource.Webcam);
                });
                var actions = new VisualElement(); actions.AddToClassList("row"); actions.AddToClassList("tracking-actions"); card.Add(actions);
                AddButton("Start tracking", () => tracking.StartSelectedTracking(camera.value), actions).AddToClassList("tracking-start");
                AddButton("Stop tracking", tracking.StopTracking, actions);
                card.Add(status);

                var options = Card("Tracking options", owner);
                options.name = "tracking-options-card";
                Toggle("Track mouth", tracking.Mouth, enabled => tracking.Mouth = enabled, options);
                Toggle("Shoulders & body movement", tracking.Pose, enabled => tracking.Pose = enabled, options);
                hands = Toggle("Hand tracking · arms and fingers", tracking.Hands, tracking.SetHandsTracking, options);
                var advanced = new Foldout { text = "Advanced tracking", value = false }; options.Add(advanced);
                advanced.AddToClassList("tracking-advanced");
                AddButton("Calibrate neutral face", tracking.Calibrate, advanced);
                Description("Face and shoulder tracking stay active when hands are switched off.", advanced);
                source = new DropdownField("Face tracking source", sources.ToList(), (int)tracking.Source); advanced.Add(source);
                source.RegisterValueChangedCallback(_ => tracking.SetSource((SakuraTracking.InputSource)source.index));
                var smoothing = new SakuraSlider("Movement smoothing", .01f, .25f) { value = tracking.Smoothing, showInputField = true };
                smoothing.RegisterValueChangedCallback(change => tracking.Smoothing = change.newValue); advanced.Add(smoothing);
                Description("Webcam uses local CPU MediaPipe. Native RTX requires the installed NVIDIA AR SDK. NVIDIA Broadcast Tracker uses the configured ExpressionApp engine. VBridger receives local VMC data on UDP 39539.", advanced);
            }
            var phoneCard = Card("Phone connection", owner);
            phoneCard.name = "tracking-phone-card";
            if (!phoneOnly)
                AddButton("Connect to Phone", () => { tracking.PhoneLink(); phone.value = true; }, phoneCard);
            phoneCard.Add(phone);
            var info = new Label(tracking.PhoneInfo) { enableRichText = false }; info.AddToClassList("description"); phone.Add(info);
            var phoneActions = new VisualElement(); phoneActions.AddToClassList("row"); phone.Add(phoneActions);
            AddButton("Enable phone connection", () => tracking.PhoneLink("{\"enabled\":true}"), phoneActions);
            AddButton("Existing devices", () => tracking.PhoneLink(), phoneActions);
            AddButton("New device", () => tracking.PhoneLink("{\"new\":true}"), phoneActions);
            AddButton("Turn off phone connection", () => tracking.PhoneLink("{\"enabled\":false}"), phone);
            AddButton("Stop phone desktop control", () => tracking.PhoneLink("{\"stop_desktop\":true}"), phone);
            bool forgetArmed = false;
            var forgetAll = new Button();
            forgetAll.text = "Forget all phones & turn off";
            forgetAll.clicked += () =>
            {
                if (!forgetArmed) { forgetArmed = true; forgetAll.text = "Click again to forget every phone"; return; }
                forgetArmed = false; forgetAll.text = "Forget all phones & turn off";
                tracking.PhoneLink("{\"forget_all\":true}");
            };
            phone.Add(forgetAll);
            var permissions = new Foldout { text = "Phone permissions", value = false }; phone.Add(permissions);
            var permissionStatus = new Label(); permissionStatus.AddToClassList("description");
            var system = new Toggle("Allow paired phones to use PC system tools");
            var clipboard = new Toggle("Allow paired phones to read and write the PC clipboard");
            permissions.Add(system); permissions.Add(clipboard); permissions.Add(permissionStatus);
            bool reading = false;
            void LoadPermissions()
            {
                if (reading) return;
                reading = true;
                system.SetEnabled(false); clipboard.SetEnabled(false);
                tracking.PhonePermissions(null, (json, error) =>
                {
                    reading = false;
                    permissionStatus.text = error ?? "";
                    if (error != null) return;
                    try
                    {
                        var settings = JObject.Parse(json);
                        system.SetValueWithoutNotify(settings.Value<bool>("phone_system_access_enabled"));
                        clipboard.SetValueWithoutNotify(settings.Value<bool>("phone_clipboard_enabled"));
                        system.SetEnabled(true); clipboard.SetEnabled(true);
                    }
                    catch (Newtonsoft.Json.JsonException) { permissionStatus.text = "Could not read phone permissions."; }
                });
            }
            void BindPermission(Toggle toggle, string key)
            {
                toggle.SetEnabled(false);
                toggle.RegisterValueChangedCallback(evt =>
                {
                    bool previous = evt.previousValue;
                    toggle.SetEnabled(false);
                    tracking.PhonePermissions(new JObject { [key] = evt.newValue }.ToString(), (_, error) =>
                    {
                        permissionStatus.text = error ?? "Permission saved.";
                        if (error != null) toggle.SetValueWithoutNotify(previous);
                        toggle.SetEnabled(true);
                    });
                });
            }
            BindPermission(system, "phone_system_access_enabled");
            BindPermission(clipboard, "phone_clipboard_enabled");
            AddButton("Refresh permissions", LoadPermissions, permissions);
            permissions.RegisterValueChangedCallback(evt => { if (evt.target == permissions && evt.newValue) LoadPermissions(); });
            Description("On Sakura Mobile, choose Connect to Windows or Mac. Put both devices on the same network, then enter this desktop address, its certificate fingerprint and the pairing code. To send a character, request it from the phone and select it in Sakura desktop.", phone);
            var remembered = new VisualElement(); phone.Add(remembered);
            JArray displayedDevices = null;
            void Refresh()
            {
                status.text = tracking.Status; info.text = tracking.PhoneInfo;
                source?.SetValueWithoutNotify(sources[(int)tracking.Source]);
                hands?.SetValueWithoutNotify(tracking.Hands);
                if (ReferenceEquals(displayedDevices, tracking.PhoneDevices)) return;
                displayedDevices = tracking.PhoneDevices;
                remembered.Clear();
                foreach (var device in displayedDevices.OfType<JObject>())
                {
                    string id = (string)device["id"];
                    if (string.IsNullOrEmpty(id)) continue;
                    var row = new VisualElement(); row.AddToClassList("row"); remembered.Add(row);
                    row.Add(new Label(((string)device["name"] ?? "Mobile device") + (device.Value<bool>("connected") ? " · Connected" : device.Value<bool>("pairable") ? " · Remembered" : " · Choose New device")) { enableRichText = false });
                    AddButton("Forget", () => tracking.PhoneLink(new JObject { ["forget"] = id }.ToString()), row);
                }
            }
            tracking.Changed += Refresh;
            owner.RegisterCallback<DetachFromPanelEvent>(_ => tracking.Changed -= Refresh);
            Refresh();
        }
        private static VisualElement Card(string title, VisualElement parent)
        {
            var card = new VisualElement(); card.AddToClassList("card"); parent.Add(card);
            var label = new Label(title); label.AddToClassList("card-title"); card.Add(label); return card;
        }
        private static void Description(string text, VisualElement parent) { var label = new Label(text); label.AddToClassList("description"); parent.Add(label); }
        private static Button AddButton(string text, Action action, VisualElement parent)
        {
            var button = new Button(action) { text = text };
            parent.Add(button);
            return button;
        }
        private static Toggle Toggle(string title, bool initial, Action<bool> action, VisualElement parent)
        {
            var toggle = new Toggle(title) { value = initial }; toggle.AddToClassList("tracking-option"); toggle.RegisterValueChangedCallback(change => action(change.newValue)); parent.Add(toggle);
            return toggle;
        }
    }
}
