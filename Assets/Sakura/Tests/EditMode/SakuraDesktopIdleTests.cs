using NUnit.Framework;

namespace Sakura.Unity.Tests
{
    public sealed class SakuraDesktopIdleTests
    {
        [TestCase("ParamAngleX", "AngleX", true)]
        [TestCase("ParamAngleY", "AngleZ", false)]
        [TestCase("ParamBodyAngleY", "PositionY", true)]
        [TestCase("ParamBodyAngleZ", "ParamBodyAngleZ2input", true)]
        [TestCase("ParamBodyAngleX", "ParamAngleX", false)]
        [TestCase("ParamBodyAngleY", "ParamBreath", false)]
        [TestCase("ParamBodyAngleZ", "PositionX", false)]
        [TestCase("ParamAngleX", "ParamAngleXVisibilityInput", false)]
        public void IdleUsesOnlyMatchingRigDrivers(string output, string input, bool expected)
        {
            Assert.That(SakuraIdleMotion.MatchesIdleDriver(output, input), Is.EqualTo(expected));
        }

        [Test]
        public void StaleOrEmptyTrackingReleasesCompanionIdle()
        {
            var frame = Newtonsoft.Json.Linq.JObject.Parse(@"{""face"":{},""hands"":[{}]}");
            Assert.IsFalse(SakuraTracking.HasMotionSample(frame, 0, false, false));
            Assert.IsTrue(SakuraTracking.HasMotionSample(frame, .1f, false, true));
            Assert.IsFalse(SakuraTracking.HasMotionSample(frame, .7f, false, true));
            Assert.IsFalse(SakuraTracking.HasMotionSample(null, 0, true, true));
        }

        [Test]
        public void CompanionMovesBeforeFirstPoseAndRelinquishesBones()
        {
            var root = new UnityEngine.GameObject("idle test");
            try
            {
                var head = new UnityEngine.GameObject("head").transform;
                head.SetParent(root.transform);
                var idle = root.AddComponent<SakuraIdleMotion>();
                idle.Initialize("sakura-test-idle.pmx");
                idle.IdleMotions = true;
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var type = typeof(SakuraIdleMotion);
                type.GetField("time", flags).SetValue(idle, 1f);
                type.GetField("idleBlend", flags).SetValue(idle, 1f);
                type.GetMethod("LateUpdate", flags).Invoke(idle, null);
                Assert.That(UnityEngine.Quaternion.Angle(head.localRotation, UnityEngine.Quaternion.identity), Is.GreaterThan(1f));
                idle.MotionOwned = true;
                type.GetMethod("Update", flags).Invoke(idle, null);
                type.GetMethod("LateUpdate", flags).Invoke(idle, null);
                Assert.That(head.localRotation, Is.EqualTo(UnityEngine.Quaternion.identity));
                idle.MotionOwned = false;
                idle.Companion = false;
                type.GetMethod("LateUpdate", flags).Invoke(idle, null);
                Assert.That(head.localRotation, Is.EqualTo(UnityEngine.Quaternion.identity));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void ExpressionPacksValidateBeforeApplyingAndOmitActions()
        {
            var smile = new SakuraAvatarExpressions.Entry { Id = "vrm:smile", Active = true, Strength = .6f, Hotkey = "Ctrl+1" };
            var action = new SakuraAvatarExpressions.Entry { Id = "motion:wave", Active = true };
            var entries = new[] { smile, action };
            string json = SakuraAvatarExpressions.EncodeLook(entries);
            Assert.That(json, Does.Not.Contain("Ctrl").And.Not.Contain("wave"));
            Assert.That(SakuraAvatarExpressions.DecodeLook(json, entries)[smile], Is.EqualTo(.6f));
            foreach (var invalid in new[] { json.Replace("smile", "missing"), json.Replace("0.6", "2"), json.Replace("vrm:smile", "motion:wave"), "{}", new string('x', 33000) })
                Assert.Throws<System.ArgumentException>(() => SakuraAvatarExpressions.DecodeLook(invalid, entries));
            Assert.That(smile.Strength, Is.EqualTo(.6f));
        }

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
