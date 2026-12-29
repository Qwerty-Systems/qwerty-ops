using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KinectSuite.Core;

namespace KinectSuite.Modules
{
    /// <summary>
    /// Read-only dashboard over <see cref="Achievements"/> - level/XP, unlocked badges,
    /// and a per-game high-score leaderboard. Nothing here talks to the Kinect, so it
    /// doesn't implement IModulePage; it just re-reads from disk each time it's shown so
    /// a badge you just unlocked in a game shows up immediately when you navigate here.
    /// </summary>
    public partial class AchievementsPage : UserControl
    {
        public AchievementsPage()
        {
            InitializeComponent();
            Loaded += (s, e) => Refresh();
        }

        private void Refresh()
        {
            LevelText.Text = $"Level {Achievements.Level}";
            var (earned, needed) = Achievements.LevelProgress();
            XpText.Text = $"{earned} / {needed} XP  ·  {Achievements.TotalXp} total";
            double pct = needed > 0 ? System.Math.Min(1.0, (double)earned / needed) : 0;
            XpBarFill.Width = pct * 300; // matches the 300px-wide track this sits inside via HorizontalAlignment=Left

            DuelsText.Text = $"Duels played: {Achievements.DuelsPlayed} ({Achievements.DuelsWon} won)";
            GamesPlayedText.Text = $"Rounds played: {Achievements.LoadAllScores().Count}";
            StreakText.Text = $"🔥 {Achievements.CurrentStreak}-day streak";

            var challenge = Achievements.GetTodayChallenge();
            ChallengeText.Text = challenge.Description;
            ChallengeStatusText.Text = Achievements.IsTodayChallengeComplete()
                ? "Completed today - nice work! Come back tomorrow for a new one."
                : "Not completed yet - +150 bonus XP when you clear it.";

            RebuildBadges();
            RebuildGameSelector();
        }

        private void RebuildBadges()
        {
            BadgesPanel.Children.Clear();
            var unlocked = Achievements.UnlockedBadgeIds;

            foreach (var badge in Achievements.AllBadges)
            {
                bool isUnlocked = unlocked.Contains(badge.Id);

                var tile = new Border
                {
                    Width = 180,
                    Margin = new Thickness(0, 0, 10, 10),
                    Padding = new Thickness(12),
                    CornerRadius = new CornerRadius(8),
                    Background = isUnlocked ? (Brush)FindResource("BgPanelBrush") : new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x22)),
                    BorderBrush = isUnlocked ? (Brush)FindResource("AccentBrush2") : (Brush)FindResource("SubTextBrush"),
                    BorderThickness = new Thickness(isUnlocked ? 1.5 : 1),
                    Opacity = isUnlocked ? 1.0 : 0.55,
                };

                var stack = new StackPanel();
                stack.Children.Add(new TextBlock
                {
                    Text = (isUnlocked ? "🏆 " : "🔒 ") + badge.Name,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                });
                stack.Children.Add(new TextBlock
                {
                    Text = badge.Description,
                    Style = (Style)FindResource("SubHeaderText"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                    FontSize = 12,
                });
                tile.Child = stack;
                BadgesPanel.Children.Add(tile);
            }
        }

        private void RebuildGameSelector()
        {
            var games = Achievements.AllGameNames();
            string previouslySelected = GameSelector.SelectedItem as string;

            GameSelector.ItemsSource = games;
            if (games.Count == 0) { NoScoresText.Visibility = Visibility.Visible; LeaderboardList.Visibility = Visibility.Collapsed; return; }

            NoScoresText.Visibility = Visibility.Collapsed;
            LeaderboardList.Visibility = Visibility.Visible;
            GameSelector.SelectedItem = games.Contains(previouslySelected) ? previouslySelected : games.First();
        }

        private void GameSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            LeaderboardList.Items.Clear();
            if (!(GameSelector.SelectedItem is string game)) return;

            var top = Achievements.TopScores(game, 10);
            int rank = 1;
            foreach (var entry in top)
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var rankText = new TextBlock { Text = $"#{rank}", FontWeight = FontWeights.SemiBold };
                Grid.SetColumn(rankText, 0);

                var nameText = new TextBlock { Text = $"{entry.PlayerName} — {entry.PlayedAt:MMM d, HH:mm}", Style = (Style)FindResource("SubHeaderText") };
                Grid.SetColumn(nameText, 1);

                var scoreText = new TextBlock { Text = entry.Score.ToString(), FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("AccentBrush") };
                Grid.SetColumn(scoreText, 2);

                row.Children.Add(rankText);
                row.Children.Add(nameText);
                row.Children.Add(scoreText);
                LeaderboardList.Items.Add(row);
                rank++;
            }
        }
    }
}
