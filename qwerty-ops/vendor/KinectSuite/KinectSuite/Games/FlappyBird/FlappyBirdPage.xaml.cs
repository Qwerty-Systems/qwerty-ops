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

namespace KinectSuite.Games.FlappyBird
{
    /// <summary>Classic flap-to-fly, controlled with a Kinect "jump" gesture (a quick hop)
    /// detected via <see cref="GestureEngine"/> rather than a keypress.</summary>
    public partial class FlappyBirdPage : UserControl, IModulePage
    {
        private const double Gravity = 900;
        private const double FlapVelocity = -360;
        private const double BirdRadius = 22;
        private const double BirdX = 160;

        // Difficulty comes from GameBalance so the pacing is reviewable in one place: pipe speed,
        // gap height and spawn rate all ramp up over GameBalance.FlappyBird.RampSeconds instead of
        // being pinned to their hardest values from the very first pipe.
        private double _currentGapHeight = GameBalance.FlappyBird.GapHeightFrom;
        private double _pipeSpeed = GameBalance.FlappyBird.PipeSpeedFrom;
        private double _spawnIntervalSeconds = GameBalance.FlappyBird.SpawnIntervalFrom;

        private readonly GestureEngine _gestures = new GestureEngine();
        private readonly List<PipeEntity> _pipes = new List<PipeEntity>();
        private readonly Random _rng = new Random();
        private readonly Ellipse _birdShape = new Ellipse { Width = BirdRadius * 2, Height = BirdRadius * 2, Fill = Brushes.Gold, Stroke = Brushes.Black, StrokeThickness = 1.5 };

        private double _birdY;
        private double _birdVelocity;
        private DateTime _lastFrameTime;
        private DateTime _lastPipeSpawn;
        private int _score;
        private int _lives;
        private DateTime _runStartedUtc = DateTime.MinValue;
        private DateTime _lastHitUtc = DateTime.MinValue;
        private bool _started;
        private bool _running;
        private readonly KinectPlayerFocus _playerFocus = new KinectPlayerFocus();
        private readonly MouseKeyboardFallback _fallback = new MouseKeyboardFallback();

        public FlappyBirdPage()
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
            _fallback.MouseClickedAt += (s, p) => Flap();
            _fallback.KeyPressed += (s, key) =>
            {
                if (key == System.Windows.Input.Key.Space || key == System.Windows.Input.Key.Up || key == System.Windows.Input.Key.W)
                    Flap();
            };
            _fallback.HookMouse(GameCanvas);
            Dispatcher.BeginInvoke(new Action(() => { try { _fallback.HookKeyboard(this); } catch { } }),
                System.Windows.Threading.DispatcherPriority.Loaded);

            // The shared pre-game menu owns "what starts a round" now: the game is set up
            // here, but the bird only hops once the player picks Play.
            Menu.PlayRequested -= Menu_PlayRequested;
            Menu.PlayRequested += Menu_PlayRequested;
            Menu.MenuOpened -= Menu_MenuOpened;
            Menu.MenuOpened += Menu_MenuOpened;
            Menu.Attach(GameMenuPresets.FlappyBird);
            Menu.Begin();

            ResetGame();
            _running = false;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
            CompositionTarget.Rendering -= OnRendering;
            _fallback.Dispose();
            Menu.End();
        }

        /// <summary>Menu "Play" - a fresh round, exactly like the in-page Play Again button.</summary>
        private void Menu_PlayRequested() => ResetGame();

        /// <summary>The menu is on screen, so freeze the round behind it.</summary>
        private void Menu_MenuOpened() => _running = false;

