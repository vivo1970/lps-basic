"""Raspberry Pi: the Wi-Fi access point and DHCP server for the camera (service lps-basic-network, runs as root).

Reads [Services], [AccessPoint], [Second Wi-Fi], [Network] and [DHCP server] from lps-basic.ini, prepares the Wi-Fi
interface (fixed address, taken away from NetworkManager), runs hostapd and dnsmasq and keeps them running. With an
external access point (ap_wifi = external, dhcp_server = builtin) the addresses are given on the Ethernet port, where
the access point is connected, and only when no other DHCP server (a router) answers there. The other
Wi-Fi adapter ([Second Wi-Fi]) is left to the system, joins an existing network through NetworkManager, or is a second
access point. It writes its state to
/run/lps-basic/network.json, which the program shows on the start screen. When the settings file changes, the
network is set up again.

    sudo python3 -m lpsbasic.netsetup [settings file]
"""

import json
import logging
import math
import os
import random
import re
import select
import shutil
import signal
import socket
import struct
import subprocess
import sys
import threading
import time
import uuid

from . import config as config_mod
from .app import default_config_path, file_stamp

log = logging.getLogger("lps.net")

RUN_DIR = "/run/lps-basic"
STATUS_FILE = os.path.join(RUN_DIR, "network.json")
HOSTAPD_CONF = os.path.join(RUN_DIR, "hostapd.conf")
HOSTAPD2_CONF = os.path.join(RUN_DIR, "hostapd-second.conf")
NM_DIR = "/etc/NetworkManager/system-connections"
CLIENT_NAME = "lps-basic-client"
CLIENT_FILE = os.path.join(NM_DIR, CLIENT_NAME + ".nmconnection")
DNSMASQ_CONF = os.path.join(RUN_DIR, "dnsmasq.conf")
LEASES_FILE = os.path.join(RUN_DIR, "dnsmasq.leases")
SYS_NET = "/sys/class/net"
CHECK_S = 3.0
RETRY_S = 20.0
NETWORK_SECTIONS = ("[Services]", "[AccessPoint]", "[Second Wi-Fi]", "[Network]", "[DHCP server]")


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


def wired_interface(sys_net=SYS_NET):
    """The Ethernet port: the first physical interface that is not Wi-Fi (eth0 on the Raspberry Pi), or None."""
    try:
        names = sorted(os.listdir(sys_net))
    except OSError:
        return None
    for n in names:
        base = os.path.join(sys_net, n)
        if n == "lo" or os.path.isdir(os.path.join(base, "wireless")) or os.path.exists(os.path.join(base, "phy80211")):
            continue
        if os.path.exists(os.path.join(base, "device")):
            return n
    return None


# ---- is another DHCP server (a router) on the Ethernet network? A DISCOVER and a look at the answers

def dhcp_discover(mac, xid):
    """A DHCP DISCOVER (broadcast answer asked) for the hardware address mac (6 bytes)."""
    p = struct.pack("!BBBBIHH4s4s4s4s16s64s128s", 1, 1, 6, 0, xid, 0, 0x8000, b"\0" * 4, b"\0" * 4, b"\0" * 4,
                    b"\0" * 4, mac.ljust(16, b"\0"), b"", b"")
    p += bytes([99, 130, 83, 99, 53, 1, 1, 55, 2, 1, 3, 255])
    return p.ljust(300, b"\0")


def dhcp_offer_server(ip_packet, xid):
    """The address of the DHCP server that sent this OFFER for xid (an IPv4 packet with its UDP header), else None."""
    if len(ip_packet) < 28 or ip_packet[0] >> 4 != 4 or ip_packet[9] != 17:
        return None
    ihl = (ip_packet[0] & 15) * 4
    udp = ip_packet[ihl:ihl + 8]
    if len(udp) < 8 or struct.unpack("!HH", udp[:4]) != (67, 68):
        return None
    b = ip_packet[ihl + 8:]
    if len(b) < 240 or b[0] != 2 or struct.unpack("!I", b[4:8])[0] != xid or b[236:240] != bytes([99, 130, 83, 99]):
        return None
    server, kind, i = socket.inet_ntoa(ip_packet[12:16]), None, 240
    while i < len(b) and b[i] != 255:
        if b[i] == 0:
            i += 1
            continue
        if i + 1 >= len(b):
            break
        code, n = b[i], b[i + 1]
        val = b[i + 2:i + 2 + n]
        if code == 53 and n == 1:
            kind = val[0]
        elif code == 54 and n == 4:
            server = socket.inet_ntoa(val)
        i += 2 + n
    return server if kind == 2 else None


