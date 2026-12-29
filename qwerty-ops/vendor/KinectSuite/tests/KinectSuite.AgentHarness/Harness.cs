using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core;
using KinectSuite.Core.Ai;
using KinectSuite.Core.Networking;

namespace KinectSuite.Harness
{
    public sealed class TestFailure : Exception { public TestFailure(string m) : base(m) { } }

    public sealed class FakeHost : IAgentHost
    {
        public bool SensorRunning { get; set; } = true;
        public int TrackedPeople { get; set; } = 1;
        public byte[] Jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9 };
        public readonly List<string> Spoken = new List<string>();
        public readonly List<string> Navigated = new List<string>();
        public int Tilt;

        public string SkeletonSummaryJson() => "{\"posture\":\"standing\"}";
        public string RecentGesturesJson() => "[{\"gesture\":\"Wave\"}]";
        public byte[] CaptureColorJpeg(int maxWidth, int quality) => Jpeg;
        public void Navigate(string pageKey) { Navigated.Add(pageKey); }
        public void Speak(string text) { lock (Spoken) Spoken.Add(text); }
        public void SetTilt(int degrees) { Tilt = degrees; }

        public event Action<string, string> GestureObserved;
        public event Action<bool> PresenceChanged;
        public void RaiseGesture(string g, string side) { var h = GestureObserved; if (h != null) h(g, side); }
        public void RaisePresence(bool present) { var h = PresenceChanged; if (h != null) h(present); }
    }

    public static partial class Tests
    {
        public static MockOllama Mock;
        public static FakeHost Host = new FakeHost();
        public static readonly List<string> Calls = new List<string>();
        private static int _passed, _failed;
        private static readonly List<string> Failures = new List<string>();

        // ----------------------------------------------------------------- tiny test framework

        public static void Check(bool condition, string message)
        {
            if (!condition) throw new TestFailure(message);
        }

        public static void Eq(object expected, object actual, string what)
        {
            if (!Equals(expected, actual)) throw new TestFailure(what + ": expected <" + expected + "> but got <" + actual + ">");
        }

        public static void Has(string haystack, string needle, string what)
        {
            if (haystack == null || haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0)
                throw new TestFailure(what + ": expected to contain <" + needle + "> but was <" + Printable(haystack) + ">");
        }

        private static string Printable(string s)
        {
            if (s == null) return "null";
            var clean = new string(s.Select(c => c < ' ' && c != '\n' ? '?' : c).ToArray());
            return clean.Length <= 300 ? clean : clean.Substring(0, 300) + "...";
        }

        public static void Run(string name, Action test) => Run(name, () => { test(); return Task.FromResult(0); });

        public static void Run(string name, Func<Task> test)
        {
            try
            {
                Fresh();
                test().GetAwaiter().GetResult();
                _passed++;
                Console.WriteLine("  PASS  " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                var inner = ex is AggregateException && ex.InnerException != null ? ex.InnerException : ex;
                string msg = inner is TestFailure ? inner.Message : inner.GetType().Name + ": " + inner.Message + "\n" + inner.StackTrace;
                Failures.Add(name + " - " + msg);
                Console.WriteLine("  FAIL  " + name + "\n        " + msg.Replace("\n", "\n        "));
            }
        }

        // ----------------------------------------------------------------- isolated state per test

        /// <summary>Fake platform tools: what AiToolRegistry provides in the real app.</summary>
        private static void RegisterFakePlatformTools()
        {
            ToolHub.Register(
                new AiTool
                {
                    Name = "windows_media", Group = "windows", Risk = ToolRisk.Act, Description = "Media keys and volume.",
                    Params = { ToolParam.Str("action", "up|down|mute|playpause|next|previous", true), ToolParam.Int("steps", "How many steps.") },
                    Handler = a => { lock (Calls) Calls.Add("media:" + ToolArgs.Str(a, "action")); return "media " + ToolArgs.Str(a, "action"); },
                },
                new AiTool
                {
                    Name = "windows_screenshot", Group = "windows", Risk = ToolRisk.Act, Description = "Takes a screenshot.",
                    Handler = a => { lock (Calls) Calls.Add("screenshot"); return "C:\\shots\\a.png"; },
                },
                new AiTool
                {
                    Name = "windows_open_app", Group = "windows", Risk = ToolRisk.Sensitive, Description = "Launches an application.",
                    Params = { ToolParam.Str("target", "App name or path.", true) },
                    Handler = a => { lock (Calls) Calls.Add("open:" + ToolArgs.Str(a, "target")); return "opened " + ToolArgs.Str(a, "target"); },
                });
        }

        public static string Tmp;

        public static void Fresh()
        {
            Tmp = Path.Combine(Path.GetTempPath(), "kinect_harness_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Tmp);
            AppConfig.DataDirectory = Tmp;

            AppConfig.Set(AppConfig.Keys.AiEnabled, true);
            AppConfig.Set(AppConfig.Keys.AiBaseUrl, Mock.BaseUrl);
            AppConfig.Set(AppConfig.Keys.AiModel, "brain-model");
            AppConfig.Set(AppConfig.Keys.AiAutonomy, "Balanced");
            AppConfig.Set(AppConfig.Keys.AiToolMode, "Auto");
            AppConfig.Set(AppConfig.Keys.McpAllowControlTools, true);
            AppConfig.Set(AppConfig.Keys.AiRequestTimeoutSec, 20);
            AppConfig.Set(AppConfig.Keys.AiUseRouterModel, false);
            AppConfig.Set(AppConfig.Keys.AiApprovalTimeoutSec, 5);

            ToolHub.Reset();
            ToolHub.Bootstrap = RegisterFakePlatformTools;
            AgentMemory.Instance.Reload();
            AgentScheduler.Instance.Reload();
            AgentRunner.ForgetNativeToolSupport();
            ApprovalBroker.Instance.DenyAll();
            AgentService.Instance.ClearHistory();

            Mock.Chat = r => MockReply.Text("ok");
            Mock.Embed = null;
            Mock.ClearLog();
            lock (Calls) Calls.Clear();
            lock (Host.Spoken) Host.Spoken.Clear();
            Host.Navigated.Clear();
            Host.SensorRunning = true;
            Host.TrackedPeople = 1;
        }

        public static bool WaitFor(Func<bool> condition, int ms = 5000)
        {
            var until = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < until) { if (condition()) return true; Thread.Sleep(25); }
            return condition();
        }

        public static Task<AgentRunResult> Ask(string text, string agent = null, bool interactive = true) =>
            AgentService.Instance.AskAsync(text, "test", false, null, null, interactive, CancellationToken.None, agent);

        // ----------------------------------------------------------------- entry

        public static int Main(string[] args)
        {
            Console.WriteLine("Kinect Suite agent harness");
            Mock = new MockOllama();
            Fresh();
            AgentService.Instance.Start(Host);

            Console.WriteLine("\n[json / tools / config]");
            JsonTests();
            ConfigAndCatalogTests();
            ToolTests();

            Console.WriteLine("\n[llm client + ollama admin]");
            LlmTests();

            Console.WriteLine("\n[memory + scheduler + router]");
            MemoryTests();
            SchedulerTests();
            RouterTests();

            Console.WriteLine("\n[agent runtime]");
            AgentTests();

            Console.WriteLine("\n[mcp + sql guard]");
            McpTests();
            SqlGuardRejections();

            Console.WriteLine("\n[speech]");
            SpeechTests();

            AgentService.Instance.Stop();
            Mock.Dispose();

            Console.WriteLine("\n" + _passed + " passed, " + _failed + " failed");
            foreach (var f in Failures) Console.WriteLine(" - " + f.Split('\n')[0]);
            return _failed == 0 ? 0 : 1;
        }
    }
}
