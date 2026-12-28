"""Raspberry Pi: settings page in the browser (service lps-basic-web).

A small HTTP server (Python standard library) that shows lps-basic.ini in a text editor, checks it with exactly the
same rules as the program and never saves a file with errors; "Defaults" loads the default file but keeps the
Wi-Fi name, Wi-Fi password, country and page password, so that nobody locks himself out. Protected by a password
(HTTP Basic authentication, any user name): [Web] password, or else the Wi-Fi password.

"Save & Restart" saves the file; the program sees the new file and starts again (start screen, new settings).
"Delete photos" deletes the photos stored by the program (lpsbasic/photos.py) after a confirmation.

If [Web] port is used by another program, the next free port is used. The port in use (or the reason why the
page is not running) is written to STATUS_FILE, which the program shows on the start screen.

    sudo python3 -m lpsbasic.webedit [settings file]
"""

import base64
import datetime
import errno
import html
import hmac
import json
import logging
import os
import re
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from . import config as config_mod
from . import photos as photos_mod
from .app import default_config_path, file_stamp
from .default_ini import default_ini, set_value
from .config import effective_device_name
from .info import CONTACT, NAME, VERSION, WEBSITE, platform_name

log = logging.getLogger("lps.web")

MAX_BODY = 512 * 1024
CHECK_S = 3.0
PORT_TRIES = 20             # [Web] port busy: the next ports tried
STATUS_FILE = "/run/lps-basic-web/status.json"   # RuntimeDirectory of the service lps-basic-web
# Raspberry Pi: this service cannot open the home folders; lps-basic-photos@count / @delete / @space (run as the player's
# user) write their result here. Set by setup-pi.sh; without it the photos are counted and deleted here directly.
PHOTOS_SERVICE_ENV = "LPS_PHOTOS_SERVICE"
PHOTOS_RESULT_DIR = "/run/lps-basic-photos"


def load(path, platform):
    """(text, cfg, errors) of the file on disk."""
    try:
        with open(path, "r", encoding="utf-8-sig") as f:
            text = f.read()
    except (OSError, UnicodeDecodeError) as ex:
        return "", config_mod.Config(), ["The file cannot be read: %s" % ex]
    errors = []
    cfg = config_mod.parse(text, platform, errors)
    return text, cfg, errors


def defaults_for(cfg, platform):
    """The default file with the current Wi-Fi name, Wi-Fi password, country and page password."""
    text = default_ini(platform, cfg.ap_password, cfg.ap_country)
    text = set_value(text, "AccessPoint", "ssid", cfg.ap_ssid)
    if cfg.web_password:
        text = set_value(text, "Web", "password", cfg.web_password)
    return text


