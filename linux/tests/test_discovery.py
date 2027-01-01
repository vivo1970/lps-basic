import json
import os
import shutil
import socket
import tempfile
import threading
import unittest
from unittest import mock

from lpsbasic import discovery as D
from lpsbasic import webedit
from lpsbasic.default_ini import default_ini

FIELDS = {"product": "lps-basic", "name": "Live Photo Show Basic", "version": "0.3.4", "platform": "pi",
          "device_name": "Stage left", "port": 8080}

IP_OUTPUT = """1: lo    inet 127.0.0.1/8 scope host lo\\       valid_lft forever preferred_lft forever
2: eth0    inet 192.168.1.206/24 brd 192.168.1.255 scope global dynamic eth0\\       valid_lft 80000sec
3: wlan0    inet 192.168.50.1/24 brd 192.168.50.255 scope global wlan0\\       valid_lft forever
"""


class ProtocolTest(unittest.TestCase):
    def test_private_addresses(self):
        for a in ("10.1.2.3", "172.16.0.1", "172.31.255.255", "192.168.50.23", "169.254.1.1", "127.0.0.1"):
            self.assertTrue(D.is_private(a), a)
        for a in ("8.8.8.8", "172.32.0.1", "172.15.0.1", "100.64.0.1", "192.169.0.1", "::1", "1.2.3", "a.b.c.d", "10.0.0.300"):
            self.assertFalse(D.is_private(a), a)

    def test_reply(self):
        data = D.reply_bytes(FIELDS)
        # the same bytes in every edition: compact JSON, the fields in this order
        self.assertEqual(data, b'{"lps_discovery":1,"product":"lps-basic","name":"Live Photo Show Basic","version":"0.3.4",'
                               b'"platform":"pi","device_name":"Stage left","port":8080}')
        d = D.parse_reply(data, "192.168.50.1")
        self.assertEqual(d["url"], "http://192.168.50.1:8080/")
        self.assertEqual(D.parse_reply(D.reply_bytes(dict(FIELDS, port=80)), "192.168.1.206")["url"], "http://192.168.1.206/")
        self.assertEqual((d["device_name"], d["product"], d["port"]), ("Stage left", "lps-basic", 8080))
        long = D.parse_reply(D.reply_bytes(dict(FIELDS, device_name="x" * 200)), "10.0.0.1")
        self.assertEqual(len(long["device_name"]), D.MAX_TEXT)
        self.assertEqual(D.parse_reply(D.reply_bytes(dict(FIELDS, device_name="Bühne")), "10.0.0.1")["device_name"], "Bühne")

    def test_bad_replies(self):
        for data in (b"", b"LPS-DISCOVER 1", b"\xff\xfe", b"[1]", b'{"lps_discovery":2,"port":8080}',
                     b'{"lps_discovery":1}', b'{"lps_discovery":1,"port":0}', b'{"lps_discovery":1,"port":70000}',
                     b'{"lps_discovery":1,"port":"8080"}', b'{"lps_discovery":1,"port":true}'):
            self.assertIsNone(D.parse_reply(data, "10.0.0.1"), data)

    def test_answer(self):
        r = D.Responder(lambda: FIELDS)
        self.assertIsNone(r.answer(b"HELLO", "192.168.1.10", now=0))
        self.assertIsNone(r.answer(D.REQUEST, "8.8.8.8", now=0))             # never through a router
        self.assertEqual(r.answer(D.REQUEST + b"\n", "192.168.1.10", now=0), D.reply_bytes(FIELDS))
        for i in range(D.MAX_REPLIES_PER_S - 1):
            self.assertIsNotNone(r.answer(D.REQUEST, "192.168.1.10", now=0.1))
        self.assertIsNone(r.answer(D.REQUEST, "192.168.1.10", now=0.2))      # at most 10 a second
        self.assertIsNotNone(r.answer(D.REQUEST, "192.168.1.10", now=1.5))
        self.assertIsNone(D.Responder(lambda: None).answer(D.REQUEST, "192.168.1.10"))

    def test_one_self(self):
        def dev(address, me, name="HP"):
            return {"address": address, "self": me, "device_name": name}
        many = [dev("127.0.0.1", True), dev("192.168.56.1", True), dev("192.168.1.204", True), dev("192.168.1.206", False, "lps")]
        self.assertEqual([d["address"] for d in D.one_self(many, "192.168.1.204")], ["192.168.1.204", "192.168.1.206"])
        self.assertEqual([d["address"] for d in D.one_self(many, None)], ["192.168.56.1", "192.168.1.206"])
        self.assertEqual([d["address"] for d in D.one_self([dev("127.0.0.1", True), dev("169.254.3.4", True)], None)], ["127.0.0.1"])
        two = [dev("192.168.1.5", False, "lps"), dev("192.168.50.9", False, "lps")]      # two devices with the same name stay
        self.assertEqual(D.one_self(two, None), two)
        self.assertTrue(D.is_local("127.0.0.1"))
        self.assertFalse(D.is_local("192.0.2.77"))
        p = D.primary_address()
        self.assertTrue(p is None or D.is_private(p) or p.count(".") == 3)

    def test_addresses(self):
        self.assertEqual(D.broadcast_addresses(IP_OUTPUT), ["192.168.1.255", "192.168.50.255", "255.255.255.255"])
        self.assertEqual(D.broadcast_addresses(""), ["255.255.255.255"])
        self.assertTrue({"127.0.0.1", "192.168.1.206", "192.168.50.1"} <= D.local_addresses(IP_OUTPUT))


