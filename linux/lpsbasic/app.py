"""Main program: settings check, start screen, watcher, built-in services, presentation loop.

The settings file is watched: when it changes the program starts again with the new settings (errors are shown
on the screen until the file is correct). This matters on the Raspberry Pi, which has no keyboard or editor.
"""

import argparse
import logging
import logging.handlers
import os
import queue
import sys
import time

from . import config as config_mod
from .default_ini import default_ini
from .info import NAME, VERSION, platform_name

log = logging.getLogger("lps")

CONFIG_NAME = "lps-basic.ini"
STATUS_REFRESH_S = 3.0
CONFIG_POLL_S = 2.0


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


def default_photo_folder():
    return os.path.join(os.path.expanduser("~"), "Pictures", "LPS-Basic")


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

    deadline = time.monotonic() + args.exit_after if args.exit_after > 0 else None
    while True:
        outcome = Session(path, platform, deadline).run()
        if outcome != "reload":
            return 0
        log.info("Settings file changed: starting again.")


class Session:
    """One run with one version of the settings file."""

    def __init__(self, path, platform, deadline=None):
        self.path = path
        self.platform = platform
        self.deadline = deadline
        self.stamp = file_stamp(path)
        self.errors = []
        self.warnings = []
        self.cfg = None
        self.display = None
        self.watcher = None
        self.services = None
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
                self.display.set_start_frame(self.display.to_surface(load_start_image(cfg.start_image, cfg, self.display.canvas)))
            except Exception as ex:
                w = "start_image could not be loaded: %s" % ex
                self.warnings.append(w)
                log.warning(w)
        self.watcher = Watcher(cfg, lambda: self.display.canvas, self.images.put, self._on_source_status)
        self.watcher.start()
        self.services = Services(cfg, on_uploaded=lambda p: self.watcher and self.watcher.wake(),
                                 on_changed=self._mark_text)
        self.services.start()
        log.info("Services: FTP %s, DHCP %s, Wi-Fi access point %s",
                 *["built-in" if b else "external" for b in (cfg.builtin_ftp_server, cfg.builtin_dhcp_server,
                                                             cfg.builtin_ap_wifi)])

    def _stop_workers(self):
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
        next_config_check = time.monotonic() + CONFIG_POLL_S
        next_status = time.monotonic()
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
                    pygame.image.save(self.display.screen, shot)
                return "exit"
            if now >= next_config_check:
                next_config_check = now + CONFIG_POLL_S
                if file_stamp(self.path) != self.stamp:
                    return "reload"

            if not self.display.animating:
                try:
                    img = self.images.get_nowait()
                except queue.Empty:
                    img = None
                if img is not None:
                    self.image_shown = True
                    self.display.present(self.display.to_surface(img.frame))
                    if not self.display.animating and self.watcher:
                        self.watcher.signal_idle()

            if not self.image_shown and (self.text_dirty or now >= next_status):
                next_status = now + STATUS_REFRESH_S
                self.text_dirty = False
                self._update_text(now)

            if self.display.draw() and self.watcher:
                self.watcher.signal_idle()
            clock.tick(60 if self.display.animating else 20)

    def _update_text(self, now):
        cfg = self.cfg
        if self.errors:
            lines = [("%s %s" % (NAME, VERSION), "title"), ("", ""),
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
        lines = [("%s %s" % (NAME, VERSION), "title"), ("", "")]
        if self.source_status:
            lines.append((self.source_status, "problem"))
        else:
            lines.append(("Waiting for the first photo in " + cfg.source_folder, "status"))
        problems = self.services.problems() if self.services else []
        if self.source_status:
            problems.append(self.source_status)
        if problems and cfg.startup_timeout_seconds > 0:
            if self.problem_since is None:
                self.problem_since = now
        else:
            self.problem_since = None
        status = self.services.status_lines() if self.services else []
        if status:
            lines.append(("", ""))
            lines += [(s, "status") for s in status]
        if self.problem_since is not None and now - self.problem_since >= cfg.startup_timeout_seconds:
            lines += [("", ""), ("Not ready after %d s:" % (now - self.problem_since), "problem")]
            lines += [(p, "problem") for p in problems]
        for w in self.warnings[:6]:
            lines.append(("! " + w, "problem"))
        lines += [("", ""), ("Settings: " + self.path + ("" if self.platform == "pi" else "   (Esc = quit)"), "status")]
        self.display.set_text(lines)

    def _how_to_edit(self):
        if self.platform == "pi":
            return "Correct it on a computer (SD card, boot partition) or over SSH; it is checked again when saved."
        return "Correct it with a text editor; it is checked again when saved.   (Esc = quit)"
