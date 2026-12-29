using System;
using System.Windows;
using Microsoft.Kinect;

namespace KinectSuite.Core
{
    /// <summary>
    /// Vector/geometry helpers shared by the gesture engine and the fitness rep counters.
    /// Everything here works on raw <see cref="SkeletonPoint"/> data in Kinect skeleton
    /// space (meters, sensor-relative), so it's independent of screen resolution.
    /// </summary>
    public static class SkeletonMath
    {
        public static double Distance(SkeletonPoint a, SkeletonPoint b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>Maps a color-space X coordinate (0..colorWidth, typically 640) onto a
        /// canvas of <paramref name="screenWidth"/> pixels, honoring the Settings page's
        /// "Mirror controls" toggle. Mirrored (the suite's long-standing default) means
        /// moving your right hand moves the on-screen cursor to *your* right, which reads
        /// naturally to someone facing the sensor like a mirror - most webcam-driven UIs
        /// work this way. Every hand-cursor game (Whack-a-Mole, Fruit Ninja, Balloon Pop,
        /// Space Blaster) calls this instead of hand-rolling the flip itself, so flipping
        /// the setting in one place changes it everywhere at once.</summary>
        public static double MapColorXToScreen(double colorX, double colorWidth, double screenWidth)
        {
            bool mirrored = AppConfig.GetBool(AppConfig.Keys.MirrorModeEnabled, true);
            double normalized = colorX / colorWidth * screenWidth;
            return mirrored ? screenWidth - normalized : normalized;
        }

        public static double Distance2D(SkeletonPoint a, SkeletonPoint b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>Angle, in degrees, at vertex <paramref name="b"/> formed by segments b-a and b-c.
        /// Used for rep counting (e.g. elbow angle, knee angle).</summary>
        public static double AngleAtVertex(SkeletonPoint a, SkeletonPoint b, SkeletonPoint c)
        {
            var v1 = new[] { a.X - b.X, a.Y - b.Y, a.Z - b.Z };
            var v2 = new[] { c.X - b.X, c.Y - b.Y, c.Z - b.Z };

            double dot = v1[0] * v2[0] + v1[1] * v2[1] + v1[2] * v2[2];
            double mag1 = Math.Sqrt(v1[0] * v1[0] + v1[1] * v1[1] + v1[2] * v1[2]);
            double mag2 = Math.Sqrt(v2[0] * v2[0] + v2[1] * v2[1] + v2[2] * v2[2]);

            if (mag1 < 1e-6 || mag2 < 1e-6) return 0;

            double cos = Math.Max(-1.0, Math.Min(1.0, dot / (mag1 * mag2)));
            return Math.Acos(cos) * 180.0 / Math.PI;
        }

        public static SkeletonPoint Lerp(SkeletonPoint a, SkeletonPoint b, double t)
        {
            return new SkeletonPoint
            {
                X = (float)(a.X + (b.X - a.X) * t),
                Y = (float)(a.Y + (b.Y - a.Y) * t),
                Z = (float)(a.Z + (b.Z - a.Z) * t),
            };
        }

        /// <summary>Midpoint between two joints, e.g. hip center from left/right hip.</summary>
        public static SkeletonPoint Midpoint(SkeletonPoint a, SkeletonPoint b) => Lerp(a, b, 0.5);

        /// <summary>
        /// Safe joint accessor: returns the joint position if tracked (fully or inferred),
        /// otherwise returns <paramref name="fallback"/>. Guards against NotTracked joints
        /// which have (0,0,0) positions that would otherwise corrupt calculations.
        /// </summary>
        public static bool TryGetPosition(Skeleton skeleton, JointType type, out SkeletonPoint position)
        {
            var joint = skeleton.Joints[type];
            if (joint.TrackingState == JointTrackingState.NotTracked)
            {
                position = default;
                return false;
            }
            position = joint.Position;
            return true;
        }

        /// <summary>Maps a skeleton joint into canvas coordinates using the live sensor's
        /// color-space mapper. Returns false if the sensor is not running or the joint is
        /// not tracked.</summary>
        public static bool TryMapJointToScreen(Skeleton skeleton, JointType jointType, double screenWidth, double screenHeight, out Point screen)
        {
            screen = default;
            var sensor = KinectManager.Instance.Sensor;
            if (sensor == null || !KinectManager.Instance.IsRunning) return false;
            if (!TryGetPosition(skeleton, jointType, out var pos)) return false;

            var cp = sensor.CoordinateMapper.MapSkeletonPointToColorPoint(pos, ColorImageFormat.RgbResolution640x480Fps30);
            double sx = MapColorXToScreen(cp.X, 640.0, screenWidth);
            double sy = cp.Y / 480.0 * screenHeight;
            screen = new Point(sx, sy);
            return true;
        }
    }
}
