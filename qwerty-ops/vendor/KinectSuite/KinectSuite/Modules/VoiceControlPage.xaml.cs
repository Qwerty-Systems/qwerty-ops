using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core;
using KinectSuite.Core.Ai;
using KinectSuite.Core.Networking;
using KinectSuite.Core.Voice;

namespace KinectSuite.Modules
{
    public class VoiceCommandBinding
    {
        public string Phrase;
        public string ActionType; // matches ComboBoxItem content
        public string Value;
        public override string ToString() => $"\"{Phrase}\"  ->  {ActionType}: {Value}";
    }

    public partial class VoiceControlPage : UserControl, IModulePage
    {
        private readonly List<VoiceCommandBinding> _bindings = new List<VoiceCommandBinding>();
        private readonly VoiceCommandEngine _engine = new VoiceCommandEngine();
        private readonly AiAssistant _assistant = new AiAssistant();
        private bool _diagnosticsLogged;

        public VoiceControlPage()
        {
            InitializeComponent();
            ActionTypeCombo.SelectedIndex = 0;

            _engine.ConfidenceThreshold = (float)AppConfig.GetDouble(AppConfig.Keys.VoiceConfidenceThreshold, 0.55);
            ConfidenceBox.Text = _engine.ConfidenceThreshold.ToString("0.00", CultureInfo.InvariantCulture);

            LoadBindings();

            _engine.CommandRecognized += (s, e) => Dispatcher.Invoke(() => HandleRecognized(e.Phrase, e.Confidence));
            _engine.RecognitionRejected += (s, m) => Dispatcher.Invoke(() => Log($"(unclear: {m})"));
            _engine.EngineError += (s, m) => Dispatcher.Invoke(() => EngineStatus.Text = "Error: " + m);
            _engine.EngineWarning += (s, m) => Dispatcher.Invoke(() => Log("(warning) " + m));

            AutoListenCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.VoiceAutoListen, true);
            AiFallbackCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiVoiceFallback, false);

