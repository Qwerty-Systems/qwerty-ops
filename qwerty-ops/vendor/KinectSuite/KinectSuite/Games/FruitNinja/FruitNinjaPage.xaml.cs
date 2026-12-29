using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KinectSuite.Core;
using KinectSuite.Core.Audio;
using KinectSuite.Games.Shared;
using Microsoft.Kinect;

namespace KinectSuite.Games.FruitNinja
{
    /// <summary>
    /// Slice fruit by swiping either hand through it; avoid bombs. Hand positions are
    /// mapped from Kinect skeleton space to canvas pixels every frame and kept as a
    /// short fading trail, which doubles as the "blade" used for collision testing.
    /// </summary>
    public partial class FruitNinjaPage : UserControl, IModulePage
    {
        private const double Gravity = 620; // px/s^2

        private readonly List<FruitEntity> _fruits = new List<FruitEntity>();
        private readonly Dictionary<JointType, List<(Point pt, DateTime t)>> _trails = new Dictionary<JointType, List<(Point, DateTime)>>
        {
            { JointType.HandLeft, new List<(Point, DateTime)>() },
            { JointType.HandRight, new List<(Point, DateTime)>() },
        };
        private readonly Dictionary<JointType, Polyline> _trailLines = new Dictionary<JointType, Polyline>();

        private DateTime _lastFrameTime;
        private DateTime _lastSpawn = DateTime.MinValue;
        private DateTime _runStartedUtc = DateTime.MinValue;
        private TimeSpan _spawnInterval = TimeSpan.FromSeconds(GameBalance.FruitNinja.SpawnIntervalFrom);
        private int _score;
        private int _lives;
        private int _combo;
        private DateTime _lastSliceTime;
        private bool _running;
        private readonly Random _rng = new Random();
        private readonly KinectPlayerFocus _playerFocus = new KinectPlayerFocus();
        private readonly MouseKeyboardFallback _fallback = new MouseKeyboardFallback();
        private readonly List<(Point pt, DateTime t)> _mouseTrail = new List<(Point, DateTime)>();
        private Point? _lastMousePoint;
        private int _missedUntilRestoreLives; // combo-breaker shield: a miss while combo is hot costs the streak, not a life


        public FruitNinjaPage()
        {
            InitializeComponent();
            foreach (var joint in _trails.Keys.ToList())
            {
                var line = new Polyline { Stroke = Brushes.White, StrokeThickness = 6, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0.85 };
                _trailLines[joint] = line;
            }
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
            CompositionTarget.Rendering += OnRendering;
            _playerFocus.Reset();
            _fallback.IsGameRunning = () => _running;
            _fallback.IsMenuOpen = () => Menu != null && Menu.IsMenuOpen;
            _fallback.MouseMovedTo += Fallback_MouseMoved;
            _fallback.MouseClickedAt += Fallback_MouseClicked;
            _fallback.KeyPressed += Fallback_KeyPressed;
            _fallback.HookMouse(GameCanvas);
            // Hook after layout so Window.GetWindow resolves; harmless if deferred.
            Dispatcher.BeginInvoke(new Action(() => { try { _fallback.HookKeyboard(this); } catch { } }),
                System.Windows.Threading.DispatcherPriority.Loaded);

            // The shared pre-game menu owns "what starts a round" now: the board is reset
            // here, but nothing moves until the player picks Play.
            Menu.PlayRequested -= Menu_PlayRequested;
            Menu.PlayRequested += Menu_PlayRequested;
            Menu.MenuOpened -= Menu_MenuOpened;
            Menu.MenuOpened += Menu_MenuOpened;
            Menu.Attach(GameMenuPresets.FruitNinja);
            Menu.Begin();

            ResetGame();
            _running = false;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
            CompositionTarget.Rendering -= OnRendering;
            _fallback.MouseMovedTo -= Fallback_MouseMoved;
            _fallback.MouseClickedAt -= Fallback_MouseClicked;
            _fallback.KeyPressed -= Fallback_KeyPressed;
            _fallback.Dispose();
            Menu.End();
        }

