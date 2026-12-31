import errno
import ftplib
import io
import json
import os
import shutil
import socket
import tempfile
import threading
import time
import unittest

from lpsbasic import config as C
from lpsbasic import netsetup
from lpsbasic.default_ini import default_ini
from lpsbasic.ftp import FtpService
from lpsbasic.services import Services, describe_socket_error


def free_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    p = s.getsockname()[1]
    s.close()
    return p


class FtpTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.port = free_port()
        self.uploaded = []
        self.events = []
        self.got = threading.Event()

        def on_up(p):
            self.uploaded.append(p)
            self.got.set()

        self.srv = FtpService("127.0.0.1", self.port, "camera", "pw", 51000, 51050, self.dir, on_up, self.events.append)
        self.srv.start()

    def tearDown(self):
        self.srv.stop()
        shutil.rmtree(self.dir, ignore_errors=True)

    def client(self):
        f = ftplib.FTP()
        f.connect("127.0.0.1", self.port, timeout=10)
        f.login("camera", "pw")
        return f

    def test_upload_is_renamed_when_complete(self):
        data = os.urandom(300000)
        f = self.client()
        f.mkd("DCIM")
        f.cwd("DCIM")
        f.storbinary("STOR IMG_1.JPG", io.BytesIO(data))
        self.assertTrue(self.got.wait(5))
        target = os.path.join(self.dir, "DCIM", "IMG_1.JPG")
        self.assertEqual(os.path.realpath(self.uploaded[0]), os.path.realpath(target))
        with open(target, "rb") as fh:
            self.assertEqual(fh.read(), data)
        self.assertEqual(os.listdir(os.path.join(self.dir, "DCIM")), ["IMG_1.JPG"])  # no temporary file left
        self.assertEqual(f.size("IMG_1.JPG"), len(data))
        f.set_pasv(False)                                   # active mode works too
        f.storbinary("STOR IMG_2.JPG", io.BytesIO(b"x" * 1000))
        f.quit()
        self.assertTrue(any("Camera connected" in e for e in self.events))

    def test_overwrite_and_refused_names(self):
        f = self.client()
        f.storbinary("STOR a.jpg", io.BytesIO(b"1" * 10))
        f.storbinary("STOR a.jpg", io.BytesIO(b"2" * 20))
        with open(os.path.join(self.dir, "a.jpg"), "rb") as fh:
            self.assertEqual(fh.read(), b"2" * 20)
        with self.assertRaises(ftplib.error_perm):
            f.storbinary("STOR x.lps-part", io.BytesIO(b"1"))
        with self.assertRaises(ftplib.error_perm):
            f.storbinary("APPE a.jpg", io.BytesIO(b"1"))
        f.quit()

    def test_wrong_password(self):
        f = ftplib.FTP()
        f.connect("127.0.0.1", self.port, timeout=10)
        with self.assertRaises(ftplib.error_perm):
            f.login("camera", "wrong")
        f.close()

    def test_connection_limit(self):
        self.srv.stop()
        self.srv = FtpService("127.0.0.1", self.port, "camera", "pw", 51000, 51050, self.dir, None,
                              self.events.append, max_connections=2)
        self.srv.start()
        a, b = self.client(), self.client()
        a.storbinary("STOR one.jpg", io.BytesIO(b"1" * 100))   # data connections do not count
        c = ftplib.FTP()
        with self.assertRaises(ftplib.error_temp) as ctx:
            c.connect("127.0.0.1", self.port, timeout=10)
        self.assertIn("421", str(ctx.exception))
        c.close()
        self.assertTrue(any("refused: already 2 connected" in e for e in self.events))
        b.quit()
        for _ in range(50):                                      # the server notices the QUIT
            try:
                d = self.client()
                break
            except ftplib.error_temp:
                time.sleep(0.05)
        d.storbinary("STOR two.jpg", io.BytesIO(b"2" * 100))
        d.quit()
        a.quit()

    def test_port_in_use(self):
        other = FtpService("127.0.0.1", self.port, "u", "p", 51100, 51110, self.dir, None, None)
        with self.assertRaises(OSError) as ctx:
            other.start()
        self.assertIn("already used", describe_socket_error(ctx.exception, self.port, ""))