def save(path, text):
    """Writes the file safely: temporary file, then rename; the previous version is kept as .previous."""
    text = text.replace("\r\n", "\n").replace("\r", "\n")
    if not text.endswith("\n"):
        text += "\n"
    folder = os.path.dirname(path) or "."
    tmp = os.path.join(folder, ".lps-basic.ini.tmp")
    with open(tmp, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
        f.flush()
        os.fsync(f.fileno())
    if os.path.exists(path):
        try:
            with open(path, "rb") as src, open(path + ".previous", "wb") as dst:
                dst.write(src.read())
        except OSError:
            pass
    os.replace(tmp, path)


# ---- copies of the settings file (Export / Import), in a folder next to it

EXPORT_FOLDER_NAME = "lps-basic-exports"
MAX_EXPORTS = 20
_EXPORT_NAME = re.compile(r"^lps-basic-[A-Za-z0-9._-]+\.ini$")


def export_folder(path):
    return os.path.join(os.path.dirname(os.path.abspath(path)), EXPORT_FOLDER_NAME)


def export_file_name(device, now):
    """lps-basic-<device>-<YYYYMMDD-HHMMSS>.ini, with only letters, digits, '_' and '-' (same as Windows)."""
    d = re.sub(r"-+", "-", re.sub(r"[^A-Za-z0-9_]", "-", device)).strip("-")
    d = d[:40].strip("-") or "device"
    return "lps-basic-%s-%s.ini" % (d, now.strftime("%Y%m%d-%H%M%S"))


def exports(path):
    """[(name, size, mtime)] of the copies, newest first."""
    folder = export_folder(path)
    result = []
    try:
        names = os.listdir(folder)
    except OSError:
        return result
    for name in names:
        if _EXPORT_NAME.match(name):
            try:
                st = os.stat(os.path.join(folder, name))
            except OSError:
                continue
            result.append((name, st.st_size, st.st_mtime))
    result.sort(key=lambda e: (e[2], e[0]), reverse=True)
    return result


def export_copy(path, device, now):
    """Saves a copy of the settings file in the export folder (the newest MAX_EXPORTS are kept); its name."""
    folder = export_folder(path)
    os.makedirs(folder, exist_ok=True)
    base = export_file_name(device, now)
    name, i = base, 2
    while os.path.exists(os.path.join(folder, name)):
        name = base[:-4] + "-%d.ini" % i
        i += 1
    with open(path, "rb") as src:
        data = src.read()
    with open(os.path.join(folder, name), "xb") as dst:
        dst.write(data)
    for old, _, _ in exports(path)[MAX_EXPORTS:]:
        try:
            os.remove(os.path.join(folder, old))
        except OSError:
            pass
    return name


def read_export(path, name):
    """The text of a copy, or None (unknown or unsafe name)."""
    if not name or not _EXPORT_NAME.match(name) or ".." in name:
        return None
    try:
        with open(os.path.join(export_folder(path), name), "r", encoding="utf-8-sig") as f:
            return f.read()
    except (OSError, UnicodeDecodeError):
        return None


class Handler(BaseHTTPRequestHandler):
    server_version = "LPS-Basic"
    protocol_version = "HTTP/1.1"

    # ---- helpers

    def log_message(self, fmt, *args):
        log.info("%s %s", self.address_string(), fmt % args)

    def _send(self, code, body, ctype="application/json; charset=utf-8", extra=None, cache="no-store"):
        data = body if isinstance(body, bytes) else body.encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", cache)
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("Referrer-Policy", "no-referrer")
        for k, v in (extra or {}).items():
            self.send_header(k, v)
        if code >= 400:
            # a refused request may leave its body unread: never read it as the next request
            self.send_header("Connection", "close")
            self.close_connection = True
        self.end_headers()
        self.wfile.write(data)

    def _json(self, code, obj):
        self._send(code, json.dumps(obj))

    def _authorized(self):
        srv = self.server
        text, cfg, errors = load(srv.config_path, srv.platform)
        if not errors:
            expected = cfg.web_login_password()
            if expected:
                srv.last_good_password = expected
        else:  # a broken file may hold a wrong password: keep the last correct one
            expected = srv.last_good_password or cfg.web_login_password()
        if not expected:
            self._send(503, "<h1>Settings page off</h1><p>No password: set [Web] password in lps-basic.ini.</p>",
                       "text/html; charset=utf-8")
            return False
        header = self.headers.get("Authorization", "")
        ok = False
        if header.startswith("Basic "):
            try:
                user_pass = base64.b64decode(header[6:].strip()).decode("utf-8")
                ok = hmac.compare_digest(user_pass.split(":", 1)[-1].encode("utf-8"), expected.encode("utf-8"))
            except (ValueError, UnicodeDecodeError):
                ok = False
        if not ok:
            if header:
                log.warning("Wrong password from %s", self.address_string())
                time.sleep(1.0)  # slows down guessing
            self._send(401, "<h1>Password required</h1>", "text/html; charset=utf-8",
                       {"WWW-Authenticate": 'Basic realm="Live Photo Show Basic settings", charset="UTF-8"'})
            return False
        return True

    def _read_text(self):
        if self.headers.get("X-Requested-With") != "lps-basic":
            self._json(403, {"error": "missing request header"})
            return None
        try:
            length = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            length = -1
        if length < 0 or length > MAX_BODY:
            self._json(413, {"error": "too large"})
            return None
        try:
            body = json.loads(self.rfile.read(length).decode("utf-8"))
            text = body["text"]
            if not isinstance(text, str):
                raise ValueError
        except (ValueError, KeyError, UnicodeDecodeError):
            self._json(400, {"error": "bad request"})
            return None
        return text

    # ---- routes

    def do_GET(self):
        icon = ICONS.get(self.path)
        if icon:  # the logo is not secret, and browsers may ask for it without the password
            try:
                with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), icon[0]), "rb") as f:
                    data = f.read()
            except OSError:
                self._json(404, {"error": "not found"})
                return
            self._send(200, data, icon[1], cache="max-age=86400")
            return
        if not self._authorized():
            return
        srv = self.server
        if self.path in ("/", "/index.html"):
            self._send(200, page(srv.config_path, srv.platform), "text/html; charset=utf-8",
                       {"Content-Security-Policy": "default-src 'self'; script-src 'unsafe-inline'; "
                                                   "style-src 'unsafe-inline'; connect-src 'self'"})
        elif self.path == "/api/settings":
            text, cfg, errors = load(srv.config_path, srv.platform)
            self._json(200, {"text": text, "errors": errors, "path": srv.config_path})
        elif self.path == "/api/photos":
            r = self.server.photos("count")
            self._json(500 if "error" in r else 200, r)
        elif self.path == "/api/defaults":
            _, cfg, _ = load(srv.config_path, srv.platform)
            self._json(200, {"text": defaults_for(cfg, srv.platform)})
        elif self.path == "/api/space":
            _, cfg, _ = load(srv.config_path, srv.platform)
            r = self.server.photos("space")
            r["warn"] = cfg.low_space_warning_mb * 1048576
            r.setdefault("free", -1)
            r.setdefault("total", -1)
            r.setdefault("folder", "")
            r.pop("time", None)
            self._json(200, r)
        elif self.path == "/api/download":
            _, cfg, _ = load(srv.config_path, srv.platform)
            try:
                with open(srv.config_path, "rb") as f:
                    data = f.read()
            except OSError as ex:
                self._json(500, {"error": "cannot read the settings file: %s" % ex})
                return
            name = export_file_name(effective_device_name(cfg), datetime.datetime.now())
            self._send(200, data, "application/octet-stream", {"Content-Disposition": 'attachment; filename="%s"' % name})
        elif self.path == "/api/exports":
            files = [{"name": n, "size": s, "time": time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(t))}
                     for n, s, t in exports(srv.config_path)]
            self._json(200, {"folder": export_folder(srv.config_path), "files": files})
        elif self.path.startswith("/api/exports/"):
            from urllib.parse import unquote
            text = read_export(srv.config_path, unquote(self.path[len("/api/exports/"):]))
            if text is None:
                self._json(404, {"error": "no such copy"})
            else:
                self._json(200, {"text": text})
        else:
            self._json(404, {"error": "not found"})

    def do_POST(self):
        if not self._authorized():
            return
        if self.path == "/api/export":
            if self.headers.get("X-Requested-With") != "lps-basic":
                self._json(403, {"error": "missing request header"})
                return
            _, cfg, _ = load(self.server.config_path, self.server.platform)
            try:
                with self.server.lock:
                    name = export_copy(self.server.config_path, effective_device_name(cfg), datetime.datetime.now())
            except OSError as ex:
                self._json(500, {"error": "cannot save the copy: %s" % (ex.strerror or ex)})
                return
            log.info("Copy of the settings saved as %s, asked from %s", name, self.address_string())
            self._json(200, {"name": name, "folder": export_folder(self.server.config_path)})
            return
        if self.path == "/api/delete-photos":
            if self.headers.get("X-Requested-With") != "lps-basic":
                self._json(403, {"error": "missing request header"})
                return
            log.info("Delete photos asked from %s", self.address_string())
            r = self.server.photos("delete")
            if "error" not in r:
                log.info("Deleted %d photo(s), %s, in %s (%d could not be deleted)", r.get("deleted", 0),
                         photos_mod.size_text(r.get("bytes", 0)), ", ".join(r.get("folders", [])), r.get("failed", 0))
            self._json(500 if "error" in r else 200, r)
            return
        text = self._read_text()
        if text is None:
            return
        errors = []
        config_mod.parse(text, self.server.platform, errors)
        if self.path == "/api/check":
            self._json(200, {"errors": errors})
        elif self.path == "/api/save":
            if errors:
                self._json(422, {"errors": errors})
                return
            try:
                with self.server.lock:
                    save(self.server.config_path, text)
            except OSError as ex:
                self._json(500, {"error": "cannot save: %s" % ex})
                return
            log.info("Settings saved from %s", self.address_string())
            self._json(200, {"ok": True})
        else:
            self._json(404, {"error": "not found"})


