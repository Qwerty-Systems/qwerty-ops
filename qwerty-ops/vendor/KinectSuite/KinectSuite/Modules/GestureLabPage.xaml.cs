using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core;
using Microsoft.Kinect;

namespace KinectSuite.Modules
{
    public partial class GestureLabPage : UserControl, IModulePage
    {
        private readonly GestureEngine _engine = new GestureEngine();
        private readonly Dictionary<GestureType, byte> _bindings = new Dictionary<GestureType, byte>();
        private Skeleton[] _lastSkeletons;
        private bool _slidersReady;
        private DateTime _lastSignalsPaint = DateTime.MinValue;

        public GestureLabPage()
        {
            InitializeComponent();
            GestureSettings.LoadInto(_engine);
            InitSliders();
            BuildBindingsUI();
            _engine.GestureRecognized += OnGestureRecognized;
        }

        /// <summary>
        /// Pushes the engine's current thresholds into the sliders. <c>_slidersReady</c> stops
        /// the ValueChanged handlers from running while we do it - without that guard the very
        /// first assignment raised Threshold_Changed, which read *all five* sliders (four of
        /// them still at their XAML load-time value, i.e. the slider minimum), pushed those
        /// into the engine and persisted them. Every game then loaded jump 0.03 / crouch 0.03 /
        /// lean 0.05 / push 0.1 and the recognizer fired constantly for a standing player.
        /// </summary>
        private void InitSliders()
        {
            _slidersReady = false;
            try
            {
                SwipeDistSlider.Value = _engine.SwipeMinDistance;
                JumpSlider.Value = _engine.JumpRiseThreshold;
                CrouchSlider.Value = _engine.CrouchDropThreshold;
                LeanSlider.Value = _engine.LeanThreshold;
                PushSlider.Value = _engine.PushDepthThreshold;
            }
            finally { _slidersReady = true; }
        }

        /// <summary>config.ini key holding the saved key name for one gesture, e.g.
        /// <c>GestureBindingSwipeRight=Space</c>.</summary>
        private static string BindingKey(GestureType type) => "GestureBinding" + type;

        private void BuildBindingsUI()
        {
            var panel = new StackPanel();
            int restored = 0;

            foreach (GestureType type in Enum.GetValues(typeof(GestureType)))
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var label = new TextBlock { Text = type.ToString(), VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("SubHeaderText") };
                Grid.SetColumn(label, 0);

                var keyNames = KeySimulator.VirtualKeys.Keys.ToList();
                var combo = new ComboBox { ItemsSource = keyNames, SelectedIndex = keyNames.Count - 1 };

                // Restore last time's binding *before* hooking SelectionChanged, so restoring is
                // not itself taken for a user edit (and doesn't rewrite config.ini on every open).
                // These used to live in memory only, so every mapping was lost on restart.
                string saved = AppConfig.Get(BindingKey(type), "");
                if (!string.IsNullOrEmpty(saved) && keyNames.Contains(saved))
                {
                    combo.SelectedItem = saved;
                    _bindings[type] = KeySimulator.VirtualKeys[saved];
                    restored++;
                }

                combo.SelectionChanged += (s, e) =>
                {
                    var key = combo.SelectedItem as string;
                    if (key == null) return;

                    _bindings[type] = KeySimulator.VirtualKeys[key];
                    AppConfig.Set(BindingKey(type), key);
                    AppConfig.Save();
                };
                Grid.SetColumn(combo, 1);

                row.Children.Add(label);
                row.Children.Add(combo);
                panel.Children.Add(row);
            }
            BindingsList.Content = panel;

            if (restored > 0) GestureLog.Items.Insert(0, $"restored {restored} saved gesture -> key binding(s)");
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
        }

        private void Threshold_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // WPF coerces Slider.Value into [Minimum,Maximum] when Minimum/Maximum are
            // applied during XAML load, which raises ValueChanged before EndInit() runs
            // and before the sibling slider fields are created. The resulting reads of
            // (still-null) sibling sliders throw NullReferenceException, and because the
            // value is set via the reflection-based BAML writer the error is surfaced as
            // "Exception has been thrown by the target of an invocation". Ignore those
            // spurious pre-load notifications; real user changes happen after load when
            // IsInitialized is true and every slider field is non-null.
            if (!IsInitialized || !_slidersReady) return;

