"""Copy the settings to other devices (copyto.py, POST /api/copy): two real settings pages on 127.0.0.1."""
import base64
import http.client
import json
import os
import shutil
import socket
import tempfile
import threading
import unittest

from lpsbasic import copyto
from lpsbasic import webedit
from lpsbasic.default_ini import default_ini, set_value
from lpsbasic.ini import IniFile


class Page:
    """A settings page of a device (its own file and server)."""

    def __init__(self, platform, name, password=""):
        self.dir = tempfile.mkdtemp()
        self.path = os.path.join(self.dir, "lps-basic.ini")
        text = set_value(default_ini(platform, "secret123", "DE"), "Display", "device_name", name)
        if password:
            text = set_value(text, "Web", "password", password)
        with open(self.path, "w", newline="\n") as f:
            f.write(text)
        self.srv = webedit.make_server(self.path, platform, 0, "127.0.0.1")
        self.url = "http://127.0.0.1:%d/" % self.srv.server_address[1]
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()

    def get(self, section, key):
        with open(self.path, encoding="utf-8") as f:
            return IniFile.parse(f.read()).get(section, key)

    def set(self, section, key, value):
        with open(self.path, encoding="utf-8") as f:
            text = f.read()
        with open(self.path, "w", newline="\n", encoding="utf-8") as f:
            f.write(set_value(text, section, key, value))

    def close(self):
        self.srv.shutdown()
        self.srv.server_close()
        shutil.rmtree(self.dir, ignore_errors=True)


class CopyTest(unittest.TestCase):
    def setUp(self):
        self.a = Page("pi", "Stage left")
        self.b = Page("pi", "Stage right")

    def tearDown(self):
        self.a.close()
        self.b.close()

    def post_copy(self, body, password="livephotoshow"):
        port = self.a.srv.server_address[1]
        c = http.client.HTTPConnection("127.0.0.1", port, timeout=60)
        c.request("POST", "/api/copy", body=json.dumps(body), headers={
            "Authorization": "Basic " + base64.b64encode(("x:" + password).encode()).decode(),
            "Content-Type": "application/json", "X-LPS": "1"})
        r = c.getresponse()
        raw = r.read()
        c.close()
        try:
            return r.status, json.loads(raw)
        except ValueError:
            return r.status, raw.decode()

    def test_target_base(self):
        self.assertEqual(copyto.target_base("http://192.168.1.206/"), "http://192.168.1.206:80")
        self.assertEqual(copyto.target_base("http://10.0.0.5:8081/"), "http://10.0.0.5:8081")
        for bad in ("http://8.8.8.8/", "https://192.168.1.2/", "http://example.com/", "http://192.168.1.2:70000/",
                    "http://192.168.1.2/api/save", "file:///etc/passwd"):
            with self.assertRaises(ValueError, msg=bad):
                copyto.target_base(bad)

    def test_copy_to_another_pi(self):
        # the settings of A: a transition and a duration; B still has the defaults
        values = {"Transition.type": "SLIDE_LEFT", "Transition.duration_ms": "1200", "Display.device_name": "Stage left"}
        status, r = self.post_copy({"targets": [self.b.url], "values": values, "password": ""})
        self.assertEqual(status, 200)
        res = r["results"][0]
        self.assertEqual((res["status"], res["device_name"], res["count"]), ("copied", "Stage right", 3))
        self.assertEqual((self.b.get("Transition", "type"), self.b.get("Transition", "duration_ms")), ("SLIDE_LEFT", "1200"))
        # copying again: nothing to change
        values.pop("Display.device_name")
        status, r = self.post_copy({"targets": [self.b.url], "values": values, "password": ""})
        self.assertEqual(r["results"][0]["status"], "same")

    def test_device_checks_the_settings(self):
        status, r = self.post_copy({"targets": [self.b.url], "values": {"Transition.duration_ms": "abc"}, "password": ""})
        res = r["results"][0]
        self.assertEqual(res["status"], "errors")
        self.assertIn("duration_ms", res["message"])
        self.assertNotEqual(self.b.get("Transition", "duration_ms"), "abc")

    def test_password_of_the_other_device(self):
        self.b.set("Web", "password", "their-pass")
        values = {"Transition.type": "CUT"}
        _, r = self.post_copy({"targets": [self.b.url], "values": values, "password": ""})
        self.assertEqual(r["results"][0]["status"], "password")
        _, r = self.post_copy({"targets": [self.b.url], "values": values, "password": "their-pass"})
        self.assertEqual(r["results"][0]["status"], "copied")
        # also giving them the page password of this device
        _, r = self.post_copy({"targets": [self.b.url], "values": {"Web.password": "same-for-all"}, "password": "their-pass"})
        self.assertEqual(r["results"][0]["status"], "copied")
        self.assertEqual(self.b.get("Web", "password"), "same-for-all")

    def test_only_the_same_kind_unreachable_invalid(self):
        other = Page("linux", "Laptop")
        try:
            free = socket.socket()
            free.bind(("127.0.0.1", 0))
            closed = "http://127.0.0.1:%d/" % free.getsockname()[1]
            free.close()
            _, r = self.post_copy({"targets": [other.url, closed, "http://8.8.8.8/"], "values": {"Transition.type": "CUT"}, "password": ""})
            self.assertEqual([x["status"] for x in r["results"]], ["other", "unreachable", "invalid"])
            self.assertEqual(other.get("Transition", "type"), IniFile.parse(default_ini("linux", "")).get("Transition", "type"))
        finally:
            other.close()

    def test_bad_requests(self):
        for body in ({}, {"targets": [], "values": {}}, {"targets": "x", "values": {}}, {"targets": [self.b.url], "values": []},
                     {"targets": [self.b.url] * 51, "values": {}}):
            self.assertEqual(self.post_copy(body)[0], 400, body)
        self.assertEqual(self.post_copy({"targets": [self.b.url], "values": {}}, password="wrong-pass")[0], 401)

    def test_info_lists_copy(self):
        c = http.client.HTTPConnection("127.0.0.1", self.a.srv.server_address[1], timeout=10)
        c.request("GET", "/api/info", headers={"Authorization": "Basic " + base64.b64encode(b"x:livephotoshow").decode()})
        self.assertIn("copy", json.loads(c.getresponse().read())["features"])
        c.close()

    def test_schema_marks_what_each_device_keeps(self):
        from lpsbasic import settings_schema as S
        for platform in ("pi", "windows", "linux", "android"):
            sc = S.for_platform(platform)
            keep = [(sec["name"], x["key"]) for sec in sc["sections"] for x in sec["settings"]
                    if sec.get("copy") is False or x.get("copy") is False]
            for must in (("Display", "device_name"), ("Web", "password"), ("Web", "port"), ("Web", "editor")):
                self.assertIn(must, keep, platform)
            self.assertNotIn(("Transition", "type"), keep)
        pi = S.for_platform("pi")
        pi_keep = [(sec["name"], x["key"]) for sec in pi["sections"] for x in sec["settings"]
                   if sec.get("copy") is False or x.get("copy") is False]
        for screen in ("fullscreen", "hide_cursor", "window_width", "window_height", "screen_rotation", "monitor"):
            self.assertIn(("Display", screen), pi_keep)     # its screen or window: each device keeps its own
        self.assertIn(("AccessPoint", "ssid"), [(sec["name"], x["key"]) for sec in pi["sections"] for x in sec["settings"] if sec.get("copy") is False])


if __name__ == "__main__":
    unittest.main()
