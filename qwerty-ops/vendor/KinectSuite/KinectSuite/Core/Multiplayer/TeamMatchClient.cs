using System;
using System.Net;
using System.Threading.Tasks;

namespace KinectSuite.Core.Multiplayer
{
    /// <summary>
    /// "2v2" with a single Kinect v1 sensor isn't physically possible - the sensor can
    /// only fully track two skeletons at once. Instead, Team mode pairs two separate
    /// KinectSuite instances (two PCs, each with its own sensor, each already running
    /// its own local 1v1 match) over the network: each PC plays its own 1v1 duel, its
    /// <see cref="Networking.ApiServer"/> publishes the result at
    /// GET /api/match/latest, and this client on the *other* team's PC polls that URL to
    /// pull in the opposing team's score and combine it into a Team A vs Team B result.
    ///
    /// This only requires the target instance's local API server (Integrations page) to
    /// be running and reachable on the LAN - no extra server, no NuGet dependency, same
    /// "plain JSON over HTTP" philosophy as the rest of Core/Networking.
    /// </summary>
    public class TeamMatchClient
    {
        /// <summary>e.g. "http://192.168.1.42:8787" - the peer PC's local API server,
        /// same value you'd put in a browser to hit their /api/status endpoint.</summary>
        public string PeerBaseUrl { get; set; }

        public bool HasPeer => !string.IsNullOrWhiteSpace(PeerBaseUrl);

        /// <summary>Fetches the peer's most recent match result. Returns null if the peer
        /// is unreachable, hasn't finished a match yet (204), or the field is unset -
        /// callers should treat that as "not available yet" rather than an error, since
        /// this is polled repeatedly while waiting for the other team to finish.</summary>
        public async Task<MatchResult> FetchPeerResultAsync()
        {
            if (!HasPeer) return null;

            string url = PeerBaseUrl.TrimEnd('/') + "/api/match/latest";
            try
            {
                using (var client = new WebClient())
                {
                    client.Headers[HttpRequestHeader.Accept] = "application/json";
                    string json = await client.DownloadStringTaskAsync(new Uri(url));
                    return ParseMatchResult(json);
                }
            }
            catch (WebException)
            {
                return null; // peer offline, wrong IP, not started yet, etc. - not fatal
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Minimal hand-rolled parser matching <see cref="MatchResult.ToJson"/>'s
        /// output - deliberately not a general JSON parser, just enough to read back the
        /// handful of fields this suite ever writes for a match result.</summary>
        internal static MatchResult ParseMatchResult(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                return new MatchResult
                {
                    GameName = ExtractString(json, "gameName"),
                    Mode = Enum.TryParse<MatchMode>(ExtractString(json, "mode"), out var m) ? m : MatchMode.OneVOne,
                    P1Score = ExtractInt(json, "p1Score"),
                    P2Score = ExtractInt(json, "p2Score"),
                    CompletedAt = DateTime.TryParse(ExtractString(json, "completedAt"), out var dt) ? dt : DateTime.Now,
                };
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractString(string json, string field)
        {
            string needle = $"\"{field}\":\"";
            int start = json.IndexOf(needle, StringComparison.Ordinal);
            if (start < 0) return "";
            start += needle.Length;
            int end = json.IndexOf('"', start);
            return end < 0 ? "" : json.Substring(start, end - start);
        }

        private static int ExtractInt(string json, string field)
        {
            string needle = $"\"{field}\":";
            int start = json.IndexOf(needle, StringComparison.Ordinal);
            if (start < 0) return 0;
            start += needle.Length;
            int end = start;
            while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-')) end++;
            return int.TryParse(json.Substring(start, end - start), out var v) ? v : 0;
        }
    }
}
