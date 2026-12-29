using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KinectSuite.Core;
using KinectSuite.Games.Shared;
using KinectSuite.Core.Audio;
using KinectSuite.Core.Multiplayer;
using KinectSuite.Core.Networking;
using KinectSuite.Core.Sharing;
using Microsoft.Kinect;

namespace KinectSuite.Games.WhackAMole
{
    /// <summary>
    /// The suite's flagship multiplayer game - see docs/MULTIPLAYER.md for the full
    /// picture. Three modes:
    ///   Solo    - exactly how this game always worked: one person, one score.
    ///   1v1     - two people duel in front of the *same* sensor. The grid splits into a
    ///             P1 column, a shared middle column, and a P2 column; whoever's hand
    ///             lands on a mole scores it for them.
    ///   Team    - "2v2" without a second sensor: each of two paired KinectSuite
    ///             instances plays its own Solo round representing one team, then
    ///             publishes/fetches results over the local API server to combine into a
    ///             Team A vs Team B outcome.
    /// </summary>
    public partial class WhackAMolePage : UserControl, IModulePage
    {
        private const int Cols = 3, Rows = 3;
        private const double RoundSeconds = GameBalance.WhackAMole.RoundSeconds;

        private readonly MoleEntity[] _moles = new MoleEntity[Cols * Rows];
        private readonly Dictionary<PlayerSlot, Dictionary<JointType, Point>> _handPositions =
            new Dictionary<PlayerSlot, Dictionary<JointType, Point>>
            {
                { PlayerSlot.P1, new Dictionary<JointType, Point>() },
                { PlayerSlot.P2, new Dictionary<JointType, Point>() },
            };
        private readonly Random _rng = new Random();
        private readonly DualPlayerTracker _tracker = new DualPlayerTracker();

        private MatchState _match;
        private TeamMatchClient _teamClient;
        private DateTime _lastFrameTime;
        private DateTime _lastSpawnAttempt;
        private double _timeRemaining;
        private bool _running;
        private bool _roundEndedForLocalPlayer; // Team mode: local round is over, waiting on peer
        private double _untrackedSeconds; // how long the required player(s) have been out of frame
        private readonly MouseKeyboardFallback _fallback = new MouseKeyboardFallback();
        private Point? _mouseCursor; // mouse fallback acts as a P1 hand

        public WhackAMolePage()
        {
            InitializeComponent();
            for (int i = 0; i < _moles.Length; i++) _moles[i] = new MoleEntity { HoleIndex = i };
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
            CompositionTarget.Rendering += OnRendering;
            _fallback.IsGameRunning = () => _running && ModeSelectPanel.Visibility != Visibility.Visible;
            _fallback.IsMenuOpen = () => Menu != null && Menu.IsMenuOpen;
            _fallback.MouseMovedTo += (s, p) => { _mouseCursor = p; };
            _fallback.MouseClickedAt += (s, p) => { _mouseCursor = p; TryWhackAt(p, PlayerSlot.P1); };
            _fallback.HookMouse(GameCanvas);

            // The shared pre-game menu sits in front of the page's own mode panel: Play starts
            // a solo round, and its extra card hands over to the 1v1 / team setup.
            Menu.PlayRequested -= Menu_PlayRequested;
            Menu.PlayRequested += Menu_PlayRequested;
            Menu.MenuOpened -= Menu_MenuOpened;
            Menu.MenuOpened += Menu_MenuOpened;
            Menu.ExtraActionRequested -= Menu_ExtraActionRequested;
            Menu.ExtraActionRequested += Menu_ExtraActionRequested;
            Menu.Attach(GameMenuPresets.WhackAMole);
            Menu.Begin();

            var (mode, peerUrl) = PendingMatchRequest.Consume();
            if (mode == null)
            {
                ShowModeSelectPanel();
            }
            else
            {
                // Someone asked us to join a specific match - go straight into it.
                BeginMatch(mode.Value, peerUrl);
                Menu.CloseMenu();
            }
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
            CompositionTarget.Rendering -= OnRendering;
            _fallback.Dispose();
            Menu.End();
        }

        /// <summary>Menu "Play" - a solo round on this sensor.</summary>
        private void Menu_PlayRequested() => BeginMatch(MatchMode.Solo, null);

        /// <summary>The menu is on screen, so freeze the round behind it.</summary>
        private void Menu_MenuOpened() => _running = false;

