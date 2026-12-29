using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace KinectSuite.Core.Networking
{
    /// <summary>Wraps a string that is already valid JSON so <see cref="MiniJson.Serialize"/>
    /// embeds it verbatim instead of quoting it.</summary>
    public sealed class JsonRaw
    {
        public readonly string Json;
        public JsonRaw(string json) { Json = string.IsNullOrWhiteSpace(json) ? "null" : json; }
        public override string ToString() => Json;
    }

    /// <summary>
    /// A small JSON reader/writer, in keeping with the suite's "no JSON library" approach
    /// (see ARCHITECTURE.md).
    ///
    /// Parsing is deliberately <b>lenient</b>, because the main producer of JSON this class has
    /// to read is a small language model, and small models are sloppy: single-quoted strings,
    /// unquoted keys, trailing commas, Python-style <c>True/False/None</c>, markdown fences and
    /// prose around the object are all accepted. Use <see cref="ExtractJson"/> to pull the first
    /// balanced object/array out of free text before parsing.
    ///
    /// Parses into plain BCL types: <see cref="Dictionary{TKey, TValue}"/> for objects,
    /// <see cref="List{T}"/> for arrays, <see cref="string"/>, <see cref="double"/>,
    /// <see cref="bool"/>, or null for scalars. <see cref="Serialize"/> writes the same types
    /// back (plus ints, longs, floats, arrays and <see cref="JsonRaw"/>), with correct escaping.
    /// </summary>
    public static class MiniJson
    {
        // ------------------------------------------------------------------ parsing

        public static object Parse(string json)
        {
            if (json == null) return null;
            int i = 0;
            return ParseValue(json, ref i);
        }

        /// <summary>Parse that reports failure instead of returning a silent empty value.</summary>
        public static bool TryParse(string json, out object value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(json)) return false;
            try
            {
                int i = 0;
                value = ParseValue(json, ref i);
                return value != null;
            }
            catch { return false; }
        }

        /// <summary>Finds the first balanced <c>{...}</c> (or <c>[...]</c>) in free text,
        /// respecting strings and escapes, and returns it - or null. Handles models that wrap
        /// their JSON in a code fence or add chatter before/after it.</summary>
        public static string ExtractJson(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            int start = -1;
            for (int k = 0; k < text.Length; k++)
                if (text[k] == '{' || text[k] == '[') { start = k; break; }
            if (start < 0) return null;

            int depth = 0;
            bool inString = false;
            char quote = '"';
            for (int k = start; k < text.Length; k++)
            {
                char c = text[k];
                if (inString)
                {
                    if (c == '\\') { k++; continue; }
                    if (c == quote) inString = false;
                    continue;
                }
                if (c == '"' || c == '\'') { inString = true; quote = c; continue; }
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']')
                {
                    depth--;
                    if (depth == 0) return text.Substring(start, k - start + 1);
                }
            }

            // Unterminated (the model ran out of tokens): hand back what there is and let the
            // lenient parser close it implicitly.
            return text.Substring(start);
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) return null;

            switch (s[i])
            {
                case '{': return ParseObject(s, ref i);
                case '[': return ParseArray(s, ref i);
                case '"': return ParseString(s, ref i, '"');
                case '\'': return ParseString(s, ref i, '\'');
                case 't': case 'T': i = Math.Min(s.Length, i + 4); return true;    // true / True
                case 'f': case 'F': i = Math.Min(s.Length, i + 5); return false;   // false / False
                case 'n': case 'N': i = Math.Min(s.Length, i + 4); return null;     // null / None
                default: return ParseNumber(s, ref i);
            }
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var result = new Dictionary<string, object>();
            i++; // {
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return result; }

            while (i < s.Length)
            {
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; break; }     // trailing comma

                string key = ParseKey(s, ref i);
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                object value = ParseValue(s, ref i);
                if (key != null) result[key] = value;

                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; }
                break;
            }
            return result;
        }

        private static string ParseKey(string s, ref int i)
        {
            if (i >= s.Length) return null;
            if (s[i] == '"') return ParseString(s, ref i, '"');
            if (s[i] == '\'') return ParseString(s, ref i, '\'');

            int start = i;                                              // unquoted key: {tool: "x"}
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '-')) i++;
            if (i == start) { i++; return null; }                       // garbage: skip a char so we always advance
            return s.Substring(start, i - start);
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var result = new List<object>();
            i++; // [
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return result; }

            while (i < s.Length)
            {
                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; break; }        // trailing comma

                int before = i;
                object value = ParseValue(s, ref i);
                if (i == before) { i++; }                               // never loop on garbage
                else result.Add(value);

                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; }
                break;
            }
            return result;
        }

        private static string ParseString(string s, ref int i, char quote)
        {
            i++; // opening quote
            var sb = new StringBuilder();
            while (i < s.Length && s[i] != quote)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    i++;
                    switch (s[i])
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case '"': sb.Append('"'); break;
                        case '\'': sb.Append('\''); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'u':
                            int code;
                            if (i + 4 < s.Length && int.TryParse(s.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(s[i]); break;
                    }
                }
                else
                {
                    sb.Append(s[i]);
                }
                i++;
            }
            i++; // closing quote
            if (i > s.Length) i = s.Length;
            return sb.ToString();
        }

        private static double ParseNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.' || s[i] == 'e' || s[i] == 'E')) i++;
            double result;
            double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
            return result;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        // ------------------------------------------------------------------ typed getters

        public static Dictionary<string, object> AsObject(object v) => v as Dictionary<string, object>;
        public static List<object> AsList(object v) => v as List<object>;
        public static string AsString(object v) => v as string;

        private static bool IsNumber(object v) =>
            v is double || v is int || v is long || v is float || v is decimal || v is short || v is byte || v is uint || v is ulong || v is ushort;

        /// <summary>Models routinely send numbers as strings ("5") and ints as 5.0 - accept both, and
        /// any boxed .NET number too (values built in code are ints, parsed ones are doubles).</summary>
        public static int AsInt(object v, int fallback = 0)
        {
            if (v == null) return fallback;
            if (IsNumber(v)) return (int)Convert.ToDouble(v, CultureInfo.InvariantCulture);
            double parsed;
            if (v is string s && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return (int)parsed;
            return fallback;
        }

        public static double AsDouble(object v, double fallback = 0)
        {
            if (v == null) return fallback;
            if (IsNumber(v)) return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            double parsed;
            if (v is string s && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return parsed;
            return fallback;
        }

        public static bool AsBool(object v, bool fallback = false)
        {
            if (v is bool b) return b;
            if (v is string s)
            {
                s = s.Trim().ToLowerInvariant();
                if (s == "true" || s == "yes" || s == "1" || s == "on") return true;
                if (s == "false" || s == "no" || s == "0" || s == "off") return false;
            }
            if (IsNumber(v)) return Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0;
            return fallback;
        }

        public static object Get(Dictionary<string, object> obj, string key) =>
            obj != null && obj.TryGetValue(key, out var v) ? v : null;

        /// <summary>First non-null value among several candidate keys (models disagree on
        /// whether it's "args", "arguments" or "parameters").</summary>
        public static object GetAny(Dictionary<string, object> obj, params string[] keys)
        {
            if (obj == null) return null;
            foreach (var key in keys)
            {
                object v;
                if (obj.TryGetValue(key, out v) && v != null) return v;
            }
            return null;
        }

        // ------------------------------------------------------------------ writing

        public static string Serialize(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v)
        {
            if (v == null) { sb.Append("null"); return; }

            var raw = v as JsonRaw;
            if (raw != null) { sb.Append(raw.Json); return; }

            var str = v as string;
            if (str != null) { WriteString(sb, str); return; }

            if (v is bool) { sb.Append(((bool)v) ? "true" : "false"); return; }
            if (v is int || v is long || v is short || v is byte || v is uint || v is ulong || v is ushort)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return;
            }
            if (v is double || v is float || v is decimal)
            {
                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("null");
                else sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (v is DateTime) { WriteString(sb, ((DateTime)v).ToString("o", CultureInfo.InvariantCulture)); return; }
            if (v is Enum) { WriteString(sb, v.ToString()); return; }

            var dict = v as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    Write(sb, entry.Value);
                }
                sb.Append('}');
                return;
            }

            var list = v as IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Write(sb, item);
                }
                sb.Append(']');
                return;
            }

            WriteString(sb, v.ToString());
        }

        /// <summary>Escapes a string for embedding in JSON (without the surrounding quotes).</summary>
        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            AppendEscaped(sb, s);
            return sb.ToString();
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            AppendEscaped(sb, s);
            sb.Append('"');
        }

        private static void AppendEscaped(StringBuilder sb, string s)
        {
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
        }

        /// <summary>Convenience for building an object inline:
        /// <c>MiniJson.Obj("a", 1, "b", "x")</c>.</summary>
        public static Dictionary<string, object> Obj(params object[] keyValues)
        {
            var d = new Dictionary<string, object>();
            for (int k = 0; k + 1 < keyValues.Length; k += 2)
                d[Convert.ToString(keyValues[k], CultureInfo.InvariantCulture)] = keyValues[k + 1];
            return d;
        }
    }
}
