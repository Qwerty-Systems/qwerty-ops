using System;

namespace KinectSuite.Core.Multiplayer
{
    /// <summary>
    /// Small, game-agnostic holder for "who's playing and what's the score right now" -
    /// a game page owns one instance of this alongside its existing solo `_score` field
    /// (or replaces it, once fully converted) and asks it who won at the end of a round.
    /// Deliberately has no dependency on any specific game's entities/canvas so the same
    /// class works for every game that opts into multiplayer.
    /// </summary>
    public class MatchState
    {
        public MatchMode Mode { get; }
        public string GameName { get; }

        public int P1Score { get; private set; }
        public int P2Score { get; private set; }

        /// <summary>Display label for P2 - "P2" for local 1v1, "Team B" for team matches.</summary>
        public string P2Label => Mode == MatchMode.TeamTwoVTwo ? "Team B" : "P2";
        public string P1Label => Mode == MatchMode.TeamTwoVTwo ? "Team A (you)" : "P1";

        public MatchState(string gameName, MatchMode mode)
        {
            GameName = gameName;
            Mode = mode;
        }

        public void AddScore(PlayerSlot slot, int points)
        {
            if (slot == PlayerSlot.P1) P1Score += points;
            else P2Score += points;
        }

        /// <summary>In Team mode, P2Score is set directly from whatever the peer instance
        /// reported rather than accumulated locally point-by-point.</summary>
        public void SetPeerScore(int score) => P2Score = score;

        public void Reset()
        {
            P1Score = 0;
            P2Score = 0;
        }

        public PlayerSlot? DetermineWinner()
        {
            if (Mode == MatchMode.Solo) return null;
            if (P1Score == P2Score) return null;
            return P1Score > P2Score ? PlayerSlot.P1 : PlayerSlot.P2;
        }

        public MatchResult ToResult()
        {
            return new MatchResult
            {
                GameName = GameName,
                Mode = Mode,
                P1Score = P1Score,
                P2Score = P2Score,
                Winner = DetermineWinner(),
                CompletedAt = DateTime.Now,
            };
        }

        public string WinnerBannerText()
        {
            if (Mode == MatchMode.Solo) return $"Final score: {P1Score}";
            var winner = DetermineWinner();
            if (winner == null) return $"It's a tie! {P1Score} - {P2Score}";
            string who = winner == PlayerSlot.P1 ? P1Label : P2Label;
            return $"{who} wins! {P1Score} - {P2Score}";
        }
    }
}
