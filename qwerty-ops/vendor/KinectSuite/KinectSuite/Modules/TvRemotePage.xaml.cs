using System;
using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core;
using KinectSuite.Core.Networking;
using Microsoft.Kinect;

namespace KinectSuite.Modules
{
    public partial class TvRemotePage : UserControl, IModulePage
    {
        private readonly GestureEngine _gestures = new GestureEngine();
        private SkeletonPoint? _lastHandPos;

        public TvRemotePage()
        {
            InitializeComponent();
            TvIpBox.Text = AppConfig.Get(AppConfig.Keys.TvIpAddress, "192.168.1.");
            _gestures.GestureRecognized += OnGesture;

            IntegrationsHub.Tv.PairingPromptShown += (s, m) => Dispatcher.Invoke(() => PairingNote.Text = m);
            IntegrationsHub.Tv.ConnectedAndRegistered += (s, e) => Dispatcher.Invoke(() =>
            {
                TvStatus.Text = "Connected & paired";
                PairingNote.Text = "";
                AppConfig.Set(AppConfig.Keys.TvClientKey, IntegrationsHub.Tv.ClientKey ?? "");
                AppConfig.Save();
                Log("Paired with TV successfully.");
            });
            IntegrationsHub.Tv.ConnectionError += (s, m) => Dispatcher.Invoke(() => { TvStatus.Text = "Error"; Log("Error: " + m); });
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
        }

        private async void Connect_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.TvIpAddress, TvIpBox.Text);
            AppConfig.Save();

            TvStatus.Text = "Connecting...";
            string savedKey = AppConfig.Get(AppConfig.Keys.TvClientKey, "");
            bool ok = await IntegrationsHub.Tv.ConnectAsync(TvIpBox.Text, string.IsNullOrEmpty(savedKey) ? null : savedKey);
            if (!ok) TvStatus.Text = "Failed to connect";
        }

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            var skeleton = KinectManager.PrimarySkeleton(e.Skeletons);
            if (skeleton == null) return;

            _gestures.Update(skeleton);

            if (GestureControlCheck.IsChecked != true || !IntegrationsHub.Tv.HasPointerControl) return;

            if (SkeletonMath.TryGetPosition(skeleton, JointType.HandRight, out var pos))
            {
                if (_lastHandPos.HasValue)
                {
                    double dx = (pos.X - _lastHandPos.Value.X) * 1400; // scale meters -> TV pointer pixels
                    double dy = (_lastHandPos.Value.Y - pos.Y) * 1400;
                    if (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5)
                        _ = IntegrationsHub.Tv.MovePointerAsync(dx, dy);
                }
                _lastHandPos = pos;
            }
        }

        private void OnGesture(object sender, GestureEventArgs e)
        {
            if (GestureControlCheck.IsChecked != true || !IntegrationsHub.Tv.IsConnected) return;

            Dispatcher.Invoke(async () =>
            {
                switch (e.Type)
                {
                    case GestureType.PushForward:
                        await IntegrationsHub.Tv.ClickAsync();
                        Log("Click");
                        break;
                    case GestureType.Jump:
                        await IntegrationsHub.Tv.SendButtonAsync("HOME");
                        Log("Home");
                        break;
                    case GestureType.Crouch:
                        await IntegrationsHub.Tv.SendButtonAsync("BACK");
                        Log("Back");
                        break;
                    case GestureType.SwipeUp:
                        await IntegrationsHub.Tv.VolumeUpAsync();
                        Log("Volume +");
                        break;
                    case GestureType.SwipeDown:
                        await IntegrationsHub.Tv.VolumeDownAsync();
                        Log("Volume -");
                        break;
                    case GestureType.SwipeRight:
                        await IntegrationsHub.Tv.ChannelUpAsync();
                        Log("Channel +");
                        break;
                    case GestureType.SwipeLeft:
                        await IntegrationsHub.Tv.ChannelDownAsync();
                        Log("Channel -");
                        break;
                }
            });
        }

        private void Log(string text)
        {
            ActivityLog.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
            while (ActivityLog.Items.Count > 100) ActivityLog.Items.RemoveAt(ActivityLog.Items.Count - 1);
        }

        private void VolUp_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.VolumeUpAsync();
        private void VolDown_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.VolumeDownAsync();
        private void Mute_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.SetMuteAsync(true);
        private void ChUp_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.ChannelUpAsync();
        private void ChDown_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.ChannelDownAsync();
        private void Home_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.SendButtonAsync("HOME");
        private void Back_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.SendButtonAsync("BACK");
        private void PowerOff_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.TurnOffAsync();
        private void LaunchNetflix_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.LaunchAppAsync("netflix");
        private void LaunchYouTube_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.LaunchAppAsync("youtube.leanback.v4");
        private void LaunchPrime_Click(object sender, RoutedEventArgs e) => _ = IntegrationsHub.Tv.LaunchAppAsync("amazon");
    }
}