        /// <summary>Menu "Duel &amp; team modes" - hand over to the page's own mode panel.</summary>
        private void Menu_ExtraActionRequested() => ShowModeSelectPanel();

        // ---- Mode selection ----------------------------------------------------------

        private void ShowModeSelectPanel()
        {
            _running = false;
            ModeSelectPanel.Visibility = Visibility.Visible;
            GameOverPanel.Visibility = Visibility.Collapsed;
            TeamSetupPanel.Visibility = Visibility.Collapsed;
        }

        private void StartSolo_Click(object sender, RoutedEventArgs e) => BeginMatch(MatchMode.Solo, null);
        private void StartOneVOne_Click(object sender, RoutedEventArgs e) => BeginMatch(MatchMode.OneVOne, null);

        private void ShowTeamSetup_Click(object sender, RoutedEventArgs e)
        {
            PeerUrlBox.Text = AppConfig.Get(AppConfig.Keys.MultiplayerPeerUrl, PeerUrlBox.Text);
            TeamSetupPanel.Visibility = Visibility.Visible;
        }

        private void StartTeam_Click(object sender, RoutedEventArgs e)
        {
            string peerUrl = PeerUrlBox.Text.Trim();
            AppConfig.Set(AppConfig.Keys.MultiplayerPeerUrl, peerUrl);
            AppConfig.Save();
            BeginMatch(MatchMode.TeamTwoVTwo, peerUrl);
        }

        private void ChangeMode_Click(object sender, RoutedEventArgs e) => ShowModeSelectPanel();

        private void BeginMatch(MatchMode mode, string peerUrl)
        {
            _match = new MatchState("Whack-a-Mole", mode);
            _teamClient = mode == MatchMode.TeamTwoVTwo ? new TeamMatchClient { PeerBaseUrl = peerUrl } : null;
            _tracker.Reset();

            ModeSubtitle.Text = mode switch
            {
                MatchMode.OneVOne => "1v1 duel: P1 takes the left column, P2 the right, middle column is up for grabs.",
                MatchMode.TeamTwoVTwo => "Team match: your score becomes your team's score once the paired instance reports in.",
                _ => $"Touch the moles with either hand before they duck back down. {GameBalance.WhackAMole.RoundSeconds:0}-second rounds.",
            };
            P2ScoreText.Visibility = mode == MatchMode.Solo ? Visibility.Collapsed : Visibility.Visible;

            ModeSelectPanel.Visibility = Visibility.Collapsed;
            ResetGame();
        }

        // ---- Round lifecycle -----------------------------------------------------------

        private void ResetGame()
        {
            foreach (var m in _moles) { m.IsUp = false; m.Whacked = false; m.TimeInState = 0; m.Owner = null; }
            _match.Reset();
            _timeRemaining = RoundSeconds;
            _running = true;
            _roundEndedForLocalPlayer = false;
            _lastFrameTime = DateTime.Now;
            _lastSpawnAttempt = DateTime.Now;
            GameOverPanel.Visibility = Visibility.Collapsed;
            TrackingLostOverlay.Visibility = Visibility.Collapsed;
            _untrackedSeconds = 0;
            BadgeUnlockText.Visibility = Visibility.Collapsed;
            CheckPeerButton.Visibility = Visibility.Collapsed;
            SoundManager.Play(SoundEvent.Countdown);
            UpdateHud();
        }

        private void Restart_Click(object sender, RoutedEventArgs e)
        {
            if (_match == null) { ShowModeSelectPanel(); return; }
            ResetGame();
        }

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            if (_match == null) return;

            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;
            if (_match.Mode == MatchMode.OneVOne)
            {
                _tracker.Update(e.Skeletons);
                CaptureHands(_tracker.GetSkeleton(PlayerSlot.P1), PlayerSlot.P1, w, h);
                CaptureHands(_tracker.GetSkeleton(PlayerSlot.P2), PlayerSlot.P2, w, h);
            }
            else
            {
                var skeleton = KinectManager.PrimarySkeleton(e.Skeletons);
                CaptureHands(skeleton, PlayerSlot.P1, w, h);
                _handPositions[PlayerSlot.P2].Clear();
            }
        }

        private void CaptureHands(Skeleton skeleton, PlayerSlot slot, double w, double h)
        {
            var target = _handPositions[slot];
            if (skeleton == null) { target.Clear(); return; }

            foreach (var joint in new[] { JointType.HandLeft, JointType.HandRight })
            {
                if (SkeletonMath.TryMapJointToScreen(skeleton, joint, w, h, out var screen))
                    target[joint] = screen;
            }
        }

