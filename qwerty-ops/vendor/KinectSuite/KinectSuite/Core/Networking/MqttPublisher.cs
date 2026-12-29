using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Client;

namespace KinectSuite.Core.Networking
{
    /// <summary>
    /// Publishes gesture and skeleton events to an MQTT broker (Mosquitto, Home
    /// Assistant's built-in broker, AWS IoT Core, etc.) using the <c>MQTTnet</c> NuGet
    /// package (v4 client API). This is the easiest path for general electronics/IoT
    /// tinkering: an ESP32/ESP8266 running a simple MQTT client can react to
    /// <c>kinect/gesture/Jump</c> or similar topics with zero knowledge of Kinect,
    /// Windows, or this app.
    ///
    /// Topics published (prefix configurable, default "kinect"):
    ///   {prefix}/gesture/{GestureType}   payload: JSON gesture event
    ///   {prefix}/skeleton                payload: JSON skeleton snapshot (throttled ~10Hz)
    /// </summary>
    public class MqttPublisher : IDisposable
    {
        private IMqttClient _client;
        private string _topicPrefix = "kinect";

        public bool IsConnected => _client != null && _client.IsConnected;
        public event EventHandler<string> ConnectionError;

        public async Task<bool> ConnectAsync(string host, int port, string topicPrefix)
        {
            try
            {
                await DisconnectAsync();
                _topicPrefix = string.IsNullOrWhiteSpace(topicPrefix) ? "kinect" : topicPrefix.TrimEnd('/');

                var factory = new MqttFactory();
                _client = factory.CreateMqttClient();

                var options = new MqttClientOptionsBuilder()
                    .WithTcpServer(host, port <= 0 ? 1883 : port)
                    .WithClientId("KinectSuite-" + Guid.NewGuid().ToString("N").Substring(0, 8))
                    .WithCleanSession()
                    .Build();

                var result = await _client.ConnectAsync(options, CancellationToken.None);
                return result.ResultCode == MqttClientConnectResultCode.Success;
            }
            catch (Exception ex)
            {
                ConnectionError?.Invoke(this, ex.Message);
                return false;
            }
        }

        public async Task DisconnectAsync()
        {
            try
            {
                if (_client != null && _client.IsConnected)
                    await _client.DisconnectAsync();
            }
            catch { /* best effort */ }
            finally
            {
                _client?.Dispose();
                _client = null;
            }
        }

        public Task PublishGestureAsync(GestureEventArgs gesture)
        {
            string json = $"{{\"type\":\"{gesture.Type}\",\"side\":\"{gesture.Side}\",\"trackingId\":{gesture.SkeletonTrackingId},\"timestamp\":\"{gesture.Timestamp:o}\"}}";
            return PublishRawAsync($"{_topicPrefix}/gesture/{gesture.Type}", json);
        }

        public Task PublishSkeletonAsync(SkeletonSnapshot snapshot) =>
            PublishRawAsync($"{_topicPrefix}/skeleton", snapshot.ToJson());

        public async Task PublishRawAsync(string topic, string payload)
        {
            if (!IsConnected) return;
            try
            {
                var message = new MqttApplicationMessageBuilder()
                    .WithTopic(topic)
                    .WithPayload(Encoding.UTF8.GetBytes(payload))
                    .Build();
                await _client.PublishAsync(message, CancellationToken.None);
            }
            catch (Exception ex)
            {
                ConnectionError?.Invoke(this, ex.Message);
            }
        }

        public void Dispose()
        {
            _ = DisconnectAsync();
        }
    }
}
