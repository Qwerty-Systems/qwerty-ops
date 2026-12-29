using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// Finds a wake word at the start of a transcript. Whisper hears "kinect" as "connect", "Kinnect",
    /// "can ect"..., so matching is fuzzy: an edit-distance tolerance plus a small alias table.
    /// "hey kinect, volume up" -> command "volume up"; "kinect" alone -> a bare wake (the loop then
    /// listens for the next utterance as the command).
    /// </summary>
    public static class WakeWord
    {
        private static readonly string[] Fillers = { "hey", "ok", "okay", "hi", "hello", "yo" };

        private static readonly Dictionary<string, string[]> Aliases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "kinect", new[] { "connect", "kinnect", "kinect's", "kenect", "kinex", "kynect", "conect" } },
            { "computer", new[] { "computa" } },
        };

        public static int Distance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        private static bool Similar(string word, string wake)
        {
            if (word == wake) return true;
            string[] alias;
            if (Aliases.TryGetValue(wake, out alias) && alias.Contains(word)) return true;
            int tolerance = wake.Length >= 6 ? 2 : (wake.Length >= 4 ? 1 : 0);
            return tolerance > 0 && Distance(word, wake) <= tolerance;
        }

        /// <summary>True when the transcript starts with the wake word (optionally after "hey"/"ok").
        /// <paramref name="command"/> is whatever followed it (maybe empty).</summary>
        public static bool TryStrip(string transcript, string wake, out string command)
        {
            command = transcript ?? "";
            wake = (wake ?? "").Trim().ToLowerInvariant();
            if (wake.Length == 0) return true;                            // no wake word configured: everything is a command

            var words = Regex.Matches((transcript ?? "").ToLowerInvariant(), @"[a-z0-9']+").Cast<Match>().ToList();
            int i = 0;
            if (words.Count > 0 && Fillers.Contains(words[0].Value)) i++;
            if (i >= words.Count) return false;

            // "kin ect" can arrive as two words: try joining the next one.
            bool hit = Similar(words[i].Value, wake);
            int used = 1;
            if (!hit && i + 1 < words.Count && Similar(words[i].Value + words[i + 1].Value, wake)) { hit = true; used = 2; }
            if (!hit) return false;

            int endIndex = words[i + used - 1].Index + words[i + used - 1].Length;
            command = (transcript ?? "").Substring(endIndex).Trim(' ', ',', '.', '!', '?', ':', ';', '-');
            return true;
        }
    }
}
