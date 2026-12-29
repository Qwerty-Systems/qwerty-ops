using System;
using System.Collections.Generic;
using System.IO;

namespace KinectSuite.Core.Audio
{
    public enum ToneShape
    {
        Sine,
        Square,
        Triangle,
        Noise,
    }

    /// <summary>One note of a sound effect.</summary>
    public struct Tone
    {
        public double FrequencyHz;
        public double Seconds;
        public ToneShape Shape;
        public double Gain;             // 0..1, relative to the effect's overall volume

        public Tone(double frequencyHz, double seconds, ToneShape shape = ToneShape.Sine, double gain = 1.0)
        {
            FrequencyHz = frequencyHz;
            Seconds = seconds;
            Shape = shape;
            Gain = gain;
        }
    }

    /// <summary>
    /// Turns short note recipes into a playable 16-bit mono PCM WAV in memory. This is what lets
    /// the suite have real game sound effects without shipping (or hunting for) any .wav assets,
    /// and it works regardless of the user's Windows sound scheme - which is exactly why the old
    /// SystemSounds-based implementation was silent on a lot of machines.
    /// </summary>
    public static class ToneSynth
    {
        public const int SampleRate = 22050;
        private const int BitsPerSample = 16;
        private const int Channels = 1;
        private const double FadeSeconds = 0.004;   // prevents clicks at note edges

        public static byte[] BuildWav(IReadOnlyList<Tone> tones, double volume)
        {
            var samples = BuildSamples(tones, volume);
            return WrapInWavHeader(samples);
        }

        /// <summary>Renders the tones to raw 16-bit samples (exposed so tests can inspect the
        /// signal rather than only the container).</summary>
        public static short[] BuildSamples(IReadOnlyList<Tone> tones, double volume)
        {
            if (tones == null || tones.Count == 0) return new short[0];

            volume = Math.Max(0.0, Math.Min(1.0, volume));

            int totalSamples = 0;
            for (int i = 0; i < tones.Count; i++)
                totalSamples += Math.Max(1, (int)(tones[i].Seconds * SampleRate));

            var samples = new short[totalSamples];
            var rng = new Random(20260926);            // deterministic noise for reproducible tests
            int writeAt = 0;

            for (int i = 0; i < tones.Count; i++)
            {
                var tone = tones[i];
                int count = Math.Max(1, (int)(tone.Seconds * SampleRate));
                int fadeSamples = Math.Max(1, (int)(FadeSeconds * SampleRate));
                double gain = Math.Max(0.0, Math.Min(1.0, tone.Gain)) * volume * 0.85;

                for (int n = 0; n < count; n++)
                {
                    double t = (double)n / SampleRate;
                    double phase = tone.FrequencyHz * t;
                    double value;

                    switch (tone.Shape)
                    {
                        case ToneShape.Square:
                            value = Math.Sign(Math.Sin(2 * Math.PI * phase));
                            break;
                        case ToneShape.Triangle:
                            value = 2.0 / Math.PI * Math.Asin(Math.Sin(2 * Math.PI * phase));
                            break;
                        case ToneShape.Noise:
                            value = rng.NextDouble() * 2 - 1;
                            break;
                        default:
                            value = Math.Sin(2 * Math.PI * phase);
                            break;
                    }

                    // Percussive envelope: quick decay, plus fades so notes never click.
                    double envelope = Math.Exp(-3.0 * (t / Math.Max(0.001, tone.Seconds)));
                    if (n < fadeSamples) envelope *= (double)n / fadeSamples;
                    int fromEnd = count - 1 - n;
                    if (fromEnd < fadeSamples) envelope *= (double)fromEnd / fadeSamples;

                    double scaled = value * envelope * gain * short.MaxValue;
                    samples[writeAt + n] = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, scaled));
                }

                writeAt += count;
            }

            return samples;
        }

        private static byte[] WrapInWavHeader(short[] samples)
        {
            int dataBytes = samples.Length * sizeof(short);
            using (var stream = new MemoryStream(44 + dataBytes))
            using (var writer = new BinaryWriter(stream))
            {
                int byteRate = SampleRate * Channels * BitsPerSample / 8;
                short blockAlign = (short)(Channels * BitsPerSample / 8);

                writer.Write(new[] { 'R', 'I', 'F', 'F' });
                writer.Write(36 + dataBytes);
                writer.Write(new[] { 'W', 'A', 'V', 'E' });
                writer.Write(new[] { 'f', 'm', 't', ' ' });
                writer.Write(16);                       // PCM subchunk size
                writer.Write((short)1);                 // PCM
                writer.Write((short)Channels);
                writer.Write(SampleRate);
                writer.Write(byteRate);
                writer.Write(blockAlign);
                writer.Write((short)BitsPerSample);
                writer.Write(new[] { 'd', 'a', 't', 'a' });
                writer.Write(dataBytes);

                foreach (short sample in samples) writer.Write(sample);
                writer.Flush();
                return stream.ToArray();
            }
        }
    }
}
