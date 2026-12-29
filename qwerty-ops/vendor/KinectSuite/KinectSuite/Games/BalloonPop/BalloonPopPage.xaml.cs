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

namespace KinectSuite.Games.BalloonPop
{
    /// <summary>
    /// Deliberately the simplest game in the suite - a low-pressure, no-fail warm-up
    /// that's also a good first smoke test that hand tracking + coordinate mapping is
    /// working before jumping into the faster-paced games.
    /// </summary>
    public partial class BalloonPopPage : UserControl, IModulePage
    {
        private readonly List<BalloonEntity> _balloons = new List<BalloonEntity>();
        private readonly Dictionary<JointType, Ellipse> _handCursors = new Dictionary<JointType, Ellipse>();
        private readonly Dictionary<JointType, Point> _handPositions = new Dictionary<JointType, Point>();

        private DateTime _lastFrameTime;
        private DateTime _lastSpawn;
        private DateTime _runStartedUtc = DateTime.MinValue;
        private int _score;
        private bool _running;
        private bool _scoreRecorded;
        private readonly KinectPlayerFocus _playerFocus = new KinectPlayerFocus();

        public BalloonPopPage()
        {
            InitializeComponent();
            foreach (var joint in new[] { JointType.HandLeft, JointType.HandRight })
            {
                _handCursors[joint] = new Ellipse { Width = 30, Height = 30, Fill = Brushes.White, Opacity = 0.85 };
            }
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
            CompositionTarget.Rendering += OnRendering;

            _playerFocus.Reset();

            // The shared pre-game menu owns "what starts a round" now, and it is also where
            // this game's score gets recorded: Balloon Pop is endless, so there is no
            // game-over moment to report from.
            Menu.PlayRequested -= Menu_PlayRequested;
            Menu.PlayRequested += Menu_PlayRequested;
            Menu.MenuOpened -= Menu_MenuOpened;
            Menu.MenuOpened += Menu_MenuOpened;
            Menu.Attach(GameMenuPresets.BalloonPop);
            Menu.Begin();

            ResetRound();
            _running = false;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
            CompositionTarget.Rendering -= OnRendering;
            ReportScore();
            Menu.End();
        }

        /// <summary>Menu "Play" - a fresh, empty sky.</summary>
        private void Menu_PlayRequested() => ResetRound();

        /// <summary>The menu is on screen, so nothing spawns or drifts behind it.</summary>
        private void Menu_MenuOpened()
        {
            ReportScore();
            _running = false;
        }

        private void ResetRound()
        {
            _balloons.Clear();
            GameCanvas.Children.Clear();
            foreach (var cursor in _handCursors.Values) GameCanvas.Children.Add(cursor);
            _score = 0;
            _scoreRecorded = false;
            _lastFrameTime = DateTime.Now;
            _lastSpawn = DateTime.Now;
            _runStartedUtc = DateTime.UtcNow;
            _running = true;
            SoundManager.Play(SoundEvent.Countdown);
            UpdateHud();
        }

        /// <summary>Adds the finished round to the shared score history (once per round) so
        /// this game's menu gets a stats page like every other game.</summary>
        private void ReportScore()
        {
            if (_scoreRecorded || _score <= 0) return;

            _scoreRecorded = true;
            SoundManager.Play(SoundEvent.RoundEnd);
            Achievements.RecordScore("Balloon Pop", _score);
        }

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            var skeleton = _playerFocus.GetPrimary(e.Skeletons);
            if (TrackingText != null)
                TrackingText.Text = skeleton == null ? "Step into frame" : "Tracking active";

            if (skeleton == null) return;

            double w = GameCanvas.ActualWidth > 0 ? GameCanvas.ActualWidth : 900;
            double h = GameCanvas.ActualHeight > 0 ? GameCanvas.ActualHeight : 560;

            if (!_running) return;

            foreach (var joint in _handCursors.Keys.ToList())
            {
                if (SkeletonMath.TryMapJointToScreen(skeleton, joint, w, h, out var screen))
                    _handPositions[joint] = screen;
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

            // Balloons arrive faster the longer you play (GameBalance) - it used to be a flat 0.9 s
            // forever, which made a long session feel static.
            double elapsed = GameBalance.ElapsedSeconds(_runStartedUtc);
            double spawnInterval = GameBalance.Ramp(elapsed, GameBalance.BalloonPop.SpawnIntervalFrom, GameBalance.BalloonPop.SpawnIntervalTo, GameBalance.BalloonPop.RampSeconds);
            if (now - _lastSpawn > TimeSpan.FromSeconds(spawnInterval))
            {
                _lastSpawn = now;
                _balloons.Add(BalloonEntity.SpawnRandom(w, h));
            }

            foreach (var b in _balloons) b.Update(dt);
            CheckPops();
            _balloons.RemoveAll(b => b.IsOffScreen() || (b.Popped && b.PopAge > 0.35));

            Render();
        }

        private void CheckPops()
        {
            foreach (var hand in _handPositions.Values)
            {
                foreach (var b in _balloons)
                {
                    if (b.Popped) continue;
                    if ((hand - b.Position).Length <= b.Radius + 15)
                    {
                        b.Popped = true;
                        _score++;
                        SoundManager.Play(SoundEvent.Hit);
                        UpdateHud();
                    }
                }
            }
        }

        private void Render()
        {
            var keep = new HashSet<UIElement>(_handCursors.Values);
            var toRemove = GameCanvas.Children.Cast<UIElement>().Where(el => !keep.Contains(el)).ToList();
            foreach (var el in toRemove) GameCanvas.Children.Remove(el);

            foreach (var b in _balloons)
            {
                double scale = b.Popped ? Math.Max(0, 1 - b.PopAge / 0.35) * 1.6 : 1;
                double opacity = b.Popped ? Math.Max(0, 1 - b.PopAge / 0.35) : 1;

                var ellipse = new Ellipse
                {
                    Width = b.Radius * 2 * scale,
                    Height = b.Radius * 2 * scale,
                    Fill = b.Color,
                    Opacity = opacity,
                };
                Canvas.SetLeft(ellipse, b.Position.X - b.Radius * scale);
                Canvas.SetTop(ellipse, b.Position.Y - b.Radius * scale);
                GameCanvas.Children.Add(ellipse);

                if (!b.Popped)
                {
                    var str = new Line { X1 = b.Position.X, Y1 = b.Position.Y + b.Radius, X2 = b.Position.X, Y2 = b.Position.Y + b.Radius + 30, Stroke = Brushes.White, StrokeThickness = 1, Opacity = 0.6 };
                    GameCanvas.Children.Add(str);
                }
            }

            foreach (var kvp in _handPositions)
            {
                var cursor = _handCursors[kvp.Key];
                Canvas.SetLeft(cursor, kvp.Value.X - 15);
                Canvas.SetTop(cursor, kvp.Value.Y - 15);
                if (!GameCanvas.Children.Contains(cursor)) GameCanvas.Children.Add(cursor);
            }
        }

        private void UpdateHud() => ScoreText.Text = $"Popped: {_score}";
    }
}
