using System;
using KinectSuite.Core;
using Microsoft.Kinect;

namespace KinectSuite.Core.Networking
{
    /// <summary>
    /// A single, always-on hub that turns live Kinect data into two broadcastable
    /// streams - throttled <see cref="SkeletonSnapshot"/>s and recognized
    /// <see cref="GestureEventArgs"/> - independent of whichever page happens to be on
    /// screen. Every external integration (ROS bridge, RabbitMQ, MQTT, local API server,
    /// the session recorder) subscribes to <em>this</em> instead of talking to
    /// <see cref="KinectManager"/> directly, so "is Kinect Suite currently exposing data
    /// to the outside world" is a single on/off switch and doesn't depend on which UI
    /// page the person is looking at.
    ///
    /// This intentionally starts disabled - call <see cref="Start"/> once the user opts
    /// in (e.g. from the Integrations settings page or the Robotics Hub), so a stock
    /// install doesn't quietly broadcast anything anywhere.
    /// </summary>
    public sealed class EventBus
    {
        private static readonly Lazy<EventBus> _lazy = new Lazy<EventBus>(() => new EventBus());
        public static EventBus Instance => _lazy.Value;

        private readonly GestureEngine _gestureEngine = new GestureEngine();
        private DateTime _lastSnapshotBroadcast = DateTime.MinValue;
        private static readonly TimeSpan SnapshotInterval = TimeSpan.FromMilliseconds(100); // ~10Hz, plenty for robotics/IoT use

        public bool IsRunning { get; private set; }

        public event EventHandler<SkeletonSnapshot> SkeletonSnapshotReady;
        public event EventHandler<GestureEventArgs> GestureBroadcast;

        private EventBus()
        {
            _gestureEngine.GestureRecognized += (s, e) => GestureBroadcast?.Invoke(this, e);
        }

        public void Start()
        {
            if (IsRunning) return;
            IsRunning = true;
            GestureSettings.LoadInto(_gestureEngine);
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
        }

        /// <summary>Feed a snapshot in from a non-live source (the session player), so
        /// recorded data flows through exactly the same downstream integrations as live
        /// data would.</summary>
        public void InjectSnapshot(SkeletonSnapshot snapshot)
        {
            SkeletonSnapshotReady?.Invoke(this, snapshot);
        }

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            var skeleton = KinectManager.PrimarySkeleton(e.Skeletons);
            if (skeleton == null) return;

            _gestureEngine.Update(skeleton);

            var now = DateTime.Now;
            if (now - _lastSnapshotBroadcast < SnapshotInterval) return;
            _lastSnapshotBroadcast = now;

            SkeletonSnapshotReady?.Invoke(this, SkeletonSnapshot.FromSkeleton(skeleton));
        }
    }
}
