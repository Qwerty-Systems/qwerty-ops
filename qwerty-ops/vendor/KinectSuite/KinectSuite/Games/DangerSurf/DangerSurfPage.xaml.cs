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
using Microsoft.Kinect;

namespace KinectSuite.Games.DangerSurf
{
    /// <summary>
    /// A Temple Run / Subway Surfers style endless lane runner. Steering is entirely
    /// body-driven: lean your torso left/right to switch lanes, jump to hop hurdles,
    /// crouch to duck under overhangs. The "3D" road is faked with 2D scaling - no
    /// mesh, no camera, just cheap perspective math - which keeps this both readable
    /// and dependency-free.
    /// </summary>
    public partial class DangerSurfPage : UserControl, IModulePage
    {
        private const int LaneCount = 3;
        private const double JumpDurationSeconds = 0.55;
        private const double PlayerYFraction = 0.86; // near bottom of canvas

        private readonly GestureEngine _gestures = new GestureEngine();
        private readonly List<ObstacleEntity> _obstacles = new List<ObstacleEntity>();
        private readonly Random _rng = new Random();

        private int _lane = 1;
        private bool _isJumping;
        private double _jumpTimer;
        private bool _isDucking;
        private double _speed = GameBalance.DangerSurf.SpeedFrom; // "progress units" per second obstacles travel
        private double _spawnIntervalSeconds = GameBalance.DangerSurf.SpawnIntervalFrom;
        private double _distance;
        private int _lives;
        private DateTime _lastHitUtc = DateTime.MinValue;
        private DateTime _runStartedUtc = DateTime.MinValue;
        private DateTime _lastFrameTime;
        private DateTime _lastSpawn;
        private bool _running;
        private readonly KinectPlayerFocus _playerFocus = new KinectPlayerFocus();
        private readonly MouseKeyboardFallback _fallback = new MouseKeyboardFallback();

        public DangerSurfPage()
        {
            InitializeComponent();
            GestureSettings.LoadInto(_gestures);
            _gestures.GestureRecognized += OnGesture;
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
            CompositionTarget.Rendering += OnRendering;
            _playerFocus.Reset();
            _fallback.IsGameRunning = () => _running;
            _fallback.IsMenuOpen = () => Menu != null && Menu.IsMenuOpen;
            _fallback.KeyPressed += Fallback_KeyPressed;
            Dispatcher.BeginInvoke(new Action(() => { try { _fallback.HookKeyboard(this); } catch { } }),
                System.Windows.Threading.DispatcherPriority.Loaded);

            // The shared pre-game menu owns "what starts a run" now: the track is reset here,
            // but the surfer only starts moving once the player picks Play.
            Menu.PlayRequested -= Menu_PlayRequested;
            Menu.PlayRequested += Menu_PlayRequested;
            Menu.MenuOpened -= Menu_MenuOpened;
            Menu.MenuOpened += Menu_MenuOpened;
            Menu.Attach(GameMenuPresets.DangerSurf);
            Menu.Begin();

            ResetGame();
            _running = false;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
            CompositionTarget.Rendering -= OnRendering;
            Menu.End();
        }

        /// <summary>Menu "Play" - a fresh run, exactly like the in-page Play Again button.</summary>
        private void Menu_PlayRequested() => ResetGame();

        /// <summary>The menu is on screen, so freeze the run behind it.</summary>
        private void Menu_MenuOpened() => _running = false;

        private void ResetGame()
        {
            _obstacles.Clear();
            GameCanvas.Children.Clear();
            _lane = 1;
            _isJumping = false;
            _isDucking = false;
            _speed = GameBalance.DangerSurf.SpeedFrom;
            _spawnIntervalSeconds = GameBalance.DangerSurf.SpawnIntervalFrom;
            _distance = 0;
            _lives = GameBalance.DangerSurf.Lives;
            _lastHitUtc = DateTime.MinValue;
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
            if (TrackingText != null)
                TrackingText.Text = skeleton == null ? "Step into frame" : "Lean, jump, crouch to play";

            if (skeleton == null) return;

            _gestures.Update(skeleton);

            // Duck is a *held* pose (hips lowered), not a one-shot event, so we compute
            // it directly every frame rather than relying on the gesture engine's cooldown.
            if (SkeletonMath.TryGetPosition(skeleton, JointType.HipCenter, out var hip) &&
                SkeletonMath.TryGetPosition(skeleton, JointType.Head, out var head))
            {
                double standingSpan = head.Y - hip.Y;
                _isDucking = standingSpan < 0.42; // roughly: crouched low relative to hip
            }
        }

