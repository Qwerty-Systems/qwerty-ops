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

namespace KinectSuite.Games.SpaceBlaster
{
    /// <summary>Aim with your hand's screen position, push forward to fire - a simple test
    /// bed for "push" gesture detection and continuous hand-cursor tracking together.</summary>
    public partial class SpaceBlasterPage : UserControl, IModulePage
    {
        private readonly GestureEngine _gestures = new GestureEngine();
        private readonly List<AsteroidEntity> _asteroids = new List<AsteroidEntity>();
        private readonly List<ProjectileEntity> _projectiles = new List<ProjectileEntity>();
        private readonly Random _rng = new Random();
        private readonly Polygon _shipShape = new Polygon { Fill = Brushes.Cyan, Points = new PointCollection(new[] { new Point(0, -20), new Point(16, 18), new Point(-16, 18) }) };

        private Point _shipPos = new Point(450, 500);
        private DateTime _lastFrameTime;
        private DateTime _lastSpawn;
        private DateTime _runStartedUtc = DateTime.MinValue;
        private DateTime _lastHitUtc = DateTime.MinValue;
        private int _score;
        private int _lives;
        private bool _running;

        private readonly KinectPlayerFocus _playerFocus = new KinectPlayerFocus();

        public SpaceBlasterPage()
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

            // The shared pre-game menu owns "what starts a round" now: the field is set up
            // here, but nothing moves until the player picks Play.
            Menu.PlayRequested -= Menu_PlayRequested;
            Menu.PlayRequested += Menu_PlayRequested;
            Menu.MenuOpened -= Menu_MenuOpened;
            Menu.MenuOpened += Menu_MenuOpened;
            Menu.Attach(GameMenuPresets.SpaceBlaster);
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

        /// <summary>Menu "Play" - a fresh round, exactly like the in-page Play Again button.</summary>
        private void Menu_PlayRequested() => ResetGame();

        /// <summary>The menu is on screen, so freeze the round behind it.</summary>
        private void Menu_MenuOpened() => _running = false;

        private void ResetGame()
        {
            _asteroids.Clear();
            _projectiles.Clear();
            GameCanvas.Children.Clear();
            GameCanvas.Children.Add(_shipShape);
            _score = 0;
            _lives = GameBalance.SpaceBlaster.Lives;
            _runStartedUtc = DateTime.UtcNow;
            _lastHitUtc = DateTime.MinValue;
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
                TrackingText.Text = skeleton == null ? "Step into frame" : "Aim with right hand, push forward to fire";

            if (skeleton == null || !_running) return;

            _gestures.Update(skeleton);

            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;
            if (SkeletonMath.TryMapJointToScreen(skeleton, JointType.HandRight, w, h, out var screen))
                _shipPos = new Point(screen.X, h * 0.75);
        }

        private void OnGesture(object sender, GestureEventArgs e)
        {
            if (e.Type != GestureType.PushForward || !_running) return;
            Fire();
        }

        private void Fire()
        {
            _projectiles.Add(new ProjectileEntity { Position = new Point(_shipPos.X, _shipPos.Y - 20), Velocity = new Vector(0, -520) });
            SoundManager.Play(SoundEvent.Shoot);
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (!_running) return;

            var now = DateTime.Now;
            double dt = Math.Min(0.05, (now - _lastFrameTime).TotalSeconds);
            _lastFrameTime = now;

            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;

            // Time-based ramp (GameBalance): gentle for the first half-minute, then it builds -
            // the old curve keyed off the score and hit its fastest spawn rate after ~5 kills.
            double elapsed = GameBalance.ElapsedSeconds(_runStartedUtc);
            double difficulty = GameBalance.Ramp(elapsed, GameBalance.SpaceBlaster.DifficultyFrom, GameBalance.SpaceBlaster.DifficultyTo, GameBalance.SpaceBlaster.RampSeconds);
            double spawnInterval = GameBalance.Ramp(elapsed, GameBalance.SpaceBlaster.SpawnIntervalFrom, GameBalance.SpaceBlaster.SpawnIntervalTo, GameBalance.SpaceBlaster.RampSeconds);

            if (now - _lastSpawn > TimeSpan.FromSeconds(spawnInterval))
            {
                _lastSpawn = now;
                _asteroids.Add(AsteroidEntity.SpawnRandom(w, difficulty));
            }

            foreach (var a in _asteroids) a.Update(dt);
            foreach (var p in _projectiles) p.Update(dt);

            HandleCollisions();

            bool invulnerable = GameBalance.IsInvulnerable(_lastHitUtc, GameBalance.SpaceBlaster.InvulnerabilitySeconds);
            _asteroids.RemoveAll(a =>
            {
                if (a.Position.Y - a.Radius > h)
                {
                    if (!invulnerable) LoseLife(h);
                    return true;
                }
                return false;
            });
            _projectiles.RemoveAll(p => p.Position.Y < -20);

            Render(w, h);
        }

