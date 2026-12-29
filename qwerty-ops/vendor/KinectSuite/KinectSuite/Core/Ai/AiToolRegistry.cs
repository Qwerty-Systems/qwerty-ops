using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// The Windows-specific half of the shared tool list: PC control, Chrome, the local SQLite
    /// mirror, the TV, MQTT and the Arduino. (The platform-independent tools - memory, scheduling,
    /// Kinect-through-host, files - are in <see cref="AgentCoreTools"/>; <see cref="ToolHub"/>
    /// merges both.) The MCP server, the voice pipeline and the agent team all read the merged list,
    /// so a tool added here shows up everywhere at once.
    ///
    /// Every tool declares a typed schema and a <see cref="ToolRisk"/>. Anything that can type, send
    /// keys, run JavaScript, write files or publish to a message broker is <see cref="ToolRisk.Sensitive"/>
    /// and needs a human yes unless autonomy is set to Auto (see <see cref="ApprovalBroker"/>).
    /// </summary>
    public static class AiToolRegistry
    {
        private static readonly ChromeControl ChromeInstance = new ChromeControl();

        /// <summary>The shared Chrome DevTools client, always pointed at the configured debug port.</summary>
        private static ChromeControl Chrome
        {
            get { ChromeInstance.Port = ChromePort; return ChromeInstance; }
        }
        private static bool _registered;

        public static int ChromePort => AppConfig.GetInt(AppConfig.Keys.ChromeDebugPort, 9222);

        /// <summary>The master switch for tools that act on the PC, browser, app UI or hardware.</summary>
        public static bool ControlToolsEnabled => ToolHub.ControlToolsEnabled;

        /// <summary>Everything the suite can do (core + platform).</summary>
        public static List<AiTool> Tools => ToolHub.All;

        /// <summary>Hook this into <see cref="ToolHub.Bootstrap"/> at application start.</summary>
        public static void RegisterAll()
        {
            if (_registered) return;
            _registered = true;
            ToolHub.Register(Build());
            AgentCoreTools.StatusExtras = () => new Dictionary<string, object>
            {
                { "chromeReachable", SafeChromeReachable() },
                { "chromePort", ChromePort },
                { "tvConnected", IntegrationsHub.Tv.IsConnected },
                { "mqttConnected", IntegrationsHub.Mqtt.IsConnected },
                { "serialOpen", IntegrationsHub.Serial.IsOpen },
            };
        }

        private static bool SafeChromeReachable()
        {
            try { return Chrome.IsReachable(); } catch { return false; }
        }

        public static string Invoke(string name, Dictionary<string, object> args, bool allowControl) => ToolHub.Invoke(name, args, allowControl);

        public static string DescribeForPrompt(bool includeControl) =>
            ToolHub.DescribeForPrompt(ToolHub.All.Where(t => includeControl || !t.GatedByControlSwitch));

        // ------------------------------------------------------------------ speech

        /// <summary>Fire-and-forget speech: Piper (a natural local neural voice) when it is set up,
        /// otherwise the Windows voice. Marks the PC as "speaking" so the hands-free microphone loop
        /// does not transcribe its own voice.</summary>
        public static string Speak(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "nothing to say";
            if (LocalSpeech.TrySpeakPiper(text)) return "speaking: " + text;

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    LocalSpeech.MarkSpeaking(TimeSpan.FromSeconds(Math.Min(60, 3 + text.Length / 12)));
                    using (var synth = new SpeechSynthesizer())
                    {
                        synth.SetOutputToDefaultAudioDevice();
                        synth.Speak(text);
                    }
                }
                catch { /* no voice installed - the written reply is still shown */ }
                finally { LocalSpeech.MarkSilent(); }
            });

            return "speaking: " + text;
        }

        // ------------------------------------------------------------------ the tools

        private static string Json(object value) => MiniJson.Serialize(value);

        private static List<AiTool> Build()
        {
            return new List<AiTool>
            {
                // ---- Windows: read -------------------------------------------------------------------------
                new AiTool
                {
                    Name = "windows_list", Group = "windows", Risk = ToolRisk.Read, Untrusted = true,
                    Description = "Lists the titles of the visible windows on this PC.",
                    Handler = a => Json(WindowsControl.ListWindows()),
                },

                // ---- Windows: act ---------------------------------------------------------------------------
                new AiTool
                {
                    Name = "windows_focus", Group = "windows", Risk = ToolRisk.Act,
                    Description = "Brings a window to the front.",
                    Params = { ToolParam.Str("title", "Part of the window title.", true) },
                    Handler = a => WindowsControl.FocusWindow(ToolArgs.Require(a, "title")),
                },
                new AiTool
                {
                    Name = "windows_open_app", Group = "windows", Risk = ToolRisk.Sensitive,
                    Description = "Launches an application, document or folder, e.g. notepad, calc, explorer, or a full path.",
                    Params = { ToolParam.Str("target", "Program name or path.", true) },
                    Handler = a =>
                    {
                        string target = ToolArgs.Require(a, "target");
                        RefuseWorkspaceExecution(target);
                        return WindowsControl.OpenApp(target);
                    },
                },
                new AiTool
                {
                    Name = "windows_open_url", Group = "windows", Risk = ToolRisk.Act,
                    Description = "Opens a web address in the default browser.",
                    Params = { ToolParam.Str("url", "The URL (https:// is added if missing).", true) },
                    Handler = a => WindowsControl.OpenUrl(ToolArgs.Require(a, "url")),
                },
                new AiTool
                {
                    Name = "windows_type_text", Group = "windows", Risk = ToolRisk.Sensitive,
                    Description = "Types text into whichever window has focus.",
                    Params = { ToolParam.Str("text", "What to type.", true) },
                    Handler = a => WindowsControl.TypeText(ToolArgs.Str(a, "text")),
                },
                new AiTool
                {
                    Name = "windows_send_keys", Group = "windows", Risk = ToolRisk.Sensitive,
                    Description = "Sends a key combination to the focused window, e.g. ctrl+s or alt+f4.",
                    Params = { ToolParam.Str("keys", "Keys joined with +", true) },
                    Handler = a => WindowsControl.SendKeys(ToolArgs.Require(a, "keys")),
                },
                new AiTool
                {
                    Name = "windows_media", Group = "windows", Risk = ToolRisk.Act,
                    Description = "Volume and media keys.",
                    Params =
                    {
                        ToolParam.Str("action", "What to do.", true, "up", "down", "mute", "playpause", "next", "previous"),
                        ToolParam.Int("steps", "How many volume steps (default 5)."),
                    },
                    Handler = a => WindowsControl.SendMediaKey(ToolArgs.Require(a, "action"), ToolArgs.Int(a, "steps", 5)),
                },
                new AiTool
                {
                    Name = "windows_screenshot", Group = "windows", Risk = ToolRisk.Act,
                    Description = "Saves a screenshot of the primary screen to a PNG in the temp folder and returns its path.",
                    Handler = a => WindowsControl.Screenshot(null),
                },

                // ---- vision over the screen -----------------------------------------------------------
                new AiTool
                {
                    Name = "windows_describe_screen", Group = "vision", Risk = ToolRisk.Sensitive,
                    Description = "Looks at the screen with the local vision model and answers a question about it (read text, find a button, summarise the window).",
                    Params = { ToolParam.Str("question", "What to look for (optional).") },
                    Handler = a =>
                    {
                        string path = WindowsControl.Screenshot(Path.Combine(Path.GetTempPath(), "kinect-screen-" + Guid.NewGuid().ToString("N") + ".png"));
                        try { return AgentCoreTools.DescribeImage(DownscaleToJpeg(path, 1280), "image/jpeg", ToolArgs.Str(a, "question")); }
                        finally { try { File.Delete(path); } catch { } }
                    },
                },

                // ---- Chrome (DevTools Protocol) ------------------------------------------------------------
                new AiTool
                {
                    Name = "chrome_tabs", Group = "chrome", Risk = ToolRisk.Read, Untrusted = true,
                    Description = "Lists the open Chrome tabs (id, title, url). Needs Chrome started with the debug port (chrome_launch).",
                    Handler = a => Json(Chrome.ListTabs().Select(t => (object)MiniJson.Obj("id", t.Id, "title", t.Title, "url", t.Url)).ToList()),
                },
                new AiTool
                {
                    Name = "chrome_read_page", Group = "chrome", Risk = ToolRisk.Read, Untrusted = true,
                    Description = "Returns the visible text of a Chrome tab (first 3000 characters).",
                    Params = { ToolParam.Str("tab_id", "Tab id from chrome_tabs (default: first tab).") },
                    Handler = a => Chrome.RunJavaScriptAsync("document.body ? document.body.innerText.slice(0, 3000) : ''", ToolArgs.Str(a, "tab_id")).GetAwaiter().GetResult(),
                },
                new AiTool
                {
                    Name = "chrome_launch", Group = "chrome", Risk = ToolRisk.Act,
                    Description = "Starts a controllable Chrome (its own profile) with the DevTools port open.",
                    Params = { ToolParam.Str("url", "Page to open (optional).") },
                    Handler = a =>
                    {
                        string url = ToolArgs.Str(a, "url");
                        var process = ChromeControl.Launch(ChromePort, string.IsNullOrWhiteSpace(url) ? null : url);
                        for (int i = 0; i < 20 && !Chrome.IsReachable(); i++) System.Threading.Thread.Sleep(250);
                        return "chrome started (pid " + (process != null ? process.Id.ToString() : "?") + "), debug port " + (Chrome.IsReachable() ? "reachable" : "not answering yet");
                    },
                },
                new AiTool
                {
                    Name = "chrome_open", Group = "chrome", Risk = ToolRisk.Act,
                    Description = "Opens a new Chrome tab.",
                    Params = { ToolParam.Str("url", "Address to open.", true) },
                    Handler = a => { var tab = Chrome.OpenTab(ToolArgs.Require(a, "url")); return "opened tab " + tab.Id + ": " + tab.Title; },
                },
                new AiTool
                {
                    Name = "chrome_close", Group = "chrome", Risk = ToolRisk.Act,
                    Description = "Closes a Chrome tab.",
                    Params = { ToolParam.Str("tab_id", "Tab id from chrome_tabs.", true) },
                    Handler = a => Chrome.CloseTab(ToolArgs.Require(a, "tab_id")) ? "tab closed" : "tab not closed",
                },
                new AiTool
                {
                    Name = "chrome_navigate", Group = "chrome", Risk = ToolRisk.Act,
                    Description = "Navigates an existing Chrome tab to a URL.",
                    Params = { ToolParam.Str("url", "Address.", true), ToolParam.Str("tab_id", "Tab id (default: first tab).") },
                    Handler = a => Chrome.NavigateAsync(ToolArgs.Require(a, "url"), ToolArgs.Str(a, "tab_id")).GetAwaiter().GetResult(),
                },
                new AiTool
                {
                    Name = "chrome_run_js", Group = "chrome", Risk = ToolRisk.Sensitive, Untrusted = true,
                    Description = "Evaluates JavaScript in a Chrome tab and returns the result (can read and change any page you are logged in to).",
                    Params = { ToolParam.Str("expression", "JavaScript expression.", true), ToolParam.Str("tab_id", "Tab id (default: first tab).") },
                    Handler = a => Chrome.RunJavaScriptAsync(ToolArgs.Require(a, "expression"), ToolArgs.Str(a, "tab_id")).GetAwaiter().GetResult(),
                },

                // ---- scores, fitness, SQL (the Ledger's desk) ---------------------------------------------
                new AiTool
                {
                    Name = "achievements_summary", Group = "data", Risk = ToolRisk.Read,
                    Description = "Level, XP, current streak, duel record and today's daily challenge.",
                    Handler = a =>
                    {
                        var challenge = Achievements.GetTodayChallenge();
                        return Json(MiniJson.Obj(
                            "level", Achievements.Level, "totalXp", Achievements.TotalXp, "currentStreak", Achievements.CurrentStreak,
                            "duelsPlayed", Achievements.DuelsPlayed, "duelsWon", Achievements.DuelsWon,
                            "todayChallenge", challenge.Description, "todayChallengeComplete", Achievements.IsTodayChallengeComplete()));
                    },
                },
                new AiTool
                {
                    Name = "data_games", Group = "data", Risk = ToolRisk.Read,
                    Description = "Names of the games that have recorded scores.",
                    Handler = a => Json(Achievements.AllGameNames()),
                },
                new AiTool
                {
                    Name = "leaderboard", Group = "data", Risk = ToolRisk.Read, Untrusted = true,
                    Description = "Top scores for a game (names are matched loosely, e.g. 'fruit ninja').",
                    Params = { ToolParam.Str("game_name", "Game name.", true), ToolParam.Int("limit", "How many rows (default 10).") },
                    Handler = a =>
                    {
                        string wanted = ToolArgs.Require(a, "game_name");
                        var games = Achievements.AllGameNames();
                        Func<string, string> norm = s => new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
                        string match = games.FirstOrDefault(g => string.Equals(g, wanted, StringComparison.OrdinalIgnoreCase))
                                       ?? games.FirstOrDefault(g => norm(g) == norm(wanted))
                                       ?? games.FirstOrDefault(g => norm(g).Contains(norm(wanted)) || norm(wanted).Contains(norm(g)));
                        if (match == null) return "error: no scores for '" + wanted + "'. Games with scores: " + string.Join(", ", games);

                        var rows = Achievements.TopScores(match, Math.Max(1, Math.Min(50, ToolArgs.Int(a, "limit", 10))))
                            .Select(r => (object)MiniJson.Obj("score", r.Score, "player", r.PlayerName, "playedAt", r.PlayedAt.ToString("yyyy-MM-dd HH:mm")));
                        return Json(MiniJson.Obj("game", match, "scores", rows.ToList()));
                    },
                },
                new AiTool
                {
                    Name = "data_tables", Group = "data", Risk = ToolRisk.Read,
                    Description = "The tables and columns that data_query can read.",
                    Handler = a => "scores(played_at, game_name, score, player_name); workouts(started_at, exercise_name, reps, duration_seconds, calories); " +
                                   "badges_unlocked(badge_id); achievement_totals(key, value). Present tables: " + string.Join(", ", Data.Database.ListTables()),
                },
                new AiTool
                {
                    Name = "data_query", Group = "data", Risk = ToolRisk.Read, Untrusted = true,
                    Description = "Runs ONE read-only SELECT against the local scores/fitness database (max 50 rows). See data_tables.",
                    Params = { ToolParam.Str("sql", "A single SELECT statement.", true) },
                    Handler = a =>
                    {
                        var table = Data.Database.RunReadOnlyQuery(ToolArgs.Require(a, "sql"), 50);
                        var rows = table.Rows.Cast<System.Data.DataRow>().Select(row =>
                        {
                            var o = new Dictionary<string, object>();
                            foreach (System.Data.DataColumn col in table.Columns) o[col.ColumnName] = row[col] is DBNull ? null : row[col];
                            return (object)o;
                        }).ToList();
                        return rows.Count == 0 ? "(no rows)" : Json(rows);
                    },
                },

                // ---- living-room hardware --------------------------------------------------------------------------
                new AiTool
                {
                    Name = "tv_command", Group = "iot", Risk = ToolRisk.Act,
                    Description = "Controls the paired LG webOS TV.",
                    Params = { ToolParam.Str("action", "What to do.", true, "volume_up", "volume_down", "mute", "unmute", "channel_up", "channel_down", "off", "home", "back", "enter", "up", "down", "left", "right") },
                    Handler = a =>
                    {
                        var tv = IntegrationsHub.Tv;
                        if (!tv.IsConnected) return "error: the TV is not connected (connect it on the TV Remote page first)";
                        string action = ToolArgs.Require(a, "action").ToLowerInvariant();
                        switch (action)
                        {
                            case "volume_up": tv.VolumeUpAsync().GetAwaiter().GetResult(); break;
                            case "volume_down": tv.VolumeDownAsync().GetAwaiter().GetResult(); break;
                            case "mute": tv.SetMuteAsync(true).GetAwaiter().GetResult(); break;
                            case "unmute": tv.SetMuteAsync(false).GetAwaiter().GetResult(); break;
                            case "channel_up": tv.ChannelUpAsync().GetAwaiter().GetResult(); break;
                            case "channel_down": tv.ChannelDownAsync().GetAwaiter().GetResult(); break;
                            case "off": tv.TurnOffAsync().GetAwaiter().GetResult(); break;
                            case "home": case "back": case "enter": case "up": case "down": case "left": case "right":
                                if (!tv.HasPointerControl) return "error: the TV's remote channel is not connected";
                                tv.SendButtonAsync(action.ToUpperInvariant()).GetAwaiter().GetResult();
                                break;
                            default: return "error: unknown TV action '" + action + "'";
                        }
                        return "TV: " + action;
                    },
                },
                new AiTool
                {
                    Name = "mqtt_publish", Group = "iot", Risk = ToolRisk.Sensitive,
                    Description = "Publishes a message to the connected MQTT broker (can switch real devices in a smart home).",
                    Params = { ToolParam.Str("topic", "Topic.", true), ToolParam.Str("payload", "Message body.", true) },
                    Handler = a =>
                    {
                        if (!IntegrationsHub.Mqtt.IsConnected) return "error: MQTT is not connected (see the Integrations page)";
                        IntegrationsHub.Mqtt.PublishRawAsync(ToolArgs.Require(a, "topic"), ToolArgs.Str(a, "payload") ?? "").GetAwaiter().GetResult();
                        return "published";
                    },
                },
                new AiTool
                {
                    Name = "serial_command", Group = "iot", Risk = ToolRisk.Act,
                    Description = "Drives the Arduino: a servo angle, an LED, or a PWM output.",
                    Params =
                    {
                        ToolParam.Str("kind", "What to drive.", true, "servo", "led", "pwm"),
                        ToolParam.Int("channel", "Channel number.", true),
                        ToolParam.Int("value", "servo: degrees 0-180 | led: 1 on, 0 off | pwm: 0-255", true),
                    },
                    Handler = a =>
                    {
                        var serial = IntegrationsHub.Serial;
                        if (!serial.IsOpen) return "error: the Arduino serial port is not open (see the Robotics page)";
                        int channel = ToolArgs.Int(a, "channel"), value = ToolArgs.Int(a, "value");
                        switch (ToolArgs.Require(a, "kind").ToLowerInvariant())
                        {
                            case "servo": serial.SendServo(channel, Math.Max(0, Math.Min(180, value))); break;
                            case "led": serial.SendLed(channel, value != 0); break;
                            case "pwm": serial.SendPwm(channel, value); break;
                            default: return "error: kind must be servo, led or pwm";
                        }
                        return "sent";
                    },
                },
            };
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Stops the "write a file, then launch it" chain: nothing inside the agent's sandbox may be executed.</summary>
        private static void RefuseWorkspaceExecution(string target)
        {
            try
            {
                string full = Path.GetFullPath(target);
                string root = Path.GetFullPath(AgentPaths.Workspace).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("files in the agent workspace cannot be launched");
            }
            catch (ArgumentException) { /* not a path (e.g. 'notepad'): fine */ }
            catch (NotSupportedException) { }
            catch (PathTooLongException) { }
        }

        private static byte[] DownscaleToJpeg(string pngPath, int maxWidth)
        {
            using (var original = new Bitmap(pngPath))
            {
                int width = Math.Min(maxWidth, original.Width);
                int height = (int)Math.Round(original.Height * (width / (double)original.Width));
                using (var scaled = new Bitmap(width, height))
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(original, 0, 0, width, height);
                    using (var ms = new MemoryStream())
                    {
                        scaled.Save(ms, ImageFormat.Jpeg);
                        return ms.ToArray();
                    }
                }
            }
        }
    }
}
