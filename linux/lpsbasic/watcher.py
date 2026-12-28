"""One worker thread: scans the source folder periodically, picks the newest new/changed file, loads it only
when it is complete and valid, and hands it to the display. No queue: only the newest valid photo counts.
Same rules as the Windows edition."""

import logging
import os
import threading
import time

from . import imaging

log = logging.getLogger("lps")

MAX_TRIES_PER_TICK = 4
INCOMPLETE_GIVE_UP_S = 60.0
MAX_SUBFOLDER_DEPTH = 8       # include_subfolders: how many levels below the photo folder (as on Windows and Android)


class Watcher:
    def __init__(self, cfg, canvas, on_image, on_status=None):
        """canvas: function returning the current imaging.Canvas. on_image(Loaded), on_status(text)."""
        self.cfg = cfg
        self.canvas = canvas
        self.on_image = on_image
        self.on_status = on_status or (lambda s: None)
        self._stop = threading.Event()
        self._wake = threading.Event()
        self._idle = threading.Event()
        self._idle.set()
        self._seen = {}          # path -> revision key already handled (baseline, shown, superseded, rejected)
        self._incomplete = {}    # path -> (revision key, first seen incomplete, monotonic seconds)
        self._baseline_done = cfg.show_existing_at_start
        self._last_status = ""
        self._thread = None
        self.clock = time.monotonic

    def start(self):
        self._thread = threading.Thread(target=self._run, name="LPS-Watcher", daemon=True)
        self._thread.start()

    def stop(self):
        self._stop.set()
        self._wake.set()
        t = self._thread
        if t is not None and t.is_alive() and threading.current_thread() is not t:
            t.join(3)

    def signal_idle(self):
        """Called by the display when the transition has finished and a new photo may be prepared."""
        self._idle.set()

    def wake(self):
        """Scan now instead of waiting for the next poll (the built-in FTP server has received a file)."""
        self._wake.set()

    def _run(self):
        log.info("Watcher started. Folder: %s", self.cfg.source_folder)
        while not self._stop.is_set():
            try:
                self.tick()
            except Exception:
                log.exception("Scan failed")
            self._wake.wait(self.cfg.poll_interval_seconds)
            self._wake.clear()
        log.info("Watcher stopped.")

    def tick(self):
        """One polling pass. Returns True if a photo was handed to the display. Public for tests."""
        try:
            files = self._scan()
            self._set_status("")
        except OSError as ex:
            self._set_status("Source folder not available: %s" % (ex.strerror or ex))
            return False

        if not self._baseline_done:
            for f in files:
                self._seen[f.path] = f.key
            self._baseline_done = True
            log.info("Baseline: %d existing file(s) ignored.", len(files))
            return False

        self._prune(files)
        fresh = [f for f in files if self._seen.get(f.path) != f.key]
        if not fresh:
            return False
        fresh.sort(key=lambda f: (f.stamp, f.name.lower()), reverse=True)

        for i, c in enumerate(fresh[:MAX_TRIES_PER_TICK]):
            # do not prepare the next frame while a transition is still running
            while not self._idle.wait(0.2):
                if self._stop.is_set():
                    return False
            if self._stop.is_set():
                return False
            t0 = time.monotonic()
            r = imaging.load(c, self.cfg, self.canvas(), self._stop.is_set)
            if self._stop.is_set():
                return False

            if r.status == imaging.OK:
                for f in fresh[i:]:  # everything older than the presented photo is superseded
                    self._seen[f.path] = f.key
                log.info("Showing %s (%dx%d, loaded in %d ms)", c.name, r.image.source_size[0], r.image.source_size[1],
                         (time.monotonic() - t0) * 1000)
                self._idle.clear()
                self.on_image(r.image)
                return True

            if r.status == imaging.REJECTED:
                self._seen[c.path] = c.key
                log.warning("Rejected %s: %s", c.name, r.reason)
            else:
                now = self.clock()
                info = self._incomplete.get(c.path)
                if info is None or info[0] != c.key:
                    info = (c.key, now)
                    self._incomplete[c.path] = info
                if now - info[1] > INCOMPLETE_GIVE_UP_S:
                    self._seen[c.path] = c.key
                    log.warning("Giving up on %s: still incomplete after %d s (%s)", c.name, INCOMPLETE_GIVE_UP_S, r.reason)
                else:
                    log.info("Not ready: %s (%s); will retry.", c.name, r.reason)
        return False

    def _prune(self, files):
        present = {f.path for f in files}
        for d in (self._seen, self._incomplete):
            for p in [p for p in d if p not in present]:
                del d[p]

    def _set_status(self, s):
        if s == self._last_status:
            return
        self._last_status = s
        if s:
            log.warning(s)
        self.on_status(s)

    def _scan(self):
        folder = self.cfg.source_folder
        if not os.path.isdir(folder):
            raise FileNotFoundError(2, "'%s' not found" % folder)
        exts = set(self.cfg.extensions)
        result = []
        stack = [(folder, 0)]
        while stack:
            d, depth = stack.pop()
            try:
                it = os.scandir(d)
            except OSError:
                if d == folder:
                    raise
                continue  # a sub-folder that cannot be read
            with it:
                for e in it:
                    try:
                        if e.is_dir(follow_symlinks=False):
                            if (self.cfg.include_subfolders and depth < MAX_SUBFOLDER_DEPTH
                                    and not e.name.startswith(".")):
                                stack.append((e.path, depth + 1))
                            continue
                        if e.name.startswith("."):
                            continue  # hidden files, including the FTP server's uploads in progress
                        ext = os.path.splitext(e.name)[1][1:].lower()
                        if ext not in exts:
                            continue
                        st = e.stat()
                    except OSError:
                        continue
                    ctime = getattr(st, "st_birthtime_ns", None) or st.st_ctime_ns
                    mtime = st.st_mtime_ns
                    stamp = {"created": ctime, "modified": mtime}.get(self.cfg.latest_by, max(ctime, mtime))
                    result.append(imaging.Candidate(e.path, e.name, st.st_size, mtime, ctime, stamp))
        return result
