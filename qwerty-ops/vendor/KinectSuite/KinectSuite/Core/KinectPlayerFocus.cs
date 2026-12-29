using System.Linq;
using Microsoft.Kinect;

namespace KinectSuite.Core
{
    /// <summary>
    /// Picks one stable skeleton for solo games so the active player does not flicker
    /// when a second person walks into frame. Locks onto <see cref="Skeleton.TrackingId"/>
    /// until that person leaves, then picks the leftmost tracked body (mirror-friendly P1).
    /// </summary>
    public sealed class KinectPlayerFocus
    {
        private int _lockedTrackingId;

        public void Reset() => _lockedTrackingId = 0;

        public Skeleton GetPrimary(Skeleton[] skeletons)
        {
            if (skeletons == null) return null;

            var tracked = skeletons
                .Where(s => s.TrackingState == SkeletonTrackingState.Tracked)
                .ToList();
            if (tracked.Count == 0) return null;

            if (_lockedTrackingId != 0)
            {
                var existing = tracked.FirstOrDefault(s => s.TrackingId == _lockedTrackingId);
                if (existing != null) return existing;
                _lockedTrackingId = 0;
            }

            var pick = tracked
                .OrderBy(s =>
                {
                    var hip = s.Joints[JointType.HipCenter];
                    return hip.TrackingState == JointTrackingState.NotTracked
                        ? double.MaxValue
                        : hip.Position.X;
                })
                .First();

            _lockedTrackingId = pick.TrackingId;
            return pick;
        }

        public int TrackedCount(Skeleton[] skeletons) =>
            skeletons?.Count(s => s.TrackingState == SkeletonTrackingState.Tracked) ?? 0;
    }
}