def other_dhcp_server(iface, own_address, wait=4.0):
    """The address of a DHCP server that answers on iface (other than own_address), None when none answers. Raises
    OSError when the check cannot be done (then the built-in DHCP server is not started)."""
    with open(os.path.join(SYS_NET, iface, "address")) as f:
        mac = bytes.fromhex(f.read().strip().replace(":", ""))
    xid = random.getrandbits(32)
    listen = socket.socket(socket.AF_PACKET, socket.SOCK_DGRAM, socket.htons(0x0800))
    send = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        listen.bind((iface, 0x0800))
        send.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        send.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        send.setsockopt(socket.SOL_SOCKET, 25, iface.encode() + b"\0")        # SO_BINDTODEVICE
        try:
            send.bind(("", 68))
        except OSError:
            send.bind(("", 0))          # port 68 in use (the DHCP client of the system): the answer is broadcast anyway
        end = time.monotonic() + wait
        for attempt in range(2):
            send.sendto(dhcp_discover(mac, xid), ("255.255.255.255", 67))
            until = min(end, time.monotonic() + wait / 2)
            while True:
                left = until - time.monotonic()
                if left <= 0 or not select.select([listen], [], [], left)[0]:
                    break
                server = dhcp_offer_server(listen.recv(2048), xid)
                if server and server != own_address:
                    return server
        return None
    finally:
        listen.close()
        send.close()


def adapter_roles(interfaces, status, five_ghz, system_state):
    """[{name, usb, five_ghz, role}] for the settings page: what each Wi-Fi adapter does now. status: network.json
    (or None); five_ghz(name) -> True, False or None (not known); system_state(name) -> (state number, network name)
    of NetworkManager."""
    status = status or {}
    ap, w2 = status.get("ap") or {}, status.get("wifi2") or {}
    result = []
    for n, usb in interfaces:
        if ap.get("interface") == n and ap.get("state") == "running":
            role = "makes the network for the cameras (%s, %s GHz)" % (ap.get("ssid", ""), ap.get("band", ""))
        elif w2.get("interface") == n and w2.get("mode") == "access_point":
            role = ("makes the second network for the cameras (%s)" % w2.get("ssid", "") if w2.get("state") == "running"
                    else "second network for the cameras: not running")
        elif w2.get("interface") == n and w2.get("mode") == "client":
            st, ssid = w2.get("state"), w2.get("ssid", "")
            role = ("joins the Wi-Fi %s" % ssid if st == "connected" else
                    "connected to %s instead of %s (wrong name or password, or out of range?)" % (w2.get("other", ""), ssid)
                    if st == "other" else "cannot join the Wi-Fi %s: %s" % (ssid, w2.get("error", "")) if st == "error"
                    else "joining the Wi-Fi %s (not connected yet)" % ssid)
        else:
            state, conn = system_state(n)
            role = ("connected to %s (by Raspberry Pi OS)" % conn if state == 100 and conn else "not used")
        result.append({"name": n, "usb": usb, "five_ghz": five_ghz(n), "role": role})
    return result


def connection_ssid(conn):
    """The Wi-Fi name of a NetworkManager connection ("netplan-wlan0-Home" -> "Home"), else the connection name."""
    try:
        out = subprocess.run(["nmcli", "-g", "802-11-wireless.ssid", "connection", "show", conn], capture_output=True,
                             text=True, timeout=5).stdout.strip()
    except (OSError, subprocess.SubprocessError):
        out = ""
    return out or conn


def _system_state(name):
    state, conn, _ = client_device_state(name)
    return state, connection_ssid(conn) if state == 100 and conn else conn


def adapters_now(status_file=STATUS_FILE):
    """adapter_roles of the adapters plugged in now, with the state written by lps-basic-network."""
    try:
        with open(status_file, encoding="utf-8") as f:
            status = json.load(f)
    except (OSError, ValueError):
        status = None
    # 5 GHz as found by lps-basic-network (the settings page may not ask the adapters itself: no netlink there)
    known = {a.get("name"): a.get("five_ghz") for a in (status or {}).get("adapters") or []}
    return adapter_roles(wireless_interfaces(), status, lambda n: known.get(n), _system_state)


def has_address(iface, address):
    out = subprocess.run(["ip", "-4", "-o", "addr", "show", "dev", iface], capture_output=True, text=True,
                         timeout=5).stdout
    return (" %s/" % address) in out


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


