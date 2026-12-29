using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Kinect;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// The real <see cref="IAgentHost"/>: connects the platform-independent agent to the Kinect
    /// sensor, the main window and the speech output. It listens to the same event bus the games
    /// and the automation engine use, so the agent sees exactly what they see - the latest skeleton,
    /// the gestures, the colour camera - without owning the sensor.
    /// </summary>
    public sealed class KinectAgentHost : IAgentHost
    {
        private static readonly TimeSpan PresenceGap = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan PresenceLost = TimeSpan.FromSeconds(12);

        private readonly object _lock = new object();
        private readonly List<string> _recentGestures = new List<string>();
        private SkeletonSnapshot _latest;
        private ColorFrameReadyArgs _lastColor;
        private DateTime _lastSeen = DateTime.MinValue;
        private bool _present;
        private int _tracked;
        private Timer _presenceTimer;
        private bool _attached;

        public event Action<string, string> GestureObserved;
        public event Action<bool> PresenceChanged;

        public void Attach()
        {
            if (_attached) return;
            _attached = true;

            EventBus.Instance.SkeletonSnapshotReady += OnSnapshot;
            EventBus.Instance.GestureBroadcast += OnGesture;
            KinectManager.Instance.SkeletonsReady += OnSkeletons;
            KinectManager.Instance.ColorFrameReady += OnColor;
            _presenceTimer = new Timer(_ => CheckPresenceLost(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));

            // Gesture approvals and gesture/presence-triggered jobs need the (purely in-process) event bus.
            if (AppConfig.GetBool(AppConfig.Keys.AiEnabled, false)) EnsureEventBus();
        }

        /// <summary>The event bus turns skeletons into gestures and snapshots. It broadcasts nothing off
        /// this PC by itself - network publishing is a separate opt-in on the Integrations page.</summary>
        public static void EnsureEventBus()
        {
            if (!EventBus.Instance.IsRunning) EventBus.Instance.Start();
        }

        public void Detach()
        {
            if (!_attached) return;
            _attached = false;
            EventBus.Instance.SkeletonSnapshotReady -= OnSnapshot;
            EventBus.Instance.GestureBroadcast -= OnGesture;
            KinectManager.Instance.SkeletonsReady -= OnSkeletons;
            KinectManager.Instance.ColorFrameReady -= OnColor;
            if (_presenceTimer != null) { _presenceTimer.Dispose(); _presenceTimer = null; }
        }

        // ------------------------------------------------------------------ events in

        private void OnColor(object sender, ColorFrameReadyArgs e) { _lastColor = e; }

        private void OnSkeletons(object sender, SkeletonsReadyArgs e)
        {
            _tracked = e.Skeletons == null ? 0 : e.Skeletons.Count(s => s != null && s.TrackingState == SkeletonTrackingState.Tracked);
        }

        private void OnSnapshot(object sender, SkeletonSnapshot snapshot)
        {
            bool arrived;
            lock (_lock)
            {
                _latest = snapshot;
                arrived = !_present && (DateTime.Now - _lastSeen) >= PresenceGap || (!_present && _lastSeen == DateTime.MinValue);
                _lastSeen = DateTime.Now;
                if (!_present) _present = true;
            }
            if (arrived) { var h = PresenceChanged; if (h != null) h(true); }
        }

        private void CheckPresenceLost()
        {
            bool lost = false;
            lock (_lock)
            {
                if (_present && (DateTime.Now - _lastSeen) > PresenceLost) { _present = false; lost = true; }
            }
            if (lost) { var h = PresenceChanged; if (h != null) h(false); }
        }

        private void OnGesture(object sender, GestureEventArgs g)
        {
            lock (_lock)
            {
                _recentGestures.Add(MiniJson.Serialize(MiniJson.Obj(
                    "gesture", g.Type.ToString(), "side", g.Side.ToString(), "at", g.Timestamp.ToString("HH:mm:ss"))));
                while (_recentGestures.Count > 12) _recentGestures.RemoveAt(0);
            }
            var handler = GestureObserved;
            if (handler != null) handler(g.Type.ToString(), g.Side.ToString());
        }

        // ------------------------------------------------------------------ IAgentHost

        public bool SensorRunning => KinectManager.Instance.IsRunning;
        public int TrackedPeople => _tracked;

        public string RecentGesturesJson()
        {
            lock (_lock) return "[" + string.Join(",", _recentGestures) + "]";
        }

        public string SkeletonSummaryJson()
        {
            SkeletonSnapshot snap;
            lock (_lock) snap = _latest;
            if (snap == null || (DateTime.Now - snap.Timestamp).TotalSeconds > 3) return null;

            Func<JointType, SkeletonPoint?> joint = t => snap.Joints.ContainsKey(t) ? snap.Joints[t] : (SkeletonPoint?)null;
            var head = joint(JointType.Head);
            var spine = joint(JointType.Spine);
            var hipCenter = joint(JointType.HipCenter);
            var left = joint(JointType.HandLeft);
            var right = joint(JointType.HandRight);

            var summary = new Dictionary<string, object>
            {
                { "trackingId", snap.TrackingId },
                { "distanceMeters", spine.HasValue ? Math.Round(spine.Value.Z, 2) : (object)null },
                { "sideOffsetMeters", spine.HasValue ? Math.Round(spine.Value.X, 2) : (object)null },
                { "leftHandAboveHead", head.HasValue && left.HasValue ? left.Value.Y > head.Value.Y : (object)null },
                { "rightHandAboveHead", head.HasValue && right.HasValue ? right.Value.Y > head.Value.Y : (object)null },
                { "headHeightAboveHipMeters", head.HasValue && hipCenter.HasValue ? Math.Round(head.Value.Y - hipCenter.Value.Y, 2) : (object)null },
                { "trackedJoints", snap.Joints.Count },
            };
            return MiniJson.Serialize(summary);
        }

        public byte[] CaptureColorJpeg(int maxWidth, int quality)
        {
            var frame = _lastColor;
            if (frame == null || frame.Pixels == null || frame.Width <= 0) return null;

            byte[] result = null;
            Application.Current.Dispatcher.Invoke(() =>
            {
                BitmapSource source = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgr32, null, frame.Pixels, frame.Width * 4);
                if (frame.Width > maxWidth)
                {
                    double scale = maxWidth / (double)frame.Width;
                    source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
                }

                var encoder = new JpegBitmapEncoder { QualityLevel = Math.Max(30, Math.Min(95, quality)) };
                encoder.Frames.Add(BitmapFrame.Create(source));
                using (var ms = new MemoryStream())
                {
                    encoder.Save(ms);
                    result = ms.ToArray();
                }
            });
            return result;
        }

        public void Navigate(string pageKey)
        {
            var app = Application.Current;
            if (app == null) throw new InvalidOperationException("The app window is not available yet.");
            app.Dispatcher.Invoke(() =>
            {
                var window = app.MainWindow as MainWindow;
                if (window == null) throw new InvalidOperationException("The main window is not available.");
                window.NavigateToKey(pageKey);
            });
        }

        public void Speak(string text) => AiToolRegistry.Speak(text);

        public void SetTilt(int degrees) => KinectManager.Instance.SetElevationAngle(degrees);
    }
}
