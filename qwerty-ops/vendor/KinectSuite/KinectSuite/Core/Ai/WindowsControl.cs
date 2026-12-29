using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// The Windows half of the assistant's tool set: enumerating and focusing windows, launching
    /// apps and URLs, typing text, sending key combinations, changing the volume, and grabbing a
    /// screenshot. Plain user32 P/Invoke plus Process.Start - no UI Automation, no extra
    /// dependency, no elevation.
    ///
    /// Input is injected with <c>SendInput</c> (not <c>keybd_event</c>) because SendInput carries
    /// a 16-bit scan code, which is what <c>KEYEVENTF_UNICODE</c> needs in order to type
    /// characters that are not on the keyboard layout.
    /// </summary>
    public static class WindowsControl
    {
        // ---- window enumeration / focus -------------------------------------------------
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);

        private const int SW_RESTORE = 9;
        private const int SM_CXSCREEN = 0;
        private const int SM_CYSCREEN = 1;

        // ---- input injection -------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;   // only here to give the union its real size
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] inputs, int cbSize);

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_UNICODE = 0x0004;

        /// <summary>Names accepted by <see cref="SendKeys"/>, on top of single letters/digits.</summary>
        private static readonly Dictionary<string, byte> VirtualKeys = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
        {
            { "ctrl", 0x11 }, { "control", 0x11 }, { "alt", 0x12 }, { "shift", 0x10 }, { "win", 0x5B },
            { "enter", 0x0D }, { "return", 0x0D }, { "tab", 0x09 }, { "esc", 0x1B }, { "escape", 0x1B },
            { "space", 0x20 }, { "backspace", 0x08 }, { "delete", 0x2E }, { "del", 0x2E }, { "insert", 0x2D },
            { "up", 0x26 }, { "down", 0x28 }, { "left", 0x25 }, { "right", 0x27 },
            { "home", 0x24 }, { "end", 0x23 }, { "pageup", 0x21 }, { "pagedown", 0x22 },
            { "f1", 0x70 }, { "f2", 0x71 }, { "f3", 0x72 }, { "f4", 0x73 }, { "f5", 0x74 }, { "f6", 0x75 },
            { "f7", 0x76 }, { "f8", 0x77 }, { "f9", 0x78 }, { "f10", 0x79 }, { "f11", 0x7A }, { "f12", 0x7B },
            { "volumeup", 0xAF }, { "volumedown", 0xAE }, { "mute", 0xAD },
            { "playpause", 0xB3 }, { "nexttrack", 0xB0 }, { "prevtrack", 0xB1 },
        };

        /// <summary>Visible top-level windows that have a title, in Windows' own z-order.</summary>
        public static List<string> ListWindows()
        {
            var titles = new List<string>();
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd)) return true;

                int length = GetWindowTextLength(hWnd);
                if (length <= 0) return true;

                var buffer = new StringBuilder(length + 2);
                GetWindowText(hWnd, buffer, buffer.Capacity);
                string title = buffer.ToString().Trim();
                if (title.Length > 0) titles.Add(title);
                return true;
            }, IntPtr.Zero);

            return titles;
        }

        public static string GetForegroundWindowTitle()
        {
            var buffer = new StringBuilder(512);
            GetWindowText(GetForegroundWindow(), buffer, buffer.Capacity);
            return buffer.ToString();
        }

        /// <summary>Brings the first window whose title contains <paramref name="titlePart"/> to
        /// the front and returns its full title.</summary>
        public static string FocusWindow(string titlePart)
        {
            if (string.IsNullOrWhiteSpace(titlePart)) throw new ArgumentException("title is required");

            IntPtr match = IntPtr.Zero;
            string matchedTitle = null;

            EnumWindows((hWnd, _) =>
            {
                if (match != IntPtr.Zero || !IsWindowVisible(hWnd)) return true;

                int length = GetWindowTextLength(hWnd);
                if (length <= 0) return true;

                var buffer = new StringBuilder(length + 2);
                GetWindowText(hWnd, buffer, buffer.Capacity);
                string title = buffer.ToString();

                if (title.IndexOf(titlePart, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    match = hWnd;
                    matchedTitle = title;
                }
                return true;
            }, IntPtr.Zero);

            if (match == IntPtr.Zero)
                throw new InvalidOperationException($"No visible window whose title contains '{titlePart}'.");

            ShowWindow(match, SW_RESTORE);
            SetForegroundWindow(match);
            return matchedTitle;
        }

        /// <summary>Launches an application, executable, document or folder. Names on the PATH
        /// ('notepad', 'calc', 'mspaint', 'explorer') resolve through ShellExecute - the same
        /// mechanism the Windows Run box uses.</summary>
        public static string OpenApp(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) throw new ArgumentException("target is required");

            if (File.Exists(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) ?? "" });
                return "started " + target;
            }

            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return "launched " + target;
        }

        public static string OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("url is required");
            if (!url.Contains("://")) url = "https://" + url;

            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return "opened " + url;
        }

        /// <summary>Types arbitrary text into whatever window has focus (Unicode-safe).</summary>
        public static string TypeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "nothing to type";
            if (text.Length > 2000) text = text.Substring(0, 2000);

            foreach (char c in text)
            {
                var down = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE } } };
                var up = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } };
                SendInput(2, new[] { down, up }, Marshal.SizeOf(typeof(INPUT)));
            }

            return $"typed {text.Length} character(s)";
        }

        /// <summary>Sends a key combination such as "ctrl+shift+esc" or "alt+f4". Modifiers are
        /// held down for the duration, which is what real shortcuts expect.</summary>
        public static string SendKeys(string combination)
        {
            if (string.IsNullOrWhiteSpace(combination))
                throw new ArgumentException("keys is required, e.g. \"ctrl+shift+esc\"");

            var keys = new List<byte>();
            foreach (var part in combination.Split(new[] { '+', ',' }, StringSplitOptions.RemoveEmptyEntries))
                keys.Add(ResolveKey(part.Trim()));

            var inputs = new List<INPUT>();
            foreach (byte key in keys)
                inputs.Add(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = key } } });

            for (int i = keys.Count - 1; i >= 0; i--)
                inputs.Add(new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = keys[i], dwFlags = KEYEVENTF_KEYUP } } });

            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            return "sent " + combination;
        }

        /// <summary>Volume, mute and media keys - the same scancodes a keyboard sends, so this
        /// works with any audio device and needs no COM interop.</summary>
        public static string SendMediaKey(string action, int steps = 5)
        {
            switch ((action ?? "").Trim().ToLowerInvariant())
            {
                case "up": case "volumeup": return Repeat("volumeup", steps);
                case "down": case "volumedown": return Repeat("volumedown", steps);
                case "mute": return SendKeys("mute");
                case "play": case "pause": case "playpause": return SendKeys("playpause");
                case "next": return SendKeys("nexttrack");
                case "previous": case "prev": return SendKeys("prevtrack");
                default:
                    throw new ArgumentException($"Unknown media action '{action}'. Use up, down, mute, playpause, next or previous.");
            }
        }

        private static string Repeat(string key, int count)
        {
            if (count < 1) count = 1;
            if (count > 50) count = 50;
            for (int i = 0; i < count; i++) SendKeys(key);
            return $"{key} x{count}";
        }

        /// <summary>Captures the primary screen to a PNG and returns the file path.</summary>
        public static string Screenshot(string path = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine(Path.GetTempPath(), "kinectsuite-screenshot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");

            int width = GetSystemMetrics(SM_CXSCREEN);
            int height = GetSystemMetrics(SM_CYSCREEN);
            if (width <= 0 || height <= 0) throw new InvalidOperationException("Could not read the screen size.");

            using (var bitmap = new Bitmap(width, height))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(0, 0, 0, 0, new Size(width, height));

                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory)) Directory.CreateDirectory(directory);
                bitmap.Save(path, ImageFormat.Png);
            }

            return path;
        }

        private static byte ResolveKey(string name)
        {
            if (VirtualKeys.TryGetValue(name, out byte mapped)) return mapped;

            if (name.Length == 1)
            {
                char c = char.ToUpperInvariant(name[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return (byte)c;
            }

            throw new ArgumentException($"Unknown key '{name}'. Try ctrl, alt, shift, win, enter, tab, esc, space, arrows, f1-f12, or a letter/digit.");
        }
    }
}
