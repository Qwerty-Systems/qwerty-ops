using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KinectSuite.Core.Ai
{
    /// <summary>Where the agent keeps its files (memory markdown, schedule, audit log, sandbox).</summary>
    public static class AgentPaths
    {
        public static string Root
        {
            get
            {
                string dir = Path.Combine(AppConfig.DataDirectory, "agent");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string Soul => Path.Combine(Root, "SOUL.md");
        public static string User => Path.Combine(Root, "USER.md");
        public static string Memory => Path.Combine(Root, "MEMORY.md");
        public static string MemoryVectors => Path.Combine(Root, "memory.vectors.json");
        public static string Jobs => Path.Combine(Root, "jobs.json");
        public static string Audit => Path.Combine(Root, "audit.jsonl");

        public static string Logs
        {
            get
            {
                string dir = Path.Combine(Root, "logs");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        /// <summary>The only folder the agent's file tools can touch.</summary>
        public static string Workspace
        {
            get
            {
                string dir = Path.Combine(Root, "workspace");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }
    }

    /// <summary>
    /// One member of the agent team. A profile is a persona, a model role, and - most importantly -
    /// a small allow-list of tools. Small models get confused by 30 tools in the prompt; five or
    /// six focused ones is what makes a 1.7B model reliable. The Chief has almost no tools of its
    /// own and delegates to the others.
    /// </summary>
    public sealed class AgentProfile
    {
        public string Name;                    // "hands" - what you type / what the router returns
        public string Title;                   // "Hands"
        public string Description;             // shown in the UI and given to the router
        public AiRole Role = AiRole.Brain;
        public string Persona;
        public string[] Groups = new string[0];
        public string[] ExtraTools = new string[0];
        public int MaxSteps = 6;
        public string[] Keywords = new string[0];    // heuristic routing hints

        public List<AiTool> SelectTools(IEnumerable<AiTool> all) =>
            all.Where(t => Groups.Contains(t.Group) || ExtraTools.Contains(t.Name)).ToList();

        public override string ToString() => Title;
    }

    public static class AgentProfiles
    {
        public static readonly AgentProfile Chief = new AgentProfile
        {
            Name = "chief",
            Title = "Kin (chief of staff)",
            Description = "General assistant and coordinator: answers questions, remembers things, sets reminders and schedules, and hands specialised work to the other agents.",
            Role = AiRole.Brain,
            Persona =
                "You are Kin, the chief of staff of the Kinect Suite agent team. You talk to the user and coordinate. " +
                "Answer simple questions yourself. For anything that needs the PC, the browser, the camera, game/fitness data or code, " +
                "call agent_delegate with the right specialist: hands (PC and browser), eyes (camera/Kinect/screen), ledger (scores/fitness/SQL), builder (code and files). " +
                "Use memory_remember when the user tells you a lasting fact or preference.",
            Groups = new[] { "memory", "util", "schedule", "agent", "web", "status" },
            MaxSteps = 6,
            Keywords = new string[0],
        };

        public static readonly AgentProfile Hands = new AgentProfile
        {
            Name = "hands",
            Title = "Hands (PC & browser operator)",
            Description = "Operates the PC: opens apps and URLs, types, presses keys, volume/media, switches Kinect Suite pages, drives Chrome, TV, MQTT and serial devices.",
            Role = AiRole.Brain,
            Persona =
                "You are Hands, the operator agent. You carry out actions on this Windows PC with your tools, one step at a time, " +
                "and report briefly what you did. Prefer the simplest tool. Never type or send keys unless the user asked for it.",
            Groups = new[] { "windows", "chrome", "app", "iot" },
            ExtraTools = new[] { "time_now" },
            MaxSteps = 6,
            Keywords = new[] { "open", "launch", "start", "close", "type", "press", "click", "volume", "mute", "unmute", "play", "pause", "next track", "switch to", "go to", "navigate", "chrome", "browser", "tab", "website", "url", "search for", "tv", "turn on", "turn off", "lights", "arduino", "servo", "mqtt" },
        };

        public static readonly AgentProfile Eyes = new AgentProfile
        {
            Name = "eyes",
            Title = "Eyes (camera & sensor)",
            Description = "Sees: who is in front of the Kinect, how many people, what they are doing, what the camera or the screen shows.",
            Role = AiRole.Brain,
            Persona =
                "You are Eyes, the perception agent. Use the Kinect and vision tools to answer what is in front of the sensor or on the screen. " +
                "Report only what the tools return; say so if the camera is not available.",
            Groups = new[] { "kinect", "vision" },
            ExtraTools = new[] { "app_status" },
            MaxSteps = 4,
            Keywords = new[] { "see", "look", "camera", "who is", "who's", "how many people", "in front", "describe", "what am i", "wearing", "holding", "screen", "pose", "standing", "sitting", "gesture", "waving" },
        };

        public static readonly AgentProfile Ledger = new AgentProfile
        {
            Name = "ledger",
            Title = "Ledger (scores & fitness analyst)",
            Description = "Answers questions about game scores, leaderboards, XP/streaks, workouts and fitness history using the local database.",
            Role = AiRole.Brain,
            Persona =
                "You are Ledger, the data analyst agent. Look things up with your tools before answering numbers; never guess a score. " +
                "For custom questions use data_query with a single read-only SELECT against the tables you can list with data_tables.",
            Groups = new[] { "data", "util" },
            MaxSteps = 5,
            Keywords = new[] { "score", "leaderboard", "high score", "xp", "level", "streak", "workout", "reps", "squat", "history", "stats", "statistics", "best", "sql", "database", "badge", "achievement", "challenge" },
        };

        public static readonly AgentProfile Builder = new AgentProfile
        {
            Name = "builder",
            Title = "Builder (code & files)",
            Description = "Writes and edits small scripts, notes and config in the agent's sandbox folder. Cannot run code.",
            Role = AiRole.Coder,
            Persona =
                "You are Builder, the coding agent. You write small, correct snippets and save them in the sandbox workspace with file_write. " +
                "You cannot execute anything. Keep explanations short; the code is the answer.",
            Groups = new[] { "files", "util" },
            MaxSteps = 5,
            Keywords = new[] { "write a script", "write code", "code", "script", "powershell", "python", "regex", "function", "snippet", "save a file", "write a file", "csv", "json file" },
        };

        public static readonly AgentProfile Pulse = new AgentProfile
        {
            Name = "pulse",
            Title = "Pulse (watchdog)",
            Description = "Scheduled health checks: sensor, models, services. Reads state only and stays quiet unless something is wrong.",
            Role = AiRole.Fast,
            Persona =
                "You are Pulse, the watchdog. Check the system with your read-only tools. " +
                "If everything is healthy reply with exactly OK. Otherwise reply with one short sentence naming the problem.",
            Groups = new string[0],
            ExtraTools = new[] { "app_status", "kinect_status", "time_now" },
            MaxSteps = 3,
            Keywords = new string[0],
        };

        public static readonly AgentProfile[] All = { Chief, Hands, Eyes, Ledger, Builder, Pulse };

        public static AgentProfile ByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string n = name.Trim().ToLowerInvariant();
            return All.FirstOrDefault(p => p.Name == n || p.Title.ToLowerInvariant().StartsWith(n, StringComparison.Ordinal));
        }
    }

    public enum AgentEventKind { Start, Model, Thought, ToolCall, ToolResult, Approval, Delegate, Final, Warning, Error }

    public sealed class AgentEvent
    {
        public DateTime Time = DateTime.Now;
        public AgentEventKind Kind;
        public string Agent = "";
        public string Text = "";
        public string Tool = "";

        public override string ToString() =>
            Time.ToString("HH:mm:ss") + "  " + (Agent.Length > 0 ? "[" + Agent + "] " : "") + Kind + (Tool.Length > 0 ? " " + Tool : "") + (Text.Length > 0 ? ": " + Text : "");
    }

    public sealed class AgentRunOptions
    {
        /// <summary>"ui", "voice", "mcp", "api" or "job:&lt;id&gt;" - separate conversation histories and approval behaviour.</summary>
        public string Channel = "ui";
        /// <summary>A person is there to approve actions. False for scheduled jobs and remote callers.</summary>
        public bool Interactive = true;
        public bool Speak;
        public Action<AgentEvent> OnEvent;
        public Action<string> OnPartialText;
        public bool UseMemory = true;
        public int Depth;
        public AiRole? ForceRole;
        public TimeSpan Budget = TimeSpan.FromMinutes(4);
    }

    public sealed class AgentRunResult
    {
        public bool Success;
        public string Text = "";
        public string Agent = "";
        public string ModelUsed = "";
        public int Steps;
        public bool Escalated;
        public TimeSpan Elapsed;
        public List<AgentEvent> Events = new List<AgentEvent>();
    }

    /// <summary>
    /// Everything the platform-independent agent needs from the Kinect application. The WPF app
    /// supplies the real implementation (<c>KinectAgentHost</c>); tests supply a fake. Keeping
    /// this seam is what lets the whole agent runtime be compiled and tested without the Kinect
    /// SDK or WPF.
    /// </summary>
    public interface IAgentHost
    {
        bool SensorRunning { get; }
        int TrackedPeople { get; }
        string SkeletonSummaryJson();                 // null when nobody is tracked
        string RecentGesturesJson();
        byte[] CaptureColorJpeg(int maxWidth, int quality);   // null when there is no frame
        void Navigate(string pageKey);
        void Speak(string text);
        void SetTilt(int degrees);

        /// <summary>(gesture name, side) for every recognised gesture.</summary>
        event Action<string, string> GestureObserved;
        /// <summary>true when someone steps into view after a gap, false when the room empties.</summary>
        event Action<bool> PresenceChanged;
    }

    public sealed class NullAgentHost : IAgentHost
    {
        public bool SensorRunning => false;
        public int TrackedPeople => 0;
        public string SkeletonSummaryJson() => null;
        public string RecentGesturesJson() => "[]";
        public byte[] CaptureColorJpeg(int maxWidth, int quality) => null;
        public void Navigate(string pageKey) { throw new InvalidOperationException("The app window is not available."); }
        public void Speak(string text) { }
        public void SetTilt(int degrees) { throw new InvalidOperationException("No Kinect sensor is connected."); }
        public event Action<string, string> GestureObserved { add { } remove { } }
        public event Action<bool> PresenceChanged { add { } remove { } }
    }

    public static class AgentHost
    {
        public static IAgentHost Current = new NullAgentHost();
    }
}