class DescribeTest(unittest.TestCase):
    def test_messages(self):
        self.assertIn("administrator rights", describe_socket_error(OSError(errno.EACCES, "x"), 21, ""))
        self.assertIn("no address 192.168.50.1 yet", describe_socket_error(OSError(errno.EADDRNOTAVAIL, "x"), 21, "192.168.50.1"))


class ServicesStatusTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        errors = []
        self.cfg = C.parse(default_ini("pi", "secret123"), "pi", errors)
        self.assertEqual(errors, [])
        self.cfg.ftp_port = free_port()
        self.cfg.server_address = "127.0.0.1"
        self.cfg.source_folder = self.dir
        self.status = os.path.join(self.dir, "network.json")

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def test_lines_from_network_status(self):
        s = Services(self.cfg, status_file=self.status)
        self.assertIn("Wi-Fi network not started yet (service lps-basic-network)", s.problems())
        with open(self.status, "w") as f:
            json.dump({"ap": {"state": "running", "interface": "wlan1", "ssid": "LPS-Basic", "band": "5", "channel": 36},
                       "dhcp": {"state": "running", "pool": ["192.168.50.100", "192.168.50.199"]},
                       "clients": [{"ip": "192.168.50.123", "name": "EOS-R6", "mac": "x"}]}, f)
        s.start()
        for _ in range(50):
            if any("Camera FTP settings" in l for l in s.status_lines()):
                break
            time.sleep(0.1)
        lines = "\n".join(s.status_lines())
        s.stop()
        self.assertIn("Wi-Fi network for the camera:  LPS-Basic   Password: secret123   (5 GHz, channel 36, wlan1)", lines)
        self.assertIn("DHCP server: gives the camera an address from 192.168.50.100 to 192.168.50.199", lines)
        self.assertIn("Connected to the Wi-Fi: 192.168.50.123 (EOS-R6)", lines)
        self.assertIn("Camera FTP settings:  server 127.0.0.1   port %d   user camera   password camera" % self.cfg.ftp_port, lines)
        self.assertEqual(s.problems(), [])

    def _lines(self, status):
        with open(self.status, "w") as f:
            json.dump(status, f)
        s = Services(self.cfg, status_file=self.status)
        lines, problems = s._network_lines_and_problems()
        return "\n".join(lines), problems

    def test_second_wifi_lines(self):
        ap = {"state": "running", "interface": "wlan1", "ssid": "LPS-Basic", "band": "5", "channel": 36}
        self.cfg.wifi2_mode, self.cfg.wifi2_ssid = "client", "Home"
        lines, problems = self._lines({"ap": ap, "wifi2": {"mode": "client", "state": "connected", "ssid": "Home",
                                                           "interface": "wlan0", "address": "192.168.1.219"}})
        self.assertIn("Second Wi-Fi: connected to Home, address 192.168.1.219   (wlan0)", lines)
        self.assertEqual(problems, [])
        lines, problems = self._lines({"ap": ap, "wifi2": {"mode": "client", "state": "other", "ssid": "Home",
                                                           "interface": "wlan0", "other": "preconfigured"}})
        self.assertIn("cannot join Home (check ssid and password in [Second Wi-Fi]); connected to preconfigured", lines)
        self.assertEqual(len(problems), 1)
        self.cfg.wifi2_mode, self.cfg.wifi2_ssid, self.cfg.wifi2_password = "access_point", "LPS-2G", "other1234"
        lines, problems = self._lines({
            "ap": ap, "wifi2": {"mode": "access_point", "state": "running", "ssid": "LPS-2G", "interface": "wlan0",
                                "channel": 1},
            "dhcp": {"state": "running", "pool": ["192.168.50.100", "192.168.50.199"],
                     "pool2": ["192.168.51.100", "192.168.51.199"]}})
        self.assertIn("Second Wi-Fi network for the camera:  LPS-2G   Password: other1234   (2.4 GHz, channel 1, wlan0)",
                      lines)
        self.assertIn("from 192.168.50.100 to 192.168.50.199 (LPS-Basic), from 192.168.51.100 to 192.168.51.199 "
                      "(LPS-2G)", lines)
        lines, problems = self._lines({"ap": ap, "wifi2": {"mode": "access_point", "state": "error",
                                                           "error": "no second Wi-Fi adapter"}})
        self.assertEqual(problems, ["Second Wi-Fi not running: no second Wi-Fi adapter"])

    def test_channel_chosen_automatically(self):
        ap = {"state": "running", "interface": "wlan1", "ssid": "LPS-Basic", "band": "2.4", "channel": 11, "auto": True}
        self.cfg.wifi2_mode, self.cfg.wifi2_ssid, self.cfg.wifi2_password = "access_point", "LPS-2G", "other1234"
        lines, problems = self._lines({"ap": ap, "wifi2": {"mode": "access_point", "state": "running", "ssid": "LPS-2G",
                                                           "interface": "wlan0", "channel": 1, "auto": True,
                                                           "note": "Channel auto: the Wi-Fi scan failed, channel 1 is used."}})
        self.assertIn("(2.4 GHz, channel 11 chosen automatically, wlan1)", lines)
        self.assertIn("LPS-2G   Password: other1234   (2.4 GHz, channel 1 chosen automatically, wlan0)", lines)
        self.assertIn("Channel auto: the Wi-Fi scan failed, channel 1 is used.", lines)
        self.assertEqual(problems, [])

    def test_network_error_is_a_problem(self):
        with open(self.status, "w") as f:
            json.dump({"ap": {"state": "error", "error": "no Wi-Fi interface found"}}, f)
        s = Services(self.cfg, status_file=self.status)
        self.assertEqual(s.problems(), ["Wi-Fi network not running: no Wi-Fi interface found"])


