"""Raspberry Pi: settings page in the browser (service lps-basic-web).

A small HTTP server (Python standard library) with the settings form (settings-form.html, built from
settings-schema.json; docs/SETTINGS-DESIGN.md): each setting with its explanation, checked while typing with exactly
the same rules as the program (config.check), never saved with an error. Expert mode shows the whole lps-basic.ini,
checked the same way. "Defaults" keeps the Wi-Fi name, Wi-Fi password, country and page password, so that nobody
locks himself out. Protected by a password (HTTP Basic authentication, any user name): [Web] password, or else the
Wi-Fi password.

Save writes the file; the program sees the new file and starts again (start screen, new settings).
"Delete photos" deletes the photos stored by the program (lpsbasic/photos.py) after a confirmation.

If [Web] port is used by another program, the next free port is used. The port in use (or the reason why the
page is not running) is written to STATUS_FILE, which the program shows on the start screen.

    sudo python3 -m lpsbasic.webedit [settings file]
"""

import base64
import datetime
import errno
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
from . import copyto
from . import discovery
from . import netsetup
from . import photos as photos_mod
from . import settings_schema
from .app import RESTART_REQUEST, default_config_path, file_stamp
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


def report(text, platform):
    """(cfg, {"errors": [...], "warnings": [...]}) of a settings text, each problem with its field and hint."""
    cfg, problems = config_mod.check(text, platform)
    return cfg, settings_schema.report(problems, settings_schema.for_platform(platform))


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


