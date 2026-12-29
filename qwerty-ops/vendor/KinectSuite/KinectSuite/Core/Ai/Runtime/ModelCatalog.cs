using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace KinectSuite.Core.Ai
{
    /// <summary>The jobs a model can do in the agent. A small model per job beats one big model
    /// for everything: a 0.6B router is always loaded and answers in a blink, the 4B brain only
    /// wakes up when there is real thinking to do.</summary>
    public enum AiRole
    {
        /// <summary>Always-on tiny model: picks the specialist, health checks, simple one-shot commands.</summary>
        Fast,
        /// <summary>The main reasoning/tool-calling model.</summary>
        Brain,
        /// <summary>Looks at pictures: the Kinect colour camera and screenshots.</summary>
        Vision,
        /// <summary>Writes and explains code and scripts.</summary>
        Coder,
        /// <summary>Turns text into vectors for semantic memory search.</summary>
        Embed,
        /// <summary>Optional bigger/hosted model for the rare task the local ones fail (off by default).</summary>
        Escalation,
    }

    [Flags]
    public enum ModelKind
    {
        None = 0,
        Chat = 1,
        Tools = 2,      // native function calling
        Vision = 4,
        Embed = 8,
        Code = 16,
        Think = 32,     // reasoning model (slower, emits think blocks)
        Audio = 64,
    }

    public enum ModelTier { Micro, Small, Mid }
    public enum ModelFit { Comfortable, Tight, TooBig }

    public sealed class ModelEntry
    {
        public string Id;                 // Ollama tag
        public string Display;
        public string Family;
        public string Params;             // "0.6B"
        public ModelKind Kinds;
        public ModelTier Tier;
        public double DiskGb;             // approximate download size
        public string Note = "";
        public AiRole[] Suggested = new AiRole[0];

        /// <summary>Rough working-set estimate: weights plus context/KV cache and runtime overhead.</summary>
        public double NeedRamGb => DiskGb * 1.2 + (Kinds.HasFlag(ModelKind.Embed) ? 0.15 : 0.7);

        public bool Has(ModelKind k) => (Kinds & k) == k;
        public string KindsLabel
        {
            get
            {
                var parts = new List<string>();
                if (Has(ModelKind.Tools)) parts.Add("tools");
                if (Has(ModelKind.Vision)) parts.Add("vision");
                if (Has(ModelKind.Audio)) parts.Add("audio");
                if (Has(ModelKind.Code)) parts.Add("code");
                if (Has(ModelKind.Embed)) parts.Add("embeddings");
                if (Has(ModelKind.Think)) parts.Add("reasoning");
                if (parts.Count == 0) parts.Add("chat");
                return string.Join(", ", parts);
            }
        }

        public override string ToString() => Id + " (" + Params + ", ~" + DiskGb.ToString("0.0") + " GB)";
    }

    public sealed class HardwarePreset
    {
        public string Name;
        public string Hint;
        public Dictionary<AiRole, string> Roles = new Dictionary<AiRole, string>();
        public override string ToString() => Name;
    }

    /// <summary>
    /// The lightweight local models the suite knows how to use, with the same kind of
    /// "tier / size / fit" information a hardware-aware picker shows. Sizes are approximate
    /// download sizes of the default (4-bit) Ollama builds and drift between releases; the
    /// Agent page reads the real sizes from Ollama once a model is installed.
    /// </summary>
    public static class LocalModelCatalog
    {
        private static ModelEntry E(string id, string display, string family, string prm, ModelKind kinds, ModelTier tier,
            double gb, string note, params AiRole[] roles) =>
            new ModelEntry { Id = id, Display = display, Family = family, Params = prm, Kinds = kinds, Tier = tier, DiskGb = gb, Note = note, Suggested = roles };

        private const ModelKind C = ModelKind.Chat;
        private const ModelKind T = ModelKind.Tools;
        private const ModelKind V = ModelKind.Vision;
        private const ModelKind K = ModelKind.Think;

        public static readonly List<ModelEntry> All = new List<ModelEntry>
        {
            // ---- micro: always-on, runs on almost anything ----------------------------------------------
            E("smollm2:135m", "SmolLM2 135M", "SmolLM2", "135M", C, ModelTier.Micro, 0.09, "Absurdly small. Intent routing / classification only.", AiRole.Fast),
            E("smollm2:360m", "SmolLM2 360M", "SmolLM2", "360M", C, ModelTier.Micro, 0.23, "Tiny router that still follows a short JSON instruction.", AiRole.Fast),
            E("gemma3:270m", "Gemma 3 270M", "Gemma", "270M", C, ModelTier.Micro, 0.29, "Google's smallest; good at following a strict output format.", AiRole.Fast),
            E("qwen3:0.6b", "Qwen3 0.6B", "Qwen", "0.6B", C | T | K, ModelTier.Micro, 0.52, "Smallest model with native tool calling. The default always-on 'Fast' model.", AiRole.Fast),
            E("qwen3.5:0.8b", "Qwen3.5 0.8B", "Qwen", "0.8B", C | T | V | K, ModelTier.Micro, 1.0, "Tiny, multimodal, tool-calling (q8 build). Great Fast model if you have ~2 GB spare.", AiRole.Fast),
            E("qwen2.5:0.5b", "Qwen2.5 0.5B", "Qwen", "0.5B", C | T, ModelTier.Micro, 0.40, "Older but rock-solid at tiny sizes.", AiRole.Fast),
            E("gemma3:1b", "Gemma 3 1B", "Gemma", "1B", C, ModelTier.Micro, 0.82, "Fluent small talker (no native tool calling - uses the JSON protocol).", AiRole.Fast),
            E("llama3.2:1b", "Llama 3.2 1B", "Llama", "1B", C | T, ModelTier.Micro, 1.3, "Tool calling at 1B.", AiRole.Fast),
            E("qwen2.5:1.5b", "Qwen2.5 1.5B", "Qwen", "1.5B", C | T, ModelTier.Micro, 0.99, "Solid small tool caller.", AiRole.Fast, AiRole.Brain),
            E("deepseek-r1:1.5b", "DeepSeek-R1 1.5B", "DeepSeek", "1.5B", C | K, ModelTier.Micro, 1.1, "Reasoning distill. Slow-ish, no tool calling - for puzzles, not for control."),

            // ---- small: the sweet spot for a laptop / mini PC ---------------------------------------------
            E("qwen3:1.7b", "Qwen3 1.7B", "Qwen", "1.7B", C | T | K, ModelTier.Small, 1.4, "Best tiny all-rounder: tools + reasoning switch. Default 'Brain' for 4-8 GB machines.", AiRole.Fast, AiRole.Brain),
            E("smollm2:1.7b", "SmolLM2 1.7B", "SmolLM2", "1.7B", C, ModelTier.Small, 1.8, "Clean, fast chat model."),
            E("granite3.3:2b", "Granite 3.3 2B", "Granite", "2B", C | T, ModelTier.Small, 1.5, "IBM; strong instruction following for its size.", AiRole.Brain),
            E("qwen3.5:2b", "Qwen3.5 2B", "Qwen", "2B", C | T | V | K, ModelTier.Small, 2.7, "Multimodal + tools in ~2 GB (the 2b-q4_K_M tag is ~1.9 GB). One model for Brain and Vision.", AiRole.Brain, AiRole.Vision),
            E("llama3.2:3b", "Llama 3.2 3B", "Llama", "3B", C | T, ModelTier.Small, 2.0, "Very good instruction following; dependable tool caller.", AiRole.Brain),
            E("hermes3:3b", "Hermes 3 3B", "Hermes", "3B", C | T, ModelTier.Small, 2.0, "Nous Hermes: built for structured/JSON tool use.", AiRole.Brain),
            E("ministral-3:3b", "Ministral 3 3B", "Mistral", "3B", C | T | V, ModelTier.Small, 3.0, "Mistral's edge model: tools + vision. A good always-on watchdog.", AiRole.Brain, AiRole.Vision),
            E("phi4-mini", "Phi-4 mini", "Phi", "3.8B", C | T, ModelTier.Small, 2.5, "Microsoft; strong reasoning and function calling per GB.", AiRole.Brain),
            E("qwen3:4b", "Qwen3 4B", "Qwen", "4B", C | T | K, ModelTier.Small, 2.5, "Great quality/size; the usual recommendation for 8 GB machines.", AiRole.Brain),
            E("qwen3.5:4b", "Qwen3.5 4B", "Qwen", "4B", C | T | V | K, ModelTier.Small, 3.4, "Multimodal lightweight-agent model. Recommended Brain + Vision for 8-16 GB.", AiRole.Brain, AiRole.Vision),
            E("gemma3:4b", "Gemma 3 4B", "Gemma", "4B", C | V, ModelTier.Small, 3.3, "Good image understanding; no native tool calling.", AiRole.Vision),
            E("gemma4:e2b", "Gemma 4 E2B", "Gemma", "E2B", C | T | V | ModelKind.Audio | K, ModelTier.Small, 7.2, "Effective-2B edge model (text+image+audio in). Big on disk because of its embedding tables; computes like a 2B.", AiRole.Brain, AiRole.Vision),

            // ---- vision specialists ---------------------------------------------------------------------------------
            E("moondream", "Moondream 2", "Moondream", "1.8B", V, ModelTier.Small, 1.7, "Tiny dedicated vision-language model: 'what is the camera seeing'.", AiRole.Vision),
            E("qwen2.5vl:3b", "Qwen2.5-VL 3B", "Qwen", "3B", C | V, ModelTier.Small, 3.2, "Better OCR / layout than Moondream (read the screen).", AiRole.Vision),
            E("llava-phi3", "LLaVA-Phi3", "LLaVA", "3.8B", V, ModelTier.Small, 2.9, "Compact LLaVA variant.", AiRole.Vision),

            // ---- code ---------------------------------------------------------------------------------------------------
            E("qwen2.5-coder:1.5b", "Qwen2.5-Coder 1.5B", "Qwen", "1.5B", C | ModelKind.Code, ModelTier.Micro, 1.0, "Snippets, regexes, small scripts.", AiRole.Coder),
            E("qwen2.5-coder:3b", "Qwen2.5-Coder 3B", "Qwen", "3B", C | ModelKind.Code, ModelTier.Small, 1.9, "Noticeably better code at a small size.", AiRole.Coder),
            E("qwen2.5-coder:7b", "Qwen2.5-Coder 7B", "Qwen", "7B", C | ModelKind.Code, ModelTier.Mid, 4.7, "Real coding help; needs ~8 GB spare.", AiRole.Coder),

            // ---- mid: only if you have the RAM ---------------------------------------------------------------------
            E("qwen3:8b", "Qwen3 8B", "Qwen", "8B", C | T | K, ModelTier.Mid, 5.2, "Strong all-rounder.", AiRole.Brain),
            E("llama3.1:8b", "Llama 3.1 8B", "Llama", "8B", C | T, ModelTier.Mid, 4.9, "Dependable tool caller.", AiRole.Brain),
            E("hermes3:8b", "Hermes 3 8B", "Hermes", "8B", C | T, ModelTier.Mid, 4.7, "Excellent JSON/tool discipline.", AiRole.Brain),
            E("qwen3.5:9b", "Qwen3.5 9B", "Qwen", "9B", C | T | V | K, ModelTier.Mid, 6.6, "Closest local model to a hosted one. Brain + Vision on 16 GB.", AiRole.Brain, AiRole.Vision),
            E("gemma4:e4b", "Gemma 4 E4B", "Gemma", "E4B", C | T | V | ModelKind.Audio | K, ModelTier.Mid, 9.6, "Effective-4B multimodal; heavy on disk.", AiRole.Brain, AiRole.Vision),
            E("minicpm-v", "MiniCPM-V 8B", "MiniCPM", "8B", V, ModelTier.Mid, 5.5, "Strong vision at 8B.", AiRole.Vision),

            // ---- embeddings (semantic memory) ----------------------------------------------------------------------------
            E("all-minilm", "all-MiniLM 22M", "MiniLM", "22M", ModelKind.Embed, ModelTier.Micro, 0.05, "50 MB. Fine for a few thousand memories.", AiRole.Embed),
            E("nomic-embed-text", "Nomic Embed Text", "Nomic", "137M", ModelKind.Embed, ModelTier.Micro, 0.27, "Best default embedding model for the size.", AiRole.Embed),
            E("embeddinggemma", "EmbeddingGemma", "Gemma", "300M", ModelKind.Embed, ModelTier.Micro, 0.62, "Google's embedding model; multilingual.", AiRole.Embed),
            E("qwen3-embedding:0.6b", "Qwen3-Embedding 0.6B", "Qwen", "0.6B", ModelKind.Embed, ModelTier.Micro, 0.64, "High quality, long context.", AiRole.Embed),
            E("mxbai-embed-large", "mxbai-embed-large", "mxbai", "335M", ModelKind.Embed, ModelTier.Micro, 0.67, "Strong English retrieval.", AiRole.Embed),
        };

        public static ModelEntry Find(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string wanted = Canonical(id);
            return All.FirstOrDefault(m => Canonical(m.Id) == wanted);
        }

        /// <summary>"qwen3:1.7b" == "qwen3:1.7b", "moondream" == "moondream:latest".</summary>
        public static string Canonical(string id)
        {
            string s = (id ?? "").Trim().ToLowerInvariant();
            if (s.EndsWith(":latest", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 7);
            return s;
        }

        /// <summary>Does this model do native function calling? Unknown models are assumed to,
        /// and the runtime falls back to the JSON protocol the first time the server says otherwise.</summary>
        public static bool SupportsNativeTools(string modelId)
        {
            var entry = Find(modelId);
            return entry == null || entry.Has(ModelKind.Tools);
        }

        public static bool SupportsVision(string modelId)
        {
            var entry = Find(modelId);
            return entry != null && entry.Has(ModelKind.Vision);
        }

        public static IEnumerable<ModelEntry> ForRole(AiRole role) =>
            All.Where(m => m.Suggested.Contains(role)).OrderBy(m => m.DiskGb);

        public static ModelFit FitFor(ModelEntry entry, double totalRamGb)
        {
            double usable = Math.Max(1.0, totalRamGb) * 0.65;     // leave room for Windows, Kinect, the games...
            double need = entry.NeedRamGb;
            if (need <= usable * 0.55) return ModelFit.Comfortable;
            if (need <= usable) return ModelFit.Tight;
            return ModelFit.TooBig;
        }

        public static readonly HardwarePreset[] Presets =
        {
            new HardwarePreset
            {
                Name = "Lean (4-8 GB RAM, no GPU)",
                Hint = "Two tiny models and a 50 MB embedder. Everything stays responsive on a mini PC or an old laptop.",
                Roles = new Dictionary<AiRole, string>
                {
                    { AiRole.Fast, "qwen3:0.6b" }, { AiRole.Brain, "qwen3:1.7b" }, { AiRole.Vision, "moondream" },
                    { AiRole.Coder, "qwen2.5-coder:1.5b" }, { AiRole.Embed, "all-minilm" },
                },
            },
            new HardwarePreset
            {
                Name = "Balanced (8-16 GB RAM)",
                Hint = "A multimodal 4B brain that also does vision (one model loaded, not two), a tiny always-on router, and a proper embedder.",
                Roles = new Dictionary<AiRole, string>
                {
                    { AiRole.Fast, "qwen3.5:0.8b" }, { AiRole.Brain, "qwen3.5:4b" }, { AiRole.Vision, "qwen3.5:4b" },
                    { AiRole.Coder, "qwen2.5-coder:3b" }, { AiRole.Embed, "nomic-embed-text" },
                },
            },
            new HardwarePreset
            {
                Name = "Strong (16+ GB RAM or a GPU)",
                Hint = "A 9B multimodal brain. Fast and Vision still run on small models so the big one only wakes for real work.",
                Roles = new Dictionary<AiRole, string>
                {
                    { AiRole.Fast, "qwen3.5:2b" }, { AiRole.Brain, "qwen3.5:9b" }, { AiRole.Vision, "qwen3.5:9b" },
                    { AiRole.Coder, "qwen2.5-coder:7b" }, { AiRole.Embed, "embeddinggemma" },
                },
            },
        };

        public static HardwarePreset RecommendedPreset(double totalRamGb)
        {
            if (totalRamGb < 7.5) return Presets[0];
            if (totalRamGb < 15) return Presets[1];
            return Presets[2];
        }
    }

    /// <summary>Installed RAM, with a manual override for machines where detection fails.</summary>
    public static class SystemInfo
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX buffer);

        public static double TotalRamGb
        {
            get
            {
                int manual = AppConfig.GetInt(AppConfig.Keys.AiRamGbOverride, 0);
                if (manual > 0) return manual;

                try
                {
                    var status = new MEMORYSTATUSEX();
                    if (GlobalMemoryStatusEx(status) && status.ullTotalPhys > 0)
                        return Math.Round(status.ullTotalPhys / 1073741824.0, 1);
                }
                catch { /* not Windows (tests) - try /proc */ }

                try
                {
                    if (File.Exists("/proc/meminfo"))
                    {
                        foreach (var line in File.ReadLines("/proc/meminfo"))
                        {
                            if (!line.StartsWith("MemTotal:", StringComparison.Ordinal)) continue;
                            var digits = new string(line.Where(char.IsDigit).ToArray());
                            long kb;
                            if (long.TryParse(digits, out kb)) return Math.Round(kb / 1048576.0, 1);
                        }
                    }
                }
                catch { /* ignore */ }

                return 8.0;
            }
        }

        public static int CpuThreads => Environment.ProcessorCount;
    }

    /// <summary>Resolves "which model plays this role" from config, with sensible fallbacks, and
    /// builds a ready-to-use <see cref="LlmClient"/> for it.</summary>
    public static class ModelRoles
    {
        public static readonly AiRole[] AllRoles = (AiRole[])Enum.GetValues(typeof(AiRole));

        private static string Key(AiRole role, string field) => AppConfig.Keys.AiRolePrefix + role + "." + field;

        /// <summary>True when the user explicitly picked a model for this role.</summary>
        public static bool HasExplicit(AiRole role)
        {
            if (role == AiRole.Brain) return !string.IsNullOrWhiteSpace(AppConfig.Get(AppConfig.Keys.AiModel, ""));
            return !string.IsNullOrWhiteSpace(AppConfig.Get(Key(role, "Model"), ""));
        }

        public static string ExplicitModel(AiRole role) =>
            role == AiRole.Brain ? AppConfig.Get(AppConfig.Keys.AiModel, "") : AppConfig.Get(Key(role, "Model"), "");

        public static void Set(AiRole role, string model, string baseUrl = null, string apiKey = null)
        {
            if (role == AiRole.Brain)
            {
                AppConfig.Set(AppConfig.Keys.AiModel, model ?? "");
                if (baseUrl != null) AppConfig.Set(AppConfig.Keys.AiBaseUrl, baseUrl);
                if (apiKey != null) AppConfig.SetSecret(AppConfig.Keys.AiApiKey, apiKey);
                return;
            }

            AppConfig.Set(Key(role, "Model"), model ?? "");
            if (baseUrl != null) AppConfig.Set(Key(role, "BaseUrl"), baseUrl);
            if (apiKey != null) AppConfig.SetSecret(Key(role, "ApiKey"), apiKey);
        }

        public static string ExplicitBaseUrl(AiRole role) =>
            role == AiRole.Brain ? AppConfig.Get(AppConfig.Keys.AiBaseUrl, "") : AppConfig.Get(Key(role, "BaseUrl"), "");

        /// <summary>The client for a role. Roles without their own setting fall back: Fast and Coder
        /// to the Brain; Vision to the Brain when the Brain can see; Embed and Escalation have no
        /// fallback (the caller checks <see cref="LlmClient.IsConfigured"/>).</summary>
        public static LlmClient Client(AiRole role)
        {
            var brain = LlmClient.FromConfig();
            if (role == AiRole.Brain) return brain;

            string model = AppConfig.Get(Key(role, "Model"), "");
            string baseUrl = AppConfig.Get(Key(role, "BaseUrl"), "");
            string key = AppConfig.GetSecret(Key(role, "ApiKey"), "");

            if (string.IsNullOrWhiteSpace(model))
            {
                switch (role)
                {
                    case AiRole.Fast:
                    case AiRole.Coder:
                        brain.Label = role.ToString().ToLowerInvariant();
                        return brain;
                    case AiRole.Vision:
                        if (LocalModelCatalog.SupportsVision(brain.Model)) { brain.Label = "vision"; return brain; }
                        break;
                }
                return new LlmClient { Label = role.ToString().ToLowerInvariant() };    // unconfigured
            }

            return new LlmClient
            {
                BaseUrl = string.IsNullOrWhiteSpace(baseUrl) ? brain.BaseUrl : baseUrl,
                ApiKey = string.IsNullOrWhiteSpace(baseUrl) ? (string.IsNullOrWhiteSpace(key) ? brain.ApiKey : key) : key,
                Model = model,
                Temperature = role == AiRole.Fast ? 0.0 : brain.Temperature,
                Label = role.ToString().ToLowerInvariant(),
            };
        }

        public static bool IsConfigured(AiRole role) => Client(role).IsConfigured;

        public static void ApplyPreset(HardwarePreset preset)
        {
            foreach (var kv in preset.Roles)
            {
                // The Brain keeps whatever endpoint is set; if none is, assume local Ollama.
                if (kv.Key == AiRole.Brain)
                {
                    AppConfig.Set(AppConfig.Keys.AiModel, kv.Value);
                    if (string.IsNullOrWhiteSpace(AppConfig.Get(AppConfig.Keys.AiBaseUrl, "")))
                        AppConfig.Set(AppConfig.Keys.AiBaseUrl, "http://127.0.0.1:11434/v1");
                }
                else
                {
                    AppConfig.Set(Key(kv.Key, "Model"), kv.Value);
                }
            }
            AppConfig.Save();
        }

        public static string Describe()
        {
            var lines = new List<string>();
            foreach (var role in AllRoles)
            {
                var c = Client(role);
                lines.Add(role + ": " + (c.IsConfigured ? c.Model + (HasExplicit(role) ? "" : " (fallback)") : "(none)"));
            }
            return string.Join("\n", lines);
        }
    }
}