class SocketTest(unittest.TestCase):
    def test_discover_on_loopback(self):
        a = D.Responder(lambda: FIELDS, port=0)
        b = D.Responder(lambda: dict(FIELDS, device_name="Another", port=8081, product="lps-send"), port=0)
        pa, pb = a.start(), b.start()
        try:
            found = D.discover(targets=[("127.0.0.1", pa), ("127.0.0.1", pb)], wait=0.6, own_port=8080)
        finally:
            a.stop()
            b.stop()
        self.assertEqual([d["device_name"] for d in found], ["Stage left", "Another"])   # this device first
        self.assertEqual([d["self"] for d in found], [True, False])
        self.assertEqual(found[1]["url"], "http://127.0.0.1:8081/")

    def test_nothing_found(self):
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.bind(("127.0.0.1", 0))                       # a port where nobody answers
        try:
            self.assertEqual(D.discover(targets=[s.getsockname()], wait=0.3), [])
        finally:
            s.close()


class WebTest(unittest.TestCase):
    def test_api_devices(self):
        d = tempfile.mkdtemp()
        try:
            path = os.path.join(d, "lps-basic.ini")
            with open(path, "w", newline="\n") as f:
                f.write(default_ini("pi", "secret123", "DE"))
            srv = webedit.make_server(path, "pi", 0, "127.0.0.1")
            threading.Thread(target=srv.serve_forever, daemon=True).start()
            try:
                import base64, http.client
                with mock.patch.object(D, "discover", return_value=[{"device_name": "x"}]) as m:
                    c = http.client.HTTPConnection("127.0.0.1", srv.server_address[1], timeout=10)
                    c.request("GET", "/api/devices", headers={"Authorization": "Basic " + base64.b64encode(b"a:livephotoshow").decode()})
                    r = c.getresponse()
                    self.assertEqual((r.status, json.loads(r.read())), (200, {"devices": [{"device_name": "x"}]}))
                    c.close()
                    self.assertEqual(m.call_args.kwargs["own_port"], srv.server_address[1])
            finally:
                srv.shutdown()
                srv.server_close()
            with mock.patch.object(D.Responder, "start", return_value=0):
                resp = webedit.start_responder(path, "pi", 8080)
                fields = resp.fields()
            self.assertEqual((fields["product"], fields["platform"], fields["port"]), ("lps-basic", "pi", 8080))
            with mock.patch.object(D.Responder, "start", side_effect=OSError("in use")):
                self.assertIsNone(webedit.start_responder(path, "pi", 8080))
        finally:
            shutil.rmtree(d, ignore_errors=True)