        private void OnGesture(object sender, GestureEventArgs e)
        {
            if (!_running) return;
            switch (e.Type)
            {
                case GestureType.LeanLeft:
                    _lane = Math.Max(0, _lane - 1);
                    break;
                case GestureType.LeanRight:
                    _lane = Math.Min(LaneCount - 1, _lane + 1);
                    break;
                case GestureType.Jump:
                    _isJumping = true;
                    _jumpTimer = JumpDurationSeconds;
                    SoundManager.Play(SoundEvent.Jump);
                    break;
            }
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (!_running) return;

            var now = DateTime.Now;
            double dt = Math.Min(0.05, (now - _lastFrameTime).TotalSeconds);
            _lastFrameTime = now;

            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;

            if (_isJumping)
            {
                _jumpTimer -= dt;
                if (_jumpTimer <= 0) _isJumping = false;
            }

            // Time-based ramp from GameBalance: a calm opening that keeps building for 90 s, instead
            // of the old curve, which reached maximum speed about 30 s in.
            double elapsed = GameBalance.ElapsedSeconds(_runStartedUtc);
            _speed = GameBalance.Ramp(elapsed, GameBalance.DangerSurf.SpeedFrom, GameBalance.DangerSurf.SpeedTo, GameBalance.DangerSurf.RampSeconds);
            _spawnIntervalSeconds = GameBalance.Ramp(elapsed, GameBalance.DangerSurf.SpawnIntervalFrom, GameBalance.DangerSurf.SpawnIntervalTo, GameBalance.DangerSurf.RampSeconds);

            _distance += _speed * 20 * dt; // arbitrary "meters" scaling for the HUD

            if (now - _lastSpawn > TimeSpan.FromSeconds(_spawnIntervalSeconds))
            {
                _lastSpawn = now;
                SpawnObstacle();
            }

            foreach (var o in _obstacles) o.Progress += _speed * dt;
            CheckCollisions();
            _obstacles.RemoveAll(o => o.Progress > 1.15);

            Render(w, h);
        }

        private void SpawnObstacle()
        {
            int lane = _rng.Next(0, LaneCount);
            var type = (ObstacleType)_rng.Next(0, 3);
            _obstacles.Add(new ObstacleEntity { Lane = lane, Type = type, Progress = 0 });
        }

        private void CheckCollisions()
        {
            // During the post-hit grace window, obstacles the player runs through are simply marked
            // resolved instead of costing another life - without this the window meant nothing and a
            // single crash could still chain into three.
            bool invulnerable = GameBalance.IsInvulnerable(_lastHitUtc, GameBalance.DangerSurf.InvulnerabilitySeconds);

            foreach (var o in _obstacles)
            {
                if (o.Resolved || o.Progress < 0.90 || o.Progress > 1.02) continue;
                if (o.Lane != _lane) continue;

                if (invulnerable)
                {
                    o.Resolved = true;
                    continue;
                }

                bool avoided =
                    (o.Type == ObstacleType.LowHurdle && _isJumping) ||
                    (o.Type == ObstacleType.Overhang && _isDucking);

                if (!avoided)
                {
                    o.Hit = true;
                    o.Resolved = true;
                    LoseLife();
                    return;
                }
                o.Resolved = true;
            }
        }

