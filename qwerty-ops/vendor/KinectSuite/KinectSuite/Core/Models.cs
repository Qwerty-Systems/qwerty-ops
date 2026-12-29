using System;
using System.Collections.Generic;
using Microsoft.Kinect;

namespace KinectSuite.Core
{
    /// <summary>Gesture types recognized by <see cref="GestureEngine"/>.</summary>
    public enum GestureType
    {
        SwipeLeft,
        SwipeRight,
        SwipeUp,
        SwipeDown,
        HandRaised,
        HandsUp,
        Jump,
        Crouch,
        LeanLeft,
        LeanRight,
        PushForward,
        WaveLeft,
        WaveRight
    }

    /// <summary>Which hand/side a gesture originated from, when applicable.</summary>
    public enum BodySide
    {
        None,
        Left,
        Right,
        Both
    }

    public class GestureEventArgs : EventArgs
    {
        public GestureType Type { get; }
        public BodySide Side { get; }
        public DateTime Timestamp { get; }
        public int SkeletonTrackingId { get; }

        public GestureEventArgs(GestureType type, BodySide side, int trackingId)
        {
            Type = type;
            Side = side;
            SkeletonTrackingId = trackingId;
            Timestamp = DateTime.Now;
        }

        public override string ToString() => $"{Timestamp:HH:mm:ss.fff}  {Type} ({Side})";
    }

    /// <summary>
    /// Simple exponential-moving-average smoother for a single 3D point.
    /// Kinect skeleton joints are noisy frame-to-frame; smoothing makes cursor-style
    /// controls (Fruit Ninja blade, menu pointer, etc.) feel far less jittery than
    /// raw joint positions.
    /// </summary>
    public class JointSmoother
    {
        private readonly double _alpha;
        private SkeletonPoint _current;
        private bool _hasValue;

        /// <param name="alpha">0..1, higher = less smoothing / more responsive.</param>
        public JointSmoother(double alpha = 0.35)
        {
            _alpha = alpha;
        }

        public SkeletonPoint Filter(SkeletonPoint raw)
        {
            if (!_hasValue)
            {
                _current = raw;
                _hasValue = true;
                return _current;
            }

            _current = new SkeletonPoint
            {
                X = (float)(_alpha * raw.X + (1 - _alpha) * _current.X),
                Y = (float)(_alpha * raw.Y + (1 - _alpha) * _current.Y),
                Z = (float)(_alpha * raw.Z + (1 - _alpha) * _current.Z),
            };
            return _current;
        }

        public void Reset() => _hasValue = false;
    }

    /// <summary>Lightweight record of one completed exercise session, for history/CSV export.</summary>
    public class WorkoutRecord
    {
        public DateTime StartedAt { get; set; }
        public string ExerciseName { get; set; }
        public int Reps { get; set; }
        public TimeSpan Duration { get; set; }
        public double EstimatedCalories { get; set; }
    }

    /// <summary>
    /// A plain-data (non-Kinect-typed) snapshot of one tracked skeleton, decoupled from
    /// the sealed <see cref="Skeleton"/> class so it can be serialized, sent over the
    /// network (ROS/RabbitMQ/MQTT/local API), recorded to disk, and played back later -
    /// none of which the SDK's own Skeleton type supports directly.
    /// </summary>
    public class SkeletonSnapshot
    {
        public DateTime Timestamp { get; set; }
        public int TrackingId { get; set; }
        public Dictionary<JointType, SkeletonPoint> Joints { get; set; } = new Dictionary<JointType, SkeletonPoint>();

        public static SkeletonSnapshot FromSkeleton(Skeleton skeleton)
        {
            var snap = new SkeletonSnapshot { Timestamp = DateTime.Now, TrackingId = skeleton.TrackingId };
            foreach (Joint j in skeleton.Joints)
            {
                if (j.TrackingState == JointTrackingState.NotTracked) continue;
                snap.Joints[j.JointType] = j.Position;
            }
            return snap;
        }

        /// <summary>Minimal hand-rolled JSON serialization - keeps the project dependency-free
        /// for the recorder/player and the local API server's simple payloads.</summary>
        public string ToJson()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append('{');
            sb.Append($"\"timestamp\":\"{Timestamp:o}\",");
            sb.Append($"\"trackingId\":{TrackingId},");
            sb.Append("\"joints\":{");
            bool first = true;
            foreach (var kvp in Joints)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append($"\"{kvp.Key}\":{{\"x\":{kvp.Value.X.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"y\":{kvp.Value.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"z\":{kvp.Value.Z.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}");
            }
            sb.Append("}}");
            return sb.ToString();
        }
    }
}
