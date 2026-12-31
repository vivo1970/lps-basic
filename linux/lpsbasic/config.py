"""Settings of Live Photo Show Basic (lps-basic.ini) and their blocking check.

Same file format, names, values and messages as the Windows edition, plus [Services] ap_wifi = builtin and the
[AccessPoint] section on the Raspberry Pi. Every problem found is a blocking error: the program must not run until
the list is empty.
"""

import ipaddress
import os
import re

from .ini import IniFile
from .info import platform_label

TRANSITIONS = ["CUT", "FADE", "SLIDE_LEFT", "SLIDE_RIGHT", "SLIDE_UP", "SLIDE_DOWN", "RANDOM"]
SUPPORTED_EXTENSIONS = ["jpg", "jpeg"]
HEIC_EXTENSIONS = ["heic", "heif", "hif"]
CHANNELS_5GHZ = [36, 40, 44, 48]
DEFAULT_AP_ADDRESS = "192.168.50.1"
# The smallest screen for a photo show: 720 pixels on the short side (1280 x 720, or 720 x 1280 turned). The start
# screen is laid out for it and larger; a smaller screen still works, with a notice.
MIN_SCREEN_SIDE = 720
DEFAULT_WIFI2_ADDRESS = "192.168.51.1"
# [Web] password: the same on every Live Photo Show device until the user changes it; an empty value means it too
DEFAULT_WEB_PASSWORD = "livephotoshow"
WEB_PASSWORD_MIN, WEB_PASSWORD_MAX = 4, 64
WIFI2_SECTION = "Second Wi-Fi"


class Config:
    def __init__(self):
        # [Source]
        self.source_folder = ""             # a local folder, or ftp://host[:port]/path (see remote_*)
        self.remote_host = ""               # folder = ftp://...: photos are downloaded from that FTP server
        self.remote_port = 21
        self.remote_path = "/"
        self.remote_user = ""               # empty = anonymous
        self.remote_password = ""
        self.include_subfolders = True
        self.extensions = list(SUPPORTED_EXTENSIONS)
        self.poll_interval_seconds = 2.0
        self.show_existing_at_start = False
        self.latest_by = "either"           # created, modified, either
        # [Validation]
        self.stability_ms = 500
        self.max_megapixels = 100.0
        # [Display]
        self.fullscreen = True
        self.monitor = 0                    # 0 = primary, 1..n
        self.always_on_top = True
        self.hide_cursor = True
        self.background_color = (0, 0, 0)
        self.screen_rotation = 0            # 0, 90, 180, 270 clockwise
        self.match_screen_orientation = False
        self.match_rotation_clockwise = True
        self.scale_to_screen = True
        self.keep_awake = True
        self.start_image = ""
        self.show_status_text = True
        self.device_name = ""          # "" = the host name of this device (see effective_device_name)
        self.heic_orientation = "wic"       # read for compatibility with Windows files; not used
        self.window_width = 1280
        self.window_height = 720
        # [Transition]
        self.transition = "FADE"
        self.transition_ms = 800
        self.random_set = ["FADE", "SLIDE_LEFT", "SLIDE_RIGHT", "SLIDE_UP", "SLIDE_DOWN"]
        # [Services]
        self.builtin_ap_wifi = False
        self.builtin_ftp_server = False
        self.builtin_dhcp_server = False
        self.startup_timeout_seconds = 60
        # [AccessPoint] (Raspberry Pi, ap_wifi = builtin)
        self.ap_interface = "auto"
        self.ap_ssid = "LPS-Basic"
        self.ap_password = ""
        self.ap_band = "5"                  # "5" or "2.4"
        self.ap_channel = 36                # fixed channel, or the fallback of auto when the scan fails
        self.ap_channel_auto = True         # channel = auto: the least busy channel, from a scan at every start
        self.ap_country = "IT"
        # [Second Wi-Fi] (Raspberry Pi): the Wi-Fi adapter that [AccessPoint] does not use
        self.wifi2_mode = "off"             # off (left to the system), client, access_point
        self.wifi2_interface = "auto"
        self.wifi2_ssid = "LPS-WiFi-2"
        self.wifi2_password = ""
        self.wifi2_channel = 1              # access_point: 2.4 GHz channel (fallback of auto)
        self.wifi2_channel_auto = True
        self.wifi2_address = ""             # client: fixed address ("" = from DHCP); access_point: the Pi's address
        self.wifi2_fallback_address = DEFAULT_WIFI2_ADDRESS   # access_point with an empty address
        # [Network]
        self.server_address = ""
        # [FTP server]
        self.ftp_port = 21
        self.ftp_user = "camera"
        self.ftp_password = "camera"
        self.ftp_passive_first = 50000
        self.ftp_passive_last = 50100
        self.ftp_max_connections = 8
        # [DHCP server]
        self.dhcp_pool_start = ""
        self.dhcp_pool_end = ""
        self.dhcp_lease_minutes = 720
        self.dhcp_router = "none"           # self, none, or an IPv4 address
        # [Web] (Raspberry Pi: settings editor in the browser)
        self.web_editor = True
        self.web_port = 80
        self.low_space_warning_mb = 2048   # the settings page warns below this free space; 0 = never
        self.web_password = DEFAULT_WEB_PASSWORD   # empty in the file = DEFAULT_WEB_PASSWORD
        # [Logging]
        self.log_file = True
        self.log_level = 2                  # 0 error, 1 warn, 2 info

    # ---- derived values

    @property
    def remote_source(self):
        """True when the photos are downloaded from another FTP server (folder = ftp://...)."""
        return bool(self.remote_host)

    def web_login_password(self):
        """Password of the settings page: [Web] password; empty = DEFAULT_WEB_PASSWORD."""
        return self.web_password or DEFAULT_WEB_PASSWORD

    def web_default_password(self):
        """True while the settings page still has the password that every Live Photo Show device starts with."""
        return self.web_login_password() == DEFAULT_WEB_PASSWORD

    def wifi2_pool(self):
        """(first, last) addresses given to cameras on the second Wi-Fi network: .100 - .199."""
        net = self.wifi2_address.rsplit(".", 1)[0]
        return net + ".100", net + ".199"

    def dhcp_pool(self):
        """(first, last) addresses given to the camera; default .100 - .199 of server_address's /24 network."""
        net = self.server_address.rsplit(".", 1)[0]
        return (self.dhcp_pool_start or net + ".100", self.dhcp_pool_end or net + ".199")


