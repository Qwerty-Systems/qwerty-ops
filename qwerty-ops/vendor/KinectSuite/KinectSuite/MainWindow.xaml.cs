using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using KinectSuite.Core;
using KinectSuite.Modules;
using KinectSuite.Games.FruitNinja;
using KinectSuite.Games.FlappyBird;
using KinectSuite.Games.DangerSurf;
using KinectSuite.Games.BalloonPop;
using KinectSuite.Games.SpaceBlaster;
using KinectSuite.Games.WhackAMole;
using KinectSuite.Games.SimonSays;
using KinectSuite.Fitness;
using Microsoft.Kinect;

namespace KinectSuite
{
    public partial class MainWindow : Window
    {
        private readonly Dictionary<Type, FrameworkElement> _pageCache = new Dictionary<Type, FrameworkElement>();
        private FrameworkElement _currentPage;

        public MainWindow()
        {
            InitializeComponent();

            KinectManager.Instance.StatusChanged += (s, status) => Dispatcher.Invoke(() => UpdateStatus(status));
            UpdateStatus(KinectManager.Instance.TryStart() ? KinectStatus.Connected : KinectStatus.Disconnected);

            Navigate<DashboardPage>();

            // Resume the hands-free assistant if it was on when the app last closed.
            if (Core.AppConfig.GetBool(Core.AppConfig.Keys.VoiceAssistantMode, false) && Core.AppConfig.GetBool(Core.AppConfig.Keys.AiEnabled, false))
            {
                EnsureVoicePage();
                Core.Voice.VoiceMode.StartAssistant();
            }

            Core.Ai.ApprovalBroker.Instance.Requested += r => Dispatcher.BeginInvoke(new Action(RefreshApprovalBar));
            Core.Ai.ApprovalBroker.Instance.Resolved += r => Dispatcher.BeginInvoke(new Action(RefreshApprovalBar));

            Closed += (s, e) =>
            {
                Core.Ai.AgentService.Instance.Stop();
                Core.Networking.IntegrationsHub.Mcp.Stop();
                KinectManager.Instance.Stop();
                Core.Networking.EventBus.Instance.Stop();
                Core.Networking.IntegrationsHub.Ros.Disconnect();
                Core.Networking.IntegrationsHub.RabbitMq.Disconnect();
                _ = Core.Networking.IntegrationsHub.Mqtt.DisconnectAsync();
                Core.Networking.IntegrationsHub.Api.Stop();
                Core.Networking.IntegrationsHub.Serial.Close();
                Core.Networking.IntegrationsHub.Tv.Disconnect();
            };
        }

