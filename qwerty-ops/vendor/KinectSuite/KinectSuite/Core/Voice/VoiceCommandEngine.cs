using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using KinectSuite.Core;
using Microsoft.Kinect;

namespace KinectSuite.Core.Voice
{
    public class VoiceCommandRecognizedArgs : EventArgs
    {
        public string Phrase { get; }
        public float Confidence { get; }
        public VoiceCommandRecognizedArgs(string phrase, float confidence) { Phrase = phrase; Confidence = confidence; }
    }

    /// <summary>
    /// Voice command recognition fed from the Kinect's 4-microphone array, following the
    /// same pattern as the official Kinect SDK v1.8 "Speech Basics" sample: prefer the
    /// speech recognizer whose acoustic model was tuned for Kinect, feed it audio from
    /// <see cref="KinectAudioSource"/> instead of the default microphone, and load a
    /// simple fixed-phrase grammar (Kinect's noise-cancelling array works far better with
    /// a constrained grammar than free dictation).
    ///
    /// Two deliberate fallbacks, both of which used to make voice control look completely
    /// broken on otherwise perfectly usable machines:
    ///  - no Kinect-tuned acoustic model installed (very common - it only ships with the SDK's
    ///    optional Speech Platform components) -> use any installed en-* recognizer instead of
    ///    refusing to start, and say so through <see cref="EngineWarning"/>;
    ///  - no running sensor -> use the default recording device, so the rest of the pipeline
    ///    (phrases, actions, logging) can still be used and tested.
    /// </summary>
    public class VoiceCommandEngine : IDisposable
    {
        private SpeechRecognitionEngine _speechEngine;
        private Stream _audioStream;
        private List<string> _phraseList = new List<string>();

        public bool IsListening { get; private set; }

        /// <summary>Human-readable description of the recognizer/audio path in use, for the UI.</summary>
        public string RecognizerDescription { get; private set; } = "(not started)";
        public bool IsKinectTunedRecognizer { get; private set; }
        public bool IsUsingKinectAudio { get; private set; }
        public IReadOnlyList<string> Phrases => _phraseList;

        /// <summary>Recognition results below this confidence are reported through
        /// <see cref="RecognitionRejected"/> instead of firing commands. Persisted by the
        /// Voice Control page via AppConfig.</summary>
        public float ConfidenceThreshold { get; set; } = 0.55f;

        public event EventHandler<VoiceCommandRecognizedArgs> CommandRecognized;
        public event EventHandler<string> RecognitionRejected;
        public event EventHandler<string> EngineError;

        /// <summary>Non-fatal problems (degraded recognizer, microphone fallback, ...) - the
        /// engine keeps working, but the user should know why quality may differ.</summary>
        public event EventHandler<string> EngineWarning;

        /// <summary>All recognizers Windows currently exposes (either the desktop Speech
        /// recognizer or Microsoft Speech Platform ones).</summary>
        public static IEnumerable<RecognizerInfo> InstalledRecognizers()
        {
            try { return SpeechRecognitionEngine.InstalledRecognizers(); }
            catch { return Enumerable.Empty<RecognizerInfo>(); }
        }

