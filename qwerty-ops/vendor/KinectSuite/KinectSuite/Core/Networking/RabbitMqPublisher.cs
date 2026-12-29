using System;
using System.Text;
using RabbitMQ.Client;

namespace KinectSuite.Core.Networking
{
    /// <summary>
    /// Publishes gesture and skeleton events to a RabbitMQ topic exchange, so any other
    /// service on your network (a robot controller, a home-automation hub, a logging
    /// service, another language entirely) can subscribe without knowing anything about
    /// Kinect or this app. Uses the official <c>RabbitMQ.Client</c> NuGet package
    /// (synchronous 6.x API - see the package reference in KinectSuite.csproj).
    ///
    /// Routing keys used:
    ///   kinect.gesture.&lt;GestureType&gt;   e.g. kinect.gesture.Jump
    ///   kinect.skeleton                     throttled joint-position snapshots
    /// </summary>
    public class RabbitMqPublisher : IDisposable
    {
        private IConnection _connection;
        private IModel _channel;
        private string _exchange = "kinect_suite";

        public bool IsConnected => _channel != null && _channel.IsOpen;
        public event EventHandler<string> ConnectionError;

        public bool Connect(string host, int port, string user, string password, string exchange)
        {
            try
            {
                Disconnect();
                _exchange = string.IsNullOrWhiteSpace(exchange) ? "kinect_suite" : exchange;

                var factory = new ConnectionFactory
                {
                    HostName = host,
                    Port = port <= 0 ? 5672 : port,
                    UserName = string.IsNullOrEmpty(user) ? "guest" : user,
                    Password = string.IsNullOrEmpty(password) ? "guest" : password,
                };

                _connection = factory.CreateConnection("KinectSuite");
                _channel = _connection.CreateModel();
                _channel.ExchangeDeclare(exchange: _exchange, type: ExchangeType.Topic, durable: false, autoDelete: false);
                return true;
            }
            catch (Exception ex)
            {
                ConnectionError?.Invoke(this, ex.Message);
                Disconnect();
                return false;
            }
        }

        public void Disconnect()
        {
            try { _channel?.Close(); _channel?.Dispose(); } catch { /* ignore */ }
            try { _connection?.Close(); _connection?.Dispose(); } catch { /* ignore */ }
            _channel = null;
            _connection = null;
        }

        public void PublishGesture(GestureEventArgs gesture)
        {
            if (!IsConnected) return;
            string json = $"{{\"type\":\"{gesture.Type}\",\"side\":\"{gesture.Side}\",\"trackingId\":{gesture.SkeletonTrackingId},\"timestamp\":\"{gesture.Timestamp:o}\"}}";
            PublishRaw($"kinect.gesture.{gesture.Type}", json);
        }

        public void PublishSkeleton(SkeletonSnapshot snapshot)
        {
            if (!IsConnected) return;
            PublishRaw("kinect.skeleton", snapshot.ToJson());
        }

        public void PublishRaw(string routingKey, string json)
        {
            if (!IsConnected) return;
            try
            {
                var body = Encoding.UTF8.GetBytes(json);
                var props = _channel.CreateBasicProperties();
                props.ContentType = "application/json";
                _channel.BasicPublish(exchange: _exchange, routingKey: routingKey, basicProperties: props, body: body);
            }
            catch (Exception ex)
            {
                ConnectionError?.Invoke(this, ex.Message);
            }
        }

        public void Dispose() => Disconnect();
    }
}
