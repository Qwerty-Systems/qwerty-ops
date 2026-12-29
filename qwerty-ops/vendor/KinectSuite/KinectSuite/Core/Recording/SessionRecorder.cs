using System;
using System.IO;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Recording
{
    /// <summary>
    /// Records the live <see cref="SkeletonSnapshot"/> stream (from <see cref="EventBus"/>)
    /// to a newline-delimited JSON file ("JSONL" - one snapshot object per line). This is
    /// the "rosbag, but tiny and dependency-free" of the suite: capture a session once,
    /// then replay it with <see cref="SessionPlayer"/> to test games, integrations, or UI
    /// changes without needing the physical sensor (or a person!) in front of it every time.
    /// </summary>
    public class SessionRecorder : IDisposable
    {
        private StreamWriter _writer;
        public bool IsRecording { get; private set; }
        public string FilePath { get; private set; }
        public int FramesRecorded { get; private set; }

        public static string RecordingsDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite", "Recordings");

        public bool Start(string sessionName)
        {
            if (IsRecording) return false;
            if (!Directory.Exists(RecordingsDirectory)) Directory.CreateDirectory(RecordingsDirectory);

            string safeName = string.IsNullOrWhiteSpace(sessionName) ? "session" : sessionName;
            foreach (char c in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(c, '_');

            FilePath = Path.Combine(RecordingsDirectory, $"{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.jsonl");
            _writer = new StreamWriter(FilePath, append: false) { AutoFlush = true };
            FramesRecorded = 0;
            IsRecording = true;

            EventBus.Instance.SkeletonSnapshotReady += OnSnapshot;
            return true;
        }

        private void OnSnapshot(object sender, SkeletonSnapshot snapshot)
        {
            if (!IsRecording) return;
            _writer.WriteLine(snapshot.ToJson());
            FramesRecorded++;
        }

        public void Stop()
        {
            if (!IsRecording) return;
            IsRecording = false;
            EventBus.Instance.SkeletonSnapshotReady -= OnSnapshot;
            _writer?.Flush();
            _writer?.Dispose();
            _writer = null;
        }

        public static string[] ListRecordings()
        {
            if (!Directory.Exists(RecordingsDirectory)) return Array.Empty<string>();
            return Directory.GetFiles(RecordingsDirectory, "*.jsonl");
        }

        public void Dispose() => Stop();
    }
}
