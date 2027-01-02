using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using LpsBasic.Manager;

namespace LpsBasic.Tests
{
    public static partial class TestMain
    {
        /// <summary>One raw request to the manager (any Host header): (status, body).</summary>
        private static KeyValuePair<int, string> ManagerRequest(int port, string method, string path, string body, string token, string host)
        {
            using (TcpClient c = new TcpClient("127.0.0.1", port))
            {
                c.ReceiveTimeout = 10000;
                byte[] data = Encoding.UTF8.GetBytes(body ?? "");
                string head = method + " " + path + " HTTP/1.1\r\nHost: " + (host ?? "127.0.0.1:" + port) + "\r\n" +
                              (token != null ? "X-LPS-Token: " + token + "\r\n" : "") +
                              (body != null ? "Content-Type: application/json\r\nContent-Length: " + data.Length + "\r\n" : "") + "\r\n";
                NetworkStream ns = c.GetStream();
                byte[] h = Encoding.ASCII.GetBytes(head);
                ns.Write(h, 0, h.Length);
                ns.Write(data, 0, data.Length);
                string all = new StreamReader(ns, Encoding.UTF8).ReadToEnd();
                int code = int.Parse(all.Split(' ')[1]);
                int i = all.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                return new KeyValuePair<int, string>(code, i < 0 ? "" : all.Substring(i + 4));
            }
        }

        private static void ManagerTests()
        {
            // the requests passed on: only those of the settings page, only to the local network
            List<string> calls = new List<string>();
            SettingsCopy.Call fake = delegate (string b, string method, string path, string password, Dictionary<string, object> body)
            {
                calls.Add(b + " " + method + " " + path + " " + password + " " + (body == null ? "-" : body.Count.ToString()));
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["device_name"] = "Stage left";
                return new KeyValuePair<int, Dictionary<string, object>>(password == "wrong" ? 401 : 200, d);
            };
            string error;
            Func<string, string, string, object, Dictionary<string, object>> pass = delegate (string url, string method, string path, object pw)
            {
                Dictionary<string, object> b = new Dictionary<string, object> { { "url", url }, { "method", method }, { "path", path }, { "body", new Dictionary<string, object> { { "x", 1 } } } };
                if (pw != null) b["password"] = pw;
                return ManagerServer.PassOn(b, fake, out error);
            };
            Dictionary<string, object> r = pass("http://192.168.1.9:8081/", "GET", "/api/info", null);
            Check(r != null && (int)r["status"] == 200 && calls[0] == "http://192.168.1.9:8081 GET /api/info livephotoshow -",
                  "GET passed on without a body, empty password = livephotoshow");
            r = pass("http://10.0.0.2/", "POST", "/api/save", "secret");
            Check(r != null && calls[1] == "http://10.0.0.2:80 POST /api/save secret 1", "POST passed on with its body");
            Check((int)pass("http://10.0.0.2/", "GET", "/api/values", "wrong")["status"] == 401, "the answer of the device comes back");
            foreach (string[] bad in new[] { new[] { "GET", "/api/text" }, new[] { "POST", "/api/copy" }, new[] { "POST", "/api/delete-photos" },
                                             new[] { "GET", "/api/download" }, new[] { "DELETE", "/api/info" }, new[] { "GET", "/api/info/../text" } })
                Check(pass("http://10.0.0.2/", bad[0], bad[1], null) == null, "refused: " + bad[0] + " " + bad[1]);
            foreach (string url in new[] { "http://8.8.8.8/", "http://example.com/", "file:///C:/", "http://127.0.0.1:1/api/save", null })
                Check(pass(url, "GET", "/api/info", null) == null, "refused: " + url);
            Check(pass("http://10.0.0.2/", "GET", "/api/info", 5) == null, "refused: a password that is not text");
            Check(calls.Count == 3, "nothing sent for the refused requests");

            // a device on this PC once
            Func<string, int, string, Dictionary<string, object>> dev = delegate (string a, int port, string product)
            {
                return new Dictionary<string, object> { { "address", a }, { "port", port }, { "product", product }, { "device_name", a == "192.168.1.206" ? "Pi" : "PC" } };
            };
            List<Dictionary<string, object>> found = new List<Dictionary<string, object>> {
                dev("127.0.0.1", 80, "lps-basic"), dev("192.168.1.204", 80, "lps-basic"), dev("169.254.3.4", 80, "lps-basic"),
                dev("192.168.1.204", 8080, "lps-send"), dev("192.168.1.206", 80, "lps-basic") };
            List<Dictionary<string, object>> once = ManagerServer.OwnCopies(found, delegate (string a) { return a != "192.168.1.206"; }, "192.168.1.204");
            List<string> keys = once.ConvertAll(delegate (Dictionary<string, object> d) { return d["address"] + ":" + d["port"]; });
            keys.Sort(StringComparer.Ordinal);
            Check(string.Join(",", keys) == "192.168.1.204:80,192.168.1.204:8080,192.168.1.206:80", "a device on this PC once: " + string.Join(",", keys));

            // the server: the page, the key, the Host header
            ManagerServer srv = new ManagerServer("key123", "9.9.9",
                delegate { return new List<Dictionary<string, object>> { dev("192.168.1.206", 80, "lps-basic") }; }, fake);
            srv.Start(0);
            try
            {
                int p = srv.Port;
                KeyValuePair<int, string> a = ManagerRequest(p, "GET", "/", null, null, null);
                Check(a.Key == 200 && a.Value.Contains("Live Photo Show Manager"), "the page");
                Check(ManagerRequest(p, "GET", "/logo.png", null, null, null).Key == 200, "the logo");
                Check(ManagerRequest(p, "GET", "/Manager.cs", null, null, null).Key == 404, "nothing else");
                Check(ManagerRequest(p, "GET", "/", null, null, "evil.example:" + p).Key == 403, "another name for this address refused");
                Check(ManagerRequest(p, "POST", "/api/about", "{}", null, null).Key == 403, "no key: refused");
                Check(ManagerRequest(p, "POST", "/api/about", "{}", "key124", null).Key == 403, "wrong key: refused");
                a = ManagerRequest(p, "POST", "/api/about", "{}", "key123", null);
                Check(a.Key == 200 && a.Value.Contains("\"version\":\"9.9.9\""), "about");
                a = ManagerRequest(p, "POST", "/api/discover", "{}", "key123", null);
                Check(a.Key == 200 && a.Value.Contains("192.168.1.206"), "discover");
                a = ManagerRequest(p, "POST", "/api/relay", "{\"url\":\"http://192.168.1.206/\",\"method\":\"GET\",\"path\":\"/api/info\",\"password\":\"\"}", "key123", null);
                Check(a.Key == 200 && a.Value.Contains("\"status\":200") && a.Value.Contains("Stage left"), "relay");
                a = ManagerRequest(p, "POST", "/api/relay", "{\"url\":\"http://8.8.8.8/\",\"method\":\"GET\",\"path\":\"/api/info\"}", "key123", null);
                Check(a.Key == 400, "relay to the internet refused");
                Check(ManagerRequest(p, "POST", "/api/relay", "not json", "key123", null).Key == 400, "bad body refused");
                Check(!srv.Idle && !srv.QuitAsked, "running");
                Check(ManagerRequest(p, "POST", "/api/quit", "{}", "key123", null).Key == 200 && srv.QuitAsked, "quit");
            }
            finally { srv.Stop(); }
        }
    }
}
