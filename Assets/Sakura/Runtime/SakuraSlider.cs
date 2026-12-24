using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    public sealed class SakuraSlider : Slider
    {
        private readonly VisualElement fillElement;

        public SakuraSlider(float start, float end) : this(null, start, end) { }
        public SakuraSlider(string label, float start, float end) : base(label, start, end)
        {
            fillElement = AttachTrack(this);
            SetValueWithoutNotify(value);
        }

        // The native thumb still handles input. Position the visible one relative
        // to the fill so the Editor and player themes cannot shift it off track.
        internal static VisualElement AttachTrack(VisualElement slider)
        {
            slider.AddToClassList("sakura-slider");
            var fill = new VisualElement { pickingMode = PickingMode.Ignore };
            fill.AddToClassList("sakura-slider-fill");
            var thumb = new VisualElement { pickingMode = PickingMode.Ignore };
            thumb.AddToClassList("sakura-slider-thumb");
            fill.Add(thumb);
            slider.Q(className: "unity-base-slider__tracker").Insert(0, fill);
            return fill;
        }

        public override void SetValueWithoutNotify(float newValue)
        {
            base.SetValueWithoutNotify(newValue);
            if (fillElement != null)
                fillElement.style.width = Length.Percent(100f * Mathf.InverseLerp(lowValue, highValue, value));
        }
    }

    public sealed class SakuraSliderInt : SliderInt
    {
        private readonly VisualElement fillElement;

        public SakuraSliderInt(string label, int start, int end) : base(label, start, end)
        {
            fillElement = SakuraSlider.AttachTrack(this);
            SetValueWithoutNotify(value);
        }

        public override void SetValueWithoutNotify(int newValue)
        {
            base.SetValueWithoutNotify(newValue);
            if (fillElement != null)
                fillElement.style.width = Length.Percent(100f * Mathf.InverseLerp(lowValue, highValue, value));
        }
    }
}
