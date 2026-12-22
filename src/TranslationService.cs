// ==================== Translation service ====================
//
// Auto-translates non-PT chat messages to PT-BR.
// Providers: Google GTX (free, unofficial) + MyMemory (free tier).
// Background queue, 300ms rate limit, per-provider cooldown (3 strikes → 10 min).
// Results cached in SQLite translations table.
// Glossary: pre/post replacement maps loaded from assets/glossary.json.
//
// C# 4.0 / csc.exe compatible:
//   - No async/await
//   - No string interpolation
//   - No null-conditional
//   - HttpWebRequest for HTTP

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Collections.Concurrent;

namespace WSEngine
{
    interface ITranslator
    {
        string Name { get; }
        string Translate(string text, string srcLang, string dstLang);
    }

    // Thrown by translators specifically for HTTP 429/503 so ProcessOne can apply
    // an immediate rate-limit cooldown without burning through the 3-strike counter.
    class TranslatorRateLimitException : Exception
    {
        public int HttpStatus { get; private set; }
        public TranslatorRateLimitException(int status) : base("HTTP " + status) { HttpStatus = status; }
    }

    // ===== Google GTX (unofficial) =====
    class GoogleGtxTranslator : ITranslator
    {
        static volatile bool _tlsSet;

        public string Name { get { return "google"; } }

        static void EnsureTls()
        {
            if (!_tlsSet)
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                _tlsSet = true;
            }
        }

        // clients5.google.com uses a separate quota from translate.googleapis.com/gtx
        // and is significantly less rate-limited for low-volume use.
        static string BuildUrl(string text, string srcLang, string dstLang)
        {
            string slCode = srcLang == "zh" ? "zh-CN" : (string.IsNullOrEmpty(srcLang) ? "auto" : srcLang);
            return string.Format(
                "https://clients5.google.com/translate_a/t?client=dict-chrome-ex&q={0}&sl={1}&tl={2}&dt=t",
                Uri.EscapeDataString(text), slCode, dstLang);
        }

        static string ParseResponse(string json)
        {
            var ser = new JavaScriptSerializer();
            var root = ser.Deserialize<object>(json);

            // Format A: {"sentences":[{"trans":"...","orig":"..."},...],"src":"..."}
            var rootDict = root as Dictionary<string, object>;
            if (rootDict != null)
            {
                object sentObj;
                if (rootDict.TryGetValue("sentences", out sentObj))
                {
                    var sentences = sentObj as System.Collections.IList;
                    if (sentences != null)
                    {
                        var sb = new StringBuilder();
                        foreach (var sent in sentences)
                        {
                            var sentDict = sent as Dictionary<string, object>;
                            if (sentDict == null) continue;
                            object transObj;
                            if (sentDict.TryGetValue("trans", out transObj))
                            {
                                string s = transObj as string;
                                if (s != null) sb.Append(s);
                            }
                        }
                        string r = sb.ToString().Trim('\0').Trim();
                        return string.IsNullOrEmpty(r) ? null : r;
                    }
                }
            }

            // JavaScriptSerializer may return Object[] or ArrayList for JSON arrays;
            // IList covers both.
            var rootList = root as System.Collections.IList;
            if (rootList == null || rootList.Count == 0) return null;

            // Format D: clients5 with explicit src lang — plain string array ["translation"]
            if (rootList[0] is string)
            {
                var sb = new StringBuilder();
                foreach (var item in rootList)
                {
                    string s = item as string;
                    if (s != null) sb.Append(s);
                }
                string r = sb.ToString().Trim('\0').Trim();
                return string.IsNullOrEmpty(r) ? null : r;
            }

            var first = rootList[0] as System.Collections.IList;
            if (first == null || first.Count == 0) return null;

            if (first[0] is string)
            {
                // Format B: clients5 flat — [["translation","src_lang"], ...]
                var sb = new StringBuilder();
                foreach (var item in rootList)
                {
                    var arr = item as System.Collections.IList;
                    if (arr != null && arr.Count > 0)
                    {
                        string s = arr[0] as string;
                        if (s != null) sb.Append(s);
                    }
                }
                string r = sb.ToString().Trim('\0').Trim();
                return string.IsNullOrEmpty(r) ? null : r;
            }
            else
            {
                // Format C: gtx — [[["trans","orig",null,null,10],...],null,"src"]
                var sb = new StringBuilder();
                foreach (var seg in first)
                {
                    var arr = seg as System.Collections.IList;
                    if (arr != null && arr.Count > 0)
                    {
                        string s = arr[0] as string;
                        if (s != null) sb.Append(s);
                    }
                }
                string r = sb.ToString();
                return string.IsNullOrEmpty(r) ? null : r;
            }
        }

