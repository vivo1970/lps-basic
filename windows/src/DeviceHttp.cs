using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LpsBasic
{
    /// <summary>The requests to the settings page of another device (SettingsCopy.cs; Live Photo Show Manager passes
    /// the requests of its page with them too): only to private addresses.</summary>
    public static partial class SettingsCopy
    {
        public const int TimeoutMs = 8000;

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
                    byte[] data = new UTF8Encoding(false).GetBytes(JsonText.Make().Serialize(body));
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
                    try { d = JsonText.Make().DeserializeObject(sr.ReadToEnd()) as Dictionary<string, object>; }
                    catch (Exception) { }
                    return new KeyValuePair<int, Dictionary<string, object>>(code, d ?? empty);
                }
            }
            catch (Exception) { return new KeyValuePair<int, Dictionary<string, object>>(0, empty); }
        }
    }
}
