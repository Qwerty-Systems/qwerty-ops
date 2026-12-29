using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core;
using KinectSuite.Core.Ai;
using KinectSuite.Core.Networking;

namespace KinectSuite.Modules
{
    public partial class IntegrationsSettingsPage : UserControl, IModulePage
    {
        private bool _forwardingWired;
        private bool _loadingAiSettings;

        public IntegrationsSettingsPage()
        {
            InitializeComponent();
            LoadFromConfig();
            RefreshPorts_Click(this, null);
            WireForwarding();
            WireStatusEvents();
        }

        public void OnActivated() { RefreshAllStatus(); }
        public void OnDeactivated() { }

        private void LoadFromConfig()
        {
            RosUrlBox.Text = AppConfig.Get(AppConfig.Keys.RosBridgeUrl, "ws://localhost:9090");
            RosCmdVelTopicBox.Text = AppConfig.Get(AppConfig.Keys.RosCmdVelTopic, "/cmd_vel");
            RabbitHostBox.Text = AppConfig.Get(AppConfig.Keys.RabbitMqHost, "localhost");
            RabbitPortBox.Text = AppConfig.GetInt(AppConfig.Keys.RabbitMqPort, 5672).ToString();
            RabbitUserBox.Text = AppConfig.Get(AppConfig.Keys.RabbitMqUser, "guest");
            RabbitExchangeBox.Text = AppConfig.Get(AppConfig.Keys.RabbitMqExchange, "kinect_suite");
            MqttHostBox.Text = AppConfig.Get(AppConfig.Keys.MqttHost, "localhost");
            MqttPortBox.Text = AppConfig.GetInt(AppConfig.Keys.MqttPort, 1883).ToString();
            MqttPrefixBox.Text = AppConfig.Get(AppConfig.Keys.MqttTopicPrefix, "kinect");
            ApiPortBox.Text = AppConfig.GetInt(AppConfig.Keys.ApiServerPort, 8787).ToString();
            McpPortBox.Text = AppConfig.GetInt(AppConfig.Keys.McpServerPort, 8789).ToString();
            BaudBox.Text = AppConfig.GetInt(AppConfig.Keys.ArduinoBaudRate, 9600).ToString();

            LoadAiSettings();
        }

