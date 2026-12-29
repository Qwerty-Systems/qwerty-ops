using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// The one entry point to the agent team. The Agent page, the voice pipeline, the MCP/API
    /// servers and the scheduler all call <see cref="AskAsync"/> / <see cref="RunJobAsync"/>; the
    /// service decides how to answer it:
    /// <list type="number">
    /// <item>a plain command ("volume up", "open notepad") runs with <b>no model at all</b>;</item>
    /// <item>otherwise it picks a specialist (keywords first, the tiny Fast model if unsure);</item>
    /// <item>the specialist runs the tool loop with its own small tool set and model role;</item>
    /// <item>the exchange is kept in a short per-channel history and in the daily memory log.</item>
    /// </list>
    /// Only one model run happens at a time: on a small machine two 4B models loading at once is
    /// slower than taking turns.
    /// </summary>
    public sealed class AgentService
    {
        private static readonly Lazy<AgentService> _lazy = new Lazy<AgentService>(() => new AgentService());
        public static AgentService Instance => _lazy.Value;

        private readonly AgentRunner _runner = new AgentRunner();
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, List<ChatMessage>> _history = new Dictionary<string, List<ChatMessage>>();
        private readonly List<AgentEvent> _events = new List<AgentEvent>();
        private readonly object _lock = new object();
        private CancellationTokenSource _current;
        private bool _started;

        public event Action<AgentEvent> EventLogged;
        public event Action<AgentRunResult> RunFinished;

        public bool IsBusy { get; private set; }
        public AgentRunner Runner => _runner;

        /// <summary>Master switch + a configured Brain model.</summary>
        public bool IsEnabled => AppConfig.GetBool(AppConfig.Keys.AiEnabled, false) && ModelRoles.IsConfigured(AiRole.Brain);

        private AgentService()
        {
            _runner.Sink = e =>
            {
                lock (_lock)
                {
                    _events.Add(e);
                    while (_events.Count > 400) _events.RemoveAt(0);
                }
                var handler = EventLogged;
                if (handler != null) { try { handler(e); } catch { } }
            };
        }

        public List<AgentEvent> RecentEvents()
        {
            lock (_lock) return _events.ToList();
        }

        public void ClearHistory(string channel = null)
        {
            lock (_lock)
            {
                if (channel == null) _history.Clear(); else _history.Remove(channel);
            }
        }

        // ---------------------------------------------------------------- lifecycle

        /// <summary>Wires the agent to the application. Safe to call more than once.</summary>
        public void Start(IAgentHost host)
        {
            if (_started) return;
            _started = true;

            AgentHost.Current = host ?? new NullAgentHost();
            AgentCoreTools.DelegateHook = (agent, task) => DelegateAsync(agent, task).GetAwaiter().GetResult();
            AgentCoreTools.AskHook = text => AskAsync(text, "mcp", false, null, null, false, CancellationToken.None).GetAwaiter().GetResult().Text;

            AgentHost.Current.GestureObserved += OnGesture;
            AgentScheduler.Instance.Start(AgentHost.Current, RunJobAsync);
        }

        public void Stop()
        {
            if (!_started) return;
            _started = false;
            AgentScheduler.Instance.Stop();
            AgentHost.Current.GestureObserved -= OnGesture;
            Cancel();
            ApprovalBroker.Instance.DenyAll();
        }

        private void OnGesture(string gesture, string side)
        {
            ApprovalBroker.Instance.HandleGesture(gesture, side);
        }

        public void Cancel()
        {
            CancellationTokenSource cts;
            lock (_lock) cts = _current;
            if (cts != null) { try { cts.Cancel(); } catch { } }
            ApprovalBroker.Instance.DenyAll();
        }

        // ---------------------------------------------------------------- asking

        public Task<AgentRunResult> AskAsync(string text, string channel = "ui", bool speak = false, Action<AgentEvent> onEvent = null,
            Action<string> onPartial = null, bool interactive = true, CancellationToken ct = default(CancellationToken)) =>
            AskAsync(text, channel, speak, onEvent, onPartial, interactive, ct, null);

        /// <param name="forceAgent">Skip routing and use this specialist (the Agent page's agent picker).</param>
        public async Task<AgentRunResult> AskAsync(string text, string channel, bool speak, Action<AgentEvent> onEvent,
            Action<string> onPartial, bool interactive, CancellationToken ct, string forceAgent)
        {
            text = (text ?? "").Trim();
            var empty = new AgentRunResult { Success = false, Text = "" };
            if (text.Length == 0) return empty;

            if (!AppConfig.GetBool(AppConfig.Keys.AiEnabled, false))
            {
                empty.Text = "The AI assistant is switched off. Enable it on the Agent page.";
                return empty;
            }

            if (!await _gate.WaitAsync(TimeSpan.FromMinutes(3), ct).ConfigureAwait(false))
            {
                empty.Text = "I'm still busy with the previous request.";
                return empty;
            }

            IsBusy = true;
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_lock) _current = cts;

            try
            {
                var options = new AgentRunOptions { Channel = channel, Interactive = interactive, Speak = speak, OnEvent = onEvent, OnPartialText = onPartial };
                AgentRunResult result = null;

                // 1) no-model fast path
                if (forceAgent == null && AppConfig.GetBool(AppConfig.Keys.AiFastIntents, true))
                {
                    var fast = AgentRouter.MatchFast(text);
                    if (fast != null) result = await RunFastAsync(fast, text, options, cts.Token).ConfigureAwait(false);
                }

                // 2) the agent team
                if (result == null)
                {
                    if (!ModelRoles.IsConfigured(AiRole.Brain))
                    {
                        empty.Text = "No AI model is configured yet. Open the Agent page and install or pick a model.";
                        return empty;
                    }

                    AgentProfile profile = forceAgent != null
                        ? (AgentProfiles.ByName(forceAgent) ?? AgentProfiles.Chief)
                        : await AgentRouter.RouteAsync(text, cts.Token).ConfigureAwait(false);

                    result = await _runner.RunAsync(text, profile, HistoryFor(channel), options, cts.Token).ConfigureAwait(false);
                    if (result.Success) Remember(channel, text, result.Text);
                }

                Finish(result, text, channel, speak);
                return result;
            }
            catch (OperationCanceledException)
            {
                empty.Text = "Cancelled.";
                return empty;
            }
            finally
            {
                IsBusy = false;
                lock (_lock) { if (_current == cts) _current = null; }
                cts.Dispose();
                _gate.Release();
            }
        }

        private async Task<AgentRunResult> RunFastAsync(FastIntent fast, string text, AgentRunOptions options, CancellationToken ct)
        {
            var result = new AgentRunResult { Agent = "fast:" + fast.Rule, ModelUsed = "(no model)" };
            var clock = System.Diagnostics.Stopwatch.StartNew();

            string output = await _runner.ExecuteToolAsync(AgentProfiles.Hands, null, fast.Tool, fast.Args, options, result, ct).ConfigureAwait(false);
            bool failed = output.StartsWith("error:", StringComparison.Ordinal) || output.StartsWith("denied:", StringComparison.Ordinal);

            result.Success = !failed;
            result.Steps = 1;
            result.Elapsed = clock.Elapsed;
            result.Text = failed ? output : fast.Reply.Replace("{result}", output);
            return result;
        }

        private void Finish(AgentRunResult result, string input, string channel, bool speak)
        {
            if (AppConfig.GetBool(AppConfig.Keys.AiMemoryEnabled, true)) AgentMemory.Instance.AppendLog(channel, input, result.Text);

            if (speak && !string.IsNullOrWhiteSpace(result.Text))
            {
                try { AgentHost.Current.Speak(SpeechText(result.Text)); } catch { }
            }

            var handler = RunFinished;
            if (handler != null) { try { handler(result); } catch { } }
        }

        public static string SpeechText(string text)
        {
            string t = Regex.Replace(text ?? "", @"```.*?```", " ", RegexOptions.Singleline);
            t = Regex.Replace(t, @"https?://\S+", " link ");
            t = Regex.Replace(t, @"[*_#`>|]+", "");
            t = Regex.Replace(t, @"\s+", " ").Trim();
            return t.Length <= 420 ? t : t.Substring(0, 420);
        }

        // ---------------------------------------------------------------- history

        private List<ChatMessage> HistoryFor(string channel)
        {
            lock (_lock)
            {
                List<ChatMessage> list;
                return _history.TryGetValue(channel, out list) ? list.ToList() : new List<ChatMessage>();
            }
        }

        private void Remember(string channel, string user, string reply)
        {
            if (channel.StartsWith("job:", StringComparison.Ordinal)) return;       // scheduled runs are not a conversation
            lock (_lock)
            {
                List<ChatMessage> list;
                if (!_history.TryGetValue(channel, out list)) { list = new List<ChatMessage>(); _history[channel] = list; }
                list.Add(ChatMessage.User(user));
                list.Add(ChatMessage.Assistant(LlmClient.Clip(reply, 600)));
                while (list.Count > 8) list.RemoveAt(0);                              // four exchanges is plenty for a small context window
            }
        }

        // ---------------------------------------------------------------- delegation + jobs

        /// <summary>Called by the Chief's agent_delegate tool (already inside a run, so no gate).</summary>
        public async Task<string> DelegateAsync(string agentName, string task)
        {
            var context = ToolContext.Current;
            var profile = AgentProfiles.ByName(agentName);
            if (profile == null || profile == AgentProfiles.Chief) return "error: unknown specialist '" + agentName + "'. Choose hands, eyes, ledger or builder.";
            if (context.Depth >= 2) return "error: delegation is nested too deeply";

            var options = new AgentRunOptions
            {
                Channel = context.Channel, Interactive = context.Interactive, Depth = context.Depth + 1,
                UseMemory = false,
            };

            var result = await _runner.RunAsync(task, profile, null, options, context.Cancel).ConfigureAwait(false);
            return result.Success ? result.Text : "error: " + result.Text;
        }

        /// <summary>Executes a scheduled job. Unattended: anything needing approval is refused.</summary>
        public async Task<string> RunJobAsync(AgentJob job, string prompt)
        {
            var profile = AgentProfiles.ByName(job.Agent) ?? AgentProfiles.Chief;
            string channel = "job:" + job.Id;

            if (!AppConfig.GetBool(AppConfig.Keys.AiEnabled, false)) return "skipped: the AI assistant is switched off";
            if (!ModelRoles.IsConfigured(profile.Role) && !ModelRoles.IsConfigured(AiRole.Brain)) return "skipped: no model configured";
            if (!await _gate.WaitAsync(TimeSpan.FromMinutes(5)).ConfigureAwait(false)) return "skipped: busy";

            try
            {
                IsBusy = true;
                var options = new AgentRunOptions { Channel = channel, Interactive = false, Speak = false, Budget = TimeSpan.FromMinutes(3) };
                var result = await _runner.RunAsync(prompt, profile, null, options, CancellationToken.None).ConfigureAwait(false);

                string text = result.Text ?? "";
                if (AppConfig.GetBool(AppConfig.Keys.AiMemoryEnabled, true)) AgentMemory.Instance.AppendLog(channel, job.Name, text);

                // A watchdog that reports "OK" has nothing to say; only speak real news.
                bool allClear = result.Success && Regex.IsMatch(text.Trim(), @"^(ok|okay|all (good|clear)|nothing)\b", RegexOptions.IgnoreCase);
                if (job.Speak && result.Success && !allClear && !string.IsNullOrWhiteSpace(text))
                {
                    try { AgentHost.Current.Speak(SpeechText(text)); } catch { }
                }

                var handler = RunFinished;
                if (handler != null) { try { handler(result); } catch { } }
                return text;
            }
            finally
            {
                IsBusy = false;
                _gate.Release();
            }
        }
    }
}
