using System;

namespace Sakura.Unity
{
    public sealed class SakuraBlossomRally
    {
        public enum Turn { InFlight, PlayerReturn, SakuraReturn, Miss, Finished }

        public const float SakuraLine = .16f;
        public const float PlayerLine = .87f;
        public const float PaddleWidth = .28f;
        private const float BallRadius = .033f;
        private float velocityX, velocityY, delay;

        public float BallX { get; private set; } = .5f;
        public float BallY { get; private set; } = SakuraLine;
        public float PlayerX { get; private set; } = .5f;
        public float SakuraX { get; private set; } = .5f;
        public int Score { get; private set; }
        public int Lives { get; private set; }
        public bool Running { get; private set; }

        public void Start()
        {
            Running = true;
            Score = 0;
            Lives = 3;
            PlayerX = .5f;
            Serve();
        }

        public void Move(float position) => PlayerX = Math.Clamp(position, PaddleWidth / 2f, 1f - PaddleWidth / 2f);

        public Turn Advance(float seconds)
        {
            if (!Running || seconds <= 0f) return Turn.InFlight;
            seconds = Math.Min(seconds, .075f);
            if (delay > 0f)
            {
                delay -= seconds;
                return Turn.InFlight;
            }

            float oldX = BallX;
            float oldY = BallY;
            BallX = Reflect(oldX + velocityX * seconds);
            if (oldX + velocityX * seconds < BallRadius || oldX + velocityX * seconds > 1f - BallRadius)
                velocityX = -velocityX;
            BallY += velocityY * seconds;

            if (velocityY < 0f)
            {
                float target = Reflect(BallX + velocityX * (SakuraLine - BallY) / velocityY);
                SakuraX += Math.Clamp(target - SakuraX, -1.8f * seconds, 1.8f * seconds);
                if (BallY <= SakuraLine)
                {
                    BallY = SakuraLine;
                    SakuraX = BallX;
                    velocityY = Math.Min(.92f, .49f + .036f * Score);
                    velocityX = (Score % 2 == 1 ? 1f : -1f) * (.27f + .025f * (Score % 7));
                    return Turn.SakuraReturn;
                }
            }
            else if (oldY < PlayerLine && BallY >= PlayerLine)
            {
                if (Math.Abs(BallX - PlayerX) <= PaddleWidth / 2f + BallRadius)
                {
                    Score++;
                    BallY = PlayerLine;
                    velocityY = -Math.Min(1f, velocityY + .09f);
                    velocityX = Math.Clamp((BallX - PlayerX) * 2.3f + velocityX * .3f, -.68f, .68f);
                    return Turn.PlayerReturn;
                }

                Lives--;
                Running = Lives > 0;
                if (!Running) return Turn.Finished;
                Serve();
                return Turn.Miss;
            }

            return Turn.InFlight;
        }

        private void Serve()
        {
            BallX = SakuraX = .5f;
            BallY = SakuraLine;
            velocityX = Lives % 2 == 1 ? .32f : -.32f;
            velocityY = .49f;
            delay = .55f;
        }

        private static float Reflect(float x)
        {
            float width = 1f - 2f * BallRadius;
            float phase = (x - BallRadius) % (2f * width);
            if (phase < 0f) phase += 2f * width;
            return BallRadius + (phase <= width ? phase : 2f * width - phase);
        }
    }
}
