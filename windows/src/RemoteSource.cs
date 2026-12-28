using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;

namespace LpsBasic
{
    /// <summary>
    /// Photos from another FTP server (folder = ftp://host/path), for example a NAS that receives the camera's uploads.
    /// One thread logs in, lists the folder every poll_interval_seconds and downloads only the newest new or changed
    /// photo into a local cache folder. The photo is checked (complete JPEG/HEIC) before it gets its real name there,
    /// so the normal watcher, which shows it, never sees a partial download. Same rules as the folder watcher: no
    /// queue, only the newest photo counts, photos already on the server at start are ignored unless
    /// show_existing_at_start = true. Nothing is changed or deleted on the server. Same logic as linux/lpsbasic/remote.py.
    /// </summary>
    public sealed class RemoteSource
    {
        private const int RetryMs = 5000;
        private const int LoginRetryMs = 60000;     // NAS systems block an address after repeated wrong passwords
        private const int TimeoutMs = 15000;
        private const int MaxDepth = 8;
        private const int MaxTriesPerPoll = 3;
        private const long MaxFileBytes = 400L * 1024 * 1024;
        public const string TempSuffix = ".lps-part";
        public static int KeepInCache = 10;         // downloaded photos kept in the cache folder (the newest ones)

        public sealed class RemoteFile
        {
            public string Path, Name;
            public long Size, Stamp;               // Stamp: seconds, only compared with stamps of the same server
            public string Key { get { return Size.ToString(CultureInfo.InvariantCulture) + "/" + Stamp.ToString(CultureInfo.InvariantCulture); } }
        }

        private sealed class LoginRefusedException : Exception { public LoginRefusedException(string m) : base(m) { } }
        private sealed class FolderNotFoundException : Exception { public FolderNotFoundException(string m) : base(m) { } }

        private readonly Config cfg;
        private readonly string cache;
        private readonly Action<string> onDownloaded;
        private readonly Action onChanged;
        private readonly object gate = new object();
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly Dictionary<string, string> seen = new Dictionary<string, string>();    // path -> key handled
        private readonly Dictionary<string, string> tried = new Dictionary<string, string>();   // path -> key not complete yet
        private Thread thread;
        private FtpClient ftp;
        private bool baselineDone, connected;
        private string problem = "";
        private int count, shownCount = -1;

        public RemoteSource(Config cfg, string cacheFolder, Action<string> onDownloaded, Action onChanged)
        {
            this.cfg = cfg;
            this.cache = cacheFolder;
            this.onDownloaded = onDownloaded ?? delegate(string p) { };
            this.onChanged = onChanged ?? delegate { };
            baselineDone = cfg.ShowExistingAtStart;
        }

        public static string DefaultCacheFolder()
        {
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LPS-Basic", "remote-cache");
        }

        public string Cache { get { return cache; } }

        public string Url
        {
            get { return "ftp://" + cfg.RemoteHost + (cfg.RemotePort == 21 ? "" : ":" + cfg.RemotePort) + cfg.RemotePath; }
        }

        /// <summary>Creates the cache folder and empties it (a new run starts without old photos).</summary>
        public void PrepareCache()
        {
            Directory.CreateDirectory(cache);
            foreach (string f in Directory.GetFiles(cache))
            {
                try { File.Delete(f); } catch (Exception) { }
            }
        }

        public void Start()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "LPS-Remote";
            thread.Start();
        }

        public void Stop()
        {
            stop.Set();
            FtpClient f = ftp;
            if (f != null) f.Dispose();    // wakes a thread that waits for the server
            Thread t = thread;
            if (t != null && t.IsAlive && Thread.CurrentThread != t) t.Join(5000);
            Close();
        }

        private void Run()
        {
            Log.Info("Photos from the FTP server {0} (user {1}), cache {2}", Url, cfg.RemoteUser.Length > 0 ? cfg.RemoteUser : "anonymous", cache);
            while (!stop.WaitOne(0))
            {
                int wait = (int)(cfg.PollIntervalSeconds * 1000);
                try
                {
                    if (ftp == null) Connect();
                    Poll();
                }
                catch (Exception ex)
                {
                    Close();
                    if (stop.WaitOne(0)) break;
                    bool expected = ex is IOException || ex is SocketException || ex is TimeoutException || ex is FtpReplyException ||
                                    ex is LoginRefusedException || ex is FolderNotFoundException;
                    if (!expected) Log.Error("FTP server {0}: {1}", Url, ex);
                    SetState(false, "FTP server " + Url + ": " + Describe(ex), -1);
                    wait = Math.Max(wait, ex is LoginRefusedException ? LoginRetryMs : RetryMs);
                }
                if (stop.WaitOne(wait)) break;
            }
            Close();
        }

