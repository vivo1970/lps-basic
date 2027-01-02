import base64
import http.client
import json
import os
import shutil
import socket
import tempfile
import threading
import unittest

from lpsbasic import config as C
from lpsbasic import webedit
from lpsbasic.default_ini import default_ini, set_value


class WebEditorTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.path = os.path.join(self.dir, "lps-basic.ini")
        text = set_value(default_ini("pi", "secret123", "DE"), "AccessPoint", "ssid", "My Show")
        with open(self.path, "w", newline="\n") as f:
            f.write(text)
        self.srv = webedit.make_server(self.path, "pi", 0, "127.0.0.1")
        self.port = self.srv.server_address[1]
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()

    def tearDown(self):
        self.srv.shutdown()
        self.srv.server_close()
        shutil.rmtree(self.dir, ignore_errors=True)

    def call(self, method, path, body=None, password="livephotoshow", header=True):
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        h = {}
        if password is not None:
            h["Authorization"] = "Basic " + base64.b64encode(("any:" + password).encode()).decode()
        if body is not None:
            h["Content-Type"] = "application/json"
            if header:
                h["X-Requested-With"] = "lps-basic"
            body = json.dumps(body)
        c.request(method, path, body=body, headers=h)
        r = c.getresponse()
        data = r.read()
        c.close()
        try:
            return r.status, json.loads(data)
        except ValueError:
            return r.status, data.decode()

    def file(self):
        with open(self.path) as f:
            return f.read()

    def test_password_required(self):
        self.assertEqual(self.call("GET", "/", password=None)[0], 401)
        self.assertEqual(self.call("GET", "/api/settings", password="wrong-pass")[0], 401)
        status, page = self.call("GET", "/")
        self.assertEqual(status, 200)
        self.assertIn("<textarea", page)

    def test_buttons(self):
        status, page = self.call("GET", "/")
        for button in ("save", "undo", "defaults", "mode", "restart", "delete", "export", "import", "devices"):
            self.assertIn('id="%s"' % button, page)
        self.assertIn('id="form"', page)
        self.assertNotIn("{{", page)                          # a static page: everything comes from /api/info
        status, info = self.call("GET", "/api/info")
        self.assertEqual((info["website"], info["contact"]), ("https://www.andreavivoda.com/", "info@andreavivoda.com"))
        self.assertEqual(info["features"], ["export", "import", "photos", "space", "devices", "copy", "restart"])

    def _photos_setup(self):
        photos = os.path.join(self.dir, "photos")
        os.makedirs(os.path.join(photos, "100NZ6"))
        sizes = {"a.jpg": 1000, "b.NEF": 3000, "notes.txt": 10, os.path.join("100NZ6", "c.JPG"): 500,
                 ".d.jpg.1234abcd.lps-part": 50, ".e.jpg.1234abcd.lps-part": 70}
        for name, n in sizes.items():
            with open(os.path.join(photos, name), "wb") as f:
                f.write(b"x" * n)
        old = os.path.join(photos, ".e.jpg.1234abcd.lps-part")      # an upload that ended long ago
        os.utime(old, (0, 1_000_000))
        with open(self.path) as f:
            text = f.read()
        with open(self.path, "w", newline="\n") as f:
            f.write(set_value(text, "Source", "location", photos))
        return photos

    def test_delete_photos(self):
        photos = self._photos_setup()
        os.environ.pop(webedit.PHOTOS_SERVICE_ENV, None)
        status, c = self.call("GET", "/api/photos")
        self.assertEqual(status, 200)
        self.assertEqual((c["count"], c["bytes"], c["folders"], c["note"]), (4, 4570, [photos], ""))
        self.assertEqual(self.call("POST", "/api/delete-photos", {}, header=False)[0], 403)   # without the page's header
        self.assertEqual(self.call("POST", "/api/delete-photos", {}, password="wrong-pass")[0], 401)
        self.assertTrue(os.path.exists(os.path.join(photos, "a.jpg")))
        status, d = self.call("POST", "/api/delete-photos", {})
        self.assertEqual(status, 200)
        self.assertEqual((d["deleted"], d["bytes"], d["failed"]), (4, 4570, 0))
        left = sorted(os.listdir(photos))
        self.assertEqual(left, [".d.jpg.1234abcd.lps-part", "notes.txt"])   # recent upload and other files kept
        self.assertTrue(os.path.isdir(photos))                               # the folder itself stays
        self.assertEqual(self.call("GET", "/api/photos")[1]["count"], 0)

    def test_delete_photos_external_folder(self):
        # ftp_server = external: the folder of the other FTP program, with the same rules
        photos = self._photos_setup()
        os.environ.pop(webedit.PHOTOS_SERVICE_ENV, None)
        with open(self.path) as f:
            text = f.read()
        with open(self.path, "w", newline="\n") as f:
            f.write(set_value(text, "Services", "ftp_server", "external"))
        status, c = self.call("GET", "/api/photos")
        self.assertEqual((status, c["count"], c["folders"], c["note"]), (200, 4, [photos], ""))
        status, d = self.call("POST", "/api/delete-photos", {})
        self.assertEqual((status, d["deleted"], d["failed"]), (200, 4, 0))
        self.assertEqual(sorted(os.listdir(photos)), [".d.jpg.1234abcd.lps-part", "notes.txt"])

    def test_delete_photos_never_in_main_folders(self):
        from lpsbasic import photos as P
        self.assertTrue(P.main_folder(os.path.expanduser("~")))
        self.assertTrue(P.main_folder(os.path.abspath(os.sep)))
        self.assertFalse(P.main_folder(os.path.join(os.path.expanduser("~"), "Pictures", "CameraPort")))
        with open(self.path) as f:
            text = f.read()
        with open(self.path, "w", newline="\n") as f:
            f.write(set_value(set_value(text, "Services", "ftp_server", "external"), "Source", "location", os.path.expanduser("~")))
        status, c = self.call("GET", "/api/photos")
        self.assertEqual((status, c["count"], c["folders"]), (200, 0, []))
        self.assertIn("a main folder of this device", c["note"])

    def test_device_name_space_export_import(self):
        with open(self.path) as f:
            text = f.read()
        with open(self.path, "w", newline="\n") as f:
            f.write(set_value(text, "Display", "device_name", "Studio <Pi>"))
        status, info = self.call("GET", "/api/info")
        self.assertEqual(info["device_name"], "Studio <Pi>")    # the page shows it as text (textContent), never as HTML
        self.assertEqual(info["here"], "on the Raspberry Pi")
        status, page = self.call("GET", "/")
        self.assertNotIn("innerHTML = info", page)
        os.environ.pop(webedit.PHOTOS_SERVICE_ENV, None)
        status, sp = self.call("GET", "/api/space")
        self.assertEqual(status, 200)
        self.assertEqual(sp["warn"], 2048 * 1048576)
        self.assertGreater(sp["free"], 0)
        self.assertGreaterEqual(sp["total"], sp["free"])
        self.assertNotIn("error", sp)
        # download to the browser: the saved file, with a file name
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        c.request("GET", "/api/download", headers={"Authorization": "Basic " + base64.b64encode(b"any:livephotoshow").decode()})
        r = c.getresponse()
        data = r.read()
        c.close()
        self.assertEqual(r.status, 200)
        self.assertEqual(data.decode(), self.file())
        self.assertRegex(r.getheader("Content-Disposition"), r'^attachment; filename="lps-basic-Studio-Pi-\d{8}-\d{6}\.ini"$')
        # copy on the device
        self.assertEqual(self.call("POST", "/api/export", {}, header=False)[0], 403)
        status, e = self.call("POST", "/api/export", {})
        self.assertEqual(status, 200)
        self.assertTrue(e["name"].startswith("lps-basic-Studio-Pi-"))
        self.assertEqual(e["folder"], os.path.join(self.dir, "lps-basic-exports"))
        status, lst = self.call("GET", "/api/exports")
        self.assertEqual([f["name"] for f in lst["files"]], [e["name"]])
        status, got = self.call("GET", "/api/exports/" + e["name"])
        self.assertEqual((status, got["text"]), (200, self.file()))
        self.assertEqual(self.call("GET", "/api/exports/lps-basic-x%2F..%2F..%2Flps-basic.ini")[0], 404)
        self.assertEqual(self.call("GET", "/api/exports/lps-basic.ini")[0], 404)
        # delete a copy (Import > Delete)
        self.assertEqual(self.call("POST", "/api/delete-export", {"name": e["name"]}, header=False)[0], 403)
        for bad in ("lps-basic.ini", "lps-basic-x/../../lps-basic.ini", "../lps-basic-a.ini", 5, None):
            self.assertEqual(self.call("POST", "/api/delete-export", {"name": bad})[0], 404, bad)
        self.assertTrue(os.path.isfile(self.path))
        self.assertEqual(self.call("POST", "/api/delete-export", {"name": e["name"]}), (200, {"deleted": e["name"]}))
        self.assertEqual(self.call("GET", "/api/exports")[1]["files"], [])
        self.assertEqual(self.call("POST", "/api/delete-export", {"name": e["name"]})[0], 404)

    def test_export_names_and_limit(self):
        import datetime
        t = datetime.datetime(2026, 12, 28, 9, 5, 7)
        self.assertEqual(webedit.export_file_name("Studio PC / à", t), "lps-basic-Studio-PC-20261228-090507.ini")
        self.assertEqual(webedit.export_file_name("***", t), "lps-basic-device-20261228-090507.ini")
        a = webedit.export_copy(self.path, "Pi", t)
        b = webedit.export_copy(self.path, "Pi", t)
        self.assertEqual((a, b), ("lps-basic-Pi-20261228-090507.ini", "lps-basic-Pi-20261228-090507-2.ini"))
        for i in range(webedit.MAX_EXPORTS + 3):
            webedit.export_copy(self.path, "Pi", t + datetime.timedelta(seconds=i + 1))
        self.assertEqual(len(webedit.exports(self.path)), webedit.MAX_EXPORTS)
        self.assertIsNone(webedit.read_export(self.path, "../lps-basic-evil.ini"))
        self.assertIsNone(webedit.read_export(self.path, "lps-basic.ini"))

    def test_logo_in_the_browser_tab(self):
        status, page = self.call("GET", "/")
        self.assertIn('<link rel="icon" href="/favicon.ico"', page)
        self.assertRegex(page, r'<header><button id="home" class="hidden"[^>]*>.*?</button><img id="logo"')   # Home (Android apps only), then the logo
        self.assertLess(page.index('<img id="logo"'), page.index('<h1 id="title"'))          # logo before name and version
        self.assertEqual(self.call("GET", "/api/info")[1]["logo"], "/logo.png")
        self.assertIn('<link rel="apple-touch-icon" href="/icon-180.png">', page)
        for path, ctype, magic in (("/favicon.ico", "image/x-icon", b"\x00\x00\x01\x00"),
                                   ("/icon-180.png", "image/png", b"\x89PNG"),
                                   ("/apple-touch-icon.png", "image/png", b"\x89PNG"),
                                   ("/logo.png", "image/png", b"\x89PNG")):
            c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
            c.request("GET", path)                      # no password: the logo is not secret
            r = c.getresponse()
            data = r.read()
            c.close()
            self.assertEqual((r.status, r.getheader("Content-Type")), (200, ctype), path)
            self.assertTrue(data.startswith(magic), path)
            self.assertIn("max-age", r.getheader("Cache-Control"))

    def test_load_check_save(self):
        status, body = self.call("GET", "/api/settings")
        self.assertEqual((status, body["errors"]), (200, []))
        good = body["text"].replace("type = FADE", "type = CUT")
        bad = body["text"].replace("type = FADE", "tipe = FADE")
        self.assertIn("did you mean type?", self.call("POST", "/api/check", {"text": bad})[1]["errors"][0]["text"])
        status, body = self.call("POST", "/api/save", {"text": bad})
        self.assertEqual(status, 422)
        self.assertNotIn("tipe", self.file())  # a file with errors is never saved
        self.assertEqual(self.call("POST", "/api/save", {"text": good})[0], 200)
        self.assertIn("type = CUT", self.file())
        self.assertTrue(os.path.exists(self.path + ".previous"))

    def test_post_needs_request_header(self):
        self.assertEqual(self.call("POST", "/api/save", {"text": "x"}, header=False)[0], 403)

    def test_defaults_keep_wifi_and_country(self):
        status, body = self.call("GET", "/api/defaults")
        errors = []
        cfg = C.parse(body["text"], "pi", errors)
        self.assertEqual(errors, [])
        self.assertEqual((cfg.ap_ssid, cfg.ap_password, cfg.ap_country), ("My Show", "secret123", "DE"))

    def test_page_password_follows_the_file(self):
        text = set_value(self.file(), "Web", "password", "page-pass-1")
        self.assertEqual(self.call("POST", "/api/save", {"text": text})[0], 200)
        self.assertEqual(self.call("GET", "/api/settings")[0], 401)
        self.assertEqual(self.call("GET", "/api/settings", password="page-pass-1")[0], 200)

    def test_broken_file_keeps_last_good_password(self):
        self.call("GET", "/api/settings")  # remembers the password
        with open(self.path, "w") as f:
            f.write("[Services]\nap_wifi = builtin\n[AccessPoint]\npassword = x\n")
        status, body = self.call("GET", "/api/settings")
        self.assertEqual(status, 200)
        self.assertTrue(body["errors"])


