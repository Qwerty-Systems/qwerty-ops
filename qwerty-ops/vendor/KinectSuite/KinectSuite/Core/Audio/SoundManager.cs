using System;
using System.Collections.Generic;
using System.IO;
using System.Media;

namespace KinectSuite.Core.Audio
{
    /// <summary>What kind of moment just happened - mapped to one of Windows' built-in
    /// system sounds so this needs no bundled audio assets or NuGet package. Games call
    /// <see cref="SoundManager.Play"/> instead of talking to <see cref="SystemSounds"/>
    /// directly so the Settings "Sound effects" toggle is honored everywhere at once.
    /// </summary>
    public enum SoundEvent
    {
        Hit,        // successful whack/slice/pop/catch
        Miss,       // missed swing, mole ducked away unhit, wrong Simon Says input
        RoundEnd,   // solo round/game over
        DuelWin,    // won a 1v1 or Team duel
        DuelLose,   // lost a 1v1 or Team duel
        BadgeUnlock,// a new Achievements badge was unlocked
        MenuMove,   // menu highlight moved (hand hover, arrow key or mouse)
        MenuSelect, // menu item activated - the "click" sound
        MenuBack,   // menu item cancelled / returned to the previous screen

        // --- added with the game-feel pass; appended so existing call sites keep their meaning --
        Score,      // points scored (combo step, asteroid destroyed, fruit sliced)
        Slice,      // a blade/slash connected (Fruit Ninja)
        LifeLost,   // a life was just spent
        Countdown,  // round starting / countdown tick
        Flap,       // Flappy Bird hop
        Jump,       // a jump input was accepted (Danger Surf)
        PowerUp,    // shield / bonus / round complete
        Shoot,      // fired a projectile (Space Blaster)
    }

    /// <summary>
    /// Game audio, synthesized on the fly - no bundled .wav files and no NuGet audio library.
    ///
    /// Why not <c>SystemSounds</c>: those are the four Windows *system* sounds, so on any machine
    /// running the "No Sounds" scheme (a very common default) every game was completely silent,
    /// and even when audible they were never game feedback. These are real PCM effects rendered by
    /// <see cref="ToneSynth"/> and played through <see cref="SoundPlayer"/>, so they work on any
    /// machine with working playback.
    ///
    /// You can override any effect by dropping a WAV at
    /// <c>%AppData%\KinectSuite\Sounds\&lt;EventName&gt;.wav</c> (e.g. <c>Hit.wav</c>) - the file
    /// wins over the synthesized tone, which makes it easy to swap in your own audio later.
    /// </summary>
    public static class SoundManager
    {
        public static bool Enabled
        {
            get => AppConfig.GetBool(AppConfig.Keys.SoundEffectsEnabled, true);
            set { AppConfig.Set(AppConfig.Keys.SoundEffectsEnabled, value); AppConfig.Save(); }
        }

        /// <summary>0..1, scales every synthesized effect.</summary>
        public static double Volume
        {
            get => Math.Max(0.0, Math.Min(1.0, AppConfig.GetDouble(AppConfig.Keys.SoundVolume, 0.7)));
            set { AppConfig.Set(AppConfig.Keys.SoundVolume, Math.Max(0.0, Math.Min(1.0, value))); AppConfig.Save(); }
        }

        private static readonly Dictionary<SoundEvent, byte[]> Cache = new Dictionary<SoundEvent, byte[]>();
        private static readonly Dictionary<SoundEvent, DateTime> LastPlayed = new Dictionary<SoundEvent, DateTime>();
        private static readonly object Gate = new object();

        /// <summary>How many effects have actually reached the audio path (i.e. were not throttled
        /// away). Cumulative - exposed for the verification harness, never used by gameplay.</summary>
        public static int PlaybackCount { get; private set; }

        /// <summary>Minimum gap between two plays of the *same* effect, so a fast-moving hand
        /// cannot turn a hit into a machine-gun rattle.</summary>
        private static TimeSpan ThrottleFor(SoundEvent evt)
        {
            switch (evt)
            {
                case SoundEvent.Score: return TimeSpan.FromMilliseconds(55);
                case SoundEvent.Hit: return TimeSpan.FromMilliseconds(45);
                case SoundEvent.MenuMove: return TimeSpan.FromMilliseconds(70);
                default: return TimeSpan.FromMilliseconds(30);
            }
        }

        public static void Play(SoundEvent evt)
        {
            if (!Enabled) return;

            lock (Gate)
            {
                DateTime last;
                if (LastPlayed.TryGetValue(evt, out last) && DateTime.Now - last < ThrottleFor(evt)) return;
                LastPlayed[evt] = DateTime.Now;
            }

            string overridePath = OverridePath(evt);
            if (overridePath != null)
            {
                PlaybackCount++;
                PlayFile(overridePath);
                return;
            }

            PlaybackCount++;
            PlayBytes(Cached(evt));
        }

        /// <summary>Where a user-supplied replacement WAV would live, or null if there isn't one.</summary>
        public static string OverridePath(SoundEvent evt)
        {
            try
            {
                string path = Path.Combine(SoundsFolder, evt + ".wav");
                return File.Exists(path) ? path : null;
            }
            catch { return null; }
        }

