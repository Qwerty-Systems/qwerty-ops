using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;
using Microsoft.Kinect;

namespace KinectSuite.Core.Recording
{
    /// <summary>
    /// Replays a <see cref="SessionRecorder"/> recording, re-timed to match the original
    /// capture's frame spacing. Each replayed frame is pushed into <see cref="EventBus"/>
    /// via <see cref="EventBus.InjectSnapshot"/> so every downstream integration (ROS,
    /// RabbitMQ, MQTT, local API) sees identical data to a live session - genuinely useful
    /// for testing "does my robot/home-automation flow handle a jump gesture correctly"
    /// without needing to physically jump in front of the sensor fifty times.
    /// </summary>
    public class SessionPlayer
    {
        private static readonly Regex JointRegex = new Regex(
            "\"(?<name>[A-Za-z]+)\":\\{\"x\":(?<x>-?[0-9.eE+-]+),\"y\":(?<y>-?[0-9.eE+-]+),\"z\":(?<z>-?[0-9.eE+-]+)\\}",
            RegexOptions.Compiled);

        public bool IsPlaying { get; private set; }
        public int TotalFrames { get; private set; }
        public int CurrentFrame { get; private set; }

        public event EventHandler<SkeletonSnapshot> FrameReady;
        public event EventHandler PlaybackFinished;

        private CancellationTokenSource _cts;

        public static SkeletonSnapshot ParseLine(string line)
        {
            var snap = new SkeletonSnapshot();

            var tsMatch = Regex.Match(line, "\"timestamp\":\"([^\"]+)\"");
            if (tsMatch.Success && DateTime.TryParse(tsMatch.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedTs))
                snap.Timestamp = parsedTs;

            var idMatch = Regex.Match(line, "\"trackingId\":(-?\\d+)");
            if (idMatch.Success) snap.TrackingId = int.Parse(idMatch.Groups[1].Value, CultureInfo.InvariantCulture);

            foreach (Match m in JointRegex.Matches(line))
            {
                if (Enum.TryParse<JointType>(m.Groups["name"].Value, out var jointType))
                {
                    snap.Joints[jointType] = new SkeletonPoint
                    {
                        X = float.Parse(m.Groups["x"].Value, CultureInfo.InvariantCulture),
                        Y = float.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture),
                        Z = float.Parse(m.Groups["z"].Value, CultureInfo.InvariantCulture),
                    };
                }
            }
            return snap;
        }

        public async void Play(string filePath, bool loop = false)
        {
            if (IsPlaying) Stop();
            if (!File.Exists(filePath)) return;

            var lines = File.ReadAllLines(filePath);
            TotalFrames = lines.Length;
            if (TotalFrames == 0) return;

            _cts = new CancellationTokenSource();
            IsPlaying = true;

            try
            {
                do
                {
                    DateTime? previousTimestamp = null;
                    CurrentFrame = 0;

                    foreach (var line in lines)
                    {
                        if (_cts.IsCancellationRequested) break;

                        var snapshot = ParseLine(line);
                        CurrentFrame++;

                        if (previousTimestamp.HasValue)
                        {
                            var delta = snapshot.Timestamp - previousTimestamp.Value;
                            // Guard against clock weirdness / manually-edited files.
                            int delayMs = (int)Math.Max(0, Math.Min(1000, delta.TotalMilliseconds));
                            if (delayMs > 0) await Task.Delay(delayMs, _cts.Token).ContinueWith(t => { });
                        }
                        previousTimestamp = snapshot.Timestamp;

                        FrameReady?.Invoke(this, snapshot);
                        EventBus.Instance.InjectSnapshot(snapshot);
                    }
                } while (loop && !_cts.IsCancellationRequested);
            }
            catch (TaskCanceledException) { /* Stop() was called */ }
            finally
            {
                IsPlaying = false;
                PlaybackFinished?.Invoke(this, EventArgs.Empty);
            }
        }

        public void Stop()
        {
            _cts?.Cancel();
            IsPlaying = false;
        }
    }
}