def candidate_ports(cfg):
    """[Web] port, then the next ones; never the ports of the built-in FTP server."""
    result = []
    for p in range(cfg.web_port, min(cfg.web_port + PORT_TRIES, 65535) + 1):
        if cfg.builtin_ftp_server and (p == cfg.ftp_port or cfg.ftp_passive_first <= p <= cfg.ftp_passive_last):
            continue
        result.append(p)
    return result


def port_user(port):
    """Name of the program listening on a TCP port (best effort, needs root), or ""."""
    try:
        out = subprocess.run(["ss", "-H", "-ltnp", "sport = :%d" % port], capture_output=True, text=True,
                             timeout=3).stdout
    except (OSError, subprocess.SubprocessError):
        return ""
    m = re.search(r'users:\(\("([^"]+)"', out)
    return m.group(1) if m else ""


def open_server(path, platform, cfg, address=""):
    """The server on the first free candidate port: (server, port). Raises OSError when none is free."""
    last = None
    for port in candidate_ports(cfg):
        try:
            return make_server(path, platform, port, address), port
        except OSError as ex:
            last = ex
            if port == cfg.web_port:
                who = port_user(port)
                log.warning("Port %d is used by %s: trying the next ports.", port, who or "another program")
    raise last or OSError("no port")


def write_status(status, path=None):
    path = path or STATUS_FILE
    try:
        tmp = path + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(status, f)
        os.replace(tmp, path)
    except OSError as ex:
        log.debug("Cannot write %s: %s", path, ex)


