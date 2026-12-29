using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>A request that is plain enough to run without asking any model at all.</summary>
    public sealed class FastIntent
    {
        public string Tool;
        public Dictionary<string, object> Args = new Dictionary<string, object>();
        /// <summary>Spoken/returned text. <c>{result}</c> is replaced with the tool's output.</summary>
        public string Reply = "Done.";
        public string Rule = "";
    }

    /// <summary>
    /// Decides who handles a request, cheapest way first:
    /// 1) regex shortcuts ("volume up", "open notepad", "go to fitness") that need no model,
    /// 2) keyword scoring across the specialists,
    /// 3) the tiny always-on model, asked to pick one agent name as JSON.
    /// Most voice commands never reach a model at all, which is what keeps a 24/7 assistant
    /// responsive on modest hardware.
    /// </summary>
    public static class AgentRouter
    {
        // spoken name -> Kinect Suite page key (see MainWindow.NavigateToKey)
        private static readonly Dictionary<string, string> Pages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "dashboard", "dashboard" }, { "home", "dashboard" }, { "skeleton", "skeleton" }, { "skeleton viewer", "skeleton" },
            { "gesture lab", "gesturelab" }, { "gestures", "gesturelab" }, { "point cloud", "pointcloud" }, { "recorder", "recorder" },
            { "voice", "voice" }, { "voice control", "voice" }, { "settings", "settings" }, { "integrations", "integrations" },
            { "robotics", "robotics" }, { "robotics hub", "robotics" }, { "tv remote", "tvremote" }, { "tv", "tvremote" },
            { "fitness", "fitness" }, { "fitness tracker", "fitness" }, { "multiplayer", "multiplayer" }, { "achievements", "achievements" },
            { "data explorer", "dataexplorer" }, { "automation", "automation" }, { "agent", "agent" }, { "ai agent", "agent" },
            { "fruit ninja", "fruitninja" }, { "flappy bird", "flappybird" }, { "danger surf", "dangersurf" }, { "balloon pop", "balloonpop" },
            { "space blaster", "spaceblaster" }, { "whack a mole", "whackamole" }, { "whack-a-mole", "whackamole" }, { "simon says", "simonsays" },
        };

        private static readonly Dictionary<string, string> Apps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "notepad", "notepad" }, { "calculator", "calc" }, { "calc", "calc" }, { "paint", "mspaint" },
            { "file explorer", "explorer" }, { "explorer", "explorer" }, { "task manager", "taskmgr" },
            { "command prompt", "cmd" }, { "terminal", "wt" }, { "chrome", "chrome" }, { "edge", "msedge" },
        };

        public static string PageKeyFor(string spoken) =>
            spoken != null && Pages.ContainsKey(spoken.Trim()) ? Pages[spoken.Trim()] : null;

        private static FastIntent Make(string rule, string tool, string reply, params object[] kv) =>
            new FastIntent { Rule = rule, Tool = tool, Reply = reply, Args = MiniJson.Obj(kv) };

        /// <summary>Returns a ready-to-run tool call, or null when the request needs a model.</summary>
        public static FastIntent MatchFast(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string t = Regex.Replace(text.ToLowerInvariant().Trim(), @"[.,!?]+$", "");
            t = Regex.Replace(t, @"^(?:hey |ok |okay )?(?:kin|kinect|computer)[, ]+", "");
            t = Regex.Replace(t, @"^(?:please |can you |could you |would you )+", "");
            t = Regex.Replace(t, @"\s+please$", "").Trim();

            if (Regex.IsMatch(t, @"^(?:turn |set |put )?(?:the )?(?:volume )?up$|^(?:turn (?:it )?up|louder|volume up|raise the volume|increase the volume)$"))
                return Make("volume-up", "windows_media", "Volume up.", "action", "up", "steps", 5);
            if (Regex.IsMatch(t, @"^(?:turn (?:it )?down|quieter|volume down|lower the volume|decrease the volume|softer)$"))
                return Make("volume-down", "windows_media", "Volume down.", "action", "down", "steps", 5);
            if (Regex.IsMatch(t, @"^(?:mute|unmute|toggle mute|mute (?:the )?(?:sound|volume|audio)|silence)$"))
                return Make("mute", "windows_media", "Toggled mute.", "action", "mute");
            if (Regex.IsMatch(t, @"^(?:pause|play|resume|play pause|pause (?:the )?(?:music|video|song)|play (?:the )?(?:music|video)|resume (?:the )?(?:music|video))$"))
                return Make("playpause", "windows_media", "Okay.", "action", "playpause");
            if (Regex.IsMatch(t, @"^(?:next|skip)(?: (?:track|song))?$|^next (?:track|song)$"))
                return Make("next", "windows_media", "Next.", "action", "next");
            if (Regex.IsMatch(t, @"^(?:previous|go back a)(?: (?:track|song))?$|^previous (?:track|song)$"))
                return Make("previous", "windows_media", "Previous.", "action", "previous");
            if (Regex.IsMatch(t, @"^(?:take |grab )?(?:a )?screenshot$|^take a picture of (?:the|my) screen$"))
                return Make("screenshot", "windows_screenshot", "Saved a screenshot: {result}");
            if (Regex.IsMatch(t, @"^(?:what(?:'s| is) the time|what time is it|what(?:'s| is) the date|what day is it|what(?:'s| is) today(?:'s date)?|current time)$"))
                return Make("time", "time_now", "{result}");
            if (Regex.IsMatch(t, @"^(?:how many people (?:are )?(?:in front|here|visible|there)|is anyone (?:there|here|in front)|who(?:'s| is) there)$"))
                return Make("people", "kinect_status", "{result}");

            var nav = Regex.Match(t, @"^(?:go to|open|show|switch to|take me to|navigate to|launch|start|play)(?: the)? (?<name>[a-z \-]+?)(?: page| game| screen| tab)?$");
            if (nav.Success)
            {
                string name = nav.Groups["name"].Value.Trim();
                if (Pages.ContainsKey(name))
                    return Make("navigate", "app_navigate", "Opening " + name + ".", "page", Pages[name]);
                if (Apps.ContainsKey(name) && Regex.IsMatch(t, @"^(?:open|launch|start)"))
                    return Make("open-app", "windows_open_app", "Opening " + name + ".", "target", Apps[name]);
            }

            return null;
        }

        // ------------------------------------------------------------------ specialist choice

        /// <summary>Keyword scoring. Returns the winning profile and how strong the signal was.</summary>
        public static AgentProfile Heuristic(string text, out int score)
        {
            score = 0;
            if (string.IsNullOrWhiteSpace(text)) return AgentProfiles.Chief;
            string t = " " + text.ToLowerInvariant() + " ";

            var candidates = new[] { AgentProfiles.Hands, AgentProfiles.Eyes, AgentProfiles.Ledger, AgentProfiles.Builder };
            var scored = candidates
                .Select(p => new { Profile = p, Score = p.Keywords.Count(k => t.IndexOf(" " + k, StringComparison.Ordinal) >= 0) })
                .OrderByDescending(x => x.Score)
                .ToList();

            var best = scored[0];
            if (best.Score == 0) return AgentProfiles.Chief;

            // Two domains at once ("open chrome and tell me my best score") = coordination work.
            if (scored.Count > 1 && scored[1].Score > 0 && scored[1].Score == best.Score)
            {
                score = best.Score;
                return AgentProfiles.Chief;
            }
            if (Regex.IsMatch(t, @"\b(and then|after that|then)\b") && scored[1].Score > 0)
            {
                score = best.Score;
                return AgentProfiles.Chief;
            }

            score = best.Score;
            return best.Profile;
        }

        public static string RouterPrompt()
        {
            var lines = AgentProfiles.All.Where(p => p != AgentProfiles.Pulse)
                .Select(p => "- " + p.Name + ": " + p.Description);
            return "Pick the single best agent for the user's request.\n" +
                   "Reply with ONLY this JSON: {\"agent\":\"<name>\"}\n" +
                   "Agents:\n" + string.Join("\n", lines) + "\n" +
                   "If unsure, or the request is a general question, answer chief.";
        }

        /// <summary>Heuristic first; only when it has no strong opinion is the tiny Fast model asked.</summary>
        public static async Task<AgentProfile> RouteAsync(string text, CancellationToken ct)
        {
            int score;
            var guess = Heuristic(text, out score);
            if (score >= 2 || guess != AgentProfiles.Chief) return guess;

            if (!AppConfig.GetBool(AppConfig.Keys.AiUseRouterModel, true)) return guess;
            if (!ModelRoles.HasExplicit(AiRole.Fast)) return guess;           // no dedicated tiny model: don't spend the big one on routing

            var client = ModelRoles.Client(AiRole.Fast);
            if (!client.IsConfigured) return guess;

            try
            {
                var messages = new List<ChatMessage> { ChatMessage.System(RouterPrompt()), ChatMessage.User(text) };
                var result = await client.CompleteAsync(messages,
                    new ChatOptions { JsonMode = true, MaxTokens = 24, Temperature = 0, Think = false, Timeout = TimeSpan.FromSeconds(25) }, ct).ConfigureAwait(false);

                var obj = MiniJson.AsObject(MiniJson.Parse(MiniJson.ExtractJson(result.Content) ?? "{}"));
                var chosen = AgentProfiles.ByName(MiniJson.AsString(MiniJson.Get(obj, "agent")));
                if (chosen != null && chosen != AgentProfiles.Pulse) return chosen;
            }
            catch (OperationCanceledException) { throw; }
            catch { /* the router is an optimisation; never fail a request because of it */ }

            return guess;
        }
    }
}
