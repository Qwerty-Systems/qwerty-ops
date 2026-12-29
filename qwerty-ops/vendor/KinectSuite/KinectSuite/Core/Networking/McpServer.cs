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
    /// A minimal <a href="https://modelcontextprotocol.io">Model Context Protocol</a> server over plain
    /// HTTP POST (JSON-RPC 2.0), so an MCP client (Claude Desktop / Claude Code with an HTTP connector,
    /// or anything else) can query Kinect Suite's live state, run read-only SQL over your score history,
    /// drive the PC, and hand free-form tasks to the local AI agent team (<c>agent_ask</c>).
    ///
    /// The protocol logic lives in <see cref="Ai.McpProtocol"/> (testable without sockets); this class
    /// is only the HTTP listener. Transport: POST to <c>http://localhost:{port}/mcp</c> (default 8789).
    ///
    /// <b>Honesty about scope:</b> hand-rolled request/response HTTP, no SSE/session negotiation, so it
    /// suits simple HTTP-transport MCP clients rather than being a certified implementation.
    ///
    /// <b>Security:</b> localhost-only listener; browser requests from other sites are refused (Origin and
    /// Host checks, no CORS headers); every tool that is not read-only needs the bearer token from the
    /// Integrations page; and PC-control tools additionally need the master switch and pass the same
    /// on-screen approval policy as the agent.
    /// </summary>
    public class McpServer
    {
        private HttpListener _listener;
        private CancellationTokenSource _cts;

        public bool IsRunning { get; private set; }
        public int Port { get; private set; }
        public event EventHandler<string> StartError;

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
                    $"netsh http add urlacl url=http://localhost:{port}/ user=Everyone)");
                return false;
            }

            _cts = new CancellationTokenSource();
            IsRunning = true;
            _ = Task.Run(AcceptLoop);
            return true;
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            _cts?.Cancel();
            try { _listener?.Stop(); _listener?.Close(); } catch { /* ignore */ }
            _listener = null;
        }

        private async Task AcceptLoop()
        {
            while (IsRunning && _listener != null && _listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { break; }
                _ = Task.Run(() => HandleRequest(ctx));
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            try
            {
                string body;
                using (var reader = new System.IO.StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                    body = reader.ReadToEnd();

                var result = Ai.McpProtocol.Handle(
                    ctx.Request.HttpMethod,
                    ctx.Request.Headers["Host"],
                    ctx.Request.Headers["Origin"],
                    ctx.Request.Headers["Authorization"],
                    ctx.Request.Headers["X-Kinect-Token"],
                    body, Port);

                if (result.Allow != null) ctx.Response.Headers.Add("Allow", result.Allow);
                WriteJson(ctx, result.Status, result.Body);
            }
            catch (Exception ex)
            {
                try { WriteJson(ctx, 500, "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32603,\"message\":\"" + MiniJson.Escape(ex.Message) + "\"}}"); }
                catch { /* client gone */ }
            }
        }

        private static void WriteJson(HttpListenerContext ctx, int statusCode, string json)
        {
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(json ?? "");
            ctx.Response.ContentLength64 = bytes.Length;
            if (bytes.Length > 0) ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            try { ctx.Response.OutputStream.Close(); } catch { /* ignore */ }
        }
    }
}
