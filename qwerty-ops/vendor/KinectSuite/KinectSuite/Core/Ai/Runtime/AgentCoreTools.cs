using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>Turns "in 10 minutes", "every 2 hours", "daily at 08:00", "tomorrow at 9:30" into a job.</summary>
    public static class ScheduleParser
    {
        public static bool TryParse(string when, DateTime now, out AgentJob job, out string error)
        {
            job = new AgentJob { Enabled = true };
            error = null;
            string w = (when ?? "").Trim().ToLowerInvariant();
            if (w.Length == 0) { error = "'when' is required, e.g. 'in 10 minutes', 'every 2 hours', 'daily at 08:00'."; return false; }

            var m = Regex.Match(w, @"^in\s+(\d+)\s*(second|sec|s|minute|min|m|hour|hr|h|day|d)s?$");
            if (m.Success)
            {
                double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                job.Kind = JobKind.Once;
                job.RunAt = now + Span(n, m.Groups[2].Value);
                return true;
            }

            m = Regex.Match(w, @"^every\s+(\d+)\s*(minute|min|m|hour|hr|h)s?$");
            if (m.Success)
            {
                double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                job.Kind = JobKind.Interval;
                job.IntervalMinutes = Math.Max(1, (int)Span(n, m.Groups[2].Value).TotalMinutes);
                return true;
            }

            m = Regex.Match(w, @"^(?:daily|every day|each day)?\s*(?:at\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)?$");
            if (m.Success && (w.StartsWith("daily") || w.StartsWith("every day") || w.StartsWith("each day")))
            {
                int h, min;
                if (!Clock(m, out h, out min)) { error = "That is not a valid time."; return false; }
                job.Kind = JobKind.Daily;
                job.TimeOfDay = h.ToString("00") + ":" + min.ToString("00");
                return true;
            }

            m = Regex.Match(w, @"^(today|tomorrow|at)?\s*(?:at\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)?$");
            if (m.Success)
            {
                var shifted = Regex.Match(w, @"(\d{1,2})(?::(\d{2}))?\s*(am|pm)?$");
                int h, min;
                if (!Clock(shifted, out h, out min)) { error = "That is not a valid time."; return false; }
                var at = now.Date.AddHours(h).AddMinutes(min);
                if (w.StartsWith("tomorrow") || at <= now) at = at.AddDays(w.StartsWith("today") ? 0 : 1);
                job.Kind = JobKind.Once;
                job.RunAt = at;
                return true;
            }

            error = "Could not understand '" + when + "'. Use 'in 10 minutes', 'every 2 hours', 'daily at 08:00' or 'tomorrow at 9:30'.";
            return false;
        }

        private static TimeSpan Span(double n, string unit)
        {
            if (unit.StartsWith("s")) return TimeSpan.FromSeconds(n);
            if (unit.StartsWith("h")) return TimeSpan.FromHours(n);
            if (unit.StartsWith("d")) return TimeSpan.FromDays(n);
            return TimeSpan.FromMinutes(n);
        }

        private static bool Clock(Match m, out int hour, out int minute)
        {
            // groups: hour, minute?, am/pm? - located by pattern, so find them by position from the end
            hour = 0; minute = 0;
            string hs = null, ms = null, ap = null;
            for (int i = 1; i < m.Groups.Count; i++)
            {
                string v = m.Groups[i].Value;
                if (string.IsNullOrEmpty(v)) continue;
                if (v == "am" || v == "pm") ap = v;
                else if (hs == null && v.Length <= 2) hs = v;
                else if (ms == null && v.Length == 2) ms = v;
            }
            if (hs == null || !int.TryParse(hs, out hour)) return false;
            if (ms != null) int.TryParse(ms, out minute);
            if (ap == "pm" && hour < 12) hour += 12;
            if (ap == "am" && hour == 12) hour = 0;
            return hour >= 0 && hour < 24 && minute >= 0 && minute < 60;
        }
    }

    /// <summary>A tiny arithmetic evaluator, so a 1B model never has to do sums in its head.</summary>
    public static class Calculator
    {
        public static double Evaluate(string expression)
        {
            var p = new Parser((expression ?? "").Replace("×", "*").Replace("÷", "/").Replace(",", ""));
            double v = p.ParseExpression();
            p.ExpectEnd();
            return v;
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;
            public Parser(string s) { _s = s; }

            private void Skip() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }
            private bool Eat(char c) { Skip(); if (_i < _s.Length && _s[_i] == c) { _i++; return true; } return false; }

            public void ExpectEnd() { Skip(); if (_i < _s.Length) throw new FormatException("unexpected '" + _s[_i] + "'"); }

            public double ParseExpression()
            {
                double v = ParseTerm();
                while (true)
                {
                    if (Eat('+')) v += ParseTerm();
                    else if (Eat('-')) v -= ParseTerm();
                    else return v;
                }
            }

            private double ParseTerm()
            {
                double v = ParsePower();
                while (true)
                {
                    if (Eat('*')) v *= ParsePower();
                    else if (Eat('/')) { double d = ParsePower(); if (d == 0) throw new DivideByZeroException("division by zero"); v /= d; }
                    else if (Eat('%')) { double d = ParsePower(); if (d == 0) throw new DivideByZeroException("division by zero"); v %= d; }
                    else return v;
                }
            }

            private double ParsePower()
            {
                double b = ParseUnary();
                if (Eat('^')) return Math.Pow(b, ParsePower());
                return b;
            }

            private double ParseUnary()
            {
                if (Eat('-')) return -ParseUnary();
                if (Eat('+')) return ParseUnary();
                return ParsePrimary();
            }

            private double ParsePrimary()
            {
                Skip();
                if (Eat('('))
                {
                    double v = ParseExpression();
                    if (!Eat(')')) throw new FormatException("missing )");
                    return v;
                }

                if (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.'))
                {
                    int start = _i;
                    while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
                    return double.Parse(_s.Substring(start, _i - start), CultureInfo.InvariantCulture);
                }

                if (_i < _s.Length && char.IsLetter(_s[_i]))
                {
                    int start = _i;
                    while (_i < _s.Length && char.IsLetter(_s[_i])) _i++;
                    string name = _s.Substring(start, _i - start).ToLowerInvariant();
                    if (name == "pi") return Math.PI;
                    if (name == "e") return Math.E;

                    if (!Eat('(')) throw new FormatException("unknown name '" + name + "'");
                    double arg = ParseExpression();
                    if (!Eat(')')) throw new FormatException("missing )");
                    switch (name)
                    {
                        case "sqrt": return Math.Sqrt(arg);
                        case "abs": return Math.Abs(arg);
                        case "round": return Math.Round(arg);
                        case "floor": return Math.Floor(arg);
                        case "ceil": return Math.Ceiling(arg);
                        case "sin": return Math.Sin(arg);
                        case "cos": return Math.Cos(arg);
                        case "tan": return Math.Tan(arg);
                        case "ln": return Math.Log(arg);
                        case "log": return Math.Log10(arg);
                        default: throw new FormatException("unknown function '" + name + "'");
                    }
                }

                throw new FormatException(_i >= _s.Length ? "unexpected end" : "unexpected '" + _s[_i] + "'");
            }
        }
    }

    /// <summary>
    /// The tools that do not depend on Windows, Chrome or the Kinect SDK: memory, scheduling, a
    /// calculator, sandboxed files, a guarded web fetch, and everything that touches the sensor
    /// through <see cref="IAgentHost"/>. Platform tools (windows_*, chrome_*, SQL, TV...) live in
    /// <c>AiToolRegistry</c>.
    /// </summary>
    public static class AgentCoreTools
    {
        private static readonly HttpClient Web = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        /// <summary>Set by <see cref="AgentService"/>: run another agent and return its answer.</summary>
        public static Func<string, string, string> DelegateHook;

        /// <summary>Set by <see cref="AgentService"/>: ask the whole agent a free-form question (MCP).</summary>
        public static Func<string, string> AskHook;

        /// <summary>Lets the platform add its own facts (Chrome reachable, ...) to <c>app_status</c>.</summary>
        public static Func<Dictionary<string, object>> StatusExtras;

        public static List<AiTool> Build()
        {
            return new List<AiTool>
            {
                // ---- memory ----------------------------------------------------------------------------
                new AiTool
                {
                    Name = "memory_remember", Group = "memory", Risk = ToolRisk.Act,
                    Description = "Saves a lasting fact or preference about the user to long-term memory.",
                    Params = { ToolParam.Str("text", "The fact, as a short self-contained sentence.", true) },
                    Handler = a => "saved [" + AgentMemory.Instance.Remember(ToolArgs.Require(a, "text")).Id + "]",
                },
                new AiTool
                {
                    Name = "memory_recall", Group = "memory", Risk = ToolRisk.Read,
                    Description = "Searches long-term memory for facts about the user.",
                    Params = { ToolParam.Str("query", "What to look for.", true) },
                    Handler = a =>
                    {
                        var hits = AgentMemory.Instance.RecallAsync(ToolArgs.Require(a, "query"), 5).GetAwaiter().GetResult();
                        return hits.Count == 0 ? "nothing found" : string.Join("\n", hits.Select(h => "[" + h.Id + "] " + h.Text));
                    },
                },
                new AiTool
                {
                    Name = "memory_forget", Group = "memory", Risk = ToolRisk.Act,
                    Description = "Deletes remembered facts, by id (from memory_recall) or by matching text.",
                    Params = { ToolParam.Str("what", "A memory id or some of its text.", true) },
                    Handler = a => AgentMemory.Instance.Forget(ToolArgs.Require(a, "what")) + " memory item(s) forgotten",
                },
                new AiTool
                {
                    Name = "log_today", Group = "util", Risk = ToolRisk.Read, Untrusted = true,
                    Description = "Today's conversation diary (what the user asked and what happened).",
                    Handler = a => { string log = AgentMemory.Instance.ReadLog(DateTime.Now); return string.IsNullOrWhiteSpace(log) ? "(nothing logged today)" : log; },
                },

                // ---- utility -------------------------------------------------------------------------------
                new AiTool
                {
                    Name = "time_now", Group = "util", Risk = ToolRisk.Read,
                    Description = "The current local date and time.",
                    Handler = a => DateTime.Now.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture) + " (" + TimeZoneInfo.Local.DisplayName + ")",
                },
                new AiTool
                {
                    Name = "calculator", Group = "util", Risk = ToolRisk.Read,
                    Description = "Evaluates arithmetic exactly: + - * / % ^ ( ), sqrt abs round floor ceil sin cos tan ln log, pi, e.",
                    Params = { ToolParam.Str("expression", "e.g. (12.5*8)+sqrt(81)", true) },
                    Handler = a =>
                    {
                        try { return Calculator.Evaluate(ToolArgs.Require(a, "expression")).ToString("G12", CultureInfo.InvariantCulture); }
                        catch (Exception ex) { return "error: " + ex.Message; }
                    },
                },

                // ---- scheduling (the heartbeat) ---------------------------------------------------------
                new AiTool
                {
                    Name = "schedule_add", Group = "schedule", Risk = ToolRisk.Act,
                    Description = "Schedules a reminder or recurring task. The prompt is what the agent will be asked when it fires.",
                    Params =
                    {
                        ToolParam.Str("when", "'in 10 minutes', 'every 2 hours', 'daily at 08:00', 'tomorrow at 9:30'", true),
                        ToolParam.Str("prompt", "What to do or say when it fires, e.g. 'Tell the user to stretch.'", true),
                        ToolParam.Str("name", "Short label."),
                    },
                    Handler = a =>
                    {
                        AgentJob job; string error;
                        if (!ScheduleParser.TryParse(ToolArgs.Str(a, "when"), DateTime.Now, out job, out error)) return "error: " + error;
                        job.Prompt = ToolArgs.Require(a, "prompt");
                        job.Name = ToolArgs.Str(a, "name") ?? LlmClient.Clip(job.Prompt, 40);
                        job.Agent = "chief";
                        AgentScheduler.Instance.Add(job);
                        return "scheduled '" + job.Name + "' " + job.Describe() + " (id " + job.Id + "). The scheduler must be running for it to fire.";
                    },
                },
                new AiTool
                {
                    Name = "schedule_list", Group = "schedule", Risk = ToolRisk.Read,
                    Description = "Lists scheduled jobs and reminders.",
                    Handler = a =>
                    {
                        var jobs = AgentScheduler.Instance.Jobs;
                        return jobs.Count == 0 ? "no jobs" : string.Join("\n", jobs.Select(j => j.Id + ": " + j));
                    },
                },
                new AiTool
                {
                    Name = "schedule_remove", Group = "schedule", Risk = ToolRisk.Act,
                    Description = "Removes a scheduled job by id or name.",
                    Params = { ToolParam.Str("job", "Job id or name.", true) },
                    Handler = a => AgentScheduler.Instance.Remove(ToolArgs.Require(a, "job")) ? "removed" : "no such job",
                },

                // ---- team work ---------------------------------------------------------------------------------
                new AiTool
                {
                    Name = "agent_delegate", Group = "agent", Risk = ToolRisk.Read,
                    Description = "Hands a task to a specialist agent and returns its answer. Agents: hands (PC/browser/TV), eyes (camera/Kinect/screen), ledger (scores/fitness/SQL), builder (code/files).",
                    Params =
                    {
                        ToolParam.Str("agent", "Which specialist.", true, "hands", "eyes", "ledger", "builder"),
                        ToolParam.Str("task", "A complete, self-contained instruction for them.", true),
                    },
                    Handler = a =>
                    {
                        if (DelegateHook == null) return "error: delegation is not available";
                        return DelegateHook(ToolArgs.Require(a, "agent"), ToolArgs.Require(a, "task"));
                    },
                },
                new AiTool
                {
                    Name = "agent_ask", Group = "mcp", Risk = ToolRisk.Act,
                    Description = "Asks Kinect Suite's local AI agent team to do something in plain English and returns the result.",
                    Params = { ToolParam.Str("task", "What you want done.", true) },
                    Handler = a => AskHook == null ? "error: the agent is not available" : AskHook(ToolArgs.Require(a, "task")),
                },

                // ---- web + files (sandboxed) ---------------------------------------------------------------
                new AiTool
                {
                    Name = "http_get", Group = "web", Risk = ToolRisk.Sensitive, Untrusted = true,
                    Description = "Fetches a web page or JSON API as text. Only hosts on the allow-list (AiWebAllowlist) are reachable.",
                    Params = { ToolParam.Str("url", "http(s) URL.", true) },
                    Handler = a => HttpGet(ToolArgs.Require(a, "url")),
                },
                new AiTool
                {
                    Name = "file_list", Group = "files", Risk = ToolRisk.Read,
                    Description = "Lists files in the agent's sandbox workspace folder.",
                    Params = { ToolParam.Str("folder", "Sub-folder (optional).") },
                    Handler = a =>
                    {
                        string dir = ResolveInWorkspace(ToolArgs.Str(a, "folder") ?? "");
                        if (!Directory.Exists(dir)) return "(empty)";
                        var names = Directory.GetFileSystemEntries(dir).Select(p => (Directory.Exists(p) ? "[dir] " : "") + Path.GetFileName(p)).Take(100).ToList();
                        return names.Count == 0 ? "(empty)" : string.Join("\n", names);
                    },
                },
                new AiTool
                {
                    Name = "file_read", Group = "files", Risk = ToolRisk.Read, Untrusted = true,
                    Description = "Reads a text file from the sandbox workspace.",
                    Params = { ToolParam.Str("path", "File path relative to the workspace.", true) },
                    Handler = a =>
                    {
                        string path = ResolveInWorkspace(ToolArgs.Require(a, "path"));
                        if (!File.Exists(path)) return "error: no such file";
                        string text = File.ReadAllText(path);
                        return text.Length <= 6000 ? text : text.Substring(0, 6000) + "\n...(truncated)";
                    },
                },
                new AiTool
                {
                    Name = "file_write", Group = "files", Risk = ToolRisk.Sensitive,
                    Description = "Writes (or appends to) a text file in the sandbox workspace. Cannot create executables.",
                    Params =
                    {
                        ToolParam.Str("path", "File path relative to the workspace, e.g. notes/todo.md", true),
                        ToolParam.Str("content", "Text to write.", true),
                        ToolParam.Bool("append", "Append instead of overwrite."),
                    },
                    Handler = a =>
                    {
                        string path = ResolveInWorkspace(ToolArgs.Require(a, "path"));
                        string ext = Path.GetExtension(path).ToLowerInvariant();
                        if (new[] { ".exe", ".dll", ".lnk", ".msi", ".scr", ".com", ".vbs", ".vbe", ".jar", ".bat", ".cmd", ".reg", ".hta", ".wsf", ".wsh", ".js", ".jse" }.Contains(ext)) return "error: that file type is not allowed";
                        string content = ToolArgs.Str(a, "content") ?? "";
                        if (content.Length > 20000) return "error: content too large (limit 20000 characters)";
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        if (ToolArgs.Bool(a, "append")) File.AppendAllText(path, content); else File.WriteAllText(path, content);
                        return "wrote " + content.Length + " characters to " + path.Substring(AgentPaths.Workspace.Length).TrimStart('\\', '/');
                    },
                },

                // ---- Kinect through the host ----------------------------------------------------------------
                new AiTool
                {
                    Name = "kinect_status", Group = "kinect", Risk = ToolRisk.Read,
                    Description = "Is the sensor running and how many people are being tracked right now.",
                    Handler = a => MiniJson.Serialize(MiniJson.Obj("sensorRunning", AgentHost.Current.SensorRunning, "trackedPeople", AgentHost.Current.TrackedPeople)),
                },
                new AiTool
                {
                    Name = "kinect_skeleton", Group = "kinect", Risk = ToolRisk.Read,
                    Description = "The latest tracked body: joint positions and posture, or a note that nobody is in view.",
                    Handler = a => AgentHost.Current.SkeletonSummaryJson() ?? "nobody is being tracked",
                },
                new AiTool
                {
                    Name = "kinect_gestures", Group = "kinect", Risk = ToolRisk.Read,
                    Description = "The most recent recognised gestures (wave, jump, swipe...) with timestamps.",
                    Handler = a => AgentHost.Current.RecentGesturesJson(),
                },
                new AiTool
                {
                    Name = "kinect_tilt", Group = "kinect", Risk = ToolRisk.Act,
                    Description = "Tilts the Kinect's motor to an angle between -27 and 27 degrees.",
                    Params = { ToolParam.Int("degrees", "Angle in degrees.", true) },
                    Handler = a => { int d = Math.Max(-27, Math.Min(27, ToolArgs.Int(a, "degrees"))); AgentHost.Current.SetTilt(d); return "tilted to " + d; },
                },
                new AiTool
                {
                    Name = "kinect_describe_scene", Group = "vision", Risk = ToolRisk.Read,
                    Description = "Looks through the Kinect's colour camera with the local vision model and answers a question about the scene.",
                    Params = { ToolParam.Str("question", "What to look for (optional). Default: describe the scene.") },
                    Handler = a =>
                    {
                        byte[] jpeg = AgentHost.Current.CaptureColorJpeg(640, 72);
                        if (jpeg == null) return "error: no camera frame available (is the Kinect running?)";
                        return DescribeImage(jpeg, "image/jpeg", ToolArgs.Str(a, "question"));
                    },
                },

                // ---- the app itself ------------------------------------------------------------------------------
                new AiTool
                {
                    Name = "app_navigate", Group = "app", Risk = ToolRisk.Act,
                    Description = "Switches Kinect Suite to one of its pages.",
                    Params = { ToolParam.Str("page", "dashboard | skeleton | gesturelab | pointcloud | recorder | voice | settings | integrations | agent | robotics | tvremote | fitness | multiplayer | achievements | dataexplorer | automation | fruitninja | flappybird | dangersurf | balloonpop | spaceblaster | whackamole | simonsays", true) },
                    Handler = a =>
                    {
                        string key = ToolArgs.Require(a, "page").ToLowerInvariant().Replace(" ", "");
                        key = AgentRouter.PageKeyFor(ToolArgs.Str(a, "page")) ?? key;
                        AgentHost.Current.Navigate(key);
                        return "switched to " + key;
                    },
                },
                new AiTool
                {
                    Name = "speak", Group = "app", Risk = ToolRisk.Act,
                    Description = "Says something out loud through the PC speakers.",
                    Params = { ToolParam.Str("text", "What to say.", true) },
                    Handler = a => { AgentHost.Current.Speak(ToolArgs.Require(a, "text")); return "speaking"; },
                },
                new AiTool
                {
                    Name = "app_status", Group = "status", Risk = ToolRisk.Read,
                    Description = "Kinect Suite's own state: sensor, AI models per role, and other services.",
                    Handler = a =>
                    {
                        var roles = new Dictionary<string, object>();
                        foreach (var role in ModelRoles.AllRoles)
                        {
                            var c = ModelRoles.Client(role);
                            roles[role.ToString().ToLowerInvariant()] = c.IsConfigured ? c.Model : "none";
                        }

                        var status = MiniJson.Obj(
                            "sensorRunning", AgentHost.Current.SensorRunning, "trackedPeople", AgentHost.Current.TrackedPeople,
                            "models", roles, "memoryItems", AgentMemory.Instance.Count,
                            "autonomy", ApprovalBroker.CurrentAutonomy.ToString(), "controlToolsEnabled", ToolHub.ControlToolsEnabled);

                        try
                        {
                            bool up = new OllamaAdmin(LlmClient.FromConfig().BaseUrl).IsReachableAsync().GetAwaiter().GetResult();
                            status["ollamaReachable"] = up;
                        }
                        catch { status["ollamaReachable"] = false; }

                        var extras = StatusExtras != null ? StatusExtras() : null;
                        if (extras != null) foreach (var kv in extras) status[kv.Key] = kv.Value;
                        return MiniJson.Serialize(status);
                    },
                },
            };
        }

        // ------------------------------------------------------------------ vision

        /// <summary>Asks the Vision role about an image. Used by the camera and the screen tools.</summary>
        public static string DescribeImage(byte[] imageBytes, string mime, string question)
        {
            var client = ModelRoles.Client(AiRole.Vision);
            if (!client.IsConfigured)
                return "error: no vision model is configured. Install one (moondream or qwen3.5) on the Agent page and assign it to the Vision role.";

            string prompt = string.IsNullOrWhiteSpace(question)
                ? "Describe what you see in one or two short sentences. Mention any people and what they are doing."
                : question.Trim() + " Answer in one or two short sentences.";

            var message = ChatMessage.UserWithImage(prompt, Convert.ToBase64String(imageBytes), mime);
            var result = client.CompleteAsync(new List<ChatMessage> { message },
                new ChatOptions { MaxTokens = 220, Think = false, Temperature = 0.1, Timeout = TimeSpan.FromSeconds(180) }).GetAwaiter().GetResult();
            return string.IsNullOrWhiteSpace(result.Content) ? "the vision model returned nothing" : result.Content.Trim();
        }

        // ------------------------------------------------------------------ sandbox + web guards

        /// <summary>Maps a relative (or in-workspace absolute) path to a full path, refusing escapes.</summary>
        public static string ResolveInWorkspace(string relative)
        {
            string root = Path.GetFullPath(AgentPaths.Workspace).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            string combined = Path.IsPathRooted(relative) ? relative : Path.Combine(root, relative ?? "");
            string full = Path.GetFullPath(combined);

            bool inside = full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || (full + Path.DirectorySeparatorChar).Equals(root, StringComparison.OrdinalIgnoreCase);
            if (!inside) throw new UnauthorizedAccessException("path is outside the agent workspace");
            return full;
        }

        public static bool IsHostAllowed(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return false;
            string list = AppConfig.Get(AppConfig.Keys.AiWebAllowlist, "");
            var entries = list.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(e => e.Trim().ToLowerInvariant()).ToList();
            if (entries.Count == 0) return false;                               // off until the user opts in

            host = host.ToLowerInvariant();
            bool explicitHost = entries.Any(e => e == host || host.EndsWith("." + e, StringComparison.Ordinal));
            if (explicitHost) return true;

            if (entries.Contains("*")) return !IsPrivateHost(host);              // "*" never reaches the LAN or loopback
            return false;
        }

        public static bool IsPrivateHost(string host)
        {
            if (host == "localhost" || host.EndsWith(".local") || host.EndsWith(".internal")) return true;
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip))
            {
                try
                {
                    var addrs = Dns.GetHostAddresses(host);
                    return addrs.Any(IsPrivateAddress);
                }
                catch { return true; }                                           // can't resolve: don't risk it
            }
            return IsPrivateAddress(ip);
        }

        private static bool IsPrivateAddress(IPAddress ip)
        {
            if (IPAddress.IsLoopback(ip)) return true;
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
                return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.ToString().StartsWith("fc") || ip.ToString().StartsWith("fd");
            var b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || b[0] == 0;
        }

        private static string HttpGet(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                return "error: only http(s) URLs are allowed";
            if (!IsHostAllowed(uri.Host))
                return "error: '" + uri.Host + "' is not on the web allow-list. Add it to AiWebAllowlist in config.ini (comma separated; \"*\" allows any public site).";

            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", "KinectSuiteAgent/2.0");
                using (var response = Web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    if (!response.IsSuccessStatusCode) return "error: HTTP " + (int)response.StatusCode;
                    if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value > 2 * 1024 * 1024)
                        return "error: response too large";

                    string text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    string type = response.Content.Headers.ContentType != null ? response.Content.Headers.ContentType.MediaType : "";
                    if (type.Contains("html")) text = HtmlToText(text);
                    return text.Length <= 4000 ? text : text.Substring(0, 4000) + "\n...(truncated)";
                }
            }
        }

        public static string HtmlToText(string html)
        {
            string t = Regex.Replace(html ?? "", @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"<br\s*/?>|</p>|</div>|</li>|</h\d>", "\n", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"<[^>]+>", " ");
            t = WebUtility.HtmlDecode(t);
            t = Regex.Replace(t, @"[ \t]+", " ");
            t = Regex.Replace(t, @"\s*\n\s*", "\n");
            return t.Trim();
        }
    }
}