        private void UpdateStatus(KinectStatus status)
        {
            switch (status)
            {
                case KinectStatus.Connected:
                    StatusDot.Fill = (Brush)FindResource("AccentBrush2");
                    StatusText.Text = "Kinect connected";
                    break;
                case KinectStatus.Disconnected:
                    StatusDot.Fill = (Brush)FindResource("DangerBrush");
                    StatusText.Text = "No sensor found";
                    break;
                case KinectStatus.NotPowered:
                    StatusDot.Fill = (Brush)FindResource("DangerBrush");
                    StatusText.Text = "Sensor needs external power";
                    break;
                default:
                    StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xF2, 0xB6, 0x00));
                    StatusText.Text = status.ToString();
                    break;
            }
        }

        /// <summary>The Voice Control page holds the configured phrase bindings; make sure it exists (it is
        /// normally created lazily on first visit) before the hands-free assistant needs them.</summary>
        public void EnsureVoicePage()
        {
            if (!_pageCache.ContainsKey(typeof(VoiceControlPage))) _pageCache[typeof(VoiceControlPage)] = new VoiceControlPage();
        }

        private void RefreshApprovalBar()
        {
            var pending = Core.Ai.ApprovalBroker.Instance.Pending;
            if (pending.Count == 0) { ApprovalBar.Visibility = Visibility.Collapsed; return; }

            Core.Ai.ApprovalRequest oldest = pending[0];
            foreach (var r in pending) if (r.Created < oldest.Created) oldest = r;
            ApprovalText.Text = oldest.Summary + (pending.Count > 1 ? "   (+" + (pending.Count - 1) + " more waiting)" : "");
            ApprovalBar.Visibility = Visibility.Visible;
        }

        private void ApprovalApprove_Click(object sender, RoutedEventArgs e) => Core.Ai.ApprovalBroker.Instance.ResolveOldest(true);
        private void ApprovalDeny_Click(object sender, RoutedEventArgs e) => Core.Ai.ApprovalBroker.Instance.ResolveOldest(false);

        private void ReconnectButton_Click(object sender, RoutedEventArgs e)
        {
            KinectManager.Instance.EnsureStarted();
        }

        private void Navigate<TPage>() where TPage : FrameworkElement, new()
        {
            if (_currentPage is IModulePage oldModule) oldModule.OnDeactivated();

            if (!_pageCache.TryGetValue(typeof(TPage), out var page))
            {
                page = new TPage();
                _pageCache[typeof(TPage)] = page;
            }

            _currentPage = page;
            ContentHost.Content = page;

            if (page is IModulePage newModule) newModule.OnActivated();
        }

        /// <summary>Allows child pages (e.g. Dashboard tiles) to request navigation without
        /// each page needing a reference to every other page type.</summary>
        public void NavigateToKey(string key)
        {
            switch (key)
            {
                case "dashboard": Navigate<DashboardPage>(); break;
                case "skeleton": Navigate<SkeletonViewerPage>(); break;
                case "gesturelab": Navigate<GestureLabPage>(); break;
                case "pointcloud": Navigate<PointCloudViewerPage>(); break;
                case "recorder": Navigate<RecorderPage>(); break;
                case "voice": Navigate<VoiceControlPage>(); break;
                case "settings": Navigate<SettingsPage>(); break;
                case "integrations": Navigate<IntegrationsSettingsPage>(); break;
                case "agent": Navigate<AgentPage>(); break;
                case "robotics": Navigate<RoboticsHubPage>(); break;
                case "tvremote": Navigate<TvRemotePage>(); break;
                case "fruitninja": Navigate<FruitNinjaPage>(); break;
                case "flappybird": Navigate<FlappyBirdPage>(); break;
                case "dangersurf": Navigate<DangerSurfPage>(); break;
                case "balloonpop": Navigate<BalloonPopPage>(); break;
                case "spaceblaster": Navigate<SpaceBlasterPage>(); break;
                case "whackamole": Navigate<WhackAMolePage>(); break;
                case "simonsays": Navigate<SimonSaysPage>(); break;
                case "fitness": Navigate<FitnessTrackerPage>(); break;
                case "multiplayer": Navigate<MultiplayerHubPage>(); break;
                case "achievements": Navigate<AchievementsPage>(); break;
                case "dataexplorer": Navigate<DataExplorerPage>(); break;
                case "automation": Navigate<AutomationPage>(); break;
            }
        }

        private void Nav_Dashboard(object sender, RoutedEventArgs e) => Navigate<DashboardPage>();
        private void Nav_Skeleton(object sender, RoutedEventArgs e) => Navigate<SkeletonViewerPage>();
        private void Nav_GestureLab(object sender, RoutedEventArgs e) => Navigate<GestureLabPage>();
        private void Nav_PointCloud(object sender, RoutedEventArgs e) => Navigate<PointCloudViewerPage>();
        private void Nav_Recorder(object sender, RoutedEventArgs e) => Navigate<RecorderPage>();
        private void Nav_Voice(object sender, RoutedEventArgs e) => Navigate<VoiceControlPage>();
        private void Nav_Settings(object sender, RoutedEventArgs e) => Navigate<SettingsPage>();
        private void Nav_Integrations(object sender, RoutedEventArgs e) => Navigate<IntegrationsSettingsPage>();
        private void Nav_Agent(object sender, RoutedEventArgs e) => Navigate<AgentPage>();
        private void Nav_Robotics(object sender, RoutedEventArgs e) => Navigate<RoboticsHubPage>();
        private void Nav_TvRemote(object sender, RoutedEventArgs e) => Navigate<TvRemotePage>();
        private void Nav_FruitNinja(object sender, RoutedEventArgs e) => Navigate<FruitNinjaPage>();
        private void Nav_FlappyBird(object sender, RoutedEventArgs e) => Navigate<FlappyBirdPage>();
        private void Nav_DangerSurf(object sender, RoutedEventArgs e) => Navigate<DangerSurfPage>();
        private void Nav_BalloonPop(object sender, RoutedEventArgs e) => Navigate<BalloonPopPage>();
        private void Nav_SpaceBlaster(object sender, RoutedEventArgs e) => Navigate<SpaceBlasterPage>();
        private void Nav_WhackAMole(object sender, RoutedEventArgs e) => Navigate<WhackAMolePage>();
        private void Nav_SimonSays(object sender, RoutedEventArgs e) => Navigate<SimonSaysPage>();
        private void Nav_Fitness(object sender, RoutedEventArgs e) => Navigate<FitnessTrackerPage>();
        private void Nav_Multiplayer(object sender, RoutedEventArgs e) => Navigate<MultiplayerHubPage>();
        private void Nav_Achievements(object sender, RoutedEventArgs e) => Navigate<AchievementsPage>();
        private void Nav_DataExplorer(object sender, RoutedEventArgs e) => Navigate<DataExplorerPage>();
        private void Nav_Automation(object sender, RoutedEventArgs e) => Navigate<AutomationPage>();
    }
}
