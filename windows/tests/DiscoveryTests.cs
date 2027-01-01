using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LpsBasic.Tests
{
    public static partial class TestMain
    {
        private static Dictionary<string, object> Fields(string name, int port)
        {
            Dictionary<string, object> f = new Dictionary<string, object>();
            f["product"] = "lps-basic"; f["name"] = "Live Photo Show Basic"; f["version"] = "0.3.4"; f["platform"] = "pi";
            f["device_name"] = name; f["port"] = port;
            return f;
        }

        private static void DiscoveryTests()
        {
            foreach (string ip in new[] { "10.1.2.3", "172.16.0.1", "172.31.255.255", "192.168.50.23", "169.254.1.1", "127.0.0.1" })
                Check(Discovery.IsPrivate(IPAddress.Parse(ip)), "private: " + ip);
            foreach (string ip in new[] { "8.8.8.8", "172.32.0.1", "172.15.0.1", "100.64.0.1", "192.169.0.1", "::1", "fd00::1" })
                Check(!Discovery.IsPrivate(IPAddress.Parse(ip)), "not private: " + ip);

            // the same bytes as linux/lpsbasic/discovery.py (tests/test_discovery.py) and Live Photo Show Send
            byte[] reply = Discovery.ReplyBytes(Fields("Stage left", 8080));
            string expected = "{\"lps_discovery\":1,\"product\":\"lps-basic\",\"name\":\"Live Photo Show Basic\",\"version\":\"0.3.4\"," +
                              "\"platform\":\"pi\",\"device_name\":\"Stage left\",\"port\":8080}";
            Check(Encoding.UTF8.GetString(reply) == expected, "reply bytes: " + Encoding.UTF8.GetString(reply));
            Dictionary<string, object> d = Discovery.ParseReply(reply, reply.Length, IPAddress.Parse("192.168.50.1"));
            Check(d != null && (string)d["url"] == "http://192.168.50.1:8080/" && (string)d["device_name"] == "Stage left" && (int)d["port"] == 8080, "reply read back");
            byte[] r80 = Discovery.ReplyBytes(Fields("Pi", 80));
            Check((string)Discovery.ParseReply(r80, r80.Length, IPAddress.Parse("192.168.1.206"))["url"] == "http://192.168.1.206/", "port 80: no port in the link");
            byte[] odd = Discovery.ReplyBytes(Fields("Bühne \"1\"\n" + new string('x', 200), 8081));
            d = Discovery.ParseReply(odd, odd.Length, IPAddress.Parse("10.0.0.1"));
            Check(d != null && ((string)d["device_name"]).StartsWith("Bühne \"1\"\n") && ((string)d["device_name"]).Length == Discovery.MaxText, "quotes, accents and long names");
            foreach (string bad in new[] { "", "LPS-DISCOVER 1", "[1]", "{\"lps_discovery\":2,\"port\":8080}", "{\"lps_discovery\":1}",
                                           "{\"lps_discovery\":1,\"port\":0}", "{\"lps_discovery\":1,\"port\":70000}", "{\"lps_discovery\":1,\"port\":\"8080\"}",
                                           "{\"lps_discovery\":1,\"port\":true}", "{\"lps_discovery\":1,\"port\":80.5}" })
            {
                byte[] b = Encoding.UTF8.GetBytes(bad);
                Check(Discovery.ParseReply(b, b.Length, IPAddress.Loopback) == null, "not a reply: " + bad);
            }
            Check(Discovery.ParseReply(new byte[] { 0xff, 0xfe }, 2, IPAddress.Loopback) == null, "not UTF-8");

            Discovery r = new Discovery(delegate { return Fields("Stage left", 8080); });
            byte[] req = Discovery.Request, reqNl = Encoding.ASCII.GetBytes("LPS-DISCOVER 1\n"), hello = Encoding.ASCII.GetBytes("HELLO");
            IPAddress lan = IPAddress.Parse("192.168.1.10");
            Check(r.Answer(hello, hello.Length, lan, 0) == null, "other datagrams: no answer");
            Check(r.Answer(req, req.Length, IPAddress.Parse("8.8.8.8"), 0) == null, "public address: no answer");
            Check(r.Answer(reqNl, reqNl.Length, lan, 0) != null, "request: answered");
            for (int i = 0; i < Discovery.MaxRepliesPerSecond - 1; i++) r.Answer(req, req.Length, lan, 0.1);
            Check(r.Answer(req, req.Length, lan, 0.2) == null && r.Answer(req, req.Length, lan, 1.5) != null, "at most 10 answers a second");
            Check(new Discovery(delegate { return null; }).Answer(req, req.Length, lan, 0) == null, "no fields: no answer");

            Check(Discovery.BroadcastAddresses().Contains(IPAddress.Broadcast), "broadcast addresses include 255.255.255.255");

            // this computer answers once on each of its networks: one line only
            Func<string, bool, Dictionary<string, object>> dev = delegate (string ad, bool me) { Dictionary<string, object> x = new Dictionary<string, object>(); x["address"] = ad; x["self"] = me; return x; };
            List<Dictionary<string, object>> many = new List<Dictionary<string, object>> { dev("127.0.0.1", true), dev("192.168.56.1", true), dev("192.168.1.204", true), dev("192.168.1.206", false) };
            Func<List<Dictionary<string, object>>, string> addrs = delegate (List<Dictionary<string, object>> l) { return string.Join(",", l.ConvertAll(delegate (Dictionary<string, object> x) { return (string)x["address"]; }).ToArray()); };
            Check(addrs(Discovery.OneSelf(many, "192.168.1.204")) == "192.168.1.204,192.168.1.206", "this computer once: its main network");
            Check(addrs(Discovery.OneSelf(many, null)) == "192.168.56.1,192.168.1.206", "this computer once: not 127.x without a main network");
            Check(addrs(Discovery.OneSelf(new List<Dictionary<string, object>> { dev("127.0.0.1", true), dev("169.254.3.4", true) }, null)) == "127.0.0.1", "this computer once: else the first");
            Check(addrs(Discovery.OneSelf(new List<Dictionary<string, object>> { dev("192.168.1.5", false), dev("192.168.50.9", false) }, null)) == "192.168.1.5,192.168.50.9", "other devices all stay");
            string primary = Discovery.PrimaryAddress();
            Check(primary == null || IPAddress.Parse(primary) != null, "main network address: " + primary);

            // real sockets on this computer
            Discovery a = new Discovery(delegate { return Fields("Stage left", 8080); });
            Dictionary<string, object> fb = Fields("Another", 8081);
            fb["product"] = "lps-send";
            Discovery b2 = new Discovery(delegate { return fb; });
            int pa = a.Start(0), pb = b2.Start(0);
            List<Dictionary<string, object>> found;
            try
            {
                found = Discovery.Find(new List<IPEndPoint> { new IPEndPoint(IPAddress.Loopback, pa), new IPEndPoint(IPAddress.Loopback, pb) }, 600, 8080);
            }
            finally { a.Stop(); b2.Stop(); }
            Check(found.Count == 2 && (string)found[0]["device_name"] == "Stage left" && (bool)found[0]["self"] &&
                  (string)found[1]["device_name"] == "Another" && !(bool)found[1]["self"] && (string)found[1]["url"] == "http://127.0.0.1:8081/",
                  "two programs found, this computer first");
            UdpClient quiet = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            try { Check(Discovery.Find(new List<IPEndPoint> { (IPEndPoint)quiet.Client.LocalEndPoint }, 300, 0).Count == 0, "nobody answers: empty list"); }
            finally { quiet.Close(); }

            // the settings page answers while it runs, with its own port
            string dir = Path.Combine(Path.GetTempPath(), "lps-disc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "lps-basic.ini");
            File.WriteAllText(path, "[Display]\r\ndevice_name = Studio PC\r\n[Web]\r\nport = 42180\r\npassword = secret123\r\n");
            List<string> e = new List<string>();
            WebSettings web = new WebSettings(path, Config.Load(path, e), null);
            web.DiscoveryPort = 0;
            try
            {
                web.Start(IPAddress.Loopback, 300);
                Check(web.Running && web.DiscoveryPort > 0, "page and discovery answer running");
                found = Discovery.Find(new List<IPEndPoint> { new IPEndPoint(IPAddress.Loopback, web.DiscoveryPort) }, 600, web.Port);
                Check(found.Count == 1 && (string)found[0]["device_name"] == "Studio PC" && (int)found[0]["port"] == web.Port &&
                      (string)found[0]["platform"] == "windows" && (bool)found[0]["self"], "the page tells its port and name");
                string text;
                Check(Http(web.Port, "GET", "/api/devices", "secret123", null, false, out text) == 200 && text.StartsWith("{\"devices\":["), "/api/devices: " + text);
                Check(Http(web.Port, "GET", "/api/info", "secret123", null, false, out text) == 200 && text.Contains("\"devices\""), "feature devices");
            }
            finally
            {
                web.Stop();
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
            Check(Discovery.Find(new List<IPEndPoint> { new IPEndPoint(IPAddress.Loopback, web.DiscoveryPort) }, 300, 0).Count == 0, "stopped: no more answers");
        }
    }
}
