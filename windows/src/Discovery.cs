using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LpsBasic
{
    /// <summary>
    /// Finding the Live Photo Show programs on the local network (docs/SETTINGS-DESIGN.md, step 6; the same protocol
    /// as linux/lpsbasic/discovery.py and Live Photo Show Send):
    /// request: the UDP datagram "LPS-DISCOVER 1" to port 48080, sent to the broadcast address of each network;
    /// reply: a UTF-8 JSON object sent back to the sender, for example
    /// {"lps_discovery":1,"product":"lps-basic","name":"Live Photo Show Basic","version":"0.3.4","platform":"windows",
    /// "device_name":"Studio PC","port":8080}, where port is the TCP port of the settings page on the network.
    /// A program answers only while its settings page answers on the network, only to private, link-local or
    /// loopback addresses, at most 10 replies a second. The reply holds nothing secret.
    /// </summary>
    public sealed class Discovery
    {
        public const int Port = 48080;
        public const int MaxRepliesPerSecond = 10;
        public const int WaitMs = 1500;
        public const int MaxText = 80;
        public static readonly byte[] Request = Encoding.ASCII.GetBytes("LPS-DISCOVER 1");
        private static readonly string[] Fields = { "product", "name", "version", "platform", "device_name" };
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private const int SioUdpConnReset = -1744830452;   // Windows: an ICMP "port unreachable" must not break the socket

        private readonly Func<IDictionary<string, object>> fields;
        private readonly List<double> sent = new List<double>();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private Socket socket;
        private Thread thread;
        private volatile bool stopping;

        /// <summary>The responder; fields() gives the reply fields (product, name, version, platform, device_name, port), or null.</summary>
        public Discovery(Func<IDictionary<string, object>> fields)
        {
            this.fields = fields;
        }

        /// <summary>10/8, 172.16/12, 192.168/16, 169.254/16 (link-local) and 127/8 (this computer): IPv4 only.</summary>
        public static bool IsPrivate(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = a.GetAddressBytes();
            return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }

        private static string Cut(string s)
        {
            if (s.Length <= MaxText) return s;
            int n = char.IsHighSurrogate(s[MaxText - 1]) ? MaxText - 1 : MaxText;
            return s.Substring(0, n);
        }

        private static void AppendString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>The reply datagram: compact JSON with the fields in this order (the same bytes as discovery.py).</summary>
        public static byte[] ReplyBytes(IDictionary<string, object> f)
        {
            StringBuilder sb = new StringBuilder("{\"lps_discovery\":1");
            foreach (string k in Fields)
            {
                object v;
                sb.Append(",\"").Append(k).Append("\":");
                AppendString(sb, Cut(f.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""));
            }
            sb.Append(",\"port\":").Append(Convert.ToInt32(f["port"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)).Append('}');
            return Utf8.GetBytes(sb.ToString());
        }

        /// <summary>A device from a reply datagram, or null when it is not a valid reply.</summary>
        public static Dictionary<string, object> ParseReply(byte[] data, int length, IPAddress from)
        {
            Dictionary<string, object> o;
            try { o = SettingsSchema.Json().DeserializeObject(new UTF8Encoding(false, true).GetString(data, 0, length)) as Dictionary<string, object>; }
            catch (Exception) { return null; }
            object v;
            if (o == null || !o.TryGetValue("lps_discovery", out v) || !(v is int) || (int)v != 1) return null;
            if (!o.TryGetValue("port", out v) || !(v is int) || (int)v < 1 || (int)v > 65535) return null;
            int port = (int)v;
            Dictionary<string, object> d = new Dictionary<string, object>();
            foreach (string k in Fields)
                d[k] = Cut(o.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "");
            string address = from.ToString();
            d["address"] = address;
            d["port"] = port;
            d["url"] = "http://" + address + (port == 80 ? "" : ":" + port.ToString(CultureInfo.InvariantCulture)) + "/";
            return d;
        }

        /// <summary>The reply to a datagram from this address, or null (not a request, not private, too many replies).</summary>
        public byte[] Answer(byte[] data, int length, IPAddress from, double nowSeconds)
        {
            string text;
            try { text = Encoding.ASCII.GetString(data, 0, length).Trim(); } catch (Exception) { return null; }
            if (text != "LPS-DISCOVER 1" || !IsPrivate(from)) return null;
            lock (sent)
            {
                sent.RemoveAll(t => nowSeconds - t >= 1.0);
                if (sent.Count >= MaxRepliesPerSecond) return null;
                IDictionary<string, object> f = fields();
                if (f == null) return null;
                sent.Add(nowSeconds);
                return ReplyBytes(f);
            }
        }

        /// <summary>Starts answering on this UDP port (0 = any free port, for the tests); returns the port.</summary>
        public int Start(int port)
        {
            Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);   // Send may run here too
                try { s.IOControl(SioUdpConnReset, new byte[4], null); } catch (Exception) { }
                s.Bind(new IPEndPoint(IPAddress.Any, port));
                s.ReceiveTimeout = 1000;
            }
            catch (Exception) { s.Close(); throw; }
            socket = s;
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Name = "LPS-Discovery";
            thread.Start();
            return ((IPEndPoint)s.LocalEndPoint).Port;
        }

        public void Stop()
        {
            stopping = true;
            Socket s = socket;
            if (s != null) { try { s.Close(); } catch (Exception) { } }
            Thread t = thread;
            if (t != null) t.Join(3000);
            socket = null;
            thread = null;
        }

        private void Loop()
        {
            byte[] buf = new byte[512];
            while (!stopping)
            {
                EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try { n = socket.ReceiveFrom(buf, ref ep); }
                catch (SocketException ex)
                {
                    if (stopping) return;
                    if (ex.SocketErrorCode != SocketError.TimedOut && ex.SocketErrorCode != SocketError.ConnectionReset) Thread.Sleep(500);
                    continue;
                }
                catch (ObjectDisposedException) { return; }
                try
                {
                    byte[] reply = Answer(buf, n, ((IPEndPoint)ep).Address, clock.Elapsed.TotalSeconds);
                    if (reply != null) socket.SendTo(reply, ep);
                }
                catch (Exception ex) { Log.Info("Discovery reply to {0}: {1}", ep, ex.Message); }
            }
        }

        /// <summary>The broadcast address of each IPv4 network of this computer, and 255.255.255.255.</summary>
        public static List<IPAddress> BroadcastAddresses()
        {
            List<IPAddress> list = new List<IPAddress>();
            foreach (UnicastIPAddressInformation u in LocalUnicast())
            {
                if (u.IPv4Mask == null || IPAddress.IsLoopback(u.Address)) continue;
                byte[] a = u.Address.GetAddressBytes(), m = u.IPv4Mask.GetAddressBytes();
                if (m.Length != 4) continue;
                byte[] b = new byte[4];
                for (int i = 0; i < 4; i++) b[i] = (byte)(a[i] | ~m[i]);
                IPAddress ip = new IPAddress(b);
                if (!list.Contains(ip)) list.Add(ip);
            }
            if (!list.Contains(IPAddress.Broadcast)) list.Add(IPAddress.Broadcast);
            return list;
        }

        private static List<UnicastIPAddressInformation> LocalUnicast()
        {
            List<UnicastIPAddressInformation> list = new List<UnicastIPAddressInformation>();
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                        if (u.Address.AddressFamily == AddressFamily.InterNetwork) list.Add(u);
                }
            }
            catch (Exception) { }
            return list;
        }

        /// <summary>
        /// The programs that answer within waitMs: devices (address, port, url, product, name, version, platform,
        /// device_name, self), this computer first, then by name. targets null = the broadcast addresses on port 48080.
        /// </summary>
        public static List<Dictionary<string, object>> Find(IList<IPEndPoint> targets, int waitMs, int ownPort)
        {
            if (targets == null)
            {
                targets = new List<IPEndPoint>();
                foreach (IPAddress b in BroadcastAddresses()) targets.Add(new IPEndPoint(b, Port));
            }
            HashSet<string> mine = new HashSet<string> { "127.0.0.1" };
            foreach (UnicastIPAddressInformation u in LocalUnicast()) mine.Add(u.Address.ToString());
            Dictionary<string, Dictionary<string, object>> found = new Dictionary<string, Dictionary<string, object>>();
            using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.EnableBroadcast = true;
                try { s.IOControl(SioUdpConnReset, new byte[4], null); } catch (Exception) { }
                s.Bind(new IPEndPoint(IPAddress.Any, 0));
                Stopwatch w = Stopwatch.StartNew();
                bool resent = false;
                SendAll(s, targets);
                byte[] buf = new byte[2048];
                while (true)
                {
                    long now = w.ElapsedMilliseconds;
                    if (now >= waitMs) break;
                    if (!resent && now >= waitMs / 3) { SendAll(s, targets); resent = true; }   // in case one was lost
                    s.ReceiveTimeout = (int)Math.Max(1, (resent ? waitMs : waitMs / 3) - now);
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n;
                    try { n = s.ReceiveFrom(buf, ref ep); }
                    catch (SocketException) { continue; }
                    IPAddress from = ((IPEndPoint)ep).Address;
                    Dictionary<string, object> d = ParseReply(buf, n, from);
                    if (d == null || !IsPrivate(from)) continue;
                    d["self"] = ownPort > 0 && (int)d["port"] == ownPort && mine.Contains(from.ToString());
                    string key = from + ":" + d["port"];
                    if (!found.ContainsKey(key)) found[key] = d;
                }
            }
            List<Dictionary<string, object>> list = OneSelf(new List<Dictionary<string, object>>(found.Values), ownPort > 0 ? PrimaryAddress() : null);
            list.Sort(delegate (Dictionary<string, object> a, Dictionary<string, object> b)
            {
                int c = ((bool)b["self"]).CompareTo((bool)a["self"]);
                if (c == 0) c = string.Compare((string)a["device_name"], (string)b["device_name"], StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = string.CompareOrdinal((string)a["address"], (string)b["address"]);
                return c;
            });
            return list;
        }

        /// <summary>The address this computer uses towards other networks (its main network), or null without such a
        /// route. A UDP socket that is only connected sends nothing.</summary>
        public static string PrimaryAddress()
        {
            try
            {
                using (Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    s.Connect(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 53));
                    return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
                }
            }
            catch (Exception) { return null; }
        }

        /// <summary>This computer answers once on each of its networks (Ethernet, Wi-Fi, virtual adapters, 127.0.0.1):
        /// only one of those stays in the list - the address of its main network, else one that is not 127.x or
        /// 169.254.x, else the first.</summary>
        public static List<Dictionary<string, object>> OneSelf(List<Dictionary<string, object>> devices, string primary)
        {
            List<Dictionary<string, object>> mine = devices.FindAll(delegate (Dictionary<string, object> d) { return (bool)d["self"]; });
            if (mine.Count < 2) return devices;
            Dictionary<string, object> keep = mine.Find(delegate (Dictionary<string, object> d) { return (string)d["address"] == primary; }) ??
                mine.Find(delegate (Dictionary<string, object> d) { string a = (string)d["address"]; return !a.StartsWith("127.") && !a.StartsWith("169.254."); }) ??
                mine[0];
            return devices.FindAll(delegate (Dictionary<string, object> d) { return !(bool)d["self"] || d == keep; });
        }

        private static void SendAll(Socket s, IList<IPEndPoint> targets)
        {
            foreach (IPEndPoint t in targets)
            {
                try { s.SendTo(Request, t); } catch (SocketException) { }
            }
        }
    }
}
