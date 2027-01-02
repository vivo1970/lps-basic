"""Live Photo Show Manager for Linux (docs/MANAGER-USER-GUIDE.md): the Live Photo Show devices on the network in a
page of the browser of this computer (manager.html).

A page in the browser cannot read the settings pages of other addresses, so this small program passes its requests to
them: it answers only on this computer (127.0.0.1), only to the page that it opened (a random key in the address of
the page, sent back in the header X-LPS-Token, and the Host header of this computer: no other web site can use it),
only to settings pages on the local network and only the requests of the settings page (the same ones that the page
of each device makes). It keeps no password: the page sends the page password with each request. It stops by itself
some minutes after the page is closed, or with Quit in the page.

    python3 -m lpsbasic.manager [--port N] [--no-browser]     (or the lps-manager launcher)
"""

import argparse
import hmac
import json
import os
import secrets
import sys
import threading
import time
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from . import discovery
from .config import DEFAULT_WEB_PASSWORD
from .copyto import _call, target_base
from .info import VERSION

NAME = "Live Photo Show Manager"
PORT = 48090            # the first choice: the same address each time (the browser remembers the devices added by address)
IDLE_S = 15 * 60        # no request from the page for this long: it was closed (a hidden page still calls once a minute)
MAX_BODY = 1024 * 1024
HERE = os.path.dirname(os.path.abspath(__file__))
FILES = {"/": ("manager.html", "text/html; charset=utf-8"), "/logo.png": ("logo.png", "image/png"),
         "/favicon.ico": ("favicon.ico", "image/x-icon")}
# the requests of the settings page that may be passed on (method, path)
RELAY = {("GET", "/api/info"), ("GET", "/api/schema"), ("GET", "/api/values"), ("GET", "/api/photos"),
         ("GET", "/api/space"), ("GET", "/api/battery"),
         ("POST", "/api/validate"), ("POST", "/api/save"), ("POST", "/api/restart")}


def relay(body, call=_call):
    """/api/relay: {url, method, path, body, password} -> {status, data}; ValueError for a refused request."""
    if not isinstance(body, dict):
        raise ValueError("bad request")
    method, path, password = body.get("method"), body.get("path"), body.get("password") or ""
    if (method, path) not in RELAY:
        raise ValueError("not a request of the settings page: %s %s" % (method, path))
    if not isinstance(password, str):
        raise ValueError("bad request")
    base = target_base(body.get("url", ""))
    payload = body.get("body")
    if method == "POST":
        payload = payload if isinstance(payload, dict) else {}
    else:
        payload = None
    status, answer = call(base, method, path, password or DEFAULT_WEB_PASSWORD, payload)
    return {"status": status, "data": answer}


def own_copies(devices, local=None):
    """A device on this computer answers once on each of its networks (127.0.0.1, Wi-Fi, Ethernet...): one of those
    stays, the way the Devices list of the settings page shows it."""
    local = discovery.is_local if local is None else local
    for d in devices:
        d["self"] = local(d["address"])
    out = [d for d in devices if not d["self"]]
    groups = {}
    for d in devices:
        if d["self"]:
            groups.setdefault((d["port"], d["product"]), []).append(d)
    primary = discovery.primary_address() if groups else None
    for group in groups.values():
        out += discovery.one_self(group, primary)
    return sorted(out, key=lambda d: (d["device_name"].lower(), d["address"]))


def find_devices(wait=discovery.WAIT_S):
    return own_copies(discovery.discover(wait=wait))


class Server(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, address, token, find=find_devices, call=_call):
        super().__init__(address, Handler)
        self.token = token
        self.find = find
        self.call = call
        self.last_seen = time.monotonic()
        self.stopping = threading.Event()

    @property
    def url(self):
        return "http://127.0.0.1:%d/#%s" % (self.server_address[1], self.token)


