using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// Presets for the "bring your own model" picker on the Integrations page. Every entry is
    /// plain OpenAI-compatible <c>/v1/chat/completions</c>, which is what Ollama, LM Studio,
    /// llama.cpp's server, vLLM, OpenRouter, 9router and friends all speak - so one client
    /// class covers local and hosted, paid and free, and nothing here is vendor-specific.
    /// Pick the actual models (and which model plays which role) on the Agent page.
    /// </summary>
    public static class AiProviders
    {
        public sealed class Preset
        {
            public string Name;
            public string BaseUrl;
            public string Model;
            public bool NeedsKey;
            public string Note;
        }

        public static readonly Preset[] All =
        {
            new Preset
            {
                Name = "Ollama (local)",
                BaseUrl = "http://127.0.0.1:11434/v1",
                Model = "qwen3:1.7b",
                NeedsKey = false,
                Note = "Fully offline. Install from ollama.com, then use the Agent page's model manager (or run: ollama pull qwen3:1.7b).",
            },
            new Preset
            {
                Name = "Ollama + Hermes (local)",
                BaseUrl = "http://127.0.0.1:11434/v1",
                Model = "hermes3:3b",
                NeedsKey = false,
                Note = "Nous Hermes 3 running locally - strong at instruction following and JSON tool calls. Run: ollama pull hermes3:3b",
            },
            new Preset
            {
                Name = "LM Studio (local)",
                BaseUrl = "http://127.0.0.1:1234/v1",
                Model = "",
                NeedsKey = false,
                Note = "Start LM Studio's local server and load a model; use the model id it shows.",
            },
            new Preset
            {
                Name = "llama.cpp server (local)",
                BaseUrl = "http://127.0.0.1:8080/v1",
                Model = "local",
                NeedsKey = false,
                Note = "llama-server -m model.gguf --jinja (the --jinja flag enables native tool calling).",
            },
            new Preset
            {
                Name = "OpenRouter (hosted router)",
                BaseUrl = "https://openrouter.ai/api/v1",
                Model = "nousresearch/hermes-3-llama-3.1-8b",
                NeedsKey = true,
                Note = "One key, hundreds of models including Hermes. Useful as the optional 'Escalation' role for the rare hard task.",
            },
            new Preset
            {
                Name = "9Router / OpenAI-compatible gateway",
                BaseUrl = "http://127.0.0.1:9000/v1",
                Model = "hermes3",
                NeedsKey = true,
                Note = "Point the base URL at your router/gateway and keep the /v1 suffix.",
            },
            new Preset
            {
                Name = "Custom",
                BaseUrl = "",
                Model = "",
                NeedsKey = false,
                Note = "Any OpenAI-compatible endpoint: vLLM, a company gateway, ...",
            },
        };

        public static Preset ByName(string name)
        {
            foreach (var preset in All)
                if (string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase)) return preset;
            return All[All.Length - 1];
        }
    }

    public sealed class ToolCall
    {
        public string Id = "";
        public string Name = "";
        public Dictionary<string, object> Args = new Dictionary<string, object>();

        public string ArgsJson => MiniJson.Serialize(Args);
        public override string ToString() => Name + "(" + ArgsJson + ")";
    }

    public sealed class ChatMessage
    {
        public string Role;                                  // system | user | assistant | tool
        public string Content = "";
        public List<ToolCall> ToolCalls;                     // assistant messages that call tools
        public string ToolCallId;                            // tool messages
        public string ToolName;                              // tool messages
        public List<string> ImagesBase64;                    // user messages with pictures
        public string ImageMime = "image/jpeg";

        public static ChatMessage System(string text) => new ChatMessage { Role = "system", Content = text };
        public static ChatMessage User(string text) => new ChatMessage { Role = "user", Content = text };
        public static ChatMessage Assistant(string text) => new ChatMessage { Role = "assistant", Content = text };
        public static ChatMessage Tool(string callId, string name, string output) =>
            new ChatMessage { Role = "tool", ToolCallId = callId, ToolName = name, Content = output };
        public static ChatMessage UserWithImage(string text, string base64, string mime = "image/jpeg") =>
            new ChatMessage { Role = "user", Content = text, ImagesBase64 = new List<string> { base64 }, ImageMime = mime };
    }

    public sealed class ChatOptions
    {
        public double? Temperature;
        public int MaxTokens;                                // 0 = server default
        public bool JsonMode;                                // force a valid JSON object (text-protocol tool calling, routing)
        public List<AiTool> Tools;                           // native tool calling
        public bool? Think;                                  // null = from config (default: off, reasoning models are slow)
        public TimeSpan? Timeout;
    }

    public sealed class ChatResult
    {
        public string Content = "";
        public List<ToolCall> ToolCalls = new List<ToolCall>();
        public string FinishReason = "";
        public int PromptTokens;
        public int CompletionTokens;
        public TimeSpan Elapsed;
        public string Model = "";
    }

    public class LlmException : Exception
    {
        public int Status;
        public string Body;
        public bool IsConnectionError;

        public LlmException(string message, int status = 0, string body = null, bool connection = false, Exception inner = null)
            : base(message, inner)
        {
            Status = status;
            Body = body ?? "";
            IsConnectionError = connection;
        }

        /// <summary>Ollama answers 400 "... does not support tools" for models without native function calling.</summary>
        public bool IsToolsUnsupported =>
            Status == 400 && Body.IndexOf("does not support tools", StringComparison.OrdinalIgnoreCase) >= 0;

        public bool IsModelMissing =>
            Status == 404 || Body.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 && Body.IndexOf("model", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// OpenAI-compatible chat client - deliberately dependency-free (HttpClient plus the suite's
    /// own <see cref="MiniJson"/>), matching the rest of the codebase. Supports what an agent
    /// needs from a small local model: native tool calling, images, JSON mode, streaming, and
    /// embeddings, plus the quirks of running against Ollama (cold-start retries, reasoning
    /// models that wrap their answer in think tags).
    /// </summary>
    public class LlmClient
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        public string BaseUrl { get; set; } = "";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "";
        public double Temperature { get; set; } = 0.2;
        public string Label { get; set; } = "";              // role name, for logs
        public int Retries { get; set; } = 2;

        public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Model);

        public bool IsOllama =>
            (BaseUrl ?? "").IndexOf(":11434", StringComparison.OrdinalIgnoreCase) >= 0 ||
            (BaseUrl ?? "").IndexOf("ollama", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>The Brain role (the original single-model settings).</summary>
        public static LlmClient FromConfig() => new LlmClient
        {
            BaseUrl = AppConfig.Get(AppConfig.Keys.AiBaseUrl, ""),
            ApiKey = AppConfig.GetSecret(AppConfig.Keys.AiApiKey, ""),
            Model = AppConfig.Get(AppConfig.Keys.AiModel, ""),
            Temperature = AppConfig.GetDouble(AppConfig.Keys.AiTemperature, 0.2),
            Label = "brain",
        };

        public LlmClient With(string model, string label = null) => new LlmClient
        {
            BaseUrl = BaseUrl, ApiKey = ApiKey, Model = model, Temperature = Temperature,
            Label = label ?? Label, Retries = Retries,
        };

        public void SaveToConfig()
        {
            AppConfig.Set(AppConfig.Keys.AiBaseUrl, BaseUrl ?? "");
            AppConfig.SetSecret(AppConfig.Keys.AiApiKey, ApiKey ?? "");
            AppConfig.Set(AppConfig.Keys.AiModel, Model ?? "");
            AppConfig.Set(AppConfig.Keys.AiTemperature, Temperature);
            AppConfig.Save();
        }

        public string Root
        {
            get
            {
                string root = (BaseUrl ?? "").TrimEnd('/');
                if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root = root.Substring(0, root.Length - 3);
                return root;
            }
        }

        private string Endpoint(string path) => (BaseUrl ?? "").TrimEnd('/') + path;

        // ------------------------------------------------------------------ chat

        /// <summary>Legacy single-turn call: system prompt + user message in, assistant text out.</summary>
        public async Task<string> ChatAsync(string systemPrompt, string userMessage, CancellationToken ct = default(CancellationToken))
        {
            var messages = new List<ChatMessage>();
            if (!string.IsNullOrWhiteSpace(systemPrompt)) messages.Add(ChatMessage.System(systemPrompt));
            messages.Add(ChatMessage.User(userMessage));

            var result = await CompleteAsync(messages, null, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(result.Content) && result.ToolCalls.Count == 0)
                throw new LlmException("The model returned no text.");
            return result.Content.Trim();
        }

        public Task<ChatResult> CompleteAsync(List<ChatMessage> messages, ChatOptions options, CancellationToken ct = default(CancellationToken)) =>
            SendChatAsync(messages, options, null, ct);

        /// <summary>Streaming variant: <paramref name="onText"/> receives the visible reply so far
        /// (cumulative, with reasoning blocks hidden), for live display in the chat box.</summary>
        public Task<ChatResult> StreamAsync(List<ChatMessage> messages, ChatOptions options, Action<string> onText, CancellationToken ct = default(CancellationToken)) =>
            SendChatAsync(messages, options, onText ?? (_ => { }), ct);

        private async Task<ChatResult> SendChatAsync(List<ChatMessage> messages, ChatOptions options, Action<string> onText, CancellationToken ct)
        {
            if (!IsConfigured)
                throw new InvalidOperationException(
                    "No AI model configured. Pick a provider on the Integrations page (or open the Agent page and install a model).");

            options = options ?? new ChatOptions();
            bool stream = onText != null;
            string body = BuildChatBody(messages, options, stream);
            var stopwatch = Stopwatch.StartNew();

            TimeSpan timeout = options.Timeout ?? TimeSpan.FromSeconds(Math.Max(15, AppConfig.GetInt(AppConfig.Keys.AiRequestTimeoutSec, 180)));
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(timeout);

                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        using (var request = NewRequest(HttpMethod.Post, Endpoint("/chat/completions"), body))
                        using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                            {
                                string err = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                throw new LlmException(
                                    $"{(int)response.StatusCode} {response.ReasonPhrase} from {BaseUrl} - {Clip(ErrorText(err), 400)}",
                                    (int)response.StatusCode, err);
                            }

                            ChatResult result;
                            if (stream) result = await ReadStreamAsync(response, onText, cts.Token).ConfigureAwait(false);
                            else
                            {
                                string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                result = ParseChatBody(text);
                            }

                            result.Elapsed = stopwatch.Elapsed;
                            if (string.IsNullOrEmpty(result.Model)) result.Model = Model;
                            return result;
                        }
                    }
                    catch (HttpRequestException ex)
                    {
                        // Connection refused / reset: Ollama may still be starting. Retry a couple of times.
                        if (attempt < Retries && !cts.IsCancellationRequested)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(1200 * (attempt + 1)), cts.Token).ConfigureAwait(false);
                            continue;
                        }
                        throw new LlmException(ConnectionHelp(ex.Message), 0, null, true, ex);
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) throw;
                        throw new LlmException($"Timed out after {timeout.TotalSeconds:0}s waiting for '{Model}'. " +
                            "Local models on CPU can be slow on the first request (loading the model) - try a smaller model, or raise AiRequestTimeoutSec.", 0, null, true);
                    }
                }
            }
        }

        private string ConnectionHelp(string detail)
        {
            string hint = IsOllama
                ? "Ollama doesn't seem to be running at " + BaseUrl + " (start the Ollama app, or run 'ollama serve')."
                : "Could not reach " + BaseUrl + ".";
            return hint + " (" + Clip(detail, 160) + ")";
        }

        private HttpRequestMessage NewRequest(HttpMethod method, string url, string json)
        {
            var request = new HttpRequestMessage(method, url);
            if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (!string.IsNullOrWhiteSpace(ApiKey)) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + ApiKey);
            return request;
        }

        internal string BuildChatBody(List<ChatMessage> messages, ChatOptions options, bool stream)
        {
            options = options ?? new ChatOptions();
            bool think = options.Think ?? AppConfig.GetBool(AppConfig.Keys.AiThinking, false);

            var wire = new List<object>();
            for (int i = 0; i < messages.Count; i++)
            {
                var m = messages[i];
                bool isLastUser = m.Role == "user" && i == LastIndexOfRole(messages, "user");
                wire.Add(MessageToWire(m, isLastUser && !think && NeedsNoThinkSwitch()));
            }

            var body = new Dictionary<string, object>
            {
                { "model", Model },
                { "messages", wire },
                { "stream", stream },
                { "temperature", options.Temperature ?? Temperature },
            };

            if (options.MaxTokens > 0) body["max_tokens"] = options.MaxTokens;
            if (options.Tools != null && options.Tools.Count > 0) body["tools"] = options.Tools.Select(t => (object)t.ToOpenAiTool()).ToList();
            if (options.JsonMode) body["response_format"] = MiniJson.Obj("type", "json_object");
            if (!think && IsOllama && ModelCanThink()) body["reasoning_effort"] = "none";

            return MiniJson.Serialize(body);
        }

        private static int LastIndexOfRole(List<ChatMessage> messages, string role)
        {
            for (int i = messages.Count - 1; i >= 0; i--) if (messages[i].Role == role) return i;
            return -1;
        }

        private bool ModelCanThink()
        {
            string m = (Model ?? "").ToLowerInvariant();
            return m.StartsWith("qwen3") || m.StartsWith("deepseek-r1") || m.StartsWith("gpt-oss") || m.Contains("think") || m.StartsWith("gemma4");
        }

        /// <summary>Qwen3 (the original) honours a "/no_think" soft switch in the prompt; Qwen3.5+
        /// reads the API flag instead.</summary>
        private bool NeedsNoThinkSwitch()
        {
            string m = (Model ?? "").ToLowerInvariant();
            return m.StartsWith("qwen3:") || m.StartsWith("qwen3-") && !m.StartsWith("qwen3-embedding") && !m.StartsWith("qwen3-vl");
        }

        private static object MessageToWire(ChatMessage m, bool appendNoThink)
        {
            string content = m.Content ?? "";
            if (appendNoThink) content += " /no_think";

            if (m.Role == "tool")
                return MiniJson.Obj("role", "tool", "tool_call_id", m.ToolCallId ?? "", "name", m.ToolName ?? "", "content", content);

            if (m.Role == "assistant" && m.ToolCalls != null && m.ToolCalls.Count > 0)
            {
                var calls = m.ToolCalls.Select(c => (object)MiniJson.Obj(
                    "id", c.Id, "type", "function",
                    "function", MiniJson.Obj("name", c.Name, "arguments", c.ArgsJson))).ToList();
                return MiniJson.Obj("role", "assistant", "content", content, "tool_calls", calls);
            }

            if (m.ImagesBase64 != null && m.ImagesBase64.Count > 0)
            {
                var parts = new List<object> { MiniJson.Obj("type", "text", "text", content) };
                foreach (var b64 in m.ImagesBase64)
                    parts.Add(MiniJson.Obj("type", "image_url", "image_url", MiniJson.Obj("url", "data:" + m.ImageMime + ";base64," + b64)));
                return MiniJson.Obj("role", m.Role, "content", parts);
            }

            return MiniJson.Obj("role", m.Role, "content", content);
        }

        internal static ChatResult ParseChatBody(string body)
        {
            var parsed = MiniJson.AsObject(MiniJson.Parse(body));
            var choices = MiniJson.Get(parsed, "choices") as List<object>;
            if (choices == null || choices.Count == 0)
                throw new LlmException("The model returned no choices - raw response: " + Clip(body, 400), 0, body);

            var choice = MiniJson.AsObject(choices[0]);
            var message = MiniJson.AsObject(MiniJson.Get(choice, "message"));

            var result = new ChatResult
            {
                Content = MiniJson.AsString(MiniJson.Get(message, "content")) ?? MiniJson.AsString(MiniJson.Get(choice, "text")) ?? "",
                FinishReason = MiniJson.AsString(MiniJson.Get(choice, "finish_reason")) ?? "",
                Model = MiniJson.AsString(MiniJson.Get(parsed, "model")) ?? "",
            };

            var usage = MiniJson.AsObject(MiniJson.Get(parsed, "usage"));
            result.PromptTokens = MiniJson.AsInt(MiniJson.Get(usage, "prompt_tokens"));
            result.CompletionTokens = MiniJson.AsInt(MiniJson.Get(usage, "completion_tokens"));

            var calls = MiniJson.Get(message, "tool_calls") as List<object>;
            if (calls != null)
            {
                int n = 0;
                foreach (var raw in calls)
                {
                    var call = ParseToolCall(MiniJson.AsObject(raw), n++);
                    if (call != null) result.ToolCalls.Add(call);
                }
            }

            result.Content = StripThinking(result.Content);
            return result;
        }

        private static ToolCall ParseToolCall(Dictionary<string, object> raw, int index)
        {
            if (raw == null) return null;
            var fn = MiniJson.AsObject(MiniJson.Get(raw, "function")) ?? raw;
            string name = MiniJson.AsString(MiniJson.Get(fn, "name"));
            if (string.IsNullOrWhiteSpace(name)) return null;

            var call = new ToolCall
            {
                Id = MiniJson.AsString(MiniJson.Get(raw, "id")) ?? ("call_" + index),
                Name = name.Trim(),
            };

            object args = MiniJson.GetAny(fn, "arguments", "parameters", "args");
            var asString = args as string;
            if (asString != null)                                         // OpenAI: arguments is a JSON *string*
            {
                var parsed = MiniJson.AsObject(MiniJson.Parse(MiniJson.ExtractJson(asString) ?? "{}"));
                if (parsed != null) call.Args = parsed;
            }
            else if (args is Dictionary<string, object>)                  // Ollama native: already an object
            {
                call.Args = (Dictionary<string, object>)args;
            }
            return call;
        }

        private static async Task<ChatResult> ReadStreamAsync(HttpResponseMessage response, Action<string> onText, CancellationToken ct)
        {
            var result = new ChatResult();
            var content = new StringBuilder();
            var calls = new SortedDictionary<int, ToolCall>();
            var argBuffers = new Dictionary<int, StringBuilder>();

            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    string data = line.Substring(5).Trim();
                    if (data.Length == 0) continue;
                    if (data == "[DONE]") break;

                    var chunk = MiniJson.AsObject(MiniJson.Parse(data));
                    if (chunk == null) continue;

                    if (string.IsNullOrEmpty(result.Model)) result.Model = MiniJson.AsString(MiniJson.Get(chunk, "model")) ?? "";

                    var usage = MiniJson.AsObject(MiniJson.Get(chunk, "usage"));
                    if (usage != null)
                    {
                        result.PromptTokens = MiniJson.AsInt(MiniJson.Get(usage, "prompt_tokens"), result.PromptTokens);
                        result.CompletionTokens = MiniJson.AsInt(MiniJson.Get(usage, "completion_tokens"), result.CompletionTokens);
                    }

                    var choices = MiniJson.Get(chunk, "choices") as List<object>;
                    if (choices == null || choices.Count == 0) continue;
                    var choice = MiniJson.AsObject(choices[0]);

                    string finish = MiniJson.AsString(MiniJson.Get(choice, "finish_reason"));
                    if (!string.IsNullOrEmpty(finish)) result.FinishReason = finish;

                    var delta = MiniJson.AsObject(MiniJson.Get(choice, "delta"));
                    if (delta == null) continue;

                    string piece = MiniJson.AsString(MiniJson.Get(delta, "content"));
                    if (!string.IsNullOrEmpty(piece))
                    {
                        content.Append(piece);
                        onText(HidePartialTag(StripThinking(content.ToString())));
                    }

                    var toolDeltas = MiniJson.Get(delta, "tool_calls") as List<object>;
                    if (toolDeltas != null)
                    {
                        foreach (var rawDelta in toolDeltas)
                        {
                            var td = MiniJson.AsObject(rawDelta);
                            int index = MiniJson.AsInt(MiniJson.Get(td, "index"), calls.Count);
                            ToolCall call;
                            if (!calls.TryGetValue(index, out call))
                            {
                                call = new ToolCall { Id = "call_" + index };
                                calls[index] = call;
                                argBuffers[index] = new StringBuilder();
                            }

                            string id = MiniJson.AsString(MiniJson.Get(td, "id"));
                            if (!string.IsNullOrEmpty(id)) call.Id = id;

                            var fn = MiniJson.AsObject(MiniJson.Get(td, "function"));
                            string name = MiniJson.AsString(MiniJson.Get(fn, "name"));
                            if (!string.IsNullOrEmpty(name)) call.Name = name;

                            object args = MiniJson.Get(fn, "arguments");
                            if (args is string) argBuffers[index].Append((string)args);
                            else if (args is Dictionary<string, object>) call.Args = (Dictionary<string, object>)args;
                        }
                    }
                }
            }

            foreach (var kv in calls)
            {
                string joined = argBuffers[kv.Key].ToString();
                if (joined.Length > 0)
                {
                    var parsed = MiniJson.AsObject(MiniJson.Parse(MiniJson.ExtractJson(joined) ?? "{}"));
                    if (parsed != null) kv.Value.Args = parsed;
                }
                if (!string.IsNullOrWhiteSpace(kv.Value.Name)) result.ToolCalls.Add(kv.Value);
            }

            result.Content = StripThinking(content.ToString());
            return result;
        }

        // ------------------------------------------------------------------ embeddings

        /// <summary>Embeds texts with this client's model. Tries OpenAI's <c>/embeddings</c>, then
        /// Ollama's native <c>/api/embed</c>.</summary>
        public async Task<List<float[]>> EmbedAsync(IList<string> texts, CancellationToken ct = default(CancellationToken))
        {
            if (!IsConfigured) throw new InvalidOperationException("No embedding model configured.");
            var result = new List<float[]>();
            if (texts == null || texts.Count == 0) return result;

            var inputs = texts.Select(t => (object)(t ?? "")).ToList();

            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(60));
                try
                {
                    string body = MiniJson.Serialize(MiniJson.Obj("model", Model, "input", inputs));
                    using (var request = NewRequest(HttpMethod.Post, Endpoint("/embeddings"), body))
                    using (var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false))
                    {
                        string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (response.IsSuccessStatusCode)
                        {
                            var data = MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(text)), "data") as List<object>;
                            if (data != null && data.Count == texts.Count)
                            {
                                foreach (var item in data) result.Add(ToVector(MiniJson.Get(MiniJson.AsObject(item), "embedding")));
                                return result;
                            }
                        }
                    }

                    // Ollama-native fallback
                    string nativeBody = MiniJson.Serialize(MiniJson.Obj("model", Model, "input", inputs));
                    using (var request = NewRequest(HttpMethod.Post, Root + "/api/embed", nativeBody))
                    using (var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false))
                    {
                        string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                            throw new LlmException($"{(int)response.StatusCode} from {Root}/api/embed - {Clip(ErrorText(text), 300)}", (int)response.StatusCode, text);

                        var embeddings = MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(text)), "embeddings") as List<object>;
                        if (embeddings == null || embeddings.Count != texts.Count)
                            throw new LlmException("The embedding model returned an unexpected shape.", 0, text);
                        foreach (var e in embeddings) result.Add(ToVector(e));
                        return result;
                    }
                }
                catch (HttpRequestException ex)
                {
                    throw new LlmException(ConnectionHelp(ex.Message), 0, null, true, ex);
                }
            }
        }

        private static float[] ToVector(object v)
        {
            var list = v as List<object>;
            if (list == null) return new float[0];
            var vec = new float[list.Count];
            for (int i = 0; i < vec.Length; i++) vec[i] = (float)MiniJson.AsDouble(list[i]);
            return vec;
        }

        public static double Cosine(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length == 0 || a.Length != b.Length) return 0;
            double dot = 0, na = 0, nb = 0;
            for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
            return na <= 0 || nb <= 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
        }

        // ------------------------------------------------------------------ models list

        /// <summary>Lists model ids, so the settings page can prove the endpoint works.
        /// Tries OpenAI's <c>/models</c> first, then Ollama's native <c>/api/tags</c>.</summary>
        public async Task<List<string>> ListModelsAsync(CancellationToken ct = default(CancellationToken))
        {
            var models = new List<string>();
            if (string.IsNullOrWhiteSpace(BaseUrl)) return models;

            try
            {
                using (var request = NewRequest(HttpMethod.Get, Endpoint("/models"), null))
                using (var response = await Http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    if (response.IsSuccessStatusCode)
                    {
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var data = MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(body)), "data") as List<object>;
                        if (data != null)
                        {
                            foreach (var item in data)
                            {
                                string id = MiniJson.AsString(MiniJson.Get(MiniJson.AsObject(item), "id"));
                                if (!string.IsNullOrWhiteSpace(id)) models.Add(id);
                            }
                        }
                    }
                }
            }
            catch { /* fall through to the Ollama endpoint below */ }

            if (models.Count == 0)
            {
                try
                {
                    using (var request = NewRequest(HttpMethod.Get, Root + "/api/tags", null))
                    using (var response = await Http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var tags = MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(body)), "models") as List<object>;
                            if (tags != null)
                            {
                                foreach (var item in tags)
                                {
                                    string name = MiniJson.AsString(MiniJson.Get(MiniJson.AsObject(item), "name"));
                                    if (!string.IsNullOrWhiteSpace(name)) models.Add(name);
                                }
                            }
                        }
                    }
                }
                catch { /* offline - the caller reports that */ }
            }

            models.Sort(StringComparer.OrdinalIgnoreCase);
            return models;
        }

        // ------------------------------------------------------------------ helpers

        private static readonly Regex ThinkBlock = new Regex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase);

        /// <summary>Removes reasoning blocks that thinking models (Qwen3, DeepSeek-R1, ...) put in
        /// the visible text. Also copes with an unclosed block (cut off by the token limit) and a
        /// lone closing tag (when the chat template opened the block itself).</summary>
        public static string StripThinking(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";

            string s = ThinkBlock.Replace(text, "");

            int open = s.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
            if (open >= 0) s = s.Substring(0, open);

            int close = s.IndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (close >= 0) s = s.Substring(close + "</think>".Length);

            return s.Trim();
        }

        /// <summary>While streaming, a half-arrived "&lt;thi" must not flash on screen.</summary>
        private static string HidePartialTag(string s)
        {
            const string tag = "<think>";
            for (int len = Math.Min(tag.Length - 1, s.Length); len >= 1; len--)
                if (s.EndsWith(tag.Substring(0, len), StringComparison.OrdinalIgnoreCase)) return s.Substring(0, s.Length - len);
            return s;
        }

        /// <summary>Kept for existing callers: JSON string escaping.</summary>
        public static string JsonEscape(string s) => MiniJson.Escape(s);

        private static string ErrorText(string body)
        {
            var obj = MiniJson.AsObject(MiniJson.Parse(body ?? ""));
            object error = MiniJson.Get(obj, "error");
            var errObj = error as Dictionary<string, object>;
            if (errObj != null) return MiniJson.AsString(MiniJson.Get(errObj, "message")) ?? body;
            return error as string ?? body;
        }

        public static string Clip(string s, int max) =>
            string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s.Substring(0, max) + "...");
    }
}