class SetValueTest(unittest.TestCase):
    def test_set_value(self):
        t = "[A]\nx = 1\n; y = old\n[B]\ny = 2\n"
        self.assertEqual(set_value(t, "A", "x", "9"), "[A]\nx = 9\n; y = old\n[B]\ny = 2\n")
        self.assertEqual(set_value(t, "A", "y", "5"), "[A]\nx = 1\n; y = old\ny = 5\n[B]\ny = 2\n")
        self.assertEqual(set_value(t, "C", "z", "3"), t + "\n[C]\nz = 3\n")


if __name__ == "__main__":
    unittest.main()


class WebPortTest(unittest.TestCase):
    """[Web] port used by another program: the next free port, shown on the start screen."""

    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.path = os.path.join(self.dir, "lps-basic.ini")
        with open(self.path, "w", newline="\n") as f:
            f.write(default_ini("pi", "secret123", "DE"))
        # a port held by "another program": any free port the system gives, but not so close to 65535 that the next
        # ports run out
        while True:
            self.busy = socket.socket()
            if hasattr(socket, "SO_EXCLUSIVEADDRUSE"):    # Windows: as a real program holding the port
                self.busy.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            self.busy.bind(("", 0))
            if self.busy.getsockname()[1] + webedit.PORT_TRIES < 65535:
                break
            self.busy.close()
        self.busy.listen(1)
        self.cfg = C.Config()
        self.cfg.web_port = self.busy.getsockname()[1]
        # the system gives ports from 32768 (Linux) or 49152 (Windows) up: the FTP passive ports 50000 - 50100, which
        # the page never takes, could leave no candidate at all; here they are far below
        self.cfg.ftp_passive_first, self.cfg.ftp_passive_last = 20000, 20100
        self.old_status = webedit.STATUS_FILE
        webedit.STATUS_FILE = os.path.join(self.dir, "status.json")

    def tearDown(self):
        webedit.STATUS_FILE = self.old_status
        self.busy.close()
        shutil.rmtree(self.dir, ignore_errors=True)

    def test_next_free_port_skipping_the_ftp_ports(self):
        self.cfg.builtin_ftp_server = True
        self.cfg.ftp_port = self.cfg.web_port + 1
        self.assertNotIn(self.cfg.ftp_port, webedit.candidate_ports(self.cfg))
        srv, port = webedit.open_server(self.path, "pi", self.cfg, "")
        try:
            self.assertGreater(port, self.cfg.web_port + 1)
            self.assertEqual(srv.server_address[1], port)
        finally:
            srv.server_close()

    def test_no_free_port(self):
        old = webedit.PORT_TRIES
        webedit.PORT_TRIES = 0
        try:
            with self.assertRaises(OSError):
                webedit.open_server(self.path, "pi", self.cfg, "")
        finally:
            webedit.PORT_TRIES = old

    def test_start_screen_line(self):
        from unittest import mock
        from lpsbasic.app import Session
        s = Session.__new__(Session)
        s.cfg = C.Config()
        s.cfg.ap_password, s.cfg.server_address = "secret123", "192.168.50.1"
        none = mock.patch("lpsbasic.services.local_addresses", lambda configured: [configured] if configured else [])
        with none:
            self.assertEqual(s._web_line(), "Settings in the browser:  http://192.168.50.1   (Password: livephotoshow, still the default: change it in the settings)")
            webedit.write_status({"state": "running", "port": 81, "wanted": 80, "busy_by": "lighttpd"})
            s.cfg.web_password = "own-pass"       # the user's own password is never shown
            self.assertEqual(s._web_line(), "Settings in the browser:  http://192.168.50.1:81   (Password: the [Web] "
                                            "password)   (port 80 is used by lighttpd)")
            s.cfg.web_password = ""
            self.assertIn("(http://192.168.50.1:81)",
                          s._how_to_edit.__func__(type("S", (), {"cfg": s.cfg, "platform": "pi"})()))
            webedit.write_status({"state": "error", "error": "no free port from 80 to 100", "wanted": 80})
            self.assertEqual(s._web_line(), "Settings page in the browser not running: no free port from 80 to 100")
            webedit.write_status({"state": "running", "port": 81, "wanted": 80})   # written for the older file
            s.cfg.web_port = 8080
            self.assertEqual(s._web_line(), "Settings in the browser:  http://192.168.50.1:8080   (Password: livephotoshow, still the default: change it in the settings)")

    def test_start_screen_addresses_on_other_networks(self):
        """Phones on the home network reach the Pi at its home address, not at the address of its own Wi-Fi."""
        from unittest import mock
        from lpsbasic.app import Session
        from lpsbasic import qr
        s = Session.__new__(Session)
        s.platform = "pi"
        s.cfg = C.Config()
        s.cfg.ap_password, s.cfg.server_address, s.cfg.builtin_ap_wifi = "secret123", "192.168.50.1", True
        found = ["192.168.1.206", "192.168.50.1", "192.168.1.219", "10.0.0.5"]
        with mock.patch("lpsbasic.services.local_addresses", lambda configured: [configured] if configured else found):
            self.assertEqual(s._web_line(), "Settings in the browser:  http://192.168.50.1  (Wi-Fi LPS-Basic)  or  "
                             "http://192.168.1.206  or  http://192.168.1.219   (Password: livephotoshow, still the default: change it in the settings)")
            codes = s._web_qr()
            self.assertEqual(codes, [("http://192.168.50.1", "Wi-Fi LPS-Basic"), ("http://192.168.1.206", "192.168.1.206")])
            self.assertEqual(qr.encode(codes[1][0]), qr.encode("http://192.168.1.206"))
            self.assertIn("(http://192.168.50.1  or  http://192.168.1.206  or  http://192.168.1.219)",
                          s._how_to_edit.__func__(type("S", (), {"cfg": s.cfg, "platform": "pi"})()))
        with mock.patch("lpsbasic.services.local_addresses", lambda configured: [configured] if configured else []):
            self.assertEqual([c for _, c in s._web_qr()], ["Wi-Fi LPS-Basic"])