class Handler(BaseHTTPRequestHandler):
    server_version = "LPS-Manager"
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        pass

    def _send(self, code, data, ctype="application/json; charset=utf-8"):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("Referrer-Policy", "no-referrer")
        if code >= 400:
            self.send_header("Connection", "close")
            self.close_connection = True
        self.end_headers()
        self.wfile.write(data)

    def _json(self, code, obj):
        self._send(code, json.dumps(obj).encode("utf-8"))

    def _host_ok(self):
        """Only the address of this program (another name pointing here, DNS rebinding, is refused)."""
        port = self.server.server_address[1]
        return self.headers.get("Host", "") in ("127.0.0.1:%d" % port, "localhost:%d" % port)

    def do_GET(self):
        if not self._host_ok():
            self._json(403, {"error": "refused"})
            return
        f = FILES.get(self.path.split("?", 1)[0])
        if not f:
            self._json(404, {"error": "not found"})
            return
        with open(os.path.join(HERE, f[0]), "rb") as fh:
            self._send(200, fh.read(), f[1])

    def do_POST(self):
        srv = self.server
        if not self._host_ok() or not hmac.compare_digest(self.headers.get("X-LPS-Token", "").encode("utf-8"),
                                                          srv.token.encode("utf-8")):
            self._json(403, {"error": "refused"})
            return
        try:
            n = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            n = -1
        if not 0 <= n <= MAX_BODY:
            self._json(413, {"error": "too large"})
            return
        try:
            body = json.loads(self.rfile.read(n).decode("utf-8") or "{}")
        except (ValueError, UnicodeDecodeError):
            self._json(400, {"error": "bad request"})
            return
        srv.last_seen = time.monotonic()
        if self.path == "/api/alive":
            self._json(200, {"ok": True})
        elif self.path == "/api/about":
            self._json(200, {"name": NAME, "version": VERSION})
        elif self.path == "/api/discover":
            self._json(200, {"devices": srv.find()})
        elif self.path == "/api/relay":
            try:
                self._json(200, relay(body, srv.call))
            except ValueError as ex:
                self._json(400, {"error": str(ex)})
        elif self.path == "/api/quit":
            self._json(200, {"ok": True})
            srv.stopping.set()
        else:
            self._json(404, {"error": "not found"})


def open_server(port=PORT, token=None, **kw):
    """The server on 127.0.0.1: port, else any free port."""
    token = token or secrets.token_urlsafe(24)
    for p in ((port, 0) if port else (0,)):
        try:
            return Server(("127.0.0.1", p), token, **kw)
        except OSError:
            continue
    raise OSError("no free port on 127.0.0.1")


def serve(srv, idle_s=IDLE_S):
    """Until Quit in the page, or no request for idle_s seconds."""
    t = threading.Thread(target=srv.serve_forever, kwargs={"poll_interval": 0.5}, daemon=True)
    t.start()
    try:
        while not srv.stopping.wait(5):
            if time.monotonic() - srv.last_seen > idle_s:
                print("The page was closed: %s stops." % NAME)
                break
    except KeyboardInterrupt:
        pass
    srv.shutdown()
    srv.server_close()


def main(argv=None):
    ap = argparse.ArgumentParser(prog="lps-manager", description=NAME + ": the Live Photo Show devices on the network.")
    ap.add_argument("--port", type=int, default=PORT, help="port on 127.0.0.1 (default %d; another free one if taken)" % PORT)
    ap.add_argument("--no-browser", action="store_true", help="do not open the browser: only write the address")
    args = ap.parse_args(argv)
    try:
        srv = open_server(args.port)
    except OSError as ex:
        print("%s cannot start: %s" % (NAME, ex), file=sys.stderr)
        return 1
    print("%s %s" % (NAME, VERSION))
    print("Open this address in the browser of this computer (it holds the key of this session):")
    print("  " + srv.url)
    print("Stop it with Quit in the page, or Ctrl+C here.")
    sys.stdout.flush()
    if not args.no_browser:
        try:
            webbrowser.open(srv.url)
        except (webbrowser.Error, OSError):
            pass
    serve(srv)
    return 0


if __name__ == "__main__":
    sys.exit(main())