def delete_export(path, name):
    """Deletes a copy: True, False when there is no such copy (unknown or unsafe name); OSError when it cannot."""
    if not name or not _EXPORT_NAME.match(name) or ".." in name:
        return False
    p = os.path.join(export_folder(path), name)
    if not os.path.isfile(p):
        return False
    os.remove(p)
    return True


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

    def _page_header(self):
        """Every POST needs the header of the page: another web site open in the same browser cannot send it
        (protection against cross-site requests)."""
        if self.headers.get("X-Requested-With") == "lps-basic" or self.headers.get("X-LPS") == "1":
            return True
        self._json(403, {"error": "Refused: not sent by the settings page."})
        return False

    def _read_body(self):
        """The JSON object of a POST, or None (an answer was sent)."""
        if not self._page_header():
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
            if not isinstance(body, dict):
                raise ValueError
        except (ValueError, UnicodeDecodeError):
            self._json(400, {"error": "bad request"})
            return None
        return body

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
            self._send(200, form_page(), "text/html; charset=utf-8",
                       {"Content-Security-Policy": "default-src 'self'; script-src 'unsafe-inline'; "
                                                   "style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; "
                                                   "frame-ancestors 'none'"})
        elif self.path == "/api/info":
            _, cfg, _ = load(srv.config_path, srv.platform)
            self._json(200, info(srv.config_path, srv.platform, cfg))
        elif self.path == "/api/devices":
            # the other Live Photo Show programs on the networks of this device (a second or two)
            self._json(200, {"devices": discovery.discover(own_port=self.server.server_address[1])})
        elif self.path == "/api/schema":
            self._json(200, settings_schema.for_platform(srv.platform))
        elif self.path == "/api/values":
            self._json(200, self._values())
        elif self.path == "/api/text":
            text, _, _ = load(srv.config_path, srv.platform)
            self._json(200, {"text": text, "revision": settings_schema.revision(text)})
        elif self.path == "/api/settings":
            text, cfg, errors = load(srv.config_path, srv.platform)
            self._json(200, {"text": text, "errors": errors, "path": srv.config_path})
        elif self.path == "/api/photos":
            r = self.server.photos("count")
            self._json(500 if "error" in r else 200, r)
        elif self.path == "/api/defaults":
            _, cfg, _ = load(srv.config_path, srv.platform)
            text = defaults_for(cfg, srv.platform)
            self._json(200, {"text": text, "values": settings_schema.values(text, settings_schema.for_platform(srv.platform))})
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

    def _values(self, text=None):
        """{revision, values, errors, warnings} of the file on disk (or of text)."""
        srv = self.server
        if text is None:
            text, _, _ = load(srv.config_path, srv.platform)
        _, rep = report(text, srv.platform)
        out = {"revision": settings_schema.revision(text),
               "values": settings_schema.values(text, settings_schema.for_platform(srv.platform))}
        out.update(rep)
        return out

    def _form(self, body):
        """/api/validate and /api/save: the changes of the form written into the current file and checked."""
        srv = self.server
        schema = settings_schema.for_platform(srv.platform)
        current, _, _ = load(srv.config_path, srv.platform)
        try:
            text = settings_schema.apply(current, body.get("changes", {}), schema)
        except settings_schema.ChangeError as ex:
            self._json(400, {"error": str(ex)})
            return
        _, rep = report(text, srv.platform)
        if self.path == "/api/validate":
            self._json(200, rep)
            return
        with srv.lock:
            on_disk, _, _ = load(srv.config_path, srv.platform)
            if body.get("revision") != settings_schema.revision(on_disk):
                out = self._values(on_disk)
                out["message"] = ("The settings were changed meanwhile (on another phone or computer, or in the file): "
                                  "they are shown again. Make your changes again, then Save.")
                self._json(409, out)
                return
            if rep["errors"]:
                self._json(422, rep)
                return
            try:
                save(srv.config_path, text)
            except OSError as ex:
                self._json(500, {"error": "cannot save: %s" % ex})
                return
        log.info("Settings saved from %s (form: %s)", self.address_string(), ", ".join(sorted(body.get("changes", {}))))
        self._json(200, self._values())

    def do_POST(self):
        if not self._authorized():
            return
        if self.path in ("/api/validate", "/api/save", "/api/save-text", "/api/check"):
            body = self._read_body()
            if body is None:
                return
            if "changes" in body and self.path in ("/api/validate", "/api/save"):
                self._form(body)
                return
            text = body.get("text")
            if not isinstance(text, str):
                self._json(400, {"error": "bad request"})
                return
            self._text(text, body)
            return
        if self.path == "/api/restart":
            # Restart: the program starts again with the saved settings (start screen); the network stays on
            if not self._page_header():
                return
            try:
                with open(self.server.restart_file, "w", encoding="utf-8") as f:
                    f.write("%d\n" % time.time_ns())
            except OSError as ex:
                self._json(500, {"error": "cannot restart: %s" % (ex.strerror or ex)})
                return
            log.info("Restart asked from %s", self.address_string())
            self._json(200, {"ok": True})
            return
        if self.path == "/api/copy":
            # copy the settings to other devices of the same kind (copyto.py): each one checks and saves them itself
            body = self._read_body()
            if body is None:
                return
            try:
                result = copyto.copy_all(body, "lps-basic", self.server.platform)
            except ValueError:
                self._json(400, {"error": "bad request"})
                return
            log.info("Settings copied from %s: %s", self.address_string(),
                     ", ".join("%s %s" % (r["url"], r["status"]) for r in result["results"]))
            self._json(200, result)
            return
        if self.path == "/api/delete-export":
            body = self._read_body()
            if body is None:
                return
            name = body.get("name")
            try:
                with self.server.lock:
                    done = isinstance(name, str) and delete_export(self.server.config_path, name)
            except OSError as ex:
                self._json(500, {"error": "cannot delete the copy: %s" % (ex.strerror or ex)})
                return
            if not done:
                self._json(404, {"error": "no such copy"})
                return
            log.info("Copy of the settings %s deleted, asked from %s", name, self.address_string())
            self._json(200, {"deleted": name})
            return
        if self.path == "/api/export":
            if not self._page_header():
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
            if not self._page_header():
                return
            log.info("Delete photos asked from %s", self.address_string())
            r = self.server.photos("delete")
            if "error" not in r:
                log.info("Deleted %d photo(s), %s, in %s (%d could not be deleted)", r.get("deleted", 0),
                         photos_mod.size_text(r.get("bytes", 0)), ", ".join(r.get("folders", [])), r.get("failed", 0))
            self._json(500 if "error" in r else 200, r)
            return
        self._json(404, {"error": "not found"})

    def _text(self, text, body):
        """Expert mode: /api/check, /api/save-text (and /api/save with a text) of the whole file. A revision, when
        given, must be the one of the file on disk."""
        srv = self.server
        _, rep = report(text, srv.platform)
        if self.path == "/api/check":
            # with the values of the file: Import shows a file in the form when the form can show its problems
            rep["values"] = settings_schema.values(text, settings_schema.for_platform(srv.platform))
            self._json(200, rep)
            return
        with srv.lock:
            if "revision" in body:
                on_disk, _, _ = load(srv.config_path, srv.platform)
                if body["revision"] != settings_schema.revision(on_disk):
                    self._json(409, {"message": "The settings file was changed meanwhile (on another phone or computer, "
                                                "or in the file): it is shown again. Make your changes again, then Save.",
                                     "revision": settings_schema.revision(on_disk), "text": on_disk})
                    return
            if rep["errors"]:
                self._json(422, rep)
                return
            on_disk, _, _ = load(srv.config_path, srv.platform)
            if text.replace("\r\n", "\n").replace("\r", "\n").rstrip("\n") == on_disk.replace("\r\n", "\n").rstrip("\n"):
                # nothing changed: not written (a write would start the program and the Wi-Fi network again)
                out = {"ok": True, "unchanged": True, "revision": settings_schema.revision(on_disk)}
                out.update(rep)
                self._json(200, out)
                return
            try:
                save(srv.config_path, text)
            except OSError as ex:
                self._json(500, {"error": "cannot save: %s" % ex})
                return
            saved, _, _ = load(srv.config_path, srv.platform)
        log.info("Settings saved from %s (whole file)", self.address_string())
        out = {"ok": True, "revision": settings_schema.revision(saved)}
        out.update(rep)
        self._json(200, out)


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
    srv.restart_file = RESTART_REQUEST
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
        responder = start_responder(path, platform, got)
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
        if responder:
            responder.stop()
        srv.shutdown()
        srv.server_close()


