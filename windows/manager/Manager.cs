using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LpsBasic.Manager
{
    /// <summary>
    /// Live Photo Show Manager for Windows (docs/MANAGER-USER-GUIDE.md; the same as linux/lpsbasic/manager.py): the
    /// Live Photo Show devices on the network in a page of the browser of this PC (manager.html, the same page).
    /// A page in the browser cannot read the settings pages of other addresses, so this small program passes its
    /// requests to them. It answers only on this PC (127.0.0.1), only to the page that it opened (a random key in the
    /// address of the page, sent back in the header X-LPS-Token, and the Host header of this PC: no other web site can
    /// use it), only to settings pages on the local network and only the requests of the settings page. It keeps no
    /// password: the page sends the page password with each request. An icon next to the clock opens the page again
    /// or stops the program; it also stops some minutes after the page is closed.
    /// </summary>
    public sealed class ManagerServer
    {
        public const string Name = "Live Photo Show Manager";
        public const int PreferredPort = 48090;
        public const int IdleMs = 15 * 60 * 1000;       // a hidden page still calls once a minute
        public const int MaxBody = 1024 * 1024;
        public const string DefaultPassword = "livephotoshow";
        private static readonly HashSet<string> Relay = new HashSet<string> {
            "GET /api/info", "GET /api/schema", "GET /api/values", "GET /api/photos", "GET /api/space", "GET /api/battery",
            "POST /api/validate", "POST /api/save", "POST /api/restart" };

        private readonly string token;
        private readonly Func<List<Dictionary<string, object>>> find;
        private readonly SettingsCopy.Call call;
        private readonly string version;
        private TcpListener listener;
        private int lastSeen = Environment.TickCount;
        public volatile bool QuitAsked;
        public int Port { get; private set; }
        public string Url { get { return "http://127.0.0.1:" + Port + "/#" + token; } }
        public bool Idle { get { return unchecked(Environment.TickCount - Volatile.Read(ref lastSeen)) > IdleMs; } }

        public ManagerServer(string token, string version, Func<List<Dictionary<string, object>>> find, SettingsCopy.Call call)
        {
            this.token = token;
            this.version = version;
            this.find = find ?? FindDevices;
            this.call = call ?? SettingsCopy.Http;
        }

        public static string NewToken()
        {
            byte[] b = new byte[24];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>127.0.0.1:port, else any free port (port 0 = any).</summary>
        public void Start(int port)
        {
            foreach (int p in port > 0 ? new[] { port, 0 } : new[] { 0 })
            {
                try
                {
                    TcpListener l = new TcpListener(IPAddress.Loopback, p);
                    l.ExclusiveAddressUse = true;
                    l.Start();
                    listener = l;
                    Port = ((IPEndPoint)l.LocalEndpoint).Port;
                    break;
                }
                catch (SocketException) { }
            }
            if (listener == null) throw new IOException("no free port on 127.0.0.1");
            Thread t = new Thread(AcceptLoop) { IsBackground = true, Name = "lps-manager" };
            t.Start();
        }

        public void Stop()
        {
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
        }

        private void AcceptLoop()
        {
            while (true)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception) { return; }
                ThreadPool.QueueUserWorkItem(delegate { Serve(c); });
            }
        }

        // ---- one request (HTTP/1.1, then the connection is closed)

        private void Serve(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.ReceiveTimeout = c.SendTimeout = 15000;
                    NetworkStream ns = c.GetStream();
                    string method, path;
                    Dictionary<string, string> headers;
                    if (!ReadHead(ns, out method, out path, out headers)) return;
                    // the body first, also of a refused request (closing with unread data would reset the connection)
                    string lenText;
                    int len = 0;
                    if (headers.TryGetValue("content-length", out lenText) && !int.TryParse(lenText, out len)) len = -1;
                    if (len < 0 || len > MaxBody) { Json(ns, 413, Obj("error", "too large")); return; }
                    byte[] data = new byte[len];
                    int got = 0;
                    while (got < len)
                    {
                        int n = ns.Read(data, got, len - got);
                        if (n <= 0) return;
                        got += n;
                    }
                    string host;
                    headers.TryGetValue("host", out host);
                    if (host != "127.0.0.1:" + Port && host != "localhost:" + Port) { Json(ns, 403, Obj("error", "refused")); return; }
                    if (method == "GET") { File(ns, path.Split('?')[0]); return; }
                    if (method != "POST") { Json(ns, 405, Obj("error", "not allowed")); return; }
                    string key;
                    headers.TryGetValue("x-lps-token", out key);
                    if (!SameText(key ?? "", token)) { Json(ns, 403, Obj("error", "refused")); return; }
                    Dictionary<string, object> body;
                    try { body = len == 0 ? new Dictionary<string, object>() : JsonText.Make().DeserializeObject(new UTF8Encoding(false, true).GetString(data)) as Dictionary<string, object>; }
                    catch (Exception) { body = null; }
                    if (body == null) { Json(ns, 400, Obj("error", "bad request")); return; }
                    Interlocked.Exchange(ref lastSeen, Environment.TickCount);
                    Post(ns, path, body);
                }
                catch (Exception ex) { Log.Info("Manager request: {0}", ex.Message); }
                try { c.Client.Shutdown(SocketShutdown.Send); } catch (Exception) { }
            }
        }

        private void Post(Stream ns, string path, Dictionary<string, object> body)
        {
            if (path == "/api/alive") Json(ns, 200, Obj("ok", true));
            else if (path == "/api/about") Json(ns, 200, Obj("name", Name, "version", version));
            else if (path == "/api/discover") Json(ns, 200, Obj("devices", find()));
            else if (path == "/api/relay")
            {
                string error;
                Dictionary<string, object> r = PassOn(body, call, out error);
                if (r == null) Json(ns, 400, Obj("error", error)); else Json(ns, 200, r);
            }
            else if (path == "/api/quit") { Json(ns, 200, Obj("ok", true)); QuitAsked = true; }
            else Json(ns, 404, Obj("error", "not found"));
        }

        /// <summary>/api/relay: {url, method, path, body, password} -> {status, data}; null (and the reason) for a
        /// refused request.</summary>
        public static Dictionary<string, object> PassOn(Dictionary<string, object> body, SettingsCopy.Call call, out string error)
        {
            error = null;
            string method = body.ContainsKey("method") ? body["method"] as string : null;
            string path = body.ContainsKey("path") ? body["path"] as string : null;
            object pw = body.ContainsKey("password") ? body["password"] : null;
            if (method == null || path == null || !Relay.Contains(method + " " + path))
            {
                error = "not a request of the settings page: " + method + " " + path;
                return null;
            }
            if (pw != null && !(pw is string)) { error = "bad request"; return null; }
            string b = SettingsCopy.TargetBase(body.ContainsKey("url") ? body["url"] as string : null);
            if (b == null) { error = "not a device on the local network: " + (body.ContainsKey("url") ? body["url"] : ""); return null; }
            Dictionary<string, object> payload = null;
            if (method == "POST") payload = (body.ContainsKey("body") ? body["body"] as Dictionary<string, object> : null) ?? new Dictionary<string, object>();
            string password = string.IsNullOrEmpty((string)pw) ? DefaultPassword : (string)pw;
            KeyValuePair<int, Dictionary<string, object>> r = call(b, method, path, password, payload);
            return Obj("status", r.Key, "data", r.Value);
        }

        /// <summary>The devices on the network; a device on this PC answers once on each of its networks (127.0.0.1,
        /// Wi-Fi, Ethernet...): one of those stays.</summary>
        public static List<Dictionary<string, object>> FindDevices()
        {
            HashSet<string> mine = new HashSet<string> { "127.0.0.1" };
            foreach (System.Net.NetworkInformation.UnicastIPAddressInformation u in Discovery.LocalUnicast()) mine.Add(u.Address.ToString());
            return OwnCopies(Discovery.Find(null, Discovery.WaitMs, 0), delegate (string a) { return mine.Contains(a); }, Discovery.PrimaryAddress());
        }

        public static List<Dictionary<string, object>> OwnCopies(List<Dictionary<string, object>> devices, Func<string, bool> local, string primary)
        {
            List<Dictionary<string, object>> output = new List<Dictionary<string, object>>();
            Dictionary<string, List<Dictionary<string, object>>> groups = new Dictionary<string, List<Dictionary<string, object>>>();
            foreach (Dictionary<string, object> d in devices)
            {
                d["self"] = local((string)d["address"]);
                if (!(bool)d["self"]) { output.Add(d); continue; }
                string key = d["port"] + " " + d["product"];
                if (!groups.ContainsKey(key)) groups[key] = new List<Dictionary<string, object>>();
                groups[key].Add(d);
            }
            foreach (List<Dictionary<string, object>> g in groups.Values) output.AddRange(Discovery.OneSelf(g, primary));
            output.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            {
                int c = string.Compare((string)a["device_name"], (string)b["device_name"], StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : string.CompareOrdinal((string)a["address"], (string)b["address"]);
            });
            return output;
        }

        // ---- helpers

        private static bool SameText(string a, string b)
        {
            if (a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static bool ReadHead(Stream s, out string method, out string path, out Dictionary<string, string> headers)
        {
            method = path = null;
            headers = new Dictionary<string, string>();
            MemoryStream head = new MemoryStream();
            int state = 0;
            while (state < 4)                                   // up to the empty line (\r\n\r\n)
            {
                int b = s.ReadByte();
                if (b < 0 || head.Length > 16384) return false;
                head.WriteByte((byte)b);
                state = (b == '\r' && (state == 0 || state == 2)) ? state + 1 : (b == '\n' && (state == 1 || state == 3)) ? state + 1 : (b == '\r' ? 1 : 0);
            }
            string[] lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length != 3) return false;
            method = first[0];
            path = first[1];
            for (int i = 1; i < lines.Length; i++)
            {
                int c = lines[i].IndexOf(':');
                if (c > 0) headers[lines[i].Substring(0, c).Trim().ToLowerInvariant()] = lines[i].Substring(c + 1).Trim();
            }
            return true;
        }

        private static Dictionary<string, object> Obj(params object[] kv)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }

        private static void Json(Stream s, int code, object o)
        {
            Send(s, code, "application/json; charset=utf-8", new UTF8Encoding(false).GetBytes(JsonText.Make().Serialize(o)));
        }

        private static void File(Stream s, string path)
        {
            string name = path == "/" ? "manager.html" : path == "/logo.png" ? "logo.png" : path == "/favicon.ico" ? "favicon.ico" : null;
            if (name == null) { Json(s, 404, Obj("error", "not found")); return; }
            string type = name.EndsWith(".html") ? "text/html; charset=utf-8" : name.EndsWith(".png") ? "image/png" : "image/x-icon";
            using (Stream r = Assembly.GetExecutingAssembly().GetManifestResourceStream("LpsManager." + name))
            using (MemoryStream m = new MemoryStream())
            {
                r.CopyTo(m);
                Send(s, 200, type, m.ToArray());
            }
        }

        private static void Send(Stream s, int code, string type, byte[] data)
        {
            string reason = code == 200 ? "OK" : code == 400 ? "Bad Request" : code == 403 ? "Forbidden" : code == 404 ? "Not Found" : code == 405 ? "Method Not Allowed" : "Payload Too Large";
            string head = "HTTP/1.1 " + code + " " + reason + "\r\nContent-Type: " + type + "\r\nContent-Length: " + data.Length +
                          "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            s.Write(data, 0, data.Length);
            s.Flush();
        }
    }

    /// <summary>LPS-Manager.exe: the server, the browser and an icon next to the clock (Open, Quit).
    /// LPS-Manager.exe --no-browser: the address of the page only written to the standard output.</summary>
    public static class ManagerProgram
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            ManagerServer srv = new ManagerServer(ManagerServer.NewToken(), ManagerVersion.Text, null, null);
            try { srv.Start(ManagerServer.PreferredPort); }
            catch (Exception ex)
            {
                MessageBox.Show(ManagerServer.Name + " cannot start: " + ex.Message, ManagerServer.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            NotifyIcon icon = new NotifyIcon();
            try { icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { icon.Icon = SystemIcons.Application; }
            icon.Text = ManagerServer.Name;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Open the page", null, delegate { OpenPage(srv); });
            menu.Items.Add("Quit", null, delegate { Application.Exit(); });
            icon.ContextMenuStrip = menu;
            icon.DoubleClick += delegate { OpenPage(srv); };
            icon.Visible = true;
            icon.ShowBalloonTip(8000, ManagerServer.Name, "It runs in your browser. This icon opens the page again or stops it (right-click).", ToolTipIcon.Info);
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += delegate { if (srv.QuitAsked || srv.Idle) Application.Exit(); };
            timer.Start();
            if (Array.IndexOf(args, "--no-browser") >= 0) { Console.WriteLine(srv.Url); Console.Out.Flush(); }   // only the address
            else OpenPage(srv);
            Application.Run();
            timer.Stop();
            icon.Visible = false;
            icon.Dispose();
            srv.Stop();
            return 0;
        }

        private static void OpenPage(ManagerServer srv)
        {
            try { Process.Start(new ProcessStartInfo(srv.Url) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                MessageBox.Show("Open this address in your browser:\n\n" + srv.Url + "\n\n(" + ex.Message + ")", ManagerServer.Name);
            }
        }
    }
}
