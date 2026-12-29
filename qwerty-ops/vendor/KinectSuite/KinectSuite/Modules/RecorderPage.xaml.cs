using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KinectSuite.Core;
using KinectSuite.Core.Networking;
using KinectSuite.Core.Recording;
using Microsoft.Kinect;

namespace KinectSuite.Modules
{
    public partial class RecorderPage : UserControl, IModulePage
    {
        private static readonly JointType[][] Bones =
        {
            new[] { JointType.Head, JointType.ShoulderCenter },
            new[] { JointType.ShoulderCenter, JointType.ShoulderLeft },
            new[] { JointType.ShoulderCenter, JointType.ShoulderRight },
            new[] { JointType.ShoulderCenter, JointType.Spine },
            new[] { JointType.Spine, JointType.HipCenter },
            new[] { JointType.HipCenter, JointType.HipLeft },
            new[] { JointType.HipCenter, JointType.HipRight },
            new[] { JointType.ShoulderLeft, JointType.ElbowLeft },
            new[] { JointType.ElbowLeft, JointType.WristLeft },
            new[] { JointType.WristLeft, JointType.HandLeft },
            new[] { JointType.ShoulderRight, JointType.ElbowRight },
            new[] { JointType.ElbowRight, JointType.WristRight },
            new[] { JointType.WristRight, JointType.HandRight },
            new[] { JointType.HipLeft, JointType.KneeLeft },
            new[] { JointType.KneeLeft, JointType.AnkleLeft },
            new[] { JointType.HipRight, JointType.KneeRight },
            new[] { JointType.KneeRight, JointType.AnkleRight },
        };

        private readonly SessionRecorder _recorder = new SessionRecorder();
        private readonly SessionPlayer _player = new SessionPlayer();

        public RecorderPage()
        {
            InitializeComponent();
            RefreshList();
            _player.FrameReady += (s, snap) => Dispatcher.Invoke(() => DrawSnapshot(snap));
            _player.PlaybackFinished += (s, e) => Dispatcher.Invoke(() => PlaybackStatus.Text = "Playback finished.");
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            EventBus.Instance.SkeletonSnapshotReady += OnLiveSnapshot;
        }

        public void OnDeactivated()
        {
            EventBus.Instance.SkeletonSnapshotReady -= OnLiveSnapshot;
        }

        private void OnLiveSnapshot(object sender, SkeletonSnapshot snap)
        {
            if (_recorder.IsRecording)
                Dispatcher.Invoke(() =>
                {
                    RecordStatus.Text = $"Recording... {_recorder.FramesRecorded} frames";
                    DrawSnapshot(snap);
                });
        }

        private void RecordButton_Click(object sender, RoutedEventArgs e)
        {
            if (_recorder.IsRecording)
            {
                _recorder.Stop();
                RecordButton.Content = "Start Recording";
                RecordStatus.Text = $"Saved: {System.IO.Path.GetFileName(_recorder.FilePath)} ({_recorder.FramesRecorded} frames)";
                RefreshList();
            }
            else
            {
                EventBus.Instance.Start();
                if (_recorder.Start(SessionNameBox.Text))
                {
                    RecordButton.Content = "Stop Recording";
                    RecordStatus.Text = "Recording...";
                }
            }
        }

        private void RefreshList()
        {
            RecordingsList.ItemsSource = SessionRecorder.ListRecordings().Select(System.IO.Path.GetFileName).OrderByDescending(n => n).ToList();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshList();

        private void RecordingsList_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            var fileName = RecordingsList.SelectedItem as string;
            if (fileName == null) return;
            string path = System.IO.Path.Combine(SessionRecorder.RecordingsDirectory, fileName);
            PlaybackStatus.Text = "Playing " + fileName;
            _player.Play(path, LoopCheck.IsChecked == true);
        }

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            _player.Stop();
            PlaybackStatus.Text = "Stopped.";
        }

        private void DrawSnapshot(SkeletonSnapshot snap)
        {
            PreviewCanvas.Children.Clear();
            double w = PreviewCanvas.ActualWidth > 0 ? PreviewCanvas.ActualWidth : 700;
            double h = PreviewCanvas.ActualHeight > 0 ? PreviewCanvas.ActualHeight : 500;
            double scale = Math.Min(w, h) * 0.9;

            Point Project(SkeletonPoint p) => new Point(w / 2 + p.X * scale, h * 0.85 - p.Y * scale);

            foreach (var bone in Bones)
            {
                if (!snap.Joints.TryGetValue(bone[0], out var a) || !snap.Joints.TryGetValue(bone[1], out var b)) continue;
                var pa = Project(a);
                var pb = Project(b);
                PreviewCanvas.Children.Add(new Line { X1 = pa.X, Y1 = pa.Y, X2 = pb.X, Y2 = pb.Y, Stroke = (Brush)FindResource("AccentBrush"), StrokeThickness = 4 });
            }

            foreach (var kvp in snap.Joints)
            {
                var pt = Project(kvp.Value);
                var dot = new Ellipse { Width = 8, Height = 8, Fill = (Brush)FindResource("AccentBrush2") };
                Canvas.SetLeft(dot, pt.X - 4);
                Canvas.SetTop(dot, pt.Y - 4);
                PreviewCanvas.Children.Add(dot);
            }
        }
    }
}
