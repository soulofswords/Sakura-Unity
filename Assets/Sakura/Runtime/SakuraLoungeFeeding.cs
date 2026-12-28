using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    // A small feeding menu for the Companion lounge: feed Sakura a snack and
    // she reacts. One snack at a time — the menu re-arms after a short pause.
    internal sealed class SakuraLoungeFeeding
    {
        private static readonly Color Ink = new Color32(244, 232, 247, 255);
        private static readonly Color Pink = new Color32(255, 123, 176, 255);
        private const double RearmSeconds = 8;
        private readonly SakuraAvatarActions actions;
        private readonly Button[] foods = new Button[4];
        private readonly Label status;
        private double armedAt;
        private IVisualElementScheduledItem rearm;

        private static readonly (string Name, string Mood, string Reaction)[] Menu =
        {
            ("Apple", "happy", "Sakura takes a small, careful bite."),
            ("Cake", "sparkle", "Sakura licks the icing off her thumb."),
            ("Onigiri", "amused", "Sakura nibbles the onigiri corner first, the way it should be done."),
            ("Tea", "focused", "Sakura sips the tea quietly for a moment.")
        };

        internal SakuraLoungeFeeding(SakuraAvatarActions actions, VisualElement parent)
        {
            this.actions = actions;
            var card = new VisualElement();
            card.AddToClassList("card");
            parent.Add(card);
            var heading = new Label("Feed Sakura");
            heading.AddToClassList("card-title");
            card.Add(heading);
            var description = new Label(actions == null
                ? "Load a model first to share a snack."
                : "Offer a snack and Sakura will react. The menu rests for a moment between bites.");
            description.AddToClassList("description");
            description.style.whiteSpace = WhiteSpace.Normal;
            card.Add(description);

            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("row");
            for (int i = 0; i < Menu.Length; i++)
            {
                int offered = i;
                foods[i] = new Button(() => Offer(offered)) { text = Menu[offered].Name };
                foods[i].style.marginRight = 8;
                row.Add(foods[i]);
            }
            card.Add(row);
            status = new Label("Sakura is hungry for company.");
            status.style.color = Ink;
            card.Add(status);
            rearm = status.schedule.Execute(UpdateButtons).Every(250);
            rearm.Pause();
            UpdateButtons();
        }

        private void Offer(int index)
        {
            if (Time.unscaledTimeAsDouble < armedAt) return;
            armedAt = Time.unscaledTimeAsDouble + RearmSeconds;
            status.text = Menu[index].Reaction;
            actions?.Viewport?.Expressions?.SetReplyMood(Menu[index].Mood, 4);
            rearm.Resume();
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool ready = Time.unscaledTimeAsDouble >= armedAt;
            for (int i = 0; i < foods.Length; i++) foods[i].SetEnabled(ready);
            if (ready && rearm != null) rearm.Pause();
        }
    }
}
