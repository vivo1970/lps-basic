import unittest
from unittest import mock

from lpsbasic import config as C
from lpsbasic import qr, startqr


class StartQrTest(unittest.TestCase):
    def test_wifi_text(self):
        self.assertEqual(startqr.wifi_text("LPS-Basic", "password1"), "WIFI:T:WPA;S:LPS-Basic;P:password1;;")
        self.assertEqual(startqr.wifi_text('a;b,c:d"e\\f', 'p;w'), r'WIFI:T:WPA;S:a\;b\,c\:d\"e\\f;P:p\;w;;')
        self.assertEqual(startqr.wifi_text("Open", ""), "WIFI:T:nopass;S:Open;;")

    def test_ftp_text(self):
        self.assertEqual(startqr.ftp_text("192.168.50.1", 21, "camera", "camera"), "ftp://camera:camera@192.168.50.1/")
        self.assertEqual(startqr.ftp_text("192.168.1.5", 2121, "a b", "p@ss:w/rd%"), "ftp://a%20b:p%40ss%3Aw%2Frd%25@192.168.1.5:2121/")
        self.assertEqual(startqr.ftp_text("10.0.0.1", 21, "anonymous", ""), "ftp://anonymous@10.0.0.1/")

    def test_card(self):
        c = startqr.card(startqr.SEND, [(startqr.ftp_text("192.168.50.1", 21, "camera", "camera"), "192.168.50.1")])
        self.assertEqual(c[0:2], ("send", "LPS Send"))
        self.assertEqual(c[2][0], (qr.encode("ftp://camera:camera@192.168.50.1/"), "192.168.50.1"))
        self.assertIsNone(startqr.card(startqr.WIFI, []))
        self.assertIsNone(startqr.card(startqr.WIFI, [("x" * 400, "too long")]))

    def session(self, platform="pi"):
        from lpsbasic.app import Session
        s = Session.__new__(Session)
        s.platform = platform
        s.cfg = C.Config()
        s.cfg.ap_password, s.cfg.server_address, s.cfg.builtin_ap_wifi = "secret123", "192.168.50.1", True
        s.cfg.builtin_ftp_server = True
        s.services = type("Services", (), {"ftp_running": True})()
        return s

    def test_cards_of_the_pi(self):
        s = self.session()
        with mock.patch("lpsbasic.services.local_addresses", lambda configured: [configured] if configured else ["192.168.1.206"]), \
                mock.patch("lpsbasic.webedit.read_status", lambda: {"state": "running", "port": 80, "wanted": 80}):
            self.assertEqual(s._wifi_qr(), [("WIFI:T:WPA;S:LPS-Basic;P:secret123;;", "LPS-Basic")])
            self.assertEqual(s._send_qr(), [("ftp://camera:camera@192.168.50.1/", "192.168.50.1")])
            self.assertEqual([c[1] for c in s._start_cards()], ["Wi-Fi", "LPS Send", "Settings"])
            s.cfg.wifi2_mode, s.cfg.wifi2_ssid, s.cfg.wifi2_password, s.cfg.wifi2_address = "access_point", "Hall", "hall12345", "192.168.51.1"
            s.cfg.ftp_port = 2121
            self.assertEqual([c for _, c in s._wifi_qr()], ["LPS-Basic", "Hall"])
            self.assertEqual(s._send_qr(), [("ftp://camera:camera@192.168.50.1:2121/", "192.168.50.1:2121"),
                                            ("ftp://camera:camera@192.168.51.1:2121/", "192.168.51.1:2121")])

    def test_no_card_without_the_service(self):
        s = self.session()
        s.services = type("Services", (), {"ftp_running": False})()
        self.assertEqual(s._send_qr(), [])
        s.cfg.builtin_ap_wifi = False
        self.assertEqual(s._wifi_qr(), [])
        d = self.session("linux")
        with mock.patch("lpsbasic.services.local_addresses", lambda configured: ["192.168.1.20", "10.0.0.2", "10.0.0.3"]):
            d.cfg.server_address = ""
            self.assertEqual(d._wifi_qr(), [])                       # a desktop does not create the Wi-Fi
            self.assertEqual([c for _, c in d._send_qr()], ["192.168.1.20", "10.0.0.2"])
            self.assertEqual([c[0] for c in d._start_cards()], ["send"])


if __name__ == "__main__":
    unittest.main()
