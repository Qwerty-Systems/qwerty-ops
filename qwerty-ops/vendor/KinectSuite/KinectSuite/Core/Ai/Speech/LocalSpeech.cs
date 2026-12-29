using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    public static class WavUtil
    {
        /// <summary>Wraps raw little-endian PCM in a RIFF/WAVE header.</summary>
        public static byte[] PcmToWav(byte[] pcm, int sampleRate = 16000, int channels = 1, int bitsPerSample = 16)
        {
            using (var ms = new MemoryStream(44 + pcm.Length))
            using (var w = new BinaryWriter(ms, Encoding.ASCII))
            {
                int byteRate = sampleRate * channels * bitsPerSample / 8;
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + pcm.Length);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((short)1);                       // PCM
                w.Write((short)channels);
                w.Write(sampleRate);
                w.Write(byteRate);
                w.Write((short)(channels * bitsPerSample / 8));
                w.Write((short)bitsPerSample);
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(pcm.Length);
                w.Write(pcm);
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>Root-mean-square level of 16-bit mono PCM (0..32768).</summary>
        public static double Rms(byte[] buffer, int offset, int count)
        {
            int samples = count / 2;
            if (samples <= 0) return 0;
            double sum = 0;
            for (int i = 0; i < samples; i++)
            {
                short s = (short)(buffer[offset + i * 2] | (buffer[offset + i * 2 + 1] << 8));
                sum += (double)s * s;
            }
            return Math.Sqrt(sum / samples);
        }
    }

    /// <summary>A blocking source of 16 kHz / 16-bit / mono PCM (the Kinect mic array, or the default microphone).</summary>
    public interface IPcmSource : IDisposable
    {
        void Start();
        /// <summary>Blocks until some audio is available; returns 0 when the source has ended.</summary>
        int Read(byte[] buffer, int offset, int count);
        void Stop();
    }

    public sealed class VadSettings
    {
        public int SampleRate = 16000;
        public int FrameMs = 100;
        public int MinSpeechFrames = 2;          // 200 ms above threshold to start
        public int SilenceFramesToEnd = 9;       // 900 ms of quiet ends the utterance
        public int MaxFrames = 120;              // 12 s cap
        public int PreRollFrames = 3;            // keep 300 ms before the speech started
        public int MinUtteranceFrames = 4;       // ignore blips shorter than 400 ms
        public double MinRms = 350;
        public double NoiseMultiplier = 3.0;

        public int FrameBytes => SampleRate * 2 * FrameMs / 1000;
    }

    /// <summary>
    /// Energy-based voice activity detection with an adaptive noise floor: waits for speech, records
    /// it with a little lead-in, and stops after a pause. Pure logic over <see cref="IPcmSource"/>,
    /// so it is tested with synthetic audio and needs no hardware.
    /// </summary>
    public sealed class UtteranceRecorder
    {
        /// <param name="isMuted">true while the PC itself is speaking (so it never transcribes its own voice).</param>
        /// <returns>PCM of one utterance, or null when the source ended / was cancelled.</returns>
        public byte[] RecordOne(IPcmSource source, VadSettings s, CancellationToken ct, Func<bool> isMuted = null)
        {
            int frameBytes = s.FrameBytes;
            var frame = new byte[frameBytes];
            var preroll = new Queue<byte[]>();
            var utterance = new List<byte[]>();

            double floor = 150;
            int speechRun = 0, silenceRun = 0, speechFrames = 0;
            bool recording = false;

            while (!ct.IsCancellationRequested)
            {
                int got = 0;
                while (got < frameBytes)
                {
                    int n = source.Read(frame, got, frameBytes - got);
                    if (n <= 0) return null;
                    got += n;
                    if (ct.IsCancellationRequested) return null;
                }

                if (isMuted != null && isMuted())
                {
                    preroll.Clear(); utterance.Clear();
                    recording = false; speechRun = silenceRun = speechFrames = 0;
                    continue;
                }

                double rms = WavUtil.Rms(frame, 0, frameBytes);
                double threshold = Math.Max(s.MinRms, floor * s.NoiseMultiplier);
                bool loud = rms > threshold;
                var copy = (byte[])frame.Clone();

                if (!recording)
                {
                    if (!loud) floor = floor * 0.95 + rms * 0.05;               // learn the room's background level

                    preroll.Enqueue(copy);
                    while (preroll.Count > s.PreRollFrames + s.MinSpeechFrames) preroll.Dequeue();

                    speechRun = loud ? speechRun + 1 : 0;
                    if (speechRun >= s.MinSpeechFrames)
                    {
                        recording = true;
                        utterance.AddRange(preroll);
                        speechFrames = speechRun;
                        silenceRun = 0;
                    }
                    continue;
                }

                utterance.Add(copy);
                if (loud) { speechFrames++; silenceRun = 0; } else silenceRun++;

                bool ended = silenceRun >= s.SilenceFramesToEnd || utterance.Count >= s.MaxFrames;
                if (!ended) continue;

                if (speechFrames < s.MinUtteranceFrames)                        // a cough or a door: start over
                {
                    utterance.Clear(); preroll.Clear();
                    recording = false; speechRun = silenceRun = speechFrames = 0;
                    continue;
                }

                int keep = Math.Max(1, utterance.Count - Math.Max(0, silenceRun - 2));   // trim the trailing silence, keep a little
                var pcm = new List<byte>(keep * frameBytes);
                for (int i = 0; i < keep; i++) pcm.AddRange(utterance[i]);
                return pcm.ToArray();
            }
            return null;
        }
    }

    /// <summary>
    /// Local speech in and out: a client for a local Whisper server (whisper.cpp's <c>whisper-server</c>,
    /// faster-whisper-server, LocalAI... anything that accepts a multipart WAV upload) and Piper
    /// text-to-speech via its command-line binary. Both are optional; when they are not set up the
    /// suite falls back to the Windows speech engines it always used.
    /// </summary>
    public static class LocalSpeech
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        private static readonly object SpeakGate = new object();

        /// <summary>True while any text-to-speech is playing (the microphone loop mutes itself).</summary>
        public static bool IsSpeaking => DateTime.Now < _speakingUntil;
        private static DateTime _speakingUntil = DateTime.MinValue;

        public static void MarkSpeaking(TimeSpan duration) => _speakingUntil = DateTime.Now + duration;
        public static void MarkSilent() => _speakingUntil = DateTime.Now.AddMilliseconds(350);   // tail: room echo

        // ------------------------------------------------------------------ Whisper (speech to text)

        public static string WhisperEndpoint => AppConfig.Get(AppConfig.Keys.WhisperEndpoint, "");
        public static bool WhisperConfigured => !string.IsNullOrWhiteSpace(WhisperEndpoint);

        public static async Task<string> TranscribeAsync(byte[] wav, CancellationToken ct = default(CancellationToken))
        {
            if (!WhisperConfigured) throw new InvalidOperationException("No Whisper endpoint configured (WhisperEndpoint).");

            // Strictly quoted Content-Disposition headers: .NET's default writes name=file (unquoted) and adds a
            // filename*= parameter, which whisper.cpp's embedded HTTP server (cpp-httplib) does not parse.
            using (var form = new MultipartFormDataContent())
            {
                var file = new ByteArrayContent(wav);
                file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
                file.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("form-data") { Name = "\"file\"", FileName = "\"speech.wav\"" };
                form.Add(file);
                form.Add(FormField("response_format", "json"));
                form.Add(FormField("temperature", "0"));
                form.Add(FormField("model", AppConfig.Get(AppConfig.Keys.WhisperModelName, "whisper-1")));

                using (var response = await Http.PostAsync(WhisperEndpoint, form, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("Whisper server said " + (int)response.StatusCode + ": " + LlmClient.Clip(body, 200));

                    var obj = MiniJson.AsObject(MiniJson.Parse(body));
                    string text = obj != null ? MiniJson.AsString(MiniJson.Get(obj, "text")) : body;
                    return CleanTranscript(text ?? body);
                }
            }
        }

        private static StringContent FormField(string name, string value)
        {
            var part = new StringContent(value);
            part.Headers.ContentType = null;
            part.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
            return part;
        }

        public static async Task<bool> WhisperReachableAsync()
        {
            if (!WhisperConfigured) return false;
            try
            {
                var uri = new Uri(WhisperEndpoint);
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
                using (var response = await Http.GetAsync(uri.GetLeftPart(UriPartial.Authority) + "/", cts.Token).ConfigureAwait(false))
                    return true;                                                   // any HTTP answer means it is up
            }
            catch { return false; }
        }

        /// <summary>Whisper emits tags like [BLANK_AUDIO] and (music) for non-speech; drop them.</summary>
        public static string CleanTranscript(string text)
        {
            string t = Regex.Replace(text ?? "", @"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*", " ");
            t = Regex.Replace(t, @"\s+", " ").Trim();
            if (t.Length < 2) return "";
            if (Regex.IsMatch(t, @"^(thanks for watching|thank you)[.!]?$", RegexOptions.IgnoreCase)) return "";   // classic Whisper hallucination on silence
            return t;
        }

        // ------------------------------------------------------------------ Piper (text to speech)

        public static string PiperExe => AppConfig.Get(AppConfig.Keys.PiperExe, "");
        public static string PiperModel => AppConfig.Get(AppConfig.Keys.PiperModel, "");
        public static bool PiperConfigured => File.Exists(PiperExe) && File.Exists(PiperModel);

        /// <summary>Speaks with Piper if it is set up. Returns false when it isn't, so the caller can fall back.
        /// Returns immediately; playback happens on a background thread, one utterance at a time.</summary>
        public static bool TrySpeakPiper(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || !PiperConfigured) return false;

            Task.Run(() =>
            {
                lock (SpeakGate)
                {
                    string wav = Path.Combine(Path.GetTempPath(), "kinect_piper_" + Guid.NewGuid().ToString("N") + ".wav");
                    try
                    {
                        MarkSpeaking(TimeSpan.FromSeconds(60));
                        var psi = new ProcessStartInfo(PiperExe, "--model \"" + PiperModel + "\" --output_file \"" + wav + "\"")
                        {
                            RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
                            WorkingDirectory = Path.GetDirectoryName(PiperExe),
                        };

                        using (var p = Process.Start(psi))
                        {
                            var bytes = new UTF8Encoding(false).GetBytes(text.Replace("\r", " ").Replace("\n", " ") + "\n");
                            p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                            p.StandardInput.Close();
                            if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } }
                        }

                        if (File.Exists(wav))
                        {
                            using (var player = new System.Media.SoundPlayer(wav)) player.PlaySync();
                        }
                    }
                    catch { /* Piper failed: the written reply is still on screen */ }
                    finally
                    {
                        try { if (File.Exists(wav)) File.Delete(wav); } catch { }
                        MarkSilent();
                    }
                }
            });
            return true;
        }
    }
}
