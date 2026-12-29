using System;

namespace KinectSuite.Games.WhackAMole
{
    public class MoleEntity
    {
        public int HoleIndex;
        public bool IsUp;
        public bool Whacked;
        public double TimeInState; // seconds since entering current state (up/down)
        public double UpDuration;  // how long it will stay up before ducking back down (if not whacked)

        /// <summary>In 1v1 mode, which player's hands can whack this hole - null means
        /// either player can (used for the shared middle column). Ignored in Solo/Team
        /// mode, where only one person is physically at the sensor anyway.</summary>
        public Core.Multiplayer.PlayerSlot? Owner;
    }
}
