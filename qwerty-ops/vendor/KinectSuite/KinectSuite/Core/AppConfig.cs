using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KinectSuite.Core
{
    /// <summary>
    /// Central, dependency-free settings store for every integration in the suite
    /// (ROS bridge URL, RabbitMQ host, MQTT broker, LG TV IP + pairing key, Arduino COM
    /// port, local API server port, the AI model roles, ...). Persisted as a simple key=value
    /// text file under <c>%AppData%\KinectSuite\config.ini</c> - deliberately not JSON/XML so
    /// this class has zero dependencies and is trivial to hand-edit if you're scripting setup.
    ///
    /// Thread-safe (the agent, the schedulers and the UI all read and write it concurrently),
    /// saved atomically (write to a temp file, then replace - a crash mid-save can no longer
    /// truncate your whole config), and able to keep secrets (API keys, the local auth token)
    /// encrypted with Windows DPAPI so they are not sitting in plain text in config.ini.
    /// </summary>
    public static class AppConfig
    {
        private static readonly Dictionary<string, string> Values = new Dictionary<string, string>();
        private static readonly object Gate = new object();
        private static bool _loaded;
        private static string _directoryOverride;

        private const string SecretPrefix = "dpapi:";
        private const string PlainSecretPrefix = "plain:";

        /// <summary>Folder that holds config.ini and every other per-user file. Tests (and
        /// portable installs) can point this somewhere else before first use.</summary>
        public static string DataDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(_directoryOverride)) return _directoryOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite");
            }
            set
            {
                lock (Gate)
                {
                    _directoryOverride = value;
                    Values.Clear();
                    _loaded = false;
                }
            }
        }

        private static string FilePath => Path.Combine(DataDirectory, "config.ini");

        public static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (_loaded) return;
                _loaded = true;
                if (!File.Exists(FilePath)) return;

                string[] lines;
                try { lines = File.ReadAllLines(FilePath); }
                catch { return; }

                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                    int idx = trimmed.IndexOf('=');
                    if (idx <= 0) continue;
                    Values[trimmed.Substring(0, idx).Trim()] = trimmed.Substring(idx + 1).Trim();
                }
            }
        }

        public static void Save()
        {
            lock (Gate)
            {
                EnsureLoaded();
                var dir = Path.GetDirectoryName(FilePath);
                if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.AppendLine("# Kinect Suite configuration - safe to hand-edit.");
                foreach (var kvp in Values)
                    sb.Append(kvp.Key).Append('=').AppendLine(SingleLine(kvp.Value));

                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, sb.ToString());
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(temp, FilePath);
            }
        }

        private static string SingleLine(string v) => (v ?? "").Replace("\r", " ").Replace("\n", " ");

        public static string Get(string key, string fallback = "")
        {
            EnsureLoaded();
            lock (Gate) return Values.TryGetValue(key, out var v) ? v : fallback;
        }

        public static bool Has(string key)
        {
            EnsureLoaded();
            lock (Gate) return Values.ContainsKey(key);
        }

        public static void Remove(string key)
        {
            EnsureLoaded();
            lock (Gate) Values.Remove(key);
        }

        public static int GetInt(string key, int fallback)
        {
            EnsureLoaded();
            lock (Gate)
                return Values.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : fallback;
        }

        public static double GetDouble(string key, double fallback)
        {
            EnsureLoaded();
            lock (Gate)
                return Values.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;
        }

        public static bool GetBool(string key, bool fallback)
        {
            EnsureLoaded();
            lock (Gate)
                return Values.TryGetValue(key, out var v) && bool.TryParse(v, out var b) ? b : fallback;
        }

        public static void Set(string key, double value) => Set(key, value.ToString(CultureInfo.InvariantCulture));

        public static void Set(string key, string value)
        {
            EnsureLoaded();
            lock (Gate) Values[key] = value ?? "";
        }

        public static void Set(string key, int value) => Set(key, value.ToString(CultureInfo.InvariantCulture));
        public static void Set(string key, bool value) => Set(key, value.ToString());

        // --- secrets ------------------------------------------------------------------------------

        /// <summary>Reads a secret. Values written by <see cref="SetSecret"/> are decrypted;
        /// plain values left by older builds (or typed by hand into config.ini) are returned
        /// unchanged, so upgrading never loses a key.</summary>
        public static string GetSecret(string key, string fallback = "")
        {
            string stored = Get(key, null);
            if (string.IsNullOrEmpty(stored)) return fallback;

            if (stored.StartsWith(SecretPrefix, StringComparison.Ordinal))
            {
                try
                {
                    byte[] cipher = Convert.FromBase64String(stored.Substring(SecretPrefix.Length));
                    byte[] plain = ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(plain);
                }
                catch { return fallback; }   // other Windows user / other machine: unreadable by design
            }

            if (stored.StartsWith(PlainSecretPrefix, StringComparison.Ordinal))
                return stored.Substring(PlainSecretPrefix.Length);

            return stored;
        }

        /// <summary>Stores a secret encrypted for the current Windows user (DPAPI). If DPAPI is
        /// unavailable the value is kept with a "plain:" marker so it still round-trips.</summary>
        public static void SetSecret(string key, string value)
        {
            if (string.IsNullOrEmpty(value)) { Set(key, ""); return; }

            try
            {
                byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
                Set(key, SecretPrefix + Convert.ToBase64String(cipher));
            }
            catch
            {
                Set(key, PlainSecretPrefix + value);
            }
        }

        /// <summary>A random token for authenticating local HTTP clients (MCP, API).</summary>
        public static string NewToken()
        {
            var bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        /// <summary>The shared bearer token for the local MCP/API servers, created on first use.</summary>
        public static string LocalAuthToken
        {
            get
            {
                string token = GetSecret(Keys.LocalAuthToken, "");
                if (string.IsNullOrEmpty(token))
                {
                    token = NewToken();
                    SetSecret(Keys.LocalAuthToken, token);
                    try { Save(); } catch { /* read-only profile: the token still works for this session */ }
                }
                return token;
            }
        }

        // --- Well-known keys, so callers don't need to hardcode magic strings everywhere ---
        public static class Keys
        {
            public const string RosBridgeUrl = "RosBridgeUrl";
            public const string RosCmdVelTopic = "RosCmdVelTopic";

            public const string RabbitMqHost = "RabbitMqHost";
            public const string RabbitMqPort = "RabbitMqPort";
            public const string RabbitMqUser = "RabbitMqUser";
            public const string RabbitMqPassword = "RabbitMqPassword";
            public const string RabbitMqExchange = "RabbitMqExchange";

            public const string MqttHost = "MqttHost";
            public const string MqttPort = "MqttPort";
            public const string MqttTopicPrefix = "MqttTopicPrefix";

            public const string ApiServerPort = "ApiServerPort";
            public const string ApiServerEnabled = "ApiServerEnabled";

            public const string ArduinoComPort = "ArduinoComPort";
            public const string ArduinoBaudRate = "ArduinoBaudRate";

            public const string TvIpAddress = "TvIpAddress";
            public const string TvClientKey = "TvClientKey";

            public const string MultiplayerPeerUrl = "MultiplayerPeerUrl";
            public const string PlayerDisplayName = "PlayerDisplayName";
            public const string SoundEffectsEnabled = "SoundEffectsEnabled";
            public const string SoundVolume = "SoundVolume";
            public const string MirrorModeEnabled = "MirrorModeEnabled";
            public const string McpServerPort = "McpServerPort";

            public const string GestureSwipeMinDistance = "GestureSwipeMinDistance";
            public const string GestureJumpRiseThreshold = "GestureJumpRiseThreshold";
            public const string GestureCrouchDropThreshold = "GestureCrouchDropThreshold";
            public const string GestureLeanThreshold = "GestureLeanThreshold";
            public const string GesturePushDepthThreshold = "GesturePushDepthThreshold";
            public const string GestureCooldownSeconds = "GestureCooldownSeconds";

            /// <summary>Schema version of the gesture keys above. Incremented whenever a
            /// shipped build wrote values that were wrong, so the next launch can throw the
            /// bad values away instead of trusting them forever. See GestureSettings.</summary>
            public const string GestureConfigVersion = "GestureConfigVersion";

            public const string VoiceConfidenceThreshold = "VoiceConfidenceThreshold";
            public const string VoiceAutoListen = "VoiceAutoListen";

            // --- AI assistant (local Ollama, or any OpenAI-compatible router/gateway) --------
            public const string AiEnabled = "AiEnabled";
            public const string AiProviderPreset = "AiProviderPreset";
            public const string AiBaseUrl = "AiBaseUrl";
            public const string AiApiKey = "AiApiKey";               // secret
            public const string AiModel = "AiModel";                 // the "Brain" role (kept for compatibility)
            public const string AiTemperature = "AiTemperature";
            public const string AiSpeakReplies = "AiSpeakReplies";
            public const string AiVoiceFallback = "AiVoiceFallback";

            // --- agent runtime -----------------------------------------------------------------
            /// <summary>Per-role overrides are stored as AiRole.&lt;Role&gt;.Model / .BaseUrl / .ApiKey.</summary>
            public const string AiRolePrefix = "AiRole.";
            public const string AiAutonomy = "AiAutonomy";                     // Ask | Balanced | Auto
            public const string AiToolMode = "AiToolMode";                     // Auto | Native | Json
            public const string AiMaxSteps = "AiMaxSteps";
            public const string AiThinking = "AiThinking";                     // let reasoning models "think" (slower)
            public const string AiCascade = "AiCascade";                       // escalate Fast -> Brain -> Escalation on failure
            public const string AiFastIntents = "AiFastIntents";               // regex shortcuts that skip the model entirely
            public const string AiUseRouterModel = "AiUseRouterModel";         // tiny model picks the specialist agent
            public const string AiRequestTimeoutSec = "AiRequestTimeoutSec";
            public const string AiMemoryEnabled = "AiMemoryEnabled";
            public const string AiWebAllowlist = "AiWebAllowlist";             // hosts http_get may reach ("*" = any)
            public const string AiApprovalTimeoutSec = "AiApprovalTimeoutSec";
            public const string AiQuietHours = "AiQuietHours";                 // e.g. 22:00-07:00 (scheduled jobs stay silent)
            public const string AiHardwareTier = "AiHardwareTier";             // Lean | Balanced | Strong (informational)
            public const string AiRamGbOverride = "AiRamGbOverride";

            // --- local speech --------------------------------------------------------------------
            public const string VoiceAssistantMode = "VoiceAssistantMode";     // hands-free Whisper pipeline
            public const string VoiceWakeWord = "VoiceWakeWord";
            public const string VoiceRequireWakeWord = "VoiceRequireWakeWord";
            public const string WhisperEndpoint = "WhisperEndpoint";
            public const string WhisperModelName = "WhisperModelName";
            public const string PiperExe = "PiperExe";
            public const string PiperModel = "PiperModel";

            // --- MCP / API control surface -----------------------------------------------------
            /// <summary>When true the MCP server also exposes the Windows/Chrome control tools
            /// (launch apps, type text, drive the browser). Off by default: read-only is the
            /// safe default.</summary>
            public const string McpAllowControlTools = "McpAllowControlTools";
            public const string ChromeDebugPort = "ChromeDebugPort";
            public const string LocalAuthToken = "LocalAuthToken";             // secret
        }
    }
}