        /// <summary>Freezes the round clock and mole spawns if the player(s) this mode
        /// needs have stepped out of the sensor's view, instead of silently burning round
        /// time while nobody's there to play - a jog to grab a towel shouldn't cost a
        /// competitive 1v1 the round. Returns true while paused (caller should skip
        /// ticking gameplay for that frame but still render).</summary>
        private bool UpdateTrackingLossPause(double dt)
        {
            const double gracePeriodSeconds = 0.75;

            bool everyoneNeededIsTracked = _handPositions[PlayerSlot.P1].Count > 0 &&
                (_match.Mode != MatchMode.OneVOne || _handPositions[PlayerSlot.P2].Count > 0);

            if (everyoneNeededIsTracked)
            {
                _untrackedSeconds = 0;
                if (TrackingLostOverlay.Visibility == Visibility.Visible) TrackingLostOverlay.Visibility = Visibility.Collapsed;
                return false;
            }

            _untrackedSeconds += dt;
            if (_untrackedSeconds < gracePeriodSeconds) return false; // brief blips don't pause

            TrackingLostText.Text = _match.Mode == MatchMode.OneVOne
                ? "Both players need to be in view to continue"
                : "Step back into the sensor's view";
            TrackingLostOverlay.Visibility = Visibility.Visible;
            return true;
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (!_running) return;

            var now = DateTime.Now;
            double dt = Math.Min(0.05, (now - _lastFrameTime).TotalSeconds);
            _lastFrameTime = now;

            if (UpdateTrackingLossPause(dt)) { Render(); return; } // frozen this frame - still draw, but don't tick the round

            _timeRemaining -= dt;
            if (_timeRemaining <= 0) { _timeRemaining = 0; EndGame(); }

            // Both of these ramp across the round from GameBalance: moles start generous (1.6 s up)
            // and tighten to 0.55 s, and spawn attempts speed up from 620 ms to 380 ms.
            double elapsed = RoundSeconds - _timeRemaining;
            double spawnAttemptMilliseconds = GameBalance.Ramp(elapsed, GameBalance.WhackAMole.SpawnAttemptMsFrom, GameBalance.WhackAMole.SpawnAttemptMsTo, RoundSeconds);

            if (now - _lastSpawnAttempt > TimeSpan.FromMilliseconds(spawnAttemptMilliseconds))
            {
                _lastSpawnAttempt = now;
                TryPopMole();
            }

            foreach (var m in _moles)
            {
                if (!m.IsUp) continue;
                m.TimeInState += dt;
                if (m.TimeInState > m.UpDuration && !m.Whacked)
                {
                    m.IsUp = false; // missed
                    SoundManager.Play(SoundEvent.Miss);
                    m.TimeInState = 0;
                }
                else if (m.Whacked && m.TimeInState > 0.25)
                {
                    m.IsUp = false;
                    m.Whacked = false;
                    m.TimeInState = 0;
                }
            }

            CheckWhacks();
            Render();
            UpdateHud();
        }

        private void TryPopMole()
        {
            var downMoles = _moles.Where(m => !m.IsUp).ToList();
            if (downMoles.Count == 0) return;
            var mole = downMoles[_rng.Next(downMoles.Count)];
            mole.IsUp = true;
            mole.Whacked = false;
            mole.TimeInState = 0;
            mole.UpDuration = GameBalance.Ramp(RoundSeconds - _timeRemaining, GameBalance.WhackAMole.UpDurationFrom, GameBalance.WhackAMole.UpDurationTo, RoundSeconds);
            mole.Owner = _match.Mode == MatchMode.OneVOne ? OwnerForColumn(mole.HoleIndex % Cols) : (PlayerSlot?)null;
        }

        // Left column -> P1 only, right column -> P2 only, middle column -> shared (null).
        private static PlayerSlot? OwnerForColumn(int col) => col == 0 ? PlayerSlot.P1 : col == Cols - 1 ? PlayerSlot.P2 : (PlayerSlot?)null;

