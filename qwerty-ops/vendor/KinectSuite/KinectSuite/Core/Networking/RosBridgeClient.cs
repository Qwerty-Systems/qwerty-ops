using System;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KinectSuite.Core.Networking
{
    /// <summary>
    /// A minimal client for <c>rosbridge_suite</c> (the standard ROS &lt;-&gt; WebSocket/JSON
    /// bridge: http://wiki.ros.org/rosbridge_suite). This is how a plain Windows/.NET app
    /// talks to a ROS 1 or ROS 2 robot without installing any ROS client libraries on
    /// Windows - you run <c>roslaunch rosbridge_server rosbridge_websocket.launch</c> (or
    /// the ROS 2 equivalent) on the robot/Linux side, point this at
    /// <c>ws://&lt;robot-ip&gt;:9090</c>, and it speaks the rosbridge JSON protocol directly.
    ///
    /// Two things this suite uses it for out of the box:
    ///  - Publishing <see cref="SkeletonSnapshot"/> data as a std_msgs/String topic, so any
    ///    ROS node can subscribe to raw joint positions.
    ///  - Publishing geometry_msgs/Twist to a configurable topic (default /cmd_vel) for
    ///    body-lean teleop of a mobile robot - see the Robotics Hub page.
    /// </summary>
    public class RosBridgeClient : IDisposable
    {
        private ClientWebSocket _socket;
        private CancellationTokenSource _cts;

        public bool IsConnected => _socket != null && _socket.State == WebSocketState.Open;
        public event EventHandler<string> MessageReceived;
        public event EventHandler<string> ConnectionError;

        public async Task<bool> ConnectAsync(string url)
        {
            try
            {
                Disconnect();
                _socket = new ClientWebSocket();
                _cts = new CancellationTokenSource();
                await _socket.ConnectAsync(new Uri(url), _cts.Token);
                _ = Task.Run(ReceiveLoop);
                return true;
            }
            catch (Exception ex)
            {
                ConnectionError?.Invoke(this, ex.Message);
                return false;
            }
        }

        public void Disconnect()
        {
            try
            {
                _cts?.Cancel();
                if (_socket != null && (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.Connecting))
                {
                    _socket.Abort();
                }
                _socket?.Dispose();
            }
            catch { /* best effort */ }
            finally
            {
                _socket = null;
            }
        }

        /// <summary>Sends an <c>advertise</c> op so rosbridge knows a topic is coming, then
        /// leaves it advertised for subsequent publishes. Safe to call once per topic.</summary>
        public Task AdvertiseAsync(string topic, string rosType) =>
            SendRawAsync($"{{\"op\":\"advertise\",\"topic\":\"{Escape(topic)}\",\"type\":\"{Escape(rosType)}\"}}");

        public Task UnadvertiseAsync(string topic) =>
            SendRawAsync($"{{\"op\":\"unadvertise\",\"topic\":\"{Escape(topic)}\"}}");

        /// <summary>Publishes a std_msgs/String containing the snapshot's JSON representation.</summary>
        public Task PublishSkeletonAsync(string topic, SkeletonSnapshot snapshot)
        {
            string dataEscaped = Escape(snapshot.ToJson());
            string msg = $"{{\"op\":\"publish\",\"topic\":\"{Escape(topic)}\",\"msg\":{{\"data\":\"{dataEscaped}\"}}}}";
            return SendRawAsync(msg);
        }

        /// <summary>Publishes a geometry_msgs/Twist - the standard ROS message for driving a
        /// mobile robot base. linearX is forward/back speed (m/s), angularZ is turn rate (rad/s).</summary>
        public Task PublishTwistAsync(string topic, double linearX, double angularZ)
        {
            string lx = linearX.ToString("F4", CultureInfo.InvariantCulture);
            string az = angularZ.ToString("F4", CultureInfo.InvariantCulture);
            string msg = "{\"op\":\"publish\",\"topic\":\"" + Escape(topic) + "\",\"msg\":{" +
                         "\"linear\":{\"x\":" + lx + ",\"y\":0,\"z\":0}," +
                         "\"angular\":{\"x\":0,\"y\":0,\"z\":" + az + "}}}";
            return SendRawAsync(msg);
        }

        public Task SendRawAsync(string json)
        {
            if (!IsConnected) return Task.CompletedTask;
            var bytes = Encoding.UTF8.GetBytes(json);
            return _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token);
        }

        private async Task ReceiveLoop()
        {
            var buffer = new byte[8192];
            try
            {
                while (_socket != null && _socket.State == WebSocketState.Open && !_cts.IsCancellationRequested)
                {
                    var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token);
                    if (result.MessageType == WebSocketMessageType.Close) break;
                    var text = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    MessageReceived?.Invoke(this, text);
                }
            }
            catch (Exception ex)
            {
                if (!_cts.IsCancellationRequested)
                    ConnectionError?.Invoke(this, ex.Message);
            }
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        public void Dispose() => Disconnect();
    }
}