def read_status(path=None):
    """What the service lps-basic-web wrote: {"state": "running", "port": n, "wanted": n} or
    {"state": "error", "error": text, "wanted": n} or {"state": "off"}; None when not available."""
    try:
        with open(path or STATUS_FILE, "r", encoding="utf-8") as f:
            st = json.load(f)
        return st if isinstance(st, dict) else None
    except (OSError, ValueError):
        return None


def make_server(path, platform, port, address=""):
    srv = ThreadingHTTPServer((address, port), Handler)
    srv.daemon_threads = True
    srv.config_path = path
    srv.platform = platform
    srv.last_good_password = ""
    srv.lock = threading.Lock()
    srv.photos = lambda kind: photos_action(path, platform, kind)
    return srv


def photos_action(path, platform, kind):
    """kind = "count", "delete" or "space": the result of lpsbasic.photos, or {"error": ...}."""
    service = os.environ.get(PHOTOS_SERVICE_ENV, "")
    if not service:
        _, cfg, errors = load(path, platform)
        if errors:
            return {"error": "the settings file has errors: correct them first"}
        try:
            return {"count": photos_mod.count, "delete": photos_mod.delete, "space": photos_mod.space}[kind](cfg)
        except OSError as ex:
            return {"error": str(ex)}
    started = time.time()
    try:
        r = subprocess.run(["systemctl", "start", "%s@%s.service" % (service, kind)],
                           capture_output=True, text=True, timeout=300)
    except (OSError, subprocess.SubprocessError) as ex:
        return {"error": "cannot run %s@%s: %s" % (service, kind, ex)}
    try:
        with open(os.path.join(PHOTOS_RESULT_DIR, kind + ".json"), encoding="utf-8") as f:
            result = json.load(f)
    except (OSError, ValueError):
        result = None
    if result is None or result.get("time", 0) < started - 1:
        if r.returncode != 0:
            log.error("%s@%s failed: %s", service, kind, (r.stderr or r.stdout).strip())
        return {"error": "%s@%s gave no result (see: journalctl -u %s@%s)" % (service, kind, service, kind)}
    return result


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    logging.basicConfig(level=logging.INFO, format="%(levelname)-5s %(message)s", stream=sys.stdout)
    platform = platform_name()
    path = os.path.abspath(argv[0]) if argv else default_config_path(platform)
    log.info("%s settings page. Settings: %s", NAME, path)
    while True:
        stamp = file_stamp(path)
        _, cfg, _ = load(path, platform)
        if not cfg.web_editor or not cfg.web_login_password():
            log.info("Settings page off (%s).", "editor = false" if not cfg.web_editor else "no password")
            write_status({"state": "off"})
            while file_stamp(path) == stamp:
                time.sleep(CHECK_S)
            continue
        try:
            srv, got = open_server(path, platform, cfg)
        except OSError as ex:
            ports = candidate_ports(cfg)
            if getattr(ex, "errno", None) == errno.EADDRINUSE:
                error = "no free port from %d to %d (port %d is used by %s): choose another [Web] port" % (
                    ports[0], ports[-1], cfg.web_port, port_user(cfg.web_port) or "another program")
            else:
                error = "port %d: %s" % (cfg.web_port, ex.strerror or ex)
            log.error("Settings page not running: %s", error)
            write_status({"state": "error", "error": error, "wanted": cfg.web_port})
            time.sleep(10)
            continue
        srv.last_good_password = cfg.web_login_password()
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        log.info("Settings page on port %d.", got)
        status = {"state": "running", "port": got, "wanted": cfg.web_port}
        if got != cfg.web_port:
            status["busy_by"] = port_user(cfg.web_port)
        write_status(status)
        port, editor = cfg.web_port, cfg.web_editor
        while True:  # restart only when the port or the on/off setting changes
            time.sleep(CHECK_S)
            if file_stamp(path) != stamp:
                stamp = file_stamp(path)
                _, new, errors = load(path, platform)
                if not errors and (new.web_port != port or new.web_editor != editor):
                    break
        srv.shutdown()
        srv.server_close()