        public void Connect()
        {
            FtpClient f = new FtpClient();
            try
            {
                f.Connect(cfg.RemoteHost, cfg.RemotePort, TimeoutMs);
                string answer;
                string user = cfg.RemoteUser.Length > 0 ? cfg.RemoteUser : "anonymous";
                if (!f.Login(user, cfg.RemoteUser.Length > 0 ? cfg.RemotePassword : "anonymous@", out answer))
                    throw new LoginRefusedException("login refused for user '" + user + "' (" + answer.Trim() +
                        "): check remote_user and remote_password in [Source]");
                if (!f.ChangeFolder(cfg.RemotePath))
                    throw new FolderNotFoundException("folder " + cfg.RemotePath + " not found (or not allowed) on the server");
            }
            catch (Exception)
            {
                f.Dispose();
                throw;
            }
            ftp = f;
            Log.Info("FTP server {0}: logged in ({1})", Url, f.Mlsd ? "MLSD" : "LIST");
        }

        public FtpClient Client { get { return ftp; } }   // tests

        private void Close()
        {
            FtpClient f = ftp;
            ftp = null;
            if (f != null) f.Dispose();
        }

        public static string Describe(Exception ex)
        {
            if (ex is LoginRefusedException || ex is FolderNotFoundException) return ex.Message;
            SocketException se = ex as SocketException;
            if (se != null)
            {
                switch (se.SocketErrorCode)
                {
                    case SocketError.ConnectionRefused: return "connection refused (is the FTP service of that device switched on? check the port)";
                    case SocketError.HostNotFound: case SocketError.NoData: return "unknown server name (check the address in [Source] location)";
                    case SocketError.TimedOut: return "no answer (check the address in [Source] location and that this PC is on the same network)";
                    case SocketError.HostUnreachable: case SocketError.NetworkUnreachable: return "not reachable from this PC's network";
                }
                return se.Message;
            }
            if (ex is TimeoutException) return "no answer (check the address in [Source] location and that this PC is on the same network)";
            if (ex is FtpReplyException) return "the server answered: " + ex.Message.Trim();
            IOException io = ex as IOException;
            if (io != null && io.InnerException is SocketException) return Describe(io.InnerException);
            return ex.Message;
        }

        // ------------------------------------------------------------------ one pass (public for tests)

        /// <summary>Lists the folder and downloads the newest new photo. Returns its local path, or null.</summary>
        public string Poll()
        {
            List<RemoteFile> files = ListAll();
            SetState(true, "", files.Count);
            if (!baselineDone)
            {
                foreach (RemoteFile f in files) seen[f.Path] = f.Key;
                baselineDone = true;
                Log.Info("FTP server {0}: {1} existing photo(s) ignored.", Url, files.Count);
                return null;
            }
            HashSet<string> present = new HashSet<string>();
            foreach (RemoteFile f in files) present.Add(f.Path);
            foreach (Dictionary<string, string> d in new Dictionary<string, string>[] { seen, tried })
                foreach (string k in new List<string>(d.Keys)) if (!present.Contains(k)) d.Remove(k);

            List<RemoteFile> fresh = new List<RemoteFile>();
            foreach (RemoteFile f in files)
            {
                string k;
                if (f.Size > 0 && !(seen.TryGetValue(f.Path, out k) && k == f.Key)) fresh.Add(f);
            }
            fresh.Sort(delegate(RemoteFile a, RemoteFile b)
            {
                int c = b.Stamp.CompareTo(a.Stamp);
                return c != 0 ? c : string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
            });

            for (int i = 0; i < fresh.Count && i < MaxTriesPerPoll; i++)
            {
                if (stop.WaitOne(0)) return null;
                RemoteFile f = fresh[i];
                if (f.Size > MaxFileBytes)
                {
                    seen[f.Path] = f.Key;
                    Log.Warn("FTP server: {0} is too large ({1} MB), skipped", f.Path, f.Size / (1024 * 1024));
                    continue;
                }
                Stopwatch sw = Stopwatch.StartNew();
                byte[] data = ftp.Download(f.Path, MaxFileBytes);
                ValidationResult r = ImageValidation.Validate(data, data.Length);
                if (r.Verdict == Verdict.Ok)
                {
                    for (int j = i; j < fresh.Count; j++) seen[fresh[j].Path] = fresh[j].Key;
                    string path = Store(f.Name, data);
                    Log.Info("FTP server: downloaded {0} ({1} KB, {2} ms)", f.Path, data.Length / 1024, sw.ElapsedMilliseconds);
                    onDownloaded(path);
                    return path;
                }
                string before;
                if (r.Verdict == Verdict.Invalid)
                {
                    seen[f.Path] = f.Key;
                    Log.Warn("FTP server: {0} is not a photo that can be shown: {1}", f.Path, r.Reason);
                }
                else if (tried.TryGetValue(f.Path, out before) && before == f.Key)
                {
                    // the same size and time twice, still not complete: a broken file; tried again if it changes
                    seen[f.Path] = f.Key;
                    Log.Warn("FTP server: {0} is incomplete ({1}); waiting for a new version", f.Path, r.Reason);
                }
                else
                {
                    tried[f.Path] = f.Key;
                    Log.Info("FTP server: {0} not complete yet ({1}); will retry", f.Path, r.Reason);
                }
            }
            return null;
        }