def start_responder(path, platform, port):
    """Answers the discovery requests of the other programs (the Devices list) while the page is on the network."""
    def fields():
        _, cfg, _ = load(path, platform)
        return {"product": "lps-basic", "name": NAME, "version": VERSION, "platform": platform,
                "device_name": effective_device_name(cfg), "port": port}
    r = discovery.Responder(fields)
    try:
        r.start()
        return r
    except OSError as ex:
        log.warning("Devices list: this device cannot answer on UDP port %d (%s).", discovery.PORT, ex)
        return None


# browser tab icon and home-screen icon (made from the logo by scripts/make-icons.ps1)
ICONS = {
    "/favicon.ico": ("favicon.ico", "image/x-icon"),
    "/icon-180.png": ("icon-180.png", "image/png"),
    "/apple-touch-icon.png": ("icon-180.png", "image/png"),
    "/logo.png": ("logo.png", "image/png"),           # in the page header
}

# The settings form (also used by the Windows edition and, in its own copy, by Live Photo Show Send): a static page
# that builds itself from /api/info and /api/schema.
FORM_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "settings-form.html")


def form_page():
    with open(FORM_FILE, "rb") as f:
        return f.read()


def info(path, platform, cfg):
    """/api/info: which device this is, and what the page offers here."""
    return {
        "product": "lps-basic", "name": NAME, "version": VERSION, "platform": platform,
        "device_name": effective_device_name(cfg), "path": path,
        "logo": "/logo.png", "website": WEBSITE, "contact": CONTACT,
        "features": ["export", "import", "photos", "space", "devices", "copy"] + (["restart"] if platform == "pi" else []),
        "restart_note": "Live Photo Show Basic starts again with the saved settings: the display shows the start screen "
                        "until the next photo arrives. The Wi-Fi network stays on.",
        "here": "on the Raspberry Pi" if platform == "pi" else "on this computer",
        "saved_note": "Saved. Live Photo Show Basic starts again with the new settings in a few seconds (start screen "
                      "on the display)." + (" Wi-Fi changes may disconnect this phone." if platform == "pi" else ""),
        "defaults_note": "Wi-Fi name, Wi-Fi password, country and page password are kept.",
        # the Wi-Fi adapters plugged in now (Raspberry Pi): the form tells what needs an adapter that is missing
        "wifi_adapters": netsetup.adapters_now() if platform == "pi" else None,
    }


if __name__ == "__main__":
    sys.exit(main())
