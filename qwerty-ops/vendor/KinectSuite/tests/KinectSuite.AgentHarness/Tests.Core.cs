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
    public static partial class Tests
    {
        // =============================================================== JSON

        public static void JsonTests()
        {
            Run("json: lenient parse (single quotes, unquoted keys, trailing commas, True/None)", () =>
            {
                var o = MiniJson.AsObject(MiniJson.Parse("{tool: 'calculator', 'args': {expression: \"1+1\",}, ok: True, nothing: None,}"));
                Eq("calculator", MiniJson.AsString(o["tool"]), "tool");
                Eq("1+1", MiniJson.AsString(MiniJson.AsObject(o["args"])["expression"]), "args.expression");
                Eq(true, o["ok"], "True");
                Check(o["nothing"] == null, "None -> null");
            });

            Run("json: ExtractJson finds the first balanced object in chatter and code fences", () =>
            {
                string text = "Sure! Here you go:\n```json\n{\"final\": \"a } brace in a string\", \"n\": {\"x\": 1}}\n```\nHope that helps {not json}";
                var o = MiniJson.AsObject(MiniJson.Parse(MiniJson.ExtractJson(text)));
                Eq("a } brace in a string", MiniJson.AsString(o["final"]), "final");
                Eq(1, MiniJson.AsInt(MiniJson.AsObject(o["n"])["x"]), "n.x");
            });

            Run("json: ExtractJson copes with truncated output", () =>
            {
                var o = MiniJson.AsObject(MiniJson.Parse(MiniJson.ExtractJson("{\"tool\":\"calculator\",\"args\":{\"expression\":\"2+2\"")));
                Eq("calculator", MiniJson.AsString(o["tool"]), "tool");
            });

            Run("json: Serialize escapes control characters and round-trips", () =>
            {
                string s = "line1\nline2\t\"q\" \\ \u0001 \u00e9";
                string json = MiniJson.Serialize(MiniJson.Obj("s", s, "n", 5, "d", 1.5, "b", true, "z", null, "l", new List<object> { 1, "two" }));
                var back = MiniJson.AsObject(MiniJson.Parse(json));
                Eq(s, MiniJson.AsString(back["s"]), "string round trip");
                Eq(5, MiniJson.AsInt(back["n"]), "int");
                Eq(1.5, MiniJson.AsDouble(back["d"]), "double");
                Check(!json.Contains("\n") && !json.Contains("\u0001"), "raw control characters must be escaped");
            });

            Run("json: typed getters accept strings from sloppy models", () =>
            {
                Eq(5, MiniJson.AsInt("5"), "'5' as int");
                Eq(true, MiniJson.AsBool("yes"), "'yes' as bool");
                Eq(2.5, MiniJson.AsDouble(" 2.5 "), "' 2.5 ' as double");
            });

            Run("json: parser always terminates on garbage", () =>
            {
                foreach (var junk in new[] { "{{{{", "[[[[", "{\"a\":", "}}}}", "{'a'", "\"unterminated", "[1,2,,,3]", "@@@" })
                {
                    var t = Task.Run(() => MiniJson.Parse(junk));
                    Check(t.Wait(2000), "parser hung on: " + junk);
                }
            });
        }

        // =============================================================== config + catalog

        public static void ConfigAndCatalogTests()
        {
            Run("config: secrets round-trip, legacy plain values still readable, survives save/reload", () =>
            {
                AppConfig.SetSecret(AppConfig.Keys.AiApiKey, "sk-test-123");
                Eq("sk-test-123", AppConfig.GetSecret(AppConfig.Keys.AiApiKey), "secret");
                AppConfig.Set("LegacyKey", "plain-old-value");
                Eq("plain-old-value", AppConfig.GetSecret("LegacyKey"), "legacy plain");
                AppConfig.Save();

                string dir = AppConfig.DataDirectory;
                AppConfig.DataDirectory = dir;                      // forces a reload from disk
                Eq("sk-test-123", AppConfig.GetSecret(AppConfig.Keys.AiApiKey), "secret after reload");
                Check(!File.Exists(Path.Combine(dir, "config.ini.tmp")), "temp file must not be left behind");
            });

            Run("config: concurrent writers do not corrupt or throw", () =>
            {
                var tasks = Enumerable.Range(0, 8).Select(n => Task.Run(() =>
                {
                    for (int i = 0; i < 200; i++) { AppConfig.Set("k" + n + "_" + i, i); AppConfig.Get("k" + n + "_" + (i / 2)); if (i % 50 == 0) AppConfig.Save(); }
                })).ToArray();
                Check(Task.WaitAll(tasks, 20000), "writers deadlocked");
            });

            Run("config: LocalAuthToken is created once and stable", () =>
            {
                string a = AppConfig.LocalAuthToken, b = AppConfig.LocalAuthToken;
                Check(a.Length >= 24, "token too short");
                Eq(a, b, "token stable");
            });

            Run("catalog: ids unique, presets reference real catalog entries, roles sensible", () =>
            {
                var dupes = LocalModelCatalog.All.GroupBy(m => LocalModelCatalog.Canonical(m.Id)).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
                Check(dupes.Count == 0, "duplicate ids: " + string.Join(",", dupes));
                foreach (var preset in LocalModelCatalog.Presets)
                    foreach (var kv in preset.Roles)
                    {
                        var e = LocalModelCatalog.Find(kv.Value);
                        Check(e != null, preset.Name + " -> " + kv.Key + " uses unknown model " + kv.Value);
                        if (kv.Key == AiRole.Embed) Check(e.Has(ModelKind.Embed), kv.Value + " is not an embedding model");
                        if (kv.Key == AiRole.Vision) Check(e.Has(ModelKind.Vision), kv.Value + " cannot see");
                        if (kv.Key == AiRole.Coder) Check(e.Has(ModelKind.Code), kv.Value + " is not a code model");
                    }
                Check(LocalModelCatalog.All.Count >= 35, "catalog should list plenty of lightweight models, has " + LocalModelCatalog.All.Count);
            });

            Run("catalog: Find tolerates :latest and case, fit estimates behave", () =>
            {
                Check(LocalModelCatalog.Find("MOONDREAM:latest") != null, "latest tag");
                Eq(ModelFit.Comfortable, LocalModelCatalog.FitFor(LocalModelCatalog.Find("smollm2:135m"), 4), "tiny on 4 GB");
                Eq(ModelFit.TooBig, LocalModelCatalog.FitFor(LocalModelCatalog.Find("qwen3.5:9b"), 4), "9B on 4 GB");
                Eq(ModelFit.Comfortable, LocalModelCatalog.FitFor(LocalModelCatalog.Find("qwen3.5:4b"), 16), "4B on 16 GB");
                Eq("Lean (4-8 GB RAM, no GPU)", LocalModelCatalog.RecommendedPreset(6).Name, "6 GB");
                Eq("Balanced (8-16 GB RAM)", LocalModelCatalog.RecommendedPreset(12).Name, "12 GB");
                Check(LocalModelCatalog.RecommendedPreset(32).Name.StartsWith("Strong"), "32 GB");
                Check(!LocalModelCatalog.SupportsNativeTools("gemma3:1b"), "gemma3 has no native tools");
                Check(LocalModelCatalog.SupportsNativeTools("some-unknown-model"), "unknown models are tried natively first");
            });

            Run("roles: fallbacks (Fast->Brain, Vision only if Brain can see, Embed none)", () =>
            {
                Eq("brain-model", ModelRoles.Client(AiRole.Fast).Model, "fast falls back to brain");
                Check(!ModelRoles.IsConfigured(AiRole.Vision), "brain-model cannot see");
                Check(!ModelRoles.IsConfigured(AiRole.Embed), "no embedder by default");
                AppConfig.Set(AppConfig.Keys.AiModel, "qwen3.5:4b");
                Eq("qwen3.5:4b", ModelRoles.Client(AiRole.Vision).Model, "multimodal brain doubles as vision");
                ModelRoles.Set(AiRole.Fast, "qwen3:0.6b");
                Eq("qwen3:0.6b", ModelRoles.Client(AiRole.Fast).Model, "explicit fast");
                Eq(Mock.BaseUrl, ModelRoles.Client(AiRole.Fast).BaseUrl, "inherits base url");
                ModelRoles.ApplyPreset(LocalModelCatalog.Presets[0]);
                Eq("qwen3:1.7b", ModelRoles.Client(AiRole.Brain).Model, "preset sets brain");
                Eq("moondream", ModelRoles.Client(AiRole.Vision).Model, "preset sets vision");
            });
        }

        // =============================================================== tools

        public static void ToolTests()
        {
            Run("tools: schema has typed properties and required list (OpenAI + MCP shapes)", () =>
            {
                var tool = ToolHub.Find("windows_open_app");
                var schema = MiniJson.AsObject(MiniJson.Parse(MiniJson.Serialize(tool.ToOpenAiTool())));
                var fn = MiniJson.AsObject(schema["function"]);
                var parameters = MiniJson.AsObject(fn["parameters"]);
                Eq("object", MiniJson.AsString(parameters["type"]), "type");
                Eq("string", MiniJson.AsString(MiniJson.AsObject(MiniJson.AsObject(parameters["properties"])["target"])["type"]), "target type");
                Eq("target", MiniJson.AsString(MiniJson.AsList(parameters["required"])[0]), "required");
                Check(MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(MiniJson.Serialize(tool.ToMcpTool()))), "inputSchema") != null, "MCP inputSchema");
                Eq("windows_media(action, steps?)", ToolHub.Find("windows_media").Signature(), "signature");
            });

            Run("tools: fuzzy lookup forgives the ways small models mangle names", () =>
            {
                Eq("windows_open_app", ToolHub.Find("windowsOpenApp").Name, "camelCase");
                Eq("windows_open_app", ToolHub.Find("open_app").Name, "unique suffix");
                Eq("windows_open_app", ToolHub.Find("windows-open-app()").Name, "hyphens and parens");
                Check(ToolHub.Find("media") == null || ToolHub.Find("media").Name == "windows_media", "ambiguity must not pick randomly");
                Check(ToolHub.Find("definitely_not_a_tool") == null, "unknown -> null");
            });

            Run("tools: calculator is exact and safe", () =>
            {
                Eq("109", Calculator.Evaluate("(12.5*8)+sqrt(81)").ToString("G12"), "expr");
                Eq(512.0, Calculator.Evaluate("2^3^2"), "right assoc power");
                Eq(1001.0, Calculator.Evaluate("1,000+1"), "thousands separator");
                Eq(-3.0, Calculator.Evaluate("-(1+2)"), "unary minus");
                Has(ToolHub.Find("calculator").Handler(MiniJson.Obj("expression", "10/0")), "error", "div by zero");
                Has(ToolHub.Find("calculator").Handler(MiniJson.Obj("expression", "system('x')")), "error", "garbage");
            });

            Run("tools: schedule parser understands reminders and recurring jobs", () =>
            {
                var now = new DateTime(2026, 10, 12, 10, 0, 0);
                AgentJob j; string err;
                Check(ScheduleParser.TryParse("in 10 minutes", now, out j, out err), "in 10 minutes");
                Eq(JobKind.Once, j.Kind, "once"); Eq(now.AddMinutes(10), j.RunAt.Value, "runAt");
                Check(ScheduleParser.TryParse("every 2 hours", now, out j, out err), "every 2 hours");
                Eq(JobKind.Interval, j.Kind, "interval"); Eq(120, j.IntervalMinutes, "minutes");
                Check(ScheduleParser.TryParse("daily at 7:30pm", now, out j, out err), "daily 7:30pm");
                Eq("19:30", j.TimeOfDay, "19:30");
                Check(ScheduleParser.TryParse("daily at 08:00", now, out j, out err), "daily 08:00");
                Eq(JobKind.Daily, j.Kind, "daily"); Eq("08:00", j.TimeOfDay, "08:00");
                Check(ScheduleParser.TryParse("tomorrow at 9:30", now, out j, out err), "tomorrow");
                Eq(new DateTime(2026, 10, 13, 9, 30, 0), j.RunAt.Value, "tomorrow 9:30");
                Check(ScheduleParser.TryParse("at 5pm", now, out j, out err), "at 5pm");
                Eq(new DateTime(2026, 10, 12, 17, 0, 0), j.RunAt.Value, "5pm today");
                Check(ScheduleParser.TryParse("at 9am", now, out j, out err), "at 9am (already past)");
                Eq(new DateTime(2026, 10, 13, 9, 0, 0), j.RunAt.Value, "9am rolls to tomorrow");
                Check(!ScheduleParser.TryParse("whenever you feel like it", now, out j, out err), "nonsense rejected");
                Check(err.Length > 10, "helpful error");
            });

            Run("tools: workspace sandbox blocks traversal and executables", () =>
            {
                bool threw = false;
                try { AgentCoreTools.ResolveInWorkspace(Path.Combine("..", "..", "evil.txt")); } catch (UnauthorizedAccessException) { threw = true; }
                Check(threw, "../ traversal must be refused");
                threw = false;
                try { AgentCoreTools.ResolveInWorkspace(Path.Combine(Tmp, "outside.txt")); } catch (UnauthorizedAccessException) { threw = true; }
                Check(threw, "absolute path outside workspace must be refused");

                var write = ToolHub.Find("file_write"); var read = ToolHub.Find("file_read");
                Has(write.Handler(MiniJson.Obj("path", "notes/todo.md", "content", "- buy milk")), "wrote", "write");
                Eq("- buy milk", read.Handler(MiniJson.Obj("path", "notes/todo.md")), "read back");
                Has(write.Handler(MiniJson.Obj("path", "notes/todo.md", "content", "\n- eggs", "append", true)), "wrote", "append");
                Has(read.Handler(MiniJson.Obj("path", "notes/todo.md")), "eggs", "appended");
                Has(write.Handler(MiniJson.Obj("path", "run.exe", "content", "MZ")), "not allowed", "exe refused");
                Has(ToolHub.Find("file_list").Handler(new Dictionary<string, object>()), "notes", "list");
                Check(ToolHub.Find("file_read").Untrusted, "file contents are untrusted data");
                Eq(ToolRisk.Sensitive, write.Risk, "writes are sensitive");
            });

            Run("tools: http_get is off by default, allow-listed, never reaches the LAN via '*'", () =>
            {
                var get = ToolHub.Find("http_get");
                string url = Mock.Root + "/page";
                Has(get.Handler(MiniJson.Obj("url", url)), "allow-list", "default off");
                Has(get.Handler(MiniJson.Obj("url", "file:///c:/windows/win.ini")), "only http", "scheme");

                AppConfig.Set(AppConfig.Keys.AiWebAllowlist, "*");
                Has(get.Handler(MiniJson.Obj("url", url)), "allow-list", "'*' must not allow loopback");
                Check(AgentCoreTools.IsPrivateHost("192.168.1.5") && AgentCoreTools.IsPrivateHost("10.0.0.1") && AgentCoreTools.IsPrivateHost("localhost"), "private hosts");

                AppConfig.Set(AppConfig.Keys.AiWebAllowlist, "127.0.0.1");
                string text = get.Handler(MiniJson.Obj("url", url));
                Has(text, "Hello", "html heading"); Has(text, "World & co", "entities decoded");
                Check(!text.Contains("x()") && !text.Contains("<h1>"), "script and tags stripped");
            });

            Run("tools: kinect tools go through the host", () =>
            {
                Has(ToolHub.Find("kinect_status").Handler(new Dictionary<string, object>()), "\"trackedPeople\":1", "status");
                Has(ToolHub.Find("kinect_skeleton").Handler(new Dictionary<string, object>()), "standing", "skeleton");
                ToolHub.Find("kinect_tilt").Handler(MiniJson.Obj("degrees", 99));
                Eq(27, Host.Tilt, "tilt clamped to the motor's range");
                ToolHub.Find("app_navigate").Handler(MiniJson.Obj("page", "Gesture Lab"));
                Eq("gesturelab", Host.Navigated.Last(), "friendly page name mapped to key");
                Has(ToolHub.Find("app_status").Handler(new Dictionary<string, object>()), "ollamaReachable", "status has reachability");
            });
        }

        // =============================================================== llm client + admin

        public static void LlmTests()
        {
            Run("llm: native tool call parsed from OpenAI-style arguments string", () =>
            {
                Mock.Chat = r => MockReply.Tool("calculator", "expression", "6*7");
                var c = new LlmClient { BaseUrl = Mock.BaseUrl, Model = "m" };
                var res = c.CompleteAsync(new List<ChatMessage> { ChatMessage.User("hi") }, new ChatOptions { Tools = new List<AiTool> { ToolHub.Find("calculator") } }).GetAwaiter().GetResult();
                Eq(1, res.ToolCalls.Count, "calls"); Eq("calculator", res.ToolCalls[0].Name, "name");
                Eq("6*7", MiniJson.AsString(res.ToolCalls[0].Args["expression"]), "args");
                Eq(11, res.PromptTokens, "usage parsed");
                var sent = Mock.Requests("/v1/chat/completions")[0];
                Check(sent.HasTools, "tools were sent");
            });

            Run("llm: streaming aggregates text, hides <think>, and rebuilds fragmented tool calls", () =>
            {
                Mock.Chat = r => MockReply.Text("<think>planning...</think>Hello streaming world");
                var c = new LlmClient { BaseUrl = Mock.BaseUrl, Model = "m" };
                var partials = new List<string>();
                var res = c.StreamAsync(new List<ChatMessage> { ChatMessage.User("hi") }, null, p => partials.Add(p)).GetAwaiter().GetResult();
                Eq("Hello streaming world", res.Content, "final text");
                Check(partials.Count > 3, "received incremental updates");
                Check(partials.All(p => !p.Contains("think") && !p.Contains("<")), "reasoning/partial tags never shown: " + string.Join("|", partials.Take(4)));

                Mock.Chat = r => MockReply.Tool("windows_open_app", "target", "notepad");
                res = c.StreamAsync(new List<ChatMessage> { ChatMessage.User("hi") }, null, p => { }).GetAwaiter().GetResult();
                Eq(1, res.ToolCalls.Count, "streamed call"); Eq("notepad", MiniJson.AsString(res.ToolCalls[0].Args["target"]), "fragmented args rejoined");
            });

            Run("llm: think blocks stripped in all shapes", () =>
            {
                Eq("answer", LlmClient.StripThinking("<think>a\nb</think>\nanswer"), "closed");
                Eq("", LlmClient.StripThinking("<think>never finished"), "unclosed");
                Eq("answer", LlmClient.StripThinking("reasoning only</think>answer"), "lone closing tag");
                Eq("plain", LlmClient.StripThinking("plain"), "untouched");
            });

            Run("llm: request body carries images, json mode, and reasoning switch for Ollama", () =>
            {
                var c = new LlmClient { BaseUrl = "http://127.0.0.1:11434/v1", Model = "qwen3.5:4b" };
                string body = c.BuildChatBody(new List<ChatMessage> { ChatMessage.UserWithImage("what is this", "QUJD") }, new ChatOptions { JsonMode = true }, false);
                Has(body, "data:image/jpeg;base64,QUJD", "image data uri");
                Has(body, "\"response_format\":{\"type\":\"json_object\"}", "json mode");
                Has(body, "\"reasoning_effort\":\"none\"", "thinking off by default on Ollama");

                var q3 = new LlmClient { BaseUrl = "http://127.0.0.1:11434/v1", Model = "qwen3:1.7b" };
                Has(q3.BuildChatBody(new List<ChatMessage> { ChatMessage.User("hi") }, null, false), "hi /no_think", "qwen3 soft switch");
                var other = new LlmClient { BaseUrl = "https://example.com/v1", Model = "gpt-x" };
                Check(!other.BuildChatBody(new List<ChatMessage> { ChatMessage.User("hi") }, null, false).Contains("reasoning_effort"), "no vendor params for other servers");
            });

            Run("llm: errors are classified (tools unsupported, connection refused with a helpful hint)", () =>
            {
                Mock.Chat = r => MockReply.Error(400, "registry.ollama.ai/library/gemma3:1b does not support tools");
                var c = new LlmClient { BaseUrl = Mock.BaseUrl, Model = "gemma3:1b", Retries = 0 };
                try { c.CompleteAsync(new List<ChatMessage> { ChatMessage.User("x") }, null).GetAwaiter().GetResult(); throw new TestFailure("should have thrown"); }
                catch (LlmException ex) { Check(ex.IsToolsUnsupported, "IsToolsUnsupported"); }

                var dead = new LlmClient { BaseUrl = "http://127.0.0.1:1/v1", Model = "m", Retries = 0 };
                try { dead.CompleteAsync(new List<ChatMessage> { ChatMessage.User("x") }, null).GetAwaiter().GetResult(); throw new TestFailure("should have thrown"); }
                catch (LlmException ex) { Check(ex.IsConnectionError, "connection error flagged"); }
            });

            Run("llm: embeddings via /v1/embeddings, falls back to /api/embed, cosine works", () =>
            {
                Mock.Embed = r => new List<float[]> { new float[] { 1, 0, 0 } };
                var c = new LlmClient { BaseUrl = Mock.BaseUrl, Model = "e" };
                var v = c.EmbedAsync(new List<string> { "a" }).GetAwaiter().GetResult();
                Eq(1, v.Count, "one vector"); Eq(1.0, LlmClient.Cosine(v[0], new float[] { 2, 0, 0 }), "cosine parallel");
                Eq(0.0, LlmClient.Cosine(v[0], new float[] { 0, 1, 0 }), "cosine orthogonal");
            });

            Run("ollama admin: list, running, version, pull progress, delete, warm", () =>
            {
                var admin = new OllamaAdmin(Mock.BaseUrl);
                Eq("0.99.0", admin.VersionAsync().GetAwaiter().GetResult(), "version");
                var installed = admin.ListInstalledAsync().GetAwaiter().GetResult();
                Eq(2, installed.Count, "installed"); Eq("1.7B", installed[0].ParameterSize, "details");
                Check(installed[0].SizeGb > 1.3 && installed[0].SizeGb < 1.5, "size in GB");
                Eq(1, admin.RunningAsync().GetAwaiter().GetResult().Count, "running");

                var seen = new List<PullProgress>();
                Check(admin.PullAsync("qwen3:0.6b", p => seen.Add(p)).GetAwaiter().GetResult(), "pull succeeded");
                Check(seen.Any(p => Math.Abs(p.Percent - 25) < 0.01), "reported 25%");
                Check(seen.Last().Done, "reported done");

                Check(admin.DeleteAsync("moondream:latest").GetAwaiter().GetResult(), "delete");
                Eq(1, admin.ListInstalledAsync().GetAwaiter().GetResult().Count, "one left");
                Check(admin.WarmAsync("qwen3:1.7b", "30m").GetAwaiter().GetResult(), "warm");
                Check(!new OllamaAdmin("http://127.0.0.1:1").IsReachableAsync().GetAwaiter().GetResult(), "unreachable detected");
            });
        }

        // =============================================================== memory

        private static List<float[]> TopicEmbed(MockRequest r)
        {
            // Pretend semantics: words from the same topic land on the same axis.
            var groups = new[] { new[] { "drink", "tea", "coffee", "beverage" }, new[] { "live", "nairobi", "city", "home" }, new[] { "kinect", "sensor", "tv", "left" } };
            var inputs = MiniJson.AsList(MiniJson.Get(r.Body, "input")) ?? new List<object>();
            return inputs.Select(i =>
            {
                var tokens = AgentMemory.Tokens(MiniJson.AsString(i));
                var v = new float[4] { 0, 0, 0, 0.1f };
                for (int g = 0; g < groups.Length; g++) if (tokens.Any(t => groups[g].Contains(t))) v[g] = 1;
                return v;
            }).ToList();
        }

        public static void MemoryTests()
        {
            Run("memory: markdown files created, remember/dedupe/forget, hand edits picked up", () =>
            {
                var mem = AgentMemory.Instance;
                var a = mem.Remember("The user's favourite drink is green tea");
                mem.Remember("The user lives in Nairobi");
                var again = mem.Remember("The user's favourite drink is green tea!");   // near-duplicate
                Eq(a.Id, again.Id, "near-duplicate updates, not appends");
                Eq(2, mem.Count, "two facts");
                Check(File.Exists(AgentPaths.Soul) && File.Exists(AgentPaths.User) && File.Exists(AgentPaths.Memory), "SOUL/USER/MEMORY.md exist");

                File.AppendAllText(AgentPaths.Memory, "- The Kinect sits left of the TV\n");   // user edits the file by hand
                mem.Reload();
                Eq(3, mem.Count, "hand-written bullet adopted");
                Has(File.ReadAllText(AgentPaths.Memory), "[", "hand bullet got an id");

                Eq(1, mem.Forget("Nairobi"), "forget by text");
                Eq(2, mem.Forget(mem.All()[0].Id) + 1, "forget by id");
            });

            Run("memory: keyword recall works with no embedding model", () =>
            {
                var mem = AgentMemory.Instance;
                mem.Remember("The user's favourite drink is green tea");
                mem.Remember("The user lives in Nairobi");
                var hits = mem.RecallAsync("where does the user live", 3).GetAwaiter().GetResult();
                Check(hits.Count >= 1 && hits[0].Text.Contains("Nairobi"), "found the Nairobi fact");
                Eq(0, mem.RecallAsync("quantum chromodynamics", 3).GetAwaiter().GetResult().Count, "unrelated query returns nothing");
            });

            Run("memory: semantic recall via embeddings, vectors cached on disk, model change re-embeds, outage falls back", () =>
            {
                ModelRoles.Set(AiRole.Embed, "embed-a");
                Mock.Embed = TopicEmbed;
                var mem = AgentMemory.Instance;
                mem.Remember("The user's favourite beverage is green tea");
                mem.Remember("The user lives in Nairobi");
                mem.Remember("The Kinect sensor sits left of the TV");

                var hits = mem.RecallAsync("what does the user like to drink", 2).GetAwaiter().GetResult();
                Check(hits.Count == 1 && hits[0].Text.Contains("tea"), "semantic match on 'drink' ~ 'beverage/tea' (got " + string.Join(" | ", hits.Select(h => h.Text)) + ")");
                Check(File.Exists(AgentPaths.MemoryVectors) && File.ReadAllText(AgentPaths.MemoryVectors).Contains("embed-a"), "vectors cached with model name");

                int before = Mock.Requests("/v1/embeddings").Count;
                mem.RecallAsync("drink", 2).GetAwaiter().GetResult();
                Eq(before + 1, Mock.Requests("/v1/embeddings").Count, "cached: only the query is embedded");

                ModelRoles.Set(AiRole.Embed, "embed-b");
                before = Mock.Requests("/v1/embeddings").Count;
                mem.RecallAsync("drink", 2).GetAwaiter().GetResult();
                Check(Mock.Requests("/v1/embeddings").Count >= before + 2, "new model => all vectors recomputed");

                Mock.Embed = r => { throw new Exception("embedder crashed"); };
                mem.Reload();
                var fallback = mem.RecallAsync("Nairobi", 2).GetAwaiter().GetResult();
                Check(fallback.Count == 1 && fallback[0].Text.Contains("Nairobi"), "embedder down => keyword recall still answers");
            });

            Run("memory: soul/user files feed the prompt but comments and headings do not", () =>
            {
                File.WriteAllText(AgentPaths.User, "# USER\n<!-- hidden note -->\nCalled roku. Prefers short answers.\n");
                string user = AgentMemory.Instance.User;
                Has(user, "roku", "user text"); Check(!user.Contains("hidden") && !user.Contains("# USER"), "comments/headings stripped");
                Has(AgentMemory.Instance.Soul, "Kin", "default soul");
            });
        }

        // =============================================================== scheduler

        public static void SchedulerTests()
        {
            var monday8 = new DateTime(2026, 10, 12, 8, 0, 0);

            Run("scheduler: due logic for interval, daily, once and weekday filters", () =>
            {
                Check(AgentScheduler.IsDue(new AgentJob { Enabled = true, Kind = JobKind.Interval, IntervalMinutes = 60, Created = monday8.AddMinutes(-61) }, monday8), "interval due");
                Check(!AgentScheduler.IsDue(new AgentJob { Enabled = true, Kind = JobKind.Interval, IntervalMinutes = 60, Created = monday8.AddHours(-5), LastRun = monday8.AddMinutes(-10) }, monday8), "interval not due yet");
                Check(!AgentScheduler.IsDue(new AgentJob { Enabled = false, Kind = JobKind.Interval, Created = monday8.AddDays(-1) }, monday8), "disabled never due");

                var daily = new AgentJob { Enabled = true, Kind = JobKind.Daily, TimeOfDay = "07:30" };
                Check(AgentScheduler.IsDue(daily, monday8), "daily due after 07:30");
                daily.LastRun = monday8.Date.AddHours(7).AddMinutes(31);
                Check(!AgentScheduler.IsDue(daily, monday8), "daily already ran today");
                daily.LastRun = monday8.AddDays(-1);
                Check(!AgentScheduler.IsDue(daily, monday8.Date.AddHours(14)), "missed by hours: wait for tomorrow");
                Check(!AgentScheduler.IsDue(new AgentJob { Enabled = true, Kind = JobKind.Daily, TimeOfDay = "07:30" }, monday8.Date.AddHours(7)), "not yet 07:30");
                Check(!AgentScheduler.IsDue(new AgentJob { Enabled = true, Kind = JobKind.Daily, TimeOfDay = "07:30", Days = "Tue,Thu" }, monday8), "Monday excluded");
                Check(AgentScheduler.IsDue(new AgentJob { Enabled = true, Kind = JobKind.Daily, TimeOfDay = "07:30", Days = "Mon, Fri" }, monday8), "Monday included");
                Check(AgentScheduler.IsDue(new AgentJob { Enabled = true, Kind = JobKind.Once, RunAt = monday8.AddMinutes(-1) }, monday8), "once due");
                Check(!AgentScheduler.IsDue(new AgentJob { Enabled = true, Kind = JobKind.Once, RunAt = monday8.AddMinutes(1) }, monday8), "once not yet");
            });

            Run("scheduler: quiet hours wrap midnight", () =>
            {
                Check(AgentScheduler.InQuietHours(new DateTime(2026, 1, 1, 23, 0, 0), "22:00-07:00"), "23:00");
                Check(AgentScheduler.InQuietHours(new DateTime(2026, 1, 1, 6, 59, 0), "22:00-07:00"), "06:59");
                Check(!AgentScheduler.InQuietHours(new DateTime(2026, 1, 1, 12, 0, 0), "22:00-07:00"), "noon");
                Check(!AgentScheduler.InQuietHours(DateTime.Now, ""), "empty spec");
            });

            Run("scheduler: defaults are all switched off and survive a save/reload", () =>
            {
                var jobs = AgentScheduler.Instance.Jobs;
                Check(jobs.Count >= 4, "seeded jobs");
                Check(jobs.All(j => !j.Enabled), "nothing starts talking on its own");
                var j0 = jobs.First(j => j.Id == "morning");
                j0.Enabled = true; j0.TimeOfDay = "06:45"; AgentScheduler.Instance.Save();
                AgentScheduler.Instance.Reload();
                var back = AgentScheduler.Instance.Find("morning");
                Check(back.Enabled && back.TimeOfDay == "06:45", "persisted");
            });

            Run("scheduler: a due job runs unattended through the agent and speaks; a watchdog 'OK' stays silent", async () =>
            {
                Mock.Chat = r => MockReply.Text(r.LastUser.Contains("briefing") ? "Good morning! It is a fine day." : "OK");
                // Interval jobs, so the test does not depend on the time of day it runs at (daily logic is covered by the pure IsDue test).
                var morning = AgentScheduler.Instance.Find("morning");
                morning.Enabled = true; morning.LastRun = null; morning.Kind = JobKind.Interval; morning.IntervalMinutes = 1; morning.Created = DateTime.Now.AddHours(-1);
                morning.Prompt = "Give a briefing.";
                var health = AgentScheduler.Instance.Find("health");
                health.Enabled = true; health.Created = DateTime.Now.AddHours(-3);
                AgentScheduler.Instance.Save();

                AgentScheduler.Instance.Tick(DateTime.Now);
                Check(WaitFor(() => AgentScheduler.Instance.Find("morning").LastResult.Length > 0), "morning job ran");
                Check(WaitFor(() => AgentScheduler.Instance.Find("health").LastResult.Length > 0), "health job ran");
                Check(WaitFor(() => { lock (Host.Spoken) return Host.Spoken.Count >= 1; }), "briefing spoken");
                await Task.Delay(300);
                lock (Host.Spoken) { Eq(1, Host.Spoken.Count, "only the briefing was spoken, not the watchdog's OK"); Has(Host.Spoken[0], "Good morning", "spoken text"); }
            });

            Run("scheduler: gesture and presence triggers fire jobs; a gesture that answers an approval does not", async () =>
            {
                Mock.Chat = r => MockReply.Text("Hello there!");
                var greeter = AgentScheduler.Instance.Find("greeter"); greeter.Enabled = true;
                var g = new AgentJob { Name = "jump", Enabled = true, Kind = JobKind.Gesture, Gesture = "Jump", Agent = "chief", Prompt = "User did {gesture}. Say hi.", Speak = true };
                AgentScheduler.Instance.Add(g);
                AgentScheduler.Instance.Save();

                Host.RaisePresence(true);
                Check(WaitFor(() => AgentScheduler.Instance.Find("greeter").LastResult == "Hello there!"), "presence job ran");
                int before = Mock.Requests("/v1/chat/completions").Count;
                Host.RaiseGesture("Wave", "None");
                await Task.Delay(300);
                Eq(before, Mock.Requests("/v1/chat/completions").Count, "non-matching gesture ignored");
                Host.RaiseGesture("Jump", "None");
                Check(WaitFor(() => AgentScheduler.Instance.Find(g.Id).LastResult == "Hello there!"), "gesture job ran");
                Check(Mock.Requests("/v1/chat/completions").Any(r => r.LastUser.Contains("User did Jump")), "{gesture} placeholder filled");
            });
        }

        // =============================================================== router

        public static void RouterTests()
        {
            Run("router: fast intents cover plain commands without a model", () =>
            {
                Eq("volume-up", AgentRouter.MatchFast("Hey Kinect, please turn it up!").Rule, "volume up");
                Eq("volume-down", AgentRouter.MatchFast("lower the volume").Rule, "volume down");
                Eq("mute", AgentRouter.MatchFast("mute").Rule, "mute");
                Eq("playpause", AgentRouter.MatchFast("pause the music").Rule, "pause");
                Eq("fitness", AgentRouter.MatchFast("go to the fitness tracker page").Args["page"], "navigate");
                Eq("fruitninja", AgentRouter.MatchFast("play fruit ninja").Args["page"], "game");
                Eq("calc", AgentRouter.MatchFast("open calculator").Args["target"], "open app");
                Eq("time", AgentRouter.MatchFast("what time is it?").Rule, "time");
                Check(AgentRouter.MatchFast("write me a poem about volume") == null, "free text goes to a model");
                Check(AgentRouter.MatchFast("open the pod bay doors") == null, "unknown targets are not guessed");
                Check(AgentRouter.MatchFast("") == null, "empty");
            });

            Run("router: keyword routing picks specialists and sends ambiguity to the chief", () =>
            {
                int score;
                Eq("hands", AgentRouter.Heuristic("open chrome and search for pizza", out score).Name, "hands");
                Eq("eyes", AgentRouter.Heuristic("how many people are in front of the camera", out score).Name, "eyes");
                Eq("ledger", AgentRouter.Heuristic("what is my high score and streak", out score).Name, "ledger");
                Eq("builder", AgentRouter.Heuristic("write a powershell script that renames files", out score).Name, "builder");
                Eq("chief", AgentRouter.Heuristic("what's the capital of France", out score).Name, "general -> chief");
                Eq("chief", AgentRouter.Heuristic("open chrome and then tell me my best score", out score).Name, "multi-domain -> chief");
            });

            Run("router: tiny Fast model breaks ties, bad answers are ignored, and it is skipped when not configured", async () =>
            {
                AppConfig.Set(AppConfig.Keys.AiUseRouterModel, true);
                int n0 = Mock.Requests("/v1/chat/completions").Count;
                var same = await AgentRouter.RouteAsync("tell me something interesting", CancellationToken.None);
                Eq("chief", same.Name, "no explicit Fast model: no router call");
                Eq(n0, Mock.Requests("/v1/chat/completions").Count, "no model call made");

                ModelRoles.Set(AiRole.Fast, "tiny-model");
                Mock.Chat = r => r.JsonMode && r.Model == "tiny-model" ? MockReply.Text("{\"agent\":\"eyes\"}") : MockReply.Text("?");
                Eq("eyes", (await AgentRouter.RouteAsync("anything notable around here", CancellationToken.None)).Name, "tiny model chose eyes");

                Mock.Chat = r => MockReply.Text("{\"agent\":\"wizard\"}");
                Eq("chief", (await AgentRouter.RouteAsync("anything notable around here", CancellationToken.None)).Name, "invalid choice ignored");

                Mock.Chat = r => MockReply.Error(500, "boom");
                Eq("chief", (await AgentRouter.RouteAsync("anything notable around here", CancellationToken.None)).Name, "router failure never fails the request");
            });
        }
    }
}
