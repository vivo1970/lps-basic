"""Built-in FTP server (pyftpdlib): one user, plain FTP, passive and active mode, sub-folders.

Uploads are written to a hidden temporary name (".<name>.<random>.lps-part") and renamed when the transfer has
finished, so the watcher never sees a half-written photo; it is woken immediately after the rename.
"""

import logging
import os
import secrets
import threading

from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import DTPHandler, FTPHandler
from pyftpdlib.servers import FTPServer

log = logging.getLogger("lps")


class _ToLpsLog(logging.Handler):
    """pyftpdlib's own warnings go to the program's log. Having a handler also stops pyftpdlib from installing
    its own console logging (it does that when its logger has none)."""

    def emit(self, record):
        log.log(record.levelno, "FTP: %s", record.getMessage())


_pyftpdlib_log = logging.getLogger("pyftpdlib")
_pyftpdlib_log.setLevel(logging.WARNING)
_pyftpdlib_log.propagate = False
_pyftpdlib_log.addHandler(_ToLpsLog())
TEMP_SUFFIX = ".lps-part"


class _DataChannel(DTPHandler):
    """Renames a finished upload before the "226 Transfer complete" reply is sent, so that a camera that looks
    at the folder right after the reply already finds the file under its real name."""

    def close(self):
        if (not self._closed and self.receive and self.transfer_finished and self.file_obj is not None
                and not self.file_obj.closed):
            self.file_obj.close()
            self.cmd_channel.lps_commit(self.file_obj.name)
        super().close()


class _Handler(FTPHandler):
    # set per server by FtpService
    on_uploaded = None
    on_event = None
    max_connections = 8
    sessions = None          # the connected clients of this server (only used in the server's thread)
    banner = "Live Photo Show Basic FTP server ready."

    def handle(self):
        """A new client: refused while max_connections clients are already connected."""
        cls = type(self)
        if len(cls.sessions) >= cls.max_connections:
            log.warning("FTP: connection from %s refused: already %d connected ([FTP server] max_connections = %d)",
                        self.remote_ip, len(cls.sessions), cls.max_connections)
            if self.on_event:
                self.on_event("FTP connection from %s refused: already %d connected (max_connections)"
                              % (self.remote_ip, len(cls.sessions)))
            self.respond("421 Too many connections (at most %d). Try again later." % cls.max_connections)
            self.close_when_done()
            return
        cls.sessions.add(self)
        super().handle()

    def close(self):
        type(self).sessions.discard(self)
        super().close()

    def ftp_STOR(self, file, mode="w"):
        # 'file' is the absolute local path chosen by the camera, already checked against the user's home folder
        name = os.path.basename(file)
        if name.endswith(TEMP_SUFFIX) or mode != "w":
            self.respond("553 File name not allowed.")
            return
        temp = os.path.join(os.path.dirname(file), ".%s.%s%s" % (name, secrets.token_hex(4), TEMP_SUFFIX))
        targets = self.__dict__.setdefault("_lps_targets", {})
        targets[temp] = file
        return super().ftp_STOR(temp, mode)

    def lps_commit(self, temp):
        """Called by the data channel when the upload to 'temp' is complete: give the file its real name."""
        target = self.__dict__.get("_lps_targets", {}).pop(temp, None)
        if target is None:
            return
        try:
            os.replace(temp, target)
        except OSError as ex:
            log.warning("FTP: cannot rename %s: %s", temp, ex)
            self._remove(temp)
            return
        self.__dict__.setdefault("_lps_done", {})[temp] = target

    def on_file_received(self, file):
        target = self.__dict__.get("_lps_done", {}).pop(file, None)
        if target is None:
            return
        log.info("FTP: received %s from %s", os.path.basename(target), self.remote_ip)
        if self.on_uploaded:
            self.on_uploaded(target)

    def on_incomplete_file_received(self, file):
        target = self.__dict__.get("_lps_targets", {}).pop(file, None)
        self._remove(file)
        name = os.path.basename(target or file)
        log.warning("FTP: upload of %s from %s failed", name, self.remote_ip)
        if self.on_event:
            self.on_event("Upload of %s failed" % name)

    def on_login(self, username):
        log.info("FTP: %s logged in from %s", username, self.remote_ip)
        if self.on_event:
            self.on_event("Camera connected (%s)" % self.remote_ip)

    def on_login_failed(self, username, password):
        log.warning("FTP: login failed for '%s' from %s", username, self.remote_ip)
        if self.on_event:
            self.on_event("FTP login refused for user '%s' (%s): check user/password in the camera" % (username, self.remote_ip))

    @staticmethod
    def _remove(path):
        try:
            os.remove(path)
        except OSError:
            pass


class FtpService:
    def __init__(self, address, port, user, password, passive_first, passive_last, folder, on_uploaded, on_event,
                 max_connections=8):
        self.address = address or "0.0.0.0"
        self.port = port
        self.folder = folder
        handler = type("LpsHandler", (_Handler,), {})
        auth = DummyAuthorizer()
        # e list, l list, r read, d delete, f rename, m mkdir, w store (no append, no resume)
        auth.add_user(user, password, folder, perm="elrdfmw")
        handler.authorizer = auth
        handler.dtp_handler = _DataChannel
        handler.passive_ports = range(passive_first, passive_last + 1)
        handler.permit_foreign_addresses = False
        handler.use_sendfile = False
        handler.on_uploaded = staticmethod(on_uploaded) if on_uploaded else None
        handler.on_event = staticmethod(on_event) if on_event else None
        handler.timeout = 300
        handler.max_connections = max_connections
        handler.sessions = set()
        self._handler = handler
        self._server = None
        self._thread = None
        self._stopping = threading.Event()

    def start(self):
        """Opens the listening socket (raises OSError when the port cannot be used) and serves in a thread."""
        self._server = FTPServer((self.address, self.port), self._handler)
        # the limit for clients is max_connections (see _Handler.handle); pyftpdlib's own limit counts every
        # socket, data connections included, so it is only a safety net here
        self._server.max_cons = 512
        self._server.max_cons_per_ip = 0
        self._thread = threading.Thread(target=self._serve, name="LPS-FTP", daemon=True)
        self._thread.start()
        log.info("FTP server listening on %s:%d, folder %s", self.address, self.port, self.folder)

    def _serve(self):
        # the loop runs in this thread only; stop() just raises the flag
        try:
            while not self._stopping.is_set():
                self._server.serve_forever(timeout=0.2, blocking=False, handle_exit=False)
        except Exception:
            log.exception("FTP server stopped")
        finally:
            try:
                self._server.close_all()
            except Exception:
                pass

    def stop(self):
        self._stopping.set()
        if self._thread is not None:
            self._thread.join(3)
        self._thread = None