def choose_second_interface(setting, interfaces, used):
    """(name, problem): the Wi-Fi interface for [Second Wi-Fi]; auto = one that [AccessPoint] does not use, the
    built-in Wi-Fi first."""
    if setting != "auto":
        if setting == used:
            return None, "%s is already used by [AccessPoint]: choose the other Wi-Fi adapter (or auto)" % setting
        for n, _ in interfaces:
            if n == setting:
                return n, None
        return None, "Wi-Fi interface %s not found%s" % (
            setting, " (available: %s)" % ", ".join(n for n, _ in interfaces) if interfaces else "")
    free = sorted((n for n in interfaces if n[0] != used), key=lambda x: (x[1], x[0]))
    if not free:
        return None, ("no second Wi-Fi adapter: %s" % ("the only one (%s) makes the network of [AccessPoint]" % used
                                                       if used else "no Wi-Fi interface found"))
    return free[0][0], None


def _kf(value):
    """A value for a NetworkManager keyfile (GKeyFile escapes)."""
    v = value.replace("\\", "\\\\").replace("\n", "\\n").replace("\t", "\\t").replace("\r", "\\r")
    return "\\s" + v[1:] if v.startswith(" ") else v


def client_keyfile(iface, ssid, password, address=""):
    """NetworkManager connection that joins an existing Wi-Fi network (empty password = open network).
    address: empty = from the network's DHCP server; otherwise that fixed address (/24), without a default route."""
    lines = [
        "# written by Live Photo Show Basic (lps-basic-network) from [Second Wi-Fi]; changes are overwritten",
        "[connection]",
        "id=" + CLIENT_NAME,
        "uuid=" + str(uuid.uuid5(uuid.NAMESPACE_DNS, CLIENT_NAME + ".lps-basic")),
        "type=wifi",
        "interface-name=" + iface,
        "autoconnect=true",
        "autoconnect-priority=100",
        "",
        "[wifi]",
        "mode=infrastructure",
        "ssid=" + _kf(ssid),
        "",
    ]
    if password:
        lines += ["[wifi-security]", "key-mgmt=wpa-psk", "psk=" + _kf(password), ""]
    if address:
        lines += ["[ipv4]", "method=manual", "address1=%s/24" % address, "never-default=true", "",
                  "[ipv6]", "method=disabled", ""]
    else:
        lines += ["[ipv4]", "method=auto", "", "[ipv6]", "method=auto", ""]
    return "\n".join(lines)


def parse_device_show(text):
    """(state number, connection name, IPv4 address) from 'nmcli -g GENERAL.STATE,GENERAL.CONNECTION,IP4.ADDRESS
    device show <iface>'."""
    rows = [r.strip() for r in text.splitlines()]
    state = 0
    if rows:
        m = re.match(r"(\d+)", rows[0])
        state = int(m.group(1)) if m else 0
    conn = rows[1] if len(rows) > 1 else ""
    addr = ""
    for r in rows[2:]:
        m = re.match(r"(\d+\.\d+\.\d+\.\d+)/", r)
        if m:
            addr = m.group(1)
            break
    return state, conn, addr


def radio_plan(cfg, supports_5ghz):
    """(band, channel, note). Falls back to 2.4 GHz when the interface cannot do 5 GHz."""
    if cfg.ap_band == "5" and not supports_5ghz:
        return "2.4", 6, "This Wi-Fi interface has no 5 GHz: using 2.4 GHz, channel 6."
    return cfg.ap_band, cfg.ap_channel, ""


# ---- channel = auto: the least busy channel, from a scan of the networks around

AUTO_CHANNELS = {"2.4": [1, 6, 11], "5": [36, 40, 44, 48]}   # 2.4: the channels that do not overlap; 5: no radar
_OWN_NETWORK_DBM = -30.0     # a channel to avoid (our other network) counts as a very strong network on it


def freq_channel(mhz):
    """Wi-Fi channel number of a frequency in MHz (0 when unknown)."""
    if mhz == 2484:
        return 14
    if 2412 <= mhz <= 2472:
        return (mhz - 2407) // 5
    if 5000 <= mhz <= 5900:
        return (mhz - 5000) // 5
    return 0


