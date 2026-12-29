using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using KinectSuite.Core;
using KinectSuite.Core.Audio;
using Microsoft.Kinect;

namespace KinectSuite.Games.Shared
{
    /// <summary>
    /// The shared pre-game menu every game in the suite drops on top of itself: vector
    /// cover art, how-to-play, this game's own score history, a live sensor/gesture test
    /// strip, and - most importantly - four equivalent ways to drive it, so a game can
    /// never again "do nothing" because one input path is missing:
    ///
    ///   * hand cursor - either hand mapped to a cursor, hover a card, dwell to select
    ///   * body gestures - swipe/lean to move, jump or push forward to select
    ///   * keyboard - Up/Down, Enter, Esc
    ///   * mouse - hover to highlight, click to activate
    ///
    /// The owning page stays in charge of its own game state: it listens for
    /// <see cref="PlayRequested"/> to start or reset a round and <see cref="MenuOpened"/>
    /// to pause one, and ignores its own frames while <see cref="IsMenuOpen"/> is true.
    /// </summary>
    public partial class GameMenuOverlay : UserControl
    {
        /// <summary>How long a hand cursor must rest on a card before it activates. Long
        /// enough to be deliberate, short enough that the menu never feels stuck.</summary>
        public const double DwellSeconds = 1.3;

        private const double CursorDiameter = 22;
        private const double DwellRingGrowth = 44;
        private const double MoveSoundMinGapSeconds = 0.12;

        /// <summary>One menu card. Titles/subtitles are rebuilt on every activation so they
        /// can carry live data ("best: 240", "sensor not running", ...).</summary>
        private sealed class MenuEntry
        {
            public string Title;
            public string Subtitle;
            public Action Invoke;
        }

        private sealed class HandVisual
        {
            public Ellipse Dot;
            public Ellipse Ring;
            public bool Visible;
            public Point Position;
        }

        private GameMenuTheme _theme;
        private readonly List<MenuEntry> _entries = new List<MenuEntry>();
        private readonly Dictionary<JointType, HandVisual> _hands = new Dictionary<JointType, HandVisual>();
        private readonly KinectPlayerFocus _playerFocus = new KinectPlayerFocus();
        private readonly GestureEngine _gestures = new GestureEngine();

        private bool _active;
        private bool _subPanelOpen;
        private int _lastRoundScore;
        private int _dwellIndex = -1;
        private double _dwellProgress;
        private DateTime _gestureNavHoldUntil = DateTime.MinValue;
        private DateTime _lastMoveSound = DateTime.MinValue;
        private DateTime _lastSensorRetry = DateTime.MinValue;
        private string _lastGestureText = "none yet";
        private int _gestureCount;
        private int _trackedCount;
        private bool _sensorRunning;

        private Window _hostWindow;
        private readonly DispatcherTimer _sensorTimer;
        private const int BackCardIndex = -2;
        private DateTime _lastDwellTick = DateTime.MinValue;
        private bool _framesHooked;

        // --- input: keyboard, mouse and body gestures --------------------------------------
        // All four input paths funnel into the same SelectIndex / ActivateIndex pair.

        private void HookWindow()
        {
            var window = Window.GetWindow(this);
            if (window != null && !ReferenceEquals(window, _hostWindow))
            {
                UnhookWindow();
                _hostWindow = window;
                _hostWindow.PreviewKeyDown += OnHostKeyDown;
            }

            if (!_framesHooked)
            {
                KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
                _framesHooked = true;
            }
        }

        private void UnhookWindow()
        {
            if (_hostWindow != null)
            {
                _hostWindow.PreviewKeyDown -= OnHostKeyDown;
                _hostWindow = null;
            }

            if (_framesHooked)
            {
                KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
                _framesHooked = false;
            }
        }

