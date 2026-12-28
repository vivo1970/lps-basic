"""Photos from another FTP server (folder = ftp://host/path), for example a NAS that receives the camera's uploads.

One thread logs in, lists the folder every poll_interval_seconds and downloads only the newest new or changed
photo into a local cache folder. The photo is checked (complete JPEG) before it gets its real name there, so the
normal watcher, which shows it, never sees a partial download. Same rules as the folder watcher: no queue, only
the newest photo counts, and photos already on the server at start are ignored unless show_existing_at_start =
true. Nothing is changed or deleted on the server.
"""

import calendar
import datetime
import errno
import ftplib
import logging
import os
import re
import secrets
import socket
import threading
import time

from . import validation

log = logging.getLogger("lps")

RETRY_S = 5.0
LOGIN_RETRY_S = 60.0        # after a refused login: NAS systems block an address after repeated wrong passwords
TIMEOUT_S = 15.0
KEEP_IN_CACHE = 10          # downloaded photos kept in the cache folder (the newest ones)
MAX_DEPTH = 8               # include_subfolders: how deep
MAX_TRIES_PER_POLL = 3      # downloads per poll when the newest photo is still being uploaded
MAX_FILE_BYTES = 400 * 1024 * 1024
TEMP_SUFFIX = ".lps-part"

_MONTHS = {m: i for i, m in enumerate(["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov",
                                       "dec"], 1)}
_UNIX_LIST = re.compile(r"^([-dlcbps])\S{9}\S*\s+\d+\s+(?:\S+\s+){1,2}?(\d+)\s+([A-Za-z]{3})\s+(\d{1,2})\s+"
                        r"(\d{1,2}:\d{2}|\d{4})\s+(.+)$")
_DOS_LIST = re.compile(r"^(\d{2})-(\d{2})-(\d{2}|\d{4})\s+(\d{1,2}):(\d{2})\s*([AaPp][Mm])?\s+(<DIR>|\d+)\s+(.+)$")


class RemoteFile:
    __slots__ = ("path", "name", "size", "stamp")

    def __init__(self, path, name, size, stamp):
        self.path = path        # absolute path on the server
        self.name = name
        self.size = size
        self.stamp = stamp      # seconds; only compared with stamps of the same server

    @property
    def key(self):
        return self.size, self.stamp


class LoginRefused(Exception):
    pass


class FolderNotFound(Exception):
    pass


def default_cache_folder():
    if os.name == "nt":
        base = os.environ.get("LOCALAPPDATA") or os.path.expanduser("~")
        return os.path.join(base, "LPS-Basic", "remote-cache")
    base = os.environ.get("XDG_CACHE_HOME") or os.path.join(os.path.expanduser("~"), ".cache")
    return os.path.join(base, "lps-basic", "remote")


def parse_mlsd_modify(text):
    """MLSD 'modify' fact (UTC, YYYYMMDDHHMMSS[.sss]) as seconds, or 0."""
    m = re.fullmatch(r"(\d{4})(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})(\.\d+)?", text or "")
    if not m:
        return 0.0
    try:
        t = calendar.timegm(tuple(int(x) for x in m.groups()[:6]))
    except (ValueError, OverflowError):
        return 0.0
    return t + (float(m.group(7)) if m.group(7) else 0.0)


