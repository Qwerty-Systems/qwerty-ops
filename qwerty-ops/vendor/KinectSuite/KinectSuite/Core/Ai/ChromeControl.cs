using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    public class ChromeTab
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Url { get; set; }
        public string WebSocketDebuggerUrl { get; set; }
        public override string ToString() => $"{Title}  [{Url}]";
    }

    /// <summary>
    /// Drives a real Chrome through the DevTools Protocol - the "Chrome MCP" half of browser
    /// control. Chrome has to be started with <c>--remote-debugging-port</c>
    /// (<see cref="Launch"/> does exactly that); after that this class talks to the plain-HTTP
    /// discovery endpoints (<c>/json/version</c>, <c>/json/list</c>, <c>/json/new</c>,
    /// <c>/json/close/...</c>) and to each tab's WebSocket for <c>Runtime.evaluate</c> and
    /// <c>Page.navigate</c>. No extension, no driver, no extra dependency.
    /// </summary>
    public class ChromeControl
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        public int Port { get; set; } = 9222;

        private string Root => $"http://127.0.0.1:{Port}";

        /// <summary>True when a Chrome with the debugging port open is answering.</summary>
        public bool IsReachable()
        {
            try { GetVersion(); return true; }
            catch { return false; }
        }

        public string GetVersion()
        {
            string body = HttpGet($"{Root}/json/version");
            var parsed = MiniJson.AsObject(MiniJson.Parse(body));
            string browser = MiniJson.AsString(MiniJson.Get(parsed, "Browser"));
            return string.IsNullOrWhiteSpace(browser) ? body : browser;
        }

        public List<ChromeTab> ListTabs()
        {
            var tabs = new List<ChromeTab>();
            string body = HttpGet($"{Root}/json/list");
            if (!(MiniJson.Parse(body) is List<object> items)) return tabs;

            foreach (var item in items)
            {
                var obj = MiniJson.AsObject(item);
                if (obj == null) continue;

                string type = MiniJson.AsString(MiniJson.Get(obj, "type"));
                if (!string.IsNullOrEmpty(type) && !string.Equals(type, "page", StringComparison.OrdinalIgnoreCase)) continue;

                tabs.Add(new ChromeTab
                {
                    Id = MiniJson.AsString(MiniJson.Get(obj, "id")),
                    Title = MiniJson.AsString(MiniJson.Get(obj, "title")),
                    Url = MiniJson.AsString(MiniJson.Get(obj, "url")),
                    WebSocketDebuggerUrl = MiniJson.AsString(MiniJson.Get(obj, "webSocketDebuggerUrl")),
                });
            }
            return tabs;
        }

        /// <summary>Opens a new tab. Modern Chrome requires PUT for /json/new (it used to be
        /// GET), so try PUT first and fall back to GET.</summary>
        public ChromeTab OpenTab(string url)
        {
            string escaped = Uri.EscapeDataString(url ?? "about:blank");
            string body;
            try { body = HttpPut($"{Root}/json/new?{escaped}"); }
            catch { body = HttpGet($"{Root}/json/new?{escaped}"); }

            var obj = MiniJson.AsObject(MiniJson.Parse(body));
            return new ChromeTab
            {
                Id = MiniJson.AsString(MiniJson.Get(obj, "id")),
                Title = MiniJson.AsString(MiniJson.Get(obj, "title")),
                Url = MiniJson.AsString(MiniJson.Get(obj, "url")),
                WebSocketDebuggerUrl = MiniJson.AsString(MiniJson.Get(obj, "webSocketDebuggerUrl")),
            };
        }

        public bool CloseTab(string tabId)
        {
            if (string.IsNullOrWhiteSpace(tabId)) return false;
            HttpGet($"{Root}/json/close/{Uri.EscapeDataString(tabId)}");
            return true;
        }

        /// <summary>Evaluates JavaScript in a tab (the first page tab by default) and returns the
        /// result as text. This is the "do anything in the page" escape hatch.</summary>
        public async Task<string> RunJavaScriptAsync(string expression, string tabId = null, CancellationToken ct = default)
        {
            var tab = ResolveTab(tabId);
            var result = await SendCdpAsync(tab.WebSocketDebuggerUrl, "Runtime.evaluate",
                $"{{\"expression\":\"{LlmClient.JsonEscape(expression)}\",\"returnByValue\":true,\"awaitPromise\":true}}", ct)
                .ConfigureAwait(false);

            var inner = MiniJson.AsObject(MiniJson.Get(result, "result"));
            string value = MiniJson.AsString(MiniJson.Get(inner, "value"));
            if (value != null) return value;

            string description = MiniJson.AsString(MiniJson.Get(inner, "description"));
            return description ?? "";
        }

        public async Task<string> NavigateAsync(string url, string tabId = null, CancellationToken ct = default)
        {
            var tab = ResolveTab(tabId);
            var result = await SendCdpAsync(tab.WebSocketDebuggerUrl, "Page.navigate",
                $"{{\"url\":\"{LlmClient.JsonEscape(url)}\"}}", ct).ConfigureAwait(false);

            string errorText = MiniJson.AsString(MiniJson.Get(result, "errorText"));
            if (!string.IsNullOrEmpty(errorText)) throw new InvalidOperationException("Chrome could not navigate: " + errorText);

            string frameId = MiniJson.AsString(MiniJson.Get(result, "frameId"));
            return string.IsNullOrEmpty(frameId) ? "ok" : "ok (" + frameId + ")";
        }

        private ChromeTab ResolveTab(string tabId)
        {
            var tabs = ListTabs();
            if (tabs.Count == 0)
                throw new InvalidOperationException(
                    $"Chrome has no page tabs (or nothing is listening on port {Port}). Use chrome_launch, or start Chrome with --remote-debugging-port={Port}.");

            if (!string.IsNullOrWhiteSpace(tabId))
                foreach (var tab in tabs)
                    if (string.Equals(tab.Id, tabId, StringComparison.OrdinalIgnoreCase)) return tab;

            return tabs[0];
        }

        /// <summary>One CDP request/response over the tab's WebSocket: sends the command, reads
        /// until the matching id comes back, and returns the parsed <c>result</c> object.</summary>
        private static async Task<Dictionary<string, object>> SendCdpAsync(string webSocketUrl, string method, string paramsJson, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(webSocketUrl))
                throw new InvalidOperationException("That Chrome target exposes no debugger WebSocket (only page tabs do).");

            using (var socket = new ClientWebSocket())
            {
                await socket.ConnectAsync(new Uri(webSocketUrl), ct).ConfigureAwait(false);

                string request = $"{{\"id\":1,\"method\":\"{method}\",\"params\":{paramsJson}}}";
                var requestBytes = Encoding.UTF8.GetBytes(request);
                await socket.SendAsync(new ArraySegment<byte>(requestBytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);

                var buffer = new byte[64 * 1024];
                var accumulated = new StringBuilder();

                while (socket.State == WebSocketState.Open)
                {
                    var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close) break;

                    accumulated.Append(Encoding.UTF8.GetString(buffer, 0, received.Count));
                    if (!received.EndOfMessage) continue;   // keep reading this frame

                    string message = accumulated.ToString();
                    accumulated.Clear();

                    var parsed = MiniJson.AsObject(MiniJson.Parse(message));
                    if (parsed == null || MiniJson.AsInt(MiniJson.Get(parsed, "id"), -1) != 1) continue;  // an event, not our reply

                    var error = MiniJson.AsObject(MiniJson.Get(parsed, "error"));
                    if (error != null)
                        throw new InvalidOperationException("Chrome CDP error: " + MiniJson.AsString(MiniJson.Get(error, "message")));

                    return MiniJson.AsObject(MiniJson.Get(parsed, "result")) ?? new Dictionary<string, object>();
                }
            }

            throw new InvalidOperationException("Chrome closed the debugger connection before replying.");
        }

        private static string HttpGet(string url)
        {
            using (var response = Http.GetAsync(url).GetAwaiter().GetResult())
            {
                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"{(int)response.StatusCode} {response.ReasonPhrase} from {url}");
                return body;
            }
        }

        private static string HttpPut(string url)
        {
            using (var response = Http.PutAsync(url, null).GetAwaiter().GetResult())
            {
                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"{(int)response.StatusCode} {response.ReasonPhrase} from {url}");
                return body;
            }
        }

        /// <summary>Finds chrome.exe without hardcoding a drive: the App Paths registry key
        /// first (that covers every install location), then the three default folders.</summary>
        public static string FindChromePath()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe"))
                {
                    if (key?.GetValue(null) is string fromRegistry && File.Exists(fromRegistry)) return fromRegistry;
                }
            }
            catch { /* fall through to the folder probes */ }

            foreach (var candidate in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
            })
            {
                if (File.Exists(candidate)) return candidate;
            }

            return null;
        }

        /// <summary>
        /// Starts Chrome with the debugging port open and a dedicated profile directory. The
        /// separate profile matters: an already-running Chrome cannot be retro-fitted with a
        /// debugging port, so this launches a second, controllable instance instead of
        /// disturbing the browser you are actually using.
        /// </summary>
        public static Process Launch(int port, string startUrl = null)
        {
            string chrome = FindChromePath();
            if (chrome == null)
                throw new InvalidOperationException("chrome.exe was not found. Install Chrome, or start it yourself with --remote-debugging-port=" + port);

            string profile = Path.Combine(Path.GetTempPath(), "KinectSuiteChromeProfile");
            Directory.CreateDirectory(profile);

            var info = new ProcessStartInfo(chrome)
            {
                UseShellExecute = false,
                Arguments = $"--remote-debugging-port={port} --user-data-dir=\"{profile}\" " +
                            "--no-first-run --no-default-browser-check " +
                            (string.IsNullOrWhiteSpace(startUrl) ? "" : "\"" + startUrl + "\""),
            };
            return Process.Start(info);
        }
    }
}