        /// <summary>Menu "Play" - a fresh round, exactly like the in-page Play Again button.</summary>
        private void Menu_PlayRequested() => ResetGame();

        /// <summary>The menu is on screen, so freeze the round behind it.</summary>
        private void Menu_MenuOpened() => _running = false;

        private void ResetGame()
        {
            _fruits.Clear();
            GameCanvas.Children.Clear();
            foreach (var line in _trailLines.Values) GameCanvas.Children.Add(line);
            foreach (var trail in _trails.Values) trail.Clear();
            _mouseTrail.Clear();
            _lastMousePoint = null;

            _score = 0;
            _lives = GameBalance.FruitNinja.Lives;
            _combo = 0;
            _missedUntilRestoreLives = 0;
            _runStartedUtc = DateTime.UtcNow;
            _running = true;
            _lastFrameTime = DateTime.Now;
            _lastSpawn = DateTime.Now;
            GameOverPanel.Visibility = Visibility.Collapsed;
            SoundManager.Play(SoundEvent.Countdown);
            UpdateHud();
        }

        private void Restart_Click(object sender, RoutedEventArgs e) => ResetGame();

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            var skeleton = _playerFocus.GetPrimary(e.Skeletons);
            UpdateTrackingHud(e.Skeletons, skeleton);
            if (skeleton == null || !_running) return;

            UpdateHandTrail(skeleton, JointType.HandLeft);
            UpdateHandTrail(skeleton, JointType.HandRight);
        }

        private void UpdateTrackingHud(Skeleton[] all, Skeleton active)
        {
            if (TrackingText == null) return;
            int n = _playerFocus.TrackedCount(all);
            TrackingText.Text = active == null
                ? "Step into frame so the sensor can see you"
                : (n > 1 ? $"Player locked ({n} people in frame)" : "Tracking active");
        }

        private void UpdateHandTrail(Skeleton skeleton, JointType joint)
        {
            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;
            if (!SkeletonMath.TryMapJointToScreen(skeleton, joint, w, h, out var screen)) return;

            double sx = screen.X;
            double sy = screen.Y;

            var trail = _trails[joint];
            var now = DateTime.Now;
            trail.Add((new Point(sx, sy), now));
            trail.RemoveAll(p => (now - p.t).TotalSeconds > 0.18);
            if (trail.Count > 14) trail.RemoveRange(0, trail.Count - 14);
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (!_running) return;

            var now = DateTime.Now;
            double dt = Math.Min(0.05, (now - _lastFrameTime).TotalSeconds);
            _lastFrameTime = now;

            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;

            MaybeSpawnFruit(w, h);
            UpdatePhysics(dt, h);
            DetectSlices();
            Render(w, h);
        }

        private void MaybeSpawnFruit(double w, double h)
        {
            if (DateTime.Now - _lastSpawn < _spawnInterval) return;
            _lastSpawn = DateTime.Now;

            _fruits.Add(FruitEntity.SpawnRandom(w, h, allowBomb: _score >= GameBalance.FruitNinja.BombAfterScore));

            // Time-based ramp (GameBalance). The old curve keyed off the score, so the better you
            // were doing the harder it got within seconds - the opposite of a warm-up.
            double elapsed = GameBalance.ElapsedSeconds(_runStartedUtc);
            _spawnInterval = TimeSpan.FromSeconds(GameBalance.Ramp(elapsed, GameBalance.FruitNinja.SpawnIntervalFrom, GameBalance.FruitNinja.SpawnIntervalTo, GameBalance.FruitNinja.RampSeconds));
        }

