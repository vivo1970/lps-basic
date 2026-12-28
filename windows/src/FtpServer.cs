using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LpsBasic
{
    /// <summary>
    /// Minimal FTP server for cameras (RFC 959 subset, passive and active mode, one user, plain FTP).
    /// Files are written to a hidden temporary name and renamed when the transfer has finished, so the
    /// watcher never sees a half-written photo under its final name.
    /// </summary>
    public sealed class FtpServer
    {
        public const string TempSuffix = ".lps-upload";
        private readonly int maxSessions;   // [FTP server] max_connections

        private readonly IPAddress bindAddress;
        private readonly int port;
        private readonly string user, password;
        private readonly int passiveFirst, passiveLast;
        private readonly string rootFull;
        private readonly Action<string, IPAddress> onUploaded;   // full path, client address
        private readonly Action<string> onEvent;                 // short human-readable event
        private readonly object gate = new object();
        private readonly List<Session> sessions = new List<Session>();
        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool stopping;
        private int nextPassive;

        public FtpServer(IPAddress bindAddress, int port, string user, string password, int passiveFirst, int passiveLast,
            string root, Action<string, IPAddress> onUploaded, Action<string> onEvent)
            : this(bindAddress, port, user, password, passiveFirst, passiveLast, root, onUploaded, onEvent, 8) { }

        public FtpServer(IPAddress bindAddress, int port, string user, string password, int passiveFirst, int passiveLast,
            string root, Action<string, IPAddress> onUploaded, Action<string> onEvent, int maxConnections)
        {
            this.maxSessions = Math.Max(1, maxConnections);
            this.bindAddress = bindAddress;
            this.port = port;
            this.user = user;
            this.password = password;
            this.passiveFirst = passiveFirst;
            this.passiveLast = passiveLast;
            this.nextPassive = passiveFirst;
            this.rootFull = Path.GetFullPath(root).TrimEnd('\\');
            this.onUploaded = onUploaded ?? delegate(string p, IPAddress a) { };
            this.onEvent = onEvent ?? delegate(string s) { };
        }

        public int Port { get { return port; } }

        /// <summary>Starts listening. Throws SocketException if the port cannot be opened.</summary>
        public void Start()
        {
            Directory.CreateDirectory(rootFull);
            listener = new TcpListener(bindAddress, port);
            listener.ExclusiveAddressUse = true;
            listener.Start();
            acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Name = "LPS-FTP";
            acceptThread.Start();
            Log.Info("FTP server listening on {0}:{1}, folder {2}", bindAddress, port, rootFull);
        }

        public void Stop()
        {
            stopping = true;
            try { if (listener != null) listener.Stop(); } catch (Exception) { }
            List<Session> copy;
            lock (gate) copy = new List<Session>(sessions);
            foreach (Session s in copy) s.Close();
        }

        private void AcceptLoop()
        {
            while (!stopping)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (Exception)
                {
                    if (stopping) return;
                    Thread.Sleep(200);
                    continue;
                }
                Session s = new Session(this, client);
                bool full;
                int count;
                lock (gate)
                {
                    count = sessions.Count;
                    full = count >= maxSessions;
                    if (!full) sessions.Add(s);
                }
                if (full)
                {
                    string from = "?";
                    try { from = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString(); } catch (Exception) { }
                    Log.Warn("FTP: connection from {0} refused: already {1} connected ([FTP server] max_connections = {2})", from, count, maxSessions);
                    onEvent("FTP connection from " + from + " refused: already " + count + " connected (max_connections)");
                    try
                    {
                        byte[] msg = Encoding.ASCII.GetBytes("421 Too many connections (at most " + maxSessions + "). Try again later.\r\n");
                        client.GetStream().Write(msg, 0, msg.Length);
                    }
                    catch (Exception) { }
                    client.Close();
                    continue;
                }
                Thread t = new Thread(s.Run);
                t.IsBackground = true;
                t.Name = "LPS-FTP-session";
                t.Start();
            }
        }

        private void Remove(Session s) { lock (gate) sessions.Remove(s); }

        private int NextPassivePort()
        {
            lock (gate)
            {
                int p = nextPassive;
                nextPassive = p >= passiveLast ? passiveFirst : p + 1;
                return p;
            }
        }

        // ------------------------------------------------------------------ path handling (public for tests)

        /// <summary>
        /// Combines the current virtual directory with a client argument and returns the normalised virtual path
        /// ("/" or "/a/b"), or null if the name is not allowed. ".." never leaves the root.
        /// </summary>
        public static string CombineVirtual(string cwd, string arg)
        {
            if (arg == null) arg = "";
            string combined = arg.StartsWith("/") || arg.StartsWith("\\") ? arg : cwd + "/" + arg;
            List<string> parts = new List<string>();
            foreach (string raw in combined.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (raw == ".") continue;
                if (raw == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
                if (raw.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || raw.IndexOf(':') >= 0) return null;
                if (raw.Trim().Length == 0 || raw.EndsWith(".") || raw.EndsWith(" ")) return null;
                parts.Add(raw);
            }
            return "/" + string.Join("/", parts.ToArray());
        }

        /// <summary>Maps a normalised virtual path to a local path inside the root, or null.</summary>
        public string ToLocal(string virtualPath)
        {
            if (virtualPath == null) return null;
            string rel = virtualPath.TrimStart('/').Replace('/', '\\');
            string full;
            try { full = Path.GetFullPath(rel.Length == 0 ? rootFull : Path.Combine(rootFull, rel)); }
            catch (Exception) { return null; }
            if (string.Equals(full, rootFull, StringComparison.OrdinalIgnoreCase)) return full;
            if (!full.StartsWith(rootFull + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            return full;
        }

        // ------------------------------------------------------------------ one control connection

        private sealed class Session
        {
            private readonly FtpServer srv;
            private readonly TcpClient ctrl;
            private readonly IPAddress clientIp;
            private readonly IPAddress localIp;
            private StreamReader reader;
            private NetworkStream stream;
            private string cwd = "/";
            private string pendingUser;
            private bool loggedIn;
            private int failedLogins;
            private TcpListener passive;
            private IPEndPoint active;
            private string renameFrom;

            public Session(FtpServer srv, TcpClient ctrl)
            {
                this.srv = srv;
                this.ctrl = ctrl;
                IPEndPoint rep = (IPEndPoint)ctrl.Client.RemoteEndPoint;
                IPEndPoint lep = (IPEndPoint)ctrl.Client.LocalEndPoint;
                clientIp = rep.Address.IsIPv4MappedToIPv6 ? rep.Address.MapToIPv4() : rep.Address;
                localIp = lep.Address.IsIPv4MappedToIPv6 ? lep.Address.MapToIPv4() : lep.Address;
            }

            public void Close()
            {
                ClosePassive();
                try { ctrl.Close(); } catch (Exception) { }
            }

            public void Run()
            {
                try
                {
                    ctrl.ReceiveTimeout = 600000;   // 10 minutes without commands
                    ctrl.SendTimeout = 30000;
                    ctrl.NoDelay = true;
                    stream = ctrl.GetStream();
                    reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024);
                    Log.Info("FTP: connection from {0}", clientIp);
                    Reply(220, AppInfo.Name + " FTP server ready.");
                    while (!srv.stopping)
                    {
                        string line = reader.ReadLine();
                        if (line == null) break;
                        if (!Handle(line)) break;
                    }
                }
                catch (Exception ex)
                {
                    if (!srv.stopping) Log.Info("FTP: connection from {0} ended ({1})", clientIp, ex.Message);
                }
                finally
                {
                    Close();
                    srv.Remove(this);
                }
            }

            private void Reply(int code, string text)
            {
                byte[] b = Encoding.UTF8.GetBytes(code.ToString(CultureInfo.InvariantCulture) + " " + text + "\r\n");
                stream.Write(b, 0, b.Length);
            }

            private void ReplyRaw(string text)
            {
                byte[] b = Encoding.UTF8.GetBytes(text);
                stream.Write(b, 0, b.Length);
            }

            /// <summary>Handles one command line; false closes the session.</summary>
            private bool Handle(string line)
            {
                string cmd = line, arg = "";
                int sp = line.IndexOf(' ');
                if (sp >= 0) { cmd = line.Substring(0, sp); arg = line.Substring(sp + 1); }
                cmd = cmd.Trim().ToUpperInvariant();

                switch (cmd)
                {
                    case "USER":
                        pendingUser = arg.Trim();
                        loggedIn = false;
                        Reply(331, "Password required.");
                        return true;
                    case "PASS":
                        if (pendingUser != null && pendingUser == srv.user && arg == srv.password)
                        {
                            loggedIn = true;
                            Log.Info("FTP: {0} logged in as {1}", clientIp, pendingUser);
                            srv.onEvent("Camera " + clientIp + " connected to FTP");
                            Reply(230, "Logged in.");
                            return true;
                        }
                        failedLogins++;
                        Log.Warn("FTP: wrong user or password from {0} (user '{1}')", clientIp, pendingUser);
                        srv.onEvent("FTP login refused from " + clientIp + " (check user and password)");
                        Thread.Sleep(1000);
                        Reply(530, "Login incorrect.");
                        return failedLogins < 5;
                    case "QUIT":
                        Reply(221, "Goodbye.");
                        return false;
                    case "NOOP":
                        Reply(200, "OK.");
                        return true;
                    case "SYST":
                        Reply(215, "UNIX Type: L8");
                        return true;
                    case "FEAT":
                        ReplyRaw("211-Features:\r\n SIZE\r\n MDTM\r\n PASV\r\n EPSV\r\n UTF8\r\n211 End\r\n");
                        return true;
                    case "OPTS":
                        Reply(200, "OK.");
                        return true;
                    case "CLNT":
                        Reply(200, "OK.");
                        return true;
                    case "AUTH":
                    case "PBSZ":
                    case "PROT":
                        Reply(502, "Encryption (FTPS) is not supported; use plain FTP.");
                        return true;
                    case "HELP":
                        Reply(214, "Live Photo Show Basic FTP server.");
                        return true;
                }

                if (!loggedIn)
                {
                    Reply(530, "Please log in with USER and PASS.");
                    return true;
                }

                switch (cmd)
                {
                    case "PWD": case "XPWD":
                        Reply(257, "\"" + cwd.Replace("\"", "\"\"") + "\" is the current directory.");
                        break;
                    case "CWD": case "XCWD":
                        ChangeDir(arg);
                        break;
                    case "CDUP": case "XCUP":
                        ChangeDir("..");
                        break;
                    case "MKD": case "XMKD":
                        MakeDir(arg);
                        break;
                    case "RMD": case "XRMD":
                        Reply(550, "Removing directories is not allowed.");
                        break;
                    case "TYPE":
                    case "MODE":
                    case "STRU":
                        Reply(200, "OK.");
                        break;
                    case "ALLO":
                        Reply(202, "No storage allocation necessary.");
                        break;
                    case "PASV":
                        EnterPassive(false);
                        break;
                    case "EPSV":
                        if (arg.Trim().ToUpperInvariant() == "ALL") Reply(200, "OK.");
                        else EnterPassive(true);
                        break;
                    case "PORT":
                        SetActive(ParsePort(arg));
                        break;
                    case "EPRT":
                        SetActive(ParseEprt(arg));
                        break;
                    case "LIST":
                    case "NLST":
                        List(arg, cmd == "NLST");
                        break;
                    case "STOR":
                        Store(arg);
                        break;
                    case "RETR":
                        Retrieve(arg);
                        break;
                    case "SIZE":
                    {
                        string p = Local(arg);
                        if (p != null && File.Exists(p)) Reply(213, new FileInfo(p).Length.ToString(CultureInfo.InvariantCulture));
                        else Reply(550, "File not found.");
                        break;
                    }
                    case "MDTM":
                    {
                        string p = Local(arg);
                        if (p != null && File.Exists(p))
                            Reply(213, File.GetLastWriteTimeUtc(p).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture));
                        else Reply(550, "File not found.");
                        break;
                    }
                    case "DELE":
                    {
                        string p = Local(arg);
                        if (p != null && File.Exists(p))
                        {
                            try { File.Delete(p); Reply(250, "Deleted."); }
                            catch (Exception ex) { Reply(550, "Cannot delete: " + ex.Message); }
                        }
                        else Reply(550, "File not found.");
                        break;
                    }
                    case "RNFR":
                    {
                        string p = Local(arg);
                        if (p != null && (File.Exists(p) || Directory.Exists(p))) { renameFrom = p; Reply(350, "Ready for RNTO."); }
                        else Reply(550, "File not found.");
                        break;
                    }
                    case "RNTO":
                    {
                        string p = Local(arg);
                        if (renameFrom == null) Reply(503, "RNFR first.");
                        else if (p == null) Reply(553, "Name not allowed.");
                        else
                        {
                            try
                            {
                                if (File.Exists(renameFrom))
                                {
                                    if (File.Exists(p)) File.Delete(p);
                                    File.Move(renameFrom, p);
                                    Reply(250, "Renamed.");
                                    srv.onUploaded(p, clientIp);
                                }
                                else { Directory.Move(renameFrom, p); Reply(250, "Renamed."); }
                            }
                            catch (Exception ex) { Reply(550, "Cannot rename: " + ex.Message); }
                        }
                        renameFrom = null;
                        break;
                    }
                    case "ABOR":
                        ClosePassive();
                        Reply(226, "No transfer in progress.");
                        break;
                    case "STAT":
                        Reply(211, AppInfo.Name + " FTP server, logged in as " + srv.user + ".");
                        break;
                    case "REST":
                        Reply(502, "Restart is not supported.");
                        break;
                    default:
                        Reply(502, "Command not implemented.");
                        break;
                }
                return true;
            }

            private string Local(string arg)
            {
                return srv.ToLocal(CombineVirtual(cwd, arg.Trim()));
            }

            private void ChangeDir(string arg)
            {
                string v = CombineVirtual(cwd, arg.Trim());
                string p = srv.ToLocal(v);
                if (p != null && Directory.Exists(p)) { cwd = v; Reply(250, "Directory changed to " + v); }
                else Reply(550, "Directory not found.");
            }

            private void MakeDir(string arg)
            {
                string v = CombineVirtual(cwd, arg.Trim());
                string p = srv.ToLocal(v);
                if (p == null || v == "/") { Reply(553, "Name not allowed."); return; }
                try
                {
                    // An existing directory is accepted too: cameras often create their folder before every upload.
                    Directory.CreateDirectory(p);
                    Reply(257, "\"" + v.Replace("\"", "\"\"") + "\" created.");
                }
                catch (Exception ex) { Reply(550, "Cannot create directory: " + ex.Message); }
            }

            // ---- data connections

            private void ClosePassive()
            {
                TcpListener l = passive;
                passive = null;
                if (l != null) { try { l.Stop(); } catch (Exception) { } }
            }

            private void EnterPassive(bool extended)
            {
                ClosePassive();
                active = null;
                if (localIp.AddressFamily != AddressFamily.InterNetwork && !extended)
                {
                    Reply(522, "Use EPSV.");
                    return;
                }
                int count = srv.passiveLast - srv.passiveFirst + 1;
                for (int i = 0; i < count; i++)
                {
                    int p = srv.NextPassivePort();
                    TcpListener l = new TcpListener(localIp, p);
                    try
                    {
                        l.ExclusiveAddressUse = true;
                        l.Start(1);
                    }
                    catch (SocketException) { continue; }
                    passive = l;
                    if (extended) Reply(229, "Entering Extended Passive Mode (|||" + p + "|)");
                    else
                    {
                        byte[] a = localIp.GetAddressBytes();
                        Reply(227, string.Format(CultureInfo.InvariantCulture, "Entering Passive Mode ({0},{1},{2},{3},{4},{5})",
                            a[0], a[1], a[2], a[3], p >> 8, p & 255));
                    }
                    return;
                }
                Reply(425, "No free passive port.");
            }

            private static IPEndPoint ParsePort(string arg)
            {
                string[] n = arg.Trim().Split(',');
                if (n.Length != 6) return null;
                byte[] b = new byte[6];
                for (int i = 0; i < 6; i++)
                    if (!byte.TryParse(n[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out b[i])) return null;
                return new IPEndPoint(new IPAddress(new byte[] { b[0], b[1], b[2], b[3] }), b[4] * 256 + b[5]);
            }

            private static IPEndPoint ParseEprt(string arg)
            {
                // EPRT |1|132.235.1.2|6275|
                string a = arg.Trim();
                if (a.Length < 7) return null;
                string[] f = a.Split(a[0]);
                if (f.Length < 5) return null;
                IPAddress ip;
                int port;
                if (!IPAddress.TryParse(f[2], out ip) || !int.TryParse(f[3], out port) || port < 1 || port > 65535) return null;
                return new IPEndPoint(ip, port);
            }

            private void SetActive(IPEndPoint ep)
            {
                ClosePassive();
                IPAddress a = ep == null ? null : (ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address);
                // only to the client itself (no "FTP bounce" to third parties)
                if (ep == null || !a.Equals(clientIp) || ep.Port < 1024)
                {
                    active = null;
                    Reply(501, "Bad address.");
                    return;
                }
                active = new IPEndPoint(a, ep.Port);
                Reply(200, "PORT command successful.");
            }

            /// <summary>Opens the data connection prepared by PASV/EPSV or PORT/EPRT; null (and an error reply) on failure.</summary>
            private TcpClient OpenData()
            {
                try
                {
                    if (passive != null)
                    {
                        TcpListener l = passive;
                        passive = null;
                        try
                        {
                            if (!l.Server.Poll(20000000, SelectMode.SelectRead)) { Reply(425, "No data connection."); return null; }
                            TcpClient d = l.AcceptTcpClient();
                            IPAddress from = ((IPEndPoint)d.Client.RemoteEndPoint).Address;
                            if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
                            if (!from.Equals(clientIp)) { d.Close(); Reply(425, "Data connection from another address refused."); return null; }
                            return d;
                        }
                        finally { try { l.Stop(); } catch (Exception) { } }
                    }
                    if (active != null)
                    {
                        TcpClient d = new TcpClient(active.AddressFamily);
                        IAsyncResult ar = d.BeginConnect(active.Address, active.Port, null, null);
                        if (!ar.AsyncWaitHandle.WaitOne(15000)) { d.Close(); Reply(425, "Cannot open data connection."); return null; }
                        d.EndConnect(ar);
                        active = null;
                        return d;
                    }
                    Reply(425, "Use PASV or PORT first.");
                    return null;
                }
                catch (Exception ex)
                {
                    Reply(425, "Cannot open data connection: " + ex.Message);
                    return null;
                }
            }

            private void List(string arg, bool namesOnly)
            {
                // ignore "ls" style options such as -la
                string a = arg.Trim();
                while (a.StartsWith("-"))
                {
                    int sp = a.IndexOf(' ');
                    a = sp < 0 ? "" : a.Substring(sp + 1).Trim();
                }
                string p = Local(a);
                if (p == null || (!Directory.Exists(p) && !File.Exists(p))) { Reply(550, "Not found."); return; }

                StringBuilder sb = new StringBuilder();
                if (File.Exists(p)) AppendEntry(sb, new FileInfo(p), namesOnly);
                else
                {
                    DirectoryInfo di = new DirectoryInfo(p);
                    foreach (DirectoryInfo d in di.GetDirectories()) AppendEntry(sb, d, namesOnly);
                    foreach (FileInfo f in di.GetFiles())
                        if (!f.Name.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase)) AppendEntry(sb, f, namesOnly);
                }
                Reply(150, "Here comes the listing.");
                TcpClient d2 = OpenData();
                if (d2 == null) return;
                try
                {
                    using (NetworkStream ds = d2.GetStream())
                    {
                        byte[] b = Encoding.UTF8.GetBytes(sb.ToString());
                        ds.Write(b, 0, b.Length);
                    }
                    Reply(226, "Listing sent.");
                }
                catch (Exception ex) { Reply(426, "Listing aborted: " + ex.Message); }
                finally { d2.Close(); }
            }

            private static void AppendEntry(StringBuilder sb, FileSystemInfo fi, bool namesOnly)
            {
                if (namesOnly) { sb.Append(fi.Name).Append("\r\n"); return; }
                bool dir = fi is DirectoryInfo;
                long size = dir ? 0 : ((FileInfo)fi).Length;
                DateTime t = fi.LastWriteTime;
                string date = (DateTime.Now - t).TotalDays > 180
                    ? t.ToString("MMM dd  yyyy", CultureInfo.InvariantCulture)
                    : t.ToString("MMM dd HH:mm", CultureInfo.InvariantCulture);
                sb.Append(dir ? "drwxr-xr-x" : "-rw-r--r--").Append(" 1 lps lps ")
                  .Append(size.ToString(CultureInfo.InvariantCulture).PadLeft(12)).Append(' ')
                  .Append(date).Append(' ').Append(fi.Name).Append("\r\n");
            }

            private void Store(string arg)
            {
                string v = CombineVirtual(cwd, arg.Trim());
                string target = srv.ToLocal(v);
                if (target == null || v == "/" || target.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    Reply(553, "File name not allowed.");
                    return;
                }
                string dir = Path.GetDirectoryName(target);
                if (!Directory.Exists(dir)) { Reply(550, "Directory not found."); return; }
                string temp = Path.Combine(dir, "." + Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + TempSuffix);

                Reply(150, "Ready to receive " + Path.GetFileName(target) + ".");
                TcpClient d = OpenData();
                if (d == null) return;
                long total = 0;
                DateTime started = DateTime.UtcNow;
                bool ok = false;
                try
                {
                    d.ReceiveTimeout = 60000;   // a camera that disappears mid-transfer
                    d.ReceiveBufferSize = 256 * 1024;
                    using (NetworkStream ds = d.GetStream())
                    using (FileStream fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024))
                    {
                        try { File.SetAttributes(temp, FileAttributes.Hidden); } catch (Exception) { }
                        byte[] buf = new byte[256 * 1024];
                        int n;
                        while ((n = ds.Read(buf, 0, buf.Length)) > 0)
                        {
                            fs.Write(buf, 0, n);
                            total += n;
                            if (srv.stopping) throw new IOException("server stopping");
                        }
                        fs.Flush(true);
                    }
                    if (File.Exists(target)) File.Delete(target);
                    File.Move(temp, target);
                    try { File.SetAttributes(target, FileAttributes.Normal); } catch (Exception) { }
                    ok = true;
                }
                catch (Exception ex)
                {
                    Log.Warn("FTP: upload of {0} from {1} failed after {2} bytes: {3}", v, clientIp, total, ex.Message);
                    srv.onEvent("Upload of " + Path.GetFileName(target) + " failed");
                }
                finally
                {
                    d.Close();
                    if (!ok) { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { } }
                }

                if (!ok) { Reply(426, "Transfer aborted."); return; }
                double secs = Math.Max(0.001, (DateTime.UtcNow - started).TotalSeconds);
                Log.Info("FTP: received {0} ({1:F1} MB in {2:F1} s, {3:F1} MB/s) from {4}",
                    v, total / 1048576.0, secs, total / 1048576.0 / secs, clientIp);
                Reply(226, "Transfer complete.");
                srv.onUploaded(target, clientIp);
            }

            private void Retrieve(string arg)
            {
                string p = Local(arg);
                if (p == null || !File.Exists(p)) { Reply(550, "File not found."); return; }
                Reply(150, "Sending " + Path.GetFileName(p) + ".");
                TcpClient d = OpenData();
                if (d == null) return;
                try
                {
                    using (NetworkStream ds = d.GetStream())
                    using (FileStream fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        fs.CopyTo(ds, 256 * 1024);
                    Reply(226, "Transfer complete.");
                }
                catch (Exception ex) { Reply(426, "Transfer aborted: " + ex.Message); }
                finally { d.Close(); }
            }
        }
    }
}
