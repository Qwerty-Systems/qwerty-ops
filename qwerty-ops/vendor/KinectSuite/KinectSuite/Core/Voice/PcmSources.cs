using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using KinectSuite.Core.Ai;
using Microsoft.Kinect;

namespace KinectSuite.Core.Voice
{
    /// <summary>The Kinect's four-microphone array as 16 kHz / 16-bit / mono PCM (what Whisper wants).</summary>
    public sealed class KinectPcmSource : IPcmSource
    {
        private readonly KinectSensor _sensor;
        private Stream _stream;

        public KinectPcmSource(KinectSensor sensor) { _sensor = sensor ?? throw new ArgumentNullException(nameof(sensor)); }

        public void Start()
        {
            _sensor.AudioSource.EchoCancellationMode = EchoCancellationMode.None;
            _sensor.AudioSource.AutomaticGainControlEnabled = false;      // per the Kinect SDK's guidance for speech
            _sensor.AudioSource.NoiseSuppression = true;
            _sensor.AudioSource.BeamAngleMode = BeamAngleMode.Adaptive;   // steer towards whoever is talking
            _stream = _sensor.AudioSource.Start();
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            var s = _stream;
            if (s == null) return 0;
            try { return s.Read(buffer, offset, count); }
            catch (ObjectDisposedException) { return 0; }
            catch (IOException) { return 0; }
        }

        public void Stop()
        {
            try { _sensor.AudioSource.Stop(); } catch { /* sensor already gone */ }
            _stream = null;
        }

        public void Dispose() => Stop();
    }

    /// <summary>The default Windows recording device (for PCs with no Kinect plugged in) via the classic
    /// winmm waveIn API - no extra NuGet package. Polling, not callbacks, to keep the interop small.</summary>
    public sealed class WaveInPcmSource : IPcmSource
    {
        private const int BufferCount = 4;
        private const int BufferBytes = 3200;                 // 100 ms at 16 kHz mono 16-bit
        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        private const uint WHDR_DONE = 0x1;

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag, nChannels;
            public uint nSamplesPerSec, nAvgBytesPerSec;
            public ushort nBlockAlign, wBitsPerSample, cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength, dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags, dwLoops;
            public IntPtr lpNext, reserved;
        }

        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr hwi, uint deviceId, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr header, int size);
        [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr header, int size);
        [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr header, int size);
        [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);

        private static readonly int HeaderSize = Marshal.SizeOf(typeof(WAVEHDR));

        private IntPtr _hwi;
        private readonly IntPtr[] _headers = new IntPtr[BufferCount];
        private readonly IntPtr[] _data = new IntPtr[BufferCount];
        private volatile bool _running;
        private int _next;
        private byte[] _pending = new byte[0];
        private int _pendingPos;

        public void Start()
        {
            var format = new WAVEFORMATEX
            {
                wFormatTag = 1, nChannels = 1, nSamplesPerSec = 16000, nAvgBytesPerSec = 32000,
                nBlockAlign = 2, wBitsPerSample = 16, cbSize = 0,
            };
            int result = waveInOpen(out _hwi, WAVE_MAPPER, ref format, IntPtr.Zero, IntPtr.Zero, 0);
            if (result != 0) throw new InvalidOperationException("Could not open the default microphone (waveIn error " + result + ").");

            for (int i = 0; i < BufferCount; i++)
            {
                _data[i] = Marshal.AllocHGlobal(BufferBytes);
                _headers[i] = Marshal.AllocHGlobal(HeaderSize);
                Arm(i);
            }
            _running = true;
            waveInStart(_hwi);
        }

        private void Arm(int i)
        {
            var header = new WAVEHDR { lpData = _data[i], dwBufferLength = BufferBytes };
            Marshal.StructureToPtr(header, _headers[i], false);
            waveInPrepareHeader(_hwi, _headers[i], HeaderSize);
            waveInAddBuffer(_hwi, _headers[i], HeaderSize);
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            while (_running)
            {
                if (_pendingPos < _pending.Length)
                {
                    int n = Math.Min(count, _pending.Length - _pendingPos);
                    Buffer.BlockCopy(_pending, _pendingPos, buffer, offset, n);
                    _pendingPos += n;
                    return n;
                }

                var header = (WAVEHDR)Marshal.PtrToStructure(_headers[_next], typeof(WAVEHDR));
                if ((header.dwFlags & WHDR_DONE) == 0) { Thread.Sleep(10); continue; }

                _pending = new byte[header.dwBytesRecorded];
                Marshal.Copy(header.lpData, _pending, 0, (int)header.dwBytesRecorded);
                _pendingPos = 0;

                waveInUnprepareHeader(_hwi, _headers[_next], HeaderSize);
                Arm(_next);
                _next = (_next + 1) % BufferCount;
            }
            return 0;
        }

        public void Stop()
        {
            if (!_running && _hwi == IntPtr.Zero) return;
            _running = false;
            if (_hwi != IntPtr.Zero)
            {
                waveInStop(_hwi);
                waveInReset(_hwi);
                for (int i = 0; i < BufferCount; i++)
                {
                    if (_headers[i] != IntPtr.Zero) { waveInUnprepareHeader(_hwi, _headers[i], HeaderSize); Marshal.FreeHGlobal(_headers[i]); _headers[i] = IntPtr.Zero; }
                    if (_data[i] != IntPtr.Zero) { Marshal.FreeHGlobal(_data[i]); _data[i] = IntPtr.Zero; }
                }
                waveInClose(_hwi);
                _hwi = IntPtr.Zero;
            }
        }

        public void Dispose() => Stop();
    }
}
