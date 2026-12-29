using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using KinectSuite.Core;

namespace KinectSuite.Fitness
{
    /// <summary>
    /// Persists completed workout sessions to a plain CSV file under the user's AppData
    /// folder. Deliberately hand-rolled (no JSON library dependency) so the project has
    /// zero extra NuGet packages beyond the Kinect SDK reference itself.
    /// </summary>
    public static class WorkoutHistory
    {
        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite", "workout_history.csv");

        public static void Save(WorkoutRecord record)
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            bool writeHeader = !File.Exists(FilePath);
            using (var writer = new StreamWriter(FilePath, append: true))
            {
                if (writeHeader) writer.WriteLine("StartedAt,Exercise,Reps,DurationSeconds,Calories");
                writer.WriteLine(string.Join(",",
                    record.StartedAt.ToString("o", CultureInfo.InvariantCulture),
                    Escape(record.ExerciseName),
                    record.Reps,
                    record.Duration.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture),
                    record.EstimatedCalories.ToString("F1", CultureInfo.InvariantCulture)));
            }
        }

        public static List<WorkoutRecord> LoadAll()
        {
            var result = new List<WorkoutRecord>();
            if (!File.Exists(FilePath)) return result;

            var lines = File.ReadAllLines(FilePath);
            for (int i = 1; i < lines.Length; i++) // skip header
            {
                var parts = SplitCsv(lines[i]);
                if (parts.Length < 5) continue;
                try
                {
                    result.Add(new WorkoutRecord
                    {
                        StartedAt = DateTime.Parse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                        ExerciseName = Unescape(parts[1]),
                        Reps = int.Parse(parts[2], CultureInfo.InvariantCulture),
                        Duration = TimeSpan.FromSeconds(double.Parse(parts[3], CultureInfo.InvariantCulture)),
                        EstimatedCalories = double.Parse(parts[4], CultureInfo.InvariantCulture),
                    });
                }
                catch { /* skip malformed row */ }
            }
            result.Reverse(); // most recent first
            return result;
        }

        private static string Escape(string s) => s.Replace(",", ";");
        private static string Unescape(string s) => s.Replace(";", ",");
        private static string[] SplitCsv(string line) => line.Split(',');
    }
}