def parse_scan(text):
    """[(channel, signal dBm, 'above' | 'below' | '')] of the networks in the output of `iw dev <if> scan`."""
    nets, cur = [], None
    for raw in text.splitlines():
        line = raw.strip()
        if raw.startswith("BSS "):
            if cur and cur[0]:
                nets.append(tuple(cur))
            cur = [0, -100.0, ""]
        elif cur is None:
            continue
        elif line.startswith("freq:"):
            try:
                cur[0] = freq_channel(int(float(line.split(":", 1)[1])))
            except ValueError:
                pass
        elif line.startswith("signal:"):
            try:
                cur[1] = float(line.split(":", 1)[1].split()[0])
            except (ValueError, IndexError):
                pass
        elif line.startswith("* secondary channel offset:"):
            v = line.split(":", 1)[1].strip()
            cur[2] = v if v in ("above", "below") else ""
    if cur and cur[0]:
        nets.append(tuple(cur))
    return nets


def _overlap(band, net_channel, second, candidate):
    """How much a network on net_channel disturbs our network on candidate (0 .. 1)."""
    if band == "2.4":
        if net_channel > 14:
            return 0.0
        centres = [net_channel] + ([net_channel + 4] if second == "above" else [net_channel - 4] if second == "below" else [])
        return max(max(0.0, 1.0 - abs(c - candidate) / 5.0) for c in centres)
    if net_channel < 32:
        return 0.0
    if net_channel == candidate:
        return 1.0
    return 0.5 if 36 <= net_channel <= 48 else 0.0     # inside the 36 - 48 block our 80 MHz network uses


def channel_scores(nets, band, avoid=()):
    """{channel: interference in mW} for the candidate channels of the band (lower = quieter)."""
    nets = list(nets) + [(a, _OWN_NETWORK_DBM, "") for a in avoid]
    return {c: sum(_overlap(band, ch, second, c) * 10 ** (dbm / 10.0) for ch, dbm, second in nets)
            for c in AUTO_CHANNELS[band]}


def choose_channel(nets, band, avoid=()):
    """(channel, one line for the log): the quietest candidate; equal scores keep the order 1, 6, 11 / 36 ... 48."""
    scores = channel_scores(nets, band, avoid)
    best = min(AUTO_CHANNELS[band], key=lambda c: (scores[c], AUTO_CHANNELS[band].index(c)))
    heard = sum(1 for ch, _, _ in nets if (ch <= 14) == (band == "2.4"))

    def dbm(mw):
        return "free" if mw <= 0 else "%.0f dBm" % (10 * math.log10(mw))
    detail = ", ".join("%d: %s" % (c, dbm(scores[c])) for c in AUTO_CHANNELS[band])
    return best, "%d network(s) heard on %s GHz; interference %s" % (heard, band, detail)


def scan(iface, attempts=3):
    """Output of `iw dev <iface> scan` ("" when it fails); the interface must be up and not yet an access point."""
    for i in range(attempts):
        try:
            r = subprocess.run(["iw", "dev", iface, "scan"], capture_output=True, text=True, timeout=25)
        except (OSError, subprocess.SubprocessError) as ex:
            log.info("Wi-Fi scan on %s failed: %s", iface, ex)
            return ""
        if r.returncode == 0:
            return r.stdout or "\n"     # "\n": the scan worked, nothing around
        log.info("Wi-Fi scan on %s: %s", iface, (r.stderr or r.stdout).strip())
        time.sleep(1.5)        # "Device or resource busy" right after the interface came up
    return ""


def auto_channel(iface, band, fallback, avoid=()):
    """(channel, note for the start screen): the least busy channel, or the fallback when the scan fails."""
    text = scan(iface)
    if not text:
        log.warning("Channel auto: no scan on %s, using channel %d.", iface, fallback)
        return fallback, "Channel auto: the Wi-Fi scan failed, channel %d is used." % fallback
    channel, detail = choose_channel(parse_scan(text), band, avoid)
    log.info("Channel auto on %s: %s -> channel %d", iface, detail, channel)
    return channel, ""


