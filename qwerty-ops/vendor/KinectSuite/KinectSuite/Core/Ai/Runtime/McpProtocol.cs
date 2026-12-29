using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    public sealed class McpHttpResult
    {
        public int Status = 200;
        public string Body = "";
        public string Allow;
    }

    /// <summary>
    /// The Model Context Protocol request handling, separate from the HTTP listener so it can be
    /// tested without sockets or Windows. Security model (the old server had none of this - it sent
    /// <c>Access-Control-Allow-Origin: *</c> and would execute any POST, so any web page you visited
    /// could have called a tool):
    /// <list type="bullet">
    /// <item>no CORS headers at all, and requests whose <c>Origin</c> is not localhost are refused (browsers always send it);</item>
    /// <item>the <c>Host</c> header must be localhost:port (stops DNS-rebinding);</item>
    /// <item>every tool that is not read-only needs <c>Authorization: Bearer &lt;token&gt;</c>;</item>
    /// <item>those tools also pass the normal approval policy - a remote caller cannot raise its own autonomy.</item>
    /// </list>
    /// </summary>
    public static class McpProtocol
    {
        public const string Version = "2.0";

        /// <summary>Old tool names kept so existing MCP client configurations keep working.</summary>
        public static readonly Dictionary<string, string> LegacyNames = new Dictionary<string, string>
        {
            { "get_status", "kinect_status" },
            { "get_skeleton_snapshot", "kinect_skeleton" },
            { "get_recent_gestures", "kinect_gestures" },
            { "get_achievements_summary", "achievements_summary" },
            { "get_leaderboard", "leaderboard" },
            { "run_sql_query", "data_query" },
        };

        private static readonly string[] SupportedVersions = { "2025-06-18", "2025-03-26", "2024-11-05" };

        // ------------------------------------------------------------------ guards

        private static bool IsLocalHostName(string host) =>
            host == "localhost" || host == "127.0.0.1" || host == "[::1]" || host == "::1";

        public static bool HostAllowed(string hostHeader, int port)
        {
            if (string.IsNullOrWhiteSpace(hostHeader)) return false;
            string h = hostHeader.Trim().ToLowerInvariant();
            int colon = h.LastIndexOf(':');
            string name = h, p = "";
            if (colon > 0 && !h.EndsWith("]")) { name = h.Substring(0, colon); p = h.Substring(colon + 1); }
            if (!IsLocalHostName(name)) return false;
            return p.Length == 0 || p == port.ToString();
        }

        public static bool OriginAllowed(string origin)
        {
            if (string.IsNullOrWhiteSpace(origin)) return true;                // non-browser clients send none
            Uri uri;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out uri)) return false;
            return IsLocalHostName(uri.Host.ToLowerInvariant());
        }

        /// <summary>Constant-time comparison of the presented bearer token with the local token.</summary>
        public static bool TokenValid(string authorizationHeader, string xTokenHeader)
        {
            string presented = null;
            if (!string.IsNullOrWhiteSpace(authorizationHeader) && authorizationHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                presented = authorizationHeader.Substring(7).Trim();
            else if (!string.IsNullOrWhiteSpace(xTokenHeader)) presented = xTokenHeader.Trim();
            if (string.IsNullOrEmpty(presented)) return false;

            string expected = AppConfig.LocalAuthToken;
            if (presented.Length != expected.Length) return false;
            int diff = 0;
            for (int i = 0; i < expected.Length; i++) diff |= presented[i] ^ expected[i];
            return diff == 0;
        }

        // ------------------------------------------------------------------ entry point

        public static McpHttpResult Handle(string httpMethod, string hostHeader, string originHeader, string authHeader, string xTokenHeader, string body, int port)
        {
            if (!HostAllowed(hostHeader, port)) return new McpHttpResult { Status = 403, Body = "{\"error\":\"forbidden host\"}" };
            if (!OriginAllowed(originHeader)) return new McpHttpResult { Status = 403, Body = "{\"error\":\"forbidden origin\"}" };
            if (!string.Equals(httpMethod, "POST", StringComparison.OrdinalIgnoreCase))
                return new McpHttpResult { Status = 405, Body = "{\"error\":\"POST a JSON-RPC 2.0 request\"}", Allow = "POST" };

            object id = null;
            try
            {
                var parsed = MiniJson.Parse(body);
                if (parsed is List<object>) return Error(null, -32600, "batch requests are not supported");
                var request = MiniJson.AsObject(parsed);
                if (request == null || request.Count == 0) return Error(null, -32700, "parse error: expected a JSON object");

                id = MiniJson.Get(request, "id");
                string method = MiniJson.AsString(MiniJson.Get(request, "method")) ?? "";
                var args = MiniJson.AsObject(MiniJson.Get(request, "params")) ?? new Dictionary<string, object>();

                if (id == null && method.StartsWith("notifications/", StringComparison.Ordinal))
                    return new McpHttpResult { Status = 202, Body = "" };                       // no body for notifications

                bool authorized = TokenValid(authHeader, xTokenHeader);

                switch (method)
                {
                    case "initialize": return Result(id, Initialize(args));
                    case "ping": return Result(id, "{}");
                    case "tools/list": return Result(id, ToolsList());
                    case "resources/list": return Result(id, "{\"resources\":[]}");
                    case "prompts/list": return Result(id, "{\"prompts\":[]}");
                    case "tools/call": return CallTool(id, args, authorized);
                    default: return Error(id, -32601, "Unknown method '" + method + "'. Supported: initialize, ping, tools/list, tools/call.");
                }
            }
            catch (Exception ex)
            {
                return Error(id, -32603, "internal error: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ methods

        private static string Initialize(Dictionary<string, object> args)
        {
            string asked = MiniJson.AsString(MiniJson.Get(args, "protocolVersion"));
            string version = SupportedVersions.Contains(asked) ? asked : SupportedVersions[SupportedVersions.Length - 1];
            return MiniJson.Serialize(MiniJson.Obj(
                "protocolVersion", version,
                "capabilities", MiniJson.Obj("tools", MiniJson.Obj("listChanged", false)),
                "serverInfo", MiniJson.Obj("name", "kinect-suite", "version", Version),
                "instructions", "Kinect Suite: live Kinect state, scores and fitness data, PC/browser control, and a local AI agent team (agent_ask). " +
                                "Tools that act on the PC need the bearer token shown on the Integrations page and may ask for approval on screen."));
        }

        private static Dictionary<string, object> Describe(AiTool tool, string overrideName = null)
        {
            var d = tool.ToMcpTool();
            if (overrideName != null) d["name"] = overrideName;
            d["annotations"] = MiniJson.Obj(
                "readOnlyHint", tool.Risk == ToolRisk.Read,
                "destructiveHint", tool.Risk == ToolRisk.Sensitive,
                "openWorldHint", tool.Untrusted);
            return d;
        }

        private static string ToolsList()
        {
            var all = ToolHub.All.Where(t => t.Group != "mcp-hidden" && (!t.GatedByControlSwitch || ToolHub.ControlToolsEnabled)).ToList();
            var list = all.Select(t => (object)Describe(t)).ToList();
            foreach (var kv in LegacyNames)
            {
                var target = all.FirstOrDefault(t => t.Name == kv.Value);
                if (target != null) list.Add(Describe(target, kv.Key));
            }
            return MiniJson.Serialize(MiniJson.Obj("tools", list));
        }

        private static McpHttpResult CallTool(object id, Dictionary<string, object> args, bool authorized)
        {
            string name = MiniJson.AsString(MiniJson.Get(args, "name"));
            var arguments = MiniJson.AsObject(MiniJson.Get(args, "arguments")) ?? new Dictionary<string, object>();
            if (string.IsNullOrWhiteSpace(name)) return Error(id, -32602, "params.name is required");

            string canonical = LegacyNames.ContainsKey(name) ? LegacyNames[name] : name;
            var tool = ToolHub.Find(canonical);
            if (tool == null) return Error(id, -32602, "Unknown tool '" + name + "'. Call tools/list for the available set.");

            if (tool.GatedByControlSwitch && !ToolHub.ControlToolsEnabled)
                return ToolResult(id, "'" + name + "' is a control tool and control tools are switched off (Integrations page > Allow Windows/Chrome control tools).", true);

            if (tool.Risk != ToolRisk.Read && !authorized)
            {
                AuditLog.Write("mcp", "mcp", tool.Name, arguments, "unauthorized", 0, "missing or wrong bearer token");
                return ToolResult(id, "'" + name + "' needs authentication. Send the header 'Authorization: Bearer <token>' (the token is shown on the Integrations page).", true);
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (ApprovalBroker.NeedsApproval(tool, ApprovalBroker.CurrentAutonomy))
            {
                bool approved = ApprovalBroker.Instance.RequestAsync("mcp client", tool, arguments, CancellationToken.None).GetAwaiter().GetResult();
                if (!approved)
                {
                    AuditLog.Write("mcp", "mcp", tool.Name, arguments, "denied", clock.ElapsedMilliseconds, "");
                    return ToolResult(id, "The user did not approve '" + name + "' on screen (or the request timed out).", true);
                }
            }

            try
            {
                ToolContext.Current = new ToolContext { Channel = "mcp", Interactive = false, AgentName = "mcp" };
                string output = tool.Handler(arguments) ?? "ok";
                if (output.Length > 12000) output = output.Substring(0, 12000) + "\n...(truncated)";
                bool failed = output.StartsWith("error:", StringComparison.Ordinal);
                AuditLog.Write("mcp", "mcp", tool.Name, arguments, failed ? "error" : "ok", clock.ElapsedMilliseconds, output);
                return ToolResult(id, output, failed);
            }
            catch (Exception ex)
            {
                string message = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                AuditLog.Write("mcp", "mcp", tool.Name, arguments, "error", clock.ElapsedMilliseconds, message);
                return ToolResult(id, "error: " + message, true);           // tool failures are results, not protocol errors
            }
        }

        // ------------------------------------------------------------------ response builders

        private static McpHttpResult ToolResult(object id, string text, bool isError) =>
            Result(id, MiniJson.Serialize(MiniJson.Obj(
                "content", new List<object> { MiniJson.Obj("type", "text", "text", text) },
                "isError", isError)));

        private static McpHttpResult Result(object id, string resultJson) =>
            new McpHttpResult { Body = "{\"jsonrpc\":\"2.0\",\"id\":" + IdJson(id) + ",\"result\":" + resultJson + "}" };

        private static McpHttpResult Error(object id, int code, string message) =>
            new McpHttpResult { Body = "{\"jsonrpc\":\"2.0\",\"id\":" + IdJson(id) + ",\"error\":{\"code\":" + code + ",\"message\":\"" + MiniJson.Escape(message) + "\"}}" };

        private static string IdJson(object id)
        {
            if (id == null) return "null";
            if (id is string) return "\"" + MiniJson.Escape((string)id) + "\"";
            return MiniJson.Serialize(id);
        }
    }
}
