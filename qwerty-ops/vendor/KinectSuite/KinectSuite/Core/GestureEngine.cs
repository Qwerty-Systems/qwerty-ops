using System;
using System.Collections.Generic;
using Microsoft.Kinect;

namespace KinectSuite.Core
{
    /// <summary>
    /// Frame-by-frame gesture recognizer, in the spirit of FAAST's flexible-action
    /// scripting but simplified to the gestures this suite's games/tools actually use:
    /// swipes (Fruit Ninja), jump/crouch (Flappy Bird, Danger Surf), lean (Danger Surf
    /// lane changing), hands-up / waves (menu interactions), and a push gesture.
    ///
    /// Call <see cref="Update"/> once per skeleton per frame. All thresholds are
    /// exposed as public fields so the Gesture Lab page can let the user tune them
    /// live and see the effect immediately.
    /// </summary>
    public class GestureEngine
    {
        // --- Tunable thresholds (meters, seconds) ---
        // Public fields, not properties, because the Gesture Lab binds sliders straight to
        // them and GestureSettings persists them to config.ini.
        public double SwipeMinDistance = 0.28;      // hand travel within the window that counts as a swipe
        public double SwipeMinSpeed = 0.55;          // m/s - a slow drift is not a swipe
        public double SwipeMaxDuration = 0.45;       // seconds of hand history a swipe may span
        public double JumpRiseThreshold = 0.09;      // hip-center Y rise above baseline
        public double CrouchDropThreshold = 0.12;    // hip-center Y drop below baseline
        public double LeanThreshold = 0.14;          // shoulder-center X offset from hip-center X
        public double PushDepthThreshold = 0.22;     // hand Z decrease toward sensor
        public double PushMinSpeed = 0.6;            // m/s
        public double HandsUpHeightMargin = 0.05;    // hand above head Y

        public double GestureCooldownSeconds = 0.35;

        /// <summary>After a gesture fires it stays disarmed until its driving measurement
        /// falls back below this fraction of the threshold. Without it, someone who is simply
        /// standing (shoulder/hip centres are never exactly aligned) re-triggers lean/jump
        /// every cooldown period - which reads as "gestures fire constantly and do nothing
        /// useful" in every menu and game.</summary>
        public double ReArmRatio = 0.6;

        /// <summary>Per-frame EMA that keeps the standing hip baseline glued to the player's
        /// real height. Only applied while they are idle, so a jump or crouch cannot drag the
        /// baseline along with it (the old one-shot baseline made a crouched start break jump
        /// detection until the Recalibrate button was pressed).</summary>
        public double BaselineFollowAlpha = 0.02;

        /// <summary>Side-to-side sweep (m) and direction reversals inside the swipe window
        /// that are reported as <see cref="GestureType.WaveLeft"/>/<see cref="GestureType.WaveRight"/>.</summary>
        public double WaveAmplitude = 0.07;
        public int WaveDirectionChanges = 3;

        /// <summary>Live measurements behind the last <see cref="Update"/> - purely
        /// observational, nothing here feeds recognition back.</summary>
        public GestureSignals Signals { get; } = new GestureSignals();

        private sealed class HandTrack
        {
            public readonly Queue<(DateTime t, SkeletonPoint p)> Samples = new Queue<(DateTime, SkeletonPoint)>();
            public readonly JointSmoother Smoother = new JointSmoother(0.45);
            public SkeletonPoint LastPoint;
            public bool HasLastPoint;
            public int LastSign;
            public int DirectionChanges;
            public DateTime LastChangeAt = DateTime.MinValue;
            public double MinX, MaxX;
        }

        private readonly Dictionary<JointType, HandTrack> _hands = new Dictionary<JointType, HandTrack>();
        private readonly Dictionary<GestureType, DateTime> _lastFired = new Dictionary<GestureType, DateTime>();
        private readonly HashSet<GestureType> _disarmed = new HashSet<GestureType>();
        private bool _handsUpLatched;

        private double? _baselineHipY;
        private int _trackingId = -1;

        public event EventHandler<GestureEventArgs> GestureRecognized;

        /// <summary>Re-establish the standing baseline (hip height) used for jump/crouch
        /// detection. Happens automatically the first time a tracked player appears and is
        /// kept up to date from then on; call it explicitly to forget a bad baseline instantly
        /// (the Gesture Lab's Recalibrate button).</summary>
        public void Calibrate(Skeleton skeleton)
        {
            if (SkeletonMath.TryGetPosition(skeleton, JointType.HipCenter, out var hip))
                _baselineHipY = hip.Y;
        }

