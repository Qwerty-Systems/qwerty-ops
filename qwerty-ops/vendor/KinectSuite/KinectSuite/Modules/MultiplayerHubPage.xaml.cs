using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core;
using KinectSuite.Core.Multiplayer;

namespace KinectSuite.Modules
{
    public partial class MultiplayerHubPage : UserControl
    {
        public MultiplayerHubPage()
        {
            InitializeComponent();
            Loaded += (s, e) => Refresh();
        }

        private void Refresh()
        {
            LevelText.Text = $"Level {Achievements.Level}";
            DuelsText.Text = $"{Achievements.DuelsPlayed} duels played · {Achievements.DuelsWon} won";
            PeerUrlBox.Text = AppConfig.Get(AppConfig.Keys.MultiplayerPeerUrl, "http://192.168.1.42:8787");
        }

        private void SavePeer_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.MultiplayerPeerUrl, PeerUrlBox.Text.Trim());
            AppConfig.Save();
        }

        private void ViewAchievements_Click(object sender, RoutedEventArgs e) =>
            (Window.GetWindow(this) as MainWindow)?.NavigateToKey("achievements");

        private void WhackSolo_Click(object sender, RoutedEventArgs e) => LaunchWhack(MatchMode.Solo);
        private void WhackOneVOne_Click(object sender, RoutedEventArgs e) => LaunchWhack(MatchMode.OneVOne);
        private void WhackTeam_Click(object sender, RoutedEventArgs e) => LaunchWhack(MatchMode.TeamTwoVTwo);

        private void LaunchWhack(MatchMode mode)
        {
            PendingMatchRequest.Set(mode, PeerUrlBox.Text.Trim());
            (Window.GetWindow(this) as MainWindow)?.NavigateToKey("whackamole");
        }
    }
}