def parse_list_line(line, now=None):
    """One line of a LIST answer (Unix or DOS style): (name, is_dir, size, stamp), or None (links, other
    entries, lines that cannot be read). The stamp has minute resolution, in the server's local time."""
    now = now or datetime.datetime.now()
    m = _UNIX_LIST.match(line)
    if m:
        kind, size, mon, day, tod, name = m.groups()
        if kind not in "-d" or mon.lower() not in _MONTHS:
            return None
        try:
            if ":" in tod:
                hh, mm = (int(x) for x in tod.split(":"))
                d = datetime.datetime(now.year, _MONTHS[mon.lower()], int(day), hh, mm)
                if d > now + datetime.timedelta(days=1):    # "Dec 31 23:59" seen in January: last year
                    d = d.replace(year=now.year - 1)
            else:
                d = datetime.datetime(int(tod), _MONTHS[mon.lower()], int(day))
        except ValueError:
            return None
        return name, kind == "d", int(size), calendar.timegm(d.timetuple())
    m = _DOS_LIST.match(line)
    if m:
        mo, dd, yy, hh, mi, ampm, size, name = m.groups()
        year = int(yy)
        if year < 100:
            year += 2000 if year < 70 else 1900
        hour = int(hh)
        if ampm:
            hour = hour % 12 + (12 if ampm.lower() == "pm" else 0)
        try:
            d = datetime.datetime(year, int(mo), int(dd), hour, int(mi))
        except ValueError:
            return None
        is_dir = size == "<DIR>"
        return name, is_dir, 0 if is_dir else int(size), calendar.timegm(d.timetuple())
    return None


def skipped_folder(name):
    """Hidden folders and the recycle bins of NAS systems (QNAP @Recycle, Synology #recycle, @eaDir)."""
    return name.startswith((".", "@", "#")) or name.lower() in ("$recycle.bin", "lost+found")


def describe_error(ex, port):
    if isinstance(ex, LoginRefused):
        return str(ex)
    if isinstance(ex, FolderNotFound):
        return str(ex)
    if isinstance(ex, socket.gaierror):
        return "unknown server name (check the address in [Source] location)"
    if isinstance(ex, ConnectionRefusedError):
        return "connection refused on port %d (is the FTP service of that device switched on?)" % port
    if isinstance(ex, (socket.timeout, TimeoutError)):
        return "no answer (check the address in [Source] location and that this device is on the same network)"
    if isinstance(ex, EOFError):
        return "the server closed the connection"
    code = getattr(ex, "errno", None)
    if code in (errno.EHOSTUNREACH, errno.ENETUNREACH, getattr(errno, "WSAEHOSTUNREACH", -1),
                getattr(errno, "WSAENETUNREACH", -1)):
        return "not reachable from this device's network"
    if isinstance(ex, ftplib.Error):
        return "the server answered: %s" % str(ex).strip()
    return str(getattr(ex, "strerror", None) or ex)


