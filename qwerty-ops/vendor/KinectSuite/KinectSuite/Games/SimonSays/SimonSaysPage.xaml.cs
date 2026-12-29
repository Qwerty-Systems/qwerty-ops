using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KinectSuite.Core;
using KinectSuite.Games.Shared;
using KinectSuite.Core.Audio;

namespace KinectSuite.Games.SimonSays
{
    /// <summary>
    /// A body-gesture memory game: six "buttons" mapped to six distinct gestures
    /// (raise left/right hand, jump, crouch, lean left/right). Simon shows a growing
    /// sequence by highlighting tiles; the player must reproduce it with real movement.
    /// Doubles as a fun, very direct test that every gesture in <see cref="GestureEngine"/>
    /// is individually distinguishable - if two gestures keep getting confused here,
    /// that's a sign to loosen/tighten their thresholds in Gesture Lab.
    /// </summary>
    public partial class SimonSaysPage : UserControl, IModulePage
    {
        private class SimonButton
        {
            public GestureType Gesture;
            public BodySide Side;
            public string Label;
            public Border Tile;
        }

        private readonly GestureEngine _gestures = new GestureEngine();
        private readonly List<SimonButton> _buttons = new List<SimonButton>();
        private readonly List<int> _sequence = new List<int>();
        private readonly Random _rng = new Random();

        private int _expectedIndex;
        private int _lives;
        private bool _waitingForInput;
        private bool _busyShowingSequence;
        private bool _running;

        public SimonSaysPage()
        {
            InitializeComponent();
            BuildButtons();
            _gestures.GestureRecognized += OnGesture;
        }

        private void BuildButtons()
        {
            var defs = new (GestureType g, BodySide s, string label, Color color)[]
            {
                (GestureType.HandRaised, BodySide.Left, "Raise\nLeft Hand", Color.FromRgb(0x33,0xC5,0xFF)),
                (GestureType.HandRaised, BodySide.Right, "Raise\nRight Hand", Color.FromRgb(0x7C,0xFF,0x6B)),
                (GestureType.Jump, BodySide.None, "Jump", Color.FromRgb(0xFF,0x9E,0x2C)),
                (GestureType.Crouch, BodySide.None, "Crouch", Color.FromRgb(0xE8,0x4C,0x4C)),
                (GestureType.LeanLeft, BodySide.None, "Lean\nLeft", Color.FromRgb(0xC7,0x7D,0xFF)),
                (GestureType.LeanRight, BodySide.None, "Lean\nRight", Color.FromRgb(0xF5,0xE0,0x50)),
            };

            foreach (var d in defs)
            {
                var tile = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(60, d.color.R, d.color.G, d.color.B)),
                    BorderBrush = new SolidColorBrush(d.color),
                    BorderThickness = new Thickness(3),
                    CornerRadius = new CornerRadius(14),
                    Margin = new Thickness(12),
                    Child = new TextBlock
                    {
                        Text = d.label,
                        Foreground = Brushes.White,
                        FontSize = 18,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextAlignment = TextAlignment.Center,
                    }
                };
                TilesGrid.Children.Add(tile);
                _buttons.Add(new SimonButton { Gesture = d.g, Side = d.s, Label = d.label, Tile = tile });
            }
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;

            // The shared pre-game menu owns "what starts a game" now. The in-page Start
            // button still works once the menu has been closed.
            Menu.PlayRequested -= Menu_PlayRequested;
            Menu.PlayRequested += Menu_PlayRequested;
            Menu.MenuOpened -= Menu_MenuOpened;
            Menu.MenuOpened += Menu_MenuOpened;
            Menu.Attach(GameMenuPresets.SimonSays);
            Menu.Begin();
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
            _running = false;
            Menu.End();
        }

        /// <summary>Menu "Play" - exactly what the in-page Start button does.</summary>
        private void Menu_PlayRequested() => StartRound();

        /// <summary>The menu is on screen, so pause the sequence behind it.</summary>
        private void Menu_MenuOpened() => _running = false;

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            var skeleton = KinectManager.PrimarySkeleton(e.Skeletons);
            if (skeleton != null) _gestures.Update(skeleton);
        }

        private void Start_Click(object sender, RoutedEventArgs e) => StartRound();

        /// <summary>Shared by the in-page Start button and the pre-game menu's Play card.</summary>
        private async void StartRound()
        {
            _sequence.Clear();
            _lives = GameBalance.SimonSays.Lives;
            _running = true;
            StartButton.IsEnabled = false;
            SoundManager.Play(SoundEvent.Countdown);
            await NextRound();
        }

        private async Task NextRound()
        {
            _sequence.Add(_rng.Next(_buttons.Count));
            UpdateLivesText();
            StatusText.Text = "Watch...";
            await ShowSequence();

            _expectedIndex = 0;
            _waitingForInput = true;
            StatusText.Text = "Your turn - repeat the sequence!";
        }

        private async Task ShowSequence()
        {
            _busyShowingSequence = true;
            foreach (var idx in _sequence)
            {
                await FlashTile(idx, TimeSpan.FromMilliseconds(550));
                await Task.Delay(200);
            }
            _busyShowingSequence = false;
        }

        private async Task FlashTile(int index, TimeSpan duration)
        {
            var tile = _buttons[index].Tile;
            var original = tile.Background;
            tile.Background = Brushes.White;
            await Task.Delay(duration);
            tile.Background = original;
        }

        private void OnGesture(object sender, GestureEventArgs e)
        {
            if (!_running || !_waitingForInput || _busyShowingSequence) return;

            int pressedIndex = _buttons.FindIndex(b => b.Gesture == e.Type && (b.Side == BodySide.None || b.Side == e.Side));
            if (pressedIndex < 0) return; // not one of the six mapped gestures

            Dispatcher.Invoke(() => ProcessPress(pressedIndex));
        }

        private async void ProcessPress(int pressedIndex)
        {
            if (!_waitingForInput) return;
            _ = FlashTile(pressedIndex, TimeSpan.FromMilliseconds(200));

            if (pressedIndex == _sequence[_expectedIndex])
            {
                SoundManager.Play(SoundEvent.Hit);
                _expectedIndex++;
                if (_expectedIndex >= _sequence.Count)
                {
                    _waitingForInput = false;
                    SoundManager.Play(SoundEvent.PowerUp);
                    StatusText.Text = "Correct! Next round...";
                    await Task.Delay(700);
                    if (_running) await NextRound();
                }
            }
            else
            {
                // A wrong press costs a life and replays the same sequence instead of ending the
                // game outright on the first mistake - the old behaviour made a "round" last
                // about as long as your concentration did.
                _lives--;
                SoundManager.Play(SoundEvent.Miss);
                UpdateLivesText();

                if (_lives <= 0)
                {
                    _waitingForInput = false;
                    _running = false;
                    StatusText.Text = $"Game over - you reached round {_sequence.Count}.";
                    StartButton.IsEnabled = true;
                    StartButton.Content = "Try Again";
                    SoundManager.Play(SoundEvent.RoundEnd);
                    Achievements.RecordScore("Simon Says", _sequence.Count);
                    return;
                }

                _waitingForInput = false;
                StatusText.Text = $"Wrong - watch it again ({_lives} left)...";
                await Task.Delay(700);
                if (!_running) return;

                await ShowSequence();
                _expectedIndex = 0;
                _waitingForInput = true;
                StatusText.Text = "Your turn - repeat the sequence!";
            }
        }

        private void UpdateLivesText() =>
            RoundText.Text = $"Round: {_sequence.Count}   Lives: {new string('❤', Math.Max(0, _lives))}";
    }
}
