using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace KinectSuite.Core.Automation
{
    /// <summary>
    /// Watches <see cref="Networking.EventBus"/>'s gesture stream and fires whichever
    /// <see cref="AutomationRule"/>s match, independent of which page is currently open -
    /// once started, this runs in the background exactly like the other integration
    /// forwarders in <see cref="Modules.IntegrationsSettingsPage"/>. Rules persist to
    /// <c>%AppData%\KinectSuite\automation_rules.csv</c>.
    /// </summary>
    public static class AutomationEngine
    {
        private static string RulesFilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite", "automation_rules.csv");

        private static List<AutomationRule> _rules;
        private static readonly Dictionary<string, DateTime> _lastFired = new Dictionary<string, DateTime>();
        private static readonly List<string> _log = new List<string>();
        private static readonly object _lock = new object();

        public static bool IsRunning { get; private set; }

        /// <summary>True when the <see cref="Networking.EventBus"/> that actually feeds the rules
        /// is running. Starting automation starts it, but it can also be stopped from the
        /// Integrations page - in which case the Automation page must say so instead of claiming
        /// to be watching gestures.</summary>
        public static bool IsWatchingGestures => Networking.EventBus.Instance.IsRunning;

        public static event EventHandler LogUpdated;

        public static void Start()
        {
            if (IsRunning) return;
            IsRunning = true;

            // Rules fire off EventBus's gesture stream, and the bus opts out by default. Enabling
            // automation *is* opting in to gesture events, so start it here: previously the rules
            // subscribed to a bus nobody had started, so "when I jump, call this webhook" sat
            // there doing nothing while the UI cheerfully reported "Running".
            Networking.EventBus.Instance.Start();
            Networking.EventBus.Instance.GestureBroadcast += OnGesture;

            Log(IsWatchingGestures
                ? "automation started - watching the gesture stream"
                : "automation started, but the gesture stream is not available (no sensor?)");
        }

        public static void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            Networking.EventBus.Instance.GestureBroadcast -= OnGesture;
            Log("automation stopped");

            // The bus itself is deliberately left alone - the recorder, robotics teleop and the
            // ROS/RabbitMQ/MQTT forwarders may still be using it.
        }

        public static IReadOnlyList<string> RecentLog { get { lock (_lock) return _log.ToList(); } }

        public static List<AutomationRule> LoadRules()
        {
            if (_rules != null) return _rules;
            _rules = new List<AutomationRule>();
            if (!File.Exists(RulesFilePath)) return _rules;

            foreach (var line in File.ReadAllLines(RulesFilePath).Skip(1)) // skip header
            {
                var p = line.Split(',');
                if (p.Length < 7) continue;
                try
                {
                    _rules.Add(new AutomationRule
                    {
                        Id = p[0],
                        GestureType = string.IsNullOrEmpty(p[1]) ? (GestureType?)null : (GestureType)Enum.Parse(typeof(GestureType), p[1]),
                        Enabled = bool.Parse(p[2]),
                        ActionType = (AutomationActionType)Enum.Parse(typeof(AutomationActionType), p[3]),
                        Target = Unescape(p[4]),
                        Payload = Unescape(p[5]),
                        CooldownSeconds = double.Parse(p[6], CultureInfo.InvariantCulture),
                    });
                }
                catch { /* skip malformed row */ }
            }
            return _rules;
        }

        public static void SaveRules(List<AutomationRule> rules)
        {
            _rules = rules;
            var dir = Path.GetDirectoryName(RulesFilePath);
            if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            using (var writer = new StreamWriter(RulesFilePath, append: false))
            {
                writer.WriteLine("Id,GestureType,Enabled,ActionType,Target,Payload,CooldownSeconds");
                foreach (var r in rules)
                {
                    writer.WriteLine(string.Join(",",
                        r.Id, r.GestureType?.ToString() ?? "", r.Enabled, r.ActionType,
                        Escape(r.Target), Escape(r.Payload), r.CooldownSeconds.ToString(CultureInfo.InvariantCulture)));
                }
            }
        }

        private static void OnGesture(object sender, GestureEventArgs gesture)
        {
            var rules = LoadRules();
            foreach (var rule in rules)
            {
                if (!rule.Enabled) continue;
                if (rule.GestureType.HasValue && rule.GestureType.Value != gesture.Type) continue;

                lock (_lock)
                {
                    if (_lastFired.TryGetValue(rule.Id, out var last) && (DateTime.Now - last).TotalSeconds < rule.CooldownSeconds) continue;
                    _lastFired[rule.Id] = DateTime.Now;
                }

                _ = FireRuleAsync(rule, gesture);
            }
        }

        private static async Task FireRuleAsync(AutomationRule rule, GestureEventArgs gesture)
        {
            string payload = rule.Payload
                .Replace("{gesture}", gesture.Type.ToString())
                .Replace("{side}", gesture.Side.ToString())
                .Replace("{trackingId}", gesture.SkeletonTrackingId.ToString())
                .Replace("{timestamp}", gesture.Timestamp.ToString("o"));

            try
            {
                switch (rule.ActionType)
                {
                    case AutomationActionType.HttpWebhook:
                        using (var client = new WebClient())
                        {
                            client.Headers[HttpRequestHeader.ContentType] = "application/json";
                            client.Encoding = Encoding.UTF8;
                            await client.UploadStringTaskAsync(new Uri(rule.Target), "POST", payload);
                        }
                        Log($"{rule.Description} - webhook OK");
                        break;

                    case AutomationActionType.MqttPublish:
                        if (Networking.IntegrationsHub.Mqtt.IsConnected)
                        {
                            await Networking.IntegrationsHub.Mqtt.PublishRawAsync(rule.Target, payload);
                            Log($"{rule.Description} - MQTT OK");
                        }
                        else
                        {
                            Log($"{rule.Description} - skipped, MQTT not connected");
                        }
                        break;

                    case AutomationActionType.AskAgent:
                    {
                        string forced = string.IsNullOrWhiteSpace(rule.Target) ? null : rule.Target.Trim();
                        var answer = await Ai.AgentService.Instance.AskAsync(payload, "automation", true, null, null, false,
                            System.Threading.CancellationToken.None, forced);
                        Log($"{rule.Description} - agent {(answer.Success ? "OK" : "FAILED")}: {answer.Text}");
                        break;
                    }

                    case AutomationActionType.LogOnly:
                        Log($"{rule.Description} - {payload}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Log($"{rule.Description} - FAILED: {ex.Message}");
            }
        }

        private static void Log(string message)
        {
            lock (_lock)
            {
                _log.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
                if (_log.Count > 100) _log.RemoveAt(_log.Count - 1);
            }
            LogUpdated?.Invoke(null, EventArgs.Empty);
        }

        private static string Escape(string s) => (s ?? "").Replace(",", ";");
        private static string Unescape(string s) => (s ?? "").Replace(";", ",");
    }
}
