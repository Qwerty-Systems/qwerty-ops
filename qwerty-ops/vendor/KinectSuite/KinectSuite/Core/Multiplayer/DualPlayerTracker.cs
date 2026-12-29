using System.Linq;
using Microsoft.Kinect;

namespace KinectSuite.Core.Multiplayer
{
    /// <summary>
    /// Assigns the (at most two) actively-tracked skeletons in a frame to stable
    /// <see cref="PlayerSlot"/>s for local 1v1 play, so a game can say "P1's hand is
    /// here, P2's hand is there" instead of every game re-inventing this.
    ///
    /// Without this, games that just grab "the first tracked skeleton" (like every
    /// existing solo game in the suite) will flicker between two people's data if both
    /// step into frame. This class keeps whichever skeleton was already P1 as P1 across
    /// frames (matched by Kinect's own <see cref="Skeleton.TrackingId"/>), only handing
    /// out a slot to a *new* tracking ID when a slot is actually free - so players don't
    /// swap sides mid-round if one of them briefly loses tracking and comes back.
    ///
    /// Usage from a game's OnSkeletonsReady handler:
    ///     _tracker.Update(e.Skeletons);
    ///     var p1 = _tracker.GetSkeleton(PlayerSlot.P1);
    ///     var p2 = _tracker.GetSkeleton(PlayerSlot.P2);
    /// </summary>
    public class DualPlayerTracker
    {
        private int _p1TrackingId;
        private int _p2TrackingId;
        private Skeleton _p1;
        private Skeleton _p2;

        public void Reset()
        {
            _p1TrackingId = 0;
            _p2TrackingId = 0;
            _p1 = null;
            _p2 = null;
        }

        public void Update(Skeleton[] skeletons)
        {
            var tracked = skeletons?.Where(s => s.TrackingState == SkeletonTrackingState.Tracked).ToList()
                          ?? new System.Collections.Generic.List<Skeleton>();

            // Keep existing slot holders if they're still tracked this frame.
            _p1 = _p1TrackingId != 0 ? tracked.FirstOrDefault(s => s.TrackingId == _p1TrackingId) : null;
            _p2 = _p2TrackingId != 0 ? tracked.FirstOrDefault(s => s.TrackingId == _p2TrackingId) : null;
            if (_p1 == null) _p1TrackingId = 0;
            if (_p2 == null) _p2TrackingId = 0;

            // Hand out any free slot to a tracked skeleton that doesn't already own one,
            // in the order Kinect reports them (left-to-right in the raw skeleton array
            // is not guaranteed, but is stable frame-to-frame for a given tracking ID,
            // which is all that matters here).
            foreach (var s in tracked)
            {
                if (s.TrackingId == _p1TrackingId || s.TrackingId == _p2TrackingId) continue;

                if (_p1TrackingId == 0)
                {
                    _p1TrackingId = s.TrackingId;
                    _p1 = s;
                }
                else if (_p2TrackingId == 0)
                {
                    _p2TrackingId = s.TrackingId;
                    _p2 = s;
                }
            }
        }

        public Skeleton GetSkeleton(PlayerSlot slot) => slot == PlayerSlot.P1 ? _p1 : _p2;

        public bool IsActive(PlayerSlot slot) => GetSkeleton(slot) != null;

        /// <summary>True once both slots have a tracked person - most 1v1 games should
        /// wait for this before starting the round clock.</summary>
        public bool BothPlayersPresent => _p1 != null && _p2 != null;
    }
}