        private void UpdatePhysics(double dt, double canvasHeight)
        {
            foreach (var f in _fruits) f.Update(dt, Gravity);

            for (int i = _fruits.Count - 1; i >= 0; i--)
            {
                var f = _fruits[i];
                if (f.Sliced && f.SliceAge > 0.6)
                {
                    _fruits.RemoveAt(i);
                    continue;
                }
                if (!f.Sliced && f.IsOffScreen(canvasHeight))
                {
                    _fruits.RemoveAt(i);
                    if (f.Kind != FruitKind.Bomb)
                    {
                        OnFruitMissed();
                        if (_lives <= 0) EndGame();
                    }
                }
            }
        }

        private void DetectSlices()
        {
            foreach (var trailKvp in _trails)
            {
                SliceWithTrail(trailKvp.Value);
            }
            SliceWithTrail(_mouseTrail);
        }

        private void SliceWithTrail(List<(Point pt, DateTime t)> trail)
        {
            if (trail.Count < 2) return;

            var p1 = trail[trail.Count - 2].pt;
            var p2 = trail[trail.Count - 1].pt;
            double segLen = (p2 - p1).Length;
            if (segLen < 6) return; // ignore near-stationary hand (avoid accidental slices)

            foreach (var fruit in _fruits)
            {
                if (fruit.Sliced) continue;
                double dist = DistancePointToSegment(new Point(fruit.Position.X, fruit.Position.Y), p1, p2);
                if (dist <= fruit.Radius)
                {
                    SliceFruit(fruit);
                }
            }
        }

        private void SliceFruit(FruitEntity fruit)
        {
            fruit.Sliced = true;

            if (fruit.Kind == FruitKind.Bomb)
            {
                SoundManager.Play(SoundEvent.Miss);      // a sour note before the round-end motif
                EndGame();
                return;
            }

            var now = DateTime.Now;
            if ((now - _lastSliceTime).TotalSeconds < 0.8) _combo++; else _combo = 1;
            _lastSliceTime = now;

            int points = 10 + (_combo - 1) * 5;
            _score += points;

            // Chain a little protection while the player is hot: the next miss only
            // breaks the combo instead of also costing a life.
            if (_combo >= 4) _missedUntilRestoreLives = Math.Max(_missedUntilRestoreLives, 1);

            SoundManager.Play(SoundEvent.Slice);
            if (_combo == 3 || _combo == 5 || _combo == 8) SoundManager.Play(SoundEvent.PowerUp);   // combo milestones
            UpdateHud();
        }

        private void OnFruitMissed()
        {
            if (_missedUntilRestoreLives > 0)
            {
                _missedUntilRestoreLives--;
                _combo = 0;
                SoundManager.Play(SoundEvent.Miss);
                UpdateHud();
                return;
            }
            _lives--;
            _combo = 0;
            SoundManager.Play(SoundEvent.Miss);
            UpdateHud();
        }

        private void Fallback_MouseMoved(object sender, Point p)
        {
            if (!_running) return;
            var now = DateTime.Now;
            _mouseTrail.Add((p, now));
            _mouseTrail.RemoveAll(q => (now - q.t).TotalSeconds > 0.18);
            if (_mouseTrail.Count > 14) _mouseTrail.RemoveRange(0, _mouseTrail.Count - 14);
            _lastMousePoint = p;
            // Keep the right-hand blade in sync so mouse-only players see a trail.
            var trail = _trails[JointType.HandRight];
            trail.Add((p, now));
            trail.RemoveAll(q => (now - q.t).TotalSeconds > 0.18);
            if (trail.Count > 14) trail.RemoveRange(0, trail.Count - 14);
        }

        private void Fallback_MouseClicked(object sender, Point p)
        {
            if (!_running) return;
            // A click is a short stab: feed a two-point segment so slow mouse users
            // can still slice even if they barely move between frames.
            var now = DateTime.Now;
            Point start = _lastMousePoint ?? new Point(p.X - 24, p.Y - 18);
            _mouseTrail.Add((start, now));
            _mouseTrail.Add((p, now));
            if (_mouseTrail.Count > 14) _mouseTrail.RemoveRange(0, _mouseTrail.Count - 14);
            SliceWithTrail(_mouseTrail);
        }