def load(path, platform, errors):
    """Reads and checks the file. Every entry added to errors is blocking ("Line n: ...")."""
    try:
        with open(path, "r", encoding="utf-8-sig") as f:
            text = f.read()
    except (OSError, UnicodeDecodeError) as ex:
        errors.append("The file cannot be read: %s" % ex)
        return Config()
    return parse(text, platform, errors)


def parse(text, platform, errors):
    """Parses the text; every problem found is appended to errors, in file order ("Line n: [Section] key ...")."""
    c, problems = check(text, platform)
    errors.extend(p["text"] for p in problems)
    return c


def check(text, platform):
    """(cfg, problems): every problem found, in file order, as a dict with section, key (None when the problem is not
    about one setting), line (0 = none), level ("error": all problems block for now), code (see _Checker.add),
    message (the text after "[Section] key") and text (the whole line, as shown on the screen)."""
    ini = IniFile.parse(text)
    c = Config()
    p = []
    ck = _Checker(ini, p)
    where = platform_label(platform)

    # ---- Source
    folder = (ini.get("Source", "location") or "").strip()
    if re.match(r"^[a-z][a-z0-9+.-]*://", folder, re.I):
        c.source_folder = folder
        _parse_remote(folder, c, ck)
    else:
        c.source_folder = _expand(folder)
    ru = ini.get("Source", "remote_user")
    if ru is not None:
        if " " in ru.strip():
            ck.add("Source", "remote_user", "must be one word without spaces.", code="spaces")
        else:
            c.remote_user = ru.strip()
    rp = ini.get("Source", "remote_password")
    if rp is not None:
        c.remote_password = rp
    c.include_subfolders = ck.bool("Source", "include_subfolders", c.include_subfolders)
    ext = ini.get("Source", "extensions")
    if ext is not None:
        found = []
        for part in re.split(r"[,; ]+", ext):
            e = part.strip().lstrip(".").lower()
            if not e or e in found:
                continue
            if e in HEIC_EXTENSIONS:
                if platform == "pi":
                    ck.add("Source", "extensions", "contains '%s': HEIC/HEIF photos are not supported on the Raspberry Pi "
                                                   "(set the camera to send JPEG; use jpg, jpeg)." % part.strip(), code="heic-not-here")
                else:
                    ck.add("Source", "extensions", "contains '%s': HEIC/HEIF photos are not supported yet on %s "
                                                   "(use jpg, jpeg)." % (part.strip(), where), code="heic-not-here")
            elif e not in SUPPORTED_EXTENSIONS:
                ck.add("Source", "extensions", "contains '%s' (allowed: %s)." % (part.strip(), ", ".join(SUPPORTED_EXTENSIONS)), code="choice")
            else:
                found.append(e)
        if found:
            c.extensions = found
        elif not ext.strip():
            ck.add("Source", "extensions", "is empty (example: jpg, jpeg).", code="empty")
    c.poll_interval_seconds = ck.number("Source", "poll_interval_seconds", c.poll_interval_seconds, 0.5, 60)
    c.show_existing_at_start = ck.bool("Source", "show_existing_at_start", c.show_existing_at_start)
    c.latest_by = ck.choice("Source", "latest_by", c.latest_by, ["created", "modified", "either"])

    # ---- Validation
    c.stability_ms = ck.int("Validation", "stability_ms", c.stability_ms, 0, 10000)
    c.max_megapixels = ck.number("Validation", "max_megapixels", c.max_megapixels, 1, 1000)

    # ---- Display
    c.fullscreen = ck.bool("Display", "fullscreen", c.fullscreen)
    mon = ini.get("Display", "monitor")
    if mon is not None and mon.strip().lower() not in ("primary", ""):
        try:
            m = int(mon.strip())
        except ValueError:
            m = 0
        if 1 <= m <= 16:
            c.monitor = m
        else:
            ck.add("Display", "monitor", "= '%s' must be 'primary' or a number 1-16." % mon, code="invalid")
    c.always_on_top = ck.bool("Display", "always_on_top", c.always_on_top)
    c.hide_cursor = ck.bool("Display", "hide_cursor", c.hide_cursor)
    bg = ini.get("Display", "background_color")
    if bg is not None:
        color = parse_color(bg)
        if color is None:
            ck.add("Display", "background_color", "= '%s' is not a colour (use #RRGGBB, e.g. #000000)." % bg, code="invalid")
        else:
            c.background_color = color
    c.screen_rotation = int(ck.choice("Display", "screen_rotation", str(c.screen_rotation), ["0", "90", "180", "270"]))
    c.match_screen_orientation = ck.bool("Display", "match_screen_orientation", c.match_screen_orientation)
    c.match_rotation_clockwise = ck.choice("Display", "match_rotation", "cw", ["cw", "ccw"]) == "cw"
    c.scale_to_screen = ck.bool("Display", "scale_to_screen", c.scale_to_screen)
    c.keep_awake = ck.bool("Display", "keep_awake", c.keep_awake)
    c.start_image = _expand(ini.get("Display", "start_image") or "")
    c.show_status_text = ck.bool("Display", "show_status_text", c.show_status_text)
    dn = ini.get("Display", "device_name")
    if dn is not None:
        c.device_name = dn.strip()
        if len(c.device_name) > MAX_DEVICE_NAME or any(ord(ch) < 32 or ord(ch) == 127 for ch in c.device_name):
            ck.add("Display", "device_name", "must be at most %d characters (letters, digits, spaces and symbols)."
                   % MAX_DEVICE_NAME, code="long")
    c.heic_orientation = ck.choice("Display", "heic_orientation", c.heic_orientation, ["wic", "exif", "none"])
    c.window_width = ck.int("Display", "window_width", c.window_width, MIN_SCREEN_SIDE, 7680)
    c.window_height = ck.int("Display", "window_height", c.window_height, MIN_SCREEN_SIDE, 4320)

    # ---- Transition
    tr = ini.get("Transition", "type")
    if tr is not None:
        t = transition_name(tr)
        if t:
            c.transition = t
        else:
            ck.add("Transition", "type", "= '%s' is not valid (%s)." % (tr, ", ".join(TRANSITIONS)), code="choice")
    c.transition_ms = ck.int("Transition", "duration_ms", c.transition_ms, 0, 10000)
    rs = ini.get("Transition", "random_set")
    if rs is not None:
        chosen = []
        for part in [x for x in re.split(r"[,; ]+", rs) if x]:
            t = transition_name(part)
            if t and t != "RANDOM":
                if t not in chosen:
                    chosen.append(t)
            else:
                ck.add("Transition", "random_set", "contains '%s' (allowed: %s)." % (part, ", ".join(TRANSITIONS[:-1])), code="choice")
        if chosen:
            c.random_set = chosen
        elif not rs.strip():
            ck.add("Transition", "random_set", "is empty.", code="empty")

    # ---- Services
    c.builtin_ap_wifi = ck.service("ap_wifi")
    c.builtin_ftp_server = ck.service("ftp_server")
    c.builtin_dhcp_server = ck.service("dhcp_server")
    if platform != "pi":
        if c.builtin_ap_wifi:
            ck.add("Services", "ap_wifi", "= builtin is only available on the Raspberry Pi: use an external Wi-Fi access "
                                          "point (remove the line or write external).", code="pi-only")
            c.builtin_ap_wifi = False
        if c.builtin_dhcp_server:
            ck.add("Services", "dhcp_server", "= builtin is only available on the Raspberry Pi in this version: let the "
                                              "router give the addresses (write external).", code="pi-only")
            c.builtin_dhcp_server = False
    elif c.builtin_ap_wifi and not c.builtin_dhcp_server:
        # ap_wifi = external with dhcp_server = builtin is fine: an external access point on the Ethernet port, the
        # Pi gives the addresses there (only where no router already gives them, see netsetup)
        ck.add("Services", "dhcp_server", "= external does not work with ap_wifi = builtin: on the Pi's own Wi-Fi "
                                          "network nobody else gives the addresses (write builtin).",
               ini.line("Services", "ap_wifi"), code="ap-dhcp-together")
    c.startup_timeout_seconds = ck.int("Services", "startup_timeout_seconds", c.startup_timeout_seconds, 0, 3600)
    # NTP was removed from Live Photo Show Basic: settings left in older configuration files are ignored silently.
    ini.get("Services", "ntp_server")
    ini.get("NTP", "port")

    # ---- AccessPoint
    iface = ini.get("AccessPoint", "interface")
    if iface is not None:
        v = iface.strip()
        if v.lower() in ("auto", ""):
            c.ap_interface = "auto"
        elif re.fullmatch(r"[A-Za-z0-9_.-]{1,15}", v):
            c.ap_interface = v
        else:
            ck.add("AccessPoint", "interface", "= '%s' must be auto or a network interface name like wlan1." % iface, code="invalid")
    ssid = ini.get("AccessPoint", "ssid")
    if ssid is not None:
        if 1 <= len(ssid.encode("utf-8")) <= 32:
            c.ap_ssid = ssid
        else:
            ck.add("AccessPoint", "ssid", "must be 1 to 32 characters.", code="length")
    pw = ini.get("AccessPoint", "password")
    if pw is not None:
        c.ap_password = pw
        if pw and not (8 <= len(pw) <= 63 and all(32 <= ord(ch) <= 126 for ch in pw)):
            ck.add("AccessPoint", "password", "must be 8 to 63 characters (letters, digits and symbols, no accented letters).",
                   code="length")
    c.ap_band = ck.choice("AccessPoint", "band", c.ap_band, ["5", "2.4"])
    ch = ini.get("AccessPoint", "channel")
    c.ap_channel = 36 if c.ap_band == "5" else 6
    if ch is not None and ch.strip() and ch.strip().lower() != "auto":
        c.ap_channel_auto = False
        try:
            n = int(ch.strip())
        except ValueError:
            n = -1
        valid = CHANNELS_5GHZ if c.ap_band == "5" else list(range(1, 14))
        if n in valid:
            c.ap_channel = n
        elif c.ap_band == "5":
            ck.add("AccessPoint", "channel", "= '%s' is not valid for band = 5 (auto, 36, 40, 44 or 48)." % ch, code="channel-band")
        else:
            ck.add("AccessPoint", "channel", "= '%s' is not valid for band = 2.4 (auto, or 1 to 13)." % ch, code="channel-band")
    country = ini.get("AccessPoint", "country")
    if country is not None:
        v = country.strip().upper()
        if re.fullmatch(r"[A-Z]{2}", v):
            c.ap_country = v
        else:
            ck.add("AccessPoint", "country", "= '%s' must be a two-letter country code like IT, DE, GB, US." % country, code="invalid")
    if c.builtin_ap_wifi and not c.ap_password:
        ck.add("AccessPoint", "password", "is required with ap_wifi = builtin: choose the Wi-Fi password (8 to 63 "
                                          "characters).", ini.line("Services", "ap_wifi"), code="ap-needs-password")

    # ---- Network
    c.server_address = ck.address("Network", "server_address", "")
    if not c.server_address and (c.builtin_ap_wifi or c.builtin_dhcp_server):
        c.server_address = DEFAULT_AP_ADDRESS

    _parse_wifi2(ini, ck, c, platform)

    # ---- FTP
    c.ftp_port = ck.int("FTP server", "port", c.ftp_port, 1, 65535)
    fu = ini.get("FTP server", "user")
    if fu is not None:
        if fu.strip() and " " not in fu.strip():
            c.ftp_user = fu.strip()
        else:
            ck.add("FTP server", "user", "must be one word without spaces.", code="spaces")
    fp = ini.get("FTP server", "password")
    if fp is not None:
        c.ftp_password = fp
    pr = ini.get("FTP server", "passive_ports")
    if pr is not None:
        parts = pr.split("-")
        ok = False
        if len(parts) == 2:
            try:
                a, b = int(parts[0].strip()), int(parts[1].strip())
                ok = 1024 <= a <= b <= 65535
            except ValueError:
                pass
        if ok:
            c.ftp_passive_first, c.ftp_passive_last = a, b
        else:
            ck.add("FTP server", "passive_ports", "= '%s' must look like 50000-50100 (ports 1024-65535, first <= last)." % pr, code="invalid")
    c.ftp_max_connections = ck.int("FTP server", "max_connections", c.ftp_max_connections, 1, 50)

    # ---- DHCP
    c.dhcp_pool_start = ck.address("DHCP server", "pool_start", "")
    c.dhcp_pool_end = ck.address("DHCP server", "pool_end", "")
    c.dhcp_lease_minutes = ck.int("DHCP server", "lease_minutes", c.dhcp_lease_minutes, 5, 10080)
    router = ini.get("DHCP server", "router")
    if router is not None:
        r = router.strip().lower()
        if not r:
            ck.add("DHCP server", "router", "is empty: write none, self, or the address of the gateway.", code="empty")
        else:
            c.dhcp_router = r if r in ("self", "none") else ck.address("DHCP server", "router", "none")

    # ---- Web
    c.web_editor = ck.bool("Web", "editor", c.web_editor)
    c.web_port = ck.int("Web", "port", c.web_port, 1, 65535)
    c.low_space_warning_mb = ck.int("Web", "low_space_warning_mb", c.low_space_warning_mb, 0, 10000000)
    # [Battery]: used by Android and Windows (notebooks); known here so that their files read without errors
    ck.int("Battery", "page_warning", 30, 0, 100)
    ck.int("Battery", "screen_warning", 15, 0, 100)
    wp = ini.get("Web", "password")
    if wp is not None:
        c.web_password = wp
        problem = web_password_problem(wp)
        if problem:
            ck.add("Web", "password", problem, code="length")

    # ---- Logging
    c.log_file = ck.bool("Logging", "log_file", c.log_file)
    c.log_level = ["error", "warn", "info"].index(ck.choice("Logging", "log_level", "info", ["error", "warn", "info"]))

    # ---- combinations that cannot work
    if not c.builtin_ftp_server and not c.source_folder:
        ck.add("Source", "location", "is required with ftp_server = external (the folder where the other FTP server "
                                   "stores the photos).", ini.line("Services", "ftp_server"), code="location-needed")
    if c.builtin_ftp_server and c.remote_source:
        ck.add("Source", "location", "= %s needs ftp_server = external: the photos are downloaded from that FTP server, "
                                   "the camera does not upload to this device." % c.source_folder, code="remote-needs-external")
    elif c.builtin_ftp_server and c.source_folder and not (c.source_folder.startswith("/") or os.path.isabs(c.source_folder)):
        ck.add("Source", "location", "= '%s': write the full path of the folder, for example /home/pi/Pictures/photos, "
                                   "or leave the setting empty." % c.source_folder, code="invalid")
    elif c.builtin_ftp_server and c.source_folder and not os.path.isdir(c.source_folder):
        ck.add("Source", "location", "= '%s': this folder does not exist on this device; create it first, or leave the "
                                   "setting empty." % c.source_folder, code="not-found")
    if c.builtin_dhcp_server and not c.server_address:
        ck.add("Services", "dhcp_server", "= builtin needs [Network] server_address.", code="dhcp-needs-address")
    if c.builtin_ftp_server and c.ftp_passive_first <= c.ftp_port <= c.ftp_passive_last:
        ck.add("FTP server", "port", "= %d is inside passive_ports %d-%d." % (c.ftp_port, c.ftp_passive_first, c.ftp_passive_last), code="ftp-port-passive")
    if c.dhcp_pool_start and c.dhcp_pool_end and _ip(c.dhcp_pool_start) > _ip(c.dhcp_pool_end):
        ck.add("DHCP server", "pool_start", "= %s is after pool_end = %s." % (c.dhcp_pool_start, c.dhcp_pool_end), code="pool-order")
    for k, v in (("pool_start", c.dhcp_pool_start), ("pool_end", c.dhcp_pool_end)):
        if v and v == c.server_address:
            ck.add("DHCP server", k, "= %s is the address of this device (server_address); choose other addresses." % v, code="pool-is-server")
        elif v and c.builtin_dhcp_server and c.server_address and \
                v.rsplit(".", 1)[0] != c.server_address.rsplit(".", 1)[0]:
            ck.add("DHCP server", k, "= %s is not in the network of server_address %s (same first three numbers)."
                   % (v, c.server_address), code="pool-network")
    if c.builtin_dhcp_server and c.server_address:
        last = int(c.server_address.rsplit(".", 1)[1])
        if last in (0, 255):
            ck.add("Network", "server_address", "= %s cannot be used (the last number must be 1 to 254)." % c.server_address, code="server-address-host")
    # without any password the settings page simply stays off (shown on the start screen): not an error
    if platform == "pi" and c.web_editor:
        if c.builtin_ftp_server and (c.web_port == c.ftp_port or c.ftp_passive_first <= c.web_port <= c.ftp_passive_last):
            ck.add("Web", "port", "= %d is already used by the FTP server ([FTP server] port / passive_ports)." % c.web_port, code="web-port-ftp")
    if c.start_image and not os.path.isfile(c.start_image):
        ck.add("Display", "start_image", "= '%s': file not found." % c.start_image, code="not-found")

    for line, text, section, key, code in ini.problem_details():
        prefix = "[%s] %s " % (section, key)
        p.append((line, text, section, key, code, text[len(prefix):] if text.startswith(prefix) else text))
    p.sort(key=lambda e: e[0])
    problems = [{"section": section, "key": key, "line": line, "level": "error", "code": code, "message": message,
                 "text": ("Line %d: " % line if line > 0 else "") + text}
                for line, text, section, key, code, message in p]
    return c, problems


