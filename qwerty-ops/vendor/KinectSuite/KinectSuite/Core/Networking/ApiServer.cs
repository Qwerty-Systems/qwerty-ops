using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KinectSuite.Core.Networking
{
    /// <summary>
    /// A tiny local HTTP API (built on <see cref="HttpListener"/>, no web framework
    /// dependency) that exposes live Kinect data to anything on your network that can
    /// make an HTTP request - a Python script, a Node-RED flow, a phone browser, curl,
    /// whatever. This is the lowest-friction integration point in the suite: no ROS, no
    /// message broker, just plain JSON over HTTP.
    ///
    /// Endpoints:
    ///   GET  /api/status          -> {"sensorConnected": bool, "eventBusRunning": bool}
    ///   GET  /api/skeleton        -> latest SkeletonSnapshot as JSON, or 204 if none yet
    ///   GET  /api/gestures/recent -> JSON array of the last ~50 recognized gestures
    ///   GET  /api/match/latest    -> most recent local MatchResult as JSON, or 204 if none yet.
    ///                                Used by Core.Multiplayer.TeamMatchClient so a paired
    ///                                KinectSuite instance can read this PC's last 1v1
    ///                                result and combine it into a Team A vs Team B score -
    ///                                see docs/MULTIPLAYER.md.
    ///
    /// NOTE: HttpListener requires either running as Administrator, or a one-time URL ACL
    /// reservation (`netsh http add urlacl url=http://+:PORT/ user=Everyone`) to bind
    /// without elevation - see docs/SETUP.md. If binding fails, <see cref="StartError"/> fires
    /// with a human-readable explanation instead of crashing the app.
    /// </summary>
    public class ApiServer
    {
        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private SkeletonSnapshot _lastSnapshot;
        private Multiplayer.MatchResult _lastMatchResult;
        private readonly List<GestureEventArgs> _recentGestures = new List<GestureEventArgs>();
        private readonly object _lock = new object();

        public bool IsRunning { get; private set; }
        public int Port { get; private set; }

        public event EventHandler<string> StartError;

        /// <summary>Called by a game page when a local match (Solo/1v1/Team) finishes, so
        /// a paired instance's <see cref="Multiplayer.TeamMatchClient"/> can fetch it via
        /// GET /api/match/latest. Safe to call whether or not the server is running -
        /// it just won't be reachable remotely until it's started from Integrations.</summary>
        public void PublishMatchResult(Multiplayer.MatchResult result)
        {
            lock (_lock) _lastMatchResult = result;
        }

        /// <summary>Same data as GET /api/skeleton, exposed as a direct call so
        /// <see cref="McpServer"/> can reuse it without an extra HTTP round-trip to
        /// itself. Null if no skeleton frame has arrived yet.</summary>
        public string GetLatestSkeletonJson()
        {
            lock (_lock) return _lastSnapshot?.ToJson();
        }

        /// <summary>Same data as GET /api/gestures/recent, exposed as a direct call for
        /// <see cref="McpServer"/>.</summary>
        public string GetRecentGesturesJson()
        {
            lock (_lock)
                return "[" + string.Join(",", _recentGestures.Select(g =>
                    $"{{\"type\":\"{g.Type}\",\"side\":\"{g.Side}\",\"trackingId\":{g.SkeletonTrackingId},\"timestamp\":\"{g.Timestamp:o}\"}}")) + "]";
        }

        public bool Start(int port)
        {
            if (IsRunning) return true;
            Port = port;

            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://localhost:{port}/");
                _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                _listener.Start();
            }
            catch (Exception ex)
            {
                StartError?.Invoke(this, $"Could not bind port {port}: {ex.Message} " +
                    "(try running as Administrator, or reserve the URL once via: " +
                    $"netsh http add urlacl url=http://+:{port}/ user=Everyone)");
                return false;
            }

            _cts = new CancellationTokenSource();
            IsRunning = true;

            EventBus.Instance.SkeletonSnapshotReady += OnSnapshot;
            EventBus.Instance.GestureBroadcast += OnGesture;

            _ = Task.Run(AcceptLoop);
            return true;
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;

            EventBus.Instance.SkeletonSnapshotReady -= OnSnapshot;
            EventBus.Instance.GestureBroadcast -= OnGesture;

            _cts?.Cancel();
            try { _listener?.Stop(); _listener?.Close(); } catch { /* ignore */ }
            _listener = null;
        }

        private void OnSnapshot(object sender, SkeletonSnapshot snapshot)
        {
            lock (_lock) _lastSnapshot = snapshot;
        }

        private void OnGesture(object sender, GestureEventArgs gesture)
        {
            lock (_lock)
            {
                _recentGestures.Insert(0, gesture);
                if (_recentGestures.Count > 50) _recentGestures.RemoveAt(_recentGestures.Count - 1);
            }
        }

        private async Task AcceptLoop()
        {
            while (IsRunning && _listener != null && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch
                {
                    break; // listener stopped
                }
                _ = Task.Run(() => HandleRequest(ctx));
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            try
            {
                string path = ctx.Request.Url.AbsolutePath.TrimEnd('/');
                string json;
                int statusCode = 200;

                // The read-only GET endpoints are meant for browser dashboards and other PCs, so they keep
                // their open CORS header. The agent webhook below is an action endpoint and gets none.
                if (path != "/api/agent/ask") ctx.Response.Headers.Add("Access-Control-Allow-Origin", "*");

                switch (path)
                {
                    case "/api/status":
                        json = $"{{\"sensorConnected\":{KinectManager.Instance.IsRunning.ToString().ToLowerInvariant()},\"eventBusRunning\":{EventBus.Instance.IsRunning.ToString().ToLowerInvariant()}}}";
                        break;

                    case "/api/skeleton":
                        lock (_lock)
                        {
                            if (_lastSnapshot == null) { json = ""; statusCode = 204; }
                            else json = _lastSnapshot.ToJson();
                        }
                        break;

                    case "/api/gestures/recent":
                        lock (_lock)
                        {
                            json = "[" + string.Join(",", _recentGestures.Select(g =>
                                $"{{\"type\":\"{g.Type}\",\"side\":\"{g.Side}\",\"trackingId\":{g.SkeletonTrackingId},\"timestamp\":\"{g.Timestamp:o}\"}}")) + "]";
                        }
                        break;

                    case "/api/match/latest":
                        lock (_lock)
                        {
                            if (_lastMatchResult == null) { json = ""; statusCode = 204; }
                            else json = _lastMatchResult.ToJson();
                        }
                        break;

                    case "/api/agent/ask":
                        // POST {"task":"..."} with "Authorization: Bearer <token>" - runs the local AI agent team
                        // unattended (anything needing on-screen approval is refused). For webhooks, scripts, Node-RED.
                        if (!string.Equals(ctx.Request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                        { json = "{\"error\":\"POST {\\\"task\\\":\\\"...\\\"}\"}"; statusCode = 405; }
                        else if (!Ai.McpProtocol.OriginAllowed(ctx.Request.Headers["Origin"]))
                        { json = "{\"error\":\"forbidden origin\"}"; statusCode = 403; }
                        else if (!Ai.McpProtocol.TokenValid(ctx.Request.Headers["Authorization"], ctx.Request.Headers["X-Kinect-Token"]))
                        { json = "{\"error\":\"missing or wrong bearer token (see the Integrations page)\"}"; statusCode = 401; }
                        else
                        {
                            string body;
                            using (var reader = new System.IO.StreamReader(ctx.Request.InputStream, Encoding.UTF8)) body = reader.ReadToEnd();
                            string task = MiniJson.AsString(MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(body)), "task"));
                            if (string.IsNullOrWhiteSpace(task)) { json = "{\"error\":\"task is required\"}"; statusCode = 400; }
                            else
                            {
                                var answer = Ai.AgentService.Instance.AskAsync(task, "api", false, null, null, false, CancellationToken.None).GetAwaiter().GetResult();
                                json = MiniJson.Serialize(MiniJson.Obj("ok", answer.Success, "text", answer.Text, "agent", answer.Agent, "model", answer.ModelUsed, "steps", answer.Steps));
                            }
                        }
                        break;

                    default:
                        json = "{\"error\":\"not found\",\"endpoints\":[\"/api/status\",\"/api/skeleton\",\"/api/gestures/recent\",\"/api/match/latest\",\"/api/agent/ask (POST)\"]}";
                        statusCode = 404;
                        break;
                }

                ctx.Response.StatusCode = statusCode;
                ctx.Response.ContentType = "application/json";
                var bytes = Encoding.UTF8.GetBytes(json);
                ctx.Response.ContentLength64 = bytes.Length;
                ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            }
            catch { /* client disconnected mid-response etc - not fatal */ }
            finally
            {
                try { ctx.Response.OutputStream.Close(); } catch { /* ignore */ }
            }
        }
    }
}