        /// <summary>Forgets all per-player state: hand history, baseline, armed flags.
        /// Called automatically when the tracked player changes or tracking is lost, so a new
        /// player is never measured against the previous one's numbers.</summary>
        public void Reset()
        {
            foreach (var track in _hands.Values)
            {
                track.Samples.Clear();
                track.Smoother.Reset();
                track.HasLastPoint = false;
                track.LastSign = 0;
                track.DirectionChanges = 0;
                track.MinX = track.MaxX = 0;
            }

            _baselineHipY = null;
            _trackingId = -1;
            _disarmed.Clear();
            _handsUpLatched = false;
        }

        public void Update(Skeleton skeleton)
        {
            if (skeleton == null || skeleton.TrackingState != SkeletonTrackingState.Tracked)
            {
                // Losing the player must not leave a stale baseline/history behind.
                if (_trackingId != -1) Reset();
                return;
            }

            if (skeleton.TrackingId != _trackingId)
            {
                Reset();
                _trackingId = skeleton.TrackingId;
            }

            if (!_baselineHipY.HasValue) Calibrate(skeleton);

            UpdateBaseline(skeleton);

            TrackHand(skeleton, JointType.HandLeft, BodySide.Left);
            TrackHand(skeleton, JointType.HandRight, BodySide.Right);

            DetectJumpCrouch(skeleton);
            DetectLean(skeleton);
            DetectHandsUp(skeleton);
        }

        /// <summary>Slowly follows the player's real standing height, but only while they are
        /// idle (inside half the jump/crouch thresholds) so jumps and crouches can't drag it.</summary>
        private void UpdateBaseline(Skeleton skeleton)
        {
            if (!_baselineHipY.HasValue) return;
            if (!SkeletonMath.TryGetPosition(skeleton, JointType.HipCenter, out var hip)) return;

            double delta = hip.Y - _baselineHipY.Value;
            Signals.HipDeltaY = delta;
            Signals.BaselineHipY = _baselineHipY.Value;

            double idleBand = Math.Max(0.02, Math.Min(JumpRiseThreshold, CrouchDropThreshold) * 0.5);
            if (Math.Abs(delta) <= idleBand)
                _baselineHipY = _baselineHipY.Value + BaselineFollowAlpha * delta;
        }