        private void OnHostKeyDown(object sender, KeyEventArgs e)
        {
            if (!_active) return;

            if (!IsMenuOpen)
            {
                // Esc anywhere in a game opens this menu (and pauses the round behind it).
                if (e.Key == Key.Escape && !(Keyboard.FocusedElement is TextBox))
                {
                    OpenMenu(0);
                    e.Handled = true;
                }
                return;
            }

            switch (e.Key)
            {
                case Key.Up:
                    MoveSelection(-1);
                    e.Handled = true;
                    break;
                case Key.Down:
                    MoveSelection(1);
                    e.Handled = true;
                    break;
                case Key.Enter:
                case Key.Space:
                    ActivateSelected();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    // On a sub-screen Esc means "back"; on the menu itself it means "play".
                    if (_subPanelOpen) BackToMainMenu();
                    else ActivateIndex(0);
                    e.Handled = true;
                    break;
            }
        }

        private void MenuList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_active) return;
            if (MenuList.SelectedIndex >= 0) PlayMenuMove();
        }

        private void MenuList_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_active || _subPanelOpen) return;

            var item = ItemsControl.ContainerFromElement(MenuList, (DependencyObject)e.OriginalSource) as ListBoxItem;
            if (item == null) return;
            SelectIndex(MenuList.ItemContainerGenerator.IndexFromContainer(item), playSound: true);
        }

        private void MenuList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_active || _subPanelOpen) return;

            var item = ItemsControl.ContainerFromElement(MenuList, (DependencyObject)e.OriginalSource) as ListBoxItem;
            if (item == null) return;
            e.Handled = true;
            ActivateIndex(MenuList.ItemContainerGenerator.IndexFromContainer(item));
        }

        private void OnGestureRecognized(object sender, GestureEventArgs e)
        {
            if (!_active || !IsMenuOpen || e == null) return;

            _lastGestureText = e.Type.ToString();
            _gestureCount++;
            UpdateStatusStrip();

            // Full-body shortcuts, in parallel with the hand cursor + dwell. Moving or
            // picking this way also parks the hand cursor for a moment, so a swipe doesn't
            // immediately re-select whatever the hand happens to be resting over.
            switch (e.Type)
            {
                case GestureType.LeanLeft:
                case GestureType.SwipeLeft:
                case GestureType.SwipeUp:
                    MoveSelection(-1);
                    break;
                case GestureType.LeanRight:
                case GestureType.SwipeRight:
                case GestureType.SwipeDown:
                    MoveSelection(1);
                    break;
                case GestureType.Jump:
                case GestureType.PushForward:
                case GestureType.HandsUp:
                case GestureType.HandRaised:
                    ActivateSelected();
                    break;
                case GestureType.Crouch:
                    if (_subPanelOpen) BackToMainMenu();
                    break;
            }
        }

        private void SelectIndex(int index, bool playSound)
        {
            if (_subPanelOpen) return;
            if (index < 0 || index >= MenuList.Items.Count) return;
            if (MenuList.SelectedIndex == index) return;

            MenuList.SelectedIndex = index;
            if (playSound) PlayMenuMove();
        }

        private void MoveSelection(int delta)
        {
            if (_subPanelOpen) return;

            int count = MenuList.Items.Count;
            if (count == 0) return;

            int next = (MenuList.SelectedIndex + delta) % count;
            if (next < 0) next += count;

            MenuList.SelectedIndex = next;
            MenuList.ScrollIntoView(MenuList.Items[next]);
            _gestureNavHoldUntil = DateTime.Now.AddSeconds(1.5);
            PlayMenuMove();
        }

        private void ActivateSelected()
        {
            if (_subPanelOpen) return;
            ActivateIndex(MenuList.SelectedIndex);
        }

        private void ActivateIndex(int index)
        {
            if (index < 0 || index >= _entries.Count) return;
            SoundManager.Play(SoundEvent.MenuSelect);
            _entries[index].Invoke();
        }

        private void PlayMenuMove()
        {
            var now = DateTime.Now;
            if ((now - _lastMoveSound).TotalSeconds < MoveSoundMinGapSeconds) return;
            _lastMoveSound = now;
            SoundManager.Play(SoundEvent.MenuMove);
        }

        /// <summary>Card index under a point, or -1 when the point is not over a card.</summary>
        private int HitTestCards(Point point)
        {
            for (int i = 0; i < MenuList.Items.Count; i++)
            {
                var container = MenuList.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                if (container == null || container.ActualWidth <= 1) continue;
                if (BoundsOf(container).Contains(point)) return i;
            }
            return -1;
        }

        private bool HitTestBackCard(Point point) =>
            _subPanelOpen && SubBackButton.ActualWidth > 1 && BoundsOf(SubBackButton).Contains(point);

        /// <summary>An element's rectangle in this overlay's own coordinates - the same space
        /// the hand cursor is mapped into, so hit-testing is a plain Contains() call.</summary>
        private Rect BoundsOf(FrameworkElement element) =>
            element.TransformToAncestor(this).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        private void ActivateDwellTarget(int index)
        {
            if (index == BackCardIndex) BackToMainMenu();
            else ActivateIndex(index);
        }

        private void UpdateCursors()
        {
            foreach (var hand in _hands.Values)
            {
                if (!hand.Visible || !IsMenuOpen)
                {
                    HideHand(hand);
                    continue;
                }

                double size = CursorDiameter + DwellRingGrowth * _dwellProgress;

                hand.Dot.Visibility = Visibility.Visible;
                Canvas.SetLeft(hand.Dot, hand.Position.X - CursorDiameter / 2);
                Canvas.SetTop(hand.Dot, hand.Position.Y - CursorDiameter / 2);

                hand.Ring.Visibility = Visibility.Visible;
                hand.Ring.Opacity = 0.30 + 0.70 * _dwellProgress;
                hand.Ring.Width = size;
                hand.Ring.Height = size;
                Canvas.SetLeft(hand.Ring, hand.Position.X - size / 2);
                Canvas.SetTop(hand.Ring, hand.Position.Y - size / 2);
            }
        }

        private static void HideHand(HandVisual hand)
        {
            hand.Dot.Visibility = Visibility.Collapsed;
            hand.Ring.Visibility = Visibility.Collapsed;
        }

        private void UpdateDwellUi()
        {
            double track = (DwellFill.Parent as FrameworkElement)?.ActualWidth ?? 0;
            DwellFill.Width = Math.Max(0, track * Math.Min(1, _dwellProgress));

            if (_subPanelOpen)
            {
                DwellLabel.Text = "Rest a hand on ◀ Back to menu (or press Esc) to leave this screen.";
            }
            else if (_dwellProgress > 0)
            {
                DwellLabel.Text = $"Hold still to select: {_dwellProgress * 100:0}%";
            }
            else if (_hands.Values.Any(h => h.Visible))
            {
                DwellLabel.Text = "Hover a card with either hand and hold still for a moment to pick it.";
            }
            else
            {
                DwellLabel.Text = _trackedCount > 0
                    ? "Tracking you - raise a hand into frame to point at a card."
                    : "Step in front of the sensor to use the hand cursor (keyboard and mouse work meanwhile).";
            }
        }

        private void ResetDwell()
        {
            _dwellIndex = -1;
            _dwellProgress = 0;
            UpdateDwellUi();
        }

        // --- frame pump -------------------------------------------------------------------
        // Frames are already marshalled onto the UI thread by KinectManager, so everything
        // below can touch WPF directly.

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            if (!_active || !IsMenuOpen || e == null) return;

            var skeleton = _playerFocus.GetPrimary(e.Skeletons);
            _trackedCount = _playerFocus.TrackedCount(e.Skeletons);

            // Hand cursors are mapped onto the overlay's own layout size, so nothing can be
            // placed until that size is real: 0/NaN would reach the canvas as NaN, and WPF
            // rejects NaN for Canvas.Left/Top just as firmly as it rejects it for Line.X1.
            double w = Frame.ActualWidth > 1 ? Frame.ActualWidth : ActualWidth;
            double h = Frame.ActualHeight > 1 ? Frame.ActualHeight : ActualHeight;
            bool mappable = IsUsable(w) && IsUsable(h);

            foreach (var hand in _hands.Values) hand.Visible = false;

            if (skeleton == null || !mappable)
            {
                UpdateStatusStrip();
                ResetDwell();
                return;
            }

            // Feeding the shared recognizer is what the body-gesture shortcuts (and the
            // "last gesture" readout on the strip) are driven by.
            _gestures.Update(skeleton);

            foreach (var kvp in _hands)
            {
                if (!SkeletonMath.TryMapJointToScreen(skeleton, kvp.Key, w, h, out var screen)) continue;
                kvp.Value.Visible = true;
                kvp.Value.Position = screen;
            }

            AdvanceDwell(DateTime.Now);
            UpdateStatusStrip();
        }

        private void AdvanceDwell(DateTime now)
        {
            double dt = (now - _lastDwellTick).TotalSeconds;
            _lastDwellTick = now;
            if (dt <= 0 || dt > 0.4) dt = 1.0 / 30.0; // menu just opened, or a paused dispatch

            int hover = -1;
            foreach (var hand in _hands.Values)
            {
                if (!hand.Visible) continue;
                hover = HitTestCards(hand.Position);
                if (hover < 0 && HitTestBackCard(hand.Position)) hover = BackCardIndex;
                if (hover >= 0) break;
            }

            if (hover != _dwellIndex)
            {
                _dwellIndex = hover;
                _dwellProgress = 0;

                // The hand cursor also *selects* whatever it rests over. Keyboard/gesture
                // moves win for a moment after they fire so the two paths never fight.
                if (hover >= 0 && now > _gestureNavHoldUntil) SelectIndex(hover, playSound: true);
            }

            if (hover < 0)
            {
                _dwellProgress = 0;
            }
            else
            {
                _dwellProgress += dt / DwellSeconds;
                if (_dwellProgress >= 1)
                {
                    _dwellProgress = 0;
                    ActivateDwellTarget(hover);
                }
            }

            UpdateDwellUi();
            UpdateCursors();
        }

        public GameMenuOverlay()
        {
            InitializeComponent();

            GestureSettings.LoadInto(_gestures);
            _gestures.GestureRecognized += OnGestureRecognized;

            Frame.SizeChanged += Frame_SizeChanged;

            foreach (var joint in new[] { JointType.HandLeft, JointType.HandRight })
            {
                var dot = new Ellipse
                {
                    Width = CursorDiameter,
                    Height = CursorDiameter,
                    Fill = new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)),
                    Visibility = Visibility.Collapsed,
                };
                var ring = new Ellipse
                {
                    Width = CursorDiameter,
                    Height = CursorDiameter,
                    Fill = null,
                    StrokeThickness = 3,
                    Visibility = Visibility.Collapsed,
                };

                // Ring first so the dot always sits on top of it.
                CursorLayer.Children.Add(ring);
                CursorLayer.Children.Add(dot);
                _hands[joint] = new HandVisual { Dot = dot, Ring = ring };
            }

            // A once-a-second watchdog: while the menu is on screen and the sensor is not
            // running, keep retrying and say so, instead of silently doing nothing when the
            // player presses Play.
            _sensorTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(1),
            };
            _sensorTimer.Tick += SensorTimer_Tick;
        }

        // --- contract with the owning page ----------------------------------------------

        /// <summary>Raised when the player picks Play - the page starts or resets a round.</summary>
        public event Action PlayRequested;

        /// <summary>Raised whenever the menu becomes visible so the page can pause its round.</summary>
        public event Action MenuOpened;

        /// <summary>Raised for a game-specific entry (e.g. Whack-a-Mole's duel/team setup).</summary>
        public event Action ExtraActionRequested;

        /// <summary>Raised when the player leaves for the dashboard. When nothing handles it
        /// the overlay navigates there itself.</summary>
        public event Action ExitRequested;

        public bool IsMenuOpen => Visibility == Visibility.Visible;

        public GameMenuTheme Theme => _theme;

        /// <summary>Binds this overlay to one game's content. Safe to call on every
        /// activation: cards are rebuilt so their subtitles carry live stats/sensor state.</summary>
        public void Attach(GameMenuTheme theme)
        {
            _theme = theme ?? _theme;
            if (_theme == null) return;

            GlyphText.Text = _theme.Glyph ?? "🎮";
            TitleText.Text = _theme.Title ?? "Game";
            TaglineText.Text = _theme.Tagline ?? "";
            ScoreSummaryText.Text = _theme.ScoringSummary ?? "";
            GestureHintText.Text = (_theme.PrimaryGestureHint ?? "") +
                "  ·  check the strip at the bottom to confirm the sensor sees you before you start.";

            BackdropStop1.Color = _theme.BackdropFrom;
            BackdropStop2.Color = _theme.BackdropTo;
            ArtBorder.BorderBrush = _theme.AccentBrush;
            DwellFill.Background = _theme.AccentBrush;
            foreach (var hand in _hands.Values) hand.Ring.Stroke = _theme.AccentBrush;

            RebuildMenuItems();
        }

        /// <summary>Called from the page's <c>OnActivated</c>: hooks input and shows the menu.</summary>
        public void Begin()
        {
            _active = true;
            HookWindow();
            _playerFocus.Reset();
            _sensorRunning = KinectManager.Instance.IsRunning;
            OpenMenu(0);
            _sensorTimer.Start();
        }

        /// <summary>Called from the page's <c>OnDeactivated</c>: releases every hook so a
        /// background page never keeps listening to the keyboard or the sensor.</summary>
        public void End()
        {
            _active = false;
            _sensorTimer.Stop();
            UnhookWindow();
            CloseMenu();
        }

        /// <summary>Shows the menu (pausing the round behind it). A non-zero score adds a
        /// "last round" line so a game-over panel is never a dead end.</summary>
        public void OpenMenu(int lastRoundScore)
        {
            _lastRoundScore = Math.Max(0, lastRoundScore);
            LastRoundText.Text = _lastRoundScore > 0
                ? $"Last round: {_lastRoundScore}   ·   best: {BestScore()}"
                : "";

            ShowMainPanel();
            Visibility = Visibility.Visible;
            RebuildArtwork();
            UpdateStatusStrip();
            PlayMenuMove();
            MenuOpened?.Invoke();
        }

        public void CloseMenu()
        {
            Visibility = Visibility.Collapsed;
            ResetDwell();
            foreach (var hand in _hands.Values) HideHand(hand);
        }

        // --- artwork + layout -------------------------------------------------------------

        private void Frame_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!(e.NewSize.Width > 1) || !(e.NewSize.Height > 1)) return;

            // The cover keeps a rough 4:3 shape and scales with the page, so the same vector
            // scene reads well at any window size or DPI.
            double artWidth = Math.Max(240, e.NewSize.Width * 0.44);
            double artHeight = Math.Max(170, e.NewSize.Height * 0.40);
            if (Math.Abs(ArtCanvas.Width - artWidth) < 1 && Math.Abs(ArtCanvas.Height - artHeight) < 1) return;

            ArtCanvas.Width = artWidth;
            ArtCanvas.Height = artHeight;
            RebuildArtwork();
        }

        private void ArtCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RebuildArtwork();

        private void RebuildArtwork()
        {
            if (_theme == null) return;

            // ArtCanvas.Width/Height are NaN until Frame_SizeChanged has run once (that is
            // WPF's "auto" default), and NaN slips past a plain "<= 1" guard - which is how a
            // menu open used to fail with "'NaN' is not a valid value for property 'X1'".
            // Both candidates are therefore checked for finiteness before anything is drawn;
            // if neither is usable yet, Frame_SizeChanged will call back once layout is done.
            double w = ArtCanvas.ActualWidth;
            if (!IsUsable(w)) w = ArtCanvas.Width;
            double h = ArtCanvas.ActualHeight;
            if (!IsUsable(h)) h = ArtCanvas.Height;
            if (!IsUsable(w) || !IsUsable(h)) return;

            try
            {
                GameArtwork.Build(ArtCanvas, _theme, w, h);
            }
            catch (Exception ex)
            {
                // Cover art is decoration: a drawing problem must never block a round, and it
                // must never surface as a modal error dialog over the game either.
                ArtCanvas.Children.Clear();
                System.Diagnostics.Debug.WriteLine("Game menu artwork failed: " + ex);
            }
        }

        /// <summary>True when a layout value is a real, usable size - not NaN, not Infinity,
        /// and not the 0 of an element that has never been arranged.</summary>
        private static bool IsUsable(double size) =>
            !double.IsNaN(size) && !double.IsInfinity(size) && size > 1;

        // --- menu model -------------------------------------------------------------------

        private void BuildEntries()
        {
            _entries.Clear();

            _entries.Add(new MenuEntry
            {
                Title = "▶   Play",
                Subtitle = _theme.ScoringSummary,
                Invoke = () =>
                {
                    PlayRequested?.Invoke();
                    CloseMenu();
                },
            });

            _entries.Add(new MenuEntry
            {
                Title = "❓   How to play",
                Subtitle = "Rules, scoring and the gesture to practise",
                Invoke = ShowHowTo,
            });

            _entries.Add(new MenuEntry
            {
                Title = "📊   Stats & history",
                Subtitle = StatsSubtitle(),
                Invoke = ShowStats,
            });

            if (!string.IsNullOrWhiteSpace(_theme.ExtraActionLabel))
            {
                _entries.Add(new MenuEntry
                {
                    Title = _theme.ExtraActionLabel,
                    Subtitle = _theme.ExtraActionHint,
                    Invoke = () =>
                    {
                        ExtraActionRequested?.Invoke();
                        CloseMenu();
                    },
                });
            }

            _entries.Add(new MenuEntry
            {
                Title = "🔌   Retry sensor connection",
                Subtitle = SensorSubtitle(),
                Invoke = RetrySensor,
            });

            _entries.Add(new MenuEntry
            {
                Title = "⬅   Exit to dashboard",
                Subtitle = "Back to the Kinect Suite home screen",
                Invoke = RequestExit,
            });
        }

        /// <summary>Rebuilds the visible cards. Called on every activation so subtitles can
        /// carry fresh stats ("12 rounds · best 240") without any data binding plumbing.</summary>
        private void RebuildMenuItems()
        {
            if (_theme == null) return;

            BuildEntries();

            MenuList.SelectionChanged -= MenuList_SelectionChanged;
            MenuList.Items.Clear();

            foreach (var entry in _entries)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock
                {
                    Text = entry.Title,
                    FontSize = 19,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                });

                if (!string.IsNullOrWhiteSpace(entry.Subtitle))
                {
                    text.Children.Add(new TextBlock
                    {
                        Text = entry.Subtitle,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA3, 0xB2)),
                        Margin = new Thickness(0, 3, 0, 0),
                    });
                }

                MenuList.Items.Add(text);
            }

            MenuList.SelectionChanged += MenuList_SelectionChanged;
            if (MenuList.Items.Count > 0) MenuList.SelectedIndex = 0;
        }

        // --- how to play / stats sub-screens ----------------------------------------------

        private void ShowMainPanel()
        {
            _subPanelOpen = false;
            MainMenuPanel.Visibility = Visibility.Visible;
            SubPanelHost.Visibility = Visibility.Collapsed;
            RebuildMenuItems();
            ResetDwell();
        }

        private void BackToMainMenu()
        {
            SoundManager.Play(SoundEvent.MenuBack);
            ShowMainPanel();
        }

        private void SubBack_Click(object sender, RoutedEventArgs e) => BackToMainMenu();

        private void ShowHowTo()
        {
            OpenSubPanel("How to play", _theme.ScoreGameName);

            AddSubHeading("Scoring");
            AddSubLine(_theme.ScoringSummary);

            AddSubHeading("Step by step");
            foreach (var line in _theme.HowToPlay ?? new string[0]) AddSubBullet(line);

            AddSubHeading("Controls - any of these work");
            AddSubBullet("Hand cursor: hover a card and hold still for a moment to pick it.");
            AddSubBullet("Body gestures: lean or swipe left/right to move, jump or push forward to pick, crouch to go back.");
            AddSubBullet("Keyboard: Up/Down to move, Enter to pick, Esc to open or leave this menu.");
            AddSubBullet("Mouse: hover to highlight, click to pick - no sensor required.");
        }

        private void ShowStats()
        {
            OpenSubPanel("Stats & history", _theme.ScoreGameName);

            var scores = Achievements.LoadAllScores()
                .Where(s => string.Equals(s.GameName, _theme.ScoreGameName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            int best = scores.Count == 0 ? 0 : scores.Max(s => s.Score);
            double average = scores.Count == 0 ? 0 : scores.Average(s => s.Score);
            var last = scores.OrderByDescending(s => s.PlayedAt).FirstOrDefault();

            AddSubHeading("Your record");
            AddSubRow("Rounds played", scores.Count.ToString());
            AddSubRow("Best score", best.ToString());
            AddSubRow("Average score", scores.Count == 0 ? "-" : average.ToString("0.0"));
            AddSubRow("Last played", last == null ? "-" : last.PlayedAt.ToString("g"));

            AddSubHeading("Progress");
            AddSubRow("Level", $"{Achievements.Level}  ({Achievements.TotalXp} XP)");
            AddSubRow("Badges unlocked", $"{Achievements.UnlockedBadgeIds.Count} of {Achievements.AllBadges.Count}");

            var challenge = Achievements.GetTodayChallenge();
            AddSubHeading("Daily challenge");
            AddSubLine(challenge.Description + (Achievements.IsTodayChallengeComplete() ? "   ✔ complete" : ""));
            if (!string.Equals(challenge.GameName, _theme.ScoreGameName, StringComparison.OrdinalIgnoreCase))
                AddSubLine($"Today's challenge is in {challenge.GameName} - open that game's menu to go after it.");

            AddSubHeading("Recent rounds");
            var recent = scores.OrderByDescending(s => s.PlayedAt).Take(8).ToList();
            if (recent.Count == 0)
            {
                AddSubLine("Nothing recorded yet. Press Play and rounds will start showing up here - the full history also lives on the Achievements page.");
            }
            else
            {
                foreach (var record in recent)
                {
                    string who = string.IsNullOrWhiteSpace(record.PlayerName) ? "" : $"  ·  {record.PlayerName}";
                    AddSubRow(record.PlayedAt.ToString("g") + who, $"{record.Score} points");
                }
            }
        }

        private void OpenSubPanel(string title, string subtitle)
        {
            _subPanelOpen = true;
            SubTitleText.Text = title;
            SubSubtitleText.Text = subtitle ?? "";
            SubContent.Children.Clear();

            MainMenuPanel.Visibility = Visibility.Collapsed;
            SubPanelHost.Visibility = Visibility.Visible;
            ResetDwell();
        }

        // --- sub-screen building blocks ----------------------------------------------------

        private void AddSubHeading(string text)
        {
            SubContent.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, SubContent.Children.Count == 0 ? 0 : 14, 0, 4),
            });
        }

        private void AddSubLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            SubContent.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Foreground = SubBodyBrush,
                Margin = new Thickness(0, 2, 0, 0),
                LineHeight = 19,
            });
        }

        private void AddSubBullet(string text) => AddSubLine("•  " + text);

        /// <summary>Label/value row so the stats numbers line up in a column.</summary>
        private void AddSubRow(string label, string value)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new TextBlock
            {
                Text = label,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Foreground = SubBodyBrush,
            };
            var right = new TextBlock
            {
                Text = value,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(12, 0, 0, 0),
            };

            Grid.SetColumn(left, 0);
            Grid.SetColumn(right, 1);
            row.Children.Add(left);
            row.Children.Add(right);
            SubContent.Children.Add(row);
        }

        // --- live sensor / gesture strip ---------------------------------------------------

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static readonly Brush OkBrush = Frozen(0x7C, 0xFF, 0x6B);
        private static readonly Brush WarnBrush = Frozen(0xF2, 0xB6, 0x00);
        private static readonly Brush SubBodyBrush = Frozen(0xC7, 0xCE, 0xDA);

        private void UpdateStatusStrip()
        {
            var manager = KinectManager.Instance;
            bool running = manager.IsRunning;
            _sensorRunning = running;

            var sensor = manager.Sensor;
            string statusText = sensor == null ? "no Kinect detected" : sensor.Status.ToString();

            SensorStatusText.Text = running ? $"Sensor: running  ({statusText})" : $"Sensor: not running  ({statusText})";
            SensorDot.Fill = running ? OkBrush : WarnBrush;

            TrackingStatusText.Text = _trackedCount <= 0
                ? "no one in frame"
                : _trackedCount == 1 ? "1 player in frame" : $"{_trackedCount} players in frame";

            GestureStatusText.Text = _gestureCount == 0
                ? "gestures: waiting for one"
                : $"last gesture: {_lastGestureText}  (x{_gestureCount})";

            HandStatusText.Text = $"hand cursor:  L {Mark(JointType.HandLeft)}   R {Mark(JointType.HandRight)}";

            InputHintText.Text = running
                ? "Hold a hand over a card for a moment to pick it · or lean/swipe to move, jump or push forward to pick."
                : "No sensor needed for this bit: ↑ ↓ to move, Enter to pick, or hover and click with the mouse.";

            if (running)
            {
                TroubleshootText.Visibility = Visibility.Collapsed;
            }
            else
            {
                TroubleshootText.Visibility = Visibility.Visible;
                TroubleshootText.Text = string.IsNullOrEmpty(manager.LastStartupError)
                    ? "The games cannot see you until the sensor is running. Press \"Retry sensor connection\" above (or check Settings) - keyboard and mouse still work in the meantime."
                    : $"The games cannot see you until the sensor is running. Last sensor error: {manager.LastStartupError}";
            }
        }

        private string Mark(JointType joint) =>
            _hands.TryGetValue(joint, out var hand) && hand.Visible ? "●" : "○";

        private void SensorTimer_Tick(object sender, EventArgs e)
        {
            // Self-heal: a sensor that dropped out (unplugged, resumed from sleep, driver
            // hiccup) used to leave every game sitting there doing nothing. Retry on a slow
            // cadence while the menu is up, and always say plainly what state it is in.
            if (_active && !KinectManager.Instance.IsRunning &&
                (DateTime.Now - _lastSensorRetry).TotalSeconds >= 4)
            {
                _lastSensorRetry = DateTime.Now;
                KinectManager.Instance.EnsureStarted();
            }

            if (IsMenuOpen) UpdateStatusStrip();
        }

        private void RetrySensor()
        {
            _lastSensorRetry = DateTime.Now;
            KinectManager.Instance.EnsureStarted();
            UpdateStatusStrip();
            RebuildMenuItems();
        }

        private void RequestExit()
        {
            var handler = ExitRequested;
            if (handler != null)
            {
                handler();
                return;
            }

            SoundManager.Play(SoundEvent.MenuBack);
            CloseMenu();

            // Nothing handled it, so do the obvious thing ourselves.
            (Window.GetWindow(this) as KinectSuite.MainWindow)?.NavigateToKey("dashboard");
        }

        private int BestScore()
        {
            if (_theme == null) return 0;
            var top = Achievements.TopScores(_theme.ScoreGameName, 1);
            return top.Count > 0 ? top[0].Score : 0;
        }

        private string StatsSubtitle()
        {
            if (_theme == null) return "";

            var scores = Achievements.LoadAllScores()
                .Where(s => string.Equals(s.GameName, _theme.ScoreGameName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (scores.Count == 0) return "No rounds recorded yet";
            return $"{scores.Count} round{(scores.Count == 1 ? "" : "s")}  ·  best {scores.Max(s => s.Score)}";
        }

        private string SensorSubtitle() => KinectManager.Instance.IsRunning
            ? "Sensor is running - press to restart it if tracking looks wrong"
            : "Sensor not connected - press to try again";
    }
}
