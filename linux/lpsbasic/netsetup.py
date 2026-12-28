"""Raspberry Pi: the Wi-Fi access point and DHCP server for the camera (service lps-basic-network, runs as root).

Reads [Services], [AccessPoint], [Network] and [DHCP] from lps-basic.ini, prepares the Wi-Fi interface (fixed
address, taken away from NetworkManager), runs hostapd and dnsmasq and keeps them running. It writes its state to
/run/lps-basic/network.json, which the program shows on the start screen. When the settings file changes, the
network is set up again.

    sudo python3 -m lpsbasic.netsetup [settings file]
"""

import json
import logging
import os
import re
import signal
import subprocess
import sys
import threading
import time

from . import config as config_mod
from .app import default_config_path, file_stamp

log = logging.getLogger("lps.net")

RUN_DIR = "/run/lps-basic"
STATUS_FILE = os.path.join(RUN_DIR, "network.json")
HOSTAPD_CONF = os.path.join(RUN_DIR, "hostapd.conf")
DNSMASQ_CONF = os.path.join(RUN_DIR, "dnsmasq.conf")
LEASES_FILE = os.path.join(RUN_DIR, "dnsmasq.leases")
SYS_NET = "/sys/class/net"
CHECK_S = 3.0
RETRY_S = 20.0
NETWORK_SECTIONS = ("[Services]", "[AccessPoint]", "[Network]", "[DHCP]")


# ---------------------------------------------------------------- pure helpers (unit-tested)

def network_errors(errors):
    """The settings errors that concern the network; other errors do not stop the Wi-Fi network (so that the
    Pi stays reachable over its own Wi-Fi, for example by SSH, to correct them)."""
    return [e for e in errors if any(s in e for s in NETWORK_SECTIONS) or not e.startswith("Line ")]


def wireless_interfaces(sys_net=SYS_NET):
    """[(name, is_usb)] of the Wi-Fi interfaces, USB adapters first, then by name."""
    result = []
    try:
        names = sorted(os.listdir(sys_net))
    except OSError:
        return result
    for n in names:
        base = os.path.join(sys_net, n)
        if not (os.path.isdir(os.path.join(base, "wireless")) or os.path.exists(os.path.join(base, "phy80211"))):
            continue
        device = os.path.realpath(os.path.join(base, "device")).replace("\\", "/")
        result.append((n, "/usb" in device))
    result.sort(key=lambda x: (not x[1], x[0]))
    return result


def choose_interface(setting, interfaces):
    """(name, is_usb, problem). setting 'auto' takes the first USB adapter, otherwise the built-in Wi-Fi."""
    if setting != "auto":
        for n, usb in interfaces:
            if n == setting:
                return n, usb, None
        return None, False, "Wi-Fi interface %s not found%s" % (
            setting, " (available: %s)" % ", ".join(n for n, _ in interfaces) if interfaces else "")
    if not interfaces:
        return None, False, "no Wi-Fi interface found (USB Wi-Fi adapter not plugged in, or its driver is missing)"
    n, usb = interfaces[0]
    return n, usb, None


def radio_plan(cfg, supports_5ghz):
    """(band, channel, note). Falls back to 2.4 GHz when the interface cannot do 5 GHz."""
    if cfg.ap_band == "5" and not supports_5ghz:
        return "2.4", 6, "This Wi-Fi interface has no 5 GHz: using 2.4 GHz, channel 6."
    return cfg.ap_band, cfg.ap_channel, ""


def hostapd_conf(iface, cfg, band, channel, wide=True):
    lines = [
        "# written by Live Photo Show Basic (lps-basic-network); changes are overwritten",
        "interface=%s" % iface,
        "driver=nl80211",
        "ssid=%s" % cfg.ap_ssid,
        "utf8_ssid=1",
        "country_code=%s" % cfg.ap_country,
        "ieee80211d=1",
        "wmm_enabled=1",
        "auth_algs=1",
        "ignore_broadcast_ssid=0",
        "wpa=2",
        "wpa_key_mgmt=WPA-PSK",
        "rsn_pairwise=CCMP",
        "wpa_passphrase=%s" % cfg.ap_password,
        "ieee80211n=1",
    ]
    if band == "5":
        lines += ["hw_mode=a", "channel=%d" % channel]
        if wide:
            # 80 MHz over channels 36-48 (centre 42); HT40 pair direction depends on the primary channel
            lines += ["ht_capab=[HT40%s][SHORT-GI-20][SHORT-GI-40]" % ("+" if channel in (36, 44) else "-"),
                      "ieee80211ac=1", "vht_oper_chwidth=1", "vht_oper_centr_freq_seg0_idx=42",
                      "vht_capab=[SHORT-GI-80]"]
    else:
        lines += ["hw_mode=g", "channel=%d" % channel]
        if wide:
            lines += ["ht_capab=[SHORT-GI-20]"]
    return "\n".join(lines) + "\n"


