using NUnit.Framework;

namespace Sakura.Unity.Tests
{
    public sealed class SakuraDesktopIdleTests
    {
        [Test]
        public void ReadingWaitsForTheAvatarToStopThenBlendsIn()
        {
            var idle = new SakuraDesktopIdle();
            idle.Start(SakuraDesktopActivity.Read);
            idle.Tick(.5f, false, false, false);
            Assert.That(idle.Elapsed, Is.Zero);
            Assert.That(idle.HoldsPosition, Is.True);
            idle.Tick(.4f, false, true, false);
            Assert.That(idle.Weight, Is.GreaterThan(.25f));
        }

        [Test]
        public void TapWakesANapAndAllowsRoamingAgain()
        {
            var idle = new SakuraDesktopIdle();
            idle.Start(SakuraDesktopActivity.Nap);
            idle.Tick(2f, false, true, false);
            idle.Wake();
            idle.Tick(1f, false, true, false);
            Assert.That(idle.Activity, Is.EqualTo(SakuraDesktopActivity.None));
            Assert.That(idle.HoldsPosition, Is.False);
        }

        [Test]
        public void LosingASurfaceStopsAnActivityAlreadyInProgress()
        {
            var idle = new SakuraDesktopIdle();
            idle.Start(SakuraDesktopActivity.Sip);
            idle.Tick(2f, false, true, false);
            idle.Tick(.1f, true, false, true);
            Assert.That(idle.Activity, Is.EqualTo(SakuraDesktopActivity.None));
            Assert.That(idle.Weight, Is.Zero);
        }

        [Test]
        public void SeatedAvatarWaitsLongerBeforeChoosingAnIdle()
        {
            var idle = new SakuraDesktopIdle();
            idle.Tick(14f, true, true, false, onSeat: true);
            Assert.That(idle.Activity, Is.EqualTo(SakuraDesktopActivity.None));
            idle.Tick(7f, true, true, false, onSeat: true);
            Assert.That(idle.Activity, Is.Not.EqualTo(SakuraDesktopActivity.None));
        }

        [Test]
        public void AutoIdleUsesEachActivityBeforeRepeating()
        {
            var idle = new SakuraDesktopIdle();
            var seen = new System.Collections.Generic.HashSet<SakuraDesktopActivity>();
            for (int i = 0; i < System.Enum.GetValues(typeof(SakuraDesktopActivity)).Length - 1; i++)
            {
                idle.Tick(15f, true, true, false);
                Assert.That(idle.Activity, Is.Not.EqualTo(SakuraDesktopActivity.None));
                Assert.That(seen.Add(idle.Activity), Is.True);
                idle.Tick(30f, true, true, false);
            }
        }
    }
}
