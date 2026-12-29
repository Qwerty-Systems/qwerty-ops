using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    public sealed class InstalledModel
    {
        public string Name = "";
        public long SizeBytes;
        public string ParameterSize = "";
        public string Quantization = "";
        public string Family = "";

        public double SizeGb => SizeBytes / 1073741824.0;
        public override string ToString() => Name + "  " + SizeGb.ToString("0.0") + " GB";
    }

    public sealed class RunningModel
    {
        public string Name = "";
        public long SizeBytes;
        public long VramBytes;
        public string Expires = "";
    }

    public sealed class PullProgress
    {
        public string Status = "";
        public long Completed;
        public long Total;
        public double Percent => Total > 0 ? Math.Min(100.0, Completed * 100.0 / Total) : 0;
        public bool Done;
        public string Error;
    }

    /// <summary>
    /// Talks to Ollama's native management API (not the OpenAI-compatible one): which models are
    /// installed, which are loaded in RAM right now, pulling a model with a progress callback,
    /// deleting, and warming/unloading. This is what lets the Agent page install the small models
    /// for you instead of sending you to a terminal, and what keeps a 24/7 agent from hoarding
    /// RAM (the always-on router stays loaded; the big brain is unloaded after a few idle minutes).
    /// </summary>
    public sealed class OllamaAdmin
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        private readonly string _root;

        public OllamaAdmin(string baseUrl)
        {
            string root = (baseUrl ?? "").Trim().TrimEnd('/');
            if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root = root.Substring(0, root.Length - 3);
            _root = string.IsNullOrEmpty(root) ? "http://127.0.0.1:11434" : root;
        }

        public static OllamaAdmin FromConfig()
        {
            string url = AppConfig.Get(AppConfig.Keys.AiBaseUrl, "");
            return new OllamaAdmin(string.IsNullOrWhiteSpace(url) ? "http://127.0.0.1:11434" : url);
        }

        public string Root => _root;

        private static CancellationTokenSource Limit(CancellationToken ct, int seconds)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(seconds));
            return cts;
        }

        public async Task<string> VersionAsync(CancellationToken ct = default(CancellationToken))
        {
            try
            {
                using (var cts = Limit(ct, 5))
                using (var response = await Http.GetAsync(_root + "/api/version", cts.Token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return MiniJson.AsString(MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(body)), "version"));
                }
            }
            catch { return null; }
        }

        public async Task<bool> IsReachableAsync(CancellationToken ct = default(CancellationToken)) =>
            await VersionAsync(ct).ConfigureAwait(false) != null;

        public async Task<List<InstalledModel>> ListInstalledAsync(CancellationToken ct = default(CancellationToken))
        {
            var result = new List<InstalledModel>();
            using (var cts = Limit(ct, 10))
            using (var response = await Http.GetAsync(_root + "/api/tags", cts.Token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var models = MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(body)), "models") as List<object>;
                if (models == null) return result;

                foreach (var raw in models)
                {
                    var m = MiniJson.AsObject(raw);
                    var details = MiniJson.AsObject(MiniJson.Get(m, "details"));
                    result.Add(new InstalledModel
                    {
                        Name = MiniJson.AsString(MiniJson.Get(m, "name")) ?? MiniJson.AsString(MiniJson.Get(m, "model")) ?? "",
                        SizeBytes = (long)MiniJson.AsDouble(MiniJson.Get(m, "size")),
                        ParameterSize = MiniJson.AsString(MiniJson.Get(details, "parameter_size")) ?? "",
                        Quantization = MiniJson.AsString(MiniJson.Get(details, "quantization_level")) ?? "",
                        Family = MiniJson.AsString(MiniJson.Get(details, "family")) ?? "",
                    });
                }
            }
            return result.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public async Task<List<RunningModel>> RunningAsync(CancellationToken ct = default(CancellationToken))
        {
            var result = new List<RunningModel>();
            try
            {
                using (var cts = Limit(ct, 5))
                using (var response = await Http.GetAsync(_root + "/api/ps", cts.Token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return result;
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var models = MiniJson.Get(MiniJson.AsObject(MiniJson.Parse(body)), "models") as List<object>;
                    if (models == null) return result;
                    foreach (var raw in models)
                    {
                        var m = MiniJson.AsObject(raw);
                        result.Add(new RunningModel
                        {
                            Name = MiniJson.AsString(MiniJson.Get(m, "name")) ?? "",
                            SizeBytes = (long)MiniJson.AsDouble(MiniJson.Get(m, "size")),
                            VramBytes = (long)MiniJson.AsDouble(MiniJson.Get(m, "size_vram")),
                            Expires = MiniJson.AsString(MiniJson.Get(m, "expires_at")) ?? "",
                        });
                    }
                }
            }
            catch { /* Ollama not running: nothing is loaded */ }
            return result;
        }

        /// <summary>Downloads a model, reporting progress as Ollama streams it. Returns true on success.</summary>
        public async Task<bool> PullAsync(string model, Action<PullProgress> progress, CancellationToken ct = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("model is required");
            Action<PullProgress> report = progress ?? (p => { });

            var body = MiniJson.Serialize(MiniJson.Obj("model", model.Trim(), "name", model.Trim(), "stream", true));
            using (var request = new HttpRequestMessage(HttpMethod.Post, _root + "/api/pull"))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                try
                {
                    using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string err = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            report(new PullProgress { Error = (int)response.StatusCode + " " + LlmClient.Clip(err, 200), Done = true });
                            return false;
                        }

                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            string line;
                            bool success = false;
                            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                            {
                                ct.ThrowIfCancellationRequested();
                                if (line.Length == 0) continue;

                                var obj = MiniJson.AsObject(MiniJson.Parse(line));
                                string error = MiniJson.AsString(MiniJson.Get(obj, "error"));
                                if (!string.IsNullOrEmpty(error))
                                {
                                    report(new PullProgress { Error = error, Done = true });
                                    return false;
                                }

                                string status = MiniJson.AsString(MiniJson.Get(obj, "status")) ?? "";
                                if (status == "success") success = true;

                                report(new PullProgress
                                {
                                    Status = status,
                                    Completed = (long)MiniJson.AsDouble(MiniJson.Get(obj, "completed")),
                                    Total = (long)MiniJson.AsDouble(MiniJson.Get(obj, "total")),
                                    Done = success,
                                });
                            }
                            return success;
                        }
                    }
                }
                catch (HttpRequestException ex)
                {
                    report(new PullProgress { Error = "Ollama isn't reachable at " + _root + " (" + ex.Message + ")", Done = true });
                    return false;
                }
            }
        }

        public async Task<bool> DeleteAsync(string model, CancellationToken ct = default(CancellationToken))
        {
            var body = MiniJson.Serialize(MiniJson.Obj("model", model, "name", model));
            using (var request = new HttpRequestMessage(HttpMethod.Delete, _root + "/api/delete"))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (var cts = Limit(ct, 30))
                using (var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false))
                    return response.IsSuccessStatusCode;
            }
        }

        /// <summary>Loads a model into RAM now (so the first real request is fast) and keeps it
        /// there for <paramref name="keepAlive"/> ("30m", "-1" = forever).</summary>
        public Task<bool> WarmAsync(string model, string keepAlive, CancellationToken ct = default(CancellationToken)) =>
            SetKeepAliveAsync(model, keepAlive, ct);

        /// <summary>Evicts a model from RAM immediately.</summary>
        public Task<bool> UnloadAsync(string model, CancellationToken ct = default(CancellationToken)) =>
            SetKeepAliveAsync(model, "0", ct);

        private async Task<bool> SetKeepAliveAsync(string model, string keepAlive, CancellationToken ct)
        {
            try
            {
                object keep = keepAlive;
                int n;
                if (int.TryParse(keepAlive, out n)) keep = n;       // Ollama wants a number for "0" and "-1"

                var body = MiniJson.Serialize(MiniJson.Obj("model", model, "keep_alive", keep));
                using (var request = new HttpRequestMessage(HttpMethod.Post, _root + "/api/generate"))
                {
                    request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (var cts = Limit(ct, 120))
                    using (var response = await Http.SendAsync(request, cts.Token).ConfigureAwait(false))
                        return response.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }
    }
}