def dnsmasq_conf(iface, cfg, leases_file=LEASES_FILE):
    first, last = cfg.dhcp_pool()
    if cfg.dhcp_router == "self":
        router = "dhcp-option=option:router,%s" % cfg.server_address
    elif cfg.dhcp_router == "none":
        router = "dhcp-option=option:router"
    else:
        router = "dhcp-option=option:router,%s" % cfg.dhcp_router
    return "\n".join([
        "# written by Live Photo Show Basic (lps-basic-network); changes are overwritten",
        "interface=%s" % iface,
        "bind-interfaces",
        "except-interface=lo",
        "port=0",                      # no DNS server: DHCP only
        "no-resolv",
        "no-hosts",
        "dhcp-authoritative",
        "dhcp-range=%s,%s,255.255.255.0,%dm" % (first, last, cfg.dhcp_lease_minutes),
        router,
        "dhcp-option=option:dns-server",
        "dhcp-leasefile=%s" % leases_file,
        "pid-file=%s" % os.path.join(RUN_DIR, "dnsmasq.pid"),
        "log-dhcp",
    ]) + "\n"


def read_leases(path=LEASES_FILE, now=None):
    """[{ip, mac, name}] of the devices with a valid address, newest first."""
    now = time.time() if now is None else now
    result = []
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as f:
            rows = [line.split() for line in f]
    except OSError:
        return result
    for r in rows:
        if len(r) < 4:
            continue
        try:
            expiry = int(r[0])
        except ValueError:
            continue
        if expiry != 0 and expiry < now:
            continue
        result.append({"expiry": expiry, "mac": r[1], "ip": r[2], "name": "" if r[3] == "*" else r[3]})
    result.sort(key=lambda x: x["expiry"], reverse=True)
    return [{"ip": x["ip"], "mac": x["mac"], "name": x["name"]} for x in result]


# ---------------------------------------------------------------- system actions

def _run(cmd, check=False):
    try:
        r = subprocess.run(cmd, capture_output=True, text=True, timeout=15)
    except (OSError, subprocess.SubprocessError) as ex:
        log.warning("%s: %s", " ".join(cmd), ex)
        return False
    if r.returncode != 0:
        (log.warning if check else log.info)("%s -> %d %s", " ".join(cmd), r.returncode, (r.stderr or r.stdout).strip())
    return r.returncode == 0


def supports_5ghz(iface):
    try:
        with open(os.path.join(SYS_NET, iface, "phy80211", "name")) as f:
            phy = f.read().strip()
        out = subprocess.run(["iw", "phy", phy, "info"], capture_output=True, text=True, timeout=5).stdout
    except (OSError, subprocess.SubprocessError):
        return False
    return re.search(r"\b5[1-8]\d\d(\.\d)? MHz", out) is not None


def prepare_interface(iface, cfg):
    _run(["rfkill", "unblock", "wlan"])
    _run(["nmcli", "device", "set", iface, "managed", "no"])
    _run(["iw", "reg", "set", cfg.ap_country])
    _run(["ip", "link", "set", iface, "down"])
    _run(["ip", "addr", "flush", "dev", iface])
    _run(["ip", "link", "set", iface, "up"], check=True)
    return _run(["ip", "addr", "replace", "%s/24" % cfg.server_address, "dev", iface], check=True)


def release_interface(iface):
    _run(["ip", "addr", "flush", "dev", iface])
    _run(["nmcli", "device", "set", iface, "managed", "yes"])


def _write(path, text, mode=0o644):
    tmp = path + ".tmp"
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, mode)
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        f.write(text)
    os.chmod(tmp, mode)
    os.replace(tmp, path)


class _Child:
    """A supervised process whose output goes to the log; remembers whether a marker line was seen."""

    def __init__(self, name, cmd, marker=None):
        self.name = name
        self.marker = marker
        self.seen = threading.Event()
        self.tail = []
        self.proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, bufsize=1)
        threading.Thread(target=self._pump, daemon=True).start()

    def _pump(self):
        for line in self.proc.stdout:
            line = line.rstrip()
            if not line:
                continue
            self.tail = (self.tail + [line])[-5:]
            log.info("%s: %s", self.name, line)
            if self.marker and self.marker in line:
                self.seen.set()

    def alive(self):
        return self.proc.poll() is None

    def stop(self):
        if self.alive():
            self.proc.terminate()
            try:
                self.proc.wait(5)
            except subprocess.TimeoutExpired:
                self.proc.kill()


# ---------------------------------------------------------------- supervisor

