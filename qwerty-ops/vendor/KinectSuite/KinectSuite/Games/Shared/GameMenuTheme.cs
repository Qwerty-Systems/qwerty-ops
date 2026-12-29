using System.Windows.Media;

namespace KinectSuite.Games.Shared
{
    /// <summary>
    /// Everything the shared pre-game menu (<see cref="GameMenuOverlay"/>) needs to look
    /// and behave like one specific game: the title/tagline, the name its rounds are
    /// recorded under in <see cref="Core.Achievements"/>, the "how to play" text, and the
    /// palette + artwork key used by <see cref="GameArtwork"/> to draw a themed vector
    /// cover image.
    ///
    /// Kept deliberately plain-data (no XAML, no per-game control) so adding a game menu
    /// for a new game is just one more entry in <see cref="GameMenuPresets"/> instead of a
    /// new overlay implementation.
    /// </summary>
    public sealed class GameMenuTheme
    {
        /// <summary>Big title shown on the menu, e.g. "Fruit Ninja".</summary>
        public string Title { get; set; }

        /// <summary>Short marketing-style line under the title.</summary>
        public string Tagline { get; set; }

        /// <summary>Large emoji used as the game's "box logo" next to the artwork.</summary>
        public string Glyph { get; set; }

        /// <summary>Selects the vector cover scene drawn by <see cref="GameArtwork.Build"/>.</summary>
        public string ArtworkKey { get; set; }

        /// <summary>The exact game name rounds are recorded under via
        /// <c>Achievements.RecordScore</c> - this is how the menu finds the player's own
        /// high-score table and history for this game.</summary>
        public string ScoreGameName { get; set; }

        /// <summary>Primary theme colour (menu highlight, artwork glow).</summary>
        public Color Accent { get; set; } = Color.FromRgb(0x33, 0xC5, 0xFF);

        /// <summary>Backdrop gradient (top-left -> bottom-right) behind the menu.</summary>
        public Color BackdropFrom { get; set; } = Color.FromRgb(0x14, 0x16, 0x1C);
        public Color BackdropTo { get; set; } = Color.FromRgb(0x24, 0x2A, 0x38);

        /// <summary>One-line description of the scoring so the menu can hint at "how to win".</summary>
        public string ScoringSummary { get; set; }

        /// <summary>Bullet points shown on the menu's "How to play" screen.</summary>
        public string[] HowToPlay { get; set; } = new string[0];

        /// <summary>The gesture this game is actually driven by, shown as a "gesture check"
        /// hint on the menu so the player can verify it before starting a round.</summary>
        public string PrimaryGestureHint { get; set; }

        /// <summary>Optional extra menu card for a game with more than one way to start
        /// (Whack-a-Mole's 1v1 / team modes). Leave null and no card is shown.</summary>
        public string ExtraActionLabel { get; set; }

        /// <summary>Subtitle for <see cref="ExtraActionLabel"/>.</summary>
        public string ExtraActionHint { get; set; }

        public GameMenuTheme() { }

        public GameMenuTheme(string title, string tagline, string glyph, string artworkKey, string scoreGameName,
            Color accent, Color backdropFrom, Color backdropTo)
        {
            Title = title;
            Tagline = tagline;
            Glyph = glyph;
            ArtworkKey = artworkKey;
            ScoreGameName = scoreGameName;
            Accent = accent;
            BackdropFrom = backdropFrom;
            BackdropTo = backdropTo;
        }

        /// <summary>Accent as a reusable frozen brush (menus redraw highlights constantly,
        /// so avoiding a new SolidColorBrush per frame keeps the game loop allocation-free).</summary>
        public SolidColorBrush AccentBrush
        {
            get
            {
                var brush = new SolidColorBrush(Accent);
                brush.Freeze();
                return brush;
            }
        }
    }
}