class RemoteSource:
    def __init__(self, cfg, cache_folder, on_downloaded=None, on_changed=None):
        self.cfg = cfg
        self.cache = cache_folder
        self.on_downloaded = on_downloaded or (lambda path: None)
        self.on_changed = on_changed or (lambda: None)
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self._thread = None
        self._ftp = None
        self._mlsd = False
        self._seen = {}         # path -> key already handled (baseline, downloaded, superseded, rejected)
        self._tried = {}        # path -> key whose download was not complete yet
        self._baseline_done = cfg.show_existing_at_start
        self._connected = False
        self._problem = ""
        self._count = 0
        self._shown_count = -1

    @property
    def url(self):
        port = "" if self.cfg.remote_port == 21 else ":%d" % self.cfg.remote_port
        return "ftp://%s%s%s" % (self.cfg.remote_host, port, self.cfg.remote_path)

    # ---- thread

    def prepare_cache(self):
        """Creates the cache folder and empties it (a new run starts without old photos). Raises OSError."""
        os.makedirs(self.cache, exist_ok=True)
        for name in os.listdir(self.cache):
            p = os.path.join(self.cache, name)
            if os.path.isfile(p):
                try:
                    os.remove(p)
                except OSError:
                    pass

    def start(self):
        self._thread = threading.Thread(target=self._run, name="LPS-Remote", daemon=True)
        self._thread.start()

    def stop(self):
        self._stop.set()
        f = self._ftp
        if f is not None and f.sock is not None:
            try:
                f.sock.shutdown(socket.SHUT_RDWR)   # wakes a thread that waits for the server
            except OSError:
                pass
        t = self._thread
        if t is not None and t.is_alive() and threading.current_thread() is not t:
            t.join(5)
        if t is None or not t.is_alive():
            self._close()

    def _run(self):
        log.info("Photos from the FTP server %s (user %s), cache %s", self.url, self.cfg.remote_user or "anonymous",
                 self.cache)
        while not self._stop.is_set():
            wait = self.cfg.poll_interval_seconds
            try:
                if self._ftp is None:
                    self._connect()
                self.poll()
            except Exception as ex:  # noqa: BLE001 - every failure means: report, reconnect later
                if not isinstance(ex, (OSError, EOFError, ftplib.Error, LoginRefused, FolderNotFound)):
                    log.exception("FTP server %s", self.url)
                self._close()
                self._set_state(False, "FTP server %s: %s" % (self.url, describe_error(ex, self.cfg.remote_port)))
                wait = max(wait, LOGIN_RETRY_S if isinstance(ex, LoginRefused) else RETRY_S)
            self._stop.wait(wait)
        self._close()

    def _connect(self):
        c = self.cfg
        f = ftplib.FTP(timeout=TIMEOUT_S)
        f.encoding = "utf-8"
        try:
            f.connect(c.remote_host, c.remote_port)
            try:
                f.login(c.remote_user or "anonymous", c.remote_password if c.remote_user else "anonymous@")
            except ftplib.error_perm as ex:
                raise LoginRefused("login refused for user '%s' (%s): check remote_user and remote_password in [Source]"
                                   % (c.remote_user or "anonymous", str(ex).strip()))
            try:
                f.sendcmd("OPTS UTF8 ON")
            except ftplib.Error:
                pass
            try:
                self._mlsd = "MLST" in f.sendcmd("FEAT").upper()
            except ftplib.Error:
                self._mlsd = False
            f.voidcmd("TYPE I")
            try:
                f.cwd(c.remote_path)
            except ftplib.error_perm:
                raise FolderNotFound("folder %s not found (or not allowed) on the server" % c.remote_path)
        except BaseException:
            try:
                f.close()
            except Exception:
                pass
            raise
        self._ftp = f
        log.info("FTP server %s: logged in (%s)", self.url, "MLSD" if self._mlsd else "LIST")

    def _close(self):
        f, self._ftp = self._ftp, None
        if f is not None:
            try:
                f.quit()
            except Exception:
                try:
                    f.close()
                except Exception:
                    pass

    # ---- one pass (public for tests)

    def poll(self):
        """Lists the folder and downloads the newest new photo. Returns the local path of a downloaded photo, or
        None."""
        files = self._list_all()
        self._set_state(True, "", len(files))
        if not self._baseline_done:
            for f in files:
                self._seen[f.path] = f.key
            self._baseline_done = True
            log.info("FTP server %s: %d existing photo(s) ignored.", self.url, len(files))
            return None
        present = {f.path for f in files}
        for d in (self._seen, self._tried):
            for p in [p for p in d if p not in present]:
                del d[p]
        fresh = [f for f in files if f.size > 0 and self._seen.get(f.path) != f.key]
        fresh.sort(key=lambda f: (f.stamp, f.name.lower()), reverse=True)
        for i, f in enumerate(fresh[:MAX_TRIES_PER_POLL]):
            if self._stop.is_set():
                return None
            if f.size > MAX_FILE_BYTES:
                self._seen[f.path] = f.key
                log.warning("FTP server: %s is too large (%d MB), skipped", f.path, f.size // (1024 * 1024))
                continue
            t0 = time.monotonic()
            data = self._download(f)
            r = validation.validate(data)
            if r.verdict == validation.OK:
                for older in fresh[i:]:
                    self._seen[older.path] = older.key
                path = self._store(f.name, data)
                log.info("FTP server: downloaded %s (%d KB, %d ms)", f.path, len(data) // 1024,
                         (time.monotonic() - t0) * 1000)
                self.on_downloaded(path)
                return path
            if r.verdict == validation.INVALID:
                self._seen[f.path] = f.key
                log.warning("FTP server: %s is not a photo that can be shown: %s", f.path, r.reason)
            elif self._tried.get(f.path) == f.key:
                # the same size and time twice, still not complete: a broken file; tried again if it changes
                self._seen[f.path] = f.key
                log.warning("FTP server: %s is incomplete (%s); waiting for a new version", f.path, r.reason)
            else:
                self._tried[f.path] = f.key
                log.info("FTP server: %s not complete yet (%s); will retry", f.path, r.reason)
        return None

    def _list_all(self):
        exts = set(self.cfg.extensions)
        result = []
        stack = [(self.cfg.remote_path, 0)]
        while stack:
            folder, depth = stack.pop()
            for name, is_dir, size, stamp in self._list(folder):
                path = folder.rstrip("/") + "/" + name
                if is_dir:
                    if self.cfg.include_subfolders and depth < MAX_DEPTH and not skipped_folder(name):
                        stack.append((path, depth + 1))
                    continue
                if name.startswith("."):
                    continue    # hidden files, often uploads in progress
                if os.path.splitext(name)[1][1:].lower() in exts:
                    result.append(RemoteFile(path, name, size, stamp))
        return result

    def _list(self, folder):
        f = self._ftp
        entries = []
        if self._mlsd:
            for name, facts in f.mlsd(folder):
                kind = facts.get("type", "").lower()
                if kind not in ("file", "dir") or "/" in name:
                    continue
                size = facts.get("size", "0")
                entries.append((name, kind == "dir", int(size) if size.isdigit() else 0,
                                parse_mlsd_modify(facts.get("modify"))))
            return entries
        try:
            f.cwd(folder)
        except ftplib.error_perm:
            if folder == self.cfg.remote_path:
                raise FolderNotFound("folder %s not found (or not allowed) on the server" % folder)
            return entries
        lines = []
        f.retrlines("LIST", lines.append)
        now = datetime.datetime.now()
        for line in lines:
            e = parse_list_line(line, now)
            if e is not None and e[0] not in (".", ".."):
                entries.append(e)
        return entries

    def _download(self, rf):
        chunks = []
        total = [0]

        def take(block):
            total[0] += len(block)
            if total[0] > MAX_FILE_BYTES:
                raise OSError("file larger than %d MB" % (MAX_FILE_BYTES // (1024 * 1024)))
            chunks.append(block)

        self._ftp.retrbinary("RETR " + rf.path, take, blocksize=256 * 1024)
        return b"".join(chunks)

    def _store(self, name, data):
        """Writes a checked photo into the cache: temporary hidden name, then its real name."""
        name = os.path.basename(name.replace("\\", "/")) or "photo.jpg"
        target = os.path.join(self.cache, name)
        temp = os.path.join(self.cache, ".%s.%s%s" % (name, secrets.token_hex(4), TEMP_SUFFIX))
        with open(temp, "wb") as out:
            out.write(data)
        os.replace(temp, target)
        self._prune_cache()
        return target

    def _prune_cache(self):
        try:
            with os.scandir(self.cache) as it:
                files = [(e.stat().st_mtime, e.path) for e in it if e.is_file() and not e.name.startswith(".")]
        except OSError:
            return
        files.sort(reverse=True)
        for _, p in files[KEEP_IN_CACHE:]:
            try:
                os.remove(p)
            except OSError:
                pass

    # ---- start screen

    def _set_state(self, connected, problem, count=None):
        with self._lock:
            changed = (connected != self._connected or problem != self._problem
                       or (count is not None and count != self._shown_count))
            self._connected, self._problem = connected, problem
            if count is not None:
                self._count = self._shown_count = count
        if changed:
            if problem:
                log.warning(problem)
            self.on_changed()

    def problems(self):
        with self._lock:
            return [self._problem] if self._problem else []

    def status_lines(self):
        with self._lock:
            if self._problem:
                return [self._problem]
            if not self._connected:
                return ["Connecting to the FTP server %s ..." % self.url]
            return ["Photos from the FTP server %s (user %s): connected, %d photo%s in the folder"
                    % (self.url, self.cfg.remote_user or "anonymous", self._count, "" if self._count == 1 else "s")]