        /// <summary>
        /// Per-hand motion analysis: smooths the raw joint (Kinect hands jitter a lot
        /// frame-to-frame), keeps a short history window, and recognises swipes, waves and
        /// pushes from it. Displacement is measured from the *oldest sample still inside the
        /// window* and additionally gated on speed (m/s), so a slow deliberate reach is no
        /// longer reported as a swipe - that false positive made hand-cursor games register
        /// swipes while the player was only moving their arm.
        /// </summary>
        private void TrackHand(Skeleton skeleton, JointType joint, BodySide side)
        {
            if (!SkeletonMath.TryGetPosition(skeleton, joint, out var raw))
            {
                if (_hands.TryGetValue(joint, out var lost)) { lost.Samples.Clear(); lost.HasLastPoint = false; }
                return;
            }

            if (!_hands.TryGetValue(joint, out var track))
            {
                track = new HandTrack();
                _hands[joint] = track;
            }

            var pos = track.Smoother.Filter(raw);
            var now = DateTime.Now;

            double stepDx = track.HasLastPoint ? pos.X - track.LastPoint.X : 0;
            track.LastPoint = pos;
            track.HasLastPoint = true;

            track.Samples.Enqueue((now, pos));
            while (track.Samples.Count > 0 && (now - track.Samples.Peek().t).TotalSeconds > SwipeMaxDuration)
                track.Samples.Dequeue();

            if (track.Samples.Count < 2) return;

            var oldest = track.Samples.Peek();
            double dt = Math.Max(0.001, (now - oldest.t).TotalSeconds);
            double dx = pos.X - oldest.p.X;
            double dy = pos.Y - oldest.p.Y;
            double dz = oldest.p.Z - pos.Z; // positive = moved toward the sensor

            double speed = Math.Sqrt(dx * dx + dy * dy + dz * dz) / dt;

            if (side == BodySide.Left)
            {
                Signals.LeftHandDx = dx; Signals.LeftHandDy = dy; Signals.LeftHandDz = dz; Signals.LeftHandSpeed = speed;
            }
            else
            {
                Signals.RightHandDx = dx; Signals.RightHandDy = dy; Signals.RightHandDz = dz; Signals.RightHandSpeed = speed;
            }

            // --- wave: repeated meaningful left/right reversals inside the window ----------
            if ((now - track.LastChangeAt).TotalSeconds > SwipeMaxDuration)
            {
                track.DirectionChanges = 0;
                track.MinX = track.MaxX = pos.X;
            }
            track.MinX = Math.Min(track.MinX, pos.X);
            track.MaxX = Math.Max(track.MaxX, pos.X);

            if (Math.Abs(stepDx) >= 0.012)
            {
                int sign = Math.Sign(stepDx);
                if (track.LastSign != 0 && sign != track.LastSign)
                {
                    track.DirectionChanges++;
                    track.LastChangeAt = now;
                }
                else if (track.LastSign == 0)
                {
                    track.LastChangeAt = now;
                }
                track.LastSign = sign;
            }

            if (side == BodySide.Left) Signals.LeftWaveReversals = track.DirectionChanges;
            else Signals.RightWaveReversals = track.DirectionChanges;

            if (track.DirectionChanges >= WaveDirectionChanges && (track.MaxX - track.MinX) >= WaveAmplitude)
            {
                Fire(stepDx >= 0 ? GestureType.WaveRight : GestureType.WaveLeft, side, skeleton.TrackingId);
                track.DirectionChanges = 0;
                track.MinX = track.MaxX = pos.X;
                track.Samples.Clear();
                return;
            }

            bool horizontal = Math.Abs(dx) >= SwipeMinDistance && Math.Abs(dx) > Math.Abs(dy) * 1.3;
            bool vertical = Math.Abs(dy) >= SwipeMinDistance && Math.Abs(dy) > Math.Abs(dx) * 1.3;

            // A hand that *finishes above the head* is being raised (HandRaised/HandsUp), not
            // swung at something. Without this, "put your hand up" also registered as SwipeUp
            // and dragged the menu selection along with it.
            bool endsAboveHead = SkeletonMath.TryGetPosition(skeleton, JointType.Head, out var headJoint) &&
                                 pos.Y > headJoint.Y - 0.02;

            if (horizontal && speed >= SwipeMinSpeed)
            {
                Fire(dx > 0 ? GestureType.SwipeRight : GestureType.SwipeLeft, side, skeleton.TrackingId);
                track.Samples.Clear();
                return;
            }

            if (vertical && speed >= SwipeMinSpeed && !endsAboveHead)
            {
                Fire(dy > 0 ? GestureType.SwipeUp : GestureType.SwipeDown, side, skeleton.TrackingId);
                track.Samples.Clear();
                return;
            }

            if (dz >= PushDepthThreshold && speed >= PushMinSpeed)
            {
                Fire(GestureType.PushForward, side, skeleton.TrackingId);
                track.Samples.Clear();
            }
        }

        /// <summary>Jump and crouch, each with re-arming so one hop = one event (previously a
        /// single hop produced a jump every cooldown period until the player landed).</summary>
        private void DetectJumpCrouch(Skeleton skeleton)
        {
            if (!_baselineHipY.HasValue) return;
            if (!SkeletonMath.TryGetPosition(skeleton, JointType.HipCenter, out var hip)) return;

            double delta = hip.Y - _baselineHipY.Value;
            Signals.HipDeltaY = delta;

            if (IsArmed(GestureType.Jump) && delta >= JumpRiseThreshold)
            {
                Fire(GestureType.Jump, BodySide.None, skeleton.TrackingId);
                Disarm(GestureType.Jump);
            }
            else if (delta < JumpRiseThreshold * ReArmRatio)
            {
                ReArm(GestureType.Jump);
            }

            if (IsArmed(GestureType.Crouch) && delta <= -CrouchDropThreshold)
            {
                Fire(GestureType.Crouch, BodySide.None, skeleton.TrackingId);
                Disarm(GestureType.Crouch);
            }
            else if (delta > -CrouchDropThreshold * ReArmRatio)
            {
                ReArm(GestureType.Crouch);
            }
        }

        /// <summary>Sideways lean, re-armed only once the player is upright again (a held lean
        /// used to keep firing and scroll menu selection continuously).</summary>
        private void DetectLean(Skeleton skeleton)
        {
            if (!SkeletonMath.TryGetPosition(skeleton, JointType.ShoulderCenter, out var shoulder)) return;
            if (!SkeletonMath.TryGetPosition(skeleton, JointType.HipCenter, out var hip)) return;

            double offset = shoulder.X - hip.X;
            Signals.LeanOffset = offset;

            if (IsArmed(GestureType.LeanRight) && offset >= LeanThreshold)
            {
                Fire(GestureType.LeanRight, BodySide.None, skeleton.TrackingId);
                Disarm(GestureType.LeanRight);
            }
            else if (offset < LeanThreshold * ReArmRatio)
            {
                ReArm(GestureType.LeanRight);
            }

            if (IsArmed(GestureType.LeanLeft) && offset <= -LeanThreshold)
            {
                Fire(GestureType.LeanLeft, BodySide.None, skeleton.TrackingId);
                Disarm(GestureType.LeanLeft);
            }
            else if (offset > -LeanThreshold * ReArmRatio)
            {
                ReArm(GestureType.LeanLeft);
            }
        }

