using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>How much the agent may do without asking.</summary>
    public enum Autonomy
    {
        /// <summary>Every action (anything that is not read-only) needs a yes.</summary>
        Ask,
        /// <summary>Reversible actions run; anything sensitive (typing, keys, JavaScript, files, network) asks. Default.</summary>
        Balanced,
        /// <summary>Nothing asks. Only for a dedicated, wiped machine you trust the agent on.</summary>
        Auto,
    }

    public sealed class ApprovalRequest
    {
        public string Id = Guid.NewGuid().ToString("N").Substring(0, 6);
        public string Agent = "";
        public string Tool = "";
        public string Summary = "";
        public ToolRisk Risk;
        public DateTime Created = DateTime.Now;
        public bool? Approved;                       // null = still waiting
        internal TaskCompletionSource<bool> Completion = new TaskCompletionSource<bool>();

        public override string ToString() => Summary;
    }

    /// <summary>
    /// Human-in-the-loop for the agent. When a tool call needs approval the request is parked here
    /// and shown on the Agent page - and, because this is a Kinect app, it can be answered with a
    /// body gesture: raise your <b>right hand</b> (or push forward) to approve, raise your
    /// <b>left hand</b> (or swipe left) to deny. Unanswered requests are denied after a timeout,
    /// so a forgotten prompt can never turn into an action.
    /// </summary>
    public sealed class ApprovalBroker
    {
        private static readonly Lazy<ApprovalBroker> _lazy = new Lazy<ApprovalBroker>(() => new ApprovalBroker());
        public static ApprovalBroker Instance => _lazy.Value;

        private readonly List<ApprovalRequest> _pending = new List<ApprovalRequest>();
        private readonly object _lock = new object();

        /// <summary>When a body gesture last answered an approval prompt (so the same gesture is not
        /// also treated as a trigger by gesture-driven jobs).</summary>
        public DateTime LastGestureResolvedAt { get; private set; } = DateTime.MinValue;

        public event Action<ApprovalRequest> Requested;
        public event Action<ApprovalRequest> Resolved;

        public static Autonomy CurrentAutonomy
        {
            get
            {
                Autonomy a;
                return Enum.TryParse(AppConfig.Get(AppConfig.Keys.AiAutonomy, "Balanced"), true, out a) ? a : Autonomy.Balanced;
            }
            set { AppConfig.Set(AppConfig.Keys.AiAutonomy, value.ToString()); }
        }

        /// <summary>The single place that decides whether a tool call needs a human yes.</summary>
        public static bool NeedsApproval(AiTool tool, Autonomy autonomy)
        {
            switch (tool.Risk)
            {
                case ToolRisk.Read: return false;
                case ToolRisk.Act: return autonomy == Autonomy.Ask;
                default: return autonomy != Autonomy.Auto;
            }
        }

        public List<ApprovalRequest> Pending
        {
            get { lock (_lock) return _pending.ToList(); }
        }

        public static string Describe(string agent, AiTool tool, Dictionary<string, object> args)
        {
            string a = MiniJson.Serialize(args ?? new Dictionary<string, object>());
            if (a.Length > 200) a = a.Substring(0, 200) + "...";
            return (string.IsNullOrEmpty(agent) ? "The agent" : agent) + " wants to run " + tool.Name + " " + a;
        }

        public async Task<bool> RequestAsync(string agent, AiTool tool, Dictionary<string, object> args, CancellationToken ct)
        {
            var request = new ApprovalRequest
            {
                Agent = agent ?? "",
                Tool = tool.Name,
                Risk = tool.Risk,
                Summary = Describe(agent, tool, args),
            };

            lock (_lock) _pending.Add(request);
            var handler = Requested;
            if (handler != null) { try { handler(request); } catch { /* a UI bug must not block the agent */ } }

            int seconds = Math.Max(5, AppConfig.GetInt(AppConfig.Keys.AiApprovalTimeoutSec, 30));
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(seconds));
                using (cts.Token.Register(() => Complete(request, false)))
                {
                    return await request.Completion.Task.ConfigureAwait(false);
                }
            }
        }

        private void Complete(ApprovalRequest request, bool approved)
        {
            lock (_lock)
            {
                if (request.Approved.HasValue) return;
                request.Approved = approved;
                _pending.Remove(request);
            }
            request.Completion.TrySetResult(approved);
            var handler = Resolved;
            if (handler != null) { try { handler(request); } catch { /* ignore */ } }
        }

        public bool Resolve(string id, bool approve)
        {
            ApprovalRequest request;
            lock (_lock) request = _pending.FirstOrDefault(r => r.Id == id);
            if (request == null) return false;
            Complete(request, approve);
            return true;
        }

        /// <summary>Answers the oldest waiting request (used by gestures and the "yes/no" buttons).</summary>
        public bool ResolveOldest(bool approve)
        {
            ApprovalRequest request;
            lock (_lock) request = _pending.OrderBy(r => r.Created).FirstOrDefault();
            if (request == null) return false;
            Complete(request, approve);
            return true;
        }

        /// <summary>Feeds a recognised gesture in. Returns true when it answered a request. A 1.5 s
        /// settle time stops the hand you were already waving from answering by accident.</summary>
        public bool HandleGesture(string gesture, string side)
        {
            ApprovalRequest oldest;
            lock (_lock) oldest = _pending.OrderBy(r => r.Created).FirstOrDefault();
            if (oldest == null) return false;
            if ((DateTime.Now - oldest.Created).TotalSeconds < 1.5) return false;

            bool right = string.Equals(side, "Right", StringComparison.OrdinalIgnoreCase);
            bool left = string.Equals(side, "Left", StringComparison.OrdinalIgnoreCase);

            bool? answer = null;
            if (gesture == "PushForward" || (gesture == "HandRaised" && right)) answer = true;
            else if (gesture == "SwipeLeft" || (gesture == "HandRaised" && left)) answer = false;
            if (answer == null) return false;

            LastGestureResolvedAt = DateTime.Now;
            return ResolveOldest(answer.Value);
        }

        public void DenyAll()
        {
            List<ApprovalRequest> all;
            lock (_lock) all = _pending.ToList();
            foreach (var r in all) Complete(r, false);
        }
    }
}
