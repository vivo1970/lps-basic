"""Starts the built-in FTP server and keeps retrying while it cannot start yet (for example while the Pi's
Wi-Fi network is still coming up). Reads the state of the Pi's access point and DHCP server, which are run by
the separate root service lps-basic-network (see netsetup.py). Provides the lines and problems of the start screen.
"""

import errno
import json
import logging
import os
import re
import socket
import subprocess
import threading
import time

from .ftp import FtpService

log = logging.getLogger("lps")

RETRY_S = 5.0
NETWORK_STATUS_FILE = "/run/lps-basic/network.json"


class Services:
    def __init__(self, cfg, on_uploaded=None, on_changed=None, status_file=NETWORK_STATUS_FILE):
        self.cfg = cfg
        self.on_uploaded = on_uploaded or (lambda path: None)
        self.on_changed = on_changed or (lambda: None)
        self.status_file = status_file
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self._events = []
        self._ftp = None
        self._ftp_status = ""
        self._thread = None
        self._started = time.monotonic()

    def start(self):
        if not self.cfg.builtin_ftp_server:
            return
        self._thread = threading.Thread(target=self._run, name="LPS-Services", daemon=True)
        self._thread.start()

    def stop(self):
        self._stop.set()
        if self._thread is not None:
            self._thread.join(3)
        with self._lock:
            ftp, self._ftp = self._ftp, None
        if ftp is not None:
            ftp.stop()

    def _run(self):
        while not self._stop.is_set():
            if self._ftp is None and self._try_start_ftp():
                self.on_changed()
            if self._ftp is not None:
                return
            self._stop.wait(RETRY_S)

    def _try_start_ftp(self):
        c = self.cfg
        s = FtpService(c.server_address, c.ftp_port, c.ftp_user, c.ftp_password, c.ftp_passive_first,
                       c.ftp_passive_last, c.source_folder, self.on_uploaded, self.add_event, c.ftp_max_connections)
        try:
            s.start()
        except OSError as ex:
            return self._set_ftp_status("FTP server not running: " + describe_socket_error(ex, c.ftp_port, c.server_address))
        with self._lock:
            self._ftp = s
        self._set_ftp_status("")
        return True

    def _set_ftp_status(self, value):
        with self._lock:
            if self._ftp_status == value:
                return False
            self._ftp_status = value
        if value:
            log.warning(value)
        return True

    def add_event(self, text):
        with self._lock:
            self._events.append(time.strftime("%H:%M:%S") + "  " + text)
            del self._events[:-3]
        self.on_changed()

    # ---- the Pi's access point and DHCP server (written by netsetup.py)

    def network_status(self):
        """The state written by lps-basic-network, or None when not available."""
        try:
            with open(self.status_file, "r", encoding="utf-8") as f:
                return json.load(f)
        except (OSError, ValueError):
            return None

    def _network_lines_and_problems(self):
        lines, problems = [], []
        if not self.cfg.builtin_ap_wifi and not self.cfg.builtin_dhcp_server and self.cfg.wifi2_mode == "off":
            return lines, problems
        st = self.network_status()
        if st is None:
            msg = "Wi-Fi network not started yet (service lps-basic-network)"
            lines.append(msg)
            problems.append(msg)
            return lines, problems
        ap = st.get("ap") or {}
        w2 = st.get("wifi2") or {}
        if not self.cfg.builtin_ap_wifi:
            pass
        elif ap.get("state") == "running":
            band = "2.4 GHz" if ap.get("band") == "2.4" else "5 GHz"
            lines.append("Wi-Fi network for the camera:  %s   Password: %s   (%s, channel %s%s, %s)"
                         % (ap.get("ssid", ""), self.cfg.ap_password, band, ap.get("channel", ""),
                            " chosen automatically" if ap.get("auto") else "", ap.get("interface", "")))
            if ap.get("note"):
                lines.append(ap["note"])
        else:
            msg = "Wi-Fi network not running: " + (ap.get("error") or "starting...")
            lines.append(msg)
            if ap.get("error"):
                problems.append(msg)
        self._wifi2_lines(w2, lines, problems)
        dhcp = st.get("dhcp") or {}
        if self.cfg.builtin_dhcp_server:
            if dhcp.get("state") == "running":
                pool = dhcp.get("pool") or ["", ""]
                pool2 = dhcp.get("pool2")
                lines.append("DHCP server: gives the camera an address from %s to %s%s%s" % (
                    pool[0], pool[1], "" if not pool2 else " (%s), from %s to %s (%s)" % (
                        ap.get("ssid", ""), pool2[0], pool2[1], w2.get("ssid", "")),
                    " on the Ethernet port %s (external access point)" % dhcp["interface"]
                    if not self.cfg.builtin_ap_wifi and dhcp.get("interface") else ""))
            elif dhcp.get("error"):
                msg = "DHCP server not running: " + dhcp["error"]
                lines.append(msg)
                problems.append(msg)
        clients = st.get("clients") or []
        if clients:
            lines.append("Connected to the Wi-Fi: " + ",  ".join(
                (cl.get("ip", "") + (" (%s)" % cl["name"] if cl.get("name") else "")) for cl in clients[:4]))
        return lines, problems

    def _wifi2_lines(self, w2, lines, problems):
        """[Second Wi-Fi] on the start screen."""
        mode, state = self.cfg.wifi2_mode, w2.get("state")
        if mode == "off" or w2.get("mode") != mode:
            return
        where = "   (%s)" % w2["interface"] if w2.get("interface") else ""
        if state == "error":
            msg = "Second Wi-Fi not running: " + w2.get("error", "")
            lines.append(msg)
            problems.append(msg)
        elif mode == "access_point" and state == "running":
            lines.append("Second Wi-Fi network for the camera:  %s   Password: %s   (2.4 GHz, channel %s%s, %s)"
                         % (w2.get("ssid", ""), self.cfg.wifi2_password, w2.get("channel", ""),
                            " chosen automatically" if w2.get("auto") else "", w2.get("interface", "")))
            if w2.get("note"):
                lines.append(w2["note"])
        elif mode == "client" and state == "connected":
            lines.append("Second Wi-Fi: connected to %s, address %s%s" % (w2.get("ssid", ""), w2.get("address", ""), where))
        elif mode == "client" and state == "other":
            msg = ("Second Wi-Fi: cannot join %s (check ssid and password in [Second Wi-Fi]); connected to %s "
                   "instead%s" % (w2.get("ssid", ""), w2.get("other", ""), where))
            lines.append(msg)
            problems.append(msg)
        else:
            lines.append("Second Wi-Fi: %s %s...%s" % ("joining" if mode == "client" else "starting",
                                                      w2.get("ssid", ""), where))

    # ---- start screen

    def problems(self):
        """Services that should run but do not (yet), with the reason; empty when everything needed runs."""
        result = []
        with self._lock:
            if self.cfg.builtin_ftp_server and self._ftp is None and self._ftp_status:
                result.append(self._ftp_status)
        result.extend(self._network_lines_and_problems()[1])
        return result

    @property
    def ftp_running(self):
        with self._lock:
            return self._ftp is not None

    def status_lines(self):
        lines = self._network_lines_and_problems()[0]
        with self._lock:
            if self.cfg.builtin_ftp_server:
                if self._ftp is not None:
                    addrs = local_addresses(self.cfg.server_address)
                    if self.cfg.wifi2_mode == "access_point" and self.cfg.server_address:
                        # cameras on the second network use this device's address there
                        addrs = ["%s (%s)" % (self.cfg.server_address, self.cfg.ap_ssid),
                                 "%s (%s)" % (self.cfg.wifi2_address, self.cfg.wifi2_ssid)]
                    a = "  or  ".join(addrs) if addrs else "(no network)"
                    lines.append("Camera FTP settings:  server %s   port %d   user %s   password %s"
                                 % (a, self.cfg.ftp_port, self.cfg.ftp_user, self.cfg.ftp_password))
                else:
                    lines.append(self._ftp_status or "FTP server starting...")
            lines.extend(self._events)
        return lines