class NetsetupTest(unittest.TestCase):
    def pi_cfg(self, extra=""):
        errors = []
        cfg = C.parse(default_ini("pi", "secret123") + extra, "pi", errors)
        return cfg, errors

    def test_dhcp_check_for_another_server(self):
        """External access point: the DISCOVER, and an OFFER of another server recognised (only for our xid)."""
        import socket
        import struct
        mac = bytes.fromhex("b827eb000001")
        d = netsetup.dhcp_discover(mac, 0x1234abcd)
        self.assertEqual(len(d), 300)
        self.assertEqual(d[0], 1)
        self.assertEqual(struct.unpack("!I", d[4:8])[0], 0x1234abcd)
        self.assertEqual(d[10:12], b"\x80\x00")                       # broadcast answer
        self.assertEqual(d[28:34], mac)
        self.assertEqual(d[236:243], bytes([99, 130, 83, 99, 53, 1, 1]))

        def offer(xid, kind=2, server_id="192.168.1.1", src="192.168.1.1", ports=(67, 68)):
            b = bytearray(240)
            b[0] = 2
            b[4:8] = struct.pack("!I", xid)
            b[236:240] = bytes([99, 130, 83, 99])
            b += bytes([53, 1, kind]) + bytes([54, 4]) + socket.inet_aton(server_id) + bytes([255])
            udp = struct.pack("!HHHH", ports[0], ports[1], 8 + len(b), 0)
            ip = bytearray(20)
            ip[0], ip[9] = 0x45, 17
            ip[12:16] = socket.inet_aton(src)
            return bytes(ip) + udp + bytes(b)
        self.assertEqual(netsetup.dhcp_offer_server(offer(0x1234abcd), 0x1234abcd), "192.168.1.1")
        self.assertEqual(netsetup.dhcp_offer_server(offer(0x1234abcd, server_id="10.0.0.1"), 0x1234abcd), "10.0.0.1")
        self.assertIsNone(netsetup.dhcp_offer_server(offer(0x99), 0x1234abcd))             # someone else's
        self.assertIsNone(netsetup.dhcp_offer_server(offer(0x1234abcd, kind=5), 0x1234abcd))   # an ACK
        self.assertIsNone(netsetup.dhcp_offer_server(offer(0x1234abcd, ports=(68, 67)), 0x1234abcd))
        self.assertIsNone(netsetup.dhcp_offer_server(b"\x45" + b"\0" * 30, 0x1234abcd))

    def test_adapter_roles(self):
        """What each Wi-Fi adapter does now, for the settings page."""
        ifaces = [("wlan1", True), ("wlan0", False)]
        five = lambda n: n == "wlan1"
        system = lambda n: (100, "Home") if n == "wlan0" else (30, "")
        st = {"ap": {"state": "running", "interface": "wlan1", "ssid": "LPS-Basic", "band": "5"},
              "wifi2": {"state": "off", "mode": "off"}}
        r = netsetup.adapter_roles(ifaces, st, five, system)
        self.assertEqual(r[0], {"name": "wlan1", "usb": True, "five_ghz": True,
                                "role": "makes the network for the cameras (LPS-Basic, 5 GHz)"})
        self.assertEqual((r[1]["five_ghz"], r[1]["role"]), (False, "connected to Home (by Raspberry Pi OS)"))
        st["wifi2"] = {"state": "connected", "mode": "client", "interface": "wlan0", "ssid": "Venue"}
        self.assertEqual(netsetup.adapter_roles(ifaces, st, five, system)[1]["role"], "joins the Wi-Fi Venue")
        st["wifi2"].update(state="other", other="Home")
        self.assertIn("connected to Home instead of Venue", netsetup.adapter_roles(ifaces, st, five, system)[1]["role"])
        st["wifi2"] = {"state": "running", "mode": "access_point", "interface": "wlan0", "ssid": "LPS-2G"}
        self.assertEqual(netsetup.adapter_roles(ifaces, st, five, system)[1]["role"],
                         "makes the second network for the cameras (LPS-2G)")
        r = netsetup.adapter_roles([("wlan0", False)], None, five, lambda n: (30, ""))
        self.assertEqual(r[0]["role"], "not used")
        # adapters_now: 5 GHz as written by lps-basic-network, unknown (None) for an adapter it has not seen yet
        import json
        import tempfile
        from unittest import mock
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "network.json")
            with open(path, "w") as f:
                json.dump({"adapters": [{"name": "wlan0", "usb": False, "five_ghz": True}]}, f)
            with mock.patch.object(netsetup, "wireless_interfaces", return_value=[("wlan1", True), ("wlan0", False)]), \
                    mock.patch.object(netsetup, "_system_state", return_value=(30, "")):
                got = {a["name"]: a["five_ghz"] for a in netsetup.adapters_now(path)}
        self.assertEqual(got, {"wlan1": None, "wlan0": True})

    def test_wired_interface(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            for name, wireless, device in (("lo", False, False), ("eth0", False, True), ("wlan0", True, True),
                                           ("docker0", False, False)):
                os.makedirs(os.path.join(d, name, "wireless" if wireless else "x"))
                if device:
                    os.makedirs(os.path.join(d, name, "device"))
            self.assertEqual(netsetup.wired_interface(d), "eth0")
            self.assertIsNone(netsetup.wired_interface(os.path.join(d, "missing")))

    def test_hostapd_5ghz_wide_and_basic(self):
        cfg, _ = self.pi_cfg()
        conf = netsetup.hostapd_conf("wlan1", cfg, "5", 36)
        for line in ("interface=wlan1", "ssid=LPS-Basic", "country_code=IT", "wpa_passphrase=secret123", "hw_mode=a",
                     "channel=36", "ht_capab=[HT40+][SHORT-GI-20][SHORT-GI-40]", "vht_oper_centr_freq_seg0_idx=42"):
            self.assertIn(line + "\n", conf)
        self.assertIn("ht_capab=[HT40-]", netsetup.hostapd_conf("wlan1", cfg, "5", 40))
        basic = netsetup.hostapd_conf("wlan1", cfg, "5", 36, wide=False)
        self.assertNotIn("vht", basic)
        self.assertNotIn("ht_capab", basic)
        g = netsetup.hostapd_conf("wlan0", cfg, "2.4", 6)
        self.assertIn("hw_mode=g\n", g)
        self.assertNotIn("HT40", g)

    def test_dnsmasq(self):
        cfg, _ = self.pi_cfg()
        self.assertEqual(cfg.dhcp_router, "none")
        cfg.dhcp_router = "self"
        conf = netsetup.dnsmasq_conf("wlan1", cfg, "/tmp/leases")
        for line in ("interface=wlan1", "port=0", "dhcp-range=set:ap1,192.168.50.100,192.168.50.199,255.255.255.0,720m",
                     "dhcp-option=tag:ap1,option:router,192.168.50.1", "dhcp-leasefile=/tmp/leases"):
            self.assertIn(line + "\n", conf)
        self.assertNotIn("ap2", conf)
        cfg.dhcp_router = "none"
        self.assertIn("dhcp-option=tag:ap1,option:router\n", netsetup.dnsmasq_conf("wlan1", cfg))

    def wifi2_cfg(self, **values):
        from lpsbasic.default_ini import set_value
        text = default_ini("pi", "secret123")
        for k, v in values.items():
            text = set_value(text, "Second Wi-Fi", k, v)
        errors = []
        cfg = C.parse(text, "pi", errors)
        self.assertEqual(errors, [])
        return cfg

    def test_dnsmasq_with_second_access_point(self):
        cfg = self.wifi2_cfg(mode="access_point", ssid="LPS-2G", password="other1234")
        cfg.dhcp_router = "self"
        conf = netsetup.dnsmasq_conf("wlan1", cfg, "/tmp/leases", second_iface="wlan0")
        for line in ("interface=wlan1", "interface=wlan0",
                     "dhcp-range=set:ap2,192.168.51.100,192.168.51.199,255.255.255.0,720m",
                     "dhcp-option=tag:ap2,option:router,192.168.51.1"):
            self.assertIn(line + "\n", conf)
        g = netsetup.hostapd_conf("wlan0", cfg, "2.4", cfg.wifi2_channel, ssid=cfg.wifi2_ssid, password=cfg.wifi2_password)
        self.assertIn("ssid=LPS-2G\n", g)
        self.assertIn("wpa_passphrase=other1234\n", g)
        self.assertIn("channel=1\n", g)

    def test_second_interface(self):
        both = [("wlan1", True), ("wlan0", False)]
        self.assertEqual(netsetup.choose_second_interface("auto", both, "wlan1"), ("wlan0", None))
        self.assertEqual(netsetup.choose_second_interface("auto", both, None), ("wlan0", None))   # built-in first
        self.assertEqual(netsetup.choose_second_interface("auto", both, "wlan0"), ("wlan1", None))
        name, problem = netsetup.choose_second_interface("auto", [("wlan0", False)], "wlan0")
        self.assertIsNone(name)
        self.assertIn("no second Wi-Fi adapter", problem)
        self.assertIn("already used by [AccessPoint]", netsetup.choose_second_interface("wlan1", both, "wlan1")[1])
        self.assertIn("not found", netsetup.choose_second_interface("wlan5", both, "wlan1")[1])

    def test_client_keyfile(self):
        text = netsetup.client_keyfile("wlan0", "Home Net", "pass\\word1")
        for line in ("id=lps-basic-client", "interface-name=wlan0", "ssid=Home Net", "key-mgmt=wpa-psk",
                     "psk=pass\\\\word1", "method=auto", "autoconnect-priority=100"):
            self.assertIn(line + "\n", text)
        self.assertEqual(text, netsetup.client_keyfile("wlan0", "Home Net", "pass\\word1"))   # same uuid: no churn
        self.assertNotIn("wifi-security", netsetup.client_keyfile("wlan0", "Cafe", ""))
        fixed = netsetup.client_keyfile("wlan0", "Home Net", "pass\\word1", "192.168.1.50")
        for line in ("method=manual", "address1=192.168.1.50/24", "never-default=true"):
            self.assertIn(line + "\n", fixed)
        self.assertNotIn("method=auto\n[ipv6]", fixed)
        self.assertIn("ssid=\\s lead\n", netsetup.client_keyfile("wlan0", "  lead", ""))

    def test_device_show(self):
        self.assertEqual(netsetup.parse_device_show("100 (connected)\nlps-basic-client\n192.168.1.219/24\n"),
                         (100, "lps-basic-client", "192.168.1.219"))
        self.assertEqual(netsetup.parse_device_show("30 (disconnected)\n\n"), (30, "", ""))
        self.assertEqual(netsetup.parse_device_show(""), (0, "", ""))

    def test_radio_plan_falls_back_to_2_4(self):
        cfg, _ = self.pi_cfg()
        self.assertEqual(netsetup.radio_plan(cfg, True), ("5", 36, ""))
        band, ch, note = netsetup.radio_plan(cfg, False)
        self.assertEqual((band, ch), ("2.4", 6))
        self.assertIn("no 5 GHz", note)

    def test_interfaces(self):
        root = tempfile.mkdtemp()
        try:
            def add(name, device, wireless=True):
                os.makedirs(os.path.join(root, name))
                devdir = os.path.join(root, "devices", device)
                os.makedirs(devdir)
                os.symlink(devdir, os.path.join(root, name, "device"))
                if wireless:
                    os.makedirs(os.path.join(root, name, "wireless"))
            try:
                add("wlan0", "platform/soc/mmc1")
            except (OSError, NotImplementedError):
                self.skipTest("symbolic links not available")
            add("wlan1", "platform/usb1/1-1.3")
            add("eth0", "platform/usb1/1-1.1", wireless=False)
            found = netsetup.wireless_interfaces(root)
            self.assertEqual(found, [("wlan1", True), ("wlan0", False)])
            self.assertEqual(netsetup.choose_interface("auto", found), ("wlan1", True, None))
            self.assertEqual(netsetup.choose_interface("auto", found[1:]), ("wlan0", False, None))
            self.assertEqual(netsetup.choose_interface("wlan0", found), ("wlan0", False, None))
            self.assertIn("wlan5 not found (available: wlan1, wlan0)", netsetup.choose_interface("wlan5", found)[2])
            self.assertIn("no Wi-Fi interface found", netsetup.choose_interface("auto", [])[2])
        finally:
            shutil.rmtree(root, ignore_errors=True)

    def test_leases(self):
        d = tempfile.mkdtemp()
        try:
            p = os.path.join(d, "leases")
            with open(p, "w") as f:
                f.write("2000 aa:bb 192.168.50.101 EOS-R6 01:aa\n1000 cc:dd 192.168.50.102 * *\n10 ee 192.168.50.9 old *\n")
            self.assertEqual(netsetup.read_leases(p, now=500), [
                {"ip": "192.168.50.101", "mac": "aa:bb", "name": "EOS-R6"},
                {"ip": "192.168.50.102", "mac": "cc:dd", "name": ""}])
        finally:
            shutil.rmtree(d, ignore_errors=True)

    def test_only_network_errors_stop_the_access_point(self):
        errors = ["Line 3: [Transition] type = 'X' is not valid",
                  "Line 9: unknown setting 'pasword' in [AccessPoint] (did you mean password?)."]
        self.assertEqual(netsetup.network_errors(errors), errors[1:])
        self.assertEqual(netsetup.network_errors(["The file cannot be read: x"]), ["The file cannot be read: x"])


if __name__ == "__main__":
    unittest.main()


SCAN = """BSS 11:11:11:11:11:01(on wlan1)
\tlast seen: 120 ms ago
\tfreq: 2412
\tsignal: -45.00 dBm
\tSSID: neighbour-strong
\tHT operation:
\t\t * primary channel: 1
\t\t * secondary channel offset: no secondary
BSS 11:11:11:11:11:02(on wlan1)
\tfreq: 2437.0
\tsignal: -82.00 dBm
\tSSID: far-away
BSS 11:11:11:11:11:03(on wlan1)
\tfreq: 2462
\tsignal: -60.00 dBm
\tSSID: wide-on-11
\tHT operation:
\t\t * primary channel: 11
\t\t * secondary channel offset: below
BSS 11:11:11:11:11:04(on wlan1)
\tfreq: 5180
\tsignal: -55.00 dBm
\tSSID: office-5g
BSS 11:11:11:11:11:05(on wlan1)
\tfreq: 5745
\tsignal: -50.00 dBm
\tSSID: outside-our-block
"""


class AutoChannelTest(unittest.TestCase):
    def test_parse_scan(self):
        self.assertEqual(netsetup.parse_scan(SCAN), [(1, -45.0, ""), (6, -82.0, ""), (11, -60.0, "below"),
                                                    (36, -55.0, ""), (149, -50.0, "")])
        self.assertEqual(netsetup.parse_scan(""), [])
        self.assertEqual((netsetup.freq_channel(2484), netsetup.freq_channel(5240), netsetup.freq_channel(900)), (14, 48, 0))

    def test_quietest_channel(self):
        nets = netsetup.parse_scan(SCAN)
        ch, detail = netsetup.choose_channel(nets, "2.4")
        self.assertEqual(ch, 6)           # 1: strong network; 11: 40 MHz network reaching down to 7; 6: one far away
        self.assertIn("3 network(s) heard on 2.4 GHz", detail)
        ch, detail = netsetup.choose_channel(nets, "5")
        self.assertEqual(ch, 40)          # 36 is taken; 149 is outside our 36 - 48 block
        self.assertIn("36: -55 dBm", detail)

    def test_wide_neighbour_counts_on_both_halves(self):
        s = netsetup.channel_scores([(1, -50.0, "above")], "2.4")   # 40 MHz on 1 + 5
        self.assertGreater(s[6], 0)
        self.assertEqual(s[11], 0)
        self.assertEqual(netsetup.channel_scores([(1, -50.0, "")], "2.4")[6], 0)

    def test_nothing_around_and_ties(self):
        self.assertEqual(netsetup.choose_channel([], "2.4"), (1, "0 network(s) heard on 2.4 GHz; interference 1: free, 6: free, 11: free"))
        self.assertEqual(netsetup.choose_channel([], "5")[0], 36)

    def test_second_network_avoids_the_first(self):
        self.assertEqual(netsetup.choose_channel([], "2.4", avoid=[1])[0], 6)
        self.assertEqual(netsetup.choose_channel([(11, -40.0, "")], "2.4", avoid=[1])[0], 6)
        self.assertEqual(netsetup.choose_channel([(6, -40.0, "")], "2.4", avoid=[1])[0], 11)

    def test_scan_failure_uses_the_fallback(self):
        from unittest import mock
        with mock.patch.object(netsetup, "scan", return_value=""):
            self.assertEqual(netsetup.auto_channel("wlan1", "5", 36), (36, "Channel auto: the Wi-Fi scan failed, channel 36 is used."))
        with mock.patch.object(netsetup, "scan", return_value=SCAN):
            self.assertEqual(netsetup.auto_channel("wlan1", "2.4", 6), (6, ""))

    def test_settings(self):
        base = default_ini("pi", "secret123")
        cfg = C.parse(base, "pi", [])
        self.assertTrue(cfg.ap_channel_auto and cfg.wifi2_channel_auto)
        self.assertIn("\nchannel = auto\n", base)
        from lpsbasic.default_ini import set_value
        for value, auto, channel in (("AUTO", True, 36), ("", True, 36), ("44", False, 44)):
            errors = []
            cfg = C.parse(set_value(base, "AccessPoint", "channel", value), "pi", errors)
            self.assertEqual((errors, cfg.ap_channel_auto, cfg.ap_channel), ([], auto, channel), value)
