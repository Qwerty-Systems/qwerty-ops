using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Kinect;

namespace KinectSuite.Core
{
    public class ColorFrameReadyArgs : EventArgs
    {
        public byte[] Pixels { get; }
        public int Width { get; }
        public int Height { get; }
        public ColorFrameReadyArgs(byte[] pixels, int w, int h) { Pixels = pixels; Width = w; Height = h; }
    }

    public class DepthFrameReadyArgs : EventArgs
    {
        public short[] RawDepth { get; }
        public int Width { get; }
        public int Height { get; }
        public DepthFrameReadyArgs(short[] raw, int w, int h) { RawDepth = raw; Width = w; Height = h; }
    }

    public class SkeletonsReadyArgs : EventArgs
    {
        public Skeleton[] Skeletons { get; }
        public SkeletonsReadyArgs(Skeleton[] skeletons) { Skeletons = skeletons; }
    }

    /// <summary>
    /// Central owner of the physical Kinect sensor. Every page/game in the suite goes
    /// through this singleton instead of touching <see cref="KinectSensor"/> directly,
    /// so streams only ever get enabled once, and hot-plug (unplug/replug) is handled
    /// in exactly one place.
    ///
    /// Usage from any module:
    ///     KinectManager.Instance.SkeletonsReady += (s, e) => { ... };
    ///     KinectManager.Instance.EnsureStarted();
    /// </summary>
    public sealed class KinectManager
    {
        private static readonly Lazy<KinectManager> _lazy = new Lazy<KinectManager>(() => new KinectManager());
        public static KinectManager Instance => _lazy.Value;

        public KinectSensor Sensor { get; private set; }
        public bool IsRunning => Sensor != null && Sensor.Status == KinectStatus.Connected && Sensor.IsRunning;
        public bool NearModeSupported { get; private set; } = true;

        public event EventHandler<ColorFrameReadyArgs> ColorFrameReady;
        public event EventHandler<DepthFrameReadyArgs> DepthFrameReady;
        public event EventHandler<SkeletonsReadyArgs> SkeletonsReady;
        public event EventHandler<KinectStatus> StatusChanged;

        /// <summary>Raised every time an attempt to start the sensor fails, carrying the
        /// reason. Previously the failure was swallowed by a bare catch, which is why the
        /// games and pages just sat there "doing nothing" with no visible explanation.</summary>
        public event EventHandler<string> StartupFailed;

        /// <summary>Reason the last start attempt failed, or null if the sensor is fine.
        /// UI can show this verbatim to turn a silent no-op into an actionable message.</summary>
        public string LastStartupError { get; private set; }

        /// <summary>How many consecutive start attempts have failed (0 once it runs).</summary>
        public int FailedStartAttempts { get; private set; }

        private readonly object _frameLock = new object();
        private byte[] _colorPixels;
        private short[] _depthPixels;
        private Skeleton[] _skeletons;
        private int _colorWidth, _colorHeight, _depthWidth, _depthHeight;
        private int _uiPumpScheduled;

        private KinectManager()
        {
            KinectSensor.KinectSensors.StatusChanged += (s, e) =>
            {
                StatusChanged?.Invoke(this, e.Status);

                if (e.Status == KinectStatus.Connected && Sensor == null)
                {
                    TryStart();
                }
                else if (e.Sensor == Sensor && e.Status != KinectStatus.Connected)
                {
                    Stop();
                }
            };
        }

        /// <summary>Finds the first connected sensor and starts color+depth+skeleton streams.
        /// Never throws: on failure it records <see cref="LastStartupError"/> and raises
        /// <see cref="StartupFailed"/> so the caller (and the user) can see why instead of
        /// silently ending up with no frames at all.</summary>
        public bool TryStart()
        {
            if (IsRunning)
            {
                LastStartupError = null;
                FailedStartAttempts = 0;
                return true;
            }

            var sensor = KinectSensor.KinectSensors.FirstOrDefault(s => s.Status == KinectStatus.Connected);
            if (sensor == null)
            {
                var attached = KinectSensor.KinectSensors.FirstOrDefault();
                LastStartupError = attached == null
                    ? "No Kinect sensor found. Plug it into a powered USB port (the Xbox 360 sensor needs its own power supply) and check the Kinect for Windows runtime is installed."
                    : $"A Kinect is connected but Windows reports it as '{attached.Status}', so it is not ready to stream yet. Waiting for it to come up.";

                FailedStartAttempts++;
                StartupFailed?.Invoke(this, LastStartupError);
                StatusChanged?.Invoke(this, KinectStatus.Disconnected);
                return false;
            }

            try
            {
                sensor.ColorStream.Enable(ColorImageFormat.RgbResolution640x480Fps30);
                sensor.DepthStream.Enable(DepthImageFormat.Resolution640x480Fps30);

                var smoothing = new TransformSmoothParameters
                {
                    Smoothing = 0.7f,
                    Correction = 0.3f,
                    Prediction = 0.4f,
                    JitterRadius = 1.0f,
                    MaxDeviationRadius = 0.5f
                };
                sensor.SkeletonStream.Enable(smoothing);

                sensor.AllFramesReady += OnAllFramesReady;

                sensor.Start();

                // Near mode is only available on the "Kinect for Windows" sensor variant,
                // not the original Kinect for Xbox 360 sensor. Probe it once so the UI
                // can disable the toggle gracefully instead of throwing at click-time.
                try
                {
                    sensor.DepthStream.Range = DepthRange.Near;
                    sensor.DepthStream.Range = DepthRange.Default;
                    NearModeSupported = true;
                }
                catch (InvalidOperationException)
                {
                    NearModeSupported = false;
                }

                Sensor = sensor;
                LastStartupError = null;
                FailedStartAttempts = 0;
                StatusChanged?.Invoke(this, KinectStatus.Connected);
                return true;
            }
            catch (Exception ex)
            {
                // This used to be a bare catch that hid the failure completely: no streams
                // started, no frames arrived, and every page silently no-opped. Record and
                // report it instead, and leave the manager in a state a later retry can
                // recover from.
                LastStartupError = $"Could not start the Kinect: {ex.GetType().Name} - {ex.Message}";
                FailedStartAttempts++;

                try { sensor.Stop(); } catch { /* ignore */ }
                try { sensor.AllFramesReady -= OnAllFramesReady; } catch { /* ignore */ }

                StartupFailed?.Invoke(this, LastStartupError);
                StatusChanged?.Invoke(this, KinectStatus.NotReady);
                return false;
            }
        }

