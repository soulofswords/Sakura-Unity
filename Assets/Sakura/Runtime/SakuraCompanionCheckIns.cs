using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    internal sealed class SakuraCompanionCheckIns
    {
        private const string Preference = "sakura.companion.idleCheckIns";
        private const double IdleSeconds = 15 * 60;
        private const double CooldownSeconds = 45 * 60;
        private static readonly string[] Prompts =
        {
            "I’m here if you’d like some company.",
            "How’s your day going?",
            "Would you like to take a quick break together?"
        };

        private bool? enabled;
        private bool prompted;
        private double idleSince;
        private double nextAllowed;
        private double? lastTick;
        private int promptIndex;

        private bool Enabled => enabled ??= PlayerPrefs.GetInt(Preference, 0) == 1;

        public void BuildPanel(VisualElement parent)
        {
            var card = new VisualElement();
            card.AddToClassList("card");
            parent.Add(card);
            var heading = new Label(SakuraLocalization.L("companion.checkins.title", "Check-ins"));
            heading.AddToClassList("card-title");
            card.Add(heading);
            var toggle = new Toggle(SakuraLocalization.L("companion.checkins.toggle", "Occasional idle check-ins"))
            {
                value = Enabled
            };
            card.Add(toggle);
            toggle.RegisterValueChangedCallback(change =>
            {
                enabled = change.newValue;
                PlayerPrefs.SetInt(Preference, change.newValue ? 1 : 0);
                PlayerPrefs.Save();
                NoteActivity();
            });
            var hint = new Label(SakuraLocalization.L("companion.checkins.description",
                "Sakura can send a quiet chat message after 15 minutes of inactivity while Companion is in focus."));
            hint.AddToClassList("description");
            hint.style.whiteSpace = WhiteSpace.Normal;
            card.Add(hint);
        }

        public void NoteActivity() => NoteActivity(Time.realtimeSinceStartupAsDouble);

        internal void NoteActivity(double now)
        {
            idleSince = now;
            prompted = false;
        }

        public void Tick(bool available, bool busy, Action<string> showMessage)
        {
            if (!Enabled) return;

            double now = Time.realtimeSinceStartupAsDouble;
            if (!lastTick.HasValue || now - lastTick.Value > 5)
                idleSince = now;
            lastTick = now;

            if (!TryBeginCheckIn(now, available, busy)) return;

            string text = SakuraLocalization.L("companion.checkins.prompt" + (promptIndex + 1), Prompts[promptIndex]);
            promptIndex = (promptIndex + 1) % Prompts.Length;
            showMessage(text);
        }

        internal bool TryBeginCheckIn(double now, bool available, bool busy)
        {
            if (!available || busy)
            {
                idleSince = now;
                return false;
            }
            if (prompted || now - idleSince < IdleSeconds || now < nextAllowed) return false;

            prompted = true;
            nextAllowed = now + CooldownSeconds;
            return true;
        }
    }
}
