"""Main program: settings check, start screen, watcher, built-in services, presentation loop.

The settings file is watched: when it changes the program starts again with the new settings (errors are shown
on the screen until the file is correct). This matters on the Raspberry Pi, which has no keyboard or editor.
"""

import argparse
import copy
import logging
import logging.handlers
import os
import queue
import signal
import sys
import tempfile
import time

from . import config as config_mod
from .config import effective_device_name
from .default_ini import default_ini
from .info import NAME, VERSION, platform_name

log = logging.getLogger("lps")

CONFIG_NAME = "lps-basic.ini"
STATUS_REFRESH_S = 3.0
CONFIG_POLL_S = 2.0
# written by the settings page (Restart, service lps-basic-web): the program starts again with the same settings
RESTART_REQUEST = "/run/lps-basic-web/restart"


def default_config_path(platform):
    env = os.environ.get("LPS_BASIC_CONFIG")
    if env:
        return os.path.abspath(env)
    if platform == "pi":
        for d in ("/boot/firmware", "/boot"):
            if os.path.isdir(d):
                return os.path.join(d, CONFIG_NAME)
    if platform == "windows":
        return os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), CONFIG_NAME)
    base = os.environ.get("XDG_CONFIG_HOME") or os.path.join(os.path.expanduser("~"), ".config")
    return os.path.join(base, "lps-basic", CONFIG_NAME)


from .photos import default_photo_folder  # noqa: E402  (also used by "Delete photos")


def log_folder(platform, config_path):
    if platform == "windows":
        return os.path.dirname(config_path)
    base = os.environ.get("XDG_STATE_HOME") or os.path.join(os.path.expanduser("~"), ".local", "state")
    return os.path.join(base, "lps-basic")


def file_stamp(path):
    try:
        st = os.stat(path)
        return (st.st_mtime_ns, st.st_size)
    except OSError:
        return None


def setup_logging(level, to_file, folder):
    root = logging.getLogger("lps")
    root.handlers[:] = []
    root.setLevel([logging.ERROR, logging.WARNING, logging.INFO][level])
    fmt = logging.Formatter("%(asctime)s %(levelname)-5s %(message)s", "%Y-%m-%d %H:%M:%S")
    console = logging.StreamHandler(sys.stdout)
    console.setFormatter(fmt)
    root.addHandler(console)
    if to_file:
        try:
            os.makedirs(folder, exist_ok=True)
            fh = logging.handlers.RotatingFileHandler(os.path.join(folder, "lps-basic.log"), maxBytes=1024 * 1024,
                                                      backupCount=1, encoding="utf-8")
            fh.setFormatter(fmt)
            root.addHandler(fh)
        except OSError as ex:
            root.warning("Cannot write the log file in %s: %s", folder, ex)


def main(argv=None):
    ap = argparse.ArgumentParser(prog="lps-basic", description=NAME)
    ap.add_argument("config", nargs="?", help="settings file (default: %s in the usual place)" % CONFIG_NAME)
    ap.add_argument("--check", action="store_true", help="only check the settings file and print the errors")
    ap.add_argument("--exit-after", type=float, default=0, help=argparse.SUPPRESS)  # tests
    args = ap.parse_args(argv)

    platform = platform_name()
    path = os.path.abspath(args.config) if args.config else default_config_path(platform)

    if args.check:
        errors = []
        if not os.path.isfile(path):
            print("%s: file not found" % path)
            return 2
        config_mod.load(path, platform, errors)
        for e in errors:
            print(e)
        print("%s: %s" % (path, "%d error(s)" % len(errors) if errors else "OK"))
        return 1 if errors else 0

    setup_logging(2, False, "")
    if not os.path.exists(path):
        try:
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "x", encoding="utf-8", newline="\n") as f:
                f.write(default_ini(platform))
            log.info("Settings file created: %s", path)
        except OSError as ex:
            log.error("Cannot create the settings file %s: %s", path, ex)

    from . import single
    if not single.acquire():
        msg = ("%s is already running (another copy holds %s): only one can use the screen and the FTP port."
               % (NAME, single.lock_path()))
        if platform == "pi":
            msg += " On the Raspberry Pi it runs as a service: to start it by hand, first: sudo systemctl stop lps-basic"
        log.error(msg)
        return 3
    try:
        deadline = time.monotonic() + args.exit_after if args.exit_after > 0 else None
        while True:
            outcome = Session(path, platform, deadline).run()
            if outcome not in ("reload", "restart"):
                return 0
            log.info("Restart asked on the settings page: starting again." if outcome == "restart" else
                     "Settings file changed: starting again.")
    finally:
        single.release()