        /// <summary>
        /// Spend a life and clear the road for a moment. One collision used to end the run
        /// outright, so a run lasted only as long as your first mistake was away.
        /// </summary>
        private void LoseLife()
        {
            _lives--;
            _lastHitUtc = DateTime.UtcNow;
            SoundManager.Play(SoundEvent.LifeLost);

            // Start the grace window with a clean slate, so the player isn't instantly hit again by
            // something that was already on top of them.
            _obstacles.Clear();
            _isJumping = false;
            _isDucking = false;
            _lastSpawn = DateTime.Now;

            UpdateHud();
            if (_lives <= 0) EndGame();
        }

        private void Render(double w, double h)
        {
            GameCanvas.Children.Clear();

            double laneWidth = w / LaneCount;
            double playerY = h * PlayerYFraction;

            // Lane guide lines for readability.
            for (int i = 1; i < LaneCount; i++)
            {
                var line = new Line { X1 = laneWidth * i, Y1 = 0, X2 = laneWidth * i, Y2 = h, Stroke = Brushes.DimGray, StrokeThickness = 1, Opacity = 0.4 };
                GameCanvas.Children.Add(line);
            }

            foreach (var o in _obstacles.OrderBy(x => x.Progress))
            {
                double scale = 0.15 + o.Progress * 0.85;
                double cx = laneWidth * (o.Lane + 0.5);
                double cy = o.Progress * playerY;

                Shape shape;
                double size = 60 * scale;
                switch (o.Type)
                {
                    case ObstacleType.Barrier:
                        shape = new Rectangle { Width = size, Height = size * 1.2, Fill = Brushes.IndianRed };
                        break;
                    case ObstacleType.LowHurdle:
                        shape = new Rectangle { Width = size, Height = size * 0.4, Fill = Brushes.Goldenrod };
                        break;
                    default: // Overhang
                        shape = new Rectangle { Width = size, Height = size * 0.35, Fill = Brushes.MediumPurple };
                        Canvas.SetTop(shape, cy - size * 1.6);
                        break;
                }
                if (o.Type != ObstacleType.Overhang) Canvas.SetTop(shape, cy - ((Rectangle)shape).Height);
                Canvas.SetLeft(shape, cx - size / 2);
                shape.Opacity = 0.4 + o.Progress * 0.6;
                shape.Stroke = Brushes.Black;
                shape.StrokeThickness = 1;
                GameCanvas.Children.Add(shape);
            }

            // Player avatar: simple humanoid built from primitives, changes pose for jump/duck.
            double px = laneWidth * (_lane + 0.5);
            double bodyHeight = _isDucking ? 34 : (_isJumping ? 60 : 60);
            double footY = _isJumping ? playerY - 40 : playerY;

            var body = new Rectangle { Width = 26, Height = bodyHeight, Fill = (Brush)FindResource("AccentBrush"), RadiusX = 8, RadiusY = 8 };
            Canvas.SetLeft(body, px - 13);
            Canvas.SetTop(body, footY - bodyHeight);
            GameCanvas.Children.Add(body);

            var head = new Ellipse { Width = 22, Height = 22, Fill = (Brush)FindResource("AccentBrush2") };
            Canvas.SetLeft(head, px - 11);
            Canvas.SetTop(head, footY - bodyHeight - 20);
            GameCanvas.Children.Add(head);

            // Fade the surfer during the post-hit grace window so the free pass is visible.
            bool invulnerable = GameBalance.IsInvulnerable(_lastHitUtc, GameBalance.DangerSurf.InvulnerabilitySeconds);
            body.Opacity = invulnerable ? 0.45 : 1.0;
            head.Opacity = invulnerable ? 0.45 : 1.0;

            UpdateHud();
        }

        private void UpdateHud()
        {
            ScoreText.Text = $"Distance: {(int)_distance}m";
            LivesText.Text = "Lives: " + new string('❤', Math.Max(0, _lives));
        }

        private void EndGame()
        {
            _running = false;
            FinalScoreText.Text = $"You made it {(int)_distance}m";
            GameOverPanel.Visibility = Visibility.Visible;
            SoundManager.Play(SoundEvent.RoundEnd);
            Achievements.RecordScore("Danger Surf", (int)_distance);
        }
    }
}