        /// <summary>One-handed raise and the two-handed "hands up" salute. Latched, so holding
        /// your hand up produces exactly one event; it re-arms once the hand drops back clear
        /// of the head. (The old un-latched version re-fired every cooldown, which made the
        /// pre-game menus auto-activate whatever card happened to be selected.)</summary>
        private void DetectHandsUp(Skeleton skeleton)
        {
            bool haveHead = SkeletonMath.TryGetPosition(skeleton, JointType.Head, out var head);
            bool haveL = SkeletonMath.TryGetPosition(skeleton, JointType.HandLeft, out var handL);
            bool haveR = SkeletonMath.TryGetPosition(skeleton, JointType.HandRight, out var handR);
            if (!haveHead) return;

            double leftRaise = haveL ? handL.Y - head.Y : double.NegativeInfinity;
            double rightRaise = haveR ? handR.Y - head.Y : double.NegativeInfinity;
            Signals.LeftHandAboveHead = leftRaise;
            Signals.RightHandAboveHead = rightRaise;

            bool leftUp = leftRaise >= HandsUpHeightMargin;
            bool rightUp = rightRaise >= HandsUpHeightMargin;

            if (_handsUpLatched)
            {
                bool leftDown = !haveL || leftRaise <= HandsUpHeightMargin * 0.5;
                bool rightDown = !haveR || rightRaise <= HandsUpHeightMargin * 0.5;
                if (leftDown && rightDown)
                {
                    _handsUpLatched = false;
                    ReArm(GestureType.HandRaised);
                    ReArm(GestureType.HandsUp);
                }
                return;
            }

            if (leftUp && rightUp)
            {
                Fire(GestureType.HandsUp, BodySide.Both, skeleton.TrackingId);
                _handsUpLatched = true;
            }
            else if (leftUp)
            {
                Fire(GestureType.HandRaised, BodySide.Left, skeleton.TrackingId);
                _handsUpLatched = true;
            }
            else if (rightUp)
            {
                Fire(GestureType.HandRaised, BodySide.Right, skeleton.TrackingId);
                _handsUpLatched = true;
            }
        }

        private void Fire(GestureType type, BodySide side, int trackingId)
        {
            var now = DateTime.Now;
            if (_lastFired.TryGetValue(type, out var last) && (now - last).TotalSeconds < GestureCooldownSeconds)
                return;

            _lastFired[type] = now;
            Signals.LastGesture = type;
            Signals.LastGestureAt = now;
            GestureRecognized?.Invoke(this, new GestureEventArgs(type, side, trackingId));
        }

        // --- arming helpers ---------------------------------------------------------------
        // A gesture that is "disarmed" has already fired and must return to neutral before it
        // can fire again.
        private bool IsArmed(GestureType type) => !_disarmed.Contains(type);
        private void Disarm(GestureType type) => _disarmed.Add(type);
        private void ReArm(GestureType type) => _disarmed.Remove(type);
    }

    /// <summary>
    /// Live measurements from the most recent <see cref="GestureEngine.Update"/> call,
    /// surfaced by the Gesture Lab's signal readout so you can see exactly what the recognizer
    /// sees - and therefore why a gesture did or did not fire - without attaching a debugger.
    /// </summary>
    public sealed class GestureSignals
    {
        public double BaselineHipY { get; set; }
        public double HipDeltaY { get; set; }
        public double LeanOffset { get; set; }

        public double LeftHandDx { get; set; }
        public double LeftHandDy { get; set; }
        public double LeftHandDz { get; set; }
        public double RightHandDx { get; set; }
        public double RightHandDy { get; set; }
        public double RightHandDz { get; set; }
        public double LeftHandSpeed { get; set; }
        public double RightHandSpeed { get; set; }
        public double LeftHandAboveHead { get; set; }
        public double RightHandAboveHead { get; set; }
        public int LeftWaveReversals { get; set; }
        public int RightWaveReversals { get; set; }

        public GestureType? LastGesture { get; set; }
        public DateTime LastGestureAt { get; set; }
    }
}