        private List<RemoteFile> ListAll()
        {
            List<RemoteFile> result = new List<RemoteFile>();
            Stack<KeyValuePair<string, int>> stack = new Stack<KeyValuePair<string, int>>();
            stack.Push(new KeyValuePair<string, int>(cfg.RemotePath, 0));
            while (stack.Count > 0)
            {
                KeyValuePair<string, int> top = stack.Pop();
                foreach (Entry e in List(top.Key))
                {
                    string path = top.Key.TrimEnd('/') + "/" + e.Name;
                    if (e.IsDir)
                    {
                        if (cfg.IncludeSubfolders && top.Value < MaxDepth && !SkippedFolder(e.Name))
                            stack.Push(new KeyValuePair<string, int>(path, top.Value + 1));
                        continue;
                    }
                    if (e.Name.StartsWith(".")) continue;   // hidden files, often uploads in progress
                    string ext = System.IO.Path.GetExtension(e.Name);
                    if (ext.Length < 2 || !cfg.Extensions.Contains(ext.Substring(1).ToLowerInvariant())) continue;
                    RemoteFile rf = new RemoteFile();
                    rf.Path = path; rf.Name = e.Name; rf.Size = e.Size; rf.Stamp = e.Stamp;
                    result.Add(rf);
                }
            }
            return result;
        }

        public sealed class Entry
        {
            public string Name;
            public bool IsDir;
            public long Size, Stamp;
        }

        private List<Entry> List(string folder)
        {
            List<Entry> entries = new List<Entry>();
            if (ftp.Mlsd)
            {
                foreach (string line in ftp.ListLines("MLSD " + folder))
                {
                    Entry e = ParseMlsdLine(line);
                    if (e != null) entries.Add(e);
                }
                return entries;
            }
            if (!ftp.ChangeFolder(folder))
            {
                if (folder == cfg.RemotePath) throw new FolderNotFoundException("folder " + folder + " not found (or not allowed) on the server");
                return entries;
            }
            DateTime now = DateTime.Now;
            foreach (string line in ftp.ListLines("LIST"))
            {
                Entry e = ParseListLine(line, now);
                if (e != null && e.Name != "." && e.Name != "..") entries.Add(e);
            }
            return entries;
        }

        // ------------------------------------------------------------------ listings (public for tests)