def describe_socket_error(ex, port, address):
    while getattr(ex, "errno", None) is None and ex.args and isinstance(ex.args[0], OSError):
        ex = ex.args[0]  # pyftpdlib wraps the socket error
    code = getattr(ex, "errno", None)
    # on Windows sockets report the WSA codes
    if code in (errno.EADDRINUSE, getattr(errno, "WSAEADDRINUSE", -1)):
        return "port %d is already used by another program (another FTP server? stop it or change [FTP server] port)" % port
    if code in (errno.EACCES, errno.EPERM, getattr(errno, "WSAEACCES", -1)):
        return ("port %d can only be used with administrator rights (ports below 1024): install with setup-pi.sh, "
                "or use a port above 1023 in [FTP server] port and in the camera" % port)
    if code in (errno.EADDRNOTAVAIL, getattr(errno, "WSAEADDRNOTAVAIL", -1)):
        return "this device has no address %s yet (Wi-Fi network not up, or fixed address not set)" % address
    return str(ex.strerror or ex)


def local_addresses(configured):
    """IPv4 addresses of this device that a camera can use (the configured one, or all connected networks)."""
    if configured:
        return [configured]
    found = []
    try:
        out = subprocess.run(["ip", "-4", "-o", "addr", "show", "up", "scope", "global"], capture_output=True,
                             text=True, timeout=2).stdout
        found = re.findall(r"\binet (\d+\.\d+\.\d+\.\d+)/", out)
    except (OSError, subprocess.SubprocessError):
        try:
            found = [ai[4][0] for ai in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET)]
        except OSError:
            pass
    result = []
    for a in found:
        if a.startswith("127.") or a.startswith("169.254.") or a in result:
            continue
        result.append(a)
    return result
