using System;

namespace KinectSuite.Core
{
    /// <summary>
    /// Round pacing for every game in one place: how many lives you get, how forgiving the opening
    /// seconds are, and how long it takes to reach full difficulty.
    ///
    /// These used to be scattered magic numbers inside each game - and two games (Flappy Bird and
    /// Danger Surf) had no lives at all, so a single mistake ended the run instantly. The 3-second
    /// death and the "difficulty is already maxed out 30 seconds in" curve are what made the games
    /// feel brutally short. Keeping the numbers here means they can be reviewed and tested
    /// (see the harness's balance checks) instead of being discovered one play-through at a time.
    /// </summary>
    public static class GameBalance
    {
        /// <summary>Linear ramp from <paramref name="from"/> to <paramref name="to"/> over
        /// <paramref name="seconds"/>, clamped at both ends. Every difficulty curve in the suite
        /// goes through this, so "how hard, and when" has exactly one answer per game.</summary>
        public static double Ramp(double elapsedSeconds, double from, double to, double seconds)
        {
            if (seconds <= 0) return to;
            double t = Math.Max(0.0, Math.Min(1.0, elapsedSeconds / seconds));
            return from + (to - from) * t;
        }

        /// <summary>Seconds since a ramp clock was started. Everything here works in UTC: mixing
        /// <c>DateTime.Now</c> with <c>DateTime.UtcNow</c> silently produces a negative elapsed
        /// time, and since a ramp clamps at zero that means "difficulty never increases" - a bug
        /// that is invisible until someone actually plays for a while.</summary>
        public static double ElapsedSeconds(DateTime startedUtc)
        {
            if (startedUtc == DateTime.MaxValue || startedUtc == DateTime.MinValue) return 0;
            double seconds = (DateTime.UtcNow - startedUtc).TotalSeconds;
            return seconds > 0 ? seconds : 0;
        }

        /// <summary>True while the player is still in their post-hit grace window.</summary>
        public static bool IsInvulnerable(DateTime lastHitUtc, double invulnerabilitySeconds) =>
            invulnerabilitySeconds > 0 && lastHitUtc != DateTime.MinValue &&
            (DateTime.UtcNow - lastHitUtc).TotalSeconds < invulnerabilitySeconds;

        public static class FlappyBird
        {
            public const int Lives = 3;
            public const double InvulnerabilitySeconds = 1.6;
            public const double RampSeconds = 75;
            public const double PipeSpeedFrom = 150, PipeSpeedTo = 235;
            public const double GapHeightFrom = 215, GapHeightTo = 172;
            public const double SpawnIntervalFrom = 2.0, SpawnIntervalTo = 1.35;
        }

        public static class DangerSurf
        {
            public const int Lives = 3;
            public const double InvulnerabilitySeconds = 1.8;
            public const double RampSeconds = 90;
            public const double SpeedFrom = 0.30, SpeedTo = 0.80;
            public const double SpawnIntervalFrom = 2.2, SpawnIntervalTo = 1.05;
        }

        public static class SpaceBlaster
        {
            public const int Lives = 5;
            public const double InvulnerabilitySeconds = 1.2;
            public const double RampSeconds = 90;
            public const double SpawnIntervalFrom = 1.7, SpawnIntervalTo = 0.75;
            public const double DifficultyFrom = 1.0, DifficultyTo = 1.9;
        }

        public static class FruitNinja
        {
            public const int Lives = 5;
            public const double RampSeconds = 90;
            public const double SpawnIntervalFrom = 1.3, SpawnIntervalTo = 0.62;
            /// <summary>Bombs stay away until the player has actually scored something.</summary>
            public const int BombAfterScore = 6;
        }

        public static class WhackAMole
        {
            public const double RoundSeconds = 60;
            public const double UpDurationFrom = 1.6, UpDurationTo = 0.55;
            public const double SpawnAttemptMsFrom = 620, SpawnAttemptMsTo = 380;
        }

        public static class BalloonPop
        {
            /// <summary>No lives and no timer - this one is free play, so the only pacing knob is
            /// how quickly the balloons arrive. It used to be a flat 0.9 s forever; now it starts
            /// relaxed and tightens up so a long session still has some pressure.</summary>
            public const double SpawnIntervalFrom = 1.0, SpawnIntervalTo = 0.5;
            public const double RampSeconds = 75;
        }

        public static class SimonSays
        {
            /// <summary>Wrong input costs a life and the sequence replays, instead of ending the
            /// game on the first mistake.</summary>
            public const int Lives = 3;
        }
    }
}
