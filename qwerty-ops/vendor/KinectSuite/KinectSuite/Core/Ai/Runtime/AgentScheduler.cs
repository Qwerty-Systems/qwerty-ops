using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    public enum JobKind
    {
        /// <summary>Every N minutes.</summary>
        Interval,
        /// <summary>Once a day at a clock time (optionally only on some weekdays).</summary>
        Daily,
        /// <summary>Once, shortly after the app starts.</summary>
        Startup,
        /// <summary>A one-off reminder at a specific time (switches itself off afterwards).</summary>
        Once,
        /// <summary>When a given body gesture is recognised.</summary>
        Gesture,
        /// <summary>When someone steps in front of the Kinect after a gap.</summary>
        PersonEntered,
        /// <summary>When a file appears in a watched folder.</summary>
        FileDrop,
    }

    public sealed class AgentJob
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string Name = "New job";
        public bool Enabled;
        public JobKind Kind = JobKind.Interval;
        public int IntervalMinutes = 60;
        public string TimeOfDay = "07:30";            // Daily: HH:mm local time
        public DateTime? RunAt;                       // Once: the moment to fire
        public string Days = "";                      // Daily: "Mon,Tue,Fri" (empty = every day)
        public string Gesture = "";                   // Gesture: enum name, or "Any"
        public string WatchFolder = "";               // FileDrop
        public string Agent = "chief";
        public string Prompt = "";
        public bool Speak = true;
        public bool IgnoreQuietHours;
        public DateTime Created = DateTime.Now;
        public DateTime? LastRun;
        public string LastResult = "";

        public string Describe()
        {
            switch (Kind)
            {
                case JobKind.Interval: return "every " + IntervalMinutes + " min";
                case JobKind.Daily: return "daily at " + TimeOfDay + (string.IsNullOrWhiteSpace(Days) ? "" : " (" + Days + ")");
                case JobKind.Startup: return "at startup";
                case JobKind.Once: return "once at " + (RunAt.HasValue ? RunAt.Value.ToString("yyyy-MM-dd HH:mm") : "?");
                case JobKind.Gesture: return "on gesture " + (string.IsNullOrWhiteSpace(Gesture) ? "Any" : Gesture);
                case JobKind.PersonEntered: return "when someone arrives";
                case JobKind.FileDrop: return "when a file lands in " + WatchFolder;
            }
            return Kind.ToString();
        }

        public override string ToString() => (Enabled ? "[on]  " : "[off] ") + Name + " - " + Describe();
    }

    /// <summary>
    /// The agent's heartbeat. The "cron" half runs prompts on a schedule (a 7:30 morning briefing, an
    /// hourly health check by the tiny watchdog model, a nightly reflection that distils the day into
    /// memory); the "event" half runs them when something happens in the room (a gesture, a person
    /// arriving, a file dropped in a folder). Jobs are saved in <c>agent\jobs.json</c>.
    ///
    /// Every job is created switched off: nothing starts talking on its own until you enable it.
    /// </summary>
    public sealed class AgentScheduler
    {
        private static readonly Lazy<AgentScheduler> _lazy = new Lazy<AgentScheduler>(() => new AgentScheduler());
        public static AgentScheduler Instance => _lazy.Value;

        private readonly object _lock = new object();
        private List<AgentJob> _jobs;
        private Timer _timer;
        private int _ticking;
        private IAgentHost _host;
        private Func<AgentJob, string, Task<string>> _runner;
        private DateTime _startedAt;
        private bool _startupDone;
        private readonly Dictionary<string, DateTime> _lastEvent = new Dictionary<string, DateTime>();
        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();

        public event Action<AgentJob, string> JobFinished;
        public event Action JobsChanged;

        public bool IsRunning { get; private set; }

        // ---------------------------------------------------------------- persistence

        public List<AgentJob> Jobs
        {
            get
            {
                lock (_lock)
                {
                    if (_jobs == null) _jobs = Load();
                    return _jobs.ToList();
                }
            }
        }

        private static List<AgentJob> Load()
        {
            try
            {
                if (File.Exists(AgentPaths.Jobs))
                {
                    var list = MiniJson.Parse(File.ReadAllText(AgentPaths.Jobs)) as List<object>;
                    if (list != null)
                    {
                        var jobs = new List<AgentJob>();
                        foreach (var raw in list)
                        {
                            var j = FromJson(MiniJson.AsObject(raw));
                            if (j != null) jobs.Add(j);
                        }
                        return jobs;
                    }
                }
            }
            catch { /* corrupt file: fall back to the defaults below */ }

            var seeded = Defaults();
            try { SaveFile(seeded); } catch { }
            return seeded;
        }

        public static List<AgentJob> Defaults()
        {
            return new List<AgentJob>
            {
                new AgentJob
                {
                    Id = "morning", Name = "Morning briefing", Kind = JobKind.Daily, TimeOfDay = "07:30", Agent = "chief", Speak = true,
                    Prompt = "Give a friendly two-sentence good-morning briefing: the date, and anything worth knowing from memory. Keep it short.",
                },
                new AgentJob
                {
                    Id = "health", Name = "Health check", Kind = JobKind.Interval, IntervalMinutes = 60, Agent = "pulse", Speak = true,
                    Prompt = "Check the sensor and the AI services. If everything is fine reply exactly OK, otherwise name the problem in one sentence.",
                },
                new AgentJob
                {
                    Id = "reflect", Name = "Nightly reflection", Kind = JobKind.Daily, TimeOfDay = "23:30", Agent = "chief", Speak = false, IgnoreQuietHours = true,
                    Prompt = "Call log_today. Pick at most three durable facts about the user's preferences or routines that are worth keeping, " +
                             "save each with memory_remember, then reply OK. If nothing is worth keeping, just reply OK.",
                },
                new AgentJob
                {
                    Id = "greeter", Name = "Greet people who walk in", Kind = JobKind.PersonEntered, Agent = "chief", Speak = true,
                    Prompt = "Someone just stepped in front of the Kinect. Greet them with one short, friendly sentence.",
                },
                new AgentJob
                {
                    Id = "inbox", Name = "Summarise files dropped in the inbox folder", Kind = JobKind.FileDrop, Agent = "builder", Speak = false,
                    WatchFolder = Path.Combine(AgentPaths.Workspace, "inbox"),
                    Prompt = "A new file arrived in the workspace: {file}. Read it with file_read and reply with a one-sentence summary.",
                },
            };
        }

        private static AgentJob FromJson(Dictionary<string, object> o)
        {
            if (o == null) return null;
            var job = new AgentJob
            {
                Id = MiniJson.AsString(MiniJson.Get(o, "id")) ?? Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = MiniJson.AsString(MiniJson.Get(o, "name")) ?? "Job",
                Enabled = MiniJson.AsBool(MiniJson.Get(o, "enabled")),
                IntervalMinutes = Math.Max(1, MiniJson.AsInt(MiniJson.Get(o, "intervalMinutes"), 60)),
                TimeOfDay = MiniJson.AsString(MiniJson.Get(o, "timeOfDay")) ?? "07:30",
                Days = MiniJson.AsString(MiniJson.Get(o, "days")) ?? "",
                Gesture = MiniJson.AsString(MiniJson.Get(o, "gesture")) ?? "",
                WatchFolder = MiniJson.AsString(MiniJson.Get(o, "watchFolder")) ?? "",
                Agent = MiniJson.AsString(MiniJson.Get(o, "agent")) ?? "chief",
                Prompt = MiniJson.AsString(MiniJson.Get(o, "prompt")) ?? "",
                Speak = MiniJson.AsBool(MiniJson.Get(o, "speak"), true),
                IgnoreQuietHours = MiniJson.AsBool(MiniJson.Get(o, "ignoreQuietHours")),
                LastResult = MiniJson.AsString(MiniJson.Get(o, "lastResult")) ?? "",
            };

            JobKind kind;
            if (Enum.TryParse(MiniJson.AsString(MiniJson.Get(o, "kind")) ?? "", true, out kind)) job.Kind = kind;

            DateTime t;
            if (DateTime.TryParse(MiniJson.AsString(MiniJson.Get(o, "created")) ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) job.Created = t;
            if (DateTime.TryParse(MiniJson.AsString(MiniJson.Get(o, "lastRun")) ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) job.LastRun = t;
            if (DateTime.TryParse(MiniJson.AsString(MiniJson.Get(o, "runAt")) ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) job.RunAt = t;
            return job;
        }

        private static Dictionary<string, object> ToJson(AgentJob j) => MiniJson.Obj(
            "id", j.Id, "name", j.Name, "enabled", j.Enabled, "kind", j.Kind.ToString(), "intervalMinutes", j.IntervalMinutes,
            "timeOfDay", j.TimeOfDay, "days", j.Days, "gesture", j.Gesture, "watchFolder", j.WatchFolder, "agent", j.Agent,
            "prompt", j.Prompt, "speak", j.Speak, "ignoreQuietHours", j.IgnoreQuietHours,
            "created", j.Created.ToString("o", CultureInfo.InvariantCulture),
            "lastRun", j.LastRun.HasValue ? j.LastRun.Value.ToString("o", CultureInfo.InvariantCulture) : "",
            "runAt", j.RunAt.HasValue ? j.RunAt.Value.ToString("o", CultureInfo.InvariantCulture) : "",
            "lastResult", j.LastResult ?? "");

        private static void SaveFile(List<AgentJob> jobs)
        {
            File.WriteAllText(AgentPaths.Jobs, MiniJson.Serialize(jobs.Select(ToJson).Cast<object>().ToList()));
        }

        public void Reload()
        {
            lock (_lock) _jobs = null;
        }

        public void Save()
        {
            lock (_lock)
            {
                if (_jobs == null) return;
                try { SaveFile(_jobs); } catch { }
            }
            RebuildWatchers();
            var changed = JobsChanged;
            if (changed != null) changed();
        }

        public AgentJob Add(AgentJob job)
        {
            lock (_lock)
            {
                if (_jobs == null) _jobs = Load();
                _jobs.Add(job);
            }
            Save();
            return job;
        }

        public bool Remove(string idOrName)
        {
            bool removed;
            lock (_lock)
            {
                if (_jobs == null) _jobs = Load();
                removed = _jobs.RemoveAll(j => j.Id == idOrName || string.Equals(j.Name, idOrName, StringComparison.OrdinalIgnoreCase)) > 0;
            }
            if (removed) Save();
            return removed;
        }

        public AgentJob Find(string idOrName)
        {
            lock (_lock)
            {
                if (_jobs == null) _jobs = Load();
                return _jobs.FirstOrDefault(j => j.Id == idOrName || string.Equals(j.Name, idOrName, StringComparison.OrdinalIgnoreCase));
            }
        }

        // ---------------------------------------------------------------- due logic (pure, unit-tested)

        public static bool InQuietHours(DateTime now, string spec)
        {
            if (string.IsNullOrWhiteSpace(spec)) return false;
            var parts = spec.Split('-');
            TimeSpan from, to;
            if (parts.Length != 2 || !TimeSpan.TryParse(parts[0].Trim(), CultureInfo.InvariantCulture, out from) || !TimeSpan.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture, out to)) return false;

            var t = now.TimeOfDay;
            return from <= to ? (t >= from && t < to) : (t >= from || t < to);      // 22:00-07:00 wraps midnight
        }

        public static bool IsDue(AgentJob job, DateTime now)
        {
            if (!job.Enabled) return false;

            switch (job.Kind)
            {
                case JobKind.Interval:
                    return (now - (job.LastRun ?? job.Created)).TotalMinutes >= Math.Max(1, job.IntervalMinutes);

                case JobKind.Once:
                    return job.RunAt.HasValue && now >= job.RunAt.Value && !job.LastRun.HasValue;

                case JobKind.Daily:
                    TimeSpan at;
                    if (!TimeSpan.TryParse(job.TimeOfDay, CultureInfo.InvariantCulture, out at)) return false;
                    if (!DayMatches(job.Days, now.DayOfWeek)) return false;

                    DateTime scheduled = now.Date + at;
                    if (now < scheduled) return false;
                    if ((now - scheduled).TotalHours > 6) return false;                  // missed by hours: wait for tomorrow
                    return !job.LastRun.HasValue || job.LastRun.Value < scheduled;

                default:
                    return false;                                                         // event jobs are pushed, not polled
            }
        }

        private static bool DayMatches(string days, DayOfWeek day)
        {
            if (string.IsNullOrWhiteSpace(days)) return true;
            string abbr = day.ToString().Substring(0, 3);
            return days.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(d => d.Length >= 3 && string.Equals(d.Substring(0, 3), abbr, StringComparison.OrdinalIgnoreCase));
        }

        // ---------------------------------------------------------------- running

        /// <summary>Starts the heartbeat. <paramref name="runner"/> runs a job's prompt and returns the reply text.</summary>
        public void Start(IAgentHost host, Func<AgentJob, string, Task<string>> runner)
        {
            if (IsRunning) return;
            IsRunning = true;
            _host = host;
            _runner = runner;
            _startedAt = DateTime.Now;
            _startupDone = false;

            if (_host != null)
            {
                _host.GestureObserved += OnGesture;
                _host.PresenceChanged += OnPresence;
            }

            RebuildWatchers();
            _timer = new Timer(_ => Tick(DateTime.Now), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            if (_timer != null) { _timer.Dispose(); _timer = null; }
            if (_host != null)
            {
                _host.GestureObserved -= OnGesture;
                _host.PresenceChanged -= OnPresence;
            }
            DisposeWatchers();
        }

        /// <summary>One heartbeat. Public so tests can drive time.</summary>
        public void Tick(DateTime now)
        {
            if (!IsRunning) return;
            if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
            try
            {
                var due = new List<AgentJob>();
                foreach (var job in Jobs)
                {
                    if (job.Kind == JobKind.Startup && job.Enabled && !_startupDone && (now - _startedAt).TotalSeconds >= 10) due.Add(job);
                    else if (IsDue(job, now)) due.Add(job);
                }
                _startupDone = _startupDone || (now - _startedAt).TotalSeconds >= 10;

                foreach (var job in due) _ = FireAsync(job, job.Prompt);
            }
            finally { Interlocked.Exchange(ref _ticking, 0); }
        }

        public Task RunNowAsync(string idOrName)
        {
            var job = Find(idOrName);
            if (job == null) throw new ArgumentException("no such job: " + idOrName);
            return FireAsync(job, job.Prompt, true);
        }

        private async Task FireAsync(AgentJob job, string prompt, bool manual = false)
        {
            if (_runner == null) return;

            // Mark it first so a slow model can't make the next heartbeat start a second copy.
            lock (_lock) job.LastRun = DateTime.Now;

            string result;
            try
            {
                bool quiet = !job.IgnoreQuietHours && !manual && (job.Kind == JobKind.Interval || job.Kind == JobKind.Daily) &&
                             InQuietHours(DateTime.Now, AppConfig.Get(AppConfig.Keys.AiQuietHours, ""));
                result = await _runner(quiet ? CloneQuiet(job) : job, prompt).ConfigureAwait(false);
            }
            catch (Exception ex) { result = "failed: " + ex.Message; }

            lock (_lock)
            {
                job.LastResult = LlmClient.Clip(result ?? "", 300);
                if (job.Kind == JobKind.Once) job.Enabled = false;          // a reminder fires once
            }
            Save();
            var done = JobFinished;
            if (done != null) { try { done(job, result); } catch { } }
        }

        private static AgentJob CloneQuiet(AgentJob j)
        {
            var c = (AgentJob)ObjectCopy(j);
            c.Speak = false;
            return c;
        }

        private static object ObjectCopy(AgentJob j) => FromJson(ToJson(j));

        // ---------------------------------------------------------------- event triggers

        private bool Cooldown(string key, double seconds)
        {
            lock (_lock)
            {
                DateTime last;
                if (_lastEvent.TryGetValue(key, out last) && (DateTime.Now - last).TotalSeconds < seconds) return false;
                _lastEvent[key] = DateTime.Now;
                return true;
            }
        }

        private void OnGesture(string gesture, string side)
        {
            if ((DateTime.Now - ApprovalBroker.Instance.LastGestureResolvedAt).TotalSeconds < 1.5) return;   // it answered an approval prompt: not a trigger
            if (ApprovalBroker.Instance.Pending.Count > 0 && (gesture == "HandRaised" || gesture == "PushForward" || gesture == "SwipeLeft")) return;

            foreach (var job in Jobs.Where(j => j.Enabled && j.Kind == JobKind.Gesture))
            {
                if (!string.IsNullOrWhiteSpace(job.Gesture) && !string.Equals(job.Gesture, "Any", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(job.Gesture, gesture, StringComparison.OrdinalIgnoreCase)) continue;
                if (!Cooldown("g:" + job.Id, 5)) continue;

                string prompt = Fill(job.Prompt, "gesture", gesture, "side", side);
                _ = FireAsync(job, prompt);
            }
        }

        private void OnPresence(bool present)
        {
            if (!present) return;
            foreach (var job in Jobs.Where(j => j.Enabled && j.Kind == JobKind.PersonEntered))
            {
                if (!Cooldown("p:" + job.Id, 60)) continue;
                _ = FireAsync(job, Fill(job.Prompt));
            }
        }

        private static string Fill(string prompt, params string[] kv)
        {
            string p = (prompt ?? "").Replace("{time}", DateTime.Now.ToString("HH:mm"));
            for (int i = 0; i + 1 < kv.Length; i += 2) p = p.Replace("{" + kv[i] + "}", kv[i + 1]);
            return p;
        }

        private void RebuildWatchers()
        {
            if (!IsRunning) return;
            DisposeWatchers();

            foreach (var job in Jobs.Where(j => j.Enabled && j.Kind == JobKind.FileDrop && !string.IsNullOrWhiteSpace(j.WatchFolder)))
            {
                try
                {
                    Directory.CreateDirectory(job.WatchFolder);
                    var watcher = new FileSystemWatcher(job.WatchFolder) { EnableRaisingEvents = false };
                    string jobId = job.Id;
                    watcher.Created += async (s, e) =>
                    {
                        await Task.Delay(1500).ConfigureAwait(false);                // let the copy finish
                        var current = Find(jobId);
                        if (current == null || !current.Enabled) return;
                        if (!Cooldown("f:" + jobId + e.FullPath, 5)) return;
                        await FireAsync(current, Fill(current.Prompt, "file", e.FullPath)).ConfigureAwait(false);
                    };
                    watcher.EnableRaisingEvents = true;
                    lock (_lock) _watchers.Add(watcher);
                }
                catch { /* bad path: the job just never fires */ }
            }
        }

        private void DisposeWatchers()
        {
            lock (_lock)
            {
                foreach (var w in _watchers) { try { w.Dispose(); } catch { } }
                _watchers.Clear();
            }
        }
    }
}
