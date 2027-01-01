"""Finding the Live Photo Show programs on the local network (docs/SETTINGS-DESIGN.md, step 6).

The protocol is the same in every edition of Live Photo Show Basic and in Live Photo Show Send:

- request: the UDP datagram ``LPS-DISCOVER 1`` to port 48080, sent to the broadcast address of each network;
- reply: a UTF-8 JSON object sent back to the sender, for example
  ``{"lps_discovery":1,"product":"lps-basic","name":"Live Photo Show Basic","version":"0.3.4","platform":"pi",
  "device_name":"Stage left","port":8080}`` where ``port`` is the TCP port of the settings page on the network;
- a program answers only while its settings page answers on the network, only to private, link-local or loopback
  addresses, at most 10 replies a second. The reply holds nothing secret: the page still asks for its password.
"""

import json
import logging
import re
import socket
import subprocess
import threading
import time

log = logging.getLogger("lpsbasic.discovery")

PORT = 48080
REQUEST = b"LPS-DISCOVER 1"
MAX_REPLIES_PER_S = 10
WAIT_S = 1.5
FIELDS = ("product", "name", "version", "platform", "device_name")
MAX_TEXT = 80


def is_private(address):
    """10/8, 172.16/12, 192.168/16, 169.254/16 (link-local) and 127/8 (this device): IPv4 only."""
    parts = address.split(".")
    if len(parts) != 4 or not all(p.isdigit() and int(p) <= 255 for p in parts):
        return False
    a, b = int(parts[0]), int(parts[1])
    return a == 10 or a == 127 or (a == 172 and 16 <= b <= 31) or (a == 192 and b == 168) or (a == 169 and b == 254)


def reply_bytes(fields):
    """The reply datagram for these fields (product, name, version, platform, device_name, port)."""
    d = {"lps_discovery": 1}
    for k in FIELDS:
        d[k] = str(fields.get(k) or "")[:MAX_TEXT]
    d["port"] = int(fields["port"])
    return json.dumps(d, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def parse_reply(data, address):
    """A device from a reply datagram, or None when it is not a valid reply."""
    try:
        obj = json.loads(data.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        return None
    if not isinstance(obj, dict) or obj.get("lps_discovery") != 1:
        return None
    port = obj.get("port")
    if not isinstance(port, int) or isinstance(port, bool) or not 1 <= port <= 65535:
        return None
    d = {k: str(obj.get(k) or "")[:MAX_TEXT] for k in FIELDS}
    d.update({"address": address, "port": port, "url": "http://%s/" % address if port == 80 else "http://%s:%d/" % (address, port)})
    return d


class Responder:
    """Answers the discovery requests while the settings page is on the network. fields() gives the reply fields."""

    def __init__(self, fields, port=PORT):
        self.fields = fields
        self.port = port
        self.sock = None
        self.thread = None
        self.stopping = False
        self.sent = []          # times of the last replies (rate limit)

    def start(self):
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)   # Live Photo Show Send may run on the same device
        if hasattr(socket, "SO_REUSEPORT"):
            try:
                s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEPORT, 1)
            except OSError:
                pass
        s.bind(("", self.port))
        s.settimeout(1.0)
        self.sock = s
        self.port = s.getsockname()[1]
        self.thread = threading.Thread(target=self._loop, name="lps-discovery", daemon=True)
        self.thread.start()
        return self.port

    def stop(self):
        self.stopping = True
        if self.thread:
            self.thread.join(3)
        if self.sock:
            self.sock.close()
        self.sock = self.thread = None

    def _loop(self):
        while not self.stopping:
            try:
                data, addr = self.sock.recvfrom(512)
            except socket.timeout:
                continue
            except OSError:
                if self.stopping:
                    return
                time.sleep(0.5)
                continue
            try:
                reply = self.answer(data, addr[0])
                if reply:
                    self.sock.sendto(reply, addr)
            except (OSError, ValueError, KeyError) as ex:
                log.debug("Discovery reply to %s: %s", addr, ex)

    def answer(self, data, address, now=None):
        """The reply to a datagram from this address, or None (not a request, not private, too many)."""
        if data.strip() != REQUEST or not is_private(address):
            return None
        now = time.monotonic() if now is None else now
        self.sent = [t for t in self.sent if now - t < 1.0]
        if len(self.sent) >= MAX_REPLIES_PER_S:
            return None
        fields = self.fields()
        if not fields:
            return None
        self.sent.append(now)
        return reply_bytes(fields)