# browser tab icon and home-screen icon (made from the logo by scripts/make-icons.ps1)
ICONS = {
    "/favicon.ico": ("favicon.ico", "image/x-icon"),
    "/icon-180.png": ("icon-180.png", "image/png"),
    "/apple-touch-icon.png": ("icon-180.png", "image/png"),
    "/logo.png": ("logo.png", "image/png"),           # in the page header
}

# The page is lpsbasic/settings.html (also used by the Windows edition). Placeholders: {{TITLE}}, {{PATH}},
# {{KEPT}} (what Defaults keeps), {{SAVE_NOTE}}, {{WEBSITE}} and {{CONTACT}} (the link in the header), {{DEVICE}}
# ([Display] device_name) and {{HERE}} (where the copies of Export are saved).
PAGE_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "settings.html")


def page(path, platform=None):
    with open(PAGE_FILE, "r", encoding="utf-8") as f:
        text = f.read()
    platform = platform or platform_name()
    _, cfg, _ = load(path, platform)
    return (text.replace("{{TITLE}}", "%s %s" % (NAME, VERSION)).replace("{{PATH}}", html.escape(path))
            .replace("{{DEVICE}}", html.escape(effective_device_name(cfg)))
            .replace("{{HERE}}", "on the Raspberry Pi" if platform == "pi" else "on this computer")
            .replace("{{KEPT}}", "Wi-Fi name, Wi-Fi password, country and page password are kept.")
            .replace("{{SAVE_NOTE}}", " Wi-Fi changes may disconnect this phone.")
            .replace("{{WEBSITE}}", WEBSITE).replace("{{CONTACT}}", CONTACT))



if __name__ == "__main__":
    sys.exit(main())