        private void Fallback_KeyPressed(object sender, System.Windows.Input.Key key)
        {
            if (!_running) return;
            // Space clears a bomb-free path: no score, just breathing room.
            if (key == System.Windows.Input.Key.Space)
            {
                for (int i = _fruits.Count - 1; i >= 0; i--)
                {
                    if (_fruits[i].Kind != FruitKind.Bomb && !_fruits[i].Sliced)
                    {
                        _fruits[i].Sliced = true;
                        _fruits[i].SliceAge = 0.45; // fade out quickly, no points
                        break;
                    }
                }
            }
        }

        private void Render(double w, double h)
        {
            // Remove everything except the two persistent trail polylines, then redraw fruits.
            var keep = new HashSet<UIElement>(_trailLines.Values);
            var toRemove = GameCanvas.Children.Cast<UIElement>().Where(c => !keep.Contains(c)).ToList();
            foreach (var el in toRemove) GameCanvas.Children.Remove(el);

            foreach (var trailKvp in _trails)
            {
                _trailLines[trailKvp.Key].Points = new PointCollection(trailKvp.Value.Select(p => p.pt));
            }

            foreach (var f in _fruits)
            {
                double scale = f.Sliced ? Math.Max(0, 1 - f.SliceAge / 0.6) : 1;
                double opacity = f.Sliced ? Math.Max(0, 1 - f.SliceAge / 0.6) : 1;

                var ellipse = new Ellipse
                {
                    Width = f.Radius * 2 * (f.Sliced ? 1 : 1),
                    Height = f.Radius * 2,
                    Fill = f.GetBrush(),
                    Opacity = opacity,
                    Stroke = Brushes.Black,
                    StrokeThickness = 1.5
                };
                Canvas.SetLeft(ellipse, f.Position.X - f.Radius);
                Canvas.SetTop(ellipse, f.Position.Y - f.Radius * scale);

                var rt = new RotateTransform(f.RotationDeg, f.Radius, f.Radius);
                ellipse.RenderTransform = rt;

                GameCanvas.Children.Add(ellipse);

                if (f.Kind == FruitKind.Bomb)
                {
                    var label = new TextBlock { Text = "💣", FontSize = f.Radius, Opacity = opacity };
                    Canvas.SetLeft(label, f.Position.X - f.Radius / 2);
                    Canvas.SetTop(label, f.Position.Y - f.Radius / 1.4);
                    GameCanvas.Children.Add(label);
                }

                if (f.Sliced)
                {
                    var slash = new Line
                    {
                        X1 = f.Position.X - f.Radius, Y1 = f.Position.Y,
                        X2 = f.Position.X + f.Radius, Y2 = f.Position.Y,
                        Stroke = Brushes.White, StrokeThickness = 3, Opacity = opacity
                    };
                    GameCanvas.Children.Add(slash);
                }
            }
        }

        private void UpdateHud()
        {
            ScoreText.Text = $"Score: {_score}";
            LivesText.Text = $"Lives: {new string('❤', Math.Max(0, _lives))}";
            ComboText.Text = _combo > 1 ? $"Combo x{_combo}!" : "";
        }

        private void EndGame()
        {
            _running = false;
            FinalScoreText.Text = $"Final score: {_score}";
            GameOverPanel.Visibility = Visibility.Visible;
            SoundManager.Play(SoundEvent.RoundEnd);
            Achievements.RecordScore("Fruit Ninja", _score);
        }

        private static double DistancePointToSegment(Point p, Point a, Point b)
        {
            var ab = b - a;
            double lenSq = ab.LengthSquared;
            if (lenSq < 1e-6) return (p - a).Length;

            double t = Math.Max(0, Math.Min(1, ((p - a).X * ab.X + (p - a).Y * ab.Y) / lenSq));
            var proj = a + ab * t;
            return (p - proj).Length;
        }
    }
}
