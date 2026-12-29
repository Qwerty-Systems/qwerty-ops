using System;

namespace KinectSuite.Core.Multiplayer
{
    /// <summary>Which half of the play area a local player has been assigned to.
    /// The Kinect for Xbox 360 sensor tracks at most two skeletons fully at once, so
    /// local head-to-head play tops out at two people in front of one sensor.</summary>
    public enum PlayerSlot
    {
        P1,
        P2
    }

    /// <summary>
    /// How a game round is being scored.
    ///   Solo         - one player, high score only, same as the suite has always worked.
    ///   OneVOne      - two people in front of the *same* sensor, split left/right,
    ///                  racing for the higher score in one shared round.
    ///   TeamTwoVTwo  - two 1v1 duels running on two separate KinectSuite instances/PCs
    ///                  (each with its own sensor), combined into a Team A vs Team B
    ///                  result over the network. See <see cref="TeamMatchClient"/> and
    ///                  docs/MULTIPLAYER.md - there is no way to track four people with
    ///                  a single Kinect v1 sensor, so "2v2" is implemented as two paired
    ///                  1v1 matches rather than four skeletons on one sensor.
    /// </summary>
    public enum MatchMode
    {
        Solo,
        OneVOne,
        TeamTwoVTwo
    }

    /// <summary>Final outcome of one local match, independent of which game produced it -
    /// this is what gets shown in the post-game banner, recorded to Achievements, and
    /// (in Team mode) published for a peer instance to pick up.</summary>
    public class MatchResult
    {
        public string GameName { get; set; }
        public MatchMode Mode { get; set; }
        public int P1Score { get; set; }
        public int P2Score { get; set; }
        public PlayerSlot? Winner { get; set; } // null = solo run or a tie
        public DateTime CompletedAt { get; set; } = DateTime.Now;

        /// <summary>Minimal hand-rolled JSON, matching the style used by
        /// <see cref="SkeletonSnapshot.ToJson"/> - keeps the project dependency-free.</summary>
        public string ToJson()
        {
            return "{" +
                $"\"gameName\":\"{Escape(GameName)}\"," +
                $"\"mode\":\"{Mode}\"," +
                $"\"p1Score\":{P1Score}," +
                $"\"p2Score\":{P2Score}," +
                $"\"winner\":{(Winner.HasValue ? $"\"{Winner}\"" : "null")}," +
                $"\"completedAt\":\"{CompletedAt:o}\"" +
                "}";
        }

        private static string Escape(string s) => (s ?? "").Replace("\"", "'");
    }
}
