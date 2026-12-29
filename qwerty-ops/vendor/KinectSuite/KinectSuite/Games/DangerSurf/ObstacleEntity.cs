namespace KinectSuite.Games.DangerSurf
{
    public enum ObstacleType
    {
        Barrier,   // full-lane block - must change lane
        LowHurdle, // must jump over
        Overhang   // must duck under
    }

    /// <summary>An obstacle traveling from "far away" (small, near the top of the canvas)
    /// toward the player (large, near the bottom) - a cheap pseudo-3D perspective effect
    /// achieved purely by scaling and moving a 2D shape, no real 3D engine needed.</summary>
    public class ObstacleEntity
    {
        public ObstacleType Type;
        public int Lane; // 0, 1, 2
        public double Progress; // 0 = just spawned (far), 1 = at the player
        public bool Resolved;
        public bool Hit;
    }
}
