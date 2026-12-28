using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace LpsBasic
{
    /// <summary>IPv4 helpers on host-order uint values.</summary>
    public static class Ip4
    {
        public static uint ToUint(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        public static uint ToUint(byte[] b, int o)
        {
            return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
        }

        public static IPAddress ToAddress(uint v)
        {
            return new IPAddress(new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
        }

        public static string ToText(uint v) { return ToAddress(v).ToString(); }

        public static void Put(byte[] b, int o, uint v)
        {
            b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
        }
    }

    /// <summary>Address pool and leases of the DHCP server. Pure logic, no sockets (tested directly).</summary>
    public sealed class DhcpLeases
    {
        private sealed class Lease { public uint Ip; public DateTime Expires; public string Name; }

        private readonly uint first, last, server;
        private readonly TimeSpan leaseTime;
        private readonly TimeSpan offerHold = TimeSpan.FromSeconds(60);
        private readonly Dictionary<string, Lease> byMac = new Dictionary<string, Lease>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<uint, DateTime> declined = new Dictionary<uint, DateTime>();
        public Func<DateTime> Now = delegate { return DateTime.UtcNow; };

        public DhcpLeases(uint first, uint last, uint server, TimeSpan leaseTime)
        {
            this.first = first;
            this.last = last;
            this.server = server;
            this.leaseTime = leaseTime;
        }

        public TimeSpan LeaseTime { get { return leaseTime; } }

        public bool InPool(uint ip) { return ip >= first && ip <= last && ip != server; }

        private string OwnerOf(uint ip, string exceptMac)
        {
            DateTime now = Now();
            foreach (KeyValuePair<string, Lease> kv in byMac)
                if (kv.Value.Ip == ip && kv.Value.Expires > now && !string.Equals(kv.Key, exceptMac, StringComparison.OrdinalIgnoreCase))
                    return kv.Key;
            return null;
        }

        private bool Usable(uint ip, string mac)
        {
            DateTime until;
            if (declined.TryGetValue(ip, out until) && until > Now()) return false;
            return InPool(ip) && OwnerOf(ip, mac) == null;
        }

        /// <summary>Address to offer to a client (its previous one if possible), or 0 if the pool is exhausted.</summary>
        public uint Offer(string mac, uint requested)
        {
            Lease l;
            uint ip = 0;
            if (byMac.TryGetValue(mac, out l) && Usable(l.Ip, mac)) ip = l.Ip;
            else if (requested != 0 && Usable(requested, mac)) ip = requested;
            else
            {
                // prefer addresses never handed out, then expired ones
                HashSet<uint> known = new HashSet<uint>();
                foreach (Lease x in byMac.Values) known.Add(x.Ip);
                for (uint a = first; a <= last && a != 0; a++)
                    if (!known.Contains(a) && Usable(a, mac)) { ip = a; break; }
                if (ip == 0)
                    for (uint a = first; a <= last && a != 0; a++)
                        if (Usable(a, mac)) { ip = a; break; }
            }
            if (ip == 0) return 0;
            // hold the offered address briefly so that two clients are not offered the same one
            Lease hold;
            if (!byMac.TryGetValue(mac, out hold)) { hold = new Lease(); byMac[mac] = hold; }
            DateTime holdUntil = Now() + offerHold;
            if (hold.Ip != ip || hold.Expires < holdUntil) hold.Expires = holdUntil;
            hold.Ip = ip;
            return ip;
        }

        /// <summary>Confirms (ACK) or refuses (NAK) a client's request for an address.</summary>
        public bool Request(string mac, uint ip, string name)
        {
            if (!Usable(ip, mac)) return false;
            Lease l;
            if (!byMac.TryGetValue(mac, out l)) { l = new Lease(); byMac[mac] = l; }
            l.Ip = ip;
            l.Expires = Now() + leaseTime;
            if (!string.IsNullOrEmpty(name)) l.Name = name;
            return true;
        }

        public void Release(string mac, uint ip)
        {
            Lease l;
            if (byMac.TryGetValue(mac, out l) && (ip == 0 || l.Ip == ip)) l.Expires = Now();
        }

        public void Decline(string mac, uint ip)
        {
            declined[ip] = Now() + TimeSpan.FromMinutes(10);
            Lease l;
            if (byMac.TryGetValue(mac, out l) && l.Ip == ip) byMac.Remove(mac);
        }

        public int ActiveCount
        {
            get
            {
                int n = 0;
                DateTime now = Now();
                foreach (Lease l in byMac.Values) if (l.Expires > now && l.Expires - now > offerHold) n++;
                return n;
            }
        }
    }

    /// <summary>DHCP message parsing and building (RFC 2131/2132), public for tests.</summary>
    public sealed class DhcpPacket
    {
        public const int Discover = 1, Offer = 2, Request = 3, Decline = 4, Ack = 5, Nak = 6, Release = 7, Inform = 8;
        private static readonly byte[] Cookie = { 99, 130, 83, 99 };

        public byte Op;
        public uint Xid;
        public ushort Flags;
        public uint Ciaddr, Yiaddr, Siaddr, Giaddr;
        public byte[] Chaddr = new byte[16];
        public byte HLen = 6;
        public Dictionary<byte, byte[]> Options = new Dictionary<byte, byte[]>();

        public int MessageType { get { byte[] v; return Options.TryGetValue(53, out v) && v.Length == 1 ? v[0] : 0; } }

        public string Mac
        {
            get
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < Math.Min((int)HLen, 16); i++) { if (i > 0) sb.Append(':'); sb.Append(Chaddr[i].ToString("X2")); }
                return sb.ToString();
            }
        }

        public uint OptionAddress(byte code)
        {
            byte[] v;
            return Options.TryGetValue(code, out v) && v.Length == 4 ? Ip4.ToUint(v, 0) : 0;
        }

        public string OptionText(byte code)
        {
            byte[] v;
            if (!Options.TryGetValue(code, out v)) return null;
            string s = Encoding.ASCII.GetString(v).TrimEnd('\0');
            StringBuilder clean = new StringBuilder();
            foreach (char ch in s) if (ch >= 32 && ch < 127) clean.Append(ch);
            return clean.ToString();
        }

        public static DhcpPacket Parse(byte[] b, int len)
        {
            if (len < 240 || b[0] != 1) return null;   // only BOOTREQUEST
            for (int i = 0; i < 4; i++) if (b[236 + i] != Cookie[i]) return null;
            DhcpPacket p = new DhcpPacket();
            p.Op = b[0];
            p.HLen = b[2];
            p.Xid = Ip4.ToUint(b, 4);
            p.Flags = (ushort)((b[10] << 8) | b[11]);
            p.Ciaddr = Ip4.ToUint(b, 12);
            p.Yiaddr = Ip4.ToUint(b, 16);
            p.Siaddr = Ip4.ToUint(b, 20);
            p.Giaddr = Ip4.ToUint(b, 24);
            Array.Copy(b, 28, p.Chaddr, 0, 16);
            int o = 240;
            while (o < len)
            {
                byte code = b[o++];
                if (code == 0) continue;
                if (code == 255) break;
                if (o >= len) return null;
                int l = b[o++];
                if (o + l > len) return null;
                byte[] v = new byte[l];
                Array.Copy(b, o, v, 0, l);
                o += l;
                p.Options[code] = v;   // (long options split in several parts are not used by DHCP clients here)
            }
            return p;
        }

        /// <summary>Builds a reply (BOOTREPLY) to this request.</summary>
        public byte[] BuildReply(int type, uint yiaddr, uint server, List<KeyValuePair<byte, byte[]>> options)
        {
            List<byte> o = new List<byte>(320);
            byte[] h = new byte[240];
            h[0] = 2; h[1] = 1; h[2] = HLen; h[3] = 0;
            Ip4.Put(h, 4, Xid);
            h[10] = (byte)(Flags >> 8); h[11] = (byte)Flags;
            Ip4.Put(h, 12, type == Inform ? Ciaddr : 0);
            Ip4.Put(h, 16, yiaddr);
            Ip4.Put(h, 20, type == Nak ? 0 : server);
            Ip4.Put(h, 24, Giaddr);
            Array.Copy(Chaddr, 0, h, 28, 16);
            Array.Copy(Cookie, 0, h, 236, 4);
            o.AddRange(h);
            o.Add(53); o.Add(1); o.Add((byte)type);
            o.Add(54); o.Add(4); byte[] sid = new byte[4]; Ip4.Put(sid, 0, server); o.AddRange(sid);
            if (options != null)
                foreach (KeyValuePair<byte, byte[]> kv in options)
                {
                    o.Add(kv.Key); o.Add((byte)kv.Value.Length); o.AddRange(kv.Value);
                }
            o.Add(255);
            while (o.Count < 300) o.Add(0);   // BOOTP minimum size, expected by some clients
            return o.ToArray();
        }
    }

    /// <summary>
    /// Small DHCP server for the camera network. It only starts on a network adapter that has a fixed address
    /// (an adapter configured by DHCP means another DHCP server is already present on that network).
    /// </summary>
    public sealed class DhcpServer
    {
        private readonly IPAddress serverIp;
        private readonly uint server, mask;
        private readonly DhcpLeases leases;
        private readonly uint router;     // 0 = none
        private readonly Action<string> onEvent;
        private UdpClient udp;
        private Thread thread;
        private volatile bool stopping;

        public DhcpServer(IPAddress serverIp, uint mask, uint poolFirst, uint poolLast, TimeSpan leaseTime, uint router,
            Action<string> onEvent)
        {
            this.serverIp = serverIp;
            this.server = Ip4.ToUint(serverIp);
            this.mask = mask;
            this.router = router;
            this.leases = new DhcpLeases(poolFirst, poolLast, server, leaseTime);
            PoolFirst = poolFirst;
            PoolLast = poolLast;
            this.onEvent = onEvent ?? delegate(string s) { };
        }

        /// <summary>
        /// Checks that the address belongs to an adapter of this PC with a fixed (not DHCP) configuration.
        /// Returns null if fine, otherwise the reason; also returns the subnet mask.
        /// </summary>
        public static string CheckAdapter(IPAddress address, out uint mask, out string adapterName)
        {
            mask = 0xFFFFFF00;
            adapterName = null;
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); } catch (Exception) { continue; }
                foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                {
                    if (!ua.Address.Equals(address)) continue;
                    adapterName = ni.Name;
                    if (ua.IPv4Mask != null && !ua.IPv4Mask.Equals(IPAddress.Any)) mask = Ip4.ToUint(ua.IPv4Mask);
                    IPv4InterfaceProperties v4 = null;
                    try { v4 = props.GetIPv4Properties(); } catch (Exception) { }
                    if (v4 != null && v4.IsDhcpEnabled)
                        return "adapter '" + ni.Name + "' gets its address " + address + " from another DHCP server; " +
                               "give it a fixed address in Windows, or set dhcp_server = external";
                    if (ni.OperationalStatus != OperationalStatus.Up)
                        return "adapter '" + ni.Name + "' is not connected";
                    return null;
                }
            }
            return "no network adapter of this PC has the address " + address + " (is the access point connected and the fixed address set?)";
        }

        public void Start()
        {
            udp = new UdpClient();
            udp.Client.ExclusiveAddressUse = true;
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(serverIp, 67));
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "LPS-DHCP";
            thread.Start();
            Log.Info("DHCP server on {0}, pool {1} - {2}, lease {3} min", serverIp,
                Ip4.ToText(PoolFirst), Ip4.ToText(PoolLast), (int)leases.LeaseTime.TotalMinutes);
        }

        public uint PoolFirst { get; private set; }
        public uint PoolLast { get; private set; }

        public void Stop()
        {
            stopping = true;
            try { if (udp != null) udp.Close(); } catch (Exception) { }
        }

        /// <summary>Default pool: .100 to .199 of the server's network (clipped to the subnet).</summary>
        public static void DefaultPool(uint server, uint mask, out uint first, out uint last)
        {
            uint net = server & mask, bcast = net | ~mask;
            first = net + 100;
            last = net + 199;
            if (first >= bcast) { first = net + 2; }
            if (last >= bcast) last = bcast - 1;
        }

        private void Run()
        {
            while (!stopping)
            {
                byte[] data;
                IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                try { data = udp.Receive(ref from); }
                catch (Exception)
                {
                    if (stopping) return;
                    Thread.Sleep(200);
                    continue;
                }
                try { HandlePacket(data); }
                catch (Exception ex) { Log.Warn("DHCP: bad packet from {0}: {1}", from, ex.Message); }
            }
        }

        private List<KeyValuePair<byte, byte[]>> LeaseOptions(bool withLease)
        {
            List<KeyValuePair<byte, byte[]>> o = new List<KeyValuePair<byte, byte[]>>();
            Func<uint, byte[]> ip = delegate(uint v) { byte[] b = new byte[4]; Ip4.Put(b, 0, v); return b; };
            if (withLease)
            {
                uint secs = (uint)leases.LeaseTime.TotalSeconds;
                o.Add(new KeyValuePair<byte, byte[]>(51, ip(secs)));
                o.Add(new KeyValuePair<byte, byte[]>(58, ip(secs / 2)));
                o.Add(new KeyValuePair<byte, byte[]>(59, ip(secs / 8 * 7)));
            }
            o.Add(new KeyValuePair<byte, byte[]>(1, ip(mask)));
            o.Add(new KeyValuePair<byte, byte[]>(28, ip((server & mask) | ~mask)));
            if (router != 0) o.Add(new KeyValuePair<byte, byte[]>(3, ip(router)));
            return o;
        }

        private void HandlePacket(byte[] data)
        {
            DhcpPacket p = DhcpPacket.Parse(data, data.Length);
            if (p == null || p.Giaddr != 0) return;   // relays are not supported
            string mac = p.Mac;
            string name = p.OptionText(12) ?? "";
            string vendor = p.OptionText(60) ?? "";
            string who = mac + (name.Length > 0 ? " (" + name + ")" : vendor.Length > 0 ? " (" + vendor + ")" : "");
            uint requested = p.OptionAddress(50);
            uint serverId = p.OptionAddress(54);

            switch (p.MessageType)
            {
                case DhcpPacket.Discover:
                {
                    uint ip = leases.Offer(mac, requested);
                    if (ip == 0) { Log.Warn("DHCP: no free address for {0}", who); onEvent("DHCP server: no free address left"); return; }
                    Send(p, p.BuildReply(DhcpPacket.Offer, ip, server, LeaseOptions(true)));
                    Log.Info("DHCP: offer {0} to {1}", Ip4.ToText(ip), who);
                    break;
                }
                case DhcpPacket.Request:
                {
                    if (serverId != 0 && serverId != server) { leases.Release(mac, 0); return; }   // chose another server
                    uint ip = requested != 0 ? requested : p.Ciaddr;
                    if (ip == 0) return;
                    if (leases.Request(mac, ip, name))
                    {
                        Send(p, p.BuildReply(DhcpPacket.Ack, ip, server, LeaseOptions(true)));
                        Log.Info("DHCP: {0} now uses {1}", who, Ip4.ToText(ip));
                        onEvent("DHCP server: " + (name.Length > 0 ? name : mac) + " got " + Ip4.ToText(ip));
                    }
                    else
                    {
                        Send(p, p.BuildReply(DhcpPacket.Nak, 0, server, null));
                        Log.Info("DHCP: refused {0} for {1} (not in this network or in use)", Ip4.ToText(ip), who);
                    }
                    break;
                }
                case DhcpPacket.Decline:
                    leases.Decline(mac, requested);
                    Log.Warn("DHCP: {0} reports that {1} is already used by another device", who, Ip4.ToText(requested));
                    break;
                case DhcpPacket.Release:
                    leases.Release(mac, p.Ciaddr);
                    Log.Info("DHCP: {0} released {1}", who, Ip4.ToText(p.Ciaddr));
                    break;
                case DhcpPacket.Inform:
                    if (p.Ciaddr != 0) Send(p, p.BuildReply(DhcpPacket.Ack, 0, server, LeaseOptions(false)));
                    break;
            }
        }

        private void Send(DhcpPacket req, byte[] reply)
        {
            // Clients that already have a working address (renewal) get a unicast reply; all others a broadcast,
            // because they cannot receive unicast before they have an address.
            IPEndPoint to = req.Ciaddr != 0 && (req.Flags & 0x8000) == 0
                ? new IPEndPoint(Ip4.ToAddress(req.Ciaddr), 68)
                : new IPEndPoint(IPAddress.Broadcast, 68);
            udp.Send(reply, reply.Length, to);
        }
    }
}