            _engine.SwipeMinDistance = SwipeDistSlider.Value;
            _engine.JumpRiseThreshold = JumpSlider.Value;
            _engine.CrouchDropThreshold = CrouchSlider.Value;
            _engine.LeanThreshold = LeanSlider.Value;
            _engine.PushDepthThreshold = PushSlider.Value;
            GestureSettings.SaveFrom(_engine);
        }

        private void Recalibrate_Click(object sender, RoutedEventArgs e)
        {
            var primary = KinectManager.PrimarySkeleton(_lastSkeletons);
            if (primary == null)
            {
                GestureLog.Items.Insert(0, "recalibrate: no tracked player right now");
                return;
            }

            _engine.Calibrate(primary);
            GestureLog.Items.Insert(0, $"recalibrated: standing hip Y = {_engine.Signals.BaselineHipY:0.000} m");
        }

        private void RestoreDefaults_Click(object sender, RoutedEventArgs e)
        {
            GestureSettings.RestoreDefaults(_engine);   // defaults + saved to config.ini
            InitSliders();                              // and reflected in the sliders
            GestureLog.Items.Insert(0, "thresholds restored to defaults (and saved)");
        }

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            _lastSkeletons = e.Skeletons;
            var primary = KinectManager.PrimarySkeleton(e.Skeletons);
            if (primary != null) _engine.Update(primary);
            UpdateSignalReadout(primary);
        }

        /// <summary>
        /// Repaints the live signal readout. Throttled to ~10Hz - the skeleton stream runs at
        /// 30Hz and there is no point re-laying-out text that often. Being able to see the raw
        /// numbers is what turns "gestures don't work" into "my lean is only 0.06 m but the
        /// threshold is 0.14 m".
        /// </summary>
        private void UpdateSignalReadout(Skeleton primary)
        {
            var now = DateTime.Now;
            if ((now - _lastSignalsPaint).TotalMilliseconds < 100) return;
            _lastSignalsPaint = now;

            if (primary == null)
            {
                SignalReadout.Text = "No tracked player. Step in front of the sensor - the recognizer only sees skeletons in the 'Tracked' state.";
                return;
            }

            var s = _engine.Signals;
            string last = s.LastGesture.HasValue
                ? $"{s.LastGesture.Value}  ({(now - s.LastGestureAt).TotalSeconds:0.0}s ago)"
                : "none yet";

            SignalReadout.Text =
                $"player 0x{primary.TrackingId:X}    baseline hip Y {s.BaselineHipY:0.000} m    hip dY {s.HipDeltaY:+0.000;-0.000;0.000} m    lean {s.LeanOffset:+0.000;-0.000;0.000} m\n" +
                $"thresholds   jump {_engine.JumpRiseThreshold:0.00}    crouch {_engine.CrouchDropThreshold:0.00}    lean {_engine.LeanThreshold:0.00}    swipe {_engine.SwipeMinDistance:0.00} m at >= {_engine.SwipeMinSpeed:0.00} m/s    push {_engine.PushDepthThreshold:0.00} m\n" +
                $"left hand    dX {s.LeftHandDx:+0.00;-0.00;0.00}   dY {s.LeftHandDy:+0.00;-0.00;0.00}   dZ {s.LeftHandDz:+0.00;-0.00;0.00}    speed {s.LeftHandSpeed:0.00} m/s    above head {s.LeftHandAboveHead:+0.00;-0.00;0.00} m    wave reversals {s.LeftWaveReversals}\n" +
                $"right hand   dX {s.RightHandDx:+0.00;-0.00;0.00}   dY {s.RightHandDy:+0.00;-0.00;0.00}   dZ {s.RightHandDz:+0.00;-0.00;0.00}    speed {s.RightHandSpeed:0.00} m/s    above head {s.RightHandAboveHead:+0.00;-0.00;0.00} m    wave reversals {s.RightWaveReversals}\n" +
                $"last gesture: {last}";
        }

        private void OnGestureRecognized(object sender, GestureEventArgs e)
        {
            GestureLog.Items.Insert(0, e.ToString());
            while (GestureLog.Items.Count > 100) GestureLog.Items.RemoveAt(GestureLog.Items.Count - 1);

            if (_bindings.TryGetValue(e.Type, out var vk))
                KeySimulator.Tap(vk);
        }
    }
}