def _wifi_password_ok(pw):
    return 8 <= len(pw) <= 63 and all(32 <= ord(ch) <= 126 for ch in pw)


def _parse_wifi2(ini, ck, c, platform):
    """[Second Wi-Fi]: off, client (joins an existing Wi-Fi network) or access_point (a second network for
    cameras, 2.4 GHz) on the Wi-Fi adapter that [AccessPoint] does not use."""
    S = WIFI2_SECTION
    c.wifi2_mode = ck.choice(S, "mode", c.wifi2_mode, ["off", "client", "access_point"])
    iface = ini.get(S, "interface")
    if iface is not None:
        v = iface.strip()
        if v.lower() in ("auto", ""):
            c.wifi2_interface = "auto"
        elif re.fullmatch(r"[A-Za-z0-9_.-]{1,15}", v):
            c.wifi2_interface = v
        else:
            ck.add(S, "interface", "= '%s' must be auto or a network interface name like wlan0." % iface, code="invalid")
    ssid = ini.get(S, "ssid")
    if ssid is not None:
        c.wifi2_ssid = ssid
    pw = ini.get(S, "password")
    if pw is not None:
        c.wifi2_password = pw
    ch = ini.get(S, "channel")
    address = ck.address(S, "address", "")
    fallback = ck.address(S, "fallback_address", DEFAULT_WIFI2_ADDRESS) or DEFAULT_WIFI2_ADDRESS
    c.wifi2_fallback_address = fallback
    mode_line = ini.line(S, "mode")
    if c.wifi2_mode == "off":
        return
    if platform != "pi":
        ck.add(S, "mode", "= %s is only available on the Raspberry Pi (write off)." % c.wifi2_mode, code="pi-only")
        c.wifi2_mode = "off"
        return
    if not 1 <= len(c.wifi2_ssid.encode("utf-8")) <= 32:
        ck.add(S, "ssid", "is required with mode = %s: the name of the Wi-Fi network%s (1 to 32 characters)."
               % (c.wifi2_mode, " to join" if c.wifi2_mode == "client" else ""), mode_line, code="wifi2-needs-ssid")
    if c.wifi2_mode == "client":
        if c.wifi2_password and not (_wifi_password_ok(c.wifi2_password) or
                                     re.fullmatch(r"[0-9A-Fa-f]{64}", c.wifi2_password)):
            ck.add(S, "password", "must be 8 to 63 characters (letters, digits and symbols, no accented letters), "
                                  "or empty for an open network.", code="length")
        if c.builtin_ap_wifi and c.wifi2_ssid == c.ap_ssid:
            ck.add(S, "ssid", "= %s is the network of [AccessPoint] itself: write the name of the other network to "
                              "join (for example your home Wi-Fi)." % c.wifi2_ssid, code="wifi2-same-ssid")
        # empty: the address comes from the DHCP server of that network; otherwise a fixed address there
        c.wifi2_address = address
        if address:
            last = int(address.rsplit(".", 1)[1])
            if last in (0, 255):
                ck.add(S, "address", "= %s cannot be used: the last number must be 1 to 254 (or leave address empty: "
                                     "the network's DHCP server gives the address)." % address, code="invalid")
            if c.server_address and address.rsplit(".", 1)[0] == c.server_address.rsplit(".", 1)[0]:
                ck.add(S, "address", "= %s is in the network of the cameras ([Network] server_address %s): write an "
                                     "address of the network you join, or leave it empty (DHCP)."
                       % (address, c.server_address), code="wifi2-address-network")
        return
    # access_point
    if not c.builtin_ap_wifi:
        ck.add(S, "mode", "= access_point needs ap_wifi = builtin in [Services] (it is a second network next to the "
                          "one of [AccessPoint]).", code="wifi2-needs-ap")
    if not _wifi_password_ok(c.wifi2_password):
        ck.add(S, "password", "is required with mode = access_point: 8 to 63 characters (letters, digits and "
                              "symbols, no accented letters).", mode_line, code="wifi2-needs-password")
    if c.wifi2_ssid and c.wifi2_ssid == c.ap_ssid:
        ck.add(S, "ssid", "= %s is already the name of [AccessPoint]: choose another name, so that you can tell "
                          "the two networks apart." % c.wifi2_ssid, code="wifi2-same-ssid")
    # fallback of auto: away from [AccessPoint] when that one is on 2.4 GHz too
    c.wifi2_channel = 11 if c.ap_band == "2.4" and c.ap_channel <= 6 else 1
    if ch is not None and ch.strip() and ch.strip().lower() != "auto":
        c.wifi2_channel_auto = False
        try:
            n = int(ch.strip())
        except ValueError:
            n = -1
        if 1 <= n <= 13:
            c.wifi2_channel = n
        else:
            ck.add(S, "channel", "= '%s' is not valid: auto, or 1 to 13 (the second network uses 2.4 GHz)." % ch, code="invalid")
    c.wifi2_address = address or fallback
    key = "address" if address else "fallback_address"
    last = int(c.wifi2_address.rsplit(".", 1)[1])
    if last in (0, 255) or 100 <= last <= 199:
        ck.add(S, key, "= %s cannot be used: the last number must be 1 to 99 or 200 to 254 (100 - 199 are "
                       "given to the cameras)." % c.wifi2_address, code="invalid")
    if c.server_address and c.wifi2_address.rsplit(".", 1)[0] == c.server_address.rsplit(".", 1)[0]:
        ck.add(S, key, "= %s is in the same network as [Network] server_address %s: use other first three "
                       "numbers, for example %s." % (c.wifi2_address, c.server_address, DEFAULT_WIFI2_ADDRESS), code="wifi2-address-network")


