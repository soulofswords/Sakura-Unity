using NUnit.Framework;
using System.Reflection;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity.Tests
{
    public sealed class SakuraDesktopGaitTests
    {
        [Test]
        public void InAppDesktopSettingsCanBeCreatedBeforeTheAvatarController()
        {
            var host = new GameObject("Desktop settings test");
            host.SetActive(false);
            try
            {
                var studio = host.AddComponent<SakuraStudio>();
                var parent = new VisualElement();
                var build = typeof(SakuraStudio).GetMethod("BuildOutsideControls", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.That(build, Is.Not.Null);
                Assert.DoesNotThrow(() => build.Invoke(studio, new object[] { parent }));
                Assert.That(parent.Q<SakuraSlider>("outside-size-slider"), Is.Not.Null);
                Assert.That(parent.Q<DropdownField>("outside-start-activity"), Is.Not.Null);
                Assert.That(parent.Q(className: "outside-toolbar"), Is.Null);
            }
            finally { Object.DestroyImmediate(host); }
        }

        [Test]
        public void StanceMovesBackWhileTheOppositeFootSwings()
        {
            var start = SakuraAvatarActions.DesktopFootStep(.02f);
            var end = SakuraAvatarActions.DesktopFootStep(.58f);
            var swing = SakuraAvatarActions.DesktopFootStep(.80f);
            Assert.That(start.x, Is.GreaterThan(end.x));
            Assert.That(start.y, Is.Zero);
            Assert.That(end.y, Is.Zero);
            Assert.That(swing.y, Is.GreaterThan(.9f));
        }

        [Test]
        public void ArmsCounterSwingAgainstTheLeadingFoot()
        {
            Assert.That(SakuraAvatarActions.DesktopArmSwing(0), Is.LessThan(0));
            Assert.That(SakuraAvatarActions.DesktopArmSwing(.17f), Is.LessThan(0));
            Assert.That(SakuraAvatarActions.DesktopArmSwing(.5f), Is.GreaterThan(0));
            Assert.That(SakuraAvatarActions.DesktopArmSwing(1), Is.EqualTo(SakuraAvatarActions.DesktopArmSwing(0)));
        }

        [Test]
        public void EveryStepMeetsTheGroundAtTheCycleBoundary()
        {
            var start = SakuraAvatarActions.DesktopFootStep(0);
            var end = SakuraAvatarActions.DesktopFootStep(1);
            var toeOff = SakuraAvatarActions.DesktopFootStep(.6f);
            Assert.That(end, Is.EqualTo(start));
            Assert.That(toeOff.y, Is.Zero);
            Assert.That(toeOff.x, Is.EqualTo(-1f).Within(.001f));
        }

        [Test]
        public void HalfSpeedWalkTakesTwiceAsLongToPlayTheSameStride()
        {
            Assert.That(SakuraAvatarActions.AdvanceDesktopStride(0, 1, .6f), Is.EqualTo(.5f).Within(.001f));
            Assert.That(SakuraAvatarActions.AdvanceDesktopStride(0, -.5f, .6f), Is.EqualTo(.25f).Within(.001f));
            Assert.That(SakuraAvatarActions.AdvanceDesktopStride(.25f, 0, .6f), Is.EqualTo(.25f));
        }

        [Test]
        public void PlantedFootCoversTheDistanceTheDesktopWindowMoves()
        {
            float halfStride = SakuraAvatarActions.DesktopHalfStride(326);
            Assert.That(halfStride * 2, Is.EqualTo(125 * 1.2f * .6f).Within(.001f));
        }
    }
}
