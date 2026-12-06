using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    // Native impact animation inspired by finktheartist/sakuga-vfx.
    public static class SakuraUiImpact
    {
        public const string PressClass = "sakuga-press";
        private const string BurstClass = "sakuga-burst";
        private const string HitClass = "sakuga-burst-hit";

        public static void Attach(Button button)
        {
            if (button.Q(className: BurstClass) != null) return;
            button.AddToClassList(PressClass);
            var burst = new VisualElement { pickingMode = PickingMode.Ignore, focusable = false };
            burst.AddToClassList(BurstClass);
            burst.generateVisualContent += DrawBurst;
            var release = burst.schedule.Execute(() => burst.RemoveFromClassList(HitClass));
            release.Pause();
            burst.userData = release;
            burst.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                release.Pause();
                burst.RemoveFromClassList(HitClass);
            });
            button.Add(burst);
        }

        public static void Play(Button button)
        {
            if (button.panel == null || !button.enabledInHierarchy) return;
            for (VisualElement view = button; view != null; view = view.parent)
                if (view.ClassListContains("reduced-motion")) return;

            var burst = button.Q(className: BurstClass);
            if (burst == null) return;
            burst.AddToClassList(HitClass);
            ((IVisualElementScheduledItem)burst.userData).ExecuteLater(120);
        }

        private static void DrawBurst(MeshGenerationContext context)
        {
            var painter = context.painter2D;
            painter.strokeColor = context.visualElement.resolvedStyle.color;
            painter.lineCap = LineCap.Round;
            painter.lineWidth = 2.2f;
            var center = context.visualElement.contentRect.center;
            for (int ray = 0; ray < 5; ray++)
            {
                float angle = (.12f + ray * .4f) * Mathf.PI;
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                painter.BeginPath();
                painter.MoveTo(center + direction * 4f);
                painter.LineTo(center + direction * (ray % 2 == 0 ? 11f : 8f));
                painter.Stroke();
            }
        }
    }
}