def transition_name(text):
    n = text.strip().upper().replace("-", "_").replace(" ", "_")
    return n if n in TRANSITIONS else None


_COLOR_NAMES = {"black": (0, 0, 0), "white": (255, 255, 255), "gray": (128, 128, 128), "grey": (128, 128, 128)}


def parse_color(text):
    """#RRGGBB, #RGB, #AARRGGBB (alpha ignored) or black/white/gray -> (r, g, b); None if not a colour."""
    v = text.strip().lower()
    if v in _COLOR_NAMES:
        return _COLOR_NAMES[v]
    if not re.fullmatch(r"#([0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})", v):
        return None
    h = v[1:]
    if len(h) == 3:
        h = "".join(ch * 2 for ch in h)
    if len(h) == 8:
        h = h[2:]
    return (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16))


def _parse_remote(url, c, ck):
    """folder = ftp://host[:port][/path]: another FTP server (for example a NAS) that receives the photos."""
    m = re.match(r"^([a-z][a-z0-9+.-]*)://([^/]*)(/.*)?$", url, re.I)
    scheme, hostport, path = m.group(1).lower(), m.group(2), m.group(3) or "/"
    if scheme != "ftp":
        ck.add("Source", "location", "= '%s': only ftp:// addresses are supported (plain FTP, as used by cameras and "
                                   "NAS FTP services), or a folder of this device." % url, code="invalid")
        return
    if "@" in hostport:
        ck.add("Source", "location", "= '%s': write the user and the password in remote_user and remote_password, "
                                   "not in the address (ftp://192.168.1.10/folder)." % url, code="invalid")
        return
    host, port = hostport, 21
    if ":" in hostport:
        host, _, ptext = hostport.rpartition(":")
        port = int(ptext) if ptext.isdigit() else 0
        if not 1 <= port <= 65535:
            ck.add("Source", "location", "= '%s': the port after ':' must be a number 1-65535." % url, code="invalid")
            return
    if not re.fullmatch(r"[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?", host):
        ck.add("Source", "location", "= '%s': write the FTP server's address, for example ftp://192.168.1.10/photos." % url, code="invalid")
        return
    if re.fullmatch(r"[\d.]+", host):
        try:
            host = str(ipaddress.IPv4Address(host))
        except ValueError:
            ck.add("Source", "location", "= '%s': '%s' is not a valid IPv4 address." % (url, host), code="invalid")
            return
    c.remote_host, c.remote_port = host, port
    c.remote_path = "/" + "/".join(s for s in path.split("/") if s)


