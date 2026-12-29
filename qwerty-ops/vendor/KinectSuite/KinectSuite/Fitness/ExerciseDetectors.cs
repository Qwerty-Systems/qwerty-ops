using Microsoft.Kinect;
using KinectSuite.Core;

namespace KinectSuite.Fitness
{
    public interface IExerciseDetector
    {
        string Name { get; }
        int Reps { get; }
        string FormFeedback { get; }
        void Update(Skeleton skeleton);
        void Reset();
    }

    /// <summary>
    /// Counts squats using the knee angle (hip-knee-ankle) as a simple two-state
    /// (Up/Down) finite state machine. A rep counts on the Down -> Up transition, which
    /// avoids double-counting on the way down.
    /// </summary>
    public class SquatDetector : IExerciseDetector
    {
        public string Name => "Squats";
        public int Reps { get; private set; }
        public string FormFeedback { get; private set; } = "Stand where the sensor can see your whole body.";

        private bool _isDown;
        private double _lastBottomAngle = 180;

        public void Update(Skeleton skeleton)
        {
            bool okL = SkeletonMath.TryGetPosition(skeleton, JointType.HipLeft, out var hipL) &
                       SkeletonMath.TryGetPosition(skeleton, JointType.KneeLeft, out var kneeL) &
                       SkeletonMath.TryGetPosition(skeleton, JointType.AnkleLeft, out var ankleL);
            bool okR = SkeletonMath.TryGetPosition(skeleton, JointType.HipRight, out var hipR) &
                       SkeletonMath.TryGetPosition(skeleton, JointType.KneeRight, out var kneeR) &
                       SkeletonMath.TryGetPosition(skeleton, JointType.AnkleRight, out var ankleR);
            if (!okL && !okR) return;

            double angle = okL && okR
                ? (SkeletonMath.AngleAtVertex(hipL, kneeL, ankleL) + SkeletonMath.AngleAtVertex(hipR, kneeR, ankleR)) / 2.0
                : okL ? SkeletonMath.AngleAtVertex(hipL, kneeL, ankleL) : SkeletonMath.AngleAtVertex(hipR, kneeR, ankleR);

            if (!_isDown && angle < 110)
            {
                _isDown = true;
                _lastBottomAngle = angle;
            }
            else if (_isDown && angle < _lastBottomAngle)
            {
                _lastBottomAngle = angle;
            }
            else if (_isDown && angle > 155)
            {
                _isDown = false;
                Reps++;
                FormFeedback = _lastBottomAngle > 95
                    ? "Try squatting a little lower for full range of motion."
                    : "Nice depth!";
                _lastBottomAngle = 180;
            }
        }

        public void Reset() { Reps = 0; _isDown = false; _lastBottomAngle = 180; FormFeedback = "Stand where the sensor can see your whole body."; }
    }

    /// <summary>Counts jumping jacks via a combined "arms up + legs apart" open/closed state.</summary>
    public class JumpingJackDetector : IExerciseDetector
    {
        public string Name => "Jumping Jacks";
        public int Reps { get; private set; }
        public string FormFeedback { get; private set; } = "Start with feet together, arms at your sides.";

        private bool _isOpen;

        public void Update(Skeleton skeleton)
        {
            bool ok =
                SkeletonMath.TryGetPosition(skeleton, JointType.HandLeft, out var handL) &
                SkeletonMath.TryGetPosition(skeleton, JointType.HandRight, out var handR) &
                SkeletonMath.TryGetPosition(skeleton, JointType.Head, out var head) &
                SkeletonMath.TryGetPosition(skeleton, JointType.AnkleLeft, out var ankleL) &
                SkeletonMath.TryGetPosition(skeleton, JointType.AnkleRight, out var ankleR) &
                SkeletonMath.TryGetPosition(skeleton, JointType.ShoulderLeft, out var shL) &
                SkeletonMath.TryGetPosition(skeleton, JointType.ShoulderRight, out var shR);
            if (!ok) return;

            bool handsUp = handL.Y > head.Y && handR.Y > head.Y;
            double shoulderWidth = SkeletonMath.Distance2D(shL, shR);
            double ankleSpread = SkeletonMath.Distance2D(ankleL, ankleR);
            bool legsApart = ankleSpread > shoulderWidth * 1.4;

            bool open = handsUp && legsApart;

            if (open && !_isOpen)
            {
                _isOpen = true;
            }
            else if (!open && _isOpen)
            {
                _isOpen = false;
                Reps++;
                FormFeedback = "Good rep!";
            }
        }

        public void Reset() { Reps = 0; _isOpen = false; FormFeedback = "Start with feet together, arms at your sides."; }
    }

    /// <summary>Counts overhead arm raises (shoulder press style) - hands travel from
    /// shoulder height to above the head and back down.</summary>
    public class ArmRaiseDetector : IExerciseDetector
    {
        public string Name => "Overhead Arm Raises";
        public int Reps { get; private set; }
        public string FormFeedback { get; private set; } = "Raise both hands straight overhead, then lower.";

        private bool _isUp;

        public void Update(Skeleton skeleton)
        {
            bool ok =
                SkeletonMath.TryGetPosition(skeleton, JointType.HandLeft, out var handL) &
                SkeletonMath.TryGetPosition(skeleton, JointType.HandRight, out var handR) &
                SkeletonMath.TryGetPosition(skeleton, JointType.Head, out var head) &
                SkeletonMath.TryGetPosition(skeleton, JointType.ShoulderCenter, out var shoulder);
            if (!ok) return;

            bool up = handL.Y > head.Y + 0.03 && handR.Y > head.Y + 0.03;
            bool down = handL.Y < shoulder.Y && handR.Y < shoulder.Y;

            if (up && !_isUp)
            {
                _isUp = true;
            }
            else if (down && _isUp)
            {
                _isUp = false;
                Reps++;
                FormFeedback = "Good rep - keep your core steady.";
            }
        }

        public void Reset() { Reps = 0; _isUp = false; FormFeedback = "Raise both hands straight overhead, then lower."; }
    }
}
