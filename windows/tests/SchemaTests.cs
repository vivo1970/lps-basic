using System;
using System.Collections.Generic;
using System.Globalization;

namespace LpsBasic.Tests
{
    /// <summary>
    /// The settings schema (linux/lpsbasic/settings-schema.json, embedded) and the parser of Windows (Config.Check)
    /// agree: the defaults, the ranges, the choices and the rules of the schema give the verdict of the parser, with
    /// the problem on the right setting. The same checks as linux/tests/test_settings_schema.py for the Python parser.
    /// </summary>
    public static partial class TestMain
    {
        private static readonly string[] CodeWords = { "bool", "number", "range", "choice", "ipv4", "invalid", "empty", "spaces", "length",
            "long", "pi-only", "not-found", "heic-not-here", "syntax", "duplicate", "unknown" };

        // A case that triggers each rule of Windows (on the default file); the problem must carry the rule's id and be
        // on one of the rule's settings.
        private static readonly Dictionary<string, string[]> RuleCases = new Dictionary<string, string[]>
        {
            { "location-needed", new[] { "Services.ftp_server", "external", "Source.location", "" } },
            { "remote-needs-external", new[] { "Source.location", "ftp://192.168.1.10/photos" } },
            { "dhcp-needs-address", new[] { "Services.dhcp_server", "builtin", "Network.server_address", "" } },
            { "ftp-port-passive", new[] { "FTP server.port", "50010" } },
            { "pool-order", new[] { "DHCP server.pool_start", "192.168.50.150", "DHCP server.pool_end", "192.168.50.120" } },
            { "pool-is-server", new[] { "Network.server_address", "192.168.50.1", "DHCP server.pool_start", "192.168.50.1" } },
            { "web-port-ftp", new[] { "Web.port", "21" } },
        };

        private static string SchemaBase() { return Config.SetValue(WebSettings.DefaultText(), "Web", "password", "secret123"); }

        private static List<Problem> ProblemsOf(string text)
        {
            List<Problem> p = new List<Problem>();
            Config.Check(text, p);
            return p;
        }

        private static string WithChanges(Dictionary<string, object> schema, params string[] kv)
        {
            Dictionary<string, object> ch = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) ch[kv[i]] = kv[i + 1];
            return SettingsSchema.Apply(SchemaBase(), ch, schema);
        }

        private static string Fmt(double n)
        {
            return n == Math.Floor(n) ? ((long)n).ToString(CultureInfo.InvariantCulture) : n.ToString("0.######", CultureInfo.InvariantCulture);
        }

        private static List<string> BadValues(Dictionary<string, object> x)
        {
            List<string> l = new List<string>();
            string t = SettingsSchema.Str(x, "type");
            if (t == "int" || t == "number")
            {
                double step = t == "int" ? 1 : 0.1;
                l.Add(Fmt(Convert.ToDouble(x["min"], CultureInfo.InvariantCulture) - step));
                l.Add(Fmt(Convert.ToDouble(x["max"], CultureInfo.InvariantCulture) + step));
                l.Add("many");
            }
            else if (t == "port") l.AddRange(new[] { "0", "65536", "port" });
            else if (t == "bool") l.Add("maybe");
            else if (t == "choice" || t == "multichoice")
            {
                l.Add("nonsense");
                if (x.ContainsKey("min_count")) l.Add("");
            }
            else if (t == "ipv4") l.AddRange(new[] { "192.168.50", "300.1.1.1" });
            else if (t == "color") l.Add("red-ish");
            else if (t == "password" && x.ContainsKey("min_len"))
            {
                l.Add(new string('x', Convert.ToInt32(x["min_len"]) - 1));
                l.Add(new string('x', Convert.ToInt32(x["max_len"]) + 1));
            }
            else if (t == "text" && x.ContainsKey("max_len")) l.Add(new string('x', Convert.ToInt32(x["max_len"]) + 1));
            return l;
        }

