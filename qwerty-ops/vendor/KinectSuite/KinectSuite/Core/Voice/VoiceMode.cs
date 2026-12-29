using System;
using System.Threading;
using KinectSuite.Core.Ai;

namespace KinectSuite.Core.Voice
{
    /// <summary>
    /// Owns the hands-free assistant and arbitrates the microphone. The Kinect audio stream can only be
    /// opened by one consumer, so the SAPI phrase-grammar engine (Voice Control page) and the Whisper
    /// assistant take turns: starting one stops the other. Spoken commands first try the phrases you
    /// configured on the Voice Control page (they stay deterministic), then go to the agent team.
    /// </summary>
    public static class VoiceMode
    {
        public static readonly AssistantVoiceLoop Assistant = new AssistantVoiceLoop();

        /// <summary>Set by the Voice Control page: runs a configured phrase binding, returns true if one matched.</summary>
        public static Func<string, bool> BindingHandler;

        /// <summary>Asks the Voice Control page to release the microphone.</summary>
        public static event Action StopGrammarEngineRequested;

        /// <summary>Human-readable lines for any page that wants to show what the assistant is doing.</summary>
        public static event Action<string> Log;

        static VoiceMode()
        {
            Assistant.Heard += text => Say("(heard) " + text);
            Assistant.Status += message => Say(message);
            Assistant.CommandHeard += OnCommand;
        }

        private static void Say(string line)
        {
            var handler = Log;
            if (handler != null) { try { handler(line); } catch { } }
        }

        public static bool StartAssistant()
        {
            var stop = StopGrammarEngineRequested;
            if (stop != null) { try { stop(); } catch { } }
            Thread.Sleep(300);                                  // let the other engine release the audio stream

            bool ok = Assistant.Start();
            AppConfig.Set(AppConfig.Keys.VoiceAssistantMode, ok);
            AppConfig.Save();
            if (ok) { try { KinectAgentHost.EnsureEventBus(); } catch { } }
            return ok;
        }

        public static void StopAssistant()
        {
            Assistant.Stop();
            AppConfig.Set(AppConfig.Keys.VoiceAssistantMode, false);
            AppConfig.Save();
        }

        private static async void OnCommand(string text)
        {
            Say("» " + text);
            try
            {
                var binding = BindingHandler;
                if (binding != null && binding(text)) return;       // a configured phrase wins

                var result = await AgentService.Instance
                    .AskAsync(text, "voice", AppConfig.GetBool(AppConfig.Keys.AiSpeakReplies, true), null, null, true, CancellationToken.None)
                    .ConfigureAwait(false);
                Say("Kin: " + (string.IsNullOrWhiteSpace(result.Text) ? "(no reply)" : result.Text));
            }
            catch (Exception ex)
            {
                Say("assistant failed: " + ex.Message);
            }
        }
    }
}
