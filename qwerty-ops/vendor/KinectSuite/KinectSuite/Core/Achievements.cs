using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace KinectSuite.Core
{
    /// <summary>One completed round's score, for a game's local leaderboard.</summary>
    public class ScoreRecord
    {
        public DateTime PlayedAt { get; set; }
        public string GameName { get; set; }
        public int Score { get; set; }
        public string PlayerName { get; set; }
    }

    /// <summary>A gamification milestone the player can unlock across any game/module in
    /// the suite. Deliberately game-agnostic (keyed on totals tracked by
    /// <see cref="Achievements"/> itself, e.g. total games played, total XP, a specific
    /// game's best score) rather than per-game, so it's trivial to add new badges without
    /// touching every game page.</summary>
    public class Badge
    {
        public string Id;
        public string Name;
        public string Description;
        public Func<AchievementStats, bool> IsUnlocked;
    }

    /// <summary>A rotating daily target - beat it once to claim a one-time XP bonus for
    /// the day. Deterministic per calendar day (not random), so it's the same challenge
    /// for anyone playing that day and doesn't change if you restart the app.</summary>
    public class DailyChallenge
    {
        public string GameName;
        public int TargetScore;
        public string Description => $"Score {TargetScore}+ in {GameName} today";
    }

    /// <summary>Snapshot of cumulative stats a badge's unlock condition is checked against.</summary>
    public class AchievementStats
    {
        public int TotalGamesPlayed;
        public int TotalXp;
        public int Level;
        public int DuelsWon;
        public int DuelsPlayed;
        public int CurrentStreak;
        public Dictionary<string, int> BestScoreByGame = new Dictionary<string, int>();
    }

    /// <summary>
    /// Suite-wide gamification: every game and the fitness tracker report a finished
    /// round's score here via <see cref="RecordScore"/>. This awards XP (levelling the
    /// player up over time, shown on the Achievements page and as a small badge on the
    /// dashboard), keeps a persistent local high-score table per game, and unlocks badges
    /// the first time their condition is met.
    ///
    /// Like <see cref="Fitness.WorkoutHistory"/>, persistence is a plain CSV under
    /// %AppData%\KinectSuite - no JSON/database dependency, easy to hand-inspect or reset
    /// by just deleting the file.
    /// </summary>
    public static class Achievements
    {
        private static string ScoresFilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite", "scores.csv");

        private static string StateFilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite", "achievements_state.csv");

        /// <summary>XP needed to go from level N to N+1 grows a little each level, so early
        /// levels come quickly (feels rewarding right away) and later ones take more play.</summary>
        private const int XpPerLevelBase = 150;

        public static readonly List<Badge> AllBadges = new List<Badge>
        {
            new Badge { Id = "first_game", Name = "First Steps", Description = "Play your first round of anything.",
                IsUnlocked = s => s.TotalGamesPlayed >= 1 },
            new Badge { Id = "ten_games", Name = "Regular", Description = "Play 10 rounds across any games.",
                IsUnlocked = s => s.TotalGamesPlayed >= 10 },
            new Badge { Id = "fifty_games", Name = "Kinect Veteran", Description = "Play 50 rounds across any games.",
                IsUnlocked = s => s.TotalGamesPlayed >= 50 },
            new Badge { Id = "level_5", Name = "Leveling Up", Description = "Reach level 5.",
                IsUnlocked = s => s.Level >= 5 },
            new Badge { Id = "level_10", Name = "High Roller", Description = "Reach level 10.",
                IsUnlocked = s => s.Level >= 10 },
            new Badge { Id = "first_duel", Name = "Challenger", Description = "Finish your first 1v1 or Team duel.",
                IsUnlocked = s => s.DuelsPlayed >= 1 },
            new Badge { Id = "five_duel_wins", Name = "Duelist", Description = "Win 5 head-to-head duels.",
                IsUnlocked = s => s.DuelsWon >= 5 },
            new Badge { Id = "whackamole_150", Name = "Mole Master", Description = "Score 150+ in Whack-a-Mole.",
                IsUnlocked = s => s.BestScoreByGame.TryGetValue("Whack-a-Mole", out var v) && v >= 150 },
            new Badge { Id = "fruitninja_100", Name = "Fruit Slayer", Description = "Score 100+ in Fruit Ninja.",
                IsUnlocked = s => s.BestScoreByGame.TryGetValue("Fruit Ninja", out var v) && v >= 100 },
            new Badge { Id = "flappybird_20", Name = "Wings", Description = "Score 20+ in Flappy Bird.",
                IsUnlocked = s => s.BestScoreByGame.TryGetValue("Flappy Bird", out var v) && v >= 20 },
            new Badge { Id = "spaceblaster_200", Name = "Ace Pilot", Description = "Score 200+ in Space Blaster.",
                IsUnlocked = s => s.BestScoreByGame.TryGetValue("Space Blaster", out var v) && v >= 200 },
            new Badge { Id = "simonsays_10", Name = "Sharp Memory", Description = "Reach round 10 in Simon Says.",
                IsUnlocked = s => s.BestScoreByGame.TryGetValue("Simon Says", out var v) && v >= 10 },
            new Badge { Id = "dangersurf_500", Name = "Long Haul", Description = "Travel 500m+ in Danger Surf.",
                IsUnlocked = s => s.BestScoreByGame.TryGetValue("Danger Surf", out var v) && v >= 500 },
            new Badge { Id = "streak_3", Name = "Getting Consistent", Description = "Play on 3 days in a row.",
                IsUnlocked = s => s.CurrentStreak >= 3 },
            new Badge { Id = "streak_7", Name = "Weekly Habit", Description = "Play on 7 days in a row.",
                IsUnlocked = s => s.CurrentStreak >= 7 },
        };

        /// <summary>Candidate pool for the rotating daily challenge - one is picked
        /// deterministically per calendar day in <see cref="GetTodayChallenge"/>.</summary>
        private static readonly List<DailyChallenge> DailyChallengePool = new List<DailyChallenge>
        {
            new DailyChallenge { GameName = "Whack-a-Mole", TargetScore = 80 },
            new DailyChallenge { GameName = "Fruit Ninja", TargetScore = 60 },
            new DailyChallenge { GameName = "Flappy Bird", TargetScore = 10 },
            new DailyChallenge { GameName = "Space Blaster", TargetScore = 120 },
            new DailyChallenge { GameName = "Simon Says", TargetScore = 6 },
            new DailyChallenge { GameName = "Danger Surf", TargetScore = 200 },
        };

        private const int DailyChallengeBonusXp = 150;

        /// <summary>Today's challenge - same for every session on the same calendar day,
        /// picked without needing any stored state (just today's date modulo the pool
        /// size), so there's nothing to reset at midnight.</summary>
        public static DailyChallenge GetTodayChallenge()
        {
            int index = (int)((long)DateTime.Today.ToOADate() % DailyChallengePool.Count);
            return DailyChallengePool[Math.Abs(index)];
        }

        public static bool IsTodayChallengeComplete()
        {
            EnsureStateLoaded();
            return _lastChallengeCompletedDate.HasValue && _lastChallengeCompletedDate.Value.Date == DateTime.Today;
        }

        // ---- XP / level / streak state -----------------------------------------------

        private static int _totalXp;
        private static int _duelsWon;
        private static int _duelsPlayed;
        private static int _currentStreak;
        private static DateTime? _lastPlayedDate;
        private static DateTime? _lastChallengeCompletedDate;
        private static HashSet<string> _unlockedBadgeIds;
        private static bool _stateLoaded;

        public static int TotalXp { get { EnsureStateLoaded(); return _totalXp; } }
        public static int Level { get { EnsureStateLoaded(); return LevelForXp(_totalXp); } }
        public static int DuelsWon { get { EnsureStateLoaded(); return _duelsWon; } }
        public static int DuelsPlayed { get { EnsureStateLoaded(); return _duelsPlayed; } }
        public static int CurrentStreak { get { EnsureStateLoaded(); return _currentStreak; } }

        /// <summary>XP earned so far within the current level, and how much the level needs
        /// in total - handy for drawing a progress bar.</summary>
        public static (int earned, int needed) LevelProgress()
        {
            EnsureStateLoaded();
            int level = LevelForXp(_totalXp);
            int xpAtLevelStart = XpForLevel(level);
            int xpAtNextLevel = XpForLevel(level + 1);
            return (_totalXp - xpAtLevelStart, xpAtNextLevel - xpAtLevelStart);
        }

        private static int XpForLevel(int level)
        {
            // Triangular growth: level N needs sum(1..N) * base XP - each level costs a
            // little more than the last.
            int n = Math.Max(0, level);
            return XpPerLevelBase * n * (n + 1) / 2;
        }

        private static int LevelForXp(int xp)
        {
            int level = 0;
            while (XpForLevel(level + 1) <= xp) level++;
            return level;
        }

        /// <summary>Advances the play streak based on today's date vs the last day
        /// anything was recorded - +1 if you last played yesterday, unchanged if you've
        /// already played today, reset to 1 if there's a gap of 2+ days (or this is the
        /// very first round ever).</summary>
        private static void UpdateStreak()
        {
            var today = DateTime.Today;
            if (_lastPlayedDate == null)
            {
                _currentStreak = 1;
            }
            else if (_lastPlayedDate.Value.Date == today)
            {
                // already played today - streak doesn't change again until tomorrow
            }
            else if (_lastPlayedDate.Value.Date == today.AddDays(-1))
            {
                _currentStreak++;
            }
            else
            {
                _currentStreak = 1;
            }
            _lastPlayedDate = today;
        }

        /// <summary>
        /// Call when a round of any game (or a fitness session) finishes. Awards XP scaled
        /// to the score, records the round to the per-game leaderboard, updates duel
        /// win/loss counters for multiplayer rounds, and returns any badges newly unlocked
        /// by this specific call - the caller can pop a toast/banner for those.
        /// </summary>
        /// <param name="gameName">Display name shown on the Achievements leaderboard, e.g. "Whack-a-Mole".</param>
        /// <param name="score">The round's score (or distance/round-reached/reps - whatever that game's "higher is better" number is).</param>
        /// <param name="isDuel">True if this came from a 1v1 or Team match, not a solo run.</param>
        /// <param name="won">Only meaningful when <paramref name="isDuel"/> is true.</param>
        public static List<Badge> RecordScore(string gameName, int score, bool isDuel = false, bool? won = null)
        {
            EnsureStateLoaded();

            string playerName = AppConfig.Get(AppConfig.Keys.PlayerDisplayName, "Player");
            SaveScoreRow(new ScoreRecord { PlayedAt = DateTime.Now, GameName = gameName, Score = Math.Max(0, score), PlayerName = playerName });

            // Every round is worth a flat participation amount plus a score-scaled bonus,
            // so short/low-scoring rounds still feel like they counted, but a genuinely
            // great round earns meaningfully more.
            int xpGain = 10 + Math.Min(200, score / 2);
            _totalXp += xpGain;

            UpdateStreak();

            var todayChallenge = GetTodayChallenge();
            bool challengeMet = string.Equals(gameName, todayChallenge.GameName, StringComparison.OrdinalIgnoreCase)
                && score >= todayChallenge.TargetScore;
            if (challengeMet && !IsTodayChallengeComplete())
            {
                _totalXp += DailyChallengeBonusXp;
                _lastChallengeCompletedDate = DateTime.Today;
            }

            if (isDuel)
            {
                _duelsPlayed++;
                if (won == true) _duelsWon++;
            }

            var stats = BuildStats();
            var newlyUnlocked = new List<Badge>();
            foreach (var badge in AllBadges)
            {
                if (_unlockedBadgeIds.Contains(badge.Id)) continue;
                if (badge.IsUnlocked(stats))
                {
                    _unlockedBadgeIds.Add(badge.Id);
                    newlyUnlocked.Add(badge);
                }
            }

            SaveState();
            return newlyUnlocked;
        }

        public static IReadOnlyCollection<string> UnlockedBadgeIds { get { EnsureStateLoaded(); return _unlockedBadgeIds; } }

        public static List<ScoreRecord> LoadAllScores()
        {
            var result = new List<ScoreRecord>();
            if (!File.Exists(ScoresFilePath)) return result;

            var lines = File.ReadAllLines(ScoresFilePath);
            for (int i = 1; i < lines.Length; i++) // skip header
            {
                var parts = lines[i].Split(',');
                if (parts.Length < 4) continue;
                try
                {
                    result.Add(new ScoreRecord
                    {
                        PlayedAt = DateTime.Parse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        GameName = Unescape(parts[1]),
                        Score = int.Parse(parts[2], CultureInfo.InvariantCulture),
                        PlayerName = Unescape(parts[3]),
                    });
                }
                catch { /* skip malformed row */ }
            }
            return result;
        }

        /// <summary>Top N scores for one game, highest first - what the Achievements page's
        /// per-game leaderboard tab shows.</summary>
        public static List<ScoreRecord> TopScores(string gameName, int count = 10)
        {
            return LoadAllScores()
                .Where(r => string.Equals(r.GameName, gameName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Score)
                .Take(count)
                .ToList();
        }

        public static List<string> AllGameNames()
        {
            return LoadAllScores().Select(r => r.GameName).Distinct().OrderBy(n => n).ToList();
        }

        private static AchievementStats BuildStats()
        {
            var scores = LoadAllScores();
            var best = new Dictionary<string, int>();
            foreach (var s in scores)
            {
                if (!best.TryGetValue(s.GameName, out var cur) || s.Score > cur) best[s.GameName] = s.Score;
            }

            return new AchievementStats
            {
                TotalGamesPlayed = scores.Count,
                TotalXp = _totalXp,
                Level = LevelForXp(_totalXp),
                DuelsWon = _duelsWon,
                DuelsPlayed = _duelsPlayed,
                CurrentStreak = _currentStreak,
                BestScoreByGame = best,
            };
        }

        private static void SaveScoreRow(ScoreRecord record)
        {
            var dir = Path.GetDirectoryName(ScoresFilePath);
            if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            bool writeHeader = !File.Exists(ScoresFilePath);
            using (var writer = new StreamWriter(ScoresFilePath, append: true))
            {
                if (writeHeader) writer.WriteLine("PlayedAt,GameName,Score,PlayerName");
                writer.WriteLine(string.Join(",",
                    record.PlayedAt.ToString("o", CultureInfo.InvariantCulture),
                    Escape(record.GameName),
                    record.Score,
                    Escape(record.PlayerName)));
            }
        }

        private static void EnsureStateLoaded()
        {
            if (_stateLoaded) return;
            _stateLoaded = true;
            _unlockedBadgeIds = new HashSet<string>();
            _totalXp = 0;
            _duelsWon = 0;
            _duelsPlayed = 0;
            _currentStreak = 0;
            _lastPlayedDate = null;
            _lastChallengeCompletedDate = null;

            if (!File.Exists(StateFilePath)) return;

            foreach (var line in File.ReadAllLines(StateFilePath))
            {
                var parts = line.Split(',');
                if (parts.Length < 2) continue;
                switch (parts[0])
                {
                    case "xp": int.TryParse(parts[1], out _totalXp); break;
                    case "duelsWon": int.TryParse(parts[1], out _duelsWon); break;
                    case "duelsPlayed": int.TryParse(parts[1], out _duelsPlayed); break;
                    case "streak": int.TryParse(parts[1], out _currentStreak); break;
                    case "lastPlayed":
                        if (DateTime.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lp)) _lastPlayedDate = lp;
                        break;
                    case "lastChallenge":
                        if (DateTime.TryParse(parts[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lc)) _lastChallengeCompletedDate = lc;
                        break;
                    case "badge": _unlockedBadgeIds.Add(parts[1]); break;
                }
            }
        }

        private static void SaveState()
        {
            var dir = Path.GetDirectoryName(StateFilePath);
            if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            using (var writer = new StreamWriter(StateFilePath, append: false))
            {
                writer.WriteLine($"xp,{_totalXp}");
                writer.WriteLine($"duelsWon,{_duelsWon}");
                writer.WriteLine($"duelsPlayed,{_duelsPlayed}");
                writer.WriteLine($"streak,{_currentStreak}");
                if (_lastPlayedDate.HasValue) writer.WriteLine($"lastPlayed,{_lastPlayedDate.Value:o}");
                if (_lastChallengeCompletedDate.HasValue) writer.WriteLine($"lastChallenge,{_lastChallengeCompletedDate.Value:o}");
                foreach (var id in _unlockedBadgeIds)
                    writer.WriteLine($"badge,{id}");
            }
        }

        private static string Escape(string s) => (s ?? "").Replace(",", ";");
        private static string Unescape(string s) => (s ?? "").Replace(";", ",");
    }
}