def _ip_addr_lines():
    try:
        return subprocess.run(["ip", "-o", "-4", "addr", "show"], capture_output=True, text=True, timeout=3).stdout
    except (OSError, subprocess.SubprocessError):
        return ""


def broadcast_addresses(ip_output=None):
    """The broadcast address of each IPv4 network of this device (from "ip -o -4 addr"), and 255.255.255.255."""
    out = _ip_addr_lines() if ip_output is None else ip_output
    result = []
    for b in re.findall(r"\bbrd (\d+\.\d+\.\d+\.\d+)", out) + ["255.255.255.255"]:
        if b not in result:
            result.append(b)
    return result


def local_addresses(ip_output=None):
    out = _ip_addr_lines() if ip_output is None else ip_output
    result = set(re.findall(r"\binet (\d+\.\d+\.\d+\.\d+)/", out)) | {"127.0.0.1"}
    try:
        result |= set(socket.gethostbyname_ex(socket.gethostname())[2])
    except OSError:
        pass
    return result


def is_local(address):
    """True when [address] belongs to this device: only an own address can be bound (works without "ip", for
    example in a service without netlink)."""
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        s.bind((address, 0))
        return True
    except OSError:
        return False
    finally:
        s.close()


def primary_address():
    """The address this device uses towards other networks (its main network), or None without such a route. A UDP
    socket that is only connected sends nothing."""
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        s.connect(("8.8.8.8", 53))
        return s.getsockname()[0]
    except OSError:
        return None
    finally:
        s.close()


def one_self(devices, primary=None):
    """This device answers once on each of its networks (Wi-Fi, Ethernet, virtual adapters, 127.0.0.1): only one of
    those stays in the list - the address of its main network, else one that is not 127.x or 169.254.x, else the
    first."""
    mine = [d for d in devices if d["self"]]
    if len(mine) < 2:
        return list(devices)
    keep = next((d for d in mine if d["address"] == primary), None) or \
        next((d for d in mine if not d["address"].startswith(("127.", "169.254."))), None) or mine[0]
    return [d for d in devices if not d["self"] or d is keep]


def discover(targets=None, wait=WAIT_S, own_port=None, port=PORT):
    """The programs that answer within [wait] seconds: a list of devices (address, port, url, product, name, version,
    platform, device_name, self), this device first, then by name."""
    if targets is None:
        targets = [(b, port) for b in broadcast_addresses()]
    mine = local_addresses() if own_port else set()
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    found = {}
    try:
        s.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        s.bind(("", 0))

        def send_all():
            for t in targets:
                try:
                    s.sendto(REQUEST, t)
                except OSError as ex:
                    log.debug("Discovery to %s: %s", t, ex)

        start = time.monotonic()
        end, resend_at, resent = start + wait, start + wait / 3, False   # a second request, in case one is lost
        send_all()
        while True:
            now = time.monotonic()
            if now >= end:
                break
            if not resent and now >= resend_at:
                send_all()
                resent = True
            s.settimeout(max(0.01, (end if resent else resend_at) - now))
            try:
                data, addr = s.recvfrom(2048)
            except socket.timeout:
                continue
            except OSError:
                break
            d = parse_reply(data, addr[0])
            if d and is_private(addr[0]):
                d["self"] = bool(own_port) and d["port"] == own_port and (addr[0] in mine or is_local(addr[0]))
                found.setdefault((addr[0], d["port"]), d)
    finally:
        s.close()
    devices = one_self(list(found.values()), primary_address() if own_port else None)
    return sorted(devices, key=lambda d: (not d["self"], d["device_name"].lower(), d["address"]))