            // Hands-free assistant (Whisper) shares the microphone with this page's phrase engine.
            VoiceMode.BindingHandler = phrase => (bool)Dispatcher.Invoke(new Func<bool>(() => TryHandleBinding(phrase)));
            VoiceMode.StopGrammarEngineRequested += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_engine.IsListening) return;
                _engine.Stop();
                ListenButton.Content = "Start Listening";
                EngineStatus.Text = "Paused - the hands-free assistant is using the microphone.";
            }));
            VoiceMode.Log += message => Dispatcher.BeginInvoke(new Action(() => Log(message)));
            _assistantUiChange = true;
            AssistantModeCheck.IsChecked = VoiceMode.Assistant.IsRunning;
            _assistantUiChange = false;
        }

        private bool _assistantUiChange;

        private void AssistantMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_assistantUiChange) return;
            _assistantUiChange = true;
            try
            {
                if (AssistantModeCheck.IsChecked == true)
                {
                    if (VoiceMode.StartAssistant())
                        EngineStatus.Text = "Hands-free assistant listening. Say \"" + AppConfig.Get(AppConfig.Keys.VoiceWakeWord, "kinect") + "\" and then your request.";
                    else
                        AssistantModeCheck.IsChecked = false;
                }
                else
                {
                    VoiceMode.StopAssistant();
                    EngineStatus.Text = "Hands-free assistant stopped.";
                }
            }
            finally { _assistantUiChange = false; }
        }

        /// <summary>Runs a configured phrase if one matches; false means "not one of my phrases".</summary>
        private bool TryHandleBinding(string phrase)
        {
            var binding = _bindings.FirstOrDefault(b => string.Equals(b.Phrase, phrase, StringComparison.OrdinalIgnoreCase))
                ?? _bindings.FirstOrDefault(b => phrase.IndexOf(b.Phrase, StringComparison.OrdinalIgnoreCase) >= 0);
            if (binding == null) return false;
            HandleRecognized(phrase, 1f);
            return true;
        }

        // --- binding persistence ---------------------------------------------------------------
        // Bindings used to live only in memory, so every phrase you added was gone after a
        // restart. Stored as indexed keys (VoiceBinding0Phrase, ...) rather than one packed
        // string, so phrases containing any punctuation survive untouched.
        private void LoadBindings()
        {
            int count = AppConfig.GetInt("VoiceBindingCount", -1);
            if (count < 0)
            {
                SeedDefaults();   // first run: sensible starting set (and it gets saved)
                return;
            }

            for (int i = 0; i < count; i++)
            {
                string phrase = AppConfig.Get($"VoiceBinding{i}Phrase", "");
                if (string.IsNullOrWhiteSpace(phrase)) continue;

                _bindings.Add(new VoiceCommandBinding
                {
                    Phrase = phrase,
                    ActionType = AppConfig.Get($"VoiceBinding{i}Action", "Navigate to page"),
                    Value = AppConfig.Get($"VoiceBinding{i}Value", ""),
                });
            }

            RefreshList();
        }

        private void SaveBindings()
        {
            AppConfig.Set("VoiceBindingCount", _bindings.Count);
            for (int i = 0; i < _bindings.Count; i++)
            {
                AppConfig.Set($"VoiceBinding{i}Phrase", _bindings[i].Phrase);
                AppConfig.Set($"VoiceBinding{i}Action", _bindings[i].ActionType);
                AppConfig.Set($"VoiceBinding{i}Value", _bindings[i].Value);
            }
            AppConfig.Save();
        }

        private void SeedDefaults()
        {
            _bindings.Add(new VoiceCommandBinding { Phrase = "go home", ActionType = "Navigate to page", Value = "dashboard" });
            _bindings.Add(new VoiceCommandBinding { Phrase = "show fitness", ActionType = "Navigate to page", Value = "fitness" });
            _bindings.Add(new VoiceCommandBinding { Phrase = "volume up", ActionType = "TV command", Value = "volumeup" });
            _bindings.Add(new VoiceCommandBinding { Phrase = "volume down", ActionType = "TV command", Value = "volumedown" });
            RefreshList();
            SaveBindings();
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            LogDiagnostics();

            if (AutoListenCheck.IsChecked == true && !_engine.IsListening && _bindings.Count > 0)
                StartListening();
        }

        /// <summary>Stays listening on purpose: phrases such as "go home" are only useful once
        /// you have navigated away from this page. Pages are cached by MainWindow, so the engine
        /// instance survives navigation. Use Stop Listening to release the microphone.</summary>
        public void OnDeactivated() { }

        private void RefreshList()
        {
            CommandsList.ItemsSource = null;
            CommandsList.ItemsSource = _bindings;
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(PhraseBox.Text)) return;
            var actionType = (ActionTypeCombo.SelectedItem as ComboBoxItem)?.Content.ToString() ?? "Navigate to page";
            _bindings.Add(new VoiceCommandBinding { Phrase = PhraseBox.Text.Trim(), ActionType = actionType, Value = ActionValueBox.Text.Trim() });
            RefreshList();
            SaveBindings();
            PhraseBox.Text = "";
            ActionValueBox.Text = "";

            // The recognizer loaded a fixed grammar when it started, so a phrase added while
            // listening would never be heard until the engine is restarted.
            ReloadGrammarIfListening("phrase added");
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (CommandsList.SelectedItem is VoiceCommandBinding b) _bindings.Remove(b);
            RefreshList();
            SaveBindings();
            ReloadGrammarIfListening("phrase removed");
        }

        private void Listen_Click(object sender, RoutedEventArgs e)
        {
            if (_engine.IsListening)
            {
                _engine.Stop();
                ListenButton.Content = "Start Listening";
                EngineStatus.Text = "Stopped - the microphone has been released.";
                return;
            }

            StartListening();
        }

        /// <summary>Starts (or restarts) listening with the current phrase list and reports the
        /// recognizer/audio path actually in use, so "why doesn't it hear me" has an answer.</summary>
        private void StartListening()
        {
            // One microphone, one listener: the Whisper assistant and this phrase engine take turns.
            if (VoiceMode.Assistant.IsRunning)
            {
                VoiceMode.StopAssistant();
                _assistantUiChange = true;
                AssistantModeCheck.IsChecked = false;
                _assistantUiChange = false;
            }

            var phrases = _bindings.Select(b => b.Phrase).ToList();
            if (phrases.Count == 0)
            {
                EngineStatus.Text = "Add at least one phrase first.";
                return;
            }

            if (_engine.Start(phrases))
            {
                ListenButton.Content = "Stop Listening";
                EngineStatus.Text = $"Listening for {phrases.Count} phrase(s).\n{_engine.RecognizerDescription}" +
                    (_engine.IsKinectTunedRecognizer ? "" : "\n(Kinect-tuned model not installed - see docs/SETUP.md)");
                Log($"listening ({_engine.RecognizerDescription})");
            }
            else
            {
                ListenButton.Content = "Start Listening";
            }
        }

        private void ReloadGrammarIfListening(string reason)
        {
            if (!_engine.IsListening) return;
            Log($"({reason} - reloading the phrase grammar)");
            StartListening();
        }

        private void HandleRecognized(string phrase, float confidence)
        {
            Log($"\"{phrase}\" ({confidence:P0})");
            var binding = _bindings.FirstOrDefault(b => string.Equals(b.Phrase, phrase, StringComparison.OrdinalIgnoreCase))
                // Fallback: the recognizer can hand back the phrase with extra words around it
                // (or different punctuation), so accept a containment match as well.
                ?? _bindings.FirstOrDefault(b => phrase.IndexOf(b.Phrase, StringComparison.OrdinalIgnoreCase) >= 0);

            if (binding == null)
            {
                // Free-form fallback: hand it to the assistant, which may call any tool (open an
                // app, drive Chrome, switch page, ...). Configured phrases always win, so the
                // deterministic paths stay deterministic.
                if (AiFallbackCheck.IsChecked == true && _assistant.IsEnabled)
                {
                    _ = AskAssistantAsync(phrase);
                    return;
                }

                Log($"  (no binding for \"{phrase}\"){(AiFallbackCheck.IsChecked == true ? " - assistant not configured/enabled" : "")}");
                return;
            }

            switch (binding.ActionType)
            {
                case "Navigate to page":
                    (Window.GetWindow(this) as MainWindow)?.NavigateToKey(binding.Value);
                    break;

                case "TV command":
                    RunTvCommand(binding.Value);
                    break;

                case "MQTT publish":
                    {
                        var parts = SplitTopicPayload(binding.Value);
                        if (IntegrationsHub.Mqtt.IsConnected) _ = IntegrationsHub.Mqtt.PublishRawAsync(parts.Item1, parts.Item2);
                        break;
                    }

                case "RabbitMQ publish":
                    {
                        var parts = SplitTopicPayload(binding.Value);
                        if (IntegrationsHub.RabbitMq.IsConnected) IntegrationsHub.RabbitMq.PublishRaw(parts.Item1, parts.Item2);
                        break;
                    }

                case "Serial command":
                    if (IntegrationsHub.Serial.IsOpen) IntegrationsHub.Serial.SendLine(binding.Value);
                    break;
            }
        }

        private static Tuple<string, string> SplitTopicPayload(string value)
        {
            int idx = value.IndexOf(':');
            return idx < 0 ? Tuple.Create(value, "") : Tuple.Create(value.Substring(0, idx), value.Substring(idx + 1));
        }

        private async void RunTvCommand(string cmd)
        {
            switch (cmd.ToLowerInvariant())
            {
                case "volumeup": await IntegrationsHub.Tv.VolumeUpAsync(); break;
                case "volumedown": await IntegrationsHub.Tv.VolumeDownAsync(); break;
                case "mute": await IntegrationsHub.Tv.SetMuteAsync(true); break;
                case "home": await IntegrationsHub.Tv.SendButtonAsync("HOME"); break;
                case "back": await IntegrationsHub.Tv.SendButtonAsync("BACK"); break;
                case "channelup": await IntegrationsHub.Tv.ChannelUpAsync(); break;
                case "channeldown": await IntegrationsHub.Tv.ChannelDownAsync(); break;
                case "off": await IntegrationsHub.Tv.TurnOffAsync(); break;
                default:
                    if (cmd.StartsWith("launch:")) await IntegrationsHub.Tv.LaunchAppAsync(cmd.Substring(7));
                    break;
            }
        }

        // --- diagnostics + mic-free test path ----------------------------------------------------

        /// <summary>Logs which recognizer and audio source will be used. Runs once, on first
        /// activation - the answer to "why doesn't voice control hear me" is almost always in
        /// here (no recognizer installed at all, no Kinect-tuned model, sensor not running).</summary>
        private void LogDiagnostics()
        {
            if (_diagnosticsLogged) return;
            _diagnosticsLogged = true;

            var installed = VoiceCommandEngine.InstalledRecognizers().ToList();
            if (installed.Count == 0)
            {
                Log("diagnostics: no speech recognizers installed at all - voice control cannot start");
            }
            else
            {
                var kinectTuned = VoiceCommandEngine.GetKinectRecognizer();
                foreach (var r in installed)
                {
                    bool isTuned = kinectTuned != null && kinectTuned.Id == r.Id;
                    Log($"diagnostics: recognizer '{r.Description}' ({r.Culture.Name}){(isTuned ? "  [Kinect-tuned]" : "")}");
                }
            }

            var best = VoiceCommandEngine.GetBestRecognizer();
            Log(best == null
                ? "diagnostics: no usable recognizer found"
                : $"diagnostics: will use '{best.Description}' ({best.Culture.Name})");

            var sensor = KinectManager.Instance.Sensor;
            Log(sensor == null
                ? "diagnostics: no Kinect sensor connected - the default recording device will be used"
                : $"diagnostics: sensor present (status {sensor.Status}) - Kinect microphone array preferred");
        }

        private void DispatchTest_Click(object sender, RoutedEventArgs e) => DispatchTestPhrase();

        private void TestPhraseBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            DispatchTestPhrase();
        }

        private void DispatchTestPhrase()
        {
            string phrase = TestPhraseBox.Text?.Trim();
            if (string.IsNullOrEmpty(phrase)) return;

            // Goes through the engine's normal Dispatch path, so this exercises exactly what a
            // spoken phrase does - including the confidence floor and the action dispatch.
            _engine.SimulatePhrase(phrase, 1.0f);
        }

        private void AutoListen_Changed(object sender, RoutedEventArgs e)
        {
            bool wanted = AutoListenCheck.IsChecked == true;
            if (AppConfig.GetBool(AppConfig.Keys.VoiceAutoListen, true) == wanted) return;   // programmatic init, not a user change

            AppConfig.Set(AppConfig.Keys.VoiceAutoListen, wanted);
            AppConfig.Save();
        }

        private void ConfidenceBox_LostFocus(object sender, RoutedEventArgs e)
        {
            double value;
            if (!double.TryParse(ConfidenceBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                value = _engine.ConfidenceThreshold;

            value = Math.Max(0.0, Math.Min(1.0, value));
            _engine.ConfidenceThreshold = (float)value;
            ConfidenceBox.Text = value.ToString("0.00", CultureInfo.InvariantCulture);

            AppConfig.Set(AppConfig.Keys.VoiceConfidenceThreshold, value);
            AppConfig.Save();
            Log($"confidence floor set to {value:0.00}");
        }

        private void AiFallback_Changed(object sender, RoutedEventArgs e)
        {
            bool wanted = AiFallbackCheck.IsChecked == true;
            if (AppConfig.GetBool(AppConfig.Keys.AiVoiceFallback, false) == wanted) return;   // programmatic init, not a user change

            AppConfig.Set(AppConfig.Keys.AiVoiceFallback, wanted);
            AppConfig.Save();

            Log(wanted
                ? (_assistant.IsEnabled
                    ? "unmatched phrases will be handed to the AI assistant"
                    : "AI fallback is on, but no model is configured/enabled yet - see the Integrations page")
                : "unmatched phrases will only be logged");
        }

        /// <summary>Free-form path: the assistant picks the tool to call. Runs off the UI thread,
        /// then logs whatever it did (the assistant speaks the same text when speech is on).</summary>
        private async Task AskAssistantAsync(string phrase)
        {
            Log($"  (asking the assistant: \"{phrase}\")");
            try
            {
                string reply = await _assistant.AskAsync(phrase);
                Dispatcher.Invoke(() => Log("assistant: " + reply));
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => Log("assistant failed: " + ex.Message));
            }
        }

        private void Log(string text)
        {
            RecognitionLog.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {text}");
            while (RecognitionLog.Items.Count > 150) RecognitionLog.Items.RemoveAt(RecognitionLog.Items.Count - 1);
        }
    }
}
