using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace KinectSuite.Core
{
    /// <summary>
    /// Shared mouse/keyboard fallback so every game stays playable with no sensor.
    /// The Kinect remains the primary controller; these hooks only supplement it:
    ///  - mouse movement/click on the game canvas acts like a hand cursor
    ///    (Fruit Ninja, Balloon Pop, Whack-a-Mole),
    ///  - keys act like body gestures (Flappy Bird, Danger Surf, Space Blaster,
    ///    Simon Says).
    /// Pages opt in in OnActivated() and release in OnDeactivated(). All callbacks
    /// are guarded so they do nothing while the shared pre-game menu is open or the
    /// round is not running.
    /// </summary>
    public sealed class MouseKeyboardFallback : IDisposable
    {
        private UIElement _canvas;
        private Window _window;
        private bool _mouseHooked;
        private bool _keyboardHooked;

        public Func<bool> IsGameRunning;
        public Func<bool> IsMenuOpen;

        public event EventHandler<Point> MouseMovedTo;
        public event EventHandler<Point> MouseClickedAt;
        public event EventHandler<Key> KeyPressed;

        public void HookMouse(UIElement canvas)
        {
            UnhookMouse();
            _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
            _canvas.MouseMove += Canvas_MouseMove;
            _canvas.MouseLeftButtonDown += Canvas_MouseDown;
            _mouseHooked = true;
        }

        public void HookKeyboard(UIElement scope)
        {
            UnhookKeyboard();
            _window = Window.GetWindow(scope) ?? Application.Current?.MainWindow;
            if (_window == null) return;
            _window.PreviewKeyDown += Window_PreviewKeyDown;
            _keyboardHooked = true;
        }

        private bool InputAllowed()
        {
            try
            {
                if (IsMenuOpen != null && IsMenuOpen()) return false;
                if (IsGameRunning != null && !IsGameRunning()) return false;
            }
            catch { return false; }
            return true;
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!InputAllowed()) return;
            try
            {
                var canvas = _canvas as System.Windows.Controls.Canvas;
                Point p = canvas != null
                    ? e.GetPosition(canvas)
                    : e.GetPosition((IInputElement)sender);
                MouseMovedTo?.Invoke(this, p);
            }
            catch { /* fallback must never break gameplay */ }
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!InputAllowed()) return;
            try
            {
                var canvas = _canvas as System.Windows.Controls.Canvas;
                Point p = canvas != null
                    ? e.GetPosition(canvas)
                    : e.GetPosition((IInputElement)sender);
                MouseClickedAt?.Invoke(this, p);
                MouseMovedTo?.Invoke(this, p);
            }
            catch { /* ignore */ }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!InputAllowed()) return;
            // Let text boxes keep their keystrokes (peer URL, session name, ...).
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused is System.Windows.Controls.TextBox) return;
            try { KeyPressed?.Invoke(this, e.Key); }
            catch { /* ignore */ }
        }

        public void UnhookMouse()
        {
            if (_mouseHooked && _canvas != null)
            {
                try
                {
                    _canvas.MouseMove -= Canvas_MouseMove;
                    _canvas.MouseLeftButtonDown -= Canvas_MouseDown;
                }
                catch { /* ignore */ }
            }
            _mouseHooked = false;
            _canvas = null;
        }

        public void UnhookKeyboard()
        {
            if (_keyboardHooked && _window != null)
            {
                try { _window.PreviewKeyDown -= Window_PreviewKeyDown; }
                catch { /* ignore */ }
            }
            _keyboardHooked = false;
            _window = null;
        }

        public void Dispose()
        {
            UnhookMouse();
            UnhookKeyboard();
        }
    }
}
