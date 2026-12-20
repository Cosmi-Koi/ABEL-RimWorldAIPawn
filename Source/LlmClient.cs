using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace AIPawn
{
    public class LlmResult
    {
        public bool ok;
        public string text;   // model reply content
        public string error;  // human-readable error
        public string kind;   // "decide", "diary", "test"
        public double seconds;
    }

    /// <summary>
    /// Sends one chat request on a background thread so the game never freezes.
    /// Supports LM Studio / any OpenAI-compatible server, and Ollama's native API.
    /// </summary>
    public static class LlmClient
    {
        static readonly object locker = new object();
        static LlmResult finished;
        static volatile bool busy;

        public static bool Busy => busy;

        /// <summary>Main thread: take a finished result, or null.</summary>
        public static LlmResult TakeResult()
        {
            lock (locker)
            {
                var r = finished;
                finished = null;
                return r;
            }
        }

        public static bool Send(string kind, string system, string user, int maxTokens)
        {
            if (busy) return false;
            var s = AIPawnMod.Settings;
            // copy settings now: the worker thread must not read game objects
            string baseUrl = (s.endpoint ?? "").Trim();
            bool ollama = s.apiMode == ApiMode.OllamaNative;
            string model = (s.model ?? "").Trim();
            float temp = s.temperature;
            int ctx = s.contextSize;
            int timeoutMs = Math.Max(10, s.timeoutSeconds) * 1000;
            bool noThink = s.disableThinking;
            busy = true;
            var t = new Thread(() =>
            {
                var res = new LlmResult { kind = kind };
                var started = DateTime.UtcNow;
                try
                {
                    res.text = ollama
                        ? CallOllama(baseUrl, model, system, user, temp, ctx, maxTokens, timeoutMs, noThink)
                        : CallOpenAI(baseUrl, model, system, user, temp, maxTokens, timeoutMs, noThink);
                    res.ok = !string.IsNullOrEmpty(res.text);
                    if (!res.ok) res.error = "empty reply";
                }
                catch (Exception e)
                {
                    res.ok = false;
                    res.error = Describe(e);
                }
                res.seconds = (DateTime.UtcNow - started).TotalSeconds;
                if (kind == "test") PawnBrain.ApplyTest(res);
                else lock (locker) { finished = res; }
                busy = false;
            });
            t.IsBackground = true;
            t.Name = "AIPawn LLM";
            t.Start();
            return true;
        }

        static string Describe(Exception e)
        {
            if (e is WebException we)
            {
                if (we.Status == WebExceptionStatus.Timeout) return "timeout (model too slow?)";
                if (we.Status == WebExceptionStatus.ConnectFailure) return "cannot connect (is the server running?)";
                if (we.Response is HttpWebResponse hr)
                {
                    string body = "";
                    try { using (var sr = new StreamReader(hr.GetResponseStream(), Encoding.UTF8)) body = sr.ReadToEnd(); } catch { }
                    if (body.Length > 300) body = body.Substring(0, 300);
                    return "HTTP " + (int)hr.StatusCode + " " + body;
                }
                if ((we.Message ?? "").IndexOf("refused", StringComparison.OrdinalIgnoreCase) >= 0) return "cannot connect (is the server running?)";
                return we.Status + ": " + we.Message;
            }
            return e.GetType().Name + ": " + e.Message;
        }

        static string Root(string url)
        {
            url = url.TrimEnd('/');
            if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) url = url.Substring(0, url.Length - "/chat/completions".Length);
            if (url.EndsWith("/api/chat", StringComparison.OrdinalIgnoreCase)) url = url.Substring(0, url.Length - "/api/chat".Length);
            return url.TrimEnd('/');
        }

        static string Messages(string system, string user)
        {
            return "[{\"role\":\"system\",\"content\":" + MiniJson.Str(system) + "},{\"role\":\"user\",\"content\":" + MiniJson.Str(user) + "}]";
        }

        static string CallOpenAI(string baseUrl, string model, string system, string user, float temp, int maxTokens, int timeoutMs, bool noThink)
        {
            string root = Root(baseUrl);
            if (!root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root += "/v1";
            string url = root + "/chat/completions";
            if (noThink) user += "\n/no_think";
            string body = "{\"model\":" + MiniJson.Str(model) +
                          ",\"messages\":" + Messages(system, user) +
                          ",\"temperature\":" + temp.ToString("0.##", CultureInfo.InvariantCulture) +
                          ",\"max_tokens\":" + maxTokens +
                          (noThink ? ",\"chat_template_kwargs\":{\"enable_thinking\":false}" : "") +
                          ",\"stream\":false}";
            string resp = Post(url, body, timeoutMs);
            var d = MiniJson.Parse(resp) as Dictionary<string, object>;
            if (d != null && d.TryGetValue("choices", out var ch) && ch is List<object> list && list.Count > 0
                && list[0] is Dictionary<string, object> c0 && c0.TryGetValue("message", out var m) && m is Dictionary<string, object> msg)
            {
                string content = MiniJson.GetString(msg, "content");
                // cut off while thinking: content may be empty or just the start of a code block ("```json"),
                // so hand over the thinking too and let the caller rescue the decision from it
                if (content == null || content.IndexOf('}') < 0)
                {
                    string reasoning = MiniJson.GetString(msg, "reasoning_content");
                    if (!string.IsNullOrWhiteSpace(reasoning)) content = (content ?? "") + "\n" + reasoning;
                }
                return content;
            }
            throw new Exception("unexpected reply: " + Short(resp));
        }

        static string CallOllama(string baseUrl, string model, string system, string user, float temp, int ctx, int maxTokens, int timeoutMs, bool noThink)
        {
            string root = Root(baseUrl);
            if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root = root.Substring(0, root.Length - 3);
            string url = root + "/api/chat";
            string Build(bool withThink) =>
                "{\"model\":" + MiniJson.Str(model) +
                ",\"messages\":" + Messages(system, user) +
                ",\"stream\":false,\"format\":\"json\",\"keep_alive\":\"30m\"" +
                (withThink ? ",\"think\":false" : "") +
                ",\"options\":{\"num_ctx\":" + ctx + ",\"temperature\":" + temp.ToString("0.##", CultureInfo.InvariantCulture) + ",\"num_predict\":" + maxTokens + "}}";
            string resp;
            try { resp = Post(url, Build(noThink), timeoutMs); }
            catch (WebException we) when (noThink && we.Response is HttpWebResponse hr && (int)hr.StatusCode == 400)
            {
                // older models / servers that reject the "think" flag
                resp = Post(url, Build(false), timeoutMs);
            }
            var d = MiniJson.Parse(resp) as Dictionary<string, object>;
            if (d != null && d.TryGetValue("message", out var m) && m is Dictionary<string, object> msg)
                return MiniJson.GetString(msg, "content");
            throw new Exception("unexpected reply: " + Short(resp));
        }

        static string Short(string s) => s == null ? "" : (s.Length > 200 ? s.Substring(0, 200) : s);

        static string Post(string url, string json, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Accept = "application/json";
            req.Proxy = null; // local server: skip system proxy lookups
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.KeepAlive = false;
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            req.ContentLength = bytes.Length;
            using (var rs = req.GetRequestStream()) rs.Write(bytes, 0, bytes.Length);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }
    }
}