        /// <summary>Starts the sensor if it is not already running. Cheap to call from any
        /// page activation and from a watchdog timer: a previously failed start is retried,
        /// so a sensor that was unplugged, asleep or busy can recover without an app restart.</summary>
        public void EnsureStarted()
        {
            if (!IsRunning) TryStart();
        }

        public void Stop()
        {
            if (Sensor != null)
            {
                Sensor.AllFramesReady -= OnAllFramesReady;
                try { Sensor.Stop(); } catch { /* ignore */ }
                Sensor = null;
            }
        }

        public void SetElevationAngle(int degrees)
        {
            if (Sensor == null) return;
            degrees = Math.Max(Sensor.MinElevationAngle, Math.Min(Sensor.MaxElevationAngle, degrees));
            try { Sensor.ElevationAngle = degrees; } catch (InvalidOperationException) { /* motor busy, ignore */ }
        }

        public void SetSeatedMode(bool seated)
        {
            if (Sensor == null) return;
            Sensor.SkeletonStream.TrackingMode = seated ? SkeletonTrackingMode.Seated : SkeletonTrackingMode.Default;
        }

        public void SetNearMode(bool near)
        {
            if (Sensor == null || !NearModeSupported) return;
            try { Sensor.DepthStream.Range = near ? DepthRange.Near : DepthRange.Default; }
            catch (InvalidOperationException) { NearModeSupported = false; }
        }

        private void OnAllFramesReady(object sender, AllFramesReadyEventArgs e)
        {
            lock (_frameLock)
            {
                using (var colorFrame = e.OpenColorImageFrame())
                {
                    if (colorFrame != null)
                    {
                        if (_colorPixels == null || _colorPixels.Length != colorFrame.PixelDataLength)
                            _colorPixels = new byte[colorFrame.PixelDataLength];
                        colorFrame.CopyPixelDataTo(_colorPixels);
                        _colorWidth = colorFrame.Width;
                        _colorHeight = colorFrame.Height;
                    }
                }

                using (var depthFrame = e.OpenDepthImageFrame())
                {
                    if (depthFrame != null)
                    {
                        if (_depthPixels == null || _depthPixels.Length != depthFrame.PixelDataLength)
                            _depthPixels = new short[depthFrame.PixelDataLength];
                        depthFrame.CopyPixelDataTo(_depthPixels);
                        _depthWidth = depthFrame.Width;
                        _depthHeight = depthFrame.Height;
                    }
                }

                using (var skeletonFrame = e.OpenSkeletonFrame())
                {
                    if (skeletonFrame != null)
                    {
                        if (_skeletons == null || _skeletons.Length != skeletonFrame.SkeletonArrayLength)
                            _skeletons = new Skeleton[skeletonFrame.SkeletonArrayLength];
                        skeletonFrame.CopySkeletonDataTo(_skeletons);
                    }
                }
            }

            ScheduleUiFramePump();
        }

        /// <summary>Kinect SDK fires on a background thread; all subscribers touch WPF, so
        /// coalesce to one UI-thread pump per frame.</summary>
        private void ScheduleUiFramePump()
        {
            if (Interlocked.Exchange(ref _uiPumpScheduled, 1) == 1) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                Interlocked.Exchange(ref _uiPumpScheduled, 0);
                return;
            }

            dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                Interlocked.Exchange(ref _uiPumpScheduled, 0);

                byte[] colorCopy = null;
                short[] depthCopy = null;
                Skeleton[] skeletonCopy = null;
                int cw, ch, dw, dh;

                lock (_frameLock)
                {
                    if (_colorPixels != null)
                    {
                        colorCopy = (byte[])_colorPixels.Clone();
                        cw = _colorWidth;
                        ch = _colorHeight;
                    }
                    else { cw = ch = 0; }

                    if (_depthPixels != null)
                    {
                        depthCopy = (short[])_depthPixels.Clone();
                        dw = _depthWidth;
                        dh = _depthHeight;
                    }
                    else { dw = dh = 0; }

                    if (_skeletons != null)
                    {
                        skeletonCopy = new Skeleton[_skeletons.Length];
                        Array.Copy(_skeletons, skeletonCopy, _skeletons.Length);
                    }
                }

                if (colorCopy != null && cw > 0 && ch > 0)
                    ColorFrameReady?.Invoke(this, new ColorFrameReadyArgs(colorCopy, cw, ch));
                if (depthCopy != null && dw > 0 && dh > 0)
                    DepthFrameReady?.Invoke(this, new DepthFrameReadyArgs(depthCopy, dw, dh));
                if (skeletonCopy != null)
                    SkeletonsReady?.Invoke(this, new SkeletonsReadyArgs(skeletonCopy));
            }));
        }

        /// <summary>Convenience: first tracked skeleton in the last frame, or null.</summary>
        public static Skeleton PrimarySkeleton(Skeleton[] skeletons)
        {
            return skeletons?.FirstOrDefault(s => s.TrackingState == SkeletonTrackingState.Tracked);
        }
    }
}
