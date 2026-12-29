using System;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Ai;

namespace KinectSuite.Core.Voice
{
    /// <summary>
    /// Hands-free voice assistant: always listening, locally. The microphone (Kinect array or default
    /// device) is cut into utterances by a voice-activity detector; each one is sent to a local Whisper
    /// server; a transcript that starts with the wake word ("hey kinect ...") becomes a command for the
    /// agent team, which answers out loud (Piper or the Windows voice). The ear mutes itself while the PC
    /// is speaking, so it never answers itself.
    ///
    /// The Kinect's audio stream can only be opened once, so this is an alternative to the SAPI grammar
    /// engine in <see cref="VoiceCommandEngine"/> (which gives you exact-phrase commands with no extra
    /// software): turn this on when you want free-form speech.
    /// </summary>
    public sealed class AssistantVoiceLoop
    {
        private CancellationTokenSource _cts;
        private DateTime _awaitingCommandUntil = DateTime.MinValue;

        public bool IsRunning { get; private set; }

        /// <summary>Every transcript (for the log), before wake-word filtering.</summary>
        public event Action<string> Heard;
        /// <summary>A command with the wake word removed, ready for the agent / voice bindings.</summary>
        public event Action<string> CommandHeard;
        public event Action<string> Status;

        public bool Start()
        {
            if (IsRunning) return true;

            if (!LocalSpeech.WhisperConfigured)
            {
                Report("Set the Whisper endpoint first (config.ini: WhisperEndpoint=http://127.0.0.1:8080/inference).");
                return false;
            }

            IPcmSource source;
            try
            {
                var kinect = KinectManager.Instance;
                if (!kinect.IsRunning) kinect.TryStart();
                source = kinect.IsRunning ? (IPcmSource)new KinectPcmSource(kinect.Sensor) : new WaveInPcmSource();
                source.Start();
            }
            catch (Exception ex)
            {
                Report("Could not open a microphone: " + ex.Message);
                return false;
            }

            _cts = new CancellationTokenSource();
            IsRunning = true;
            Report("Listening (" + (source is KinectPcmSource ? "Kinect microphone array" : "default microphone") + "). Say \"" + WakeWordText + "\" first.");
            var token = _cts.Token;
            _ = Task.Run(() => Loop(source, token));
            return true;
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            try { _cts.Cancel(); } catch { }
            Report("Stopped.");
        }

        private static string WakeWordText => AppConfig.Get(AppConfig.Keys.VoiceWakeWord, "kinect");

        private void Report(string message)
        {
            var h = Status;
            if (h != null) { try { h(message); } catch { } }
        }

        private async Task Loop(IPcmSource source, CancellationToken ct)
        {
            var recorder = new UtteranceRecorder();
            var vad = new VadSettings();
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    byte[] pcm = recorder.RecordOne(source, vad, ct, () => LocalSpeech.IsSpeaking);
                    if (pcm == null) break;

                    string text;
                    try { text = await LocalSpeech.TranscribeAsync(WavUtil.PcmToWav(pcm), ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { Report("Whisper error: " + ex.Message); await Task.Delay(1500).ConfigureAwait(false); continue; }

                    if (string.IsNullOrWhiteSpace(text)) continue;
                    var heard = Heard;
                    if (heard != null) { try { heard(text); } catch { } }

                    Route(text);
                }
            }
            finally
            {
                try { source.Stop(); source.Dispose(); } catch { }
                IsRunning = false;
            }
        }

        private void Route(string text)
        {
            bool requireWake = AppConfig.GetBool(AppConfig.Keys.VoiceRequireWakeWord, true);
            string command;

            if (!requireWake) command = text;
            else if (WakeWord.TryStrip(text, WakeWordText, out command)) { /* wake word present */ }
            else if (DateTime.Now < _awaitingCommandUntil) command = text;            // follow-up after a bare "hey kinect"
            else return;                                                              // ordinary conversation: ignore

            if (string.IsNullOrWhiteSpace(command))
            {
                _awaitingCommandUntil = DateTime.Now.AddSeconds(8);                   // bare wake word: expect the command next
                AiToolRegistry.Speak("Yes?");
                return;
            }

            _awaitingCommandUntil = DateTime.MinValue;
            var h = CommandHeard;
            if (h != null) { try { h(command); } catch { } }
        }
    }
}
