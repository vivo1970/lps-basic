using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace LpsBasic
{
    /// <summary>
    /// The settings schema (linux/lpsbasic/settings-schema.json, embedded in the program; docs/SETTINGS-DESIGN.md):
    /// every setting of lps-basic.ini with its type, range, default, explanation and examples, and the rules between
    /// settings. The same code as linux/lpsbasic/settings_schema.py. It describes the settings for the form of the
    /// settings page; Config.Check stays the authority on errors (tests/Tests.cs keeps the two in agreement).
    /// </summary>
    public static class SettingsSchema
    {
        public const string Platform = "windows";
        private static readonly object Lock = new object();
        private static readonly Dictionary<string, Dictionary<string, object>> Cache = new Dictionary<string, Dictionary<string, object>>();

        public sealed class ChangeError : Exception
        {
            public ChangeError(string message) : base(message) { }
        }

        public static JavaScriptSerializer Json()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 16 * 1024 * 1024;
            return js;
        }

        public static string Text()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LpsBasic.settings-schema.json"))
            {
                if (s == null) throw new InvalidOperationException("settings-schema.json is not in the program");
                using (StreamReader sr = new StreamReader(s, Encoding.UTF8)) return sr.ReadToEnd();
            }
        }

        /// <summary>The whole schema (all platforms), a new copy.</summary>
        public static Dictionary<string, object> Load()
        {
            return (Dictionary<string, object>)Json().DeserializeObject(Text());
        }

        // ------------------------------------------------------------------ small helpers for the parsed JSON

        public static List<object> List(object o)
        {
            List<object> l = new List<object>();
            IEnumerable e = o as IEnumerable;
            if (e != null && !(o is string) && !(o is IDictionary)) foreach (object x in e) l.Add(x);
            return l;
        }

        public static Dictionary<string, object> Dict(object o) { return o as Dictionary<string, object>; }

        public static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }

        private static bool Here(Dictionary<string, object> item, string platform)
        {
            object p;
            if (!item.TryGetValue("platforms", out p)) return true;
            foreach (object x in List(p)) if (Convert.ToString(x) == platform) return true;
            return false;
        }

        /// <summary>The attributes of one platform written over the common ones ("overrides": {"windows": {...}}).</summary>
        private static void Resolve(Dictionary<string, object> item, string platform)
        {
            object o;
            if (!item.TryGetValue("overrides", out o)) return;
            item.Remove("overrides");
            object mine;
            Dictionary<string, object> all = Dict(o);
            if (all == null || !all.TryGetValue(platform, out mine) || Dict(mine) == null) return;
            foreach (KeyValuePair<string, object> kv in Dict(mine)) item[kv.Key] = kv.Value;
        }

        /// <summary>The schema of one platform: settings and rules of other platforms removed, "defaults" resolved to
        /// "default", the "overrides" of that platform applied.</summary>
        public static Dictionary<string, object> ForPlatform(string platform)
        {
            lock (Lock)
            {
                Dictionary<string, object> cached;
                if (Cache.TryGetValue(platform, out cached)) return cached;
                Dictionary<string, object> full = Load();
                List<object> sections = new List<object>();
                HashSet<string> ids = new HashSet<string>();
                foreach (object so in List(full["sections"]))
                {
                    Dictionary<string, object> sec = Dict(so);
                    if (!Here(sec, platform)) continue;
                    Resolve(sec, platform);
                    List<object> settings = new List<object>();
                    foreach (object xo in List(sec["settings"]))
                    {
                        Dictionary<string, object> x = Dict(xo);
                        if (!Here(x, platform)) continue;
                        Resolve(x, platform);
                        object defs;
                        if (x.TryGetValue("defaults", out defs))
                        {
                            object d;
                            if (Dict(defs) != null && Dict(defs).TryGetValue(platform, out d)) x["default"] = d;
                            x.Remove("defaults");
                        }
                        x.Remove("platforms");
                        settings.Add(x);
                        ids.Add((x.ContainsKey("section") ? Str(x, "section") : Str(sec, "name")) + "." + Str(x, "key"));
                    }
                    sec.Remove("platforms");
                    sec["settings"] = settings;
                    if (settings.Count > 0) sections.Add(sec);
                }
                List<object> rules = new List<object>();
                object ro;
                if (full.TryGetValue("rules", out ro))
                    foreach (object r in List(ro))
                    {
                        Dictionary<string, object> rule = Dict(r);
                        if (!Here(rule, platform)) continue;
                        rule.Remove("platforms");
                        List<object> fields = new List<object>();
                        object fo;
                        if (rule.TryGetValue("fields", out fo)) foreach (object f in List(fo)) if (ids.Contains(Convert.ToString(f))) fields.Add(f);
                        rule["fields"] = fields;
                        rules.Add(rule);
                    }
                full.Remove("platforms");
                full["platform"] = platform;
                full["sections"] = sections;
                full["rules"] = rules;
                Cache[platform] = full;
                return full;
            }
        }

        /// <summary>(section of the file, setting) in schema order. A setting shown in the card of another section
        /// names its own section of the file ("section"): [Services] ftp_server in the card of the photos.</summary>
        public static List<KeyValuePair<string, Dictionary<string, object>>> Settings(Dictionary<string, object> schema)
        {
            List<KeyValuePair<string, Dictionary<string, object>>> list = new List<KeyValuePair<string, Dictionary<string, object>>>();
            foreach (object so in List(schema["sections"]))
            {
                Dictionary<string, object> sec = Dict(so);
                foreach (object xo in List(sec["settings"]))
                {
                    Dictionary<string, object> x = Dict(xo);
                    list.Add(new KeyValuePair<string, Dictionary<string, object>>(x.ContainsKey("section") ? Str(x, "section") : Str(sec, "name"), x));
                }
            }
            return list;
        }

        /// <summary>The setting [section] key (not case sensitive), or null; section gets the name of the schema.</summary>
        public static Dictionary<string, object> Setting(Dictionary<string, object> schema, string section, string key, out string sectionName)
        {
            sectionName = null;
            if (string.IsNullOrEmpty(section) || string.IsNullOrEmpty(key)) return null;
            foreach (KeyValuePair<string, Dictionary<string, object>> s in Settings(schema))
            {
                if (string.Equals(s.Key, section, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Str(s.Value, "key"), key, StringComparison.OrdinalIgnoreCase))
                {
                    sectionName = s.Key;
                    return s.Value;
                }
            }
            return null;
        }

        private static string Num(object o)
        {
            double d = Convert.ToDouble(o, CultureInfo.InvariantCulture);
            return d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>What can be written, shown with every problem of a setting (the same sentences as settings_schema.hint).</summary>
        public static string Hint(Dictionary<string, object> x)
        {
            string t = Str(x, "type");
            string unit = Str(x, "unit").Length > 0 ? " " + Str(x, "unit") : "";
            List<string> ex = new List<string>();
            object eo;
            if (x.TryGetValue("examples", out eo)) foreach (object e in List(eo)) if (Convert.ToString(e).Length > 0) ex.Add(Convert.ToString(e));
            List<string> opts = new List<string>();
            object oo;
            if (x.TryGetValue("options", out oo)) foreach (object o in List(oo)) opts.Add(Str(Dict(o), "value"));
            string values = string.Join(", ", opts.ToArray());
            string b;
            switch (t)
            {
                case "bool": b = "Write true or false."; break;
                case "int":
                case "number":
                    b = "Write a " + (t == "int" ? "whole " : "") + "number from " + Num(x["min"]) + " to " + Num(x["max"]) + unit + ".";
                    break;
                case "port": b = "Write a port number from 1 to 65535."; break;
                case "choice": b = "Write one of: " + values + "."; break;
                case "multichoice":
                    b = "Write " + (x.ContainsKey("min_count") && Convert.ToInt32(x["min_count"]) > 0 ? "at least " + Convert.ToInt32(x["min_count"]) + " of" : "any of") +
                        ": " + values + ", separated by commas.";
                    break;
                case "host": b = "Write an IPv4 address such as " + (ex.Count > 0 ? ex[0] : "192.168.50.1") + ", or a name."; break;
                case "ipv4": b = "Write an IPv4 address such as " + (ex.Count > 0 ? ex[0] : "192.168.50.1") + "."; break;
                case "path": b = ex.Count > 0 ? "Write a full path such as " + ex[0] + "." : "Write a full path."; break;
                case "color": b = "Write a colour as #RRGGBB, for example #000000."; break;
                case "text":
                    if (Str(x, "pattern_help").Length > 0) b = "Write " + Str(x, "pattern_help") + ".";
                    else if (x.ContainsKey("max_len") && Convert.ToInt32(x["max_len"]) > 0) b = "Write at most " + Convert.ToInt32(x["max_len"]) + " characters.";
                    else b = "Write a text.";
                    break;
                case "password":
                    b = x.ContainsKey("min_len") && Convert.ToInt32(x["min_len"]) > 0
                        ? "Write a password of " + Convert.ToInt32(x["min_len"]) + " to " + (x.ContainsKey("max_len") ? Convert.ToInt32(x["max_len"]) : 64) + " characters."
                        : "Write the password.";
                    break;
                default: b = ""; break;
            }
            object ae;
            bool allowEmpty = x.TryGetValue("allow_empty", out ae) && ae is bool && (bool)ae;
            string empty = allowEmpty && Str(x, "empty_means").Length > 0 ? " Empty = " + Str(x, "empty_means") + "." : "";
            string more = (t == "text" || t == "host" || t == "port") && ex.Count > 1 ? " Examples: " + string.Join(", ", ex.ToArray()) + "." : "";
            return b + empty + more;
        }

        /// <summary>A short hash of the file: two people saving the same device cannot overwrite each other without seeing it.</summary>
        public static string Revision(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(new UTF8Encoding(false).GetBytes(text));
                StringBuilder sb = new StringBuilder();
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString().Substring(0, 24);
            }
        }

        /// <summary>{"Section.key": value as written, or the default when the file has no such line} of every setting.</summary>
        public static Dictionary<string, object> Values(string text, Dictionary<string, object> schema)
        {
            IniFile ini = IniFile.Parse(text);
            Dictionary<string, object> result = new Dictionary<string, object>();
            foreach (KeyValuePair<string, Dictionary<string, object>> s in Settings(schema))
            {
                string v = ini.Get(s.Key, Str(s.Value, "key"));
                result[s.Key + "." + Str(s.Value, "key")] = v ?? Str(s.Value, "default");
            }
            return result;
        }

        /// <summary>The text with the changed values written into it (comments and the other lines kept). Throws
        /// ChangeError for a setting the schema does not know or a value that cannot be written on one line.</summary>
        public static string Apply(string text, object changes, Dictionary<string, object> schema)
        {
            Dictionary<string, object> ch = Dict(changes);
            if (ch == null) throw new ChangeError("changes must be an object");
            foreach (KeyValuePair<string, object> kv in ch)
            {
                int dot = kv.Key.LastIndexOf('.');
                string sec = dot > 0 ? kv.Key.Substring(0, dot) : "", key = dot >= 0 ? kv.Key.Substring(dot + 1) : kv.Key;
                string name;
                Dictionary<string, object> x = Setting(schema, sec, key, out name);
                if (x == null) throw new ChangeError("unknown setting: " + kv.Key);
                string value = kv.Value as string;
                if (value == null || value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0)
                    throw new ChangeError("the value of " + kv.Key + " must be one line of text");
                text = Config.SetValue(text, name, Str(x, "key"), Config.Quoted(value));
            }
            return text;
        }

        /// <summary>{"errors": [...], "warnings": [...]}: the problems of Config.Check, each with "field"
        /// ("Section.key" when the form shows that setting, else null) and "hint" (what can be written).</summary>
        public static Dictionary<string, object> Report(List<Problem> problems, Dictionary<string, object> schema)
        {
            List<object> errors = new List<object>(), warnings = new List<object>();
            foreach (Problem p in problems)
            {
                string name;
                Dictionary<string, object> x = Setting(schema, p.Section, p.Key, out name);
                Dictionary<string, object> q = new Dictionary<string, object>();
                q["section"] = p.Section;
                q["key"] = p.Key;
                q["line"] = p.Line;
                q["level"] = p.Level;
                q["code"] = p.Code;
                q["message"] = p.Message;
                q["text"] = p.Text;
                q["field"] = x != null ? name + "." + Str(x, "key") : null;
                q["hint"] = x != null ? Hint(x) : "";
                (p.Level == "error" ? errors : warnings).Add(q);
            }
            Dictionary<string, object> r = new Dictionary<string, object>();
            r["errors"] = errors;
            r["warnings"] = warnings;
            return r;
        }

        /// <summary>Config.Check of a text with the report of the form.</summary>
        public static Dictionary<string, object> Check(string text)
        {
            List<Problem> problems = new List<Problem>();
            Config.Check(text, problems);
            return Report(problems, ForPlatform(Platform));
        }
    }
}
