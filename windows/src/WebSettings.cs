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
    /// Settings page in the browser of a phone or computer on the same network (the same form, schema and API as
    /// linux/lpsbasic/webedit.py; docs/SETTINGS-DESIGN.md): the form settings-form.html builds itself from the schema
    /// (SettingsSchema), every value is checked while typing with Config.Check, a file with errors is never saved.
    /// Expert mode shows the whole lps-basic.ini, checked the same way. Password: [Web] password (HTTP Basic
    /// authentication, any user name). Save writes the file and starts the program again (start screen, new
    /// settings); Restart starts it again without changes. "Delete photos" deletes the photos stored by the program
    /// (Photos.cs) after a confirmation in the page.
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

        private Discovery responder;

        /// <summary>UDP port of the answers to the Devices list of the other programs (tests use 0: any free port).</summary>
        public int DiscoveryPort = Discovery.Port;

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
            // the Devices list of the other programs: this computer answers while its page is on the network
            Discovery d = new Discovery(delegate
            {
                return Obj("product", "lps-basic", "name", AppInfo.Name, "version", AppInfo.Version, "platform", SettingsSchema.Platform,
                           "device_name", cfg.EffectiveDeviceName, "port", Port);
            });
            try { DiscoveryPort = d.Start(DiscoveryPort); responder = d; }
            catch (Exception ex) { Log.Warn("Devices list: this computer cannot answer on UDP port {0} ({1}).", DiscoveryPort, ex.Message); }
        }

        public void Stop()
        {
            stopping = true;
            TcpListener l = listener;
            if (l != null) { try { l.Stop(); } catch (Exception) { } }
            Discovery d = responder;
            responder = null;
            if (d != null) d.Stop();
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
                case 409: return "Conflict";
                case 413: return "Payload Too Large";
                case 422: return "Unprocessable Entity";
                case 500: return "Internal Server Error";
                case 503: return "Service Unavailable";
                default: return "Error";
            }
        }

        private static void Json(NetworkStream ns, int code, string json)
        {
            Send(ns, code, "application/json; charset=utf-8", Utf8.GetBytes(json), null, "no-store");
        }

        private static void Json(NetworkStream ns, int code, object obj)
        {
            Json(ns, code, SettingsSchema.Json().Serialize(obj));
        }

        private static Dictionary<string, object> Obj(params object[] kv)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        private static Dictionary<string, object> Merge(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            foreach (KeyValuePair<string, object> kv in b) a[kv.Key] = kv.Value;
            return a;
        }

        /// <summary>The settings file as it is on disk ("" when it cannot be read).</summary>
        private string ReadText()
        {
            try
            {
                string text = File.ReadAllText(configPath, Encoding.UTF8);
                return text.Length > 0 && text[0] == '\uFEFF' ? text.Substring(1) : text;
            }
            catch (Exception) { return ""; }
        }

        private static Dictionary<string, object> Schema() { return SettingsSchema.ForPlatform(SettingsSchema.Platform); }

        /// <summary>{revision, values, errors, warnings} of the file on disk (or of text).</summary>
        private Dictionary<string, object> Values(string text)
        {
            if (text == null) text = ReadText();
            return Merge(Obj("revision", SettingsSchema.Revision(text), "values", SettingsSchema.Values(text, Schema())), SettingsSchema.Check(text));
        }

        private static string Normal(string text)
        {
            return text.Replace("\r\n", "\n").Replace("\r", "\n").TrimEnd('\n');
        }

        /// <summary>What the page offers here: the battery only on a notebook.</summary>
        private static List<object> Features()
        {
            List<object> f = new List<object> { "export", "import", "photos", "space", "devices", "copy", "restart" };
            if (BatteryWatch.Present()) f.Insert(4, "battery");
            return f;
        }

        /// <summary>/api/info: which device this is, and what the page offers here.</summary>
        public Dictionary<string, object> Info()
        {
            return Obj(
                "product", "lps-basic", "name", AppInfo.Name, "version", AppInfo.Version, "platform", SettingsSchema.Platform,
                "device_name", cfg.EffectiveDeviceName, "path", configPath,
                "logo", "/logo.png", "website", AppInfo.Website, "contact", AppInfo.Contact,
                "features", Features(),
                "restart_note", "Live Photo Show Basic starts again with the saved settings: the screen shows the start screen until the next photo arrives.",
                "here", "on this PC",
                "saved_note", "Saved. Live Photo Show Basic starts again with the new settings in a few seconds (start screen on the screen).",
                "defaults_note", "The page password is kept.",
                "wifi_adapters", null);
        }

        private readonly object saveLock = new object();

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

            if (r.Method == "GET") HandleGet(ns, r);
            else if (r.Method == "POST") HandlePost(ns, r, from);
            else Json(ns, 404, "{\"error\":\"not found\"}");
        }

        private void HandleGet(NetworkStream ns, Request r)
        {
            if (r.Path == "/" || r.Path == "/index.html")
            {
                Dictionary<string, string> csp = new Dictionary<string, string>();
                csp["Content-Security-Policy"] = "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; " +
                                                 "img-src 'self' data:; frame-ancestors 'none'";
                byte[] page = Resource("LpsBasic.settings-form.html") ?? Utf8.GetBytes("<h1>Page missing</h1>");
                Send(ns, 200, "text/html; charset=utf-8", page, csp, "no-store");
            }
            else if (r.Path == "/api/info") Json(ns, 200, Info());
            else if (r.Path == "/api/schema") Json(ns, 200, Schema());
            else if (r.Path == "/api/devices") Json(ns, 200, Obj("devices", Discovery.Find(null, Discovery.WaitMs, Port)));
            else if (r.Path == "/api/values") Json(ns, 200, Values(null));
            else if (r.Path == "/api/text")
            {
                string text = ReadText();
                Json(ns, 200, Obj("text", text, "revision", SettingsSchema.Revision(text)));
            }
            else if (r.Path == "/api/settings")
            {
                string text;
                List<string> errors = new List<string>();
                try { text = File.ReadAllText(configPath, Encoding.UTF8); Config.Parse(text, errors); }
                catch (Exception ex) { text = ""; errors.Add("The file cannot be read: " + ex.Message); }
                Json(ns, 200, Obj("text", text, "errors", errors, "path", configPath));
            }
            else if (r.Path == "/api/defaults")
            {
                string text = Defaults();
                Json(ns, 200, Obj("text", text, "values", SettingsSchema.Values(text, Schema())));
            }
            else if (r.Path == "/api/photos")
            {
                Photos.Result p = Photos.Count(cfg, RemoteCache);
                Json(ns, 200, Obj("folders", p.Folders, "count", p.Count, "bytes", p.Bytes, "note", p.Note));
            }
            else if (r.Path == "/api/battery")
            {
                BatteryReading b = BatteryWatch.Read();
                Json(ns, 200, BatteryAdvice.Report(b, b != null ? b.MinutesLeft : -1, cfg));
            }
            else if (r.Path == "/api/space")
            {
                Photos.Space s = Photos.FreeSpace(cfg, RemoteCache);
                Json(ns, 200, Obj("folder", s.Folder, "free", s.Free, "total", s.Total, "warn", cfg.LowSpaceWarningMb * 1048576L, "error", s.Error));
            }
            else if (r.Path == "/api/download")
            {
                byte[] data;
                try { data = File.ReadAllBytes(configPath); }
                catch (Exception ex) { Json(ns, 500, Obj("error", "cannot read the settings file: " + ex.Message)); return; }
                Dictionary<string, string> extra = new Dictionary<string, string>();
                extra["Content-Disposition"] = "attachment; filename=\"" + ExportFileName(cfg.EffectiveDeviceName, DateTime.Now) + "\"";
                Send(ns, 200, "application/octet-stream", data, extra, "no-store");
            }
            else if (r.Path == "/api/exports")
            {
                List<object> files = new List<object>();
                foreach (FileInfo f in Exports(configPath))
                    files.Add(Obj("name", f.Name, "size", f.Length, "time", f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss")));
                Json(ns, 200, Obj("folder", ExportFolder(configPath), "files", files));
            }
            else if (r.Path.StartsWith("/api/exports/"))
            {
                string text = ReadExport(configPath, Uri.UnescapeDataString(r.Path.Substring("/api/exports/".Length)));
                if (text == null) { Json(ns, 404, Obj("error", "no such copy")); return; }
                Json(ns, 200, Obj("text", text));
            }
            else Json(ns, 404, Obj("error", "not found"));
        }

        /// <summary>Every POST needs the header of the page: another web site open in the same browser cannot send it
        /// (protection against cross-site requests).</summary>
        private static bool PageHeader(NetworkStream ns, Request r)
        {
            string v;
            if ((r.Headers.TryGetValue("X-Requested-With", out v) && v == "lps-basic") || (r.Headers.TryGetValue("X-LPS", out v) && v == "1")) return true;
            Json(ns, 403, Obj("error", "Refused: not sent by the settings page."));
            return false;
        }

        /// <summary>The JSON object of a POST, or null (an answer was sent).</summary>
        private static Dictionary<string, object> Body(NetworkStream ns, Request r)
        {
            try
            {
                string s = new UTF8Encoding(false, true).GetString(r.Body);
                Dictionary<string, object> d = SettingsSchema.Json().DeserializeObject(s) as Dictionary<string, object>;
                if (d != null) return d;
            }
            catch (Exception) { }
            Json(ns, 400, Obj("error", "bad request"));
            return null;
        }

        private void HandlePost(NetworkStream ns, Request r, string from)
        {
            bool settings = r.Path == "/api/validate" || r.Path == "/api/save" || r.Path == "/api/save-text" || r.Path == "/api/check";
            bool action = r.Path == "/api/restart" || r.Path == "/api/export" || r.Path == "/api/delete-photos" || r.Path == "/api/copy" ||
                          r.Path == "/api/delete-export";
            if (!settings && !action) { Json(ns, 404, Obj("error", "not found")); return; }
            if (!PageHeader(ns, r)) return;
            if (settings)
            {
                Dictionary<string, object> body = Body(ns, r);
                if (body == null) return;
                if (body.ContainsKey("changes") && (r.Path == "/api/validate" || r.Path == "/api/save")) { Form(ns, r, body, from); return; }
                object t;
                if (!body.TryGetValue("text", out t) || !(t is string)) { Json(ns, 400, Obj("error", "bad request")); return; }
                WholeText(ns, r, (string)t, body, from);
                return;
            }
            if (r.Path == "/api/restart")
            {
                // Restart: the program starts again with the saved settings (start screen)
                Log.Info("Settings page: restart asked from {0}.", from);
                Json(ns, 200, Obj("ok", true));
                restart();
                return;
            }
            if (r.Path == "/api/copy")
            {
                // Copy the settings to other devices: this PC sends them to the page of each one
                Dictionary<string, object> body = Body(ns, r);
                if (body == null) return;
                Dictionary<string, object> result = SettingsCopy.CopyAll(body, "lps-basic", SettingsSchema.Platform, SettingsCopy.Http);
                if (result == null) { Json(ns, 400, Obj("error", "bad request")); return; }
                List<string> lines = new List<string>();
                foreach (object o in (List<object>)result["results"])
                {
                    Dictionary<string, object> d = (Dictionary<string, object>)o;
                    lines.Add(d["url"] + " " + d["status"]);
                }
                Log.Info("Settings page: settings copied to other devices, asked from {0}: {1}", from, string.Join(", ", lines.ToArray()));
                Json(ns, 200, result);
                return;
            }
            if (r.Path == "/api/delete-export")
            {
                Dictionary<string, object> body = Body(ns, r);
                if (body == null) return;
                object n;
                string name = body.TryGetValue("name", out n) ? n as string : null;
                bool done;
                try { lock (saveLock) done = DeleteExport(configPath, name); }
                catch (Exception ex) { Json(ns, 500, Obj("error", "cannot delete the copy: " + ex.Message)); return; }
                if (!done) { Json(ns, 404, Obj("error", "no such copy")); return; }
                Log.Info("Settings page: copy of the settings {0} deleted, asked from {1}", name, from);
                Json(ns, 200, Obj("deleted", name));
                return;
            }
            if (r.Path == "/api/export")
            {
                string name;
                try { lock (saveLock) name = ExportCopy(configPath, cfg.EffectiveDeviceName, DateTime.Now); }
                catch (Exception ex) { Json(ns, 500, Obj("error", "cannot save the copy: " + ex.Message)); return; }
                Log.Info("Settings page: copy of the settings saved as {0}, asked from {1}", name, from);
                Json(ns, 200, Obj("name", name, "folder", ExportFolder(configPath)));
                return;
            }
            Photos.Result p = Photos.Delete(cfg, RemoteCache);
            Log.Info("Settings page: {0} photo(s) deleted ({1}) in {2}, asked from {3}; {4} could not be deleted",
                p.Count, Photos.SizeText(p.Bytes), string.Join(", ", p.Folders.ToArray()), from, p.Failed);
            Json(ns, 200, Obj("folders", p.Folders, "deleted", p.Count, "bytes", p.Bytes, "failed", p.Failed, "note", p.Note));
        }

        /// <summary>/api/validate and /api/save: the changes of the form written into the current file and checked.</summary>
        private void Form(NetworkStream ns, Request r, Dictionary<string, object> body, string from)
        {
            string current = ReadText(), text;
            try { text = SettingsSchema.Apply(current, body["changes"], Schema()); }
            catch (SettingsSchema.ChangeError ex) { Json(ns, 400, Obj("error", ex.Message)); return; }
            Dictionary<string, object> rep = SettingsSchema.Check(text);
            if (r.Path == "/api/validate") { Json(ns, 200, rep); return; }
            bool changed;
            lock (saveLock)
            {
                string onDisk = ReadText();
                object rev;
                if (!body.TryGetValue("revision", out rev) || !(rev is string) || (string)rev != SettingsSchema.Revision(onDisk))
                {
                    Dictionary<string, object> out409 = Values(onDisk);
                    out409["message"] = "The settings were changed meanwhile (on another phone or computer, or in the file): " +
                                        "they are shown again. Make your changes again, then Save.";
                    Json(ns, 409, out409);
                    return;
                }
                if (((List<object>)rep["errors"]).Count > 0) { Json(ns, 422, rep); return; }
                changed = Normal(text) != Normal(onDisk);
                if (changed)
                {
                    try { Save(configPath, text); }
                    catch (Exception ex) { Json(ns, 500, Obj("error", "cannot save: " + ex.Message)); return; }
                }
            }
            List<string> names = new List<string>(SettingsSchema.Dict(body["changes"]).Keys);
            names.Sort(StringComparer.Ordinal);
            if (changed) Log.Info("Settings saved from {0} (form: {1}): starting again.", from, string.Join(", ", names.ToArray()));
            Dictionary<string, object> answer = Values(null);
            if (!changed) answer["unchanged"] = true;
            Json(ns, 200, answer);
            if (changed) restart();
        }

        /// <summary>Expert mode: /api/check, /api/save-text (and /api/save with a text) of the whole file. A revision,
        /// when given, must be the one of the file on disk. A text without changes is not written (no restart).</summary>
        private void WholeText(NetworkStream ns, Request r, string text, Dictionary<string, object> body, string from)
        {
            Dictionary<string, object> rep = SettingsSchema.Check(text);
            if (r.Path == "/api/check")
            {
                // with the values of the file: Import shows a file in the form when the form can show its problems
                rep["values"] = SettingsSchema.Values(text, Schema());
                Json(ns, 200, rep);
                return;
            }
            string saved;
            lock (saveLock)
            {
                string onDisk = ReadText();
                object rev;
                if (body.TryGetValue("revision", out rev) && (!(rev is string) || (string)rev != SettingsSchema.Revision(onDisk)))
                {
                    Json(ns, 409, Obj("message", "The settings file was changed meanwhile (on another phone or computer, or in the file): it is " +
                                                 "shown again. Make your changes again, then Save.",
                                      "revision", SettingsSchema.Revision(onDisk), "text", onDisk));
                    return;
                }
                if (((List<object>)rep["errors"]).Count > 0) { Json(ns, 422, rep); return; }
                if (Normal(text) == Normal(onDisk))
                {
                    // nothing changed: not written (a write would start the program again)
                    Json(ns, 200, Merge(Obj("ok", true, "unchanged", true, "revision", SettingsSchema.Revision(onDisk)), rep));
                    return;
                }
                try { Save(configPath, text); }
                catch (Exception ex) { Json(ns, 500, Obj("error", "cannot save: " + ex.Message)); return; }
                saved = ReadText();
            }
            Log.Info("Settings saved from {0} (whole file): starting again.", from);
            Json(ns, 200, Merge(Obj("ok", true, "revision", SettingsSchema.Revision(saved)), rep));
            restart();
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

        /// <summary>Deletes a copy in the export folder: false when there is no such copy (unknown or unsafe name).</summary>
        public static bool DeleteExport(string configPath, string name)
        {
            if (name == null || !ExportName.IsMatch(name) || name.Contains("..")) return false;
            string p = Path.Combine(ExportFolder(configPath), name);
            if (!File.Exists(p)) return false;
            File.Delete(p);
            return true;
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

    }
}
