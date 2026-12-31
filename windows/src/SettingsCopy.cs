using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LpsBasic
{
    /// <summary>Copy settings to other devices (docs/SETTINGS-DESIGN.md, section 8; the same rules as copyto.py).
    /// The page in the browser cannot write into the page of another device, so it asks this PC (POST /api/copy) to
    /// send the settings to the page of each other device, the way the form does it there (GET /api/info,
    /// GET /api/values, POST /api/save), with the page password of that device. Each device checks the settings itself
    /// and saves them only without errors. Only to devices of the same kind and only to private addresses.</summary>
    public static class SettingsCopy
    {
        public const int TimeoutMs = 8000, MaxTargets = 50;

        /// <summary>The (status, JSON answer) of a page; status 0 = cannot be reached.</summary>
        public delegate KeyValuePair<int, Dictionary<string, object>> Call(string baseUrl, string method, string path, string password, Dictionary<string, object> body);

        /// <summary>http://&lt;private IPv4&gt;:&lt;port&gt; of a device of the Devices list, or null.</summary>
        public static string TargetBase(string url)
        {
            Match m = Regex.Match((url ?? "").Trim(), @"^http://(\d{1,3}(?:\.\d{1,3}){3})(?::(\d{1,5}))?/?$");
            if (!m.Success) return null;
            IPAddress a;
            if (!IPAddress.TryParse(m.Groups[1].Value, out a) || !Discovery.IsPrivate(a)) return null;
            int port = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 80;
            if (port < 1 || port > 65535) return null;
            return "http://" + m.Groups[1].Value + ":" + port;
        }

        public static KeyValuePair<int, Dictionary<string, object>> Http(string baseUrl, string method, string path, string password, Dictionary<string, object> body)
        {
            Dictionary<string, object> empty = new Dictionary<string, object>();
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(baseUrl + path);
                req.Method = method;
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                req.Proxy = null;
                req.KeepAlive = false;
                req.ServicePoint.Expect100Continue = false;
                req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("lps:" + password));
                if (body != null)
                {
                    byte[] data = new UTF8Encoding(false).GetBytes(SettingsSchema.Json().Serialize(body));
                    req.ContentType = "application/json";
                    req.Headers["X-LPS"] = "1";
                    req.ContentLength = data.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
                }
                HttpWebResponse resp;
                try { resp = (HttpWebResponse)req.GetResponse(); }
                catch (WebException ex)
                {
                    resp = ex.Response as HttpWebResponse;
                    if (resp == null) return new KeyValuePair<int, Dictionary<string, object>>(0, empty);
                }
                using (resp)
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    int code = (int)resp.StatusCode;
                    Dictionary<string, object> d = null;
                    try { d = SettingsSchema.Json().DeserializeObject(sr.ReadToEnd()) as Dictionary<string, object>; }
                    catch (Exception) { }
                    return new KeyValuePair<int, Dictionary<string, object>>(code, d ?? empty);
                }
            }
            catch (Exception) { return new KeyValuePair<int, Dictionary<string, object>>(0, empty); }
        }

        private static Dictionary<string, object> Result(string url, string device, string status, int count, string message)
        {
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["url"] = url; r["device_name"] = device; r["status"] = status; r["count"] = count; r["message"] = message;
            return r;
        }

        private static string Str(Dictionary<string, object> d, string k)
        {
            object o;
            return d != null && d.TryGetValue(k, out o) && o != null ? Convert.ToString(o) : "";
        }

        /// <summary>Sends values ("Section.key" -> text) to one device. status: copied, same, password, errors, other,
        /// unreachable, invalid.</summary>
        public static Dictionary<string, object> CopyTo(string url, Dictionary<string, object> values, string password, string product, string platform, Call call)
        {
            string b = TargetBase(url);
            if (b == null) return Result(url, "", "invalid", 0, "not a device on the local network: " + url);
            if (string.IsNullOrEmpty(password)) password = Config.DefaultWebPassword;
            KeyValuePair<int, Dictionary<string, object>> info = call(b, "GET", "/api/info", password, null);
            if (info.Key == 0) return Result(url, "", "unreachable", 0, "cannot be reached");
            if (info.Key == 401) return Result(url, "", "password", 0, "wrong page password");
            if (info.Key != 200) return Result(url, "", "unreachable", 0, "answered " + info.Key);
            string device = Str(info.Value, "device_name");
            if (Str(info.Value, "product") != product || Str(info.Value, "platform") != platform)
                return Result(url, device, "other", 0, "another kind of device (" + (Str(info.Value, "name").Length > 0 ? Str(info.Value, "name") : Str(info.Value, "product")) +
                    ", " + Str(info.Value, "platform") + ")");
            for (int attempt = 0; attempt < 2; attempt++)        // a second time when it was saved there meanwhile (409)
            {
                KeyValuePair<int, Dictionary<string, object>> now = call(b, "GET", "/api/values", password, null);
                object vo;
                Dictionary<string, object> theirs = now.Value.TryGetValue("values", out vo) ? vo as Dictionary<string, object> : null;
                if (now.Key != 200 || theirs == null) return Result(url, device, "unreachable", 0, "cannot read its settings (" + now.Key + ")");
                Dictionary<string, object> changes = new Dictionary<string, object>();
                foreach (KeyValuePair<string, object> kv in values)
                {
                    object t;
                    if (kv.Value is string && theirs.TryGetValue(kv.Key, out t) && Convert.ToString(t) != (string)kv.Value) changes[kv.Key] = kv.Value;
                }
                if (changes.Count == 0) return Result(url, device, "same", 0, "already the same");
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["revision"] = Str(now.Value, "revision");
                body["changes"] = changes;
                KeyValuePair<int, Dictionary<string, object>> saved = call(b, "POST", "/api/save", password, body);
                if (saved.Key == 409) continue;
                if (saved.Key == 200) return Result(url, device, "copied", changes.Count, changes.Count + " setting" + (changes.Count == 1 ? "" : "s") + " copied");
                if (saved.Key == 422)
                {
                    string first = "";
                    object eo;
                    if (saved.Value.TryGetValue("errors", out eo) && eo is System.Collections.IList && ((System.Collections.IList)eo).Count > 0)
                    {
                        Dictionary<string, object> e0 = ((System.Collections.IList)eo)[0] as Dictionary<string, object>;
                        first = Str(e0, "text").Length > 0 ? Str(e0, "text") : Str(e0, "message");
                    }
                    return Result(url, device, "errors", 0, "not saved: " + (first.Length > 0 ? first : "the settings have errors there"));
                }
                if (saved.Key == 401) return Result(url, device, "password", 0, "wrong page password");
                return Result(url, device, "unreachable", 0, "not saved (" + saved.Key + ")");
            }
            return Result(url, device, "unreachable", 0, "changed there meanwhile: copy again");
        }

        /// <summary>/api/copy: {"targets": [url], "values": {...}, "password": ""} -> {"results": [...]}, or null for a bad body.</summary>
        public static Dictionary<string, object> CopyAll(Dictionary<string, object> body, string product, string platform, Call call)
        {
            object to, vo, po;
            body.TryGetValue("targets", out to); body.TryGetValue("values", out vo);
            if (!body.TryGetValue("password", out po)) po = "";
            System.Collections.IList targets = to as System.Collections.IList;
            Dictionary<string, object> values = vo as Dictionary<string, object>;
            if (targets == null || targets.Count == 0 || targets.Count > MaxTargets || values == null || !(po is string)) return null;
            List<object> results = new List<object>();
            foreach (object t in targets)
            {
                if (!(t is string)) return null;
            }
            foreach (object t in targets) results.Add(CopyTo((string)t, values, (string)po, product, platform, call));
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["results"] = results;
            return r;
        }
    }
}