def _expand(path):
    path = path.strip()
    return os.path.expanduser(os.path.expandvars(path)) if path else ""


def _ip(text):
    return int(ipaddress.IPv4Address(text))


MAX_DEVICE_NAME = 40


def effective_device_name(cfg):
    """[Display] device_name, or the host name of this device when it is empty."""
    if cfg.device_name:
        return cfg.device_name
    import socket
    return socket.gethostname() or "device"


def web_password_problem(pw):
    """Why a [Web] password cannot be used, or "": empty (= the default) or 4 to 64 characters of any kind (letters,
    accented letters, digits, symbols, spaces), but no control characters."""
    if not pw:
        return ""
    if not WEB_PASSWORD_MIN <= len(pw) <= WEB_PASSWORD_MAX:
        return "must be %d to %d characters." % (WEB_PASSWORD_MIN, WEB_PASSWORD_MAX)
    if any(ord(ch) < 32 or ord(ch) == 127 for ch in pw):
        return "must not contain control characters (letters, digits, symbols and spaces are all right)."
    return ""


class _Checker:
    """Typed readers that record a blocking problem with the setting's line number."""

    def __init__(self, ini, problems):
        self.ini = ini
        self.p = problems

    def add(self, section, key, text, fallback_line=0, code="invalid"):
        """A blocking problem of [section] key. code: a short stable word (bool, number, range, choice, ipv4, invalid,
        empty, spaces, length, long, pi-only, not-found ...) or the id of a rule of settings-schema.json."""
        line = self.ini.line(section, key) or fallback_line
        self.p.append((line, "[%s] %s %s" % (section, key, text), section, key, code, text))

    def bool(self, section, key, default):
        v = self.ini.get(section, key)
        if v is None:
            return default
        n = v.strip().lower()
        if n in ("true", "yes", "on", "1"):
            return True
        if n in ("false", "no", "off", "0"):
            return False
        self.add(section, key, "= '%s' must be true or false." % v, code="bool")
        return default

    def int(self, section, key, default, lo, hi):
        v = self.ini.get(section, key)
        if v is None:
            return default
        try:
            n = int(v.strip())
        except ValueError:
            self.add(section, key, "= '%s' is not a whole number." % v, code="number")
            return default
        if n < lo or n > hi:
            self.add(section, key, "= %d must be between %d and %d." % (n, lo, hi), code="range")
            return max(lo, min(hi, n))
        return n

    def number(self, section, key, default, lo, hi):
        v = self.ini.get(section, key)
        if v is None:
            return default
        try:
            n = float(v.strip().replace(",", "."))
        except ValueError:
            self.add(section, key, "= '%s' is not a number." % v, code="number")
            return default
        if n != n or n < lo or n > hi:
            self.add(section, key, "= %s must be between %s and %s." % (v.strip(), _num(lo), _num(hi)), code="range")
            return max(lo, min(hi, n)) if n == n else default
        return n

    def choice(self, section, key, default, names):
        v = self.ini.get(section, key)
        if v is None:
            return default
        n = v.strip().lower()
        if n in names:
            return n
        self.add(section, key, "= '%s' is not valid (%s)." % (v, ", ".join(names)), code="choice")
        return default

    def service(self, key):
        v = self.ini.get("Services", key)
        if v is None:
            return False
        n = v.strip().lower()
        if n in ("external", ""):
            return False
        if n == "builtin":
            return True
        self.add("Services", key, "= '%s' must be 'external' or 'builtin'." % n, code="choice")
        return False

    def address(self, section, key, default):
        v = self.ini.get(section, key)
        if v is None:
            return default
        v = v.strip()
        if not v:
            return ""
        if re.fullmatch(r"\d{1,3}(\.\d{1,3}){3}", v):
            try:
                return str(ipaddress.IPv4Address(v))
            except ValueError:
                pass
        self.add(section, key, "= '%s' is not an IPv4 address like 192.168.50.1." % v, code="ipv4")
        return default


def _num(x):
    return str(int(x)) if float(x).is_integer() else str(x)
