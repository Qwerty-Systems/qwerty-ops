using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using KinectSuite.Core;
using Microsoft.Kinect;

namespace KinectSuite.Fitness
{
    public partial class FitnessTrackerPage : UserControl, IModulePage
    {
        // Approximate METs (metabolic equivalents) used for a rough calorie estimate.
        // This is intentionally simple - it is not a substitute for a proper fitness device.
        private static readonly Dictionary<string, double> MetValues = new Dictionary<string, double>
        {
            { "Squats", 5.0 },
            { "Jumping Jacks", 8.0 },
            { "Overhead Arm Raises", 3.5 },
        };

        private readonly List<IExerciseDetector> _detectors = new List<IExerciseDetector>
        {
            new SquatDetector(),
            new JumpingJackDetector(),
            new ArmRaiseDetector(),
        };

        private IExerciseDetector _current;
        private DispatcherTimer _uiTimer;
        private DateTime _sessionStart;
        private bool _sessionActive;

        public FitnessTrackerPage()
        {
            InitializeComponent();

            foreach (var d in _detectors) ExerciseCombo.Items.Add(d.Name);
            ExerciseCombo.SelectedIndex = 0;
            _current = _detectors[0];

            _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _uiTimer.Tick += (s, e) => RefreshUi();
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
            ReloadHistory();
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
            if (_sessionActive) StopSession();
        }

        private void ExerciseCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int idx = ExerciseCombo.SelectedIndex;
            if (idx < 0 || idx >= _detectors.Count) return;
            _current = _detectors[idx];
            _current.Reset();
            RefreshUi();
        }

        private void StartStop_Click(object sender, RoutedEventArgs e)
        {
            if (_sessionActive) StopSession();
            else StartSession();
        }

        private void StartSession()
        {
            _current.Reset();
            _sessionStart = DateTime.Now;
            _sessionActive = true;
            StartStopButton.Content = "Stop Session";
            _uiTimer.Start();
        }

        private void StopSession()
        {
            _sessionActive = false;
            StartStopButton.Content = "Start Session";
            _uiTimer.Stop();

            var duration = DateTime.Now - _sessionStart;
            double weightKg = 70;
            double.TryParse(WeightBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out weightKg);
            double met = MetValues.TryGetValue(_current.Name, out var m) ? m : 4.0;
            double calories = met * weightKg * (duration.TotalHours);

            if (_current.Reps > 0)
            {
                WorkoutHistory.Save(new WorkoutRecord
                {
                    StartedAt = _sessionStart,
                    ExerciseName = _current.Name,
                    Reps = _current.Reps,
                    Duration = duration,
                    EstimatedCalories = calories,
                });
                ReloadHistory();
                Achievements.RecordScore("Fitness Tracker", _current.Reps);
            }
            RefreshUi();
        }

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            if (!_sessionActive) return;
            var skeleton = KinectManager.PrimarySkeleton(e.Skeletons);
            if (skeleton != null) _current.Update(skeleton);
        }

        private void RefreshUi()
        {
            RepsText.Text = _current.Reps.ToString();
            FeedbackText.Text = _current.FormFeedback;

            var elapsed = _sessionActive ? DateTime.Now - _sessionStart : TimeSpan.Zero;
            TimerText.Text = elapsed.ToString(@"mm\:ss");

            double weightKg;
            double.TryParse(WeightBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out weightKg);
            if (weightKg <= 0) weightKg = 70;
            double met = MetValues.TryGetValue(_current.Name, out var m) ? m : 4.0;
            double calories = met * weightKg * elapsed.TotalHours;
            CaloriesText.Text = $"~{calories:F1} kcal";
        }

        private void ReloadHistory()
        {
            HistoryList.ItemsSource = WorkoutHistory.LoadAll();
        }
    }
}
