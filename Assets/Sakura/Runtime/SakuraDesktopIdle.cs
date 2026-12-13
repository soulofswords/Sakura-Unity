using UnityEngine;

namespace Sakura.Unity
{
    public enum SakuraDesktopActivity { None, Look, Stretch, Read, Nap, Sip, Sway, Rest, Phone }

    public sealed class SakuraDesktopIdle
    {
        private const float BlendSeconds = .65f;
        private readonly SakuraDesktopActivity[] bag =
        {
            SakuraDesktopActivity.Look, SakuraDesktopActivity.Stretch, SakuraDesktopActivity.Read,
            SakuraDesktopActivity.Nap, SakuraDesktopActivity.Sip, SakuraDesktopActivity.Sway, SakuraDesktopActivity.Rest,
            SakuraDesktopActivity.Phone
        };
        private int remaining;
        private float duration, quiet = 4.5f, wakeWeight;
        private bool waking, seated;
        private SakuraDesktopActivity lastAuto;

        public SakuraDesktopActivity Activity { get; private set; }
        public float Elapsed { get; private set; }
        public bool HoldsPosition => Activity != SakuraDesktopActivity.None;
        public float Weight => !HoldsPosition ? 0 : waking ? wakeWeight * Smooth(1 - Elapsed / duration)
            : Smooth(Mathf.Min(Elapsed, duration - Elapsed) / BlendSeconds);
        internal float PoseTime { get; private set; }

        public void Start(SakuraDesktopActivity next)
        {
            Activity = next;
            Elapsed = PoseTime = 0;
            waking = false;
            duration = next switch
            {
                SakuraDesktopActivity.Read => 14,
                SakuraDesktopActivity.Nap => 22,
                SakuraDesktopActivity.Sip => 6,
                SakuraDesktopActivity.Phone => 9,
                SakuraDesktopActivity.Rest => 9,
                SakuraDesktopActivity.Sway => 5,
                SakuraDesktopActivity.Stretch => 4,
                _ => 3
            };
        }

        public void Wake()
        {
            quiet = 4.5f;
            if (!HoldsPosition || waking) return;
            wakeWeight = Weight;
            if (wakeWeight <= 0) { Reset(); return; }
            waking = true;
            Elapsed = 0;
            duration = BlendSeconds;
        }

        internal void Reset()
        {
            Start(SakuraDesktopActivity.None);
            quiet = 4.5f;
            seated = false;
        }

        public void Tick(float seconds, bool auto, bool still, bool airborne, bool onSeat = false)
        {
            if (seated != onSeat)
            {
                seated = onSeat;
                quiet = seated ? Random.Range(15f, 20f) : 4.5f;
            }
            if (airborne)
            {
                if (PoseTime > 0) Reset();
                quiet = Mathf.Max(quiet, 2);
                return;
            }
            if (!still)
            {
                quiet = Mathf.Max(quiet, 1.3f);
                return;
            }
            if (HoldsPosition)
            {
                Elapsed += seconds;
                if (!waking) PoseTime += seconds;
                if (Elapsed >= duration)
                {
                    Start(SakuraDesktopActivity.None);
                    quiet = seated ? Random.Range(15f, 20f) : Random.Range(4f, 6f);
                }
                return;
            }
            if (auto && (quiet -= seconds) <= 0) Start(DrawActivity());
        }

        private SakuraDesktopActivity DrawActivity()
        {
            if (remaining == 0) remaining = bag.Length;
            int index = Random.Range(0, remaining);
            if (remaining == bag.Length && bag[index] == lastAuto) index = (index + 1) % remaining;
            lastAuto = bag[index];
            remaining--;
            (bag[index], bag[remaining]) = (bag[remaining], bag[index]);
            return lastAuto;
        }

        private static float Smooth(float t) => Mathf.SmoothStep(0, 1, Mathf.Clamp01(t));
    }
}