        static void CheckRateLimit(HttpWebResponse resp)
        {
            int code = (int)resp.StatusCode;
            if (code == 429 || code == 503) throw new TranslatorRateLimitException(code);
        }

        public string Translate(string text, string srcLang, string dstLang)
        {
            EnsureTls();
            string url = BuildUrl(text, srcLang, dstLang);
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
                req.Timeout = 8000;
                req.Accept = "application/json, text/plain, */*";
                req.Headers.Add("Accept-Language", "pt-BR,pt;q=0.9,en;q=0.8");

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    CheckRateLimit(resp);
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        return ParseResponse(sr.ReadToEnd());
                }
            }
            catch (TranslatorRateLimitException) { throw; }  // propagate to ProcessOne
            catch (WebException wex)
            {
                var wresp = wex.Response as HttpWebResponse;
                if (wresp != null) CheckRateLimit(wresp);
                return null;
            }
            catch { return null; }
        }

        // Diagnostic version — returns translated text or null, fills out* fields with details.
        public static string DiagTranslate(string text,
            out string outUrl, out int outStatus, out string outHeaders,
            out string outBody, out string outException, out string outParsed)
        {
            outUrl = ""; outStatus = 0; outHeaders = ""; outBody = ""; outException = ""; outParsed = "";
            EnsureTls();
            outUrl = BuildUrl(text, "auto", "pt-BR");
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(outUrl);
                req.Method = "GET";
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
                req.Timeout = 8000;
                req.Accept = "application/json, text/plain, */*";
                req.Headers.Add("Accept-Language", "pt-BR,pt;q=0.9,en;q=0.8");

                HttpWebResponse resp = null;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException wex)
                {
                    outException = wex.GetType().Name + ": " + wex.Message;
                    if (wex.InnerException != null) outException += "\n  Inner: " + wex.InnerException.Message;
                    if (wex.Response != null)
                    {
                        var errResp = (HttpWebResponse)wex.Response;
                        outStatus = (int)errResp.StatusCode;
                        var hb = new StringBuilder();
                        foreach (string h in errResp.Headers.AllKeys)
                            hb.AppendLine("  " + h + ": " + errResp.Headers[h]);
                        outHeaders = hb.ToString();
                        try
                        {
                            using (var sr2 = new StreamReader(errResp.GetResponseStream(), Encoding.UTF8))
                                outBody = sr2.ReadToEnd();
                        }
                        catch { }
                    }
                    return null;
                }

                using (resp)
                {
                    outStatus = (int)resp.StatusCode;
                    var hb2 = new StringBuilder();
                    foreach (string h in resp.Headers.AllKeys)
                        hb2.AppendLine("  " + h + ": " + resp.Headers[h]);
                    outHeaders = hb2.ToString();

                    string json;
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        json = sr.ReadToEnd();
                    outBody = json.Length > 500 ? json.Substring(0, 500) + "..." : json;

                    if (outStatus == 429 || outStatus == 503)
                    {
                        outParsed = "rate-limited — HTTP " + outStatus;
                        return null;
                    }

                    string parsed = null;
                    try { parsed = ParseResponse(json); }
                    catch (Exception px) { outParsed = "parse exception: " + px.Message; return null; }

                    if (parsed == null) outParsed = "parse returned null — verify JSON structure above";
                    else outParsed = "OK: " + parsed;
                    return parsed;
                }
            }
            catch (Exception ex)
            {
                outException = ex.GetType().Name + ": " + ex.Message;
                if (ex.InnerException != null) outException += "\n  Inner: " + ex.InnerException.Message;
                return null;
            }
        }

        // Diagnostic for outgoing direction (explicit src/dst lang)
        public static string DiagTranslateDir(string text, string srcLang, string dstLang,
            out string outUrl, out int outStatus, out string outBody,
            out string outException, out string outParsed)
        {
            outUrl = ""; outStatus = 0; outBody = ""; outException = ""; outParsed = "";
            EnsureTls();
            outUrl = BuildUrl(text, srcLang, dstLang);
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(outUrl);
                req.Method = "GET";
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
                req.Timeout = 8000;
                req.Accept = "application/json, text/plain, */*";
                req.Headers.Add("Accept-Language", "pt-BR,pt;q=0.9,en;q=0.8");
                HttpWebResponse resp = null;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException wex)
                {
                    outException = wex.GetType().Name + ": " + wex.Message;
                    var errR = wex.Response as HttpWebResponse;
                    if (errR != null)
                    {
                        outStatus = (int)errR.StatusCode;
                        try { using (var sr2 = new StreamReader(errR.GetResponseStream(), Encoding.UTF8)) outBody = sr2.ReadToEnd(); } catch { }
                    }
                    return null;
                }
                using (resp)
                {
                    outStatus = (int)resp.StatusCode;
                    string json;
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
                    outBody = json.Length > 500 ? json.Substring(0, 500) + "..." : json;
                    if (outStatus == 429 || outStatus == 503) { outParsed = "rate-limited — HTTP " + outStatus; return null; }
                    string parsed = null;
                    try { parsed = ParseResponse(json); } catch (Exception px) { outParsed = "parse exception: " + px.Message; return null; }
                    if (parsed == null) outParsed = "parse returned null";
                    else outParsed = "OK: " + parsed;
                    return parsed;
                }
            }
            catch (Exception ex)
            {
                outException = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }
    }

    // ===== MyMemory (free tier) =====
    class MyMemoryTranslator : ITranslator
    {
        readonly string _email;
        static volatile bool _tlsSet;

        public MyMemoryTranslator(string email)
        {
            _email = email;
        }

        public string Name { get { return "mymemory"; } }

        public string Translate(string text, string srcLang, string dstLang)
        {
            if (!_tlsSet)
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                _tlsSet = true;
            }
            try
            {
                string srcCode = srcLang == "zh" ? "zh-CN" : (string.IsNullOrEmpty(srcLang) ? "zh-CN" : srcLang);
                // Truncate to 480 chars before encoding
                string truncated = text.Length > 480 ? text.Substring(0, 480) : text;
                string url = string.Format(
                    "https://api.mymemory.translated.net/get?q={0}&langpair={1}|{2}",
                    Uri.EscapeDataString(truncated), srcCode, dstLang);
                if (!string.IsNullOrEmpty(_email))
                    url += "&de=" + Uri.EscapeDataString(_email);

                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 5000;

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        var ser = new JavaScriptSerializer();
                        var root = ser.Deserialize<object>(json) as Dictionary<string, object>;
                        if (root == null) return null;

                        object statusObj;
                        if (root.TryGetValue("responseStatus", out statusObj))
                        {
                            int status = 0;
                            try { status = Convert.ToInt32(statusObj); } catch { }
                            if (status != 200) return null;
                        }

                        object rdObj;
                        if (!root.TryGetValue("responseData", out rdObj)) return null;
                        var rd = rdObj as Dictionary<string, object>;
                        if (rd == null) return null;

                        object trObj;
                        if (!rd.TryGetValue("translatedText", out trObj)) return null;
                        string translated = trObj as string;
                        if (string.IsNullOrEmpty(translated)) return null;
                        if (translated.StartsWith("MYMEMORY WARNING")) return null;
                        return translated;
                    }
                }
            }
            catch { return null; }
        }
    }

    // ===== Glossary =====
    class Glossary
    {
        Dictionary<string, string> _pre;
        Dictionary<string, string> _post;

        Glossary(Dictionary<string, string> pre, Dictionary<string, string> post)
        {
            _pre = pre;
            _post = post;
        }

        public static readonly Glossary Empty = new Glossary(
            new Dictionary<string, string>(),
            new Dictionary<string, string>());

        public static Glossary Load(string path)
        {
            if (!File.Exists(path)) return Empty;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var root = ser.Deserialize<object>(json) as Dictionary<string, object>;
                if (root == null) return Empty;

                var pre = new Dictionary<string, string>(StringComparer.Ordinal);
                var post = new Dictionary<string, string>(StringComparer.Ordinal);

                object preObj;
                if (root.TryGetValue("pre", out preObj))
                {
                    var d = preObj as Dictionary<string, object>;
                    if (d != null)
                        foreach (var kv in d)
                        {
                            string v = kv.Value as string;
                            if (v != null) pre[kv.Key] = v;
                        }
                }
                object postObj;
                if (root.TryGetValue("post", out postObj))
                {
                    var d = postObj as Dictionary<string, object>;
                    if (d != null)
                        foreach (var kv in d)
                        {
                            string v = kv.Value as string;
                            if (v != null) post[kv.Key] = v;
                        }
                }
                return new Glossary(pre, post);
            }
            catch { return Empty; }
        }

        public string ApplyPre(string text) { return ApplyMap(_pre, text); }
        public string ApplyPost(string text) { return ApplyMap(_post, text); }

        static string ApplyMap(Dictionary<string, string> map, string text)
        {
            if (map == null || map.Count == 0 || string.IsNullOrEmpty(text)) return text;
            // longest keys first to avoid partial replacements
            var keys = new List<string>(map.Keys);
            keys.Sort(delegate(string a, string b) { return b.Length.CompareTo(a.Length); });
            foreach (var k in keys)
            {
                string v;
                if (map.TryGetValue(k, out v))
                    text = text.Replace(k, v);
            }
            return text;
        }
    }

    // ===== TranslationService =====
    class TranslationService
    {
        readonly Control _invokeTarget;
        readonly Database _db;
        readonly ITranslator[] _providers;
        readonly Glossary _glossary;
        readonly Action<ChatMessage> _onTranslated;
        readonly Action<string> _log;
        readonly BlockingCollection<ChatMessage> _queue;
        readonly Thread _worker;

        // Rate limit: minimum 300ms between requests
        DateTime _lastRequest = DateTime.MinValue;

        // Per-provider cooldown: 3 strikes → 10 min
        readonly Dictionary<string, int> _strikeCount = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, DateTime> _cooldown = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        const int MaxStrikes = 3;
        static readonly TimeSpan CooldownDuration = TimeSpan.FromMinutes(10);
        static readonly TimeSpan MinRequestInterval = TimeSpan.FromMilliseconds(300);

        public TranslationService(
            Control invokeTarget,
            Database db,
            ITranslator[] providers,
            Glossary glossary,
            Action<ChatMessage> onTranslated,
            Action<string> log = null)
        {
            _invokeTarget = invokeTarget;
            _db = db;
            _providers = providers ?? new ITranslator[0];
            _glossary = glossary ?? Glossary.Empty;
            _onTranslated = onTranslated;
            _log = log;
            _queue = new BlockingCollection<ChatMessage>(200);

            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "TranslationWorker" };
            _worker.Start();
        }

        public void Enqueue(ChatMessage msg)
        {
            if (msg == null) return;
            if (msg.Lang == "pt") return;
            _queue.TryAdd(msg, 0);
        }

        public void Stop()
        {
            try { _queue.CompleteAdding(); } catch { }
        }

        public string GetStatusLine()
        {
            var sb = new StringBuilder();
            foreach (var p in _providers)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(p.Name);
                DateTime cd;
                if (_cooldown.TryGetValue(p.Name, out cd) && DateTime.UtcNow < cd)
                {
                    int remaining = (int)(cd - DateTime.UtcNow).TotalSeconds;
                    sb.Append(" [cooldown " + remaining + "s]");
                }
                else
                {
                    int strikes;
                    _strikeCount.TryGetValue(p.Name, out strikes);
                    sb.Append(" [strikes=" + strikes + "]");
                }
            }
            return sb.ToString();
        }

        void WorkerLoop()
        {
            try
            {
                foreach (var msg in _queue.GetConsumingEnumerable())
                {
                    try { ProcessOne(msg); } catch { }
                }
            }
            catch { }
        }

        void ProcessOne(ChatMessage msg)
        {
            // 1. Check DB cache
            if (_db != null && !msg.ForceRetranslate)
            {
                try
                {
                    string cached = _db.LookupTranslation(msg.Text, "pt-BR");
                    if (cached != null)
                    {
                        msg.Translation = cached;
                        msg.Provider = "cache";
                        msg.Status = "translated";
                        PushResult(msg);
                        return;
                    }
                }
                catch { }
            }

            // 2. Rate limit
            TimeSpan sinceLastReq = DateTime.UtcNow - _lastRequest;
            if (sinceLastReq < MinRequestInterval)
            {
                int sleepMs = (int)(MinRequestInterval - sinceLastReq).TotalMilliseconds;
                if (sleepMs > 0) Thread.Sleep(sleepMs);
            }

            // 3. Apply glossary pre-substitutions
            string prepText = _glossary.ApplyPre(msg.Text);

            // 4. Try providers
            string result = null;
            string usedProvider = null;
            foreach (var p in _providers)
            {
                if (IsOnCooldown(p.Name)) continue;
                string failReason = null;
                try
                {
                    string raw = p.Translate(prepText, msg.Lang, "pt-BR");
                    if (raw != null)
                    {
                        result = _glossary.ApplyPost(raw);
                        usedProvider = p.Name;
                        _strikeCount[p.Name] = 0;
                        break;
                    }
                    else
                    {
                        failReason = "returned null";
                        AddStrike(p.Name, failReason);
                    }
                }
                catch (TranslatorRateLimitException rl)
                {
                    // Rate limit: immediate 5-min cooldown, don't burn the strike counter
                    failReason = "HTTP " + rl.HttpStatus + " (rate limit)";
                    _cooldown[p.Name] = DateTime.UtcNow + TimeSpan.FromMinutes(5);
                    Log("[tr] " + p.Name + " rate-limited (" + failReason + ") — cooldown 5 min");
                }
                catch (WebException wex)
                {
                    var wr = wex.Response as HttpWebResponse;
                    failReason = wr != null
                        ? "HTTP " + (int)wr.StatusCode
                        : "WebException: " + wex.Status;
                    AddStrike(p.Name, failReason);
                }
                catch (Exception ex)
                {
                    failReason = ex.GetType().Name + ": " + ex.Message;
                    AddStrike(p.Name, failReason);
                }
                if (failReason != null && !(failReason.Contains("rate limit")))
                    Log("[tr] " + p.Name + " falhou: " + failReason);
            }

            _lastRequest = DateTime.UtcNow;

            if (result != null)
            {
                msg.Translation = result;
                msg.Provider = usedProvider;
                msg.Status = "translated";
                // 5. Cache to DB
                if (_db != null)
                {
                    try { _db.CacheTranslation(msg.Text, msg.Lang, "pt-BR", result, usedProvider); } catch { }
                }
            }
            else
            {
                msg.Status = "error";
            }

            PushResult(msg);
        }

        bool IsOnCooldown(string providerName)
        {
            DateTime cd;
            if (!_cooldown.TryGetValue(providerName, out cd)) return false;
            if (DateTime.UtcNow >= cd)
            {
                _cooldown.Remove(providerName);
                _strikeCount[providerName] = 0;
                Log("[tr] " + providerName + " saiu do cooldown");
                return false;
            }
            return true;
        }

        void AddStrike(string providerName, string reason)
        {
            int strikes;
            _strikeCount.TryGetValue(providerName, out strikes);
            strikes++;
            _strikeCount[providerName] = strikes;
            if (strikes >= MaxStrikes)
            {
                _cooldown[providerName] = DateTime.UtcNow + CooldownDuration;
                _strikeCount[providerName] = 0;
                Log("[tr] " + providerName + " entrou em cooldown (10 min) após " + MaxStrikes + " falhas — último motivo: " + reason);
            }
        }

        void Log(string msg)
        {
            if (_log == null) return;
            try { _log(msg); } catch { }
        }

        void PushResult(ChatMessage msg)
        {
            if (_invokeTarget == null || _invokeTarget.IsDisposed) return;
            var captured = msg;
            var captured_onTranslated = _onTranslated;
            _invokeTarget.BeginInvoke(new Action(delegate
            {
                try
                {
                    if (captured_onTranslated != null) captured_onTranslated(captured);
                }
                catch { }
            }));
        }
    }
}