        private void ResetGame()
        {
            _pipes.Clear();
            GameCanvas.Children.Clear();
            GameCanvas.Children.Add(_birdShape);

            _birdY = 260;
            _birdVelocity = 0;
            _score = 0;
            _lives = GameBalance.FlappyBird.Lives;
            _lastHitUtc = DateTime.MinValue;
            _runStartedUtc = DateTime.MaxValue;      // starts ticking on the first flap
            _currentGapHeight = GameBalance.FlappyBird.GapHeightFrom;
            _pipeSpeed = GameBalance.FlappyBird.PipeSpeedFrom;
            _spawnIntervalSeconds = GameBalance.FlappyBird.SpawnIntervalFrom;
            _started = false;
            _running = true;
            _lastFrameTime = DateTime.Now;
            _lastPipeSpawn = DateTime.Now;
            GameOverPanel.Visibility = Visibility.Collapsed;
            StartPanel.Visibility = Visibility.Visible;
            SoundManager.Play(SoundEvent.Countdown);
            UpdateHud();
        }

        private void Restart_Click(object sender, RoutedEventArgs e) => ResetGame();

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            var skeleton = _playerFocus.GetPrimary(e.Skeletons);
            if (TrackingText != null)
                TrackingText.Text = skeleton == null ? "Step into frame, then hop to start" : "Hop to flap";

