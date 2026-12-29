namespace KinectSuite.Core.Multiplayer
{
    /// <summary>
    /// The nav sidebar/dashboard just swaps in a page with no constructor arguments (see
    /// <c>MainWindow.NavigateTo</c>), so there's no direct way to hand a chosen match mode
    /// to the page being navigated to. Modules/MultiplayerHubPage sets this immediately
    /// before navigating; the target game page reads and clears it in <c>OnActivated</c>.
    /// If it's empty (game opened directly from the dashboard/sidebar as usual), a game
    /// just falls back to Solo mode exactly as it always has.
    /// </summary>
    public static class PendingMatchRequest
    {
        public static MatchMode? Mode { get; private set; }
        public static string PeerUrl { get; private set; }

        public static void Set(MatchMode mode, string peerUrl = null)
        {
            Mode = mode;
            PeerUrl = peerUrl;
        }

        /// <summary>Reads and immediately resets to "no request", so re-activating the page
        /// later (nav away and back) doesn't accidentally re-trigger duel mode. Returns
        /// null mode when nothing was set, meaning "opened normally - fall back to letting
        /// the page show its own mode picker".</summary>
        public static (MatchMode? mode, string peerUrl) Consume()
        {
            var result = (Mode, PeerUrl);
            Mode = null;
            PeerUrl = null;
            return result;
        }
    }
}
