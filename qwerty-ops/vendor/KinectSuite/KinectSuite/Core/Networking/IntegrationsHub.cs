using KinectSuite.Core.Hardware;
using KinectSuite.Core.Tv;

namespace KinectSuite.Core.Networking
{
    /// <summary>
    /// Process-wide holder for the shared integration client instances (ROS, RabbitMQ,
    /// MQTT, local API server, serial device, TV client), so any page can reuse an
    /// already-connected client instead of each page owning its own redundant
    /// connection. The Integrations settings page is the primary place users configure
    /// and connect these; other pages (Robotics Hub, TV Remote) just reach in here to use
    /// whatever is already connected.
    /// </summary>
    public static class IntegrationsHub
    {
        public static RosBridgeClient Ros { get; } = new RosBridgeClient();
        public static RabbitMqPublisher RabbitMq { get; } = new RabbitMqPublisher();
        public static MqttPublisher Mqtt { get; } = new MqttPublisher();
        public static ApiServer Api { get; } = new ApiServer();
        public static McpServer Mcp { get; } = new McpServer();
        public static SerialDeviceController Serial { get; } = new SerialDeviceController();
        public static WebOsTvClient Tv { get; } = new WebOsTvClient();
    }
}