        public static string SoundsFolder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite", "Sounds");

        /// <summary>The synthesized WAV for one effect (cached, so this is synthesised once).</summary>
        public static byte[] Cached(SoundEvent evt)
        {
            lock (Gate)
            {
                byte[] bytes;
                if (Cache.TryGetValue(evt, out bytes)) return bytes;

                bytes = ToneSynth.BuildWav(Recipe(evt), Volume);
                Cache[evt] = bytes;
                return bytes;
            }
        }

        /// <summary>Drops the cached WAVs - call after changing <see cref="Volume"/>, since the
        /// level is baked into the rendered samples.</summary>
        public static void InvalidateCache()
        {
            lock (Gate) Cache.Clear();
        }

        /// <summary>Test hook: forget which effects have just played.</summary>
        public static void ResetThrottle()
        {
            lock (Gate) LastPlayed.Clear();
        }

        /// <summary>
        /// The note recipes. Deliberately short (30-300 ms) so rapid hits don't smear together,
        /// and deliberately distinct: a hit is bright and high, a lost life is low and sour, a
        /// round end is a falling three-note motif, and menu feedback stays quiet.
        /// </summary>
        public static Tone[] Recipe(SoundEvent evt)
        {
            switch (evt)
            {
                case SoundEvent.Hit:
                    return new[] { new Tone(880, 0.05, ToneShape.Square, 0.55), new Tone(1320, 0.05, ToneShape.Sine, 0.5) };
                case SoundEvent.Score:
                    return new[] { new Tone(784, 0.045, ToneShape.Sine, 0.5), new Tone(1175, 0.06, ToneShape.Sine, 0.45) };
                case SoundEvent.Miss:
                    return new[] { new Tone(196, 0.14, ToneShape.Triangle, 0.6) };
                case SoundEvent.LifeLost:
                    return new[] { new Tone(392, 0.11, ToneShape.Square, 0.6), new Tone(233, 0.18, ToneShape.Square, 0.6) };
                case SoundEvent.Countdown:
                    return new[] { new Tone(880, 0.09, ToneShape.Sine, 0.55) };
                case SoundEvent.Flap:
                    return new[] { new Tone(523, 0.07, ToneShape.Triangle, 0.55) };
                case SoundEvent.Jump:
                    return new[] { new Tone(659, 0.07, ToneShape.Triangle, 0.5) };
                case SoundEvent.Shoot:
                    return new[] { new Tone(1046, 0.04, ToneShape.Square, 0.35), new Tone(698, 0.05, ToneShape.Triangle, 0.4) };
                case SoundEvent.PowerUp:
                    return new[] { new Tone(523, 0.06, ToneShape.Sine, 0.45), new Tone(659, 0.06, ToneShape.Sine, 0.45), new Tone(784, 0.10, ToneShape.Sine, 0.5) };
                case SoundEvent.RoundEnd:
                    return new[] { new Tone(523, 0.16, ToneShape.Sine, 0.6), new Tone(392, 0.16, ToneShape.Sine, 0.6), new Tone(294, 0.28, ToneShape.Sine, 0.6) };
                case SoundEvent.DuelWin:
                    return new[] { new Tone(523, 0.12, ToneShape.Square, 0.5), new Tone(659, 0.12, ToneShape.Square, 0.5), new Tone(784, 0.22, ToneShape.Square, 0.5) };
                case SoundEvent.DuelLose:
                    return new[] { new Tone(392, 0.14, ToneShape.Square, 0.5), new Tone(311, 0.14, ToneShape.Square, 0.5), new Tone(233, 0.24, ToneShape.Square, 0.5) };
                case SoundEvent.BadgeUnlock:
                    return new[] { new Tone(784, 0.10, ToneShape.Sine, 0.5), new Tone(988, 0.10, ToneShape.Sine, 0.5), new Tone(1319, 0.20, ToneShape.Sine, 0.55) };
                case SoundEvent.MenuMove:
                    return new[] { new Tone(660, 0.035, ToneShape.Sine, 0.3) };
                case SoundEvent.MenuSelect:
                    return new[] { new Tone(880, 0.045, ToneShape.Sine, 0.45), new Tone(1175, 0.07, ToneShape.Sine, 0.4) };
                case SoundEvent.MenuBack:
                    return new[] { new Tone(587, 0.05, ToneShape.Sine, 0.4), new Tone(440, 0.08, ToneShape.Sine, 0.4) };
                default:
                    return new[] { new Tone(660, 0.05, ToneShape.Sine, 0.4) };
            }
        }

        private static void PlayBytes(byte[] wav)
        {
            try
            {
                using (var stream = new MemoryStream(wav))
                using (var player = new SoundPlayer(stream))
                    player.Play();          // asynchronous, returns immediately
            }
            catch { /* no audio device - sound must never break gameplay */ }
        }

        private static void PlayFile(string path)
        {
            try
            {
                using (var player = new SoundPlayer(path))
                    player.Play();
            }
            catch { /* ignore */ }
        }
    }
}
