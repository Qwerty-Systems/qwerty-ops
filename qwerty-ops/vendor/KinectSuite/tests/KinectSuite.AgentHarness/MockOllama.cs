using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Harness
{
    /// <summary>What the scripted "model" says back.</summary>
    public sealed class MockReply
    {
        public string Content = "";
        public string ToolName;
        public Dictionary<string, object> ToolArgs;
        public int Status = 200;
        public string ErrorBody;

        public static MockReply Text(string t) => new MockReply { Content = t };
        public static MockReply Tool(string name, params object[] kv) => new MockReply { ToolName = name, ToolArgs = MiniJson.Obj(kv) };
        public static MockReply Error(int status, string message) => new MockReply { Status = status, ErrorBody = "{\"error\":\"" + message + "\"}" };
    }

    public sealed class MockRequest
    {
        public string Path = "";
        public string Method = "";
        public string Raw = "";
        public Dictionary<string, object> Body = new Dictionary<string, object>();

        public string Model => MiniJson.AsString(MiniJson.Get(Body, "model")) ?? "";
        public bool HasTools => MiniJson.Get(Body, "tools") is List<object>;
        public bool JsonMode => MiniJson.Get(Body, "response_format") != null;
        public bool Stream => MiniJson.AsBool(MiniJson.Get(Body, "stream"));
        public List<object> Messages => MiniJson.Get(Body, "messages") as List<object> ?? new List<object>();

        public string System
        {
            get
            {
                foreach (var m in Messages) { var o = MiniJson.AsObject(m); if (MiniJson.AsString(MiniJson.Get(o, "role")) == "system") return MiniJson.Get(o, "content") as string ?? ""; }
                return "";
            }
        }

        public string LastUser
        {
            get
            {
                for (int i = Messages.Count - 1; i >= 0; i--)
                {
                    var o = MiniJson.AsObject(Messages[i]);
                    if (MiniJson.AsString(MiniJson.Get(o, "role")) == "user") return MiniJson.Get(o, "content") as string ?? MiniJson.Serialize(MiniJson.Get(o, "content"));
                }
                return "";
            }
        }

        public int ToolMessages => Messages.Count(m => MiniJson.AsString(MiniJson.Get(MiniJson.AsObject(m), "role")) == "tool");
        public string LastToolOutput
        {
            get
            {
                for (int i = Messages.Count - 1; i >= 0; i--)
                {
                    var o = MiniJson.AsObject(Messages[i]);
                    if (MiniJson.AsString(MiniJson.Get(o, "role")) == "tool") return MiniJson.Get(o, "content") as string ?? "";
                }
                return "";
            }
        }
    }

    /// <summary>A tiny stand-in for Ollama / an OpenAI-compatible server, driven by test callbacks.</summary>
    public sealed class MockOllama : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        public readonly int Port;
        public readonly List<MockRequest> Log = new List<MockRequest>();
        private readonly object _lock = new object();

        public Func<MockRequest, MockReply> Chat = r => MockReply.Text("ok");
        public Func<MockRequest, List<float[]>> Embed;                       // null => 404
        public List<string> InstalledModels = new List<string> { "qwen3:1.7b", "moondream:latest" };
        public Func<MockRequest, string> Whisper = r => "{\"text\":\" hello world\"}";
        public string PageHtml = "<html><body><script>x()</script><h1>Hello</h1><p>World &amp; co</p></body></html>";

        public string BaseUrl => "http://127.0.0.1:" + Port + "/v1";
        public string Root => "http://127.0.0.1:" + Port;

        public MockOllama()
        {
            Port = FreePort();
            _listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            _listener.Start();
            Task.Run(Loop);
        }

        private static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        public List<MockRequest> Requests(string path)
        {
            lock (_lock) return Log.Where(r => r.Path == path).ToList();
        }

        public void ClearLog() { lock (_lock) Log.Clear(); }

        private async Task Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); }
                catch { break; }
                var captured = ctx;
                _ = Task.Run(() => Handle(captured));
            }
        }

        private void Handle(HttpListenerContext ctx)
        {
            try
            {
                string raw;
                using (var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8)) raw = reader.ReadToEnd();
                var req = new MockRequest { Path = ctx.Request.Url.AbsolutePath, Method = ctx.Request.HttpMethod, Raw = raw };
                if (ctx.Request.ContentType != null && ctx.Request.ContentType.Contains("json"))
                    req.Body = MiniJson.AsObject(MiniJson.Parse(raw)) ?? new Dictionary<string, object>();
                lock (_lock) Log.Add(req);

                switch (req.Path)
                {
                    case "/v1/chat/completions": HandleChat(ctx, req); break;
                    case "/v1/embeddings": HandleEmbed(ctx, req, false); break;
                    case "/api/embed": HandleEmbed(ctx, req, true); break;
                    case "/api/version": Write(ctx, 200, "{\"version\":\"0.99.0\"}"); break;
                    case "/api/tags":
                        Write(ctx, 200, MiniJson.Serialize(MiniJson.Obj("models", InstalledModels.Select(m => (object)MiniJson.Obj(
                            "name", m, "size", 1500000000L, "details", MiniJson.Obj("parameter_size", "1.7B", "quantization_level", "Q4_K_M", "family", "qwen3"))).ToList())));
                        break;
                    case "/api/ps": Write(ctx, 200, "{\"models\":[{\"name\":\"qwen3:1.7b\",\"size\":2000000000,\"size_vram\":0,\"expires_at\":\"soon\"}]}"); break;
                    case "/api/pull":
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/x-ndjson";
                        WriteRaw(ctx, "{\"status\":\"pulling manifest\"}\n{\"status\":\"downloading\",\"total\":1000,\"completed\":250}\n{\"status\":\"downloading\",\"total\":1000,\"completed\":1000}\n{\"status\":\"success\"}\n");
                        break;
                    case "/api/delete": InstalledModels.RemoveAll(m => m == (MiniJson.AsString(MiniJson.Get(req.Body, "model")) ?? "")); Write(ctx, 200, "{}"); break;
                    case "/api/generate": Write(ctx, 200, "{\"done\":true}"); break;
                    case "/inference": Write(ctx, 200, Whisper(req)); break;
                    case "/page": ctx.Response.ContentType = "text/html"; WriteRaw(ctx, PageHtml); break;
                    default: Write(ctx, 404, "{\"error\":\"not found\"}"); break;
                }
            }
            catch { try { ctx.Response.Abort(); } catch { } }
        }

        private void HandleEmbed(HttpListenerContext ctx, MockRequest req, bool native)
        {
            if (Embed == null) { Write(ctx, 404, "{\"error\":\"model not found\"}"); return; }
            List<float[]> vecs;
            try { vecs = Embed(req); }
            catch (Exception ex) { Write(ctx, 500, "{\"error\":\"" + ex.Message + "\"}"); return; }

            if (native)
                Write(ctx, 200, MiniJson.Serialize(MiniJson.Obj("embeddings", vecs.Select(v => (object)v.Select(f => (object)f).ToList()).ToList())));
            else
                Write(ctx, 200, MiniJson.Serialize(MiniJson.Obj("data", vecs.Select(v => (object)MiniJson.Obj("embedding", v.Select(f => (object)f).ToList())).ToList())));
        }

        private void HandleChat(HttpListenerContext ctx, MockRequest req)
        {
            MockReply reply;
            try { reply = Chat(req); }
            catch (Exception ex) { reply = MockReply.Error(500, "mock handler threw: " + ex.Message); }

            if (reply.Status != 200) { Write(ctx, reply.Status, reply.ErrorBody ?? "{}"); return; }

            object toolCalls = null;
            if (reply.ToolName != null)
                toolCalls = new List<object> { MiniJson.Obj("id", "call_" + Guid.NewGuid().ToString("N").Substring(0, 6), "type", "function",
                    "function", MiniJson.Obj("name", reply.ToolName, "arguments", MiniJson.Serialize(reply.ToolArgs ?? new Dictionary<string, object>()))) };

            if (!req.Stream)
            {
                var message = MiniJson.Obj("role", "assistant", "content", reply.Content);
                if (toolCalls != null) message["tool_calls"] = toolCalls;
                Write(ctx, 200, MiniJson.Serialize(MiniJson.Obj("id", "x", "model", req.Model,
                    "choices", new List<object> { MiniJson.Obj("index", 0, "message", message, "finish_reason", "stop") },
                    "usage", MiniJson.Obj("prompt_tokens", 11, "completion_tokens", 7))));
                return;
            }

            // Streaming: split content into pieces; tool call arguments are streamed in two fragments.
            var sb = new StringBuilder();
            string content = reply.Content ?? "";
            for (int i = 0; i < content.Length; i += 4)
                sb.Append("data: ").Append(MiniJson.Serialize(MiniJson.Obj("model", req.Model, "choices", new List<object> { MiniJson.Obj("index", 0, "delta", MiniJson.Obj("content", content.Substring(i, Math.Min(4, content.Length - i)))) }))).Append("\n\n");

            if (reply.ToolName != null)
            {
                string args = MiniJson.Serialize(reply.ToolArgs ?? new Dictionary<string, object>());
                int cut = Math.Max(1, args.Length / 2);
                sb.Append("data: ").Append(MiniJson.Serialize(MiniJson.Obj("choices", new List<object> { MiniJson.Obj("index", 0, "delta", MiniJson.Obj("tool_calls", new List<object> {
                    MiniJson.Obj("index", 0, "id", "call_s1", "type", "function", "function", MiniJson.Obj("name", reply.ToolName, "arguments", args.Substring(0, cut))) })) }))).Append("\n\n");
                sb.Append("data: ").Append(MiniJson.Serialize(MiniJson.Obj("choices", new List<object> { MiniJson.Obj("index", 0, "delta", MiniJson.Obj("tool_calls", new List<object> {
                    MiniJson.Obj("index", 0, "function", MiniJson.Obj("arguments", args.Substring(cut))) })) }))).Append("\n\n");
            }
            sb.Append("data: ").Append(MiniJson.Serialize(MiniJson.Obj("choices", new List<object> { MiniJson.Obj("index", 0, "delta", MiniJson.Obj(), "finish_reason", "stop") }, "usage", MiniJson.Obj("prompt_tokens", 5, "completion_tokens", 3)))).Append("\n\n");
            sb.Append("data: [DONE]\n\n");

            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/event-stream";
            WriteRaw(ctx, sb.ToString());
        }

        private static void Write(HttpListenerContext ctx, int status, string json)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            WriteRaw(ctx, json);
        }

        private static void WriteRaw(HttpListenerContext ctx, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
            ctx.Response.OutputStream.Close();
        }

        public void Dispose()
        {
            try { _listener.Stop(); _listener.Close(); } catch { }
        }
    }
}
