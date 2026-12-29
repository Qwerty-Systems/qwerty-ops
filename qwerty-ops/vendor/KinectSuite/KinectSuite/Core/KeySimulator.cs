using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KinectSuite.Core
{
    /// <summary>
    /// Sends synthetic keyboard input to the foreground application, the same trick
    /// TT_FAAST uses to let Kinect gestures drive games/apps that know nothing about
    /// Kinect. Used by the Gesture Lab's "map gesture -> key" feature.
    /// </summary>
    public static class KeySimulator
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const uint KEYEVENTF_KEYUP = 0x0002;

        public static readonly Dictionary<string, byte> VirtualKeys = new Dictionary<string, byte>
        {
            { "Up Arrow", 0x26 }, { "Down Arrow", 0x28 }, { "Left Arrow", 0x25 }, { "Right Arrow", 0x27 },
            { "Space", 0x20 }, { "Enter", 0x0D }, { "W", 0x57 }, { "A", 0x41 }, { "S", 0x53 }, { "D", 0x44 },
            { "(none)", 0x00 }
        };

        public static void Tap(byte virtualKeyCode)
        {
            if (virtualKeyCode == 0x00) return;
            keybd_event(virtualKeyCode, 0, 0, UIntPtr.Zero);
            keybd_event(virtualKeyCode, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
    }
}
