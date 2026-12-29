using System;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// The original one-call assistant API, kept so existing callers (the Voice Control page's
    /// "AI fallback", the Integrations page's ask box) keep working. It is now a thin front for the
    /// <see cref="AgentService"/>: the same request gets routed to the right specialist agent, can use
    /// several tools in a row, remembers the conversation, and passes the approval policy.
    /// </summary>
    public class AiAssistant
    {
        public bool IsEnabled => AgentService.Instance.IsEnabled;
        public bool SpeakReplies => AppConfig.GetBool(AppConfig.Keys.AiSpeakReplies, true);

        /// <summary>One full assistant turn. Returns the reply text (already spoken aloud when
        /// speech is enabled, so the caller only has to log it).</summary>
        public async Task<string> AskAsync(string text)
        {
            var result = await AgentService.Instance
                .AskAsync(text, "voice", SpeakReplies, null, null, true, CancellationToken.None)
                .ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(result.Text) ? "(no reply)" : result.Text;
        }

        /// <summary>Kept for compatibility: pulls the first JSON object out of a model reply.</summary>
        public static string ExtractJsonObject(string text) => MiniJson.ExtractJson(text);
    }
}