        private static void SchemaTests()
        {
            Dictionary<string, object> win = SettingsSchema.ForPlatform("windows");
            Dictionary<string, object> full = SettingsSchema.Load();
            HashSet<string> ruleIds = new HashSet<string>();
            foreach (object r in SettingsSchema.List(win["rules"])) ruleIds.Add(SettingsSchema.Str(SettingsSchema.Dict(r), "id"));
            HashSet<string> allRules = new HashSet<string>();
            foreach (object r in SettingsSchema.List(full["rules"])) allRules.Add(SettingsSchema.Str(SettingsSchema.Dict(r), "id"));
            string json = SettingsSchema.Json().Serialize(win);
            Check(!json.Contains("\"platforms\"") && !json.Contains("\"overrides\"") && !json.Contains("\"AccessPoint\""), "schema of Windows: no other platforms, overrides applied");
            string sec;
            Dictionary<string, object> dhcp = SettingsSchema.Setting(win, "services", "DHCP_SERVER", out sec);
            Check(dhcp != null && sec == "Services" && SettingsSchema.Str(dhcp, "default") == "external", "Windows: built-in DHCP server, default external");
            Check(SettingsSchema.Setting(win, "Display", "always_on_top", out sec) != null && SettingsSchema.Setting(win, "AccessPoint", "ssid", out sec) == null, "Windows settings only");

            // the defaults of the schema are the default file of Windows
            string text = SchemaBase();
            Dictionary<string, object> values = SettingsSchema.Values(text, win);
            foreach (string[] e in IniFile.Parse(text).Entries())
            {
                Dictionary<string, object> x = SettingsSchema.Setting(win, e[0], e[1], out sec);
                string id = e[0] + "." + e[1];
                if (x == null) { Check(false, id + " is not in the schema"); continue; }
                if (id == "Web.password") continue;               // written at the first start
                Check(SettingsSchema.Str(x, "default") == e[2], "default of " + id + ": schema " + SettingsSchema.Str(x, "default") + ", file " + e[2]);
                Check((string)values[id] == e[2], "value of " + id);
            }

            // the parser knows every setting of the schema
            string all = text;
            foreach (KeyValuePair<string, Dictionary<string, object>> s in SettingsSchema.Settings(win))
                all = Config.SetValue(all, s.Key, SettingsSchema.Str(s.Value, "key"), SettingsSchema.Str(s.Value, "default"));
            foreach (Problem p in ProblemsOf(all)) Check(p.Code != "unknown", "parser does not know: " + p.Text);

            // wrong values are errors on their setting; good values are not
            foreach (KeyValuePair<string, Dictionary<string, object>> s in SettingsSchema.Settings(win))
            {
                string key = SettingsSchema.Str(s.Value, "key"), id = s.Key + "." + key;
                foreach (string bad in BadValues(s.Value))
                {
                    if (id == "Source.extensions" && bad == "nonsense") continue;   // Windows shows any type its decoders read
                    bool found = false;
                    foreach (Problem p in ProblemsOf(WithChanges(win, id, bad)))
                        if (string.Equals(p.Section, s.Key, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)) found = true;
                    Check(found, id + " = '" + bad + "' gives no error on that setting");
                }
                List<string> goods = new List<string>();
                string t = SettingsSchema.Str(s.Value, "type");
                if (t == "choice") foreach (object o in SettingsSchema.List(s.Value["options"])) goods.Add(SettingsSchema.Str(SettingsSchema.Dict(o), "value"));
                if (t == "int" || t == "number") { goods.Add(Fmt(Convert.ToDouble(s.Value["min"], CultureInfo.InvariantCulture))); goods.Add(Fmt(Convert.ToDouble(s.Value["max"], CultureInfo.InvariantCulture))); }
                if (t == "bool") { goods.Add("true"); goods.Add("false"); }
                if (s.Value.ContainsKey("widget") && (SettingsSchema.Str(s.Value, "widget") == "select" || SettingsSchema.Str(s.Value, "widget") == "select_other"))
                    foreach (object o in SettingsSchema.List(s.Value["options"])) goods.Add(SettingsSchema.Str(SettingsSchema.Dict(o), "value"));
                foreach (string good in goods)
                    foreach (Problem p in ProblemsOf(WithChanges(win, id, good)))
                        if (string.Equals(p.Section, s.Key, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase) && !allRules.Contains(p.Code))
                            Check(false, id + " = '" + good + "': " + p.Text);
            }
            foreach (string good in new[] { "self", "none", "192.168.50.254" })
                Check(ProblemsOf(WithChanges(win, "DHCP server.router", good)).Count == 0, "router = " + good);
            List<Problem> empty = ProblemsOf(WithChanges(win, "DHCP server.router", ""));
            Check(empty.Count == 1 && empty[0].Code == "empty", "empty router is an error");

            // every rule of Windows: given by the parser, on one of its settings, not in the default file
            Check(RuleCases.Count == ruleIds.Count, "a case for every rule of Windows (" + string.Join(", ", new List<string>(ruleIds).ToArray()) + ")");
            foreach (KeyValuePair<string, string[]> rc in RuleCases)
            {
                Check(ruleIds.Contains(rc.Key), rc.Key + " is a rule of Windows in the schema");
                Dictionary<string, object> rule = null;
                foreach (object r in SettingsSchema.List(win["rules"])) if (SettingsSchema.Str(SettingsSchema.Dict(r), "id") == rc.Key) rule = SettingsSchema.Dict(r);
                List<string> fields = new List<string>();
                if (rule != null) foreach (object f in SettingsSchema.List(rule["fields"])) fields.Add(Convert.ToString(f));
                bool given = false;
                foreach (Problem p in ProblemsOf(WithChanges(win, rc.Value)))
                {
                    if (p.Code != rc.Key) continue;
                    given = true;
                    Check(fields.Contains(p.Section + "." + p.Key), rc.Key + " on " + p.Section + "." + p.Key);
                }
                Check(given, rc.Key + " given by the parser");
            }
            foreach (Problem p in ProblemsOf(text)) Check(false, "default file: " + p.Text);
            // every code is a word or a rule of the schema
            string[] samples = { "[Services]\nftp_server = maybe\ndhcp_server = builtin\n[Display]\nmonitor = 99\ntipe = 1\n[x\nnot a setting\n",
                                 "[Source]\nlocation = sftp://x\n[FTP server]\npassive_ports = 9-1\nuser = a b\n[Services]\nap_wifi = builtin\n" };
            foreach (string sample in samples)
                foreach (Problem p in ProblemsOf(sample))
                    Check(Array.IndexOf(CodeWords, p.Code) >= 0 || ruleIds.Contains(p.Code), "code " + p.Code + ": " + p.Text);

            // problems with their setting, line and code; the screen shows the same lines as before
            string broken = text.Replace("port = 21\n", "port = 0\n").Replace("type = FADE", "tipe = FADE");
            List<Problem> ps = ProblemsOf(broken);
            Problem port = ps.Find(delegate(Problem p) { return p.Section == "FTP server" && p.Key == "port"; });
            Check(port != null && port.Code == "range" && port.Level == "error" && port.Message == "= 0 must be between 1 and 65535." &&
                port.Text.StartsWith("Line " + port.Line + ": [FTP server] port = 0"), "problem of a setting");
            Problem unknown = ps.Find(delegate(Problem p) { return p.Code == "unknown"; });
            Check(unknown != null && unknown.Section == "Transition" && unknown.Key == "tipe" && unknown.Text.Contains("did you mean type?"), "unknown setting with its place");
            List<string> lines = new List<string>();
            Config.Parse(broken, lines);
            Check(lines.Count == ps.Count && lines.TrueForAll(delegate(string l) { return ps.Exists(delegate(Problem p) { return p.Text == l; }); }), "Parse lists the same lines");
            Problem syntax = ProblemsOf(text + "\nthis is not a setting\n").Find(delegate(Problem p) { return p.Code == "syntax"; });
            Check(syntax != null && syntax.Key == null, "a line that is not a setting has no setting");
            Dictionary<string, object> rep = SettingsSchema.Report(ProblemsOf(text + "\nthis is not a setting\n"), win);
            Check(SettingsSchema.Dict(SettingsSchema.List(rep["errors"])[0])["field"] == null, "report: no field for a syntax problem");
            rep = SettingsSchema.Check(broken);
            bool hinted = false;
            foreach (object o in SettingsSchema.List(rep["errors"]))
                if ((string)SettingsSchema.Dict(o)["field"] == "FTP server.port") hinted = (string)SettingsSchema.Dict(o)["hint"] == "Write a port number from 1 to 65535. Examples: 21, 2121.";
            Check(hinted, "report: field and hint of a problem");

            // hints: the same sentences as settings_schema.hint
            Func<string, string, string> hint = delegate(string s1, string k) { return SettingsSchema.Hint(SettingsSchema.Setting(win, s1, k, out sec)); };
            Check(hint("Source", "poll_interval_seconds") == "Write a number from 0.5 to 60 seconds.", "hint number: " + hint("Source", "poll_interval_seconds"));
            Check(hint("Validation", "stability_ms") == "Write a whole number from 0 to 10000 ms.", "hint int");
            Check(hint("Display", "fullscreen") == "Write true or false.", "hint bool");
            Check(hint("Web", "password") == "Write a password of 8 to 63 characters. Empty = this page is off.", "hint password: " + hint("Web", "password"));
            Check(hint("Display", "device_name").Contains("Empty = the name of this PC."), "hint with the Windows text");
            Check(hint("Transition", "random_set") == "Write at least 1 of: CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN, separated by commas.", "hint multichoice");

            // apply: comments and other lines kept, quotes for outer spaces, unknown settings refused; revision
            Dictionary<string, object> ch = new Dictionary<string, object>();
            ch["Transition.duration_ms"] = "300";
            ch["display.device_name"] = "  Hall  ";
            string applied = SettingsSchema.Apply(text, ch, win);
            Check(applied.Contains("duration_ms = 300") && applied.Contains("device_name = \"  Hall  \"") && applied.Contains("; Duration in milliseconds") &&
                Config.Parse(applied, new List<string>()).DeviceName == "Hall", "apply keeps the comments");
            bool refused = false;
            try { ch.Clear(); ch["AccessPoint.ssid"] = "x"; SettingsSchema.Apply(text, ch, win); } catch (SettingsSchema.ChangeError) { refused = true; }
            Check(refused, "apply refuses a setting of another platform");
            Check(SettingsSchema.Revision("abc") == "ba7816bf8f01cfea414140de", "revision = the start of the SHA-256 (as in Python)");
        }
    }
}
