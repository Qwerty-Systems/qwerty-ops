using System.Windows.Media;

namespace KinectSuite.Games.Shared
{
    /// <summary>
    /// The per-game menu definitions used by every game's pre-game menu. Each entry's
    /// <see cref="GameMenuTheme.ScoreGameName"/> must match the string the game passes to
    /// <c>Achievements.RecordScore</c> exactly, otherwise that game's stats/history page in
    /// the menu would come up empty.
    /// </summary>
    public static class GameMenuPresets
    {
        public static GameMenuTheme FruitNinja => new GameMenuTheme(
            "Fruit Ninja", "Slice everything. Touch nothing that ticks.", "🍉", "fruitninja", "Fruit Ninja",
            Color.FromRgb(0x7C, 0xFF, 0x6B), Color.FromRgb(0x08, 0x1B, 0x12), Color.FromRgb(0x14, 0x38, 0x24))
        {
            ScoringSummary = "10 points per fruit, +5 per combo, 3 lives per round.",
            PrimaryGestureHint = "Fast swipe with either hand",
            HowToPlay = new[]
            {
                "Swipe either hand quickly through a fruit to slice it. Slow movement is ignored so you can rest your arms.",
                "Slicing again within 0.8s builds a combo - combo x3 pays 20 points instead of 10.",
                "Bombs end the round instantly: if it is black with a fuse, do not touch it.",
                "A fruit that falls off the bottom of the screen costs one life, and you have three.",
            },
        };

        public static GameMenuTheme FlappyBird => new GameMenuTheme(
            "Flappy Bird", "One hop keeps you flying. Time your jumps between the pipes.", "🐦", "flappybird", "Flappy Bird",
            Color.FromRgb(0xF2, 0xB6, 0x00), Color.FromRgb(0x0C, 0x1C, 0x2A), Color.FromRgb(0x1D, 0x45, 0x63))
        {
            ScoringSummary = "1 point per pipe cleared. Touch a pipe or the floor and the round ends.",
            PrimaryGestureHint = "Jump (a quick hop) to flap",
            HowToPlay = new[]
            {
                "Hop up on the spot to flap your wings - a small hop is enough, there is no need to jump high.",
                "Gravity pulls you down between hops, so keep hopping steadily.",
                "Fly through the gap in each pipe pair to score a point.",
                "Hitting a pipe, the ceiling or the ground ends the round immediately.",
            },
        };

        public static GameMenuTheme DangerSurf => new GameMenuTheme(
            "Danger Surf", "Read the track, lean between lanes, and stay on your board.", "🏄", "dangersurf", "Danger Surf",
            Color.FromRgb(0xC7, 0x7D, 0xFF), Color.FromRgb(0x1B, 0x14, 0x2B), Color.FromRgb(0x36, 0x27, 0x52))
        {
            ScoringSummary = "Distance travelled in metres is your score.",
            PrimaryGestureHint = "Lean left / right, jump, crouch",
            HowToPlay = new[]
            {
                "Lean your shoulders left or right to slide into the next lane.",
                "Jump to clear low hurdles and crouch to duck under overhead beams.",
                "Obstacles speed up and come faster the further you travel.",
                "Hitting anything ends the run - your distance is the score.",
            },
        };

        public static GameMenuTheme BalloonPop => new GameMenuTheme(
            "Balloon Pop", "Gentle, endless, and the perfect way to warm up.", "🎈", "balloonpop", "Balloon Pop",
            Color.FromRgb(0xFF, 0x9E, 0x2C), Color.FromRgb(0x0D, 0x1C, 0x26), Color.FromRgb(0x1E, 0x3F, 0x50))
        {
            ScoringSummary = "One point per balloon - there is no timer and no way to fail.",
            PrimaryGestureHint = "Touch a balloon with either hand",
            HowToPlay = new[]
            {
                "Touch a balloon with either hand to pop it. Both hands work at the same time.",
                "Balloons float up and drift, so small hand movements are fine - speed is not needed.",
                "There is no timer and no lose condition: this is the easiest way to confirm the sensor can see both your hands.",
                "Your total pops are recorded when you leave the game, so the stats page on this menu builds a history.",
            },
        };

        public static GameMenuTheme SpaceBlaster => new GameMenuTheme(
            "Space Blaster", "Aim with your hand, push to fire, hold the line.", "🚀", "spaceblaster", "Space Blaster",
            Color.FromRgb(0x33, 0xC5, 0xFF), Color.FromRgb(0x07, 0x0E, 0x1E), Color.FromRgb(0x14, 0x2A, 0x4A))
        {
            ScoringSummary = "15 points per asteroid destroyed. 3 lives per round.",
            PrimaryGestureHint = "Aim with your hand, push forward to fire",
            HowToPlay = new[]
            {
                "Move your right hand left and right to steer the ship along the bottom of the screen.",
                "Push your hand toward the sensor to fire a shot - the same push gesture you can practise in Gesture Lab.",
                "Large asteroids take two hits; the number drawn on them shows the hits remaining.",
                "Any asteroid that reaches the bottom costs a life, and you have three.",
            },
        };

        public static GameMenuTheme WhackAMole => new GameMenuTheme(
            "Whack-a-Mole", "Fast hands, 45 seconds, and moles that do not stay up for long.", "🔨", "whackamole", "Whack-a-Mole",
            Color.FromRgb(0xFF, 0x5A, 0x5A), Color.FromRgb(0x11, 0x1C, 0x0E), Color.FromRgb(0x23, 0x3E, 0x1A))
        {
            ScoringSummary = "Points per mole whacked in a 45-second round. Solo, local 1v1, or online 2v2.",
            PrimaryGestureHint = "Touch a mole with either hand",
            ExtraActionLabel = "🤝   Duel & team modes",
            ExtraActionHint = "Set up a local 1v1 or an online 2v2 instead of a solo round",
            HowToPlay = new[]
            {
                "Touch a mole with either hand while it is up to whack it. Both hands are tracked, so use whichever is free.",
                "Moles duck back down on their own - a swing at an empty hole counts as a miss.",
                "Rounds last 45 seconds. Play solo, a local 1v1 on this sensor, or a 2v2 against a paired online instance.",
                "Losing track of your body pauses the round instead of ending it, so simply step back into view.",
            },
        };

        public static GameMenuTheme SimonSays => new GameMenuTheme(
            "Simon Says", "Watch the tiles, then repeat the pattern with your body.", "🎵", "simonsays", "Simon Says",
            Color.FromRgb(0xFF, 0xD4, 0x47), Color.FromRgb(0x14, 0x0F, 0x24), Color.FromRgb(0x2C, 0x1F, 0x47))
        {
            ScoringSummary = "Your score is the round you reach before making a mistake.",
            PrimaryGestureHint = "Jump, crouch, lean and raise a hand",
            HowToPlay = new[]
            {
                "Watch the six tiles light up in order, then repeat that exact sequence with your body.",
                "The six moves are: raise left hand, raise right hand, jump, crouch, lean left and lean right.",
                "Each successful round adds one more move to the sequence.",
                "One wrong move ends the run - the stats page on this menu keeps your best round for comparison.",
            },
        };
    }
}
