using NUnit.Framework;

namespace Sakura.Unity.Tests
{
    public sealed class SakuraBlossomRallyTests
    {
        [Test]
        public void ReturningPetalScoresAndSakuraSendsItBack()
        {
            var game = new SakuraBlossomRally();
            game.Start();
            var turn = SakuraBlossomRally.Turn.InFlight;
            for (int step = 0; step < 240 && turn != SakuraBlossomRally.Turn.SakuraReturn; step++)
            {
                game.Move(game.BallX);
                turn = game.Advance(.025f);
            }
            Assert.That(turn, Is.EqualTo(SakuraBlossomRally.Turn.SakuraReturn));
            Assert.That(game.Score, Is.EqualTo(1));
            Assert.That(game.Lives, Is.EqualTo(3));
        }

        [Test]
        public void ThreeMissesEndPlayAndRestartResetsTheScore()
        {
            var game = new SakuraBlossomRally();
            game.Start();
            for (int step = 0; step < 360 && game.Running; step++)
            {
                game.Move(game.BallX < .5f ? 1f : 0f);
                game.Advance(.025f);
            }

            Assert.That(game.Running, Is.False);
            Assert.That(game.Lives, Is.Zero);
            Assert.That(game.Score, Is.Zero);

            game.Start();
            Assert.That(game.Running, Is.True);
            Assert.That(game.Lives, Is.EqualTo(3));
            Assert.That(game.Score, Is.Zero);
        }
    }
}
