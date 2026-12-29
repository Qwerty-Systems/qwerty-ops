using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core;

namespace KinectSuite.Modules
{
    public partial class SettingsPage : UserControl, IModulePage
    {
        public SettingsPage()
        {
            InitializeComponent();
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            var sensor = KinectManager.Instance.Sensor;
            if (sensor != null)
            {
                ElevationSlider.Value = sensor.ElevationAngle;
            }
            NearModeCheck.IsEnabled = KinectManager.Instance.NearModeSupported;
            if (!KinectManager.Instance.NearModeSupported)
                NearModeNote.Text = "Near mode is not supported by the sensor currently connected (this is expected on the original Kinect for Xbox 360 sensor).";

            PlayerNameBox.Text = AppConfig.Get(AppConfig.Keys.PlayerDisplayName, "Player");
            SoundEffectsCheck.IsChecked = Core.Audio.SoundManager.Enabled;
            SoundVolumeSlider.Value = Core.Audio.SoundManager.Volume;
            UpdateSoundVolumeText();
            MirrorModeCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.MirrorModeEnabled, true);
        }

        public void OnDeactivated() { }

        private void SoundEffects_Changed(object sender, RoutedEventArgs e) => Core.Audio.SoundManager.Enabled = SoundEffectsCheck.IsChecked == true;

        private void SoundVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized) return;      // ignore the pre-load coercion pass (see docs/TROUBLESHOOTING.md §1.1)

            Core.Audio.SoundManager.Volume = SoundVolumeSlider.Value;
            Core.Audio.SoundManager.InvalidateCache();   // the level is baked into the rendered samples
            UpdateSoundVolumeText();
        }

        private void UpdateSoundVolumeText() =>
            SoundVolumeText.Text = $"{SoundVolumeSlider.Value * 100:0}%";

        /// <summary>Plays a couple of effects so you can confirm the PC's audio path actually
        /// reaches the speakers - the whole point of replacing the old system sounds.</summary>
        private void TestSound_Click(object sender, RoutedEventArgs e)
        {
            Core.Audio.SoundManager.Play(Core.Audio.SoundEvent.Hit);
            Core.Audio.SoundManager.Play(Core.Audio.SoundEvent.Score);
        }

        private void MirrorMode_Changed(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.MirrorModeEnabled, MirrorModeCheck.IsChecked == true);
            AppConfig.Save();
        }

        private void PlayerName_Changed(object sender, TextChangedEventArgs e)
        {
            string name = string.IsNullOrWhiteSpace(PlayerNameBox.Text) ? "Player" : PlayerNameBox.Text.Trim();
            AppConfig.Set(AppConfig.Keys.PlayerDisplayName, name);
            AppConfig.Save();
        }

        private void Elevation_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ElevationLabel == null) return;
            int degrees = (int)e.NewValue;
            ElevationLabel.Text = $"Elevation: {degrees} degrees";
            KinectManager.Instance.SetElevationAngle(degrees);
        }

        private void SeatedMode_Changed(object sender, RoutedEventArgs e)
        {
            KinectManager.Instance.SetSeatedMode(SeatedCheck.IsChecked == true);
        }

        private void NearMode_Changed(object sender, RoutedEventArgs e)
        {
            KinectManager.Instance.SetNearMode(NearModeCheck.IsChecked == true);
        }
    }
}