        private void CheckWhacks()
        {
            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;

            foreach (var m in _moles)
            {
                if (!m.IsUp || m.Whacked) continue;
                var holeCenter = HoleCenter(m.HoleIndex, w, h);

                foreach (var slot in new[] { PlayerSlot.P1, PlayerSlot.P2 })
                {
                    if (m.Owner.HasValue && m.Owner.Value != slot) continue;
                    if (slot == PlayerSlot.P2 && _match.Mode != MatchMode.OneVOne) continue; // no physical P2 outside 1v1

                    foreach (var hand in _handPositions[slot].Values)
                    {
                        if ((hand - holeCenter).Length <= 55)
                        {
                            AwardWhack(m, slot);
                            break;
                        }
                    }
                    if (m.Whacked) break;
                }

                // Mouse fallback hovers like a P1 hand: dwell on a mole to whack it.
                if (!m.Whacked && _mouseCursor.HasValue && _match.Mode == MatchMode.Solo)
                {
                    if (!m.Owner.HasValue || m.Owner.Value == PlayerSlot.P1)
                    {
                        if ((_mouseCursor.Value - holeCenter).Length <= 55)
                            AwardWhack(m, PlayerSlot.P1);
                    }
                }
            }
        }

        private void AwardWhack(MoleEntity m, PlayerSlot slot)
        {
            m.Whacked = true;
            m.TimeInState = 0;
            _match.AddScore(slot, 10);
            SoundManager.Play(SoundEvent.Hit);
        }

        private void TryWhackAt(Point p, PlayerSlot slot)
        {
            if (!_running || _match == null) return;
            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;
            foreach (var m in _moles)
            {
                if (!m.IsUp || m.Whacked) continue;
                if (m.Owner.HasValue && m.Owner.Value != slot) continue;
                if (slot == PlayerSlot.P2 && _match.Mode != MatchMode.OneVOne) continue;
                if ((p - HoleCenter(m.HoleIndex, w, h)).Length <= 60)
                {
                    AwardWhack(m, slot);
                    return;
                }
            }
        }

        private Point HoleCenter(int index, double w, double h)
        {
            int col = index % Cols, row = index / Cols;
            double cellW = w / Cols, cellH = h / Rows;
            return new Point(cellW * (col + 0.5), cellH * (row + 0.5));
        }

        private void Render()
        {
            GameCanvas.Children.Clear();
            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;

            if (_match.Mode == MatchMode.OneVOne)
            {
                var divider = new Rectangle { Width = 2, Height = h, Fill = Brushes.White, Opacity = 0.25 };
                Canvas.SetLeft(divider, w / 2 - 1);
                Canvas.SetTop(divider, 0);
                GameCanvas.Children.Add(divider);
            }

            for (int i = 0; i < _moles.Length; i++)
            {
                var center = HoleCenter(i, w, h);
                var m = _moles[i];
                var holeTint = m.Owner == PlayerSlot.P1 ? Brushes.SaddleBrown
                             : m.Owner == PlayerSlot.P2 ? Brushes.DarkOliveGreen
                             : Brushes.SaddleBrown;

                var hole = new Ellipse { Width = 100, Height = 40, Fill = holeTint };
                Canvas.SetLeft(hole, center.X - 50);
                Canvas.SetTop(hole, center.Y + 20);
                GameCanvas.Children.Add(hole);

                if (m.IsUp)
                {
                    var body = new Ellipse { Width = 70, Height = 70, Fill = m.Whacked ? Brushes.Gray : Brushes.Peru, Stroke = Brushes.Black, StrokeThickness = 2 };
                    Canvas.SetLeft(body, center.X - 35);
                    Canvas.SetTop(body, center.Y - (m.Whacked ? 10 : 30));
                    GameCanvas.Children.Add(body);
                }
            }

            AddHandCursors(PlayerSlot.P1, (Brush)FindResource("AccentBrush"));
            if (_match.Mode == MatchMode.OneVOne) AddHandCursors(PlayerSlot.P2, (Brush)FindResource("AccentBrush2"));
        }

        private void AddHandCursors(PlayerSlot slot, Brush brush)
        {
            foreach (var hand in _handPositions[slot].Values)
            {
                var cursor = new Ellipse { Width = 26, Height = 26, Fill = brush, Opacity = 0.85 };
                Canvas.SetLeft(cursor, hand.X - 13);
                Canvas.SetTop(cursor, hand.Y - 13);
                GameCanvas.Children.Add(cursor);
            }
            if (slot == PlayerSlot.P1 && _mouseCursor.HasValue && _match?.Mode == MatchMode.Solo)
            {
                var mouse = new Ellipse { Width = 18, Height = 18, Fill = Brushes.White, Opacity = 0.9, Stroke = Brushes.Black, StrokeThickness = 1 };
                Canvas.SetLeft(mouse, _mouseCursor.Value.X - 9);
                Canvas.SetTop(mouse, _mouseCursor.Value.Y - 9);
                GameCanvas.Children.Add(mouse);
            }
        }

