using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LpsBasic
{
    /// <summary>
    /// Settings page in the browser of a phone or computer on the same network (same page and rules as
    /// linux/lpsbasic/webedit.py): shows lps-basic.ini in a text editor, checks it with Config.Parse and never saves a
    /// file with errors. Password: [Web] password (HTTP Basic authentication, any user name). "Save & Restart" starts
    /// the program again, so that it uses the new settings and shows the start screen. "Delete photos" deletes the
    /// photos stored by the program (Photos.cs) after a confirmation in the page.
    /// If [Web] port is used by another program, the next free port is used (Port tells which).
    /// </summary>
    public sealed class WebSettings
    {
        public const int PortTries = 20;
        private const int MaxBody = 512 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private readonly string configPath;
        private readonly Config cfg;
        private readonly Action restart;
        private TcpListener listener;
        private Thread thread;
        private volatile bool stopping;
        private string lastGoodPassword;

        /// <summary>Cache of the photos downloaded from another FTP server (tests use their own).</summary>
        public string RemoteCache = RemoteSource.DefaultCacheFolder();

        public int Port { get; private set; }
        public string Error { get; private set; }
        public bool Running { get { return listener != null && Error.Length == 0; } }

        public WebSettings(string configPath, Config cfg, Action restart)
        {
            this.configPath = configPath;
            this.cfg = cfg;
            this.restart = restart ?? delegate { };
            lastGoodPassword = cfg.WebPassword;
            Error = "";
        }

        /// <summary>[Web] port, then the next ones; never the ports of the built-in FTP server.</summary>
        public static List<int> CandidatePorts(Config c)
        {
            List<int> list = new List<int>();
            for (int p = c.WebPort; p <= Math.Min(c.WebPort + PortTries, 65535); p++)
            {
                if (c.BuiltinFtpServer && (p == c.FtpPort || (p >= c.FtpPassiveFirst && p <= c.FtpPassiveLast))) continue;
                list.Add(p);
            }
            return list;
        }

        /// <summary>
        /// Opens the first free port. [Web] port itself is tried for a few seconds first: right after a restart the
        /// previous instance may still be closing.
        /// </summary>
        public void Start(IPAddress address, int waitForPortMs)
        {
            List<int> ports = CandidatePorts(cfg);
            DateTime until = DateTime.UtcNow.AddMilliseconds(waitForPortMs);
            SocketException last = null;
            for (int i = 0; i < ports.Count; i++)
            {
                TcpListener l = new TcpListener(address, ports[i]);
                l.ExclusiveAddressUse = true;
                try
                {
                    l.Start();
                    listener = l;
                    Port = ports[i];
                    break;
                }
                catch (SocketException ex)
                {
                    last = ex;
                    if (i == 0 && DateTime.UtcNow < until) { Thread.Sleep(250); i--; continue; }
                    if (i == 0) Log.Warn("Settings page: port {0} is used by another program, trying the next ports.", ports[0]);
                }
            }
            if (listener == null)
            {
                Error = last != null && last.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? "no free port from " + ports[0] + " to " + ports[ports.Count - 1] + " (port " + cfg.WebPort + " is used by another program): choose another [Web] port"
                    : "port " + cfg.WebPort + ": " + (last != null ? last.Message : "cannot be opened");
                Log.Warn("Settings page not running: {0}", Error);
                return;
            }
            Log.Info("Settings page on port {0}.", Port);
            thread = new Thread(AcceptLoop);
            thread.IsBackground = true;
            thread.Name = "LPS-Web";
            thread.Start();
        }

        public void Stop()
        {
            stopping = true;
            TcpListener l = listener;
            if (l != null) { try { l.Stop(); } catch (Exception) { } }
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception)
                {
                    if (stopping) return;
                    Thread.Sleep(200);
                    continue;
                }
                ThreadPool.QueueUserWorkItem(delegate { Serve(c); });
            }
        }

        // ------------------------------------------------------------------ one request per connection

        private sealed class Request
        {
            public string Method = "", Path = "";
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public byte[] Body = new byte[0];
        }

        private void Serve(TcpClient c)
        {
            try
            {
                c.ReceiveTimeout = 15000;
                c.SendTimeout = 15000;
                using (NetworkStream ns = c.GetStream())
                {
                    Request r = Read(ns);
                    if (r == null) { Send(ns, 400, "text/plain; charset=utf-8", Utf8.GetBytes("bad request"), null, "no-store"); return; }
                    Handle(ns, r, ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString());
                }
            }
            catch (Exception ex) { Log.Info("Settings page: {0}", ex.Message); }
            finally { c.Close(); }
        }

        private static Request Read(NetworkStream ns)
        {
            // header: up to 16 KB, ended by an empty line
            List<byte> head = new List<byte>();
            while (head.Count < 4 || head[head.Count - 4] != 13 || head[head.Count - 3] != 10 || head[head.Count - 2] != 13 || head[head.Count - 1] != 10)
            {
                int b = ns.ReadByte();
                if (b < 0 || head.Count > 16384) return null;
                head.Add((byte)b);
            }
            string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length < 3) return null;
            Request r = new Request();
            r.Method = first[0].ToUpperInvariant();
            r.Path = first[1];
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0) r.Headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }
            string cl;
            int len = 0;
            if (r.Headers.TryGetValue("Content-Length", out cl) && (!int.TryParse(cl, out len) || len < 0 || len > MaxBody)) return null;
            r.Body = new byte[len];
            int got = 0;
            while (got < len)
            {
                int n = ns.Read(r.Body, got, len - got);
                if (n <= 0) return null;
                got += n;
            }
            return r;
        }

        private static void Send(NetworkStream ns, int code, string type, byte[] body, Dictionary<string, string> extra, string cache)
        {
            StringBuilder h = new StringBuilder();
            h.Append("HTTP/1.1 ").Append(code).Append(' ').Append(Reason(code)).Append("\r\n");
            h.Append("Content-Type: ").Append(type).Append("\r\n");
            h.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            h.Append("Cache-Control: ").Append(cache).Append("\r\n");
            h.Append("X-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n");
            if (extra != null) foreach (KeyValuePair<string, string> kv in extra) h.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
            h.Append("\r\n");
            byte[] hb = Encoding.ASCII.GetBytes(h.ToString());
            ns.Write(hb, 0, hb.Length);
            ns.Write(body, 0, body.Length);
        }

        private static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 422: return "Unprocessable Entity";
                case 503: return "Service Unavailable";
                default: return "Error";
            }
        }

        private static void Json(NetworkStream ns, int code, string json)
        {
            Send(ns, code, "application/json; charset=utf-8", Utf8.GetBytes(json), null, "no-store");
        }

        private void Handle(NetworkStream ns, Request r, string from)
        {
            // the logo is not secret, and browsers may ask for it without the password
            if (r.Method == "GET" && (r.Path == "/favicon.ico" || r.Path == "/icon-180.png" || r.Path == "/apple-touch-icon.png" || r.Path == "/logo.png"))
            {
                bool ico = r.Path == "/favicon.ico";
                byte[] data = Resource(ico ? "LpsBasic.favicon.ico" : r.Path == "/logo.png" ? "LpsBasic.logo.png" : "LpsBasic.icon-180.png");
                if (data == null) { Json(ns, 404, "{\"error\":\"not found\"}"); return; }
                Send(ns, 200, ico ? "image/x-icon" : "image/png", data, null, "max-age=86400");
                return;
            }
            if (!Authorized(ns, r, from)) return;

            if (r.Method == "GET" && (r.Path == "/" || r.Path == "/index.html"))
            {
                Dictionary<string, string> csp = new Dictionary<string, string>();
                csp["Content-Security-Policy"] = "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'";
                Send(ns, 200, "text/html; charset=utf-8", Utf8.GetBytes(Page()), csp, "no-store");
            }
            else if (r.Method == "GET" && r.Path == "/api/settings")
            {
                string text;
                List<string> errors = new List<string>();
                try { text = File.ReadAllText(configPath, Encoding.UTF8); Config.Parse(text, errors); }
                catch (Exception ex) { text = ""; errors.Add("The file cannot be read: " + ex.Message); }
                Json(ns, 200, "{\"text\":" + Js(text) + ",\"errors\":" + Js(errors) + ",\"path\":" + Js(configPath) + "}");
            }
            else if (r.Method == "GET" && r.Path == "/api/defaults")
                Json(ns, 200, "{\"text\":" + Js(Defaults()) + "}");
            else if (r.Method == "GET" && r.Path == "/api/photos")
            {
                Photos.Result p = Photos.Count(cfg, RemoteCache);
                Json(ns, 200, "{\"folders\":" + Js(p.Folders) + ",\"count\":" + p.Count + ",\"bytes\":" + p.Bytes + ",\"note\":" + Js(p.Note) + "}");
            }
            else if (r.Method == "GET" && r.Path == "/api/space")
            {
                Photos.Space s = Photos.FreeSpace(cfg, RemoteCache);
                Json(ns, 200, "{\"folder\":" + Js(s.Folder) + ",\"free\":" + s.Free + ",\"total\":" + s.Total +
                    ",\"warn\":" + (cfg.LowSpaceWarningMb * 1048576L) + ",\"error\":" + Js(s.Error) + "}");
            }
            else if (r.Method == "GET" && r.Path == "/api/download")
            {
                byte[] data;
                try { data = File.ReadAllBytes(configPath); }
                catch (Exception ex) { Json(ns, 500, "{\"error\":" + Js("cannot read the settings file: " + ex.Message) + "}"); return; }
                Dictionary<string, string> extra = new Dictionary<string, string>();
                extra["Content-Disposition"] = "attachment; filename=\"" + ExportFileName(cfg.EffectiveDeviceName, DateTime.Now) + "\"";
                Send(ns, 200, "application/octet-stream", data, extra, "no-store");
            }
            else if (r.Method == "GET" && r.Path == "/api/exports")
            {
                StringBuilder sb = new StringBuilder("{\"folder\":" + Js(ExportFolder(configPath)) + ",\"files\":[");
                bool first = true;
                foreach (FileInfo f in Exports(configPath))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append("{\"name\":").Append(Js(f.Name)).Append(",\"size\":").Append(f.Length)
                      .Append(",\"time\":").Append(Js(f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"))).Append('}');
                }
                Json(ns, 200, sb.Append("]}").ToString());
            }
            else if (r.Method == "GET" && r.Path.StartsWith("/api/exports/"))
            {
                string text = ReadExport(configPath, Uri.UnescapeDataString(r.Path.Substring("/api/exports/".Length)));
                if (text == null) { Json(ns, 404, "{\"error\":\"no such copy\"}"); return; }
                Json(ns, 200, "{\"text\":" + Js(text) + "}");
            }
            else if (r.Method == "POST" && (r.Path == "/api/check" || r.Path == "/api/save" || r.Path == "/api/delete-photos" || r.Path == "/api/export"))
            {
                string xr;
                if (!r.Headers.TryGetValue("X-Requested-With", out xr) || xr != "lps-basic") { Json(ns, 403, "{\"error\":\"missing request header\"}"); return; }
                if (r.Path == "/api/export")
                {
                    string name;
                    try { name = ExportCopy(configPath, cfg.EffectiveDeviceName, DateTime.Now); }
                    catch (Exception ex) { Json(ns, 500, "{\"error\":" + Js("cannot save the copy: " + ex.Message) + "}"); return; }
                    Log.Info("Settings page: copy of the settings saved as {0}, asked from {1}", name, from);
                    Json(ns, 200, "{\"name\":" + Js(name) + ",\"folder\":" + Js(ExportFolder(configPath)) + "}");
                    return;
                }
                if (r.Path == "/api/delete-photos")
                {
                    Photos.Result p = Photos.Delete(cfg, RemoteCache);
                    Log.Info("Settings page: {0} photo(s) deleted ({1}) in {2}, asked from {3}; {4} could not be deleted",
                        p.Count, Photos.SizeText(p.Bytes), string.Join(", ", p.Folders.ToArray()), from, p.Failed);
                    Json(ns, 200, "{\"folders\":" + Js(p.Folders) + ",\"deleted\":" + p.Count + ",\"bytes\":" + p.Bytes +
                        ",\"failed\":" + p.Failed + ",\"note\":" + Js(p.Note) + "}");
                    return;
                }
                string text = BodyText(r.Body);
                if (text == null) { Json(ns, 400, "{\"error\":\"bad request\"}"); return; }
                List<string> errors = new List<string>();
                Config.Parse(text, errors);
                if (r.Path == "/api/check") { Json(ns, 200, "{\"errors\":" + Js(errors) + "}"); return; }
                if (errors.Count > 0) { Json(ns, 422, "{\"errors\":" + Js(errors) + "}"); return; }
                try { Save(configPath, text); }
                catch (Exception ex) { Json(ns, 500, "{\"error\":" + Js("cannot save: " + ex.Message) + "}"); return; }
                Log.Info("Settings saved from {0}: starting again.", from);
                Json(ns, 200, "{\"ok\":true}");
                restart();
            }
            else Json(ns, 404, "{\"error\":\"not found\"}");
        }

        private bool Authorized(NetworkStream ns, Request r, string from)
        {
            string expected = lastGoodPassword;
            try
            {
                List<string> errors = new List<string>();
                Config now = Config.Load(configPath, errors);
                if (errors.Count == 0) expected = lastGoodPassword = now.WebPassword;   // a broken file keeps the last good one
            }
            catch (Exception) { }
            if (string.IsNullOrEmpty(expected))
            {
                Send(ns, 503, "text/html; charset=utf-8", Utf8.GetBytes("<h1>Settings page off</h1><p>No password: set [Web] password in lps-basic.ini.</p>"), null, "no-store");
                return false;
            }
            string header, pass = null;
            if (r.Headers.TryGetValue("Authorization", out header) && header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string up = Utf8.GetString(Convert.FromBase64String(header.Substring(6).Trim()));
                    int colon = up.IndexOf(':');
                    pass = colon >= 0 ? up.Substring(colon + 1) : up;
                }
                catch (FormatException) { }
            }
            if (pass != null && SameText(pass, expected)) return true;
            if (header != null)
            {
                Log.Warn("Settings page: wrong password from {0}", from);
                Thread.Sleep(1000);   // slows down guessing
            }
            Dictionary<string, string> www = new Dictionary<string, string>();
            www["WWW-Authenticate"] = "Basic realm=\"Live Photo Show Basic settings\", charset=\"UTF-8\"";
            Send(ns, 401, "text/html; charset=utf-8", Utf8.GetBytes("<h1>Password required</h1>"), www, "no-store");
            return false;
        }

        /// <summary>Comparison in constant time (does not tell how many characters are right).</summary>
        private static bool SameText(string a, string b)
        {
            byte[] x = Utf8.GetBytes(a), y = Utf8.GetBytes(b);
            int diff = x.Length ^ y.Length;
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
                diff |= (i < x.Length ? x[i] : 0) ^ (i < y.Length ? y[i] : 0);
            return diff == 0;
        }

        // ------------------------------------------------------------------ settings file

        /// <summary>The default file, keeping the page password so that nobody locks himself out.</summary>
        private string Defaults()
        {
            string text = DefaultText();
            try
            {
                List<string> errors = new List<string>();
                Config now = Config.Load(configPath, errors);
                string pw = now.WebPassword.Length > 0 ? now.WebPassword : lastGoodPassword;
                if (!string.IsNullOrEmpty(pw)) text = Config.SetValue(text, "Web", "password", pw);
            }
            catch (Exception) { }
            return text;
        }

        public static string DefaultText()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LpsBasic.default.ini"))
            using (StreamReader sr = new StreamReader(s, Encoding.UTF8)) return sr.ReadToEnd();
        }

        /// <summary>Writes safely: temporary file, then replace; the previous version is kept as .previous.</summary>
        public static void Save(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text.Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, path + ".previous", true);
            else File.Move(tmp, path);
        }

        // ------------------------------------------------------------------ copies of the settings file (Export / Import)

        public const string ExportFolderName = "lps-basic-exports";
        public const int MaxExports = 20;
        private static readonly System.Text.RegularExpressions.Regex ExportName =
            new System.Text.RegularExpressions.Regex("^lps-basic-[A-Za-z0-9._-]+\\.ini$");

        /// <summary>Copies saved on this device: a folder next to the settings file.</summary>
        public static string ExportFolder(string configPath)
        {
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)), ExportFolderName);
        }

        /// <summary>lps-basic-[device]-[yyyyMMdd-HHmmss].ini, with only letters, digits, '.', '_' and '-'.</summary>
        public static string ExportFileName(string device, DateTime local)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char ch in device)
            {
                bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_';
                if (ok) sb.Append(ch);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }
            string d = sb.ToString().Trim('-');
            if (d.Length > 40) d = d.Substring(0, 40).Trim('-');
            if (d.Length == 0) d = "device";
            return "lps-basic-" + d + "-" + local.ToString("yyyyMMdd-HHmmss") + ".ini";
        }

        /// <summary>Saves a copy of the settings file in the export folder (the newest MaxExports are kept); its name.</summary>
        public static string ExportCopy(string configPath, string device, DateTime local)
        {
            string folder = ExportFolder(configPath);
            Directory.CreateDirectory(folder);
            string name = ExportFileName(device, local);
            for (int i = 2; File.Exists(Path.Combine(folder, name)); i++)
                name = ExportFileName(device, local).Replace(".ini", "-" + i + ".ini");
            // A new file (not File.Copy, which keeps the old date): the list and the pruning go by the export time.
            File.WriteAllBytes(Path.Combine(folder, name), File.ReadAllBytes(configPath));
            List<FileInfo> all = Exports(configPath);
            for (int i = MaxExports; i < all.Count; i++)
            {
                try { all[i].Delete(); } catch (Exception) { }
            }
            return name;
        }

        /// <summary>The copies in the export folder, newest first.</summary>
        public static List<FileInfo> Exports(string configPath)
        {
            List<FileInfo> list = new List<FileInfo>();
            DirectoryInfo dir = new DirectoryInfo(ExportFolder(configPath));
            if (!dir.Exists) return list;
            foreach (FileInfo f in dir.GetFiles("lps-basic-*.ini")) if (ExportName.IsMatch(f.Name)) list.Add(f);
            list.Sort(delegate(FileInfo a, FileInfo b)
            {
                int c = b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                return c != 0 ? c : string.CompareOrdinal(b.Name, a.Name);
            });
            return list;
        }

        /// <summary>The text of a copy in the export folder, or null (unknown or unsafe name).</summary>
        public static string ReadExport(string configPath, string name)
        {
            if (name == null || !ExportName.IsMatch(name) || name.Contains("..")) return null;
            string p = Path.Combine(ExportFolder(configPath), name);
            if (!File.Exists(p)) return null;
            string text = File.ReadAllText(p, Encoding.UTF8);
            return text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
        }

        /// <summary>A password for the page, written into a new settings file: 10 letters and digits, no look-alikes.</summary>
        public static string NewPassword()
        {
            const string chars = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            byte[] rnd = new byte[10];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(rnd);
            StringBuilder sb = new StringBuilder();
            foreach (byte b in rnd) sb.Append(chars[b % chars.Length]);
            return sb.ToString();
        }

        private string Page()
        {
            byte[] data = Resource("LpsBasic.settings.html");
            string page = data == null ? "<h1>Page missing</h1>" : Utf8.GetString(data);
            return page.Replace("{{TITLE}}", Html(AppInfo.Name + " " + AppInfo.Version)).Replace("{{PATH}}", Html(configPath))
                .Replace("{{KEPT}}", "The page password is kept.").Replace("{{SAVE_NOTE}}", "")
                .Replace("{{WEBSITE}}", Html(AppInfo.Website)).Replace("{{CONTACT}}", Html(AppInfo.Contact))
                .Replace("{{DEVICE}}", Html(cfg.EffectiveDeviceName)).Replace("{{HERE}}", "on this PC");
        }

        private static byte[] Resource(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null) return null;
                MemoryStream ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        // ------------------------------------------------------------------ small JSON and HTML helpers

        private static string Html(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public static string Js(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20 || ch == '<' || ch == '>' || ch == '&' || ch == 0x2028 || ch == 0x2029) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        private static string Js(List<string> list)
        {
            List<string> parts = new List<string>();
            foreach (string s in list) parts.Add(Js(s));
            return "[" + string.Join(",", parts.ToArray()) + "]";
        }

        /// <summary>The "text" string of the JSON body {"text": "..."} sent by the page, or null.</summary>
        public static string BodyText(byte[] body)
        {
            string s;
            try { s = new UTF8Encoding(false, true).GetString(body); }
            catch (ArgumentException) { return null; }
            int i = 0;
            Func<bool> ws = delegate { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; return i < s.Length; };
            if (!ws() || s[i++] != '{') return null;
            string result = null;
            while (true)
            {
                if (!ws()) return null;
                if (s[i] == '}') return result;
                string key = ReadString(s, ref i);
                if (key == null || !ws() || s[i++] != ':' || !ws()) return null;
                string value = ReadString(s, ref i);
                if (value == null) return null;
                if (key == "text") result = value;
                if (!ws()) return null;
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') return result;
                return null;
            }
        }

        private static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return null;
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < s.Length)
            {
                char ch = s[i++];
                if (ch == '"') return sb.ToString();
                if (ch != '\\') { sb.Append(ch); continue; }
                if (i >= s.Length) return null;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        int code;
                        if (i + 4 > s.Length || !int.TryParse(s.Substring(i, 4), System.Globalization.NumberStyles.HexNumber, null, out code)) return null;
                        sb.Append((char)code);
                        i += 4;
                        break;
                    default: return null;
                }
            }
            return null;
        }
    }
}
