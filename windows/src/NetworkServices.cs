using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace LpsBasic
{
    /// <summary>
    /// Starts the built-in FTP and DHCP servers selected in [Services] and keeps retrying the ones that cannot start
    /// yet (for example while the access point is not connected). Provides the status lines for the start screen.
    /// </summary>
    public sealed class NetworkServices
    {
        private const int RetryMs = 5000;

        private readonly Config cfg;
        private readonly Action<string> onUploaded;
        private readonly Action onChanged;
        private readonly object gate = new object();
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly List<string> events = new List<string>();
        private Thread thread;
        private FtpServer ftp;
        private DhcpServer dhcp;
        private string ftpStatus = "", dhcpStatus = "";

        public NetworkServices(Config cfg, Action<string> onUploaded, Action onChanged)
        {
            this.cfg = cfg;
            this.onUploaded = onUploaded ?? delegate(string p) { };
            this.onChanged = onChanged ?? delegate { };
        }

        public bool AnyBuiltin { get { return cfg.BuiltinFtpServer || cfg.BuiltinDhcpServer; } }

        public void Start()
        {
            if (!AnyBuiltin) return;
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "LPS-Services";
            thread.Start();
        }

        public void Stop()
        {
            stop.Set();
            Thread t = thread;
            if (t != null && t.IsAlive) t.Join(2000);
            lock (gate)
            {
                if (ftp != null) ftp.Stop();
                if (dhcp != null) dhcp.Stop();
                ftp = null; dhcp = null;
            }
        }

        private void Run()
        {
            do
            {
                bool changed = false;
                try
                {
                    if (cfg.BuiltinFtpServer && ftp == null) changed |= TryStartFtp();
                    if (cfg.BuiltinDhcpServer && dhcp == null && cfg.ServerAddress.Length > 0) changed |= TryStartDhcp();
                }
                catch (Exception ex) { Log.Error("Services: {0}", ex); }
                if (changed) onChanged();
                bool allUp = (!cfg.BuiltinFtpServer || ftp != null) &&
                             (!cfg.BuiltinDhcpServer || dhcp != null || cfg.ServerAddress.Length == 0);
                if (allUp) return;
            } while (!stop.WaitOne(RetryMs));
        }

        private IPAddress BindAddress()
        {
            return cfg.ServerAddress.Length > 0 ? IPAddress.Parse(cfg.ServerAddress) : IPAddress.Any;
        }

        private static string Describe(SocketException ex, int port, IPAddress addr)
        {
            switch (ex.SocketErrorCode)
            {
                case SocketError.AddressAlreadyInUse:
                case SocketError.AccessDenied:
                    return "port " + port + " is already used by another program";
                case SocketError.AddressNotAvailable:
                    return "this PC has no address " + addr + " yet (access point not connected, or fixed address not set)";
            }
            return ex.Message;
        }

        private bool SetStatus(ref string field, string value, bool warn)
        {
            lock (gate)
            {
                if (field == value) return false;
                field = value;
            }
            if (warn) Log.Warn(value); else Log.Info(value);
            return true;
        }

        private bool TryStartFtp()
        {
            IPAddress addr = BindAddress();
            FtpServer s = new FtpServer(addr, cfg.FtpPort, cfg.FtpUser, cfg.FtpPassword, cfg.FtpPassiveFirst, cfg.FtpPassiveLast,
                cfg.SourceFolder, delegate(string path, IPAddress from) { onUploaded(path); }, AddEvent, cfg.FtpMaxConnections);
            try { s.Start(); }
            catch (SocketException ex)
            {
                string why = Describe(ex, cfg.FtpPort, addr);
                if (ex.SocketErrorCode == SocketError.AddressAlreadyInUse || ex.SocketErrorCode == SocketError.AccessDenied)
                    why += " (another FTP server, such as IIS FTP? stop it or change [FTP server] port)";
                return SetStatus(ref ftpStatus, "FTP server not running: " + why, true);
            }
            catch (Exception ex) { return SetStatus(ref ftpStatus, "FTP server not running: " + ex.Message, true); }
            lock (gate) ftp = s;
            SetStatus(ref ftpStatus, "", false);
            return true;
        }

        private bool TryStartDhcp()
        {
            IPAddress addr = IPAddress.Parse(cfg.ServerAddress);
            uint mask;
            string adapter;
            string problem = DhcpServer.CheckAdapter(addr, out mask, out adapter);
            if (problem != null) return SetStatus(ref dhcpStatus, "DHCP server not running: " + problem, true);

            uint server = Ip4.ToUint(addr), first, last;
            DhcpServer.DefaultPool(server, mask, out first, out last);
            if (cfg.DhcpPoolStart.Length > 0) first = Ip4.ToUint(IPAddress.Parse(cfg.DhcpPoolStart));
            if (cfg.DhcpPoolEnd.Length > 0) last = Ip4.ToUint(IPAddress.Parse(cfg.DhcpPoolEnd));
            uint net = server & mask;
            if ((first & mask) != net || (last & mask) != net || first > last || first == net || last == (net | ~mask))
                return SetStatus(ref dhcpStatus, "DHCP server not running: pool " + Ip4.ToText(first) + " - " + Ip4.ToText(last) +
                    " is not inside the network of " + addr, true);

            uint router = 0;
            if (cfg.DhcpRouter == "self") router = server;
            else if (cfg.DhcpRouter != "none" && cfg.DhcpRouter.Length > 0) router = Ip4.ToUint(IPAddress.Parse(cfg.DhcpRouter));
            DhcpServer s = new DhcpServer(addr, mask, first, last, TimeSpan.FromMinutes(cfg.DhcpLeaseMinutes), router, AddEvent);
            try { s.Start(); }
            catch (SocketException ex) { return SetStatus(ref dhcpStatus, "DHCP server not running: " + Describe(ex, 67, addr), true); }
            lock (gate) dhcp = s;
            Log.Info("DHCP on adapter '{0}'", adapter);
            SetStatus(ref dhcpStatus, "", false);
            return true;
        }

        private void AddEvent(string text)
        {
            lock (gate)
            {
                events.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
                while (events.Count > 3) events.RemoveAt(0);
            }
            onChanged();
        }

        /// <summary>IPv4 addresses of this PC that a camera can use (the configured one, or all connected adapters).</summary>
        public static List<string> LocalAddresses(string configured)
        {
            List<string> list = new List<string>();
            if (configured.Length > 0) { list.Add(configured); return list; }
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); } catch (Exception) { continue; }
                foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string a = ua.Address.ToString();
                    if (a.StartsWith("169.254.") || a.StartsWith("127.")) continue;
                    if (!list.Contains(a)) list.Add(a);
                }
            }
            return list;
        }

        /// <summary>Services that should run but do not (yet), with the reason; empty when everything needed runs.</summary>
        public List<string> Problems()
        {
            List<string> list = new List<string>();
            lock (gate)
            {
                if (cfg.BuiltinFtpServer && ftp == null && ftpStatus.Length > 0) list.Add(ftpStatus);
                if (cfg.BuiltinDhcpServer && cfg.ServerAddress.Length > 0 && dhcp == null && dhcpStatus.Length > 0) list.Add(dhcpStatus);
            }
            return list;
        }

        /// <summary>True while the built-in FTP server accepts connections.</summary>
        public bool FtpRunning { get { lock (gate) return ftp != null; } }

        /// <summary>Lines for the start screen.</summary>
        public List<string> StatusLines()
        {
            List<string> lines = new List<string>();
            if (!AnyBuiltin) return lines;
            lock (gate)
            {
                if (cfg.BuiltinFtpServer)
                {
                    if (ftp != null)
                    {
                        List<string> addrs = LocalAddresses(cfg.ServerAddress);
                        string a = addrs.Count == 0 ? "(no network)" : string.Join("  or  ", addrs.ToArray());
                        lines.Add("Camera FTP settings:  server " + a + "   port " + cfg.FtpPort + "   user " + cfg.FtpUser);
                    }
                    else lines.Add(ftpStatus.Length > 0 ? ftpStatus : "FTP server starting...");
                }
                if (cfg.BuiltinDhcpServer && cfg.ServerAddress.Length > 0)
                {
                    if (dhcp != null) lines.Add("DHCP server: gives the camera an address from " + Ip4.ToText(dhcp.PoolFirst) + " to " + Ip4.ToText(dhcp.PoolLast));
                    else lines.Add(dhcpStatus.Length > 0 ? dhcpStatus : "DHCP server starting...");
                }
                foreach (string e in events) lines.Add(e);
            }
            return lines;
        }
    }
}
