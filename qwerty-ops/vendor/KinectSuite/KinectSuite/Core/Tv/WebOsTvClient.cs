using System;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace KinectSuite.Core.Tv
{
    /// <summary>
    /// Controls an LG webOS Smart TV (the platform LG has used across its "UA", "UB",
    /// "UH", "SK", "NANO", "OLED" etc. TV lines for years, including the UA80 series)
    /// over the local network, using webOS's second-screen control protocol:
    ///  - A WebSocket to <c>ws://&lt;tv-ip&gt;:3000/</c> for "ssap://" JSON-RPC-ish requests
    ///    (volume, channel, launching apps, ...).
    ///  - A *second* WebSocket, whose URL the TV hands you back after you request
    ///    <c>ssap://com.webos.service.networkinput/getPointerInputSocket</c>, for mouse-style
    ///    pointer movement and button presses (this is how the point-to-move Magic Remote
    ///    cursor works, and it's what we drive from a tracked hand position).
    ///
    /// Pairing: the first connection sends a "manifest" describing what permissions this
    /// app wants; the TV shows an on-screen prompt for the user to accept once, and
    /// returns a persistent "client-key" which is then reused for silent reconnects.
    /// Store that key (see <see cref="AppConfig.Keys.TvClientKey"/>) so you don't have to
    /// accept the prompt every single time the app starts.
    ///
    /// This protocol is unencrypted, unauthenticated beyond the pairing prompt, and LAN-
    /// only by design (the TV only accepts it from devices on the same network) - the
    /// same mechanism the official LG ThinQ / "LG TV Plus" phone apps use.
    /// </summary>
    public class WebOsTvClient : IDisposable
    {
        private ClientWebSocket _commandSocket;
        private ClientWebSocket _pointerSocket;
        private CancellationTokenSource _cts;
        private int _requestId;

        public bool IsConnected => _commandSocket != null && _commandSocket.State == WebSocketState.Open;
        public bool HasPointerControl => _pointerSocket != null && _pointerSocket.State == WebSocketState.Open;
        public string ClientKey { get; private set; }

        public event EventHandler<string> PairingPromptShown;
        public event EventHandler ConnectedAndRegistered;
        public event EventHandler<string> ConnectionError;

        private const string ManifestJson = @"{
            ""manifestVersion"": 1,
            ""appVersion"": ""1.0"",
            ""signed"": false,
            ""permissions"": [
                ""LAUNCH"", ""LAUNCH_WEBAPP"", ""APP_TO_APP"", ""CLOSE"", ""TEST_OPEN"",
                ""TEST_PROTECTED"", ""CONTROL_AUDIO"", ""CONTROL_DISPLAY"", ""CONTROL_INPUT_JOYSTICK"",
                ""CONTROL_INPUT_MEDIA_RECORDING"", ""CONTROL_INPUT_MEDIA_PLAYBACK"", ""CONTROL_INPUT_TV"",
                ""CONTROL_POWER"", ""READ_APP_STATUS"", ""READ_CURRENT_CHANNEL"", ""READ_INPUT_DEVICE_LIST"",
                ""READ_NETWORK_STATE"", ""READ_RUNNING_APPS"", ""READ_TV_CHANNEL_LIST"", ""WRITE_NOTIFICATION_TOAST"",
                ""READ_POWER_STATE"", ""READ_COUNTRY_INFO"", ""CONTROL_INPUT_TEXT"", ""CONTROL_MOUSE_AND_KEYBOARD""
            ]
        }";

        public async Task<bool> ConnectAsync(string tvIpAddress, string savedClientKey)
        {
            try
            {
                Disconnect();
                ClientKey = savedClientKey;
                _cts = new CancellationTokenSource();
                _commandSocket = new ClientWebSocket();
                await _commandSocket.ConnectAsync(new Uri($"ws://{tvIpAddress}:3000/"), _cts.Token);

                _ = Task.Run(() => CommandReceiveLoop(tvIpAddress));

                await SendRawAsync(_commandSocket, BuildRegisterMessage(savedClientKey));
                return true;
            }
            catch (Exception ex)
            {
                ConnectionError?.Invoke(this, ex.Message);
                return false;
            }
        }

        private static string BuildRegisterMessage(string savedClientKey)
        {
            string manifestCompact = Regex.Replace(ManifestJson, @"\s+", "");
            string payload = string.IsNullOrEmpty(savedClientKey)
                ? "{\"pairingType\":\"PROMPT\",\"manifest\":" + manifestCompact + "}"
                : "{\"pairingType\":\"PROMPT\",\"client-key\":\"" + savedClientKey + "\",\"manifest\":" + manifestCompact + "}";
            return "{\"type\":\"register\",\"id\":\"register_0\",\"payload\":" + payload + "}";
        }

        private async Task CommandReceiveLoop(string tvIpAddress)
        {
            var buffer = new byte[8192];
            try
            {
                while (_commandSocket.State == WebSocketState.Open && !_cts.IsCancellationRequested)
                {
                    var result = await _commandSocket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    string text = Encoding.UTF8.GetString(buffer, 0, result.Count);

                    if (text.Contains("\"pairingType\":\"PROMPT\"") || text.Contains("\"type\":\"response\"") && text.Contains("PROMPT"))
                    {
                        PairingPromptShown?.Invoke(this, "Accept the pairing prompt on your TV screen.");
                    }

                    if (text.Contains("\"type\":\"registered\""))
                    {
                        var match = Regex.Match(text, "\"client-key\"\\s*:\\s*\"([^\"]+)\"");
                        if (match.Success) ClientKey = match.Groups[1].Value;
                        ConnectedAndRegistered?.Invoke(this, EventArgs.Empty);
                        await OpenPointerSocketAsync(tvIpAddress);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_cts.IsCancellationRequested)
                    ConnectionError?.Invoke(this, ex.Message);
            }
        }

        private async Task OpenPointerSocketAsync(string tvIpAddress)
        {
            try
            {
                string reqId = NextId();
                var tcs = new TaskCompletionSource<string>();

                void Handler(object s, string msg)
                {
                    if (msg.Contains(reqId) && msg.Contains("socketPath"))
                    {
                        var m = Regex.Match(msg, "\"socketPath\"\\s*:\\s*\"([^\"]+)\"");
                        if (m.Success) tcs.TrySetResult(m.Groups[1].Value.Replace("\\/", "/"));
                    }
                }

                // Piggyback on the raw receive loop by temporarily peeking - simplest reliable
                // approach here is a short dedicated request/response since this only happens once per connection.
                await SendRawAsync(_commandSocket, $"{{\"type\":\"request\",\"id\":\"{reqId}\",\"uri\":\"ssap://com.webos.service.networkinput/getPointerInputSocket\"}}");

                var buffer = new byte[4096];
                var receiveTask = _commandSocket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                var completed = await Task.WhenAny(receiveTask, Task.Delay(5000));
                if (completed != receiveTask) return;

                var result = await receiveTask;
                string text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                var socketMatch = Regex.Match(text, "\"socketPath\"\\s*:\\s*\"([^\"]+)\"");
                if (!socketMatch.Success) return;

                string socketUrl = socketMatch.Groups[1].Value.Replace("\\/", "/");
                _pointerSocket = new ClientWebSocket();
                await _pointerSocket.ConnectAsync(new Uri(socketUrl), _cts.Token);
            }
            catch (Exception ex)
            {
                ConnectionError?.Invoke(this, "Pointer socket unavailable: " + ex.Message);
            }
        }

        // --- High-level commands over the main command socket ---

        public Task SetVolumeAsync(int volume0to100) =>
            RequestAsync("ssap://audio/setVolume", $"{{\"volume\":{Math.Max(0, Math.Min(100, volume0to100))}}}");

        public Task VolumeUpAsync() => RequestAsync("ssap://audio/volumeUp", "{}");
        public Task VolumeDownAsync() => RequestAsync("ssap://audio/volumeDown", "{}");
        public Task SetMuteAsync(bool mute) => RequestAsync("ssap://audio/setMute", $"{{\"mute\":{mute.ToString().ToLowerInvariant()}}}");
        public Task ChannelUpAsync() => RequestAsync("ssap://tv/channelUp", "{}");
        public Task ChannelDownAsync() => RequestAsync("ssap://tv/channelDown", "{}");
        public Task LaunchAppAsync(string appId) => RequestAsync("ssap://com.webos.applicationManager/launch", $"{{\"id\":\"{appId}\"}}");
        public Task TurnOffAsync() => RequestAsync("ssap://system/turnOff", "{}");
        public Task ShowToastAsync(string message) => RequestAsync("ssap://system.notifications/createToast", $"{{\"message\":\"{message.Replace("\"", "'")}\"}}");

        private Task RequestAsync(string uri, string payloadJson)
        {
            if (!IsConnected) return Task.CompletedTask;
            string msg = $"{{\"type\":\"request\",\"id\":\"{NextId()}\",\"uri\":\"{uri}\",\"payload\":{payloadJson}}}";
            return SendRawAsync(_commandSocket, msg);
        }

        // --- Pointer socket: cursor movement and remote-style button presses ---

        public Task MovePointerAsync(double dx, double dy)
        {
            if (!HasPointerControl) return Task.CompletedTask;
            string msg = $"type:move\ndx:{dx.ToString(System.Globalization.CultureInfo.InvariantCulture)}\ndy:{dy.ToString(System.Globalization.CultureInfo.InvariantCulture)}\ndown:0\n\n";
            return SendTextAsync(_pointerSocket, msg);
        }

        public Task ClickAsync()
        {
            if (!HasPointerControl) return Task.CompletedTask;
            return SendTextAsync(_pointerSocket, "type:click\n\n");
        }

        /// <summary>name examples: HOME, BACK, ENTER, VOLUMEUP, VOLUMEDOWN, CHANNELUP,
        /// CHANNELDOWN, MUTE, DASH, RED, GREEN, YELLOW, BLUE, MENU, INFO, EXIT.</summary>
        public Task SendButtonAsync(string name)
        {
            if (!HasPointerControl) return Task.CompletedTask;
            return SendTextAsync(_pointerSocket, $"type:button\nname:{name}\n\n");
        }

        private string NextId() => "req_" + Interlocked.Increment(ref _requestId);

        private Task SendRawAsync(ClientWebSocket socket, string json)
        {
            if (socket == null || socket.State != WebSocketState.Open) return Task.CompletedTask;
            var bytes = Encoding.UTF8.GetBytes(json);
            return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token);
        }

        // The pointer socket uses a plain-text "key:value\n" mini-protocol (not JSON) - this
        // is the actual webOS pointer-input wire format, not a mistake.
        private Task SendTextAsync(ClientWebSocket socket, string text)
        {
            if (socket == null || socket.State != WebSocketState.Open) return Task.CompletedTask;
            var bytes = Encoding.UTF8.GetBytes(text);
            return socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token);
        }

        public void Disconnect()
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }
            try { _pointerSocket?.Abort(); _pointerSocket?.Dispose(); } catch { /* ignore */ }
            try { _commandSocket?.Abort(); _commandSocket?.Dispose(); } catch { /* ignore */ }
            _pointerSocket = null;
            _commandSocket = null;
        }

        public void Dispose() => Disconnect();
    }
}
