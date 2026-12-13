using NUnit.Framework;

namespace Sakura.Unity.Tests
{
    public class SakuraOutsideTests
    {
        [TestCase(150, 70, true)]
        [TestCase(150, 200, true)]
        [TestCase(40, 110, false)]
        [TestCase(64, 110, false)]
        [TestCase(150, 15, false)]
        [TestCase(150, 360, false)]
        public void OnlyTheCharacterAreaRespondsToDesktopPointerGestures(int pointerX, int pointerY, bool expected)
        {
            Assert.That(SakuraWindow.IsOutsideModelHover(pointerX, pointerY, 300, 326), Is.EqualTo(expected));
        }

        [TestCase(1)]
        [TestCase(-1)]
        public void WalkStartsGraduallyAndBrakesAtTheDestination(int direction)
        {
            float position = 0, velocity = 0;
            const float step = .02f, maxSpeed = 125;
            float destination = 150 * direction;
            position = SakuraWindow.StepOutsideWalk(position, destination, ref velocity, maxSpeed, step);
            Assert.That(velocity * direction, Is.GreaterThan(0).And.LessThan(maxSpeed));

            float largestSpeed = 0, smallestRemaining = float.PositiveInfinity;
            for (int frame = 0; frame < 180 && position != destination; frame++)
            {
                position = SakuraWindow.StepOutsideWalk(position, destination, ref velocity, maxSpeed, step);
                float remaining = (destination - position) * direction;
                Assert.That(remaining, Is.GreaterThanOrEqualTo(0).And.LessThanOrEqualTo(smallestRemaining));
                smallestRemaining = remaining;
                largestSpeed = System.Math.Max(largestSpeed, velocity * direction);
                if (remaining > 0 && remaining < 1) Assert.That(velocity * direction, Is.LessThan(maxSpeed / 2));
            }
            Assert.That(largestSpeed, Is.EqualTo(maxSpeed));
            Assert.That(position, Is.EqualTo(destination));
            Assert.That(velocity, Is.Zero);
        }

        [TestCase(0, 480, 380, 0, 1030, 324, true)]
        [TestCase(-900, -420, -340, -720, 320, 324, true)]
        [TestCase(12, 122, 380, 0, 1030, 324, false)]
        [TestCase(0, 480, 110, 0, 1030, 324, false)]
        [TestCase(0, 480, 275, 0, 1030, 324, false)]
        [TestCase(0, 480, 1010, 0, 1030, 324, false)]
        public void SelectsOnlyWindowEdgesWithSpaceForTheAvatar(int left, int right, int top,
            int workTop, int workBottom, int avatarHeight, bool expected)
        {
            Assert.That(SakuraWindow.CanPerchOnWindow(left, right, top, workTop, workBottom, avatarHeight),
                Is.EqualTo(expected));
        }
    }
}
