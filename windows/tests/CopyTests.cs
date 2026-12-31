using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace LpsBasic.Tests
{
    public static partial class TestMain
    {
        private static KeyValuePair<int, Dictionary<string, object>> Answer(int code, Dictionary<string, object> d)
        {
            return new KeyValuePair<int, Dictionary<string, object>>(code, d ?? new Dictionary<string, object>());
        }

        private static void CopyTests()
        {
            Check(SettingsCopy.TargetBase("http://192.168.1.206/") == "http://192.168.1.206:80", "target with port 80");
            Check(SettingsCopy.TargetBase(" http://10.0.0.5:8080 ") == "http://10.0.0.5:8080", "target with a port");
            foreach (string bad in new[] { "http://8.8.8.8/", "https://192.168.1.2/", "http://192.168.1.2:0/", "http://192.168.1.2:70000/",
                                           "http://192.168.1.2/api/save", "http://host.local/", "", null, "http://192.168.1.2@8.8.8.8/" })
                Check(SettingsCopy.TargetBase(bad) == null, "not a target: " + bad);

            // the rules with a fake device
            Dictionary<string, object> values = new Dictionary<string, object>();
            values["Transition.duration_ms"] = "1200"; values["Display.fit"] = "fill"; values["Unknown.x"] = "1";
            Dictionary<string, object> theirs = new Dictionary<string, object>();
            theirs["Transition.duration_ms"] = "800"; theirs["Display.fit"] = "fill";
            int saves = 0, conflicts = 0;
            Dictionary<string, object> lastChanges = null;
            string lastPassword = null;
            SettingsCopy.Call fake = delegate (string b, string method, string path, string password, Dictionary<string, object> body)
            {
                lastPassword = password;
                if (password == "wrong") return Answer(401, null);
                if (path == "/api/info")
                {
                    Dictionary<string, object> i = new Dictionary<string, object>();
                    i["product"] = "lps-basic"; i["name"] = "Live Photo Show Basic"; i["device_name"] = "Stage left";
                    i["platform"] = b.EndsWith(":81") ? "pi" : "windows";
                    return Answer(200, i);
                }
                if (path == "/api/values")
                {
                    Dictionary<string, object> v = new Dictionary<string, object>();
                    v["revision"] = "r1"; v["values"] = theirs;
                    return Answer(200, v);
                }
                saves++;
                lastChanges = (Dictionary<string, object>)body["changes"];
                if (conflicts-- > 0) return Answer(409, null);
                if (lastChanges.ContainsKey("Display.fit")) return Answer(422, new Dictionary<string, object> { { "errors", new List<object> { new Dictionary<string, object> { { "text", "Bad fit." } } } } });
                return Answer(200, new Dictionary<string, object>());
            };
            Dictionary<string, object> r = SettingsCopy.CopyTo("http://192.168.1.9/", values, "", "lps-basic", "windows", fake);
            Check((string)r["status"] == "copied" && (int)r["count"] == 1 && (string)r["message"] == "1 setting copied" && (string)r["device_name"] == "Stage left" &&
                  lastChanges.Count == 1 && (string)lastChanges["Transition.duration_ms"] == "1200" && lastPassword == "livephotoshow",
                  "copied only what differs and is known there, empty password = livephotoshow");
            theirs["Transition.duration_ms"] = "1200";
            Check((string)SettingsCopy.CopyTo("http://192.168.1.9/", values, "x1234", "lps-basic", "windows", fake)["status"] == "same", "already the same");
            Check((string)SettingsCopy.CopyTo("http://192.168.1.9/", values, "wrong", "lps-basic", "windows", fake)["status"] == "password", "wrong password");
            Check((string)SettingsCopy.CopyTo("http://192.168.1.9:81/", values, "", "lps-basic", "windows", fake)["status"] == "other", "a Pi is another kind of device");
            Check((string)SettingsCopy.CopyTo("http://192.168.1.9/", values, "", "lps-send", "windows", fake)["status"] == "other", "another product");
            Check((string)SettingsCopy.CopyTo("http://8.8.8.8/", values, "", "lps-basic", "windows", fake)["status"] == "invalid", "not a local address");
            theirs["Display.fit"] = "fit";
            r = SettingsCopy.CopyTo("http://192.168.1.9/", values, "", "lps-basic", "windows", fake);
            Check((string)r["status"] == "errors" && (string)r["message"] == "not saved: Bad fit.", "refused there: " + r["message"]);
            theirs["Display.fit"] = "fill"; theirs["Transition.duration_ms"] = "800";
            saves = 0; conflicts = 1;
            Check((string)SettingsCopy.CopyTo("http://192.168.1.9/", values, "", "lps-basic", "windows", fake)["status"] == "copied" && saves == 2, "saved there meanwhile: once more");
            saves = 0; conflicts = 5;
            Check((string)SettingsCopy.CopyTo("http://192.168.1.9/", values, "", "lps-basic", "windows", fake)["status"] == "unreachable" && saves == 2, "only twice");
            conflicts = 0;
            Check(SettingsCopy.CopyTo("http://192.168.1.9/", values, "", "lps-basic", "windows",
                  delegate { return Answer(0, null); })["status"].Equals("unreachable"), "cannot be reached");

            Dictionary<string, object> bodyOk = new Dictionary<string, object>();
            bodyOk["targets"] = new List<object> { "http://192.168.1.9/", "http://8.8.8.8/" }; bodyOk["values"] = values;
            Dictionary<string, object> all = SettingsCopy.CopyAll(bodyOk, "lps-basic", "windows", fake);
            Check(all != null && ((List<object>)all["results"]).Count == 2, "two targets, two results");
            bodyOk["password"] = 5;
            Check(SettingsCopy.CopyAll(bodyOk, "lps-basic", "windows", fake) == null, "password not text: bad request");
            bodyOk["password"] = "";
            bodyOk["targets"] = new List<object>();
            Check(SettingsCopy.CopyAll(bodyOk, "lps-basic", "windows", fake) == null, "no targets: bad request");
            List<object> many = new List<object>();
            for (int i = 0; i <= SettingsCopy.MaxTargets; i++) many.Add("http://192.168.1." + (i % 250 + 1) + "/");
            bodyOk["targets"] = many;
            Check(SettingsCopy.CopyAll(bodyOk, "lps-basic", "windows", fake) == null, "too many targets: bad request");
            bodyOk["targets"] = new List<object> { 1 };
            Check(SettingsCopy.CopyAll(bodyOk, "lps-basic", "windows", fake) == null, "target not text: bad request");

            // two real pages on this PC: one copies to the other
            string dir = Path.Combine(Path.GetTempPath(), "lps-copy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string pathA = Path.Combine(dir, "a.ini"), pathB = Path.Combine(dir, "b.ini");
            File.WriteAllText(pathA, "[Services]\r\nftp_server = builtin\r\n[Display]\r\ndevice_name = Studio A\r\n[Web]\r\nport = 42280\r\npassword = secret-a\r\n");
            File.WriteAllText(pathB, "[Services]\r\nftp_server = builtin\r\n[Display]\r\ndevice_name = Studio B\r\n[Web]\r\nport = 42380\r\npassword = secret-b\r\n");
            List<string> e = new List<string>();
            WebSettings a = new WebSettings(pathA, Config.Load(pathA, e), null), b2 = new WebSettings(pathB, Config.Load(pathB, e = new List<string>()), null);
            a.DiscoveryPort = 0; b2.DiscoveryPort = 0;
            try
            {
                a.Start(IPAddress.Loopback, 300);
                b2.Start(IPAddress.Loopback, 300);
                string text, target = "http://127.0.0.1:" + b2.Port + "/";
                Check(Http(a.Port, "GET", "/api/info", "secret-a", null, false, out text) == 200 && text.Contains("\"copy\""), "info lists copy");
                string body = "{\"targets\":[\"" + target + "\"],\"password\":\"secret-b\",\"values\":{\"Transition.duration_ms\":\"1500\"}}";
                Check(Http(a.Port, "POST", "/api/copy", "secret-a", body, false, out text) == 403, "copy needs the header of the page");
                Check(Http(a.Port, "POST", "/api/copy", "wrong", body, true, out text) == 401, "copy needs the password of this page");
                Check(Http(a.Port, "POST", "/api/copy", "secret-a", "{\"targets\":\"x\"}", true, out text) == 400, "bad copy request");
                Check(Http(a.Port, "POST", "/api/copy", "secret-a", body.Replace("secret-b", "secret-a"), true, out text) == 200 && text.Contains("\"status\":\"password\""),
                      "wrong password of the other device: " + text);
                Check(Http(a.Port, "POST", "/api/copy", "secret-a", body, true, out text) == 200 && text.Contains("\"status\":\"copied\"") && text.Contains("\"device_name\":\"Studio B\"") &&
                      text.Contains("\"count\":1"), "copied: " + text);
                string bText = File.ReadAllText(pathB);
                Check(bText.Contains("duration_ms = 1500") && bText.Contains("password = secret-b"), "saved on the other device, its password kept");
                Check(Http(a.Port, "POST", "/api/copy", "secret-a", body, true, out text) == 200 && text.Contains("\"status\":\"same\""), "a second time: the same");
                Check(Http(a.Port, "POST", "/api/copy", "secret-a", body.Replace("1500", "abc"), true, out text) == 200 && text.Contains("\"status\":\"errors\"") &&
                      !File.ReadAllText(pathB).Contains("abc"), "the other device checks the settings: " + text);
                TcpListener closed = new TcpListener(IPAddress.Loopback, 0);
                closed.Start();
                int closedPort = ((IPEndPoint)closed.LocalEndpoint).Port;
                closed.Stop();
                Check(Http(a.Port, "POST", "/api/copy", "secret-a", body.Replace(target, "http://127.0.0.1:" + closedPort + "/"), true, out text) == 200 &&
                      text.Contains("\"status\":\"unreachable\""), "nobody there: " + text);
            }
            finally
            {
                a.Stop(); b2.Stop();
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }
    }
}
