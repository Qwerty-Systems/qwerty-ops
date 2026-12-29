using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using KinectSuite.Core.Networking;

namespace KinectSuite.Core.Ai
{
    /// <summary>How much damage a tool can do, which decides whether a human has to approve it.</summary>
    public enum ToolRisk
    {
        /// <summary>Reads state, changes nothing. Never needs approval.</summary>
        Read,
        /// <summary>Changes something reversible or local (switch page, change volume, remember a fact).</summary>
        Act,
        /// <summary>Can type, run code, reach the network or write files - always worth a second look.</summary>
        Sensitive,
    }

    public sealed class ToolParam
    {
        public string Name;
        public string Type = "string";          // string | integer | number | boolean
        public string Description = "";
        public bool Required;
        public string[] Enum;

        public static ToolParam Str(string name, string description, bool required = false, params string[] allowed) =>
            new ToolParam { Name = name, Type = "string", Description = description, Required = required, Enum = allowed != null && allowed.Length > 0 ? allowed : null };
        public static ToolParam Int(string name, string description, bool required = false) =>
            new ToolParam { Name = name, Type = "integer", Description = description, Required = required };
        public static ToolParam Num(string name, string description, bool required = false) =>
            new ToolParam { Name = name, Type = "number", Description = description, Required = required };
        public static ToolParam Bool(string name, string description, bool required = false) =>
            new ToolParam { Name = name, Type = "boolean", Description = description, Required = required };
    }

    /// <summary>Ambient information about who is calling a tool right now (flows across awaits).</summary>
    public sealed class ToolContext
    {
        private static readonly AsyncLocal<ToolContext> CurrentSlot = new AsyncLocal<ToolContext>();

        public static ToolContext Current
        {
            get { return CurrentSlot.Value ?? new ToolContext(); }
            set { CurrentSlot.Value = value; }
        }

        public string Channel = "ui";
        public bool Interactive = true;
        public string AgentName = "";
        public int Depth;
        public CancellationToken Cancel;
    }

    public sealed class AiTool
    {
        public string Name;
        public string Description;
        public string Group = "misc";
        public ToolRisk Risk = ToolRisk.Read;

        /// <summary>The tool returns text that came from outside (a web page, a file, window
        /// titles). The runtime labels such output as data so a hostile page cannot pass
        /// itself off as instructions.</summary>
        public bool Untrusted;

        public List<ToolParam> Params = new List<ToolParam>();
        public Func<Dictionary<string, object>, string> Handler;

        /// <summary>False for read-only tools; true when the master "control tools" switch must be on.</summary>
        public bool Control => Risk != ToolRisk.Read;

        /// <summary>The master "Allow Windows/Chrome control tools" switch only covers tools that act on
        /// the PC, the browser, the app UI or attached hardware. The agent's own bookkeeping (memory,
        /// schedule, sandbox files) is governed by the approval policy instead.</summary>
        public bool GatedByControlSwitch =>
            Risk != ToolRisk.Read && (Group == "windows" || Group == "chrome" || Group == "iot" || Group == "app");

        public Dictionary<string, object> ToSchema()
        {
            var props = new Dictionary<string, object>();
            var required = new List<object>();
            foreach (var p in Params)
            {
                var prop = new Dictionary<string, object> { { "type", p.Type }, { "description", p.Description ?? "" } };
                if (p.Enum != null) prop["enum"] = p.Enum.Cast<object>().ToList();
                props[p.Name] = prop;
                if (p.Required) required.Add(p.Name);
            }

            var schema = new Dictionary<string, object> { { "type", "object" }, { "properties", props } };
            if (required.Count > 0) schema["required"] = required;
            return schema;
        }

        /// <summary>One element of the OpenAI-style <c>tools</c> array (Ollama, LM Studio, vLLM, OpenRouter...).</summary>
        public Dictionary<string, object> ToOpenAiTool() =>
            MiniJson.Obj("type", "function", "function",
                MiniJson.Obj("name", Name, "description", Description, "parameters", ToSchema()));

        /// <summary>One element of an MCP <c>tools/list</c> result.</summary>
        public Dictionary<string, object> ToMcpTool() =>
            MiniJson.Obj("name", Name, "description", Description, "inputSchema", ToSchema());

        /// <summary>Compact one-line form for models that don't do native tool calling:
        /// <c>windows_open_app(target): Launches an application...</c></summary>
        public string Signature()
        {
            var args = string.Join(", ", Params.Select(p => p.Name + (p.Required ? "" : "?")));
            return Name + "(" + args + ")";
        }

        public override string ToString() => Signature() + " - " + Description;
    }

