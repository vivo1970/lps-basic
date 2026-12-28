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
        self.assertIn("Wi-Fi network for the camera:  LPS-Basic   (5 GHz, channel 36, wlan1)", lines)
        self.assertIn("DHCP: gives the camera an address from 192.168.50.100 to 192.168.50.199", lines)
        self.assertIn("Connected to the Wi-Fi: 192.168.50.123 (EOS-R6)", lines)
        self.assertIn("Camera FTP settings:  server 127.0.0.1   port %d   user camera" % self.cfg.ftp_port, lines)
        self.assertEqual(s.problems(), [])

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
        conf = netsetup.dnsmasq_conf("wlan1", cfg, "/tmp/leases")
        for line in ("interface=wlan1", "port=0", "dhcp-range=192.168.50.100,192.168.50.199,255.255.255.0,720m",
                     "dhcp-option=option:router,192.168.50.1", "dhcp-leasefile=/tmp/leases"):
            self.assertIn(line + "\n", conf)
        cfg.dhcp_router = "none"
        self.assertIn("dhcp-option=option:router\n", netsetup.dnsmasq_conf("wlan1", cfg))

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
