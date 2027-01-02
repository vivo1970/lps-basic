"""Live Photo Show Manager (manager.py): the local program of the page, with real settings pages on 127.0.0.1."""
import http.client
import json
import threading
import unittest

from lpsbasic import manager
from tests.test_copy import Page


class ManagerTest(unittest.TestCase):
    def setUp(self):
        self.page = Page("pi", "Stage left", password="pi-pass")
        self.srv = manager.open_server(port=0, token="key123", find=lambda: [{"address": "127.0.0.1", "port": 1}])
        self.port = self.srv.server_address[1]
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()

    def tearDown(self):
        self.srv.shutdown()
        self.srv.server_close()
        self.page.close()

    def request(self, method, path, body=None, token="key123", host=None):
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=30)
        headers = {"Host": host or "127.0.0.1:%d" % self.port}
        if token is not None:
            headers["X-LPS-Token"] = token
        data = None
        if body is not None:
            data = json.dumps(body)
            headers["Content-Type"] = "application/json"
        c.request(method, path, body=data, headers=headers)
        r = c.getresponse()
        raw = r.read()
        c.close()
        try:
            return r.status, json.loads(raw)
        except ValueError:
            return r.status, raw

    def relay(self, method, path, body=None, password="pi-pass", url=None):
        return self.request("POST", "/api/relay", {"url": url or self.page.url, "method": method, "path": path,
                                                   "body": body, "password": password})

    def test_page_and_key(self):
        status, html = self.request("GET", "/", token=None)
        self.assertEqual(status, 200)
        self.assertIn(b"Live Photo Show Manager", html)
        self.assertEqual(self.request("GET", "/logo.png", token=None)[0], 200)
        self.assertEqual(self.request("GET", "/manager.py", token=None)[0], 404)
        # another name for this address (DNS rebinding), no key, a wrong key: refused
        self.assertEqual(self.request("GET", "/", token=None, host="evil.example:%d" % self.port)[0], 403)
        self.assertEqual(self.request("POST", "/api/about", {}, token=None)[0], 403)
        self.assertEqual(self.request("POST", "/api/about", {}, token="wrong")[0], 403)
        self.assertEqual(self.request("POST", "/api/about", {}, host="evil.example:%d" % self.port)[0], 403)
        status, about = self.request("POST", "/api/about", {})
        self.assertEqual((status, about["name"]), (200, "Live Photo Show Manager"))
        self.assertEqual(self.request("POST", "/api/discover", {}), (200, {"devices": [{"address": "127.0.0.1", "port": 1}]}))

    def test_relay_to_a_settings_page(self):
        status, r = self.relay("GET", "/api/info")
        self.assertEqual((status, r["status"], r["data"]["device_name"]), (200, 200, "Stage left"))
        self.assertEqual(self.relay("GET", "/api/info", password="")[1]["status"], 401)      # livephotoshow: wrong here
        _, r = self.relay("GET", "/api/values")
        values = r["data"]
        self.assertIn("Transition.type", values["values"])
        _, r = self.relay("POST", "/api/validate", {"changes": {"Transition.duration_ms": "abc"}})
        self.assertTrue(any(p.get("field") == "Transition.duration_ms" for p in r["data"]["errors"]))
        _, r = self.relay("POST", "/api/save", {"revision": values["revision"], "changes": {"Transition.duration_ms": "1500"}})
        self.assertEqual(r["status"], 200)
        self.assertEqual(self.page.get("Transition", "duration_ms"), "1500")

    def test_relay_refuses(self):
        for method, path in (("GET", "/api/text"), ("POST", "/api/copy"), ("POST", "/api/delete-photos"),
                             ("GET", "/api/download"), ("DELETE", "/api/info"), ("GET", "/api/info/../text")):
            self.assertEqual(self.relay(method, path)[0], 400, (method, path))
        for url in ("http://8.8.8.8/", "http://example.com/", "file:///etc/passwd", "http://127.0.0.1:1/api/save"):
            self.assertEqual(self.relay("GET", "/api/info", url=url)[0], 400, url)
        self.assertEqual(self.request("POST", "/api/relay", {"url": self.page.url, "method": "GET", "path": "/api/info",
                                                             "password": 5})[0], 400)

    def test_relay_without_answer(self):
        calls = []

        def call(base, method, path, password, body=None):
            calls.append((base, method, path, password, body))
            return 0, {}
        r = manager.relay({"url": "http://192.168.1.9:8081/", "method": "GET", "path": "/api/info", "body": {"x": 1}}, call)
        self.assertEqual(r, {"status": 0, "data": {}})
        manager.relay({"url": "http://10.0.0.2/", "method": "POST", "path": "/api/restart", "password": "p"}, call)
        self.assertEqual(calls, [("http://192.168.1.9:8081", "GET", "/api/info", "livephotoshow", None),
                                 ("http://10.0.0.2:80", "POST", "/api/restart", "p", {})])

    def test_quit(self):
        self.assertEqual(self.request("POST", "/api/quit", {})[0], 200)
        self.assertTrue(self.srv.stopping.wait(5))     # set just after the answer

    def test_own_copies(self):
        def dev(address, port=80, product="lps-basic", name="PC"):
            return {"address": address, "port": port, "product": product, "device_name": name}
        found = [dev("127.0.0.1"), dev("192.168.1.204"), dev("169.254.3.4"), dev("192.168.1.204", 8080, "lps-send"),
                 dev("192.168.1.206", name="Pi")]
        out = manager.own_copies(found, local=lambda a: a != "192.168.1.206")
        self.assertEqual(sorted((d["address"], d["port"]) for d in out),
                         [("192.168.1.204", 80), ("192.168.1.204", 8080), ("192.168.1.206", 80)])


if __name__ == "__main__":
    unittest.main()