        private static readonly string[] Months = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
        private static readonly Regex UnixList = new Regex(
            @"^([-dlcbps])\S{9}\S*\s+\d+\s+(?:\S+\s+){1,2}?(\d+)\s+([A-Za-z]{3})\s+(\d{1,2})\s+(\d{1,2}:\d{2}|\d{4})\s+(.+)$");
        private static readonly Regex DosList = new Regex(
            @"^(\d{2})-(\d{2})-(\d{2}|\d{4})\s+(\d{1,2}):(\d{2})\s*([AaPp][Mm])?\s+(<DIR>|\d+)\s+(.+)$");
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1);

        private static long Seconds(DateTime d) { return (long)(d - Epoch).TotalSeconds; }

        /// <summary>One MLSD line ("type=file;size=123;modify=20261206001539; name"), or null (folders . and .., links).</summary>
        public static Entry ParseMlsdLine(string line)
        {
            int sp = line.IndexOf(' ');
            if (sp < 0) return null;
            string name = line.Substring(sp + 1);
            string type = "", size = "0", modify = "";
            foreach (string fact in line.Substring(0, sp).Split(';'))
            {
                int eq = fact.IndexOf('=');
                if (eq < 0) continue;
                string k = fact.Substring(0, eq).ToLowerInvariant(), v = fact.Substring(eq + 1);
                if (k == "type") type = v.ToLowerInvariant();
                else if (k == "size") size = v;
                else if (k == "modify") modify = v;
            }
            if ((type != "file" && type != "dir") || name.IndexOf('/') >= 0) return null;
            Entry e = new Entry();
            e.Name = name;
            e.IsDir = type == "dir";
            long n;
            e.Size = long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out n) ? n : 0;
            DateTime d;
            e.Stamp = modify.Length >= 14 && DateTime.TryParseExact(modify.Substring(0, 14), "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? Seconds(d) : 0;
            return e;
        }

        /// <summary>One line of a LIST answer (Unix or DOS style), or null. Minute resolution, server's local time.</summary>
        public static Entry ParseListLine(string line, DateTime now)
        {
            Match m = UnixList.Match(line);
            if (m.Success)
            {
                string kind = m.Groups[1].Value;
                int month = Array.IndexOf(Months, m.Groups[3].Value.ToLowerInvariant()) + 1;
                if ((kind != "-" && kind != "d") || month == 0) return null;
                string tod = m.Groups[5].Value;
                DateTime d;
                try
                {
                    int day = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                    if (tod.IndexOf(':') >= 0)
                    {
                        string[] hm = tod.Split(':');
                        d = new DateTime(now.Year, month, day, int.Parse(hm[0], CultureInfo.InvariantCulture), int.Parse(hm[1], CultureInfo.InvariantCulture), 0);
                        if (d > now.AddDays(1)) d = d.AddYears(-1);   // "Dec 31 23:59" seen in January: last year
                    }
                    else d = new DateTime(int.Parse(tod, CultureInfo.InvariantCulture), month, day);
                }
                catch (ArgumentOutOfRangeException) { return null; }
                Entry e = new Entry();
                e.Name = m.Groups[6].Value;
                e.IsDir = kind == "d";
                e.Size = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                e.Stamp = Seconds(d);
                return e;
            }
            m = DosList.Match(line);
            if (m.Success)
            {
                int year = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (year < 100) year += year < 70 ? 2000 : 1900;
                int hour = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                string ampm = m.Groups[6].Value.ToLowerInvariant();
                if (ampm.Length > 0) hour = hour % 12 + (ampm == "pm" ? 12 : 0);
                DateTime d;
                try
                {
                    d = new DateTime(year, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                        hour, int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture), 0);
                }
                catch (ArgumentOutOfRangeException) { return null; }
                Entry e = new Entry();
                e.Name = m.Groups[8].Value;
                e.IsDir = m.Groups[7].Value == "<DIR>";
                e.Size = e.IsDir ? 0 : long.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture);
                e.Stamp = Seconds(d);
                return e;
            }
            return null;
        }

        /// <summary>Hidden folders and the recycle bins of NAS systems (QNAP @Recycle, Synology #recycle, @eaDir).</summary>
        public static bool SkippedFolder(string name)
        {
            if (name.StartsWith(".") || name.StartsWith("@") || name.StartsWith("#")) return true;
            string n = name.ToLowerInvariant();
            return n == "$recycle.bin" || n == "lost+found";
        }

        // ------------------------------------------------------------------ cache

        /// <summary>Writes a checked photo into the cache: temporary name, then its real name.</summary>
        private string Store(string name, byte[] data)
        {
            name = System.IO.Path.GetFileName(name.Replace('/', '\\'));
            if (name.Length == 0 || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) name = "photo.jpg";
            string target = System.IO.Path.Combine(cache, name);
            string temp = System.IO.Path.Combine(cache, "." + name + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + TempSuffix);
            File.WriteAllBytes(temp, data);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
            PruneCache();
            return target;
        }

        private void PruneCache()
        {
            try
            {
                List<FileInfo> files = new List<FileInfo>();
                foreach (FileInfo fi in new DirectoryInfo(cache).GetFiles())
                    if (!fi.Name.StartsWith(".")) files.Add(fi);
                files.Sort(delegate(FileInfo a, FileInfo b) { return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc); });
                for (int i = KeepInCache; i < files.Count; i++)
                {
                    try { files[i].Delete(); } catch (Exception) { }
                }
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------ start screen

        private void SetState(bool isConnected, string newProblem, int newCount)
        {
            bool changed;
            lock (gate)
            {
                changed = isConnected != connected || newProblem != problem || (newCount >= 0 && newCount != shownCount);
                connected = isConnected;
                problem = newProblem;
                if (newCount >= 0) { count = newCount; shownCount = newCount; }
            }
            if (changed)
            {
                if (newProblem.Length > 0) Log.Warn(newProblem);
                onChanged();
            }
        }

        public List<string> Problems()
        {
            List<string> list = new List<string>();
            lock (gate) if (problem.Length > 0) list.Add(problem);
            return list;
        }

        public List<string> StatusLines()
        {
            List<string> list = new List<string>();
            lock (gate)
            {
                if (problem.Length > 0) list.Add(problem);
                else if (!connected) list.Add("Connecting to the FTP server " + Url + " ...");
                else list.Add("Photos from the FTP server " + Url + " (user " + (cfg.RemoteUser.Length > 0 ? cfg.RemoteUser : "anonymous") +
                    "): connected, " + count + " photo" + (count == 1 ? "" : "s") + " in the folder");
            }
            return list;
        }
    }
}
