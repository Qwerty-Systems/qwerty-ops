using System;

namespace KinectSuite.Core
{
    /// <summary>
    /// Persists <see cref="GestureEngine"/> thresholds to <see cref="AppConfig"/>.
    ///
    /// Values are validated on the way in: anything non-finite or outside the range the
    /// Gesture Lab sliders can produce is replaced by the code default, and the whole key
    /// set is versioned so a build that persisted bad values can be invalidated outright.
    /// That matters here - an earlier build wrote the *slider minimums* into every field
    /// (jump 0.03, crouch 0.03, lean 0.05, push 0.1), which made a standing player trigger
    /// jump/crouch/lean continuously in every game and in the pre-game menus.
    /// </summary>
    public static class GestureSettings
    {
        /// <summary>Bumped to 2 after the slider-minimum poisoning bug was found. Any
        /// config.ini written by version 1 has its gesture keys discarded once.</summary>
        public const int CurrentVersion = 2;

        // Mirrors the Gesture Lab sliders; anything outside is treated as corrupt.
        public const double SwipeMinDistanceMin = 0.1, SwipeMinDistanceMax = 0.6;
        public const double JumpRiseThresholdMin = 0.03, JumpRiseThresholdMax = 0.25;
        public const double CrouchDropThresholdMin = 0.03, CrouchDropThresholdMax = 0.3;
        public const double LeanThresholdMin = 0.05, LeanThresholdMax = 0.3;
        public const double PushDepthThresholdMin = 0.1, PushDepthThresholdMax = 0.4;
        public const double CooldownMin = 0.1, CooldownMax = 2.0;

        public static void LoadInto(GestureEngine engine)
        {
            if (engine == null) return;

            var defaults = new GestureEngine();

            // A shipped build wrote slider minimums into config.ini and every game then fed
            // them to its own engine. Those values sit *inside* the legal range, so clamping
            // cannot detect them - version the schema and ignore the old file instead.
            if (AppConfig.GetInt(AppConfig.Keys.GestureConfigVersion, 1) < CurrentVersion)
            {
                SaveFrom(defaults);
                return;
            }

            engine.SwipeMinDistance = Read(AppConfig.Keys.GestureSwipeMinDistance, defaults.SwipeMinDistance, SwipeMinDistanceMin, SwipeMinDistanceMax);
            engine.JumpRiseThreshold = Read(AppConfig.Keys.GestureJumpRiseThreshold, defaults.JumpRiseThreshold, JumpRiseThresholdMin, JumpRiseThresholdMax);
            engine.CrouchDropThreshold = Read(AppConfig.Keys.GestureCrouchDropThreshold, defaults.CrouchDropThreshold, CrouchDropThresholdMin, CrouchDropThresholdMax);
            engine.LeanThreshold = Read(AppConfig.Keys.GestureLeanThreshold, defaults.LeanThreshold, LeanThresholdMin, LeanThresholdMax);
            engine.PushDepthThreshold = Read(AppConfig.Keys.GesturePushDepthThreshold, defaults.PushDepthThreshold, PushDepthThresholdMin, PushDepthThresholdMax);
            engine.GestureCooldownSeconds = Read(AppConfig.Keys.GestureCooldownSeconds, defaults.GestureCooldownSeconds, CooldownMin, CooldownMax);
        }

        public static void SaveFrom(GestureEngine engine)
        {
            if (engine == null) return;
            AppConfig.Set(AppConfig.Keys.GestureSwipeMinDistance, engine.SwipeMinDistance);
            AppConfig.Set(AppConfig.Keys.GestureJumpRiseThreshold, engine.JumpRiseThreshold);
            AppConfig.Set(AppConfig.Keys.GestureCrouchDropThreshold, engine.CrouchDropThreshold);
            AppConfig.Set(AppConfig.Keys.GestureLeanThreshold, engine.LeanThreshold);
            AppConfig.Set(AppConfig.Keys.GesturePushDepthThreshold, engine.PushDepthThreshold);
            AppConfig.Set(AppConfig.Keys.GestureCooldownSeconds, engine.GestureCooldownSeconds);
            AppConfig.Set(AppConfig.Keys.GestureConfigVersion, CurrentVersion);
            AppConfig.Save();
        }

        /// <summary>Restores the code defaults (Gesture Lab's "Restore defaults" button) and
        /// persists them, so a hand-edited or historical config.ini cannot linger.</summary>
        public static void RestoreDefaults(GestureEngine engine)
        {
            if (engine == null) return;
            var defaults = new GestureEngine();
            engine.SwipeMinDistance = defaults.SwipeMinDistance;
            engine.JumpRiseThreshold = defaults.JumpRiseThreshold;
            engine.CrouchDropThreshold = defaults.CrouchDropThreshold;
            engine.LeanThreshold = defaults.LeanThreshold;
            engine.PushDepthThreshold = defaults.PushDepthThreshold;
            engine.GestureCooldownSeconds = defaults.GestureCooldownSeconds;
            SaveFrom(engine);
        }

        private static double Read(string key, double fallback, double min, double max)
        {
            double value = AppConfig.GetDouble(key, fallback);
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
