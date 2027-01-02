using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace LpsBasic
{
    public static class AppInfo
    {
        public const string Name = "Live Photo Show Basic";
        public const string Version = "0.3.5";
        public const string Contact = "info@andreavivoda.com";
        public const string Website = "https://www.andreavivoda.com/";   // the contact address on the start screen opens it
    }

    public enum TransitionType { Cut, Fade, SlideLeft, SlideRight, SlideUp, SlideDown, Random }
    public enum LatestBy { Created, Modified, Either }
    public enum HeicOrientation { Wic, Exif, None }

    /// <summary>
    /// A problem of the settings file (the same fields as linux/lpsbasic/config.py check): Section and Key are null
    /// when the problem is not about one setting, Line is 0 when it has no line. Code is a short stable word (bool,
    /// number, range, choice, ipv4, invalid, empty, spaces, length, long, pi-only, not-found, syntax, duplicate,
    /// unknown) or the id of a rule of settings-schema.json. Message is the text after "[Section] key"; Text the whole
    /// line, as the screen shows it.
    /// </summary>
    public sealed class Problem
    {
        public string Section, Key, Code, Message, Text;
        public readonly string Raw;      // Text without "Line n: "
        public int Line;
        public string Level = "error";   // every problem blocks for now

        public Problem(int line, string section, string key, string code, string text)
        {
            Line = line;
            Section = section;
            Key = key;
            Code = code;
            string prefix = "[" + section + "] " + key + " ";
            Message = section != null && key != null && text.StartsWith(prefix) ? text.Substring(prefix.Length) : text;
            Raw = text;
            Text = (line > 0 ? "Line " + line + ": " : "") + text;
        }
    }

    /// <summary>
    /// Minimal INI reader: [sections], key = value, full-line comments with ; or #.
    /// Remembers line numbers and reports malformed lines, settings outside a section and repeated settings.
    /// </summary>
    public sealed class IniFile
    {
        private readonly Dictionary<string, Dictionary<string, string>> data =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> keyLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> sectionLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> sectionNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> keyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // every section/key the program asks for, present or not: the list of known names
        private readonly Dictionary<string, List<string>> known = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Problem> problems = new List<Problem>();
        private readonly List<string[]> entries = new List<string[]>();   // section, key, value in file order
        private readonly Dictionary<string, string> renamedKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // id -> old name used

        /// <summary>Sections renamed after 0.1.0: files written by older versions keep working.</summary>
        public static readonly Dictionary<string, string> OldSectionNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "FTP", "FTP server" }, { "DHCP", "DHCP server" }
        };

        /// <summary>Settings renamed after 0.3.0 ("section.old key" -> new key): files written by older versions keep
        /// working, and the upgrade of the settings file writes the new name.</summary>
        public static readonly Dictionary<string, string> OldKeyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Source.folder", "location" }
        };

        public static IniFile Parse(string text)
        {
            IniFile ini = new IniFile();
            string section = null;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                int no = i + 1;
                string line = lines[i].Trim();
                if (i == 0 && line.Length > 0 && line[0] == '\uFEFF') line = line.Substring(1).Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[')
                {
                    if (line[line.Length - 1] != ']')
                    {
                        ini.problems.Add(new Problem(no, null, null, "syntax", "'" + line + "' is not a valid section name (expected [Name])."));
                        section = "\u0000invalid";
                        continue;
                    }
                    section = line.Substring(1, line.Length - 2).Trim();
                    string renamed;
                    if (OldSectionNames.TryGetValue(section, out renamed)) section = renamed;
                    if (ini.sectionLines.ContainsKey(section))
                        ini.problems.Add(new Problem(no, section, null, "duplicate", "section [" + section + "] appears again (first on line " +
                            ini.sectionLines[section] + "); keep one."));
                    else
                    {
                        ini.sectionLines[section] = no;
                        ini.sectionNames[section] = section;
                    }
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    ini.problems.Add(new Problem(no, null, null, "syntax", "'" + Shorten(line) + "' is not a setting (expected name = value)."));
                    continue;
                }
                string key = line.Substring(0, eq).Trim();
                string oldKey = null, newKey;
                if (section != null && OldKeyNames.TryGetValue(section + "." + key, out newKey)) { oldKey = key; key = newKey; }
                string value = line.Substring(eq + 1).Trim();
                if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                    value = value.Substring(1, value.Length - 2);
                if (section == null)
                {
                    ini.problems.Add(new Problem(no, null, key, "syntax", "'" + key + "' is before the first [section]."));
                    continue;
                }
                if (section == "\u0000invalid") continue;
                Dictionary<string, string> sec;
                if (!ini.data.TryGetValue(section, out sec))
                {
                    sec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    ini.data[section] = sec;
                }
                string id = section + "." + key;
                if (sec.ContainsKey(key))
                {
                    string first;
                    if (oldKey == null) ini.renamedKeys.TryGetValue(id, out first); else first = oldKey;
                    ini.problems.Add(new Problem(no, section, key, "duplicate", first != null
                        ? "[" + section + "] " + key + " and its old name " + first + " are both set (lines " + ini.keyLines[id] + " and " +
                          no + "); keep only " + key + "."
                        : "[" + section + "] " + key + " appears again (first on line " + ini.keyLines[id] + "); keep one."));
                    continue;
                }
                if (oldKey != null) ini.renamedKeys[id] = oldKey;
                sec[key] = value;
                ini.entries.Add(new string[] { section, key, value });
                ini.keyLines[id] = no;
                ini.keyNames[id] = key;
            }
            return ini;
        }

        private static string Shorten(string s) { return s.Length > 40 ? s.Substring(0, 40) + "..." : s; }

        /// <summary>Sorts by line number, keeping the order of problems on the same line.</summary>
        public static void StableSort(List<Problem> list)
        {
            List<KeyValuePair<int, Problem>> keyed = new List<KeyValuePair<int, Problem>>();
            for (int i = 0; i < list.Count; i++) keyed.Add(new KeyValuePair<int, Problem>(i, list[i]));
            keyed.Sort(delegate(KeyValuePair<int, Problem> a, KeyValuePair<int, Problem> b)
            {
                int c = a.Value.Line.CompareTo(b.Value.Line);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            for (int i = 0; i < list.Count; i++) list[i] = keyed[i].Value;
        }

        public string Get(string section, string key)
        {
            List<string> keys;
            if (!known.TryGetValue(section, out keys)) { keys = new List<string>(); known[section] = keys; }
            if (!keys.Contains(key)) keys.Add(key);
            Dictionary<string, string> sec;
            string value;
            if (data.TryGetValue(section, out sec) && sec.TryGetValue(key, out value))
            {
                used.Add(section + "." + key);
                return value;
            }
            return null;
        }

        /// <summary>Every setting as { section, key, value }, in file order (old section names already renamed).</summary>
        public List<string[]> Entries() { return new List<string[]>(entries); }

        /// <summary>True when lines could not be read (broken section names, lines without '=', repeated names).</summary>
        public bool HasStructuralProblems { get { return problems.Count > 0; } }

        /// <summary>Line number of a setting, 0 if absent.</summary>
        public int Line(string section, string key)
        {
            int n;
            return keyLines.TryGetValue(section + "." + key, out n) ? n : 0;
        }

        /// <summary>Structural problems plus unknown sections and settings, each with its line number, in file order.</summary>
        public List<KeyValuePair<int, string>> Problems()
        {
            List<KeyValuePair<int, string>> result = new List<KeyValuePair<int, string>>();
            foreach (Problem p in ProblemDetails()) result.Add(new KeyValuePair<int, string>(p.Line, p.Raw));
            return result;
        }

        /// <summary>Problems() with what each one is about (code syntax, duplicate or unknown).</summary>
        public List<Problem> ProblemDetails()
        {
            List<Problem> result = new List<Problem>(problems);
            foreach (KeyValuePair<string, int> s in sectionLines)
            {
                if (known.ContainsKey(s.Key)) continue;
                result.Add(new Problem(s.Value, sectionNames[s.Key], null, "unknown", "unknown section [" + sectionNames[s.Key] + "]" +
                    Suggest(sectionNames[s.Key], new List<string>(known.Keys), "[", "]") + "."));
            }
            foreach (KeyValuePair<string, Dictionary<string, string>> s in data)
            {
                List<string> keys;
                if (!known.TryGetValue(s.Key, out keys)) continue;   // already reported as unknown section
                foreach (string k in s.Value.Keys)
                {
                    string id = s.Key + "." + k;
                    if (used.Contains(id)) continue;
                    result.Add(new Problem(keyLines[id], sectionNames[s.Key], keyNames[id], "unknown", "unknown setting '" + keyNames[id] + "' in [" +
                        sectionNames[s.Key] + "]" + Suggest(keyNames[id], keys, "", "") + "."));
                }
            }
            StableSort(result);
            return result;
        }

        private static string Suggest(string wrong, List<string> candidates, string pre, string post)
        {
            string best = null;
            int bestD = int.MaxValue;
            foreach (string c in candidates)
            {
                int d = Distance(wrong.ToLowerInvariant(), c.ToLowerInvariant());
                if (d < bestD) { bestD = d; best = c; }
            }
            if (best == null || bestD > Math.Max(2, wrong.Length / 3)) return "";
            return " (did you mean " + pre + best + post + "?)";
        }

        private static int Distance(string a, string b)
        {
            int[,] d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }
    }

    public sealed class Config
    {
        // [Source]
        public string SourceFolder = "";
        // location = ftp://host[:port]/path: the photos are downloaded from that FTP server (for example a NAS)
        public string RemoteHost = "";
        public int RemotePort = 21;
        public string RemotePath = "/";
        public string RemoteUser = "";         // "" = anonymous
        public string RemotePassword = "";
        public bool RemoteSource { get { return RemoteHost.Length > 0; } }

        /// <summary>A copy with the same values (used for the watcher of the download cache).</summary>
        public Config Clone() { return (Config)MemberwiseClone(); }

        public bool IncludeSubfolders = true;
        public List<string> Extensions = new List<string> { "jpg", "jpeg" };
        public double PollIntervalSeconds = 2;
        public bool ShowExistingAtStart = false;
        public LatestBy LatestBy = LatestBy.Either;

        // [Validation]
        public int StabilityMs = 500;
        public double MaxMegapixels = 100;

        // [Display]
        public bool Fullscreen = true;
        public int Monitor = 0;                // 0 = primary, 1..n = Windows order
        public bool AlwaysOnTop = true;
        public bool HideCursor = true;
        public Color BackgroundColor = Colors.Black;
        public int ScreenRotation = 0;         // 0, 90, 180, 270 clockwise
        public bool MatchScreenOrientation = false;
        public bool MatchRotationClockwise = true;
        public bool ScaleToScreen = true;
        public bool KeepAwake = true;
        public string StartImage = "";
        public bool ShowStatusText = true;
        public string DeviceName = "";         // "" = the name of this PC (see EffectiveDeviceName)
        public HeicOrientation HeicOrientation = HeicOrientation.Wic;
        public int WindowWidth = 1280;
        public int WindowHeight = 720;

        // [Transition]
        public TransitionType Transition = TransitionType.Fade;
        public int TransitionMs = 800;
        public List<TransitionType> RandomSet = new List<TransitionType>
        {
            TransitionType.Fade, TransitionType.SlideLeft, TransitionType.SlideRight,
            TransitionType.SlideUp, TransitionType.SlideDown
        };

        // [Services] - external = provided by other devices/programs; builtin = run by Live Photo Show Basic itself.
        // On Windows the Wi-Fi access point is always external.
        public bool BuiltinApWifi = false;
        public bool BuiltinFtpServer = false;
        public bool BuiltinDhcpServer = false;
        public int StartupTimeoutSeconds = 60;   // 0 = never show the startup problem window

        // [Network]
        public string ServerAddress = "";      // fixed IPv4 address of this PC on the access point's network; "" = any

        // [FTP server]
        public int FtpPort = 21;
        public string FtpUser = "camera";
        public string FtpPassword = "camera";
        public int FtpPassiveFirst = 50000;
        public int FtpPassiveLast = 50100;
        public int FtpMaxConnections = 8;      // FTP clients connected at the same time

        // [DHCP server]
        public string DhcpPoolStart = "";      // "" = .100 of the server's network
        public string DhcpPoolEnd = "";        // "" = .199 of the server's network
        public int DhcpLeaseMinutes = 720;
        public string DhcpRouter = "none";     // none, self, or an IPv4 address

        // [Web] settings page in the browser
        public const int MaxDeviceName = 40;

        /// <summary>[Web] password: the same on every Live Photo Show device until the user changes it; an empty value
        /// in the file means it too.</summary>
        public const string DefaultWebPassword = "livephotoshow";
        public const int MinWebPassword = 4, MaxWebPassword = 64;

        /// <summary>The smallest screen for a photo show: 720 pixels on the short side (1280 x 720, or 720 x 1280 turned).
        /// The start screen is laid out for it and larger; a smaller screen still works, with a notice.</summary>
        public const int MinScreenSide = 720;

        /// <summary>The notice for a screen (or window) smaller than MinScreenSide, in pixels; "" when it is large enough.</summary>
        public static string ScreenNotice(int width, int height)
        {
            if (Math.Min(width, height) >= MinScreenSide) return "";
            return "The screen is " + width + " x " + height + ": Live Photo Show Basic needs at least " + MinScreenSide +
                " pixels on the short side (1280 x 720 or larger); the start screen may not fit.";
        }

        /// <summary>[Display] device_name, or the name of this PC when it is empty.</summary>
        public string EffectiveDeviceName { get { return DeviceName.Length > 0 ? DeviceName : Environment.MachineName; } }

        public bool WebEditor = true;
        public int WebPort = 80;
        public string WebPassword = DefaultWebPassword;   // empty in the file = DefaultWebPassword

        /// <summary>True while the settings page still has the password that every Live Photo Show device starts with.</summary>
        public bool WebDefaultPassword { get { return WebPassword == DefaultWebPassword; } }

        /// <summary>Why a [Web] password cannot be used, or "": empty (= the default) or 4 to 64 characters of any kind
        /// (letters, accented letters, digits, symbols, spaces), but no control characters.</summary>
        public static string WebPasswordProblem(string pw)
        {
            if (string.IsNullOrEmpty(pw)) return "";
            int n = 0;
            for (int i = 0; i < pw.Length; i++) if (!char.IsLowSurrogate(pw[i])) n++;   // characters, as Python counts them
            if (n < MinWebPassword || n > MaxWebPassword) return "must be " + MinWebPassword + " to " + MaxWebPassword + " characters.";
            foreach (char ch in pw)
                if (ch < 32 || ch == 127) return "must not contain control characters (letters, digits, symbols and spaces are all right).";
            return "";
        }
        public int LowSpaceWarningMb = 2048;   // the settings page warns below this free space; 0 = never

        // [Battery] (a notebook): warnings while it runs on battery, in percent (0 = never)
        public int BatteryPageWarning = 30;
        public int BatteryScreenWarning = 15;

        // [Logging]
        public bool LogFile = true;
        public int LogLevel = 2;               // 0 error, 1 warn, 2 info

        /// <summary>
        /// Reads and checks the configuration file. Every entry of <paramref name="errors"/> is a blocking error
        /// ("Line n: ..."); the program must not run until the list is empty.
        /// </summary>
        public static Config Load(string path, List<string> errors)
        {
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception ex)
            {
                errors.Add("The file cannot be read: " + ex.Message);
                return new Config();
            }
            return Parse(text, errors);
        }

        /// <summary>Parses the text; every problem found is a blocking error, in file order ("Line n: ...").</summary>
        public static Config Parse(string text, List<string> errors)
        {
            List<Problem> problems = new List<Problem>();
            Config c = Check(text, problems);
            foreach (Problem e in problems) errors.Add(e.Text);
            return c;
        }

        /// <summary>Parses the text; every problem found, in file order, with its setting and code (the settings page
        /// shows each one next to its setting).</summary>
        public static Config Check(string text, List<Problem> problems)
        {
            IniFile ini = IniFile.Parse(text);
            Config c = new Config();
            List<Problem> p = problems;

            // ---- Source
            string folder = (ini.Get("Source", "location") ?? "").Trim();
            if (Regex.IsMatch(folder, "^[a-z][a-z0-9+.-]*://", RegexOptions.IgnoreCase))
            {
                c.SourceFolder = folder;
                ParseRemote(folder, c, ini, p);
            }
            else c.SourceFolder = Environment.ExpandEnvironmentVariables(folder);
            string ru = ini.Get("Source", "remote_user");
            if (ru != null)
            {
                if (ru.Trim().IndexOf(' ') >= 0) Add(p, ini, "Source", "remote_user", "must be one word without spaces.", "spaces");
                else c.RemoteUser = ru.Trim();
            }
            string rp = ini.Get("Source", "remote_password");
            if (rp != null) c.RemotePassword = rp;
            c.IncludeSubfolders = Bool(ini, "Source", "include_subfolders", c.IncludeSubfolders, p);
            string ext = ini.Get("Source", "extensions");
            if (ext != null)
            {
                List<string> list = new List<string>();
                foreach (string part in ext.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string e = part.Trim().TrimStart('.').ToLowerInvariant();
                    if (e.Length > 0 && !list.Contains(e)) list.Add(e);
                }
                if (list.Count > 0) c.Extensions = list;
                else Add(p, ini, "Source", "extensions", "is empty (example: jpg, jpeg, heic).", "empty");
            }
            c.PollIntervalSeconds = Dbl(ini, "Source", "poll_interval_seconds", c.PollIntervalSeconds, 0.5, 60, p);
            c.ShowExistingAtStart = Bool(ini, "Source", "show_existing_at_start", c.ShowExistingAtStart, p);
            c.LatestBy = Choice(ini, "Source", "latest_by", c.LatestBy, p,
                new string[] { "created", "modified", "either" },
                new LatestBy[] { LatestBy.Created, LatestBy.Modified, LatestBy.Either });

            // ---- Validation
            c.StabilityMs = Int(ini, "Validation", "stability_ms", c.StabilityMs, 0, 10000, p);
            c.MaxMegapixels = Dbl(ini, "Validation", "max_megapixels", c.MaxMegapixels, 1, 1000, p);

            // ---- Display
            c.Fullscreen = Bool(ini, "Display", "fullscreen", c.Fullscreen, p);
            string mon = ini.Get("Display", "monitor");
            if (mon != null && mon.Trim().ToLowerInvariant() != "primary" && mon.Trim() != "")
            {
                int m;
                if (int.TryParse(mon.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out m) && m >= 1 && m <= 16) c.Monitor = m;
                else Add(p, ini, "Display", "monitor", "= '" + mon + "' must be 'primary' or a number 1-16.", "invalid");
            }
            c.AlwaysOnTop = Bool(ini, "Display", "always_on_top", c.AlwaysOnTop, p);
            c.HideCursor = Bool(ini, "Display", "hide_cursor", c.HideCursor, p);
            string bg = ini.Get("Display", "background_color");
            if (bg != null)
            {
                try { c.BackgroundColor = (Color)ColorConverter.ConvertFromString(bg.Trim()); }
                catch (Exception) { Add(p, ini, "Display", "background_color", "= '" + bg + "' is not a colour (use #RRGGBB, e.g. #000000).", "invalid"); }
            }
            c.ScreenRotation = Choice(ini, "Display", "screen_rotation", c.ScreenRotation, p,
                new string[] { "0", "90", "180", "270" }, new int[] { 0, 90, 180, 270 });
            c.MatchScreenOrientation = Bool(ini, "Display", "match_screen_orientation", c.MatchScreenOrientation, p);
            c.MatchRotationClockwise = Choice(ini, "Display", "match_rotation", c.MatchRotationClockwise, p,
                new string[] { "cw", "ccw" }, new bool[] { true, false });
            c.ScaleToScreen = Bool(ini, "Display", "scale_to_screen", c.ScaleToScreen, p);
            c.KeepAwake = Bool(ini, "Display", "keep_awake", c.KeepAwake, p);
            c.StartImage = Environment.ExpandEnvironmentVariables((ini.Get("Display", "start_image") ?? "").Trim());
            c.ShowStatusText = Bool(ini, "Display", "show_status_text", c.ShowStatusText, p);
            string dn = ini.Get("Display", "device_name");
            if (dn != null)
            {
                c.DeviceName = dn.Trim();
                bool plain = true;
                foreach (char ch in c.DeviceName) if (char.IsControl(ch)) plain = false;
                if (c.DeviceName.Length > MaxDeviceName || !plain)
                    Add(p, ini, "Display", "device_name", "must be at most " + MaxDeviceName + " characters (letters, digits, spaces and symbols).", "long");
            }
            c.HeicOrientation = Choice(ini, "Display", "heic_orientation", c.HeicOrientation, p,
                new string[] { "wic", "exif", "none" },
                new HeicOrientation[] { HeicOrientation.Wic, HeicOrientation.Exif, HeicOrientation.None });
            c.WindowWidth = Int(ini, "Display", "window_width", c.WindowWidth, MinScreenSide, 7680, p);
            c.WindowHeight = Int(ini, "Display", "window_height", c.WindowHeight, MinScreenSide, 4320, p);

            // ---- Transition
            string tr = ini.Get("Transition", "type");
            if (tr != null)
            {
                TransitionType t;
                if (TryTransition(tr, out t)) c.Transition = t;
                else Add(p, ini, "Transition", "type", "= '" + tr + "' is not valid (CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, RANDOM).", "choice");
            }
            c.TransitionMs = Int(ini, "Transition", "duration_ms", c.TransitionMs, 0, 10000, p);
            string rs = ini.Get("Transition", "random_set");
            if (rs != null)
            {
                List<TransitionType> set = new List<TransitionType>();
                foreach (string part in rs.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    TransitionType t;
                    if (TryTransition(part, out t) && t != TransitionType.Random)
                    {
                        if (!set.Contains(t)) set.Add(t);
                    }
                    else Add(p, ini, "Transition", "random_set", "contains '" + part + "' (allowed: CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN).", "choice");
                }
                if (set.Count > 0) c.RandomSet = set;
                else if (rs.Trim().Length == 0) Add(p, ini, "Transition", "random_set", "is empty.", "empty");
            }

            // ---- Services
            // ap_wifi is optional on Windows (the access point is always external); it is still read so that
            // files written for other platforms work.
            c.BuiltinApWifi = Service(ini, "ap_wifi", p);
            if (c.BuiltinApWifi)
            {
                Add(p, ini, "Services", "ap_wifi", "= builtin is not available on Windows: use an external Wi-Fi access point (remove the line or write external).", "pi-only");
                c.BuiltinApWifi = false;
            }
            c.BuiltinFtpServer = Service(ini, "ftp_server", p);
            c.BuiltinDhcpServer = Service(ini, "dhcp_server", p);
            c.StartupTimeoutSeconds = Int(ini, "Services", "startup_timeout_seconds", c.StartupTimeoutSeconds, 0, 3600, p);
            // NTP was removed from Live Photo Show Basic: settings left in older configuration files are ignored silently.
            ini.Get("Services", "ntp_server");
            ini.Get("NTP", "port");

            // ---- Network
            c.ServerAddress = Address(ini, "Network", "server_address", "", p);

            // ---- FTP
            c.FtpPort = Int(ini, "FTP server", "port", c.FtpPort, 1, 65535, p);
            string fu = ini.Get("FTP server", "user");
            if (fu != null)
            {
                if (fu.Trim().Length > 0 && fu.Trim().IndexOf(' ') < 0) c.FtpUser = fu.Trim();
                else Add(p, ini, "FTP server", "user", "must be one word without spaces.", "spaces");
            }
            string fp = ini.Get("FTP server", "password");
            if (fp != null) c.FtpPassword = fp;
            string pr = ini.Get("FTP server", "passive_ports");
            if (pr != null)
            {
                string[] parts = pr.Split('-');
                int a, b;
                if (parts.Length == 2 && int.TryParse(parts[0].Trim(), out a) && int.TryParse(parts[1].Trim(), out b) &&
                    a >= 1024 && b <= 65535 && a <= b)
                {
                    c.FtpPassiveFirst = a;
                    c.FtpPassiveLast = b;
                }
                else Add(p, ini, "FTP server", "passive_ports", "= '" + pr + "' must look like 50000-50100 (ports 1024-65535, first <= last).", "invalid");
            }
            c.FtpMaxConnections = Int(ini, "FTP server", "max_connections", c.FtpMaxConnections, 1, 50, p);

            // ---- DHCP
            c.DhcpPoolStart = Address(ini, "DHCP server", "pool_start", "", p);
            c.DhcpPoolEnd = Address(ini, "DHCP server", "pool_end", "", p);
            c.DhcpLeaseMinutes = Int(ini, "DHCP server", "lease_minutes", c.DhcpLeaseMinutes, 5, 10080, p);
            string router = ini.Get("DHCP server", "router");
            if (router != null)
            {
                string r = router.Trim().ToLowerInvariant();
                if (r == "self" || r == "none") c.DhcpRouter = r;
                else if (r.Length == 0) Add(p, ini, "DHCP server", "router", "is empty: write none, self, or the address of the gateway.", "empty");
                else c.DhcpRouter = Address(ini, "DHCP server", "router", "none", p);
            }

            // ---- Web
            c.WebEditor = Bool(ini, "Web", "editor", c.WebEditor, p);
            c.WebPort = Int(ini, "Web", "port", c.WebPort, 1, 65535, p);
            c.LowSpaceWarningMb = Int(ini, "Web", "low_space_warning_mb", c.LowSpaceWarningMb, 0, 10000000, p);
            c.BatteryPageWarning = Int(ini, "Battery", "page_warning", c.BatteryPageWarning, 0, 100, p);
            c.BatteryScreenWarning = Int(ini, "Battery", "screen_warning", c.BatteryScreenWarning, 0, 100, p);
            string wp = ini.Get("Web", "password");
            if (wp != null)
            {
                c.WebPassword = wp.Length > 0 ? wp : DefaultWebPassword;
                string problem = WebPasswordProblem(wp);
                if (problem.Length > 0) Add(p, ini, "Web", "password", problem, "length");
            }

            // ---- Logging
            c.LogFile = Bool(ini, "Logging", "log_file", c.LogFile, p);
            c.LogLevel = Choice(ini, "Logging", "log_level", c.LogLevel, p,
                new string[] { "error", "warn", "info" }, new int[] { 0, 1, 2 });

            // ---- combinations that cannot work
            if (!c.BuiltinFtpServer && c.SourceFolder.Length == 0)
                Add(p, ini, "Source", "location", "is required with ftp_server = external (the folder where the other FTP server stores the photos).",
                    ini.Line("Services", "ftp_server"), "location-needed");
            if (c.BuiltinFtpServer && c.RemoteSource)
                Add(p, ini, "Source", "location", "= " + c.SourceFolder + " needs ftp_server = external: the photos are downloaded from that FTP server, the camera does not upload to this PC.", "remote-needs-external");
            else if (c.BuiltinFtpServer && c.SourceFolder.Length > 0 && !(c.SourceFolder.StartsWith("\\\\") || (c.SourceFolder.Length >= 3 && c.SourceFolder[1] == ':' && (c.SourceFolder[2] == '\\' || c.SourceFolder[2] == '/'))))
                Add(p, ini, "Source", "location", "= '" + c.SourceFolder + "': write the full path of the folder, for example D:\\Photos, or leave the setting empty.", "invalid");
            else if (c.BuiltinFtpServer && c.SourceFolder.Length > 0 && !Directory.Exists(c.SourceFolder))
                Add(p, ini, "Source", "location", "= '" + c.SourceFolder + "': this folder does not exist on this PC; create it first, or leave the setting empty.", "not-found");
            if (c.BuiltinDhcpServer && c.ServerAddress.Length == 0)
                Add(p, ini, "Services", "dhcp_server", "= builtin needs [Network] server_address (the fixed address of this PC on the access point's network).", "dhcp-needs-address");
            if (c.BuiltinFtpServer && c.FtpPort >= c.FtpPassiveFirst && c.FtpPort <= c.FtpPassiveLast)
                Add(p, ini, "FTP server", "port", "= " + c.FtpPort + " is inside passive_ports " + c.FtpPassiveFirst + "-" + c.FtpPassiveLast + ".", "ftp-port-passive");
            if (c.DhcpPoolStart.Length > 0 && c.DhcpPoolEnd.Length > 0 &&
                Ip4Compare(c.DhcpPoolStart, c.DhcpPoolEnd) > 0)
                Add(p, ini, "DHCP server", "pool_start", "= " + c.DhcpPoolStart + " is after pool_end = " + c.DhcpPoolEnd + ".", "pool-order");
            foreach (string k in new string[] { "pool_start", "pool_end" })
            {
                string v = k == "pool_start" ? c.DhcpPoolStart : c.DhcpPoolEnd;
                if (v.Length > 0 && v == c.ServerAddress)
                    Add(p, ini, "DHCP server", k, "= " + v + " is the address of this PC (server_address); choose other addresses.", "pool-is-server");
            }
            // without a password the settings page simply stays off (shown on the start screen): not an error
            if (c.WebEditor && c.BuiltinFtpServer && (c.WebPort == c.FtpPort || (c.WebPort >= c.FtpPassiveFirst && c.WebPort <= c.FtpPassiveLast)))
                Add(p, ini, "Web", "port", "= " + c.WebPort + " is already used by the FTP server ([FTP server] port / passive_ports).", "web-port-ftp");
            if (c.StartImage.Length > 0 && !File.Exists(c.StartImage))
                Add(p, ini, "Display", "start_image", "= '" + c.StartImage + "': file not found.", "not-found");

            p.AddRange(ini.ProblemDetails());
            IniFile.StableSort(p);
            return c;
        }

        /// <summary>Replaces "key = ..." inside [section] of an ini text (added at the end of the section when missing).</summary>
        public static string SetValue(string text, string section, string key, string value)
        {
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            List<string> lines = new List<string>(text.Replace("\r\n", "\n").Split('\n'));
            int start = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string s = lines[i].Trim();
                if (s.StartsWith("[") && s.EndsWith("]"))
                {
                    if (start >= 0) { lines.Insert(i, key + " = " + value); return string.Join(nl, lines.ToArray()); }
                    if (string.Equals(s.Substring(1, s.Length - 2).Trim(), section, StringComparison.OrdinalIgnoreCase)) start = i;
                    continue;
                }
                int eq = s.IndexOf('=');
                if (start >= 0 && eq > 0 && !s.StartsWith(";") && !s.StartsWith("#") &&
                    string.Equals(s.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = key + " = " + value;
                    return string.Join(nl, lines.ToArray());
                }
            }
            if (start < 0) return text.TrimEnd('\r', '\n') + nl + nl + "[" + section + "]" + nl + key + " = " + value + nl;
            lines.Add(key + " = " + value);
            return string.Join(nl, lines.ToArray());
        }

        /// <summary>A value as it must be written so that it reads back the same (quotes keep outer spaces).</summary>
        public static string Quoted(string value)
        {
            if (value != value.Trim() || (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"'))
                return "\"" + value + "\"";
            return value;
        }

        /// <summary>The settings file of this version (new settings, new comments, renamed sections) with every value
        /// of an older file. Settings this version does not know stay in their section, so that the check still shows
        /// them. Upgrading an up-to-date file gives the same file.</summary>
        public static string Upgrade(string oldText, string template)
        {
            IniFile old = IniFile.Parse(oldText);
            IniFile tpl = IniFile.Parse(template);
            string text = template;
            foreach (string[] e in old.Entries())
            {
                if (tpl.Get(e[0], e[1]) != e[2]) text = SetValue(text, e[0], e[1], Quoted(e[2]));
            }
            return text;
        }

        /// <summary>location = ftp://host[:port][/path]: another FTP server (for example a NAS) that receives the photos.</summary>
        private static void ParseRemote(string url, Config c, IniFile ini, List<Problem> p)
        {
            Match m = Regex.Match(url, "^([a-z][a-z0-9+.-]*)://([^/]*)(/.*)?$", RegexOptions.IgnoreCase);
            string scheme = m.Groups[1].Value.ToLowerInvariant(), hostPort = m.Groups[2].Value;
            string path = m.Groups[3].Success ? m.Groups[3].Value : "/";
            if (scheme != "ftp")
            {
                Add(p, ini, "Source", "location", "= '" + url + "': only ftp:// addresses are supported (plain FTP, as used by cameras and NAS FTP services), or a folder of this PC.", "invalid");
                return;
            }
            if (hostPort.IndexOf('@') >= 0)
            {
                Add(p, ini, "Source", "location", "= '" + url + "': write the user and the password in remote_user and remote_password, not in the address (ftp://192.168.1.10/folder).", "invalid");
                return;
            }
            string host = hostPort;
            int port = 21;
            int colon = hostPort.LastIndexOf(':');
            if (colon >= 0)
            {
                host = hostPort.Substring(0, colon);
                string pt = hostPort.Substring(colon + 1);
                if (!Regex.IsMatch(pt, "^[0-9]{1,5}$") || !int.TryParse(pt, out port) || port < 1 || port > 65535)
                {
                    Add(p, ini, "Source", "location", "= '" + url + "': the port after ':' must be a number 1-65535.", "invalid");
                    return;
                }
            }
            if (!Regex.IsMatch(host, "^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$"))
            {
                Add(p, ini, "Source", "location", "= '" + url + "': write the FTP server's address, for example ftp://192.168.1.10/photos.", "invalid");
                return;
            }
            if (Regex.IsMatch(host, "^[0-9.]+$"))
            {
                System.Net.IPAddress ip;
                if (!Regex.IsMatch(host, "^[0-9]{1,3}(\\.[0-9]{1,3}){3}$") || !System.Net.IPAddress.TryParse(host, out ip))
                {
                    Add(p, ini, "Source", "location", "= '" + url + "': '" + host + "' is not a valid IPv4 address.", "invalid");
                    return;
                }
                host = ip.ToString();
            }
            c.RemoteHost = host;
            c.RemotePort = port;
            List<string> parts = new List<string>();
            foreach (string s in path.Split('/')) if (s.Length > 0) parts.Add(s);
            c.RemotePath = "/" + string.Join("/", parts.ToArray());
        }

        private static int Ip4Compare(string a, string b)
        {
            byte[] x = System.Net.IPAddress.Parse(a).GetAddressBytes(), y = System.Net.IPAddress.Parse(b).GetAddressBytes();
            for (int i = 0; i < 4; i++) if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return 0;
        }

        private static void Add(List<Problem> p, IniFile ini, string section, string key, string text, string code)
        {
            Add(p, ini, section, key, text, 0, code);
        }

        /// <summary>A blocking problem of [section] key; code: see Problem.</summary>
        private static void Add(List<Problem> p, IniFile ini, string section, string key, string text, int fallbackLine, string code)
        {
            int line = ini.Line(section, key);
            if (line == 0) line = fallbackLine;
            p.Add(new Problem(line, section, key, code, "[" + section + "] " + key + " " + text));
        }

        public static bool TryTransition(string text, out TransitionType t)
        {
            string n = text.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');
            switch (n)
            {
                case "CUT": t = TransitionType.Cut; return true;
                case "FADE": t = TransitionType.Fade; return true;
                case "SLIDE_LEFT": t = TransitionType.SlideLeft; return true;
                case "SLIDE_RIGHT": t = TransitionType.SlideRight; return true;
                case "SLIDE_UP": t = TransitionType.SlideUp; return true;
                case "SLIDE_DOWN": t = TransitionType.SlideDown; return true;
                case "RANDOM": t = TransitionType.Random; return true;
            }
            t = TransitionType.Fade;
            return false;
        }

        private static bool Service(IniFile ini, string key, List<Problem> p)
        {
            string v = ini.Get("Services", key);
            if (v == null) return false;
            v = v.Trim().ToLowerInvariant();
            if (v == "external" || v == "") return false;
            if (v == "builtin") return true;
            Add(p, ini, "Services", key, "= '" + v + "' must be 'external' or 'builtin'.", "choice");
            return false;
        }

        /// <summary>Reads a dotted IPv4 address; "" when empty.</summary>
        private static string Address(IniFile ini, string section, string key, string def, List<Problem> p)
        {
            string v = ini.Get(section, key);
            if (v == null) return def;
            v = v.Trim();
            if (v.Length == 0) return "";
            System.Net.IPAddress ip;
            if (System.Net.IPAddress.TryParse(v, out ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                v.Split('.').Length == 4)
                return ip.ToString();
            Add(p, ini, section, key, "= '" + v + "' is not an IPv4 address like 192.168.50.1.", "ipv4");
            return def;
        }

        private static bool Bool(IniFile ini, string section, string key, bool def, List<Problem> p)
        {
            string v = ini.Get(section, key);
            if (v == null) return def;
            switch (v.Trim().ToLowerInvariant())
            {
                case "true": case "yes": case "on": case "1": return true;
                case "false": case "no": case "off": case "0": return false;
            }
            Add(p, ini, section, key, "= '" + v + "' must be true or false.", "bool");
            return def;
        }

        private static int Int(IniFile ini, string section, string key, int def, int min, int max, List<Problem> p)
        {
            string v = ini.Get(section, key);
            if (v == null) return def;
            int n;
            if (!int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            {
                Add(p, ini, section, key, "= '" + v + "' is not a whole number.", "number");
                return def;
            }
            if (n < min || n > max)
            {
                Add(p, ini, section, key, "= " + n + " must be between " + min + " and " + max + ".", "range");
                return Math.Max(min, Math.Min(max, n));
            }
            return n;
        }

        private static double Dbl(IniFile ini, string section, string key, double def, double min, double max, List<Problem> p)
        {
            string v = ini.Get(section, key);
            if (v == null) return def;
            double n;
            if (!double.TryParse(v.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out n))
            {
                Add(p, ini, section, key, "= '" + v + "' is not a number.", "number");
                return def;
            }
            if (n < min || n > max)
            {
                Add(p, ini, section, key, "= " + v.Trim() + " must be between " + min.ToString(CultureInfo.InvariantCulture) + " and " +
                    max.ToString(CultureInfo.InvariantCulture) + ".", "range");
                return Math.Max(min, Math.Min(max, n));
            }
            return n;
        }

        private static T Choice<T>(IniFile ini, string section, string key, T def, List<Problem> p, string[] names, T[] values)
        {
            string v = ini.Get(section, key);
            if (v == null) return def;
            string n = v.Trim().ToLowerInvariant();
            for (int i = 0; i < names.Length; i++)
                if (names[i] == n) return values[i];
            Add(p, ini, section, key, "= '" + v + "' is not valid (" + string.Join(", ", names) + ").", "choice");
            return def;
        }
    }
}
