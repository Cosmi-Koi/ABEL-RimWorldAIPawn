using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AIPawn
{
    /// <summary>Tiny JSON reader/writer so the mod needs no extra DLLs.</summary>
    public static class MiniJson
    {
        public static string Esc(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string Str(string s) => "\"" + Esc(s) + "\"";

        public static object Parse(string json)
        {
            int i = 0;
            var v = ParseValue(json, ref i);
            return v;
        }

        static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object ParseValue(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("end of json");
            char c = s[i];
            if (c == '{') return ParseObj(s, ref i);
            if (c == '[') return ParseArr(s, ref i);
            if (c == '"') return ParseStr(s, ref i);
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (s.Length - i >= 5 && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (s.Length - i >= 4 && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (st == i) throw new FormatException("bad json at " + i);
            double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out double d);
            return d;
        }

        static Dictionary<string, object> ParseObj(string s, ref int i)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            i++;
            Ws(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (i < s.Length)
            {
                Ws(s, ref i);
                string k = ParseStr(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("expected :");
                i++;
                d[k] = ParseValue(s, ref i);
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                throw new FormatException("expected , or }");
            }
            throw new FormatException("unterminated object");
        }

        static List<object> ParseArr(string s, ref int i)
        {
            var l = new List<object>();
            i++;
            Ws(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return l; }
            while (i < s.Length)
            {
                l.Add(ParseValue(s, ref i));
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return l; }
                throw new FormatException("expected , or ]");
            }
            throw new FormatException("unterminated array");
        }

        static string ParseStr(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("expected string");
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                            { sb.Append((char)cp); i += 4; }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            throw new FormatException("unterminated string");
        }

        public static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.TryGetValue(key, out var v) || v == null) return "";
            return v is string s ? s : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        /// <summary>Find the first {...} block in model text and parse it. Strips &lt;think&gt; blocks and code fences.</summary>
        public static Dictionary<string, object> ExtractObject(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            int thinkEnd = text.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (thinkEnd >= 0) text = text.Substring(thinkEnd + 8);

            // small models sometimes split the answer into pieces: {"think":".."}{"action":".."} or {..},{..}
            // -> parse every complete top-level piece and merge them (first non-empty value wins)
            var pieces = TopLevelObjects(text);
            var all = new Dictionary<string, object>();
            foreach (var piece in pieces)
            {
                Dictionary<string, object> d = null;
                try { d = Parse(piece) as Dictionary<string, object>; } catch { }
                if (d == null) continue;
                foreach (var kv in d)
                    if (!all.TryGetValue(kv.Key, out var old) || old == null || (old is string os && os.Length == 0)) all[kv.Key] = kv.Value;
            }
            if (all.Count == 0)
            {
                // old way: first '{' to last '}'
                int a = text.IndexOf('{');
                int b = text.LastIndexOf('}');
                if (a >= 0 && b > a)
                {
                    try { if (Parse(text.Substring(a, b - a + 1)) is Dictionary<string, object> d) all = d; } catch { }
                }
            }
            // last resort (answer cut off before the closing brace): pull the fields straight out of the text
            foreach (var key in new[] { "action", "target", "think", "say" })
            {
                if (all.ContainsKey(key)) continue;
                var m = System.Text.RegularExpressions.Regex.Match(text, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                if (m.Success) all[key] = m.Groups[1].Value.Replace("\\\"", "\"");
            }
            return all.Count > 0 ? all : null;
        }

        static List<string> TopLevelObjects(string text)
        {
            var list = new List<string>();
            int depth = 0, start = -1;
            bool inStr = false, esc = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inStr)
                {
                    if (esc) esc = false;
                    else if (c == '\\') esc = true;
                    else if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') { if (depth > 0) inStr = true; continue; }
                if (c == '{') { if (depth == 0) start = i; depth++; }
                else if (c == '}' && depth > 0)
                {
                    depth--;
                    if (depth == 0 && start >= 0) { list.Add(text.Substring(start, i - start + 1)); start = -1; }
                }
            }
            return list;
        }
    }
}