            if (skeleton != null) _gestures.Update(skeleton);
        }

        private void OnGesture(object sender, GestureEventArgs e)
        {
            if (e.Type != GestureType.Jump) return;
            Flap();
        }

        private void Flap()
        {
            if (!_running) return;
            _started = true;
            StartPanel.Visibility = Visibility.Collapsed;
            _birdVelocity = FlapVelocity;
            if (_runStartedUtc == DateTime.MaxValue) _runStartedUtc = DateTime.UtcNow;   // ramp clock starts on the first hop
            SoundManager.Play(SoundEvent.Flap);
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (!_running || !_started) { _lastFrameTime = DateTime.Now; return; }

            var now = DateTime.Now;
            double dt = Math.Min(0.05, (now - _lastFrameTime).TotalSeconds);
            _lastFrameTime = now;

            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;

            // Ease in: the opening pipes are slow and generous, and it builds from there.
            double elapsed = GameBalance.ElapsedSeconds(_runStartedUtc);
            _pipeSpeed = GameBalance.Ramp(elapsed, GameBalance.FlappyBird.PipeSpeedFrom, GameBalance.FlappyBird.PipeSpeedTo, GameBalance.FlappyBird.RampSeconds);
            _currentGapHeight = GameBalance.Ramp(elapsed, GameBalance.FlappyBird.GapHeightFrom, GameBalance.FlappyBird.GapHeightTo, GameBalance.FlappyBird.RampSeconds);
            _spawnIntervalSeconds = GameBalance.Ramp(elapsed, GameBalance.FlappyBird.SpawnIntervalFrom, GameBalance.FlappyBird.SpawnIntervalTo, GameBalance.FlappyBird.RampSeconds);

            _birdVelocity += Gravity * dt;
            _birdY += _birdVelocity * dt;

            if (now - _lastPipeSpawn > TimeSpan.FromSeconds(_spawnIntervalSeconds))
            {
                _lastPipeSpawn = now;
                _pipes.Add(new PipeEntity { X = w + 40, GapCenterY = h * (0.25 + _rng.NextDouble() * 0.5), GapHeight = _currentGapHeight });
            }

            foreach (var pipe in _pipes) pipe.X -= _pipeSpeed * dt;
            _pipes.RemoveAll(p => p.X < -100);

            CheckCollisions(w, h);
            Render(w, h);
        }

        private void CheckCollisions(double w, double h)
        {
            bool invulnerable = GameBalance.IsInvulnerable(_lastHitUtc, GameBalance.FlappyBird.InvulnerabilitySeconds);

            if (_birdY - BirdRadius < 0 || _birdY + BirdRadius > h)
            {
                if (invulnerable)
                {
                    // never let the grace window drop the bird out of the world
                    _birdY = Math.Max(BirdRadius + 2, Math.Min(h - BirdRadius - 2, _birdY));
                    _birdVelocity = 0;
                }
                else
                {
                    LoseLife(h);
                    return;
                }
            }

            foreach (var pipe in _pipes)
            {
                bool overlapsX = BirdX + BirdRadius > pipe.X && BirdX - BirdRadius < pipe.X + pipe.Width;
                if (overlapsX && !invulnerable)
                {
                    double topEdge = pipe.GapCenterY - pipe.GapHeight / 2;
                    double bottomEdge = pipe.GapCenterY + pipe.GapHeight / 2;
                    if (_birdY - BirdRadius < topEdge || _birdY + BirdRadius > bottomEdge)
                    {
                        LoseLife(h);
                        return;
                    }
                }

                if (!pipe.ScoredAgainst && pipe.X + pipe.Width < BirdX)
                {
                    pipe.ScoredAgainst = true;
                    _score++;
                    SoundManager.Play(SoundEvent.Score);
                    UpdateHud();
                }
            }
        }

        /// <summary>
        /// Spend a life, clear the airspace and hand the player a moment of grace. The game used to
        /// end on the very first mistake (there were no lives at all), which is what made a run
        /// feel so short.
        /// </summary>
        private void LoseLife(double canvasHeight)
        {
            _lives--;
            _lastHitUtc = DateTime.UtcNow;
            SoundManager.Play(SoundEvent.LifeLost);

            // Remove what the player is about to fly through and put the bird back at a comfortable
            // height, so the grace window is actually usable rather than instant death from a pipe
            // that is already on top of them.
            _pipes.RemoveAll(p => p.X < BirdX + 280);
            _birdY = Math.Max(BirdRadius + 4, Math.Min(canvasHeight - BirdRadius - 4, canvasHeight * 0.42));
            _birdVelocity = 0;
            _lastPipeSpawn = DateTime.Now;

            UpdateHud();
            if (_lives <= 0) EndGame();
        }

        private void Render(double w, double h)
        {
            var toRemove = GameCanvas.Children.Cast<UIElement>().Where(el => el != _birdShape).ToList();
            foreach (var el in toRemove) GameCanvas.Children.Remove(el);

            foreach (var pipe in _pipes)
            {
                double topEdge = pipe.GapCenterY - pipe.GapHeight / 2;
                double bottomEdge = pipe.GapCenterY + pipe.GapHeight / 2;

                var top = new Rectangle { Width = pipe.Width, Height = Math.Max(0, topEdge), Fill = Brushes.SeaGreen, Stroke = Brushes.Black, StrokeThickness = 1 };
                Canvas.SetLeft(top, pipe.X); Canvas.SetTop(top, 0);

                var bottom = new Rectangle { Width = pipe.Width, Height = Math.Max(0, h - bottomEdge), Fill = Brushes.SeaGreen, Stroke = Brushes.Black, StrokeThickness = 1 };
                Canvas.SetLeft(bottom, pipe.X); Canvas.SetTop(bottom, bottomEdge);

                GameCanvas.Children.Add(top);
                GameCanvas.Children.Add(bottom);
            }

            Canvas.SetLeft(_birdShape, BirdX - BirdRadius);
            Canvas.SetTop(_birdShape, _birdY - BirdRadius);
            // Fade the bird while it is in its post-hit grace window, so the free pass is visible.
            _birdShape.Opacity = GameBalance.IsInvulnerable(_lastHitUtc, GameBalance.FlappyBird.InvulnerabilitySeconds) ? 0.45 : 1.0;
            _birdShape.RenderTransform = new RotateTransform(Math.Max(-30, Math.Min(70, _birdVelocity / 8)), BirdRadius, BirdRadius);
            if (!GameCanvas.Children.Contains(_birdShape)) GameCanvas.Children.Add(_birdShape);
        }

        private void UpdateHud()
        {
            ScoreText.Text = $"Score: {_score}";
            LivesText.Text = "Lives: " + new string('❤', Math.Max(0, _lives));
        }

        private void EndGame()
        {
            _running = false;
            FinalScoreText.Text = $"Final score: {_score}";
            GameOverPanel.Visibility = Visibility.Visible;
            SoundManager.Play(SoundEvent.RoundEnd);
            Achievements.RecordScore("Flappy Bird", _score);
        }
    }
}
