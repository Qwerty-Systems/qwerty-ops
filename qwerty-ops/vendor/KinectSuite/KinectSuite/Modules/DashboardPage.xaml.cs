using System.Windows;
using System.Windows.Controls;

namespace KinectSuite.Modules
{
    public partial class DashboardPage : UserControl
    {
        public DashboardPage()
        {
            InitializeComponent();
        }

        private void Tile_Dashboard(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("dashboard");
        private void Tile_Skeleton(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("skeleton");
        private void Tile_GestureLab(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("gesturelab");
        private void Tile_Settings(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("settings");
        private void Tile_PointCloud(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("pointcloud");
        private void Tile_Recorder(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("recorder");
        private void Tile_Voice(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("voice");
        private void Tile_Integrations(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("integrations");
        private void Tile_Robotics(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("robotics");
        private void Tile_TvRemote(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("tvremote");
        private void Tile_FruitNinja(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("fruitninja");
        private void Tile_FlappyBird(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("flappybird");
        private void Tile_DangerSurf(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("dangersurf");
        private void Tile_BalloonPop(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("balloonpop");
        private void Tile_SpaceBlaster(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("spaceblaster");
        private void Tile_WhackAMole(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("whackamole");
        private void Tile_SimonSays(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("simonsays");
        private void Tile_Fitness(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("fitness");
        private void Tile_Multiplayer(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("multiplayer");
        private void Tile_Achievements(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("achievements");
        private void Tile_DataExplorer(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("dataexplorer");
        private void Tile_Automation(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NavigateToKey("automation");
    }
}