    /// <summary>Typed accessors for tool arguments. Models send "5" for 5 and 1 for true; be forgiving.</summary>
    public static class ToolArgs
    {
        public static string Str(Dictionary<string, object> args, string key, string fallback = null)
        {
            object v = MiniJson.Get(args, key);
            if (v == null) return fallback;
            if (v is string) return ((string)v).Trim();
            if (v is double) return ((double)v).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (v is bool) return ((bool)v) ? "true" : "false";
            return MiniJson.Serialize(v);
        }

        public static int Int(Dictionary<string, object> args, string key, int fallback = 0) =>
            args != null && args.ContainsKey(key) ? MiniJson.AsInt(args[key], fallback) : fallback;

        public static double Dbl(Dictionary<string, object> args, string key, double fallback = 0) =>
            args != null && args.ContainsKey(key) ? MiniJson.AsDouble(args[key], fallback) : fallback;

        public static bool Bool(Dictionary<string, object> args, string key, bool fallback = false) =>
            args != null && args.ContainsKey(key) ? MiniJson.AsBool(args[key], fallback) : fallback;

        public static string Require(Dictionary<string, object> args, string key)
        {
            string v = Str(args, key);
            if (string.IsNullOrWhiteSpace(v)) throw new ArgumentException("'" + key + "' is required");
            return v;
        }
    }

    /// <summary>
    /// The single list of everything the suite can *do*. The agent runtime, the MCP server and
    /// the voice assistant all read it, so they can never drift apart. Platform-specific tools
    /// (Windows, Chrome, SQLite, TV...) register themselves from <c>AiToolRegistry</c>; the
    /// platform-independent ones (memory, scheduling, calculator, Kinect-through-host...) from
    /// <c>AgentCoreTools</c>.
    /// </summary>
    public static class ToolHub
    {
        private static readonly object Gate = new object();
        private static readonly List<AiTool> Tools = new List<AiTool>();
        private static bool _bootstrapped;

        /// <summary>Set by the application to register the platform tools lazily.</summary>
        public static Action Bootstrap;

        public static List<AiTool> All
        {
            get
            {
                EnsureBootstrapped();
                lock (Gate) return Tools.ToList();
            }
        }

        private static void EnsureBootstrapped()
        {
            Action boot;
            lock (Gate)
            {
                if (_bootstrapped) return;
                _bootstrapped = true;
                boot = Bootstrap;
            }
            Register(AgentCoreTools.Build());
            if (boot != null) boot();
        }

        public static void Register(IEnumerable<AiTool> tools)
        {
            lock (Gate)
            {
                foreach (var tool in tools)
                {
                    Tools.RemoveAll(t => string.Equals(t.Name, tool.Name, StringComparison.OrdinalIgnoreCase));
                    Tools.Add(tool);
                }
            }
        }

        public static void Register(params AiTool[] tools) => Register((IEnumerable<AiTool>)tools);

        public static void Reset()
        {
            lock (Gate) { Tools.Clear(); _bootstrapped = false; }
        }

        public static bool ControlToolsEnabled => AppConfig.GetBool(AppConfig.Keys.McpAllowControlTools, false);

        private static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder();
            foreach (char c in s)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        /// <summary>Finds a tool by name, forgiving the ways small models mangle names:
        /// <c>openApp</c>, <c>open-app</c>, <c>windows_open_app()</c>, or just <c>open_app</c>.</summary>
        public static AiTool Find(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var all = All;

            string trimmed = name.Trim().TrimEnd('(', ')', ' ');
            var exact = all.FirstOrDefault(t => string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            string norm = Normalize(trimmed);
            if (norm.Length == 0) return null;

            var normalized = all.FirstOrDefault(t => Normalize(t.Name) == norm);
            if (normalized != null) return normalized;

            var suffix = all.Where(t => Normalize(t.Name).EndsWith(norm, StringComparison.Ordinal)).ToList();
            if (suffix.Count == 1) return suffix[0];

            return null;
        }

        /// <summary>Compatibility entry point used by the MCP server and older callers.</summary>
        public static string Invoke(string name, Dictionary<string, object> args, bool allowControl)
        {
            AiTool tool = Find(name);
            if (tool == null) throw new InvalidOperationException("Unknown tool '" + name + "'.");
            if (tool.Control && !allowControl)
                throw new InvalidOperationException("'" + name + "' is a control tool and control tools are currently disabled (enable them on the Integrations page).");

            return tool.Handler(args ?? new Dictionary<string, object>()) ?? "ok";
        }

        /// <summary>Bullet list for models that get their tools described in the prompt.</summary>
        public static string DescribeForPrompt(IEnumerable<AiTool> tools)
        {
            var sb = new StringBuilder();
            foreach (var tool in tools)
                sb.Append("- ").Append(tool.Signature()).Append(": ").Append(tool.Description).Append('\n');
            return sb.ToString();
        }
    }
}