        private void UpdateHud()
        {
            ScoreText.Text = $"{_match?.P1Label ?? "Score"}: {_match?.P1Score ?? 0}";
            if (_match != null && _match.Mode != MatchMode.Solo)
                P2ScoreText.Text = $"{_match.P2Label}: {_match.P2Score}";
            TimeText.Text = $"Time: {Math.Ceiling(_timeRemaining):0}";
        }

        private void EndGame()
        {
            _running = false;
            GameOverPanel.Visibility = Visibility.Visible;

            switch (_match.Mode)
            {
                case MatchMode.Solo:
                    GameOverTitle.Text = "Time's Up!";
                    FinalScoreText.Text = $"Final score: {_match.P1Score}";
                    SoundManager.Play(SoundEvent.RoundEnd);
                    ShowUnlockedBadges(Achievements.RecordScore("Whack-a-Mole", _match.P1Score));
                    break;

                case MatchMode.OneVOne:
                    GameOverTitle.Text = "Round Over!";
                    FinalScoreText.Text = _match.WinnerBannerText();
                    var winner = _match.DetermineWinner();
                    SoundManager.Play(winner == PlayerSlot.P1 ? SoundEvent.DuelWin : winner == PlayerSlot.P2 ? SoundEvent.DuelLose : SoundEvent.RoundEnd);
                    ShowUnlockedBadges(Achievements.RecordScore("Whack-a-Mole", _match.P1Score, isDuel: true, won: winner == PlayerSlot.P1));
                    break;

                case MatchMode.TeamTwoVTwo:
                    GameOverTitle.Text = "Your side is done!";
                    FinalScoreText.Text = $"Your team scored {_match.P1Score}. Waiting on the other team's result...";
                    CheckPeerButton.Visibility = Visibility.Visible;
                    _roundEndedForLocalPlayer = true;
                    SoundManager.Play(SoundEvent.RoundEnd);
                    IntegrationsHub.Api.PublishMatchResult(_match.ToResult());
                    ShowUnlockedBadges(Achievements.RecordScore("Whack-a-Mole", _match.P1Score, isDuel: true, won: null));
                    break;
            }
        }

        private void ShareScore_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string headline = _match.Mode == MatchMode.Solo ? _match.P1Score.ToString() : _match.WinnerBannerText();
                string subtext = _match.Mode == MatchMode.Solo ? "Final score" : $"{_match.P1Label} {_match.P1Score} - {_match.P2Score} {_match.P2Label}";
                string playerName = AppConfig.Get(AppConfig.Keys.PlayerDisplayName, "Player");
                string path = ScoreCardExporter.Export("Whack-a-Mole", headline, subtext, playerName);
                ShareStatusText.Text = $"Saved to {path}";
            }
            catch (Exception ex)
            {
                ShareStatusText.Text = "Couldn't save score card: " + ex.Message;
            }
        }

        private async void CheckPeer_Click(object sender, RoutedEventArgs e)
        {
            if (_teamClient == null || !_roundEndedForLocalPlayer) return;

            CheckPeerButton.IsEnabled = false;
            CheckPeerButton.Content = "Checking...";
            var peerResult = await _teamClient.FetchPeerResultAsync();
            CheckPeerButton.IsEnabled = true;
            CheckPeerButton.Content = "Check for Team B's result";

            if (peerResult == null)
            {
                FinalScoreText.Text = $"Your team scored {_match.P1Score}. The other team hasn't reported in yet - try again shortly.";
                return;
            }

            _match.SetPeerScore(peerResult.P1Score); // what they published as *their* local score
            FinalScoreText.Text = _match.WinnerBannerText();
            CheckPeerButton.Visibility = Visibility.Collapsed;
        }

        private void ShowUnlockedBadges(List<Badge> unlocked)
        {
            if (unlocked == null || unlocked.Count == 0) { BadgeUnlockText.Visibility = Visibility.Collapsed; return; }
            BadgeUnlockText.Text = "Badge unlocked: " + string.Join(", ", unlocked.Select(b => b.Name));
            BadgeUnlockText.Visibility = Visibility.Visible;
            SoundManager.Play(SoundEvent.BadgeUnlock);
        }
    }
}
