using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KinectSuite.Core;
using KinectSuite.Core.Ai;
using KinectSuite.Core.Networking;

namespace KinectSuite.Harness
{
    public static partial class Tests
    {
        private const int McpPort = 8789;

        private static McpHttpResult Mcp(string json, string token = null, string host = "localhost:8789", string origin = null, string method = "POST") =>
            McpProtocol.Handle(method, host, origin, token == null ? null : "Bearer " + token, null, json, McpPort);

        private static Dictionary<string, object> McpJson(McpHttpResult r) => MiniJson.AsObject(MiniJson.Parse(r.Body));

        private static string Call(string tool, Dictionary<string, object> args, string token, out bool isError)
        {
            var r = Mcp(MiniJson.Serialize(MiniJson.Obj("jsonrpc", "2.0", "id", 1, "method", "tools/call", "params", MiniJson.Obj("name", tool, "arguments", args))), token);
            var result = MiniJson.AsObject(MiniJson.Get(McpJson(r), "result"));
            if (result == null) { isError = true; return r.Body; }
            isError = MiniJson.AsBool(MiniJson.Get(result, "isError"));
            return MiniJson.AsString(MiniJson.AsObject(MiniJson.AsList(MiniJson.Get(result, "content"))[0])["text"]);
        }

        public static void McpTests()
        {
            Run("mcp: refuses foreign Host/Origin (DNS rebinding and drive-by web pages) and non-POST", () =>
            {
                string ping = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}";
                Eq(200, Mcp(ping).Status, "localhost ok");
                Eq(200, Mcp(ping, host: "127.0.0.1:8789").Status, "127.0.0.1 ok");
                Eq(200, Mcp(ping, origin: "http://localhost:3000").Status, "local origin ok");
                Eq(403, Mcp(ping, host: "evil.example.com").Status, "foreign host (rebinding)");
                Eq(403, Mcp(ping, host: "localhost:9999").Status, "wrong port");
                Eq(403, Mcp(ping, origin: "https://evil.example.com").Status, "web page origin");
                Eq(403, Mcp(ping, origin: "null").Status, "opaque origin");
                var get = Mcp(ping, method: "GET");
                Eq(405, get.Status, "GET"); Eq("POST", get.Allow, "Allow header");
                Check(!get.Body.Contains("Access-Control"), "no CORS anywhere");
            });