namespace AIPawn
{
    /// <summary>Lists models available on the server (for the settings "find model" button).</summary>
    public static class ModelLister
    {
        static readonly object locker = new object();
        public static volatile bool busy;
        public static System.Collections.Generic.List<string> models;
        public static string status = "";

        public static void Start()
        {
            if (busy) return;
            var s = AIPawnMod.Settings;
            string baseUrl = (s.endpoint ?? "").Trim().TrimEnd('/');
            bool ollama = s.apiMode == ApiMode.OllamaNative;
            busy = true;
            status = "...";
            var t = new System.Threading.Thread(() =>
            {
                var found = new System.Collections.Generic.List<string>();
                string st;
                try
                {
                    string url;
                    if (ollama)
                    {
                        if (baseUrl.EndsWith("/v1")) baseUrl = baseUrl.Substring(0, baseUrl.Length - 3);
                        url = baseUrl + "/api/tags";
                    }
                    else url = (baseUrl.EndsWith("/v1") ? baseUrl : baseUrl + "/v1") + "/models";
                    var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                    req.Proxy = null; req.Timeout = 8000; req.ReadWriteTimeout = 8000;
                    string body;
                    using (var resp = req.GetResponse())
                    using (var sr = new System.IO.StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8)) body = sr.ReadToEnd();
                    var d = MiniJson.Parse(body) as System.Collections.Generic.Dictionary<string, object>;
                    string listKey = ollama ? "models" : "data";
                    string nameKey = ollama ? "name" : "id";
                    if (d != null && d.TryGetValue(listKey, out var l) && l is System.Collections.Generic.List<object> arr)
                        foreach (var o in arr)
                            if (o is System.Collections.Generic.Dictionary<string, object> m)
                            {
                                string n = MiniJson.GetString(m, nameKey);
                                if (n.Length > 0 && n.IndexOf("embed", System.StringComparison.OrdinalIgnoreCase) < 0) found.Add(n);
                            }
                    st = found.Count > 0 ? "OK: " + found.Count : "server answered, but no models";
                }
                catch (System.Exception e) { st = "cannot connect: " + e.Message; }
                lock (locker) { models = found; status = st; }
                busy = false;
            });
            t.IsBackground = true;
            t.Start();
        }
    }
}