class Session:
    """One run with one version of the settings file."""

    def __init__(self, path, platform, deadline=None):
        self.path = path
        self.platform = platform
        self.deadline = deadline
        self.stamp = file_stamp(path)
        self.restart_stamp = file_stamp(RESTART_REQUEST)
        self.errors = []
        self.warnings = []
        self.cfg = None
        self.display = None
        self.watcher = None
        self.services = None
        self.remote = None
        self.images = queue.Queue()
        self.source_status = ""
        self.image_shown = False
        self.problem_since = None
        self.text_dirty = True

    def run(self):
        import pygame  # imported here so that --check works without pygame
        from .display import Display

        if self.stamp is None:
            self.errors = ["The settings file %s does not exist." % self.path]
            self.cfg = config_mod.Config()
        else:
            self.cfg = config_mod.load(self.path, self.platform, self.errors)
        cfg = self.cfg
        setup_logging(cfg.log_level, cfg.log_file and not self.errors, log_folder(self.platform, self.path))
        log.info("%s %s starting on %s. Settings: %s", NAME, VERSION, self.platform, self.path)
        for e in self.errors:
            log.error("Settings: %s", e)

        if not self.errors and cfg.builtin_ftp_server and not cfg.source_folder:
            cfg.source_folder = default_photo_folder()
            log.info("Photo folder not set: using %s", cfg.source_folder)
        if not self.errors and cfg.builtin_ftp_server:
            try:
                os.makedirs(cfg.source_folder, exist_ok=True)
            except OSError as ex:
                self.warnings.append("Cannot create the photo folder %s: %s" % (cfg.source_folder, ex.strerror or ex))

        self.display = Display(cfg, NAME, self.warnings)
        try:
            if not self.errors:
                self._start_workers()
            return self._loop(pygame)
        finally:
            self._stop_workers()
            self.display.close()

    # ---- workers

    def _start_workers(self):
        from .services import Services
        from .watcher import Watcher
        cfg = self.cfg
        if cfg.start_image:
            try:
                from .imaging import load_start_image
                self.display.set_start_frame(self.display.to_image(load_start_image(cfg.start_image, cfg, self.display.canvas)))
            except Exception as ex:
                w = "start_image could not be loaded: %s" % ex
                self.warnings.append(w)
                log.warning(w)
        watch_cfg = cfg
        if cfg.remote_source:
            # photos from another FTP server: downloaded into a cache folder, which the watcher shows from
            from .remote import RemoteSource, default_cache_folder
            self.remote = RemoteSource(cfg, default_cache_folder(),
                                       on_downloaded=lambda p: self.watcher and self.watcher.wake(),
                                       on_changed=self._mark_text)
            try:
                self.remote.prepare_cache()
            except OSError as ex:
                w = "Cannot use the cache folder %s: %s" % (self.remote.cache, ex.strerror or ex)
                self.warnings.append(w)
                log.warning(w)
            watch_cfg = copy.copy(cfg)
            watch_cfg.source_folder = self.remote.cache
            watch_cfg.include_subfolders = False
            watch_cfg.show_existing_at_start = True     # the cache is empty at start; RemoteSource decides
        self.watcher = Watcher(watch_cfg, lambda: self.display.canvas, self.images.put, self._on_source_status)
        self.watcher.start()
        if self.remote is not None:
            self.remote.start()
        self.services = Services(cfg, on_uploaded=lambda p: self.watcher and self.watcher.wake(),
                                 on_changed=self._mark_text)
        self.services.start()
        log.info("Services: FTP %s, DHCP %s, Wi-Fi access point %s",
                 *["built-in" if b else "external" for b in (cfg.builtin_ftp_server, cfg.builtin_dhcp_server,
                                                             cfg.builtin_ap_wifi)])

    def _stop_workers(self):
        if self.remote is not None:
            self.remote.stop()
            self.remote = None
        if self.services is not None:
            self.services.stop()
            self.services = None
        if self.watcher is not None:
            self.watcher.stop()
            self.watcher = None

    def _on_source_status(self, s):
        self.source_status = s
        self.text_dirty = True

    def _mark_text(self):
        self.text_dirty = True

    # ---- loop

    def _loop(self, pygame):
        clock = pygame.time.Clock()
        if hasattr(signal, "SIGUSR1"):  # support: kill -USR1 <pid> saves a picture of the screen
            signal.signal(signal.SIGUSR1, lambda *a: self.display.request_screenshot(
                os.path.join(tempfile.gettempdir(), "lps-screen.png")))
        next_config_check = time.monotonic() + CONFIG_POLL_S
        next_status = next_title = time.monotonic()
        while True:
            for ev in pygame.event.get():
                if ev.type == pygame.QUIT or (ev.type == pygame.KEYDOWN and ev.key == pygame.K_ESCAPE):
                    log.info("Exit.")
                    return "exit"
                if ev.type in (pygame.VIDEOEXPOSE, getattr(pygame, "WINDOWEXPOSED", -1)):
                    self.display.dirty = True
            now = time.monotonic()
            if self.deadline is not None and now >= self.deadline:
                shot = os.environ.get("LPS_BASIC_SCREENSHOT")   # tests: picture of the last frame
                if shot:
                    self.display.screenshot(shot)
                return "exit"
            if now >= next_config_check:
                next_config_check = now + CONFIG_POLL_S
                if file_stamp(self.path) != self.stamp:
                    return "reload"
                if file_stamp(RESTART_REQUEST) != self.restart_stamp:
                    return "restart"

            if not self.display.animating:
                try:
                    img = self.images.get_nowait()
                except queue.Empty:
                    img = None
                if img is not None:
                    self.image_shown = True
                    self.display.present(self.display.to_image(img.frame))
                    if not self.display.animating and self.watcher:
                        self.watcher.signal_idle()

            if not self.cfg.fullscreen and now >= next_title:   # the addresses can change at any time
                next_title = now + STATUS_REFRESH_S
                self.display.set_title(self._window_title())

            if not self.image_shown and (self.text_dirty or now >= next_status):
                next_status = now + STATUS_REFRESH_S
                self.text_dirty = False
                self._update_text(now)

            if self.display.draw() and self.watcher:
                self.watcher.signal_idle()
            # transitions in step with the screen; the moving start screen smoothly enough; otherwise little work
            clock.tick(60 if self.display.animating else 30 if self.display.moving else 20)

    def _update_text(self, now):
        cfg = self.cfg
        if self.errors:
            lines = [(self._title_line(), "title"), ("", ""),
                     ("The settings file has %d error%s; nothing starts until it is corrected:"
                      % (len(self.errors), "" if len(self.errors) == 1 else "s"), "problem"), ("", "")]
            for e in self.errors[:12]:
                lines.append((e, "problem"))
            if len(self.errors) > 12:
                lines.append(("... and %d more" % (len(self.errors) - 12), "problem"))
            lines += [("", ""), ("Settings: " + self.path, "status"), (self._how_to_edit(), "status")]
            self.display.set_text(lines)
            return
        if not cfg.show_status_text or (cfg.start_image and self.display.current is not None):
            self.display.set_text(None)
            return
        lines = [(self._title_line(), "title"), ("", "")]
        if self.source_status:
            lines.append((self.source_status, "problem"))
        else:
            lines.append(("Waiting for the first photo in " + cfg.source_folder, "status"))
        problems = self.services.problems() if self.services else []
        if self.remote:
            problems += self.remote.problems()
        if self.source_status:
            problems.append(self.source_status)
        if problems and cfg.startup_timeout_seconds > 0:
            if self.problem_since is None:
                self.problem_since = now
        else:
            self.problem_since = None
        status = self.services.status_lines() if self.services else []
        if self.remote:
            status = self.remote.status_lines() + status
        if status:
            lines.append(("", ""))
            lines += [(s, "status") for s in status]
        if self.platform == "pi" and cfg.web_editor:
            lines.append((self._web_line(), "status"))
        if self.problem_since is not None and now - self.problem_since >= cfg.startup_timeout_seconds:
            lines += [("", ""), ("Not ready after %d s:" % (now - self.problem_since), "problem")]
            lines += [(p, "problem") for p in problems]
        for w in self.warnings[:6]:
            lines.append(("! " + w, "problem"))
        lines += [("", ""), ("Settings: " + self.path + ("" if self.platform == "pi" else "   (Esc = quit)"), "status")]
        self.display.set_text(lines, self._start_cards())

    def _title_line(self):
        return "%s %s   -   %s" % (NAME, VERSION, effective_device_name(self.cfg))

    def _window_title(self):
        """Window title (fullscreen = false): device name, then the addresses and ports of the FTP server and of
        the settings page, for example "Live Photo Show Basic - Studio - FTP 192.168.50.1:21 - Web 192.168.50.1:80"."""
        from .services import local_addresses
        cfg = self.cfg
        parts = [NAME, effective_device_name(cfg)]
        if cfg.builtin_ftp_server and self.services and self.services.ftp_running:
            addrs = local_addresses(cfg.server_address)
            parts.append("FTP " + (", ".join("%s:%d" % (a, cfg.ftp_port) for a in addrs) or "(no network)"))
        if self.platform == "pi" and cfg.web_editor and cfg.web_login_password():
            urls, port, error, _ = self._web_state()
            if not error and port:
                parts.append("Web " + (", ".join("%s:%d" % (u.split("//", 1)[1].split(":", 1)[0], port) for u, _ in urls)
                                       or "(no network)"))
        return "  -  ".join(parts)

    def _web_state(self):
        """(addresses of the settings page, port in use, error, program using [Web] port) from the status that
        the service lps-basic-web writes."""
        cfg = self.cfg
        from .services import local_addresses
        from .webedit import read_status
        st = read_status() or {}
        if st.get("wanted") != cfg.web_port:
            st = {}         # not started yet with this file
        if st.get("state") == "error":
            return [], 0, st.get("error", ""), ""
        port = st.get("port", cfg.web_port) if st.get("state") == "running" else cfg.web_port
        suffix = "" if port == 80 else ":%d" % port
        urls = [("http://%s%s" % (a, suffix), where) for a, where in self._web_addresses(local_addresses)]
        return urls, port, "", st.get("busy_by") or "another program"

    def _web_addresses(self, local_addresses):
        """(address, where) of the settings page: the address on the Pi's own Wi-Fi first (for phones joined to it),
        then its addresses on other networks (home Wi-Fi, cable), where phones on those networks reach it."""
        cfg = self.cfg
        result = []
        if cfg.server_address:
            result.append((cfg.server_address, "Wi-Fi " + cfg.ap_ssid if cfg.builtin_ap_wifi else ""))
        if cfg.wifi2_mode == "access_point" and cfg.wifi2_address:
            result.append((cfg.wifi2_address, "Wi-Fi " + cfg.wifi2_ssid))
        limit = len(result) + 2
        for a in local_addresses(""):
            if len(result) < limit and all(a != r[0] for r in result):
                result.append((a, ""))
        return result

    def _web_line(self):
        cfg = self.cfg
        if not cfg.web_login_password():
            return "Settings page in the browser: off (set [Web] password)"
        urls, port, error, busy_by = self._web_state()
        if error:
            return "Settings page in the browser not running: %s" % error
        note = "   (port %d is used by %s)" % (cfg.web_port, busy_by) if port != cfg.web_port else ""
        return "Settings in the browser:  %s   (Password: %s)%s" % (
            "  or  ".join(u + ("  (%s)" % where if where else "") for u, where in urls) or "(no network)", "the [Web] password" if cfg.web_password else "the Wi-Fi password",
            note)

    def _web_qr(self):
        """Settings page addresses for the start screen QR codes: [(url, caption)], at most two - one for phones on
        the Pi's own Wi-Fi, one for phones on another network the Pi is connected to (home Wi-Fi, cable)."""
        if self.platform != "pi" or not self.cfg.web_editor or not self.cfg.web_login_password():
            return []
        urls = self._web_state()[0]
        # the Pi's own Wi-Fi and its first address on another network (home); a second camera network only
        # when there is no other network
        others = [u for u in urls[1:] if not u[1]] or urls[1:]
        return [(url, where or url.split("//", 1)[1].split(":", 1)[0]) for url, where in urls[:1] + others[:1]]

    def _wifi_qr(self):
        """Wi-Fi networks that this Pi creates, for the Wi-Fi QR codes: [(text, caption)]."""
        from . import startqr
        cfg = self.cfg
        if self.platform != "pi":
            return []
        result = []
        if cfg.builtin_ap_wifi:
            result.append((startqr.wifi_text(cfg.ap_ssid, cfg.ap_password), cfg.ap_ssid))
        if cfg.wifi2_mode == "access_point":
            result.append((startqr.wifi_text(cfg.wifi2_ssid, cfg.wifi2_password), cfg.wifi2_ssid))
        return result

    def _send_qr(self):
        """The built-in FTP server for Live Photo Show Send: [(ftp://... text, caption = address)], at most two."""
        from . import startqr
        from .services import local_addresses
        cfg = self.cfg
        if not cfg.builtin_ftp_server or not self.services or not self.services.ftp_running:
            return []
        if cfg.server_address:
            addrs = [cfg.server_address]
            if cfg.wifi2_mode == "access_point" and cfg.wifi2_address:
                addrs.append(cfg.wifi2_address)
        else:
            addrs = local_addresses("")[:2]
        port = "" if cfg.ftp_port == 21 else ":%d" % cfg.ftp_port
        return [(startqr.ftp_text(a, cfg.ftp_port, cfg.ftp_user, cfg.ftp_password), a + port) for a in addrs]

    def _start_cards(self):
        """The QR cards of the start screen: Wi-Fi, LPS Send, Settings (only those that apply)."""
        from . import startqr
        cards = [startqr.card(startqr.WIFI, self._wifi_qr()), startqr.card(startqr.SEND, self._send_qr()),
                 startqr.card(startqr.SETTINGS, self._web_qr())]
        return [c for c in cards if c]

    def _how_to_edit(self):
        if self.platform == "pi":
            web = ""
            if self.cfg.web_editor and self.cfg.web_login_password():
                from .webedit import read_status
                st = read_status() or {}
                port = st.get("port") if st.get("state") == "running" and st.get("wanted") == self.cfg.web_port \
                    else self.cfg.web_port
                from .services import local_addresses
                suffix = "" if port == 80 else ":%d" % port
                addrs = [a for a, _ in Session._web_addresses(self, local_addresses)] or ["lps.local"]
                web = "in the browser (%s), " % "  or  ".join("http://%s%s" % (a, suffix) for a in addrs)
            return "Correct it %son a computer (SD card, boot partition) or over SSH; it is checked again when saved." % web
        return "Correct it with a text editor; it is checked again when saved.   (Esc = quit)"
