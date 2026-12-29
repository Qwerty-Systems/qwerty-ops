namespace KinectSuite.Core.Automation
{
    public enum AutomationActionType
    {
        HttpWebhook,
        MqttPublish,
        LogOnly, // fires and writes to the log without calling out anywhere - good for testing a rule

        /// <summary>Hands the Payload to the local AI agent team as a request (Target = which agent:
        /// chief, hands, eyes, ledger, builder - blank lets the router choose). Runs unattended, so
        /// actions that need on-screen approval are refused. Example: gesture Jump, Payload
        /// "Tell me my best fruit ninja score".</summary>
        AskAgent,
    }

    /// <summary>
    /// "When gesture X happens, do Y" - the generalized, user-programmable version of
    /// what <see cref="Tv.WebOsTvClient"/> and the Robotics Hub already do one-off. Where
    /// those hard-code "wave right turns the robot", a rule here can point at *any* HTTP
    /// webhook or MQTT topic, so this is the place for "when I jump, trigger my Home
    /// Assistant scene" or "when I raise my hand, hit this Zapier/IFTTT webhook" without
    /// writing any code - see docs/DATA_AND_AUTOMATION.md.
    /// </summary>
    public class AutomationRule
    {
        public string Id = System.Guid.NewGuid().ToString("N").Substring(0, 8);
        public GestureType? GestureType; // null = fires on ANY recognized gesture
        public bool Enabled = true;
        public AutomationActionType ActionType = AutomationActionType.LogOnly;

        /// <summary>URL for HttpWebhook, topic name for MqttPublish (published under the
        /// suite's existing prefix, e.g. topic "lights/on" becomes "kinect/lights/on" -
        /// same as every other MQTT publish in the app). Ignored for LogOnly.</summary>
        public string Target = "";

        /// <summary>Body sent for HttpWebhook (as JSON, Content-Type: application/json)
        /// or MqttPublish. Supports placeholders: {gesture} {side} {trackingId}
        /// {timestamp}.</summary>
        public string Payload = "{\"gesture\":\"{gesture}\",\"side\":\"{side}\"}";

        /// <summary>Minimum seconds between firings of this rule, so a held gesture
        /// (which Kinect's gesture detectors can re-report every frame while held)
        /// doesn't hammer a webhook dozens of times a second.</summary>
        public double CooldownSeconds = 2.0;

        public string Description => $"{(GestureType.HasValue ? GestureType.Value.ToString() : "Any gesture")} → {ActionType} {Target}".Trim();
    }
}
