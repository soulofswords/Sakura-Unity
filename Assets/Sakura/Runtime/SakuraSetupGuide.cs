using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed class SakuraSetupGuide
    {
        public sealed class GuideStep
        {
            public string Title { get; }
            public string Description { get; }
            public string Panel { get; }
            public string SettingsTab { get; }

            public GuideStep(string key, string title, string description, string panel = null, string settingsTab = "General")
            {
                Title = SakuraLocalization.L("guide." + key + ".title", title);
                Description = SakuraLocalization.L("guide." + key + ".description", description);
                Panel = panel;
                SettingsTab = settingsTab;
            }
        }

        [Serializable]
        private sealed class Progress
        {
            public int step;
            public bool done, seen;
        }

        private readonly SakuraStudio studio;
        private readonly VisualElement root, card, ring;
        private readonly Label progressLabel, title, description;
        private readonly Button skip, back, next;
        private readonly IVisualElementScheduledItem monitor;
        private IReadOnlyList<GuideStep> steps;
        private Progress progress;
        private VisualElement target;
        private string mode;
        private bool disposed;

        public bool IsOpen => card.style.display == DisplayStyle.Flex;
        public int CurrentStep => progress?.step ?? 0;
        public string Mode => mode;

        public static string PreferenceKey(string mode) => "sakura-setup-guide-v1-" + mode.ToLowerInvariant();

        public static IReadOnlyList<GuideStep> StepsFor(string mode)
        {
            if (mode != "Companion" && mode != "VTuber") return Array.Empty<GuideStep>();
            var character = new GuideStep("character", "Choose a character", "Select a character in Models. Use Upload VRM, Upload PMX, or Upload Live2D to add your own. Choose Cloud import to browse published characters.", "Character");
            if (mode == "Companion") return new[]
            {
                new GuideStep("companion", "Set up Sakura Companion", "Choose a character, connect an AI provider, and try your first chat. You can reopen this guide from Help."),
                character,
                new GuideStep("ai", "Connect your AI", "For Local AI, select Find installed local models and choose one, or download a model. For cloud AI, choose your provider and paste its API key. Select Save settings, then Test saved AI connection.", "Settings", "AI & LLM"),
                new GuideStep("voice", "Try a voice", "Choose a voice and select Preview voice. Turn on the microphone when you want to talk. You can also type in chat.", "Voice & speech"),
                new GuideStep("chat", "Say hello", "Select Finish, then type Hello in Chat with Sakura and press Enter. In the small window, use the Chat button to open the conversation.")
            };
            return new[]
            {
                new GuideStep("vtuber", "Set up Sakura VTuber", "Load a character, set up tracking, and record a short test before streaming. You can reopen this guide from Help."),
                character,
                new GuideStep("tracking", "Set up camera tracking", "Choose your camera in Camera & tracking, then select Start tracking. Look straight ahead and select Calibrate. Enable hand tracking if you want it.", "Camera"),
                new GuideStep("output", "Test before streaming", "Under Output health, select Record 5-second local test. Open the captures folder to check the recording. For OBS, choose Spout 2 or Virtual Camera and add the matching source in OBS.", "Streaming & output")
            };
        }

        public static SakuraSetupGuide Attach(SakuraStudio studio, VisualElement root)
        {
            if (studio == null || root == null) throw new ArgumentNullException(studio == null ? nameof(studio) : nameof(root));
            if (root.Q("sakura-setup-guide")?.userData is SakuraSetupGuide existing) return existing;
            return new SakuraSetupGuide(studio, root);
        }

        private SakuraSetupGuide(SakuraStudio studio, VisualElement root)
        {
            this.studio = studio; this.root = root;
            ring = new VisualElement { name = "sakura-setup-focus", pickingMode = PickingMode.Ignore };
            ring.style.position = Position.Absolute; ring.style.display = DisplayStyle.None;
            ring.AddToClassList("setup-highlight"); root.Add(ring);
            card = new VisualElement { name = "sakura-setup-guide", userData = this, focusable = true };
            card.AddToClassList("setup-guide"); card.style.display = DisplayStyle.None; root.Add(card);
            var scroll = new ScrollView(); scroll.style.minHeight = 0; scroll.style.flexShrink = 1; card.Add(scroll);
            var body = scroll.contentContainer;
            progressLabel = Text(body, "setup-progress"); progressLabel.name = "setup-progress";
            title = Text(body, "setup-heading"); title.name = "sakura-setup-title";
            description = Text(body, "setup-description");
            var actions = Row(body); actions.style.justifyContent = Justify.SpaceBetween;
            skip = Button(Finish, actions, "setup-skip");
            back = Button(() => Go(CurrentStep - 1), actions, "setup-back");
            next = Button(() => { if (CurrentStep == steps.Count - 1) Finish(); else Go(CurrentStep + 1); }, actions, "setup-next");
            next.AddToClassList("setup-primary");
            card.RegisterCallback<KeyDownEvent>(evt => { if (evt.keyCode == KeyCode.Escape) { Finish(); evt.StopPropagation(); } });
            studio.PanelsHidden += Close;
            SakuraLocalization.LanguageChanged += RefreshLanguage;
            card.RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
            monitor = card.schedule.Execute(Tick).Every(100);
            Tick();
        }

        public void Open()
        {
            if (disposed || studio.CurrentMode == "Agent") return;
            SetMode(studio.CurrentMode);
            progress = new Progress { seen = true };
            Save(); Present();
        }

        public void Close()
        {
            card.style.display = DisplayStyle.None; ring.style.display = DisplayStyle.None; target = null;
        }

        public void Finish()
        {
            if (progress != null && steps.Count > 0) { progress.done = true; progress.seen = true; Save(); }
            Close();
        }

        private void SetMode(string value)
        {
            mode = value; steps = StepsFor(value); progress = new Progress();
            if (steps.Count == 0) return;
            try { progress = JsonUtility.FromJson<Progress>(PlayerPrefs.GetString(PreferenceKey(mode), "{}")) ?? new Progress(); }
            catch (ArgumentException) { progress = new Progress(); }
            progress.step = Mathf.Clamp(progress.step, 0, steps.Count - 1);
        }

        private void Save()
        {
            PlayerPrefs.SetString(PreferenceKey(mode), JsonUtility.ToJson(progress)); PlayerPrefs.Save();
        }

        private void Tick()
        {
            if (disposed) return;
            if (mode != studio.CurrentMode)
            {
                Close(); SetMode(studio.CurrentMode);
                if (steps.Count > 0 && !progress.seen && !progress.done) { progress.seen = true; Save(); Present(); }
            }
            if (!IsOpen) return;
            Layout();
        }

        private void Go(int index)
        {
            if (index < 0 || index >= steps.Count) return;
            progress.step = index; Save(); Present(); ShowStep();
        }

        private void Present()
        {
            target = null; ring.style.display = DisplayStyle.None;
            UpdateCopy();
            card.style.display = DisplayStyle.Flex;
            card.BringToFront(); next.Focus(); Layout();
        }

        private void RefreshLanguage(string _)
        {
            if (mode == null) return;
            steps = StepsFor(mode);
            if (IsOpen) UpdateCopy();
        }

        private void UpdateCopy()
        {
            var step = steps[CurrentStep];
            title.text = step.Title; description.text = step.Description;
            progressLabel.text = string.Format(SakuraLocalization.L("guide.progress", "Setup guide · {0} of {1}"), CurrentStep + 1, steps.Count);
            skip.text = SakuraLocalization.L("guide.skip", "Skip for now");
            back.text = SakuraLocalization.L("guide.back", "Back");
            back.SetEnabled(CurrentStep > 0);
            next.text = CurrentStep == steps.Count - 1 ? SakuraLocalization.L("guide.finish", "Finish") : SakuraLocalization.L("guide.next", "Next");
        }

        private void ShowStep()
        {
            if (!IsOpen || studio.CurrentMode != mode) return;
            var step = steps[CurrentStep];
            if (step.Panel == null) return;
            if (studio.ControlsHidden) studio.ToggleChrome();
            studio.OpenGuidePanel(step.Panel, step.SettingsTab);
            target = studio.GuideDockButton(step.Panel);
            if (target != null) target.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(target);
            card.BringToFront(); Layout();
        }

        private void Layout()
        {
            float width = root.layout.width, height = root.layout.height;
            if (width < 1 || height < 1) return;
            card.style.maxHeight = Mathf.Max(140, height - 28);
            float cardWidth = Mathf.Min(384, Mathf.Max(1, width - 28)), cardHeight = card.layout.height;
            card.style.width = cardWidth;
            if (float.IsNaN(cardHeight) || cardHeight < 1) cardHeight = 380;
            float left = (width - cardWidth) / 2, top = (height - cardHeight) / 2;
            if (target != null && target.panel != null && target.resolvedStyle.display != DisplayStyle.None)
            {
                Rect bounds = target.worldBound;
                Vector2 position = root.WorldToLocal(bounds.position);
                ring.style.left = position.x - 5; ring.style.top = position.y - 5;
                ring.style.width = bounds.width + 10; ring.style.height = bounds.height + 10;
                ring.style.display = DisplayStyle.Flex;
                if (position.x + bounds.width + 20 + cardWidth <= width - 14) { left = position.x + bounds.width + 20; top = position.y; }
                else if (position.x - 20 - cardWidth >= 14) { left = position.x - 20 - cardWidth; top = position.y; }
                else top = position.y < height / 2 ? height - cardHeight - 14 : 14;
            }
            else ring.style.display = DisplayStyle.None;
            card.style.left = Mathf.Clamp(left, 14, Mathf.Max(14, width - cardWidth - 14));
            card.style.top = Mathf.Clamp(top, 14, Mathf.Max(14, height - cardHeight - 14));
        }

        private void Dispose()
        {
            if (disposed) return;
            disposed = true; studio.PanelsHidden -= Close; SakuraLocalization.LanguageChanged -= RefreshLanguage;
            monitor?.Pause(); ring.RemoveFromHierarchy();
        }

        private static Label Text(VisualElement parent, string className)
        {
            var label = new Label(); label.AddToClassList(className); parent.Add(label); return label;
        }

        private static VisualElement Row(VisualElement parent)
        {
            var row = new VisualElement(); row.style.flexDirection = FlexDirection.Row; row.style.flexWrap = Wrap.Wrap; parent.Add(row); return row;
        }

        private static Button Button(Action action, VisualElement parent, string name)
        {
            var button = new Button(action) { name = name };
            button.style.minHeight = 44; button.style.marginRight = 6; button.style.marginBottom = 4;
            button.style.paddingLeft = button.style.paddingRight = 12; parent.Add(button); return button;
        }

    }
}