        private void HandleCollisions()
        {
            for (int i = _projectiles.Count - 1; i >= 0; i--)
            {
                var p = _projectiles[i];
                bool hit = false;
                for (int j = _asteroids.Count - 1; j >= 0; j--)
                {
                    var a = _asteroids[j];
                    if ((p.Position - a.Position).Length <= a.Radius)
                    {
                        a.Hp--;
                        hit = true;
                        if (a.Hp <= 0)
                        {
                            _asteroids.RemoveAt(j);
                            _score += 15;
                            SoundManager.Play(SoundEvent.Score);
                            UpdateHud();
                        }
                        else
                        {
                            SoundManager.Play(SoundEvent.Hit);
                        }
                        break;
                    }
                }
                if (hit) _projectiles.RemoveAt(i);
            }
        }

        /// <summary>
        /// Spend a life and sweep the lower screen clear. Three lives with every escaped asteroid
        /// costing one meant a round could be over inside a minute.
        /// </summary>
        private void LoseLife(double canvasHeight)
        {
            _lives--;
            _lastHitUtc = DateTime.UtcNow;
            SoundManager.Play(SoundEvent.LifeLost);

            // Room to recover, rather than making the next asteroid a formality.
            _asteroids.RemoveAll(a => a.Position.Y > canvasHeight * 0.55);
            _lastSpawn = DateTime.Now;

            UpdateHud();
            if (_lives <= 0) EndGame();
        }

        private void Render(double w, double h)
        {
            var keep = new HashSet<UIElement> { _shipShape };
            var toRemove = GameCanvas.Children.Cast<UIElement>().Where(el => !keep.Contains(el)).ToList();
            foreach (var el in toRemove) GameCanvas.Children.Remove(el);

            Canvas.SetLeft(_shipShape, _shipPos.X);
            Canvas.SetTop(_shipShape, _shipPos.Y);
            // Fade the ship while it is protected, so the recovery window is visible.
            _shipShape.Opacity = GameBalance.IsInvulnerable(_lastHitUtc, GameBalance.SpaceBlaster.InvulnerabilitySeconds) ? 0.5 : 1.0;
            if (!GameCanvas.Children.Contains(_shipShape)) GameCanvas.Children.Add(_shipShape);

            foreach (var a in _asteroids)
            {
                var shape = new Ellipse { Width = a.Radius * 2, Height = a.Radius * 2, Fill = Brushes.SaddleBrown, Stroke = Brushes.Black, StrokeThickness = 1.5 };
                Canvas.SetLeft(shape, a.Position.X - a.Radius);
                Canvas.SetTop(shape, a.Position.Y - a.Radius);
                shape.RenderTransform = new RotateTransform(a.RotationDeg, a.Radius, a.Radius);
                GameCanvas.Children.Add(shape);

                var hpText = new TextBlock { Text = a.Hp.ToString(), Foreground = Brushes.White, FontWeight = FontWeights.Bold };
                Canvas.SetLeft(hpText, a.Position.X - 5);
                Canvas.SetTop(hpText, a.Position.Y - 8);
                GameCanvas.Children.Add(hpText);
            }

            foreach (var p in _projectiles)
            {
                var shape = new Rectangle { Width = 4, Height = 16, Fill = Brushes.Yellow };
                Canvas.SetLeft(shape, p.Position.X - 2);
                Canvas.SetTop(shape, p.Position.Y - 8);
                GameCanvas.Children.Add(shape);
            }
        }

        private void UpdateHud()
        {
            ScoreText.Text = $"Score: {_score}";
            LivesText.Text = $"Lives: {new string('❤', Math.Max(0, _lives))}";
        }

        private void EndGame()
        {
            _running = false;
            FinalScoreText.Text = $"Final score: {_score}";
            GameOverPanel.Visibility = Visibility.Visible;
            SoundManager.Play(SoundEvent.RoundEnd);
            Achievements.RecordScore("Space Blaster", _score);
        }
    }
}