        // ================================ AI assistant settings =================================
        // The assistant is just "an OpenAI-compatible endpoint + model": Ollama locally, or a
        // router/gateway (9router, OpenRouter, LM Studio, vLLM...) by URL. The presets below only
        // pre-fill those two fields - nothing vendor-specific is compiled in.
        private void LoadAiSettings()
        {
            _loadingAiSettings = true;
            try
            {
                AiProviderCombo.ItemsSource = AiProviders.All.Select(p => p.Name).ToList();

                string presetName = AppConfig.Get(AppConfig.Keys.AiProviderPreset, AiProviders.All[0].Name);
                AiProviderCombo.SelectedItem = AiProviderCombo.Items.Contains(presetName) ? presetName : AiProviders.All[0].Name;

                AiBaseUrlBox.Text = AppConfig.Get(AppConfig.Keys.AiBaseUrl, "");
                AiModelBox.Text = AppConfig.Get(AppConfig.Keys.AiModel, "");
                AiApiKeyBox.Text = AppConfig.GetSecret(AppConfig.Keys.AiApiKey, "");   // stored encrypted (DPAPI)
                AiEnabledCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiEnabled, false);
                AiSpeakCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiSpeakReplies, true);
                McpControlCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.McpAllowControlTools, false);
                UpdateAiProviderNote();
                UpdateAiStatus();
            }
            finally { _loadingAiSettings = false; }
        }

        private void AiProvider_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingAiSettings) return;

            var preset = AiProviders.ByName(AiProviderCombo.SelectedItem as string);
            // Only pre-fill empty fields, so switching presets never destroys a URL you typed.
            if (!string.IsNullOrWhiteSpace(preset.BaseUrl) && string.IsNullOrWhiteSpace(AiBaseUrlBox.Text)) AiBaseUrlBox.Text = preset.BaseUrl;
            if (!string.IsNullOrWhiteSpace(preset.Model) && string.IsNullOrWhiteSpace(AiModelBox.Text)) AiModelBox.Text = preset.Model;

            UpdateAiProviderNote();
            SaveAiSettings();
        }

        private void Ai_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingAiSettings) return;
            SaveAiSettings();
        }

        private void SaveAiSettings()
        {
            AppConfig.Set(AppConfig.Keys.AiProviderPreset, AiProviderCombo.SelectedItem as string ?? "");
            AppConfig.Set(AppConfig.Keys.AiEnabled, AiEnabledCheck.IsChecked == true);
            AppConfig.Set(AppConfig.Keys.AiSpeakReplies, AiSpeakCheck.IsChecked == true);
            AppConfig.Set(AppConfig.Keys.McpAllowControlTools, McpControlCheck.IsChecked == true);

            new LlmClient
            {
                BaseUrl = AiBaseUrlBox.Text?.Trim() ?? "",
                ApiKey = AiApiKeyBox.Text?.Trim() ?? "",
                Model = AiModelBox.Text?.Trim() ?? "",
            }.SaveToConfig();

            UpdateAiStatus();
        }

        private void UpdateAiProviderNote()
        {
            var preset = AiProviders.ByName(AiProviderCombo.SelectedItem as string);
            AiProviderNote.Text = preset.Note;
        }

        private void UpdateAiStatus()
        {
            var client = LlmClient.FromConfig();
            if (!client.IsConfigured)
            {
                AiStatus.Text = "Not configured - pick a provider here, or open the AI Agent page to install small local models in one click, then press Test.";
                return;
            }

            string enabled = AppConfig.GetBool(AppConfig.Keys.AiEnabled, false) ? "enabled" : "disabled";
            string tools = AiToolRegistry.ControlToolsEnabled
                ? "Windows/Chrome control tools ON"
                : "read-only tools (control tools off)";
            AiStatus.Text = $"{enabled}: {client.Model} at {client.BaseUrl} - {tools}.";
        }

        /// <summary>Saves, then actually proves the endpoint works: lists the models it offers and
        /// sends one trivial prompt. A wrong URL, a missing Ollama model or a bad key shows up
        /// here as the server's own status code and message.</summary>
        private async void AiTest_Click(object sender, RoutedEventArgs e)
        {
            SaveAiSettings();
            var client = LlmClient.FromConfig();

            if (!client.IsConfigured)
            {
                AiStatus.Text = "Set a base URL and a model first.";
                return;
            }

            AiStatus.Text = "Testing " + client.BaseUrl + " ...";
            try
            {
                var models = await client.ListModelsAsync();
                string reply = await client.ChatAsync("Reply with the single word: ready.", "ping");

                AiStatus.Text = $"OK - {client.Model} responded \"{reply.Trim()}\"." +
                    (models.Count > 0
                        ? $"\n{models.Count} model(s) available: {string.Join(", ", models.Take(8))}{(models.Count > 8 ? ", ..." : "")}"
                        : "\n(The model list endpoint returned nothing, but chat works.)") +
                    "\nTurn on 'Enable the AI assistant' to use it from Voice Control.";
            }
            catch (Exception ex)
            {
                AiStatus.Text = "Failed: " + ex.Message +
                    "\n\nFor Ollama: is it running (ollama list), and have you pulled the model (ollama pull " + client.Model + ")?";
            }
        }

        /// <summary>Wires EventBus -> every connected integration exactly once for the
        /// process's lifetime, regardless of which page is visible.</summary>
        private void WireForwarding()
        {
            if (_forwardingWired) return;
            _forwardingWired = true;

            EventBus.Instance.GestureBroadcast += (s, g) =>
            {
                if (IntegrationsHub.RabbitMq.IsConnected) IntegrationsHub.RabbitMq.PublishGesture(g);
                if (IntegrationsHub.Mqtt.IsConnected) _ = IntegrationsHub.Mqtt.PublishGestureAsync(g);
            };

            EventBus.Instance.SkeletonSnapshotReady += (s, snap) =>
            {
                if (IntegrationsHub.RabbitMq.IsConnected) IntegrationsHub.RabbitMq.PublishSkeleton(snap);
                if (IntegrationsHub.Mqtt.IsConnected) _ = IntegrationsHub.Mqtt.PublishSkeletonAsync(snap);
                if (IntegrationsHub.Ros.IsConnected) _ = IntegrationsHub.Ros.PublishSkeletonAsync(RosSkeletonTopicBox.Text, snap);
            };
        }

        private void WireStatusEvents()
        {
            IntegrationsHub.Ros.ConnectionError += (s, m) => Dispatcher.Invoke(() => RosStatus.Text = "Error: " + m);
            IntegrationsHub.RabbitMq.ConnectionError += (s, m) => Dispatcher.Invoke(() => RabbitStatus.Text = "Error: " + m);
            IntegrationsHub.Mqtt.ConnectionError += (s, m) => Dispatcher.Invoke(() => MqttStatus.Text = "Error: " + m);
            IntegrationsHub.Api.StartError += (s, m) => Dispatcher.Invoke(() => ApiStatus.Text = "Error: " + m);
            IntegrationsHub.Mcp.StartError += (s, m) => Dispatcher.Invoke(() => McpStatus.Text = "Error: " + m);
            IntegrationsHub.Serial.Error += (s, m) => Dispatcher.Invoke(() => SerialStatus.Text = "Error: " + m);
        }

        private void RefreshAllStatus()
        {
            EventBusStatus.Text = EventBus.Instance.IsRunning ? "Running" : "Stopped";
            EventBusButton.Content = EventBus.Instance.IsRunning ? "Stop Event Bus" : "Start Event Bus";
            RosStatus.Text = IntegrationsHub.Ros.IsConnected ? "Connected" : "Disconnected";
            RabbitStatus.Text = IntegrationsHub.RabbitMq.IsConnected ? "Connected" : "Disconnected";
            MqttStatus.Text = IntegrationsHub.Mqtt.IsConnected ? "Connected" : "Disconnected";
            ApiStatus.Text = IntegrationsHub.Api.IsRunning ? $"Running on http://localhost:{IntegrationsHub.Api.Port}/" : "Stopped";
            McpStatus.Text = IntegrationsHub.Mcp.IsRunning ? $"Running on http://localhost:{IntegrationsHub.Mcp.Port}/mcp - tools that act need the bearer token (AI Agent > Safety)" : "Stopped";
            SerialStatus.Text = IntegrationsHub.Serial.IsOpen ? "Connected" : "Disconnected";
        }

        private void EventBusButton_Click(object sender, RoutedEventArgs e)
        {
            if (EventBus.Instance.IsRunning) EventBus.Instance.Stop();
            else EventBus.Instance.Start();
            RefreshAllStatus();
        }

        private async void RosConnect_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.RosBridgeUrl, RosUrlBox.Text);
            AppConfig.Set(AppConfig.Keys.RosCmdVelTopic, RosCmdVelTopicBox.Text);
            AppConfig.Save();

            if (IntegrationsHub.Ros.IsConnected)
            {
                IntegrationsHub.Ros.Disconnect();
            }
            else
            {
                RosStatus.Text = "Connecting...";
                bool ok = await IntegrationsHub.Ros.ConnectAsync(RosUrlBox.Text);
                if (ok) await IntegrationsHub.Ros.AdvertiseAsync(RosSkeletonTopicBox.Text, "std_msgs/String");
            }
            RefreshAllStatus();
        }

        private void RabbitConnect_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.RabbitMqHost, RabbitHostBox.Text);
            int.TryParse(RabbitPortBox.Text, out var port);
            AppConfig.Set(AppConfig.Keys.RabbitMqPort, port);
            AppConfig.Set(AppConfig.Keys.RabbitMqUser, RabbitUserBox.Text);
            AppConfig.Set(AppConfig.Keys.RabbitMqExchange, RabbitExchangeBox.Text);
            AppConfig.Save();

            if (IntegrationsHub.RabbitMq.IsConnected)
            {
                IntegrationsHub.RabbitMq.Disconnect();
            }
            else
            {
                RabbitStatus.Text = "Connecting...";
                IntegrationsHub.RabbitMq.Connect(RabbitHostBox.Text, port, RabbitUserBox.Text, RabbitPasswordBox.Password, RabbitExchangeBox.Text);
            }
            RefreshAllStatus();
        }

        private async void MqttConnect_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.MqttHost, MqttHostBox.Text);
            int.TryParse(MqttPortBox.Text, out var port);
            AppConfig.Set(AppConfig.Keys.MqttPort, port);
            AppConfig.Set(AppConfig.Keys.MqttTopicPrefix, MqttPrefixBox.Text);
            AppConfig.Save();

            if (IntegrationsHub.Mqtt.IsConnected)
            {
                await IntegrationsHub.Mqtt.DisconnectAsync();
            }
            else
            {
                MqttStatus.Text = "Connecting...";
                await IntegrationsHub.Mqtt.ConnectAsync(MqttHostBox.Text, port, MqttPrefixBox.Text);
            }
            RefreshAllStatus();
        }

        private void ApiServerButton_Click(object sender, RoutedEventArgs e)
        {
            int.TryParse(ApiPortBox.Text, out var port);
            AppConfig.Set(AppConfig.Keys.ApiServerPort, port);
            AppConfig.Save();

            if (IntegrationsHub.Api.IsRunning) IntegrationsHub.Api.Stop();
            else IntegrationsHub.Api.Start(port <= 0 ? 8787 : port);
            RefreshAllStatus();
        }

        private void McpServerButton_Click(object sender, RoutedEventArgs e)
        {
            int.TryParse(McpPortBox.Text, out var port);
            AppConfig.Set(AppConfig.Keys.McpServerPort, port);
            AppConfig.Save();

            if (IntegrationsHub.Mcp.IsRunning) IntegrationsHub.Mcp.Stop();
            else IntegrationsHub.Mcp.Start(port <= 0 ? 8789 : port);
            RefreshAllStatus();
        }

        private void RefreshPorts_Click(object sender, RoutedEventArgs e)
        {
            SerialPortCombo.ItemsSource = Core.Hardware.SerialDeviceController.GetAvailablePorts();
            if (SerialPortCombo.Items.Count > 0) SerialPortCombo.SelectedIndex = 0;
        }

        private void SerialConnect_Click(object sender, RoutedEventArgs e)
        {
            int.TryParse(BaudBox.Text, out var baud);
            AppConfig.Set(AppConfig.Keys.ArduinoBaudRate, baud);
            AppConfig.Save();

            if (IntegrationsHub.Serial.IsOpen)
            {
                IntegrationsHub.Serial.Close();
            }
            else if (SerialPortCombo.SelectedItem is string portName)
            {
                IntegrationsHub.Serial.Open(portName, baud <= 0 ? 9600 : baud);
            }
            RefreshAllStatus();
        }

        private void TestLedOn_Click(object sender, RoutedEventArgs e) => IntegrationsHub.Serial.SendLed(0, true);
        private void TestLedOff_Click(object sender, RoutedEventArgs e) => IntegrationsHub.Serial.SendLed(0, false);

        private async void TestServo_Click(object sender, RoutedEventArgs e)
        {
            foreach (var angle in new[] { 0, 45, 90, 135, 180, 90 })
            {
                IntegrationsHub.Serial.SendServo(0, angle);
                await System.Threading.Tasks.Task.Delay(300);
            }
        }
    }
}