def hostapd_conf(iface, cfg, band, channel, wide=True, ssid=None, password=None):
    lines = [
        "# written by Live Photo Show Basic (lps-basic-network); changes are overwritten",
        "interface=%s" % iface,
        "driver=nl80211",
        "ssid=%s" % (cfg.ap_ssid if ssid is None else ssid),
        "utf8_ssid=1",
        "country_code=%s" % cfg.ap_country,
        "ieee80211d=1",
        "wmm_enabled=1",
        "auth_algs=1",
        "ignore_broadcast_ssid=0",
        "wpa=2",
        "wpa_key_mgmt=WPA-PSK",
        "rsn_pairwise=CCMP",
        "wpa_passphrase=%s" % (cfg.ap_password if password is None else password),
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


def dnsmasq_conf(iface, cfg, leases_file=LEASES_FILE, second_iface=None):
    """DHCP for the network of [AccessPoint] and, with second_iface, for the second access point."""
    first, last = cfg.dhcp_pool()
    if cfg.dhcp_router == "self":
        router = "dhcp-option=tag:ap1,option:router,%s" % cfg.server_address
    elif cfg.dhcp_router == "none":
        router = "dhcp-option=tag:ap1,option:router"
    else:
        router = "dhcp-option=tag:ap1,option:router,%s" % cfg.dhcp_router
    lines = [
        "# written by Live Photo Show Basic (lps-basic-network); changes are overwritten",
        "interface=%s" % iface,
    ]
    if second_iface:
        lines.append("interface=%s" % second_iface)
    lines += [
        "bind-interfaces",
        "except-interface=lo",
        "port=0",                      # no DNS server: DHCP only
        "no-resolv",
        "no-hosts",
        "dhcp-authoritative",
        "dhcp-range=set:ap1,%s,%s,255.255.255.0,%dm" % (first, last, cfg.dhcp_lease_minutes),
        router,
    ]
    if second_iface:
        f2, l2 = cfg.wifi2_pool()
        lines += ["dhcp-range=set:ap2,%s,%s,255.255.255.0,%dm" % (f2, l2, cfg.dhcp_lease_minutes),
                  "dhcp-option=tag:ap2,option:router" + ("," + cfg.wifi2_address if cfg.dhcp_router == "self" else "")]
    lines += [
        "dhcp-option=option:dns-server",
        "dhcp-leasefile=%s" % leases_file,
        "pid-file=%s" % os.path.join(RUN_DIR, "dnsmasq.pid"),
        "log-dhcp",
    ]
    return "\n".join(lines) + "\n"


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

def _run(cmd, check=False, timeout=15):
    try:
        r = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout)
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
        iw = shutil.which("iw") or "/usr/sbin/iw"           # not in the PATH of a user that is not root
        out = subprocess.run([iw, "phy", phy, "info"], capture_output=True, text=True, timeout=5).stdout
    except (OSError, subprocess.SubprocessError):
        return False
    return re.search(r"\b5[1-8]\d\d(\.\d)? MHz", out) is not None


def prepare_interface(iface, cfg, address=None):
    _run(["rfkill", "unblock", "wlan"])
    _run(["nmcli", "device", "set", iface, "managed", "no"])
    _run(["iw", "reg", "set", cfg.ap_country])
    _run(["ip", "link", "set", iface, "down"])
    _run(["ip", "addr", "flush", "dev", iface])
    _run(["ip", "link", "set", iface, "up"], check=True)
    return _run(["ip", "addr", "replace", "%s/24" % (address or cfg.server_address), "dev", iface], check=True)


def release_interface(iface):
    _run(["ip", "addr", "flush", "dev", iface])
    _run(["nmcli", "device", "set", iface, "managed", "yes"])


def client_device_state(iface):
    try:
        out = subprocess.run(["nmcli", "-g", "GENERAL.STATE,GENERAL.CONNECTION,IP4.ADDRESS", "device", "show", iface],
                             capture_output=True, text=True, timeout=5).stdout
    except (OSError, subprocess.SubprocessError):
        return 0, "", ""
    return parse_device_show(out)