            Run("mcp: initialize, ping, notifications (202, no body), unknown method", () =>
            {
                var init = McpJson(Mcp("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}"));
                var r = MiniJson.AsObject(init["result"]);
                Eq("2025-03-26", MiniJson.AsString(r["protocolVersion"]), "echoes a supported version");
                Eq(7, MiniJson.AsInt(init["id"]), "id echoed");
                Eq("2024-11-05", MiniJson.AsString(MiniJson.AsObject(McpJson(Mcp("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"1999\"}}"))["result"])["protocolVersion"]), "falls back");

                var note = Mcp("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                Eq(202, note.Status, "notification status"); Eq("", note.Body, "notification body");
                Check(Mcp("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}").Body.Contains("\"result\":{}"), "ping");
                Eq(-32601, MiniJson.AsInt(MiniJson.AsObject(McpJson(Mcp("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"nope\"}"))["error"])["code"]), "unknown method");
                Eq(-32700, MiniJson.AsInt(MiniJson.AsObject(McpJson(Mcp("not json"))["error"])["code"]), "garbage body");
            });

            Run("mcp: tools/list has real input schemas, annotations, legacy names; hides control tools when switched off", () =>
            {
                var list = MiniJson.AsList(MiniJson.AsObject(McpJson(Mcp("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"))["result"])["tools"]);
                var byName = list.Select(MiniJson.AsObject).ToDictionary(t => MiniJson.AsString(t["name"]));
                var props = MiniJson.AsObject(MiniJson.AsObject(byName["windows_open_app"]["inputSchema"])["properties"]);
                Check(props.ContainsKey("target"), "inputSchema describes arguments (the old server sent an empty object)");
                Eq(true, MiniJson.AsObject(byName["time_now"]["annotations"])["readOnlyHint"], "read-only hint");
                Eq(true, MiniJson.AsObject(byName["windows_open_app"]["annotations"])["destructiveHint"], "destructive hint");
                foreach (var legacy in McpProtocol.LegacyNames.Keys.Where(k => k == "get_status" || k == "get_skeleton_snapshot"))
                    Check(byName.ContainsKey(legacy), "legacy name " + legacy);
                Check(byName.ContainsKey("agent_ask"), "agent exposed to MCP clients");

                AppConfig.Set(AppConfig.Keys.McpAllowControlTools, false);
                var hidden = MiniJson.AsList(MiniJson.AsObject(McpJson(Mcp("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"))["result"])["tools"]);
                Check(!hidden.Select(MiniJson.AsObject).Any(t => MiniJson.AsString(t["name"]) == "windows_open_app"), "control tools hidden when off");
            });

            Run("mcp: read tools work without a token; acting tools need the bearer token", () =>
            {
                bool err;
                Has(Call("time_now", new Dictionary<string, object>(), null, out err), "20", "time_now"); Check(!err, "read tool ok");
                Has(Call("get_status", new Dictionary<string, object>(), null, out err), "trackedPeople", "legacy alias works"); Check(!err, "legacy ok");

                Has(Call("windows_media", MiniJson.Obj("action", "mute"), null, out err), "authentication", "no token"); Check(err, "isError set");
                Has(Call("windows_media", MiniJson.Obj("action", "mute"), "wrong-token", out err), "authentication", "wrong token"); Check(err, "wrong token refused");
                Eq(0, Calls.Count, "nothing executed without auth");

                Has(Call("windows_media", MiniJson.Obj("action", "mute"), AppConfig.LocalAuthToken, out err), "media mute", "with token"); Check(!err, "ok");
                Eq("media:mute", Calls.Single(), "executed once");
            });

            Run("mcp: Sensitive tools still need on-screen approval even with a valid token", async () =>
            {
                string token = AppConfig.LocalAuthToken;
                bool err = false; string text = null;
                var t = Task.Run(() => { text = Call("windows_open_app", MiniJson.Obj("target", "notepad"), token, out err); });
                Check(WaitFor(() => ApprovalBroker.Instance.Pending.Count == 1), "approval requested for the MCP caller");
                Has(ApprovalBroker.Instance.Pending[0].Summary, "mcp client", "summary names the caller");
                ApprovalBroker.Instance.ResolveOldest(false);
                await t;
                Check(err, "denied -> isError"); Has(text, "did not approve", "message"); Eq(0, Calls.Count, "not executed");

                var t2 = Task.Run(() => { text = Call("windows_open_app", MiniJson.Obj("target", "notepad"), token, out err); });
                Check(WaitFor(() => ApprovalBroker.Instance.Pending.Count == 1), "second request");
                ApprovalBroker.Instance.ResolveOldest(true);
                await t2;
                Check(!err, "approved -> ok"); Eq("open:notepad", Calls.Single(), "executed after approval");
            });

            Run("mcp: tool failures are results with isError (not protocol errors); unknown tools are protocol errors", () =>
            {
                bool err;
                Has(Call("calculator", MiniJson.Obj("expression", "1/0"), null, out err), "error", "div by zero"); Check(err, "isError");
                var unknown = McpJson(Mcp("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"does_not_exist\"}}"));
                Eq(-32602, MiniJson.AsInt(MiniJson.AsObject(unknown["error"])["code"]), "invalid params");
                Call("windows_media", MiniJson.Obj("action", "mute"), null, out err);
                string audit = AuditLog.Tail(10).Aggregate("", (a, b) => a + b);
                Has(audit, "unauthorized", "refusals are audited"); Has(audit, "\"outcome\":\"error\"", "tool-reported errors are audited as errors");
            });

            Run("sql guard: one read-only SELECT only (the old 'starts with select' check allowed stacked statements)", () =>
            {
                Eq("SELECT * FROM scores", SqlGuard.ValidateReadOnly("  SELECT * FROM scores ; "), "trailing ; trimmed");
                SqlGuard.ValidateReadOnly("WITH a AS (SELECT 1 AS x) SELECT * FROM a");
                SqlGuard.ValidateReadOnly("SELECT * FROM scores WHERE player_name = 'please drop table'");   // a forbidden word inside a string literal is only data
            });
        }

        public static void SqlGuardRejections()
        {
            Run("sql guard: rejects stacking, writes, pragmas, comments, extensions", () =>
            {
                foreach (var bad in new[]
                {
                    "SELECT 1; DROP TABLE scores", "DROP TABLE scores", "DELETE FROM scores", "UPDATE scores SET score=1",
                    "SELECT 1 -- hide", "SELECT /* x */ 1", "PRAGMA writable_schema=1", "SELECT load_extension('evil.dll')",
                    "ATTACH DATABASE 'x.db' AS x", "select * from scores where 1=1 union select 1; insert into scores values (1)", "", "   ",
                    "INSERT INTO scores VALUES (1,2,3,4)", "WITH a AS (SELECT 1) DELETE FROM scores"
                })
                {
                    bool threw = false;
                    try { SqlGuard.ValidateReadOnly(bad); } catch (ArgumentException) { threw = true; }
                    Check(threw, "should reject: " + bad);
                }
            });
        }
    }
}