        private static bool IsKinectTuned(RecognizerInfo info)
        {
            if (info == null) return false;
            string value;
            if (info.AdditionalInfo != null && info.AdditionalInfo.TryGetValue("Kinect", out value) &&
                "True".Equals(value, StringComparison.OrdinalIgnoreCase))
                return true;

            // Some installs expose the tuned model without the AdditionalInfo marker.
            return !string.IsNullOrEmpty(info.Id) && info.Id.IndexOf("Kinect", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsEnglish(RecognizerInfo info) =>
            info?.Culture != null && info.Culture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase);

        /// <summary>Finds the recognizer whose acoustic model is tuned for the Kinect
        /// microphone array, or null when that optional component isn't installed.</summary>
        public static RecognizerInfo GetKinectRecognizer() =>
            InstalledRecognizers().FirstOrDefault(r => IsKinectTuned(r) && IsEnglish(r));

        /// <summary>
        /// Best available recognizer, in order of preference: Kinect-tuned en-*, Kinect-tuned
        /// anything, plain en-*, then whatever exists at all. Never returns null on a machine
        /// with at least one language pack installed.
        /// </summary>
        public static RecognizerInfo GetBestRecognizer()
        {
            var all = InstalledRecognizers().ToList();
            return all.FirstOrDefault(r => IsKinectTuned(r) && IsEnglish(r))
                ?? all.FirstOrDefault(r => IsKinectTuned(r))
                ?? all.FirstOrDefault(r => IsEnglish(r))
                ?? all.FirstOrDefault();
        }

        /// <param name="phrases">The fixed set of phrases to listen for - keep this list
        /// short and distinct for best accuracy (Kinect's mic array is good, but it is
        /// not free dictation quality).</param>
        public bool Start(IEnumerable<string> phrases)
        {
            if (IsListening) Stop();

            _phraseList = (phrases ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (_phraseList.Count == 0)
            {
                EngineError?.Invoke(this, "No command phrases configured - add a phrase first.");
                return false;
            }

            var recognizerInfo = GetBestRecognizer();
            if (recognizerInfo == null)
            {
                EngineError?.Invoke(this, "No speech recognizer is installed. Add an en-* Windows " +
                    "language pack, or install the Microsoft Speech Platform Runtime (see docs/SETUP.md).");
                return false;
            }

            IsKinectTunedRecognizer = IsKinectTuned(recognizerInfo);
            if (!IsKinectTunedRecognizer)
            {
                // This used to be a hard failure ("no Kinect-tuned recognizer found"), so voice
                // control could never start on a machine without the SDK's optional speech
                // components - even though the plain desktop recognizer works fine with the
                // Kinect microphone array.
                EngineWarning?.Invoke(this, "The Kinect-tuned acoustic model isn't installed, so " +
                    $"'{recognizerInfo.Description}' is used instead. Recognition works, accuracy is " +
                    "just lower - see docs/SETUP.md to install the Kinect language pack.");
            }

            try
            {
                _speechEngine = new SpeechRecognitionEngine(recognizerInfo.Id);
                _speechEngine.LoadGrammar(BuildGrammar(_phraseList, recognizerInfo.Culture));

                _speechEngine.SpeechRecognized += OnSpeechRecognized;
                _speechEngine.SpeechRecognitionRejected += OnSpeechRejected;
                _speechEngine.RecognizeCompleted += OnRecognizeCompleted;

                AttachAudioInput();

                _speechEngine.RecognizeAsync(RecognizeMode.Multiple);
                IsListening = true;

                string source = IsUsingKinectAudio ? "Kinect mic array" : "default recording device";
                RecognizerDescription = $"{recognizerInfo.Description} ({recognizerInfo.Culture.Name}) via {source}";
                return true;
            }
            catch (Exception ex)
            {
                EngineError?.Invoke(this, ex.Message);
                Stop();
                return false;
            }
        }

        /// <summary>
        /// Prefers the Kinect's 4-mic array and falls back to the default recording device when
        /// there's no running sensor or the audio source refuses to start. Without the fallback,
        /// every voice feature was dead on any machine whose sensor was unplugged or busy.
        /// </summary>
        private void AttachAudioInput()
        {
            var sensor = KinectManager.Instance.Sensor;
            bool sensorUsable = sensor != null && sensor.Status == KinectStatus.Connected;

            if (sensorUsable)
            {
                try
                {
                    ConfigureKinectAudio(sensor.AudioSource);
                    _audioStream = sensor.AudioSource.Start();
                    _speechEngine.SetInputToAudioStream(
                        _audioStream,
                        new SpeechAudioFormatInfo(EncodingFormat.Pcm, 16000, 16, 1, 32000, 2, null));
                    IsUsingKinectAudio = true;
                    return;
                }
                catch (Exception ex)
                {
                    EngineWarning?.Invoke(this, $"Kinect microphone array unavailable ({ex.Message}); " +
                        "using the default recording device instead.");
                    try { sensor.AudioSource.Stop(); } catch { /* ignore */ }
                    _audioStream = null;
                    IsUsingKinectAudio = false;
                }
            }
            else
            {
                EngineWarning?.Invoke(this, "No running Kinect sensor, so the default recording " +
                    "device is used. Plug the sensor in for much better accuracy in a normal room.");
            }

            _speechEngine.SetInputToDefaultAudioDevice();
        }

        /// <summary>Same audio-source tweaks the official "Speech Basics" SDK sample applies:
        /// noise suppression and AGC on, echo cancellation off (nothing here listens to the
        /// speakers, and it costs a lot of CPU).</summary>
        private static void ConfigureKinectAudio(KinectAudioSource source)
        {
            if (source == null) return;
            try { source.AutomaticGainControlEnabled = true; } catch { /* ignore */ }
            try { source.NoiseSuppression = true; } catch { /* ignore */ }
            try { source.EchoCancellationMode = EchoCancellationMode.None; } catch { /* ignore */ }
        }

        private static Grammar BuildGrammar(IEnumerable<string> phrases, CultureInfo culture)
        {
            var choices = new Choices();
            choices.Add(phrases.ToArray());

            var gb = new GrammarBuilder { Culture = culture };
            gb.Append(choices);
            return new Grammar(gb);
        }

        /// <summary>
        /// Runs a phrase through exactly the same decision path as real speech. This is what the
        /// Voice Control page's "type a command" box uses, so the whole phrase -> action pipeline
        /// can be exercised (and verified) with no microphone and no sensor.
        /// </summary>
        public void SimulatePhrase(string phrase, float confidence = 1.0f)
        {
            if (string.IsNullOrWhiteSpace(phrase)) return;
            Dispatch(phrase.Trim(), confidence);
        }

        public void Stop()
        {
            bool wasUsingKinectAudio = IsUsingKinectAudio;
            IsListening = false;

            try
            {
                if (_speechEngine != null)
                {
                    _speechEngine.SpeechRecognized -= OnSpeechRecognized;
                    _speechEngine.SpeechRecognitionRejected -= OnSpeechRejected;
                    _speechEngine.RecognizeCompleted -= OnRecognizeCompleted;
                    try { _speechEngine.RecognizeAsyncCancel(); } catch { /* ignore */ }
                    _speechEngine.Dispose();
                }
            }
            catch { /* ignore */ }
            finally { _speechEngine = null; }

            // Only stop the Kinect audio stream if we were the ones who started it.
            if (wasUsingKinectAudio)
            {
                try { KinectManager.Instance.Sensor?.AudioSource.Stop(); } catch { /* ignore */ }
            }

            _audioStream = null;
            IsUsingKinectAudio = false;
        }

        private void OnSpeechRecognized(object sender, SpeechRecognizedEventArgs e)
        {
            Dispatch(e.Result.Text, e.Result.Confidence);
        }

        /// <summary>Single place where a recognized (or simulated) phrase becomes either a
        /// command or a rejection, so both paths behave identically.</summary>
        private void Dispatch(string text, float confidence)
        {
            if (confidence >= ConfidenceThreshold)
                CommandRecognized?.Invoke(this, new VoiceCommandRecognizedArgs(text, confidence));
            else
                RecognitionRejected?.Invoke(this, $"{text} (low confidence: {confidence:P0})");
        }

        private void OnSpeechRejected(object sender, SpeechRecognitionRejectedEventArgs e)
        {
            RecognitionRejected?.Invoke(this, "unrecognized speech");
        }

        /// <summary>Recognition in Multiple mode only ends if its input died (device unplugged,
        /// sensor re-enumerated, ...). Restart it so voice control recovers on its own instead of
        /// silently going deaf and needing a manual stop/start.</summary>
        private void OnRecognizeCompleted(object sender, RecognizeCompletedEventArgs e)
        {
            if (!IsListening || _speechEngine == null) return;

            if (e.Error != null)
                EngineWarning?.Invoke(this, "Recognition reported an error: " + e.Error.Message);

            try
            {
                if (!e.Cancelled) _speechEngine.RecognizeAsync(RecognizeMode.Multiple);
                else EngineWarning?.Invoke(this, "Recognition was cancelled - press Start Listening to resume.");
            }
            catch (Exception ex)
            {
                EngineError?.Invoke(this, "Could not resume recognition: " + ex.Message);
            }
        }

        public void Dispose() => Stop();
    }
}