def remove_client_profile():
    if os.path.exists(CLIENT_FILE):
        log.info("Second Wi-Fi: removing the connection %s (mode is no longer client).", CLIENT_NAME)
        if not _run(["nmcli", "connection", "delete", CLIENT_NAME]):
            try:
                os.remove(CLIENT_FILE)
            except OSError:
                pass
            _run(["nmcli", "connection", "reload"])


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
        self.hostapd2 = None
        self.dnsmasq = None
        self.iface = None
        self.iface2 = None
        self.eth = None             # the Ethernet port with the address of this device (external access point)
        self.unmanaged = set()      # interfaces taken away from NetworkManager for an access point
        self.interface_names = []   # Wi-Fi interfaces when the network was set up (plugging an adapter: again)
        self.adapters = []          # those interfaces and whether they have 5 GHz, for the settings page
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
                if self._broken():
                    break
                if self.status.get("ap", {}).get("state") == "running" or \
                        self.status.get("dhcp", {}).get("state") == "running" or \
                        self.status.get("wifi2", {}).get("mode") == "access_point":
                    self.status["clients"] = read_leases()
                self._refresh_client()
                self._publish()
                if time.monotonic() >= next_retry:
                    if self.status.get("retry"):
                        break
                    if [n for n, _ in wireless_interfaces()] != self.interface_names:
                        log.info("Wi-Fi adapters changed: setting up the network again.")
                        break
                    next_retry = time.monotonic() + RETRY_S
            self._teardown(release=False)
        self._teardown(release=True)

    def _broken(self):
        if self.status.get("ap", {}).get("state") == "running":
            if not (self.hostapd and self.hostapd.alive()) or not os.path.exists(os.path.join(SYS_NET, self.iface)):
                log.warning("Access point stopped: starting again.")
                return True
        w2 = self.status.get("wifi2", {})
        if w2.get("mode") == "access_point" and w2.get("state") == "running":
            if not (self.hostapd2 and self.hostapd2.alive()) or not os.path.exists(os.path.join(SYS_NET, self.iface2)):
                log.warning("Second access point stopped: starting again.")
                return True
        if self.dnsmasq is not None and not self.dnsmasq.alive():
            log.warning("DHCP server stopped: starting again.")
            return True
        if self.eth and self.status.get("dhcp", {}).get("state") == "running":
            try:
                if not has_address(self.eth, self.status["dhcp"].get("address", "")):
                    log.warning("The address of the Ethernet port %s was removed: setting it again.", self.eth)
                    return True
            except (OSError, subprocess.SubprocessError):
                pass
        return False

    def _apply(self):
        self.adapters = [{"name": n, "usb": usb, "five_ghz": supports_5ghz(n)} for n, usb in wireless_interfaces()]
        errors = []
        cfg = config_mod.load(self.path, "pi", errors) if os.path.exists(self.path) else None
        if cfg is None:
            return self._set_error("settings file %s not found" % self.path)
        if network_errors(errors):
            return self._set_error("the settings file has errors in the network settings (see the screen)")
        interfaces = wireless_interfaces()
        self.interface_names = [n for n, _ in interfaces]
        self.status = {"ap": {"state": "off"}, "dhcp": {"state": "off"}, "wifi2": {"state": "off", "mode": "off"},
                       "clients": []}
        ap_iface = None
        if cfg.builtin_ap_wifi:
            ap_iface, _, _ = choose_interface(cfg.ap_interface, interfaces)
        iface2, problem2 = (None, None)
        if cfg.wifi2_mode != "off":
            iface2, problem2 = choose_second_interface(cfg.wifi2_interface, interfaces, ap_iface)
        # interfaces that are no longer access points go back to NetworkManager
        wanted_ap = {ap_iface} | ({iface2} if cfg.wifi2_mode == "access_point" else set())
        for n in sorted(self.unmanaged - wanted_ap):
            release_interface(n)
            self.unmanaged.discard(n)
        if cfg.builtin_ap_wifi:
            self._start_ap(cfg, interfaces)
        self._start_wifi2(cfg, iface2, problem2)
        if cfg.builtin_dhcp_server and cfg.builtin_ap_wifi and self.status["ap"].get("state") == "running":
            self._start_dhcp(cfg, self.iface)
        elif cfg.builtin_dhcp_server and not cfg.builtin_ap_wifi:
            self._start_dhcp_ethernet(cfg)
        self._publish()

    def _start_ap(self, cfg, interfaces):
        name, usb, problem = choose_interface(cfg.ap_interface, interfaces)
        if problem:
            return self._ap_error(problem, retry=True)
        band, channel, note = radio_plan(cfg, supports_5ghz(name))
        if not usb and cfg.ap_interface == "auto":
            note = ("No USB Wi-Fi adapter found: using the built-in Wi-Fi. " + note).strip()
        self.iface = name
        self.unmanaged.add(name)
        if not prepare_interface(name, cfg):
            return self._ap_error("cannot set address %s on %s" % (cfg.server_address, name), retry=True)
        if cfg.ap_channel_auto:
            channel, auto_note = auto_channel(name, band, channel)
            note = (note + " " + auto_note).strip()
        self.hostapd, tail = self._hostapd(HOSTAPD_CONF, name, cfg, band, channel)
        if self.hostapd is None:
            return self._ap_error("the Wi-Fi adapter %s refused the access point settings (hostapd: %s)"
                                  % (name, " ".join(tail[-2:]) or "no answer"), retry=True)
        # some drivers drop the address when the interface changes mode
        _run(["ip", "addr", "replace", "%s/24" % cfg.server_address, "dev", name])
        self.status["ap"] = {"state": "running", "interface": name, "ssid": cfg.ap_ssid, "band": band,
                             "channel": channel, "auto": cfg.ap_channel_auto, "address": cfg.server_address,
                             "note": note}
        log.info("Wi-Fi network %s on %s (%s GHz, channel %d), address %s", cfg.ap_ssid, name, band, channel,
                 cfg.server_address)

    def _hostapd(self, conf, name, cfg, band, channel, ssid=None, password=None, label="hostapd"):
        """(running hostapd, last output lines): the wide channel first, then a plain one."""
        tail = []
        for wide in (True, False):
            _write(conf, hostapd_conf(name, cfg, band, channel, wide, ssid, password), 0o600)
            child = _Child(label, ["hostapd", conf], marker="AP-ENABLED")
            if child.seen.wait(15) and child.alive():
                return child, []
            tail = child.tail
            log.warning("%s did not start%s: %s", label, " with the wide channel" if wide else "", " | ".join(tail))
            child.stop()
        return None, tail

    def _start_wifi2(self, cfg, iface, problem):
        mode = cfg.wifi2_mode
        if mode != "client":
            remove_client_profile()
        if mode == "off":
            return
        w2 = {"mode": mode, "ssid": cfg.wifi2_ssid}
        self.status["wifi2"] = w2
        if problem:
            w2.update(state="error", error=problem)
            log.warning("Second Wi-Fi not running: %s", problem)
            return
        self.iface2 = iface
        w2["interface"] = iface
        if mode == "client":
            text = client_keyfile(iface, cfg.wifi2_ssid, cfg.wifi2_password, cfg.wifi2_address)
            try:
                with open(CLIENT_FILE, "r", encoding="utf-8") as f:
                    same = f.read() == text
            except OSError:
                same = False
            state, conn, _ = client_device_state(iface)
            if same and conn == CLIENT_NAME and state >= 30:
                log.info("Second Wi-Fi: already joined to %s on %s.", cfg.wifi2_ssid, iface)
            else:
                os.makedirs(NM_DIR, exist_ok=True)
                _write(CLIENT_FILE, text, 0o600)
                _run(["nmcli", "connection", "reload"])
                _run(["nmcli", "device", "set", iface, "managed", "yes"])
                log.info("Second Wi-Fi: joining %s on %s.", cfg.wifi2_ssid, iface)
                # in the background: joining can take a while and must not hold up the access point
                threading.Thread(target=_run, args=(["nmcli", "--wait", "40", "connection", "up", CLIENT_NAME,
                                                      "ifname", iface],), kwargs={"check": True, "timeout": 50},
                                 daemon=True).start()
            w2["state"] = "connecting"
            self._refresh_client()
            return
        # access_point (2.4 GHz)
        self.unmanaged.add(iface)
        if not prepare_interface(iface, cfg, cfg.wifi2_address):
            w2.update(state="error", error="cannot set address %s on %s" % (cfg.wifi2_address, iface))
            return
        channel = cfg.wifi2_channel
        if cfg.wifi2_channel_auto:
            ap = self.status.get("ap", {})
            avoid = [ap["channel"]] if ap.get("state") == "running" and ap.get("band") == "2.4" else []
            fallback = channel if channel not in avoid else (11 if avoid[0] <= 6 else 1)
            channel, auto_note = auto_channel(iface, "2.4", fallback, avoid)
            if auto_note:
                w2["note"] = auto_note
        self.hostapd2, tail = self._hostapd(HOSTAPD2_CONF, iface, cfg, "2.4", channel, cfg.wifi2_ssid,
                                            cfg.wifi2_password, label="hostapd (second Wi-Fi)")
        if self.hostapd2 is None:
            w2.update(state="error", error="the Wi-Fi adapter %s refused the access point settings (hostapd: %s)"
                      % (iface, " ".join(tail[-2:]) or "no answer"))
            return
        _run(["ip", "addr", "replace", "%s/24" % cfg.wifi2_address, "dev", iface])
        w2.update(state="running", band="2.4", channel=channel, auto=cfg.wifi2_channel_auto, address=cfg.wifi2_address)
        log.info("Second Wi-Fi network %s on %s (2.4 GHz, channel %d), address %s", cfg.wifi2_ssid, iface,
                 channel, cfg.wifi2_address)

    def _refresh_client(self):
        w2 = self.status.get("wifi2", {})
        if w2.get("mode") != "client" or w2.get("state") == "error" or not self.iface2:
            return
        state, conn, addr = client_device_state(self.iface2)
        if state >= 100 and conn == CLIENT_NAME:
            w2.update(state="connected", address=addr, other="")
        elif state >= 100 and conn:
            # NetworkManager fell back to another saved network (wrong name or password, or out of range)
            w2.update(state="other", address=addr, other=conn)
        else:
            w2.update(state="connecting", address="", other="")

    def _start_dhcp_ethernet(self, cfg):
        """External access point on the Ethernet port: the address of this device on the port, then the DHCP server,
        but never where another DHCP server (a router) already answers: two would give conflicting addresses."""
        eth = wired_interface()
        if eth is None:
            self.status["dhcp"] = {"state": "error", "error": "no Ethernet port found for the external access point"}
            return
        self.status["dhcp"] = {"state": "off", "interface": eth}
        try:
            other = other_dhcp_server(eth, cfg.server_address)
        except OSError as ex:
            self.status["dhcp"] = {"state": "error", "interface": eth,
                                   "error": "cannot check the Ethernet network for another DHCP server (%s)" % ex}
            self.status["retry"] = True
            return
        if other:
            log.warning("DHCP server not started: %s already gives addresses on %s.", other, eth)
            self.status["dhcp"] = {"state": "error", "interface": eth,
                                   "error": "a router (%s) already gives the addresses on the Ethernet port: connect "
                                            "only the access point, with its own DHCP server off" % other}
            self.status["retry"] = True
            return
        _run(["ip", "link", "set", eth, "up"])
        if not _run(["ip", "addr", "replace", "%s/24" % cfg.server_address, "dev", eth], check=True):
            self.status["dhcp"] = {"state": "error", "interface": eth,
                                   "error": "cannot set address %s on %s" % (cfg.server_address, eth)}
            self.status["retry"] = True
            return
        self.eth = eth
        self._start_dhcp(cfg, eth)
        self.status["dhcp"].update(interface=eth, address=cfg.server_address)
        log.info("DHCP server on the Ethernet port %s, address %s", eth, cfg.server_address)

    def _start_dhcp(self, cfg, iface):
        try:
            os.remove(LEASES_FILE)
        except OSError:
            pass
        w2 = self.status["wifi2"]
        second = self.iface2 if w2.get("mode") == "access_point" and w2.get("state") == "running" else None
        _write(DNSMASQ_CONF, dnsmasq_conf(iface, cfg, second_iface=second))
        self.dnsmasq = _Child("dnsmasq", ["dnsmasq", "--keep-in-foreground", "--conf-file=" + DNSMASQ_CONF,
                                          "--log-facility=-"])
        time.sleep(1.5)
        if self.dnsmasq.alive():
            self.status["dhcp"] = {"state": "running", "pool": list(cfg.dhcp_pool())}
            if second:
                self.status["dhcp"]["pool2"] = list(cfg.wifi2_pool())
        else:
            self.status["dhcp"] = {"state": "error", "error": "dnsmasq stopped: " + " ".join(self.dnsmasq.tail)}
            self.dnsmasq = None

    def _ap_error(self, text, retry=False):
        log.warning("Wi-Fi network not running: %s", text)
        self.status["ap"] = {"state": "error", "error": text}
        if retry:
            self.status["retry"] = True

    def _set_error(self, text, retry=False):
        log.warning("Wi-Fi network not running: %s", text)
        self.status = {"ap": {"state": "error", "error": text}, "dhcp": {"state": "off"}, "retry": retry}
        self._publish()

    def _publish(self):
        st = dict(self.status)
        st.pop("retry", None)
        st["adapters"] = self.adapters
        st["updated"] = int(time.time())
        try:
            _write(STATUS_FILE, json.dumps(st))
        except OSError as ex:
            log.warning("Cannot write %s: %s", STATUS_FILE, ex)

    def _teardown(self, release):
        for child in (self.dnsmasq, self.hostapd2, self.hostapd):
            if child is not None:
                child.stop()
        self.dnsmasq = self.hostapd = self.hostapd2 = None
        if self.eth:
            addr = self.status.get("dhcp", {}).get("address")
            if addr:
                _run(["ip", "addr", "del", "%s/24" % addr, "dev", self.eth])
            self.eth = None
        if release:
            for n in sorted(self.unmanaged):
                release_interface(n)
            self.unmanaged.clear()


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