class NetworkService:
    def __init__(self, path):
        self.path = path
        self.stop_event = threading.Event()
        self.hostapd = None
        self.dnsmasq = None
        self.iface = None
        self.status = {}

    def run(self):
        os.makedirs(RUN_DIR, exist_ok=True)
        os.chmod(RUN_DIR, 0o755)
        while not self.stop_event.is_set():
            stamp = file_stamp(self.path)
            self._apply()
            # watch: settings changed, a process died, the interface appeared/disappeared
            next_retry = time.monotonic() + RETRY_S
            while not self.stop_event.wait(CHECK_S):
                if file_stamp(self.path) != stamp:
                    log.info("Settings file changed: setting up the network again.")
                    break
                if self.status.get("ap", {}).get("state") == "running":
                    if not (self.hostapd and self.hostapd.alive()) or not os.path.exists(os.path.join(SYS_NET, self.iface)):
                        log.warning("Access point stopped: starting again.")
                        break
                    if self.dnsmasq is not None and not self.dnsmasq.alive():
                        log.warning("DHCP server stopped: starting again.")
                        break
                    self.status["clients"] = read_leases()
                    self._publish()
                elif self.status.get("retry") and time.monotonic() >= next_retry:
                    break
            self._teardown(release=False)
        self._teardown(release=True)

    def _apply(self):
        errors = []
        cfg = config_mod.load(self.path, "pi", errors) if os.path.exists(self.path) else None
        if cfg is None:
            return self._set_error("settings file %s not found" % self.path)
        if not cfg.builtin_ap_wifi:
            self.status = {"ap": {"state": "off"}, "dhcp": {"state": "off"}}
            return self._publish()
        bad = network_errors(errors)
        if bad:
            return self._set_error("the settings file has errors in the network settings (see the screen)")

        name, usb, problem = choose_interface(cfg.ap_interface, wireless_interfaces())
        if problem:
            return self._set_error(problem, retry=True)
        band, channel, note = radio_plan(cfg, supports_5ghz(name))
        if not usb and cfg.ap_interface == "auto":
            note = ("No USB Wi-Fi adapter found: using the built-in Wi-Fi. " + note).strip()
        self.iface = name
        if not prepare_interface(name, cfg):
            return self._set_error("cannot set address %s on %s" % (cfg.server_address, name), retry=True)

        last_tail = []
        for wide in (True, False):
            _write(HOSTAPD_CONF, hostapd_conf(name, cfg, band, channel, wide), 0o600)
            self.hostapd = _Child("hostapd", ["hostapd", HOSTAPD_CONF], marker="AP-ENABLED")
            if self.hostapd.seen.wait(15) and self.hostapd.alive():
                break
            last_tail = self.hostapd.tail
            log.warning("hostapd did not start%s: %s", " with the wide channel" if wide else "", " | ".join(last_tail))
            self.hostapd.stop()
            self.hostapd = None
        if self.hostapd is None:
            return self._set_error("the Wi-Fi adapter %s refused the access point settings (hostapd: %s)"
                                   % (name, " ".join(last_tail[-2:]) or "no answer"), retry=True)
        # some drivers drop the address when the interface changes mode
        _run(["ip", "addr", "replace", "%s/24" % cfg.server_address, "dev", name])

        ap = {"state": "running", "interface": name, "ssid": cfg.ap_ssid, "band": band, "channel": channel,
              "address": cfg.server_address, "note": note}
        dhcp = {"state": "off"}
        if cfg.builtin_dhcp_server:
            try:
                os.remove(LEASES_FILE)
            except OSError:
                pass
            _write(DNSMASQ_CONF, dnsmasq_conf(name, cfg))
            self.dnsmasq = _Child("dnsmasq", ["dnsmasq", "--keep-in-foreground", "--conf-file=" + DNSMASQ_CONF,
                                              "--log-facility=-"])
            time.sleep(1.5)
            if self.dnsmasq.alive():
                dhcp = {"state": "running", "pool": list(cfg.dhcp_pool())}
            else:
                dhcp = {"state": "error", "error": "dnsmasq stopped: " + " ".join(self.dnsmasq.tail)}
                self.dnsmasq = None
        self.status = {"ap": ap, "dhcp": dhcp, "clients": []}
        log.info("Wi-Fi network %s on %s (%s GHz, channel %d), address %s", cfg.ap_ssid, name, band, channel,
                 cfg.server_address)
        self._publish()

    def _set_error(self, text, retry=False):
        log.warning("Wi-Fi network not running: %s", text)
        self.status = {"ap": {"state": "error", "error": text}, "dhcp": {"state": "off"}, "retry": retry}
        self._publish()

    def _publish(self):
        st = dict(self.status)
        st.pop("retry", None)
        st["updated"] = int(time.time())
        try:
            _write(STATUS_FILE, json.dumps(st))
        except OSError as ex:
            log.warning("Cannot write %s: %s", STATUS_FILE, ex)

    def _teardown(self, release):
        for child in (self.dnsmasq, self.hostapd):
            if child is not None:
                child.stop()
        self.dnsmasq = self.hostapd = None
        if release and self.iface:
            release_interface(self.iface)


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    logging.basicConfig(level=logging.INFO, format="%(levelname)-5s %(message)s", stream=sys.stdout)
    if os.geteuid() != 0:
        print("lps-basic-network must run as root (it is started by systemd).")
        return 2
    path = os.path.abspath(argv[0]) if argv else default_config_path("pi")
    svc = NetworkService(path)
    signal.signal(signal.SIGTERM, lambda *a: svc.stop_event.set())
    signal.signal(signal.SIGINT, lambda *a: svc.stop_event.set())
    log.info("Live Photo Show Basic network service. Settings: %s", path)
    svc.run()
    return 0


if __name__ == "__main__":
    sys.exit(main())
