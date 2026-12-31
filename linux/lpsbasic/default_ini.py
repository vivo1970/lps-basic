"""The configuration file written when none exists (and by setup-pi.sh on the Raspberry Pi)."""

_TEMPLATE = """\
; Live Photo Show Basic - configuration file
;
; Lines starting with ; or # are comments.
; The file is checked at start: with any error (a misspelt name, a wrong value, settings that cannot work
; together) Live Photo Show Basic does not start and lists the errors with their line numbers on the screen.
; When the file is saved again it is checked again by itself: no restart needed.
; Booleans: true / false. Paths: full paths, e.g. {path_example}
{quit_note}
[Source]
; Where the photos come from. Three cases (ftp_server is set in [Services]):
;  1. ftp_server = builtin: the camera uploads to the FTP server of this device ([FTP server] section).
;     location = the folder where the received photos are stored.
;     Empty = the "LPS-Basic" folder inside your Pictures folder ({default_folder}).
;  2. ftp_server = external, and that other FTP server stores the photos on this device (another FTP program,
;     or a mounted network share): location = that folder, for example {folder_example}. REQUIRED.
;  3. ftp_server = external, and the FTP server is another device, for example a NAS that receives the
;     camera's uploads: location = ftp:// + its address + its folder, for example
;         location = ftp://192.168.1.10/photos      (other port: ftp://192.168.1.10:2121/photos)
;     with its user and password in remote_user and remote_password below. The newest photo is downloaded every
;     poll_interval_seconds (the last ones are kept in a cache folder of this device; nothing is changed on the
;     server).
; (Files of version 0.3.0 and earlier call this setting "folder": it is renamed by itself.)
location =
; Case 3 only: user and password of the FTP server written in location (empty user = anonymous login).
remote_user =
remote_password =
; true = also the photos in sub-folders (up to 8 levels down; folders whose name starts with "." are skipped),
;        for cameras that create folders, for example one per day or DCIM/100XXXXX;
; false = only the photos directly in the location above.
include_subfolders = true
; File types to show (comma separated, not case sensitive). JPEG only in this version{heic_note}.
extensions = jpg, jpeg
; How often the folder is checked, in seconds (0.5 - 60).
poll_interval_seconds = 2
; false = photos already in the folder when the program starts are ignored;
;         only photos that arrive (or change) afterwards are shown.
; true  = the newest photo already in the folder is shown at start.
show_existing_at_start = false
; How the newest file is chosen: created, modified, or either (the later of the two).
latest_by = either

[Validation]
; A file must stay unchanged for this long (milliseconds, 0 - 10000) before it is read.
; Files still being written by the FTP server, or cut short, are never shown.
stability_ms = 500
; Photos larger than this are refused (megapixels, 1 - 1000).
max_megapixels = 100

[Display]
; Name of this device, to tell several devices apart: shown on the start screen, in the window title
; (fullscreen = false) and on the settings page in the browser. At most 40 characters. Empty = the host name of
; this device.
device_name =
; true = full screen; false = normal window (useful for tests on a desktop).
fullscreen = true
; primary, or the number of the screen (1 = first, 2 = second, ...).
monitor = primary
; true = no mouse pointer on the screen (in full screen; on the Raspberry Pi always).
hide_cursor = true
; Color of the unused screen areas around the photo (#RRGGBB).
background_color = #000000
; Extra clockwise rotation of the whole picture: 0, 90, 180 or 270.
; Use it when the screen or projector is physically turned.
screen_rotation = 0
; Photos are always shown upright according to their EXIF orientation, fitted to the screen with
; the original aspect ratio.
; true = additionally turn photos by 90 degrees when their orientation (portrait/landscape) differs
;        from the screen's, so that they fill more of the screen.
match_screen_orientation = false
; Direction used when match_screen_orientation turns a photo: cw (clockwise) or ccw (counter-clockwise).
match_rotation = cw
; true = large JPEG photos are decoded directly at screen size (much faster, no visible difference).
; false = full resolution decoding, then reduced (slower).
scale_to_screen = true
; Keep the screen on while Live Photo Show Basic runs.
keep_awake = true
; Optional picture shown until the first photo arrives (jpg, png). Empty = text screen.
start_image =
; Show the status text (waiting / addresses / problems) on the start screen.
show_status_text = true
; Size of the window when fullscreen = false (at least 720 x 720: the smallest screen for a photo show is
; 1280 x 720, or 720 x 1280 turned).
window_width = 1280
window_height = 720

[Transition]
; CUT, FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN or RANDOM.
; SLIDE_LEFT: the new photo comes in from the right and the old one leaves to the left (and so on).
type = FADE
; Duration in milliseconds (0 - 10000). Not used by CUT.
duration_ms = 800
; Effects that RANDOM chooses from (comma separated).
random_set = FADE, SLIDE_LEFT, SLIDE_RIGHT, SLIDE_UP, SLIDE_DOWN

[Services]
; Who provides the network services for the camera:
;   builtin  = Live Photo Show Basic runs the service itself on this device
;   external = another device provides it (for example a router)
{services_intro}
ap_wifi = {ap}
dhcp_server = {dhcp}
; ftp_server = external: the photos come from another FTP server; see [Source] location.
ftp_server = builtin
; If a needed service or the photo folder is still not working after this many seconds, before the first photo,
; the start screen lists the problems. 0 = never; at most 3600.
startup_timeout_seconds = 60

[AccessPoint]
; Used when ap_wifi = builtin (Raspberry Pi only): the Wi-Fi network the camera joins.
; auto = the USB Wi-Fi adapter if one is plugged in, otherwise the Pi's built-in Wi-Fi; or a name like wlan1.
interface = auto
; Name of the Wi-Fi network (1 - 32 characters).
ssid = LPS-Basic
; Wi-Fi password (WPA2), 8 - 63 characters. REQUIRED with ap_wifi = builtin.
password = {ap_password}
; 5 (5 GHz, needs a Wi-Fi adapter and a camera that support it) or 2.4.
; An adapter without 5 GHz (for example the built-in Wi-Fi of older models) uses 2.4 GHz automatically.
band = 5
; auto = at every start the Pi listens to the Wi-Fi networks around it and takes the least busy channel
;        (5 GHz: 36, 40, 44 or 48; 2.4 GHz: 1, 6 or 11), shown on the start screen. Empty = auto.
; Or a fixed channel: 5 GHz: 36, 40, 44 or 48. 2.4 GHz: 1 - 13.
channel = auto
; Two-letter country code (IT, DE, FR, GB, US, ...): sets the Wi-Fi rules of your country.
country = {country}
{second_wifi}
[Network]
; IPv4 address of this device on the camera's network. The camera's FTP server address is this.
; Empty with ap_wifi = builtin or dhcp_server = builtin: 192.168.50.1.
; Empty otherwise: the FTP server answers on every network; the start screen shows the addresses to use.
server_address =

[FTP server]
; Used when ftp_server = builtin. Enter the same values in the camera's FTP profile.
; Plain FTP (no SSL/TLS), passive mode recommended.
port = 21
user = camera
password = camera
; TCP ports used for passive-mode data connections.
passive_ports = 50000-50100
; How many FTP clients may be connected at the same time (1 - 50). A camera uses one connection, sometimes two;
; more are refused ("421 Too many connections") until one of them disconnects.
max_connections = 8

[DHCP server]
; Used when dhcp_server = builtin. Addresses given to the cameras: on the Pi's own Wi-Fi network, or with
; ap_wifi = external on the Ethernet port, where an access point is connected (its own DHCP server off).
; Empty = .100 to .199 of the server_address network.
pool_start =
pool_end =
; How long an address stays reserved for a device (minutes, 5 - 10080).
lease_minutes = 720
; Gateway announced to the devices: none (phones keep using their mobile data for the Internet), self (this
; device), or the address of another gateway on the network.
router = none

[Web]
; Settings page in the browser (Raspberry Pi only): change this file from a phone or computer, with the same
; check (a file with errors is never saved). Address: http://<server address> (http://192.168.50.1 on the Pi's Wi-Fi).
; true  = the page is on (protected by the password below);
; false = no page: the settings can be changed only in this file (on the SD card, or sudo nano on the Pi).
editor = true
; TCP port of the page (80 = no number needed in the address). If another program already uses it, the next
; free port is used (81, 82, ...) and the start screen shows the address with that port.
port = 80
; Password asked by the browser (any user name): 4 to 64 characters of any kind. Every Live Photo Show device
; starts with livephotoshow (empty = livephotoshow too): change it, everyone can know it.
password = livephotoshow
; The settings page shows the free space where the photos are stored, and a warning when it is below this many
; megabytes (2048 = 2 GB, about 100 - 200 photos). 0 = no warning.
low_space_warning_mb = 2048

[Logging]
; Write lps-basic.log ({log_place}; kept small, two files of at most 1 MB).
log_file = true
; error, warn or info.
log_level = info
"""


_SECOND_WIFI = """
[Second Wi-Fi]
; The Pi's other Wi-Fi adapter: the one that [AccessPoint] does not use (with the USB adapter making the camera's
; network, this is the Pi's built-in Wi-Fi).
;   off          = left to Raspberry Pi OS (for example the Wi-Fi network chosen when the SD card was written)
;   client       = joins an existing Wi-Fi network (home, venue): to reach an FTP server or NAS on that network
;                  ([Source] location = ftp://...) and to open the settings page from it
;   access_point = a second Wi-Fi network for cameras, at 2.4 GHz (for cameras without 5 GHz), with its own name
;                  and password; the cameras get addresses from 100 to 199 of its network
mode = off
; auto = the Wi-Fi adapter that [AccessPoint] does not use; or a name like wlan0.
interface = auto
; client: name and password of the network to join (empty password = open network): write your network's
;         name over LPS-WiFi-2.
; access_point: name (different from [AccessPoint]; default LPS-WiFi-2) and password (8 - 63 characters) of the
;         second network.
ssid = LPS-WiFi-2
password =
; access_point only: 2.4 GHz channel. auto = the least busy of 1, 6 and 11, away from [AccessPoint]
; (empty = auto); or a fixed channel 1 - 13.
channel = auto
; client: empty = the Pi gets its address from the DHCP server of the network it joins (the router of the home
;         or venue Wi-Fi), the usual case; the start screen shows it. A fixed address instead (for example
;         192.168.1.50, in that network and not given out by its DHCP server): the Pi always has that address
;         there, but it does not use that network to reach the Internet.
; access_point: the Pi's address on the second network, the FTP server address for the cameras on it
;         (the last number 1 - 99 or 200 - 254: 100 - 199 are given to the cameras). Empty = fallback_address.
address =
; access_point only: the Pi's address on the second network when address is empty.
fallback_address = 192.168.51.1
"""


def default_ini(platform, ap_password="", country="IT"):
    pi = platform == "pi"
    windows = platform == "windows"
    if pi:
        intro = ("; Default on the Raspberry Pi: the Pi creates its own Wi-Fi network (ap_wifi), gives the camera its\n"
                 "; address (dhcp_server) and receives the photos (ftp_server). No router needed.\n"
                 "; Plugged into an existing network instead: write external for ap_wifi and dhcp_server.\n"
                 "; A more powerful access point on the Ethernet port (its DHCP server off): ap_wifi = external,\n"
                 "; dhcp_server = builtin.")
    else:
        intro = ("; Default: a Wi-Fi router that gives out the addresses, connected to this computer; Live Photo Show\n"
                 "; Basic provides the FTP server. ap_wifi and dhcp_server = builtin are available only on the Raspberry Pi.")
    return _TEMPLATE.format(
        path_example="C:\\FTP\\Photos" if windows else "/home/lps/Pictures/LPS-Basic",
        quit_note="; Press Esc to quit the program.\n" if not pi else
        "; Change this file on the SD card (boot partition) from any computer, or over SSH.\n",
        default_folder="Pictures\\LPS-Basic" if windows else "~/Pictures/LPS-Basic",
        folder_example="D:\\FTP\\photos or \\\\NAS\\photos" if windows else "/srv/ftp/photos",
        heic_note=" (HEIC/HEIF is not supported on the Raspberry Pi)" if pi else "",
        services_intro=intro,
        ap="builtin" if pi else "external",
        dhcp="builtin" if pi else "external",
        ap_password=ap_password,
        country=country,
        second_wifi=_SECOND_WIFI if pi else "",
        log_place="next to this file" if windows else "in ~/.local/state/lps-basic",
    )


def set_value(text, section, key, value):
    """Replaces 'key = ...' inside [section] (added after the section header when missing)."""
    lines = text.split("\n")
    start = None
    for i, line in enumerate(lines):
        s = line.strip()
        if s.startswith("[") and s.endswith("]"):
            if start is not None:
                lines.insert(i, "%s = %s" % (key, value))
                return "\n".join(lines)
            if s[1:-1].strip().lower() == section.lower():
                start = i
            continue
        if start is not None and "=" in s and not s.startswith((";", "#")) and \
                s.split("=", 1)[0].strip().lower() == key.lower():
            lines[i] = "%s = %s" % (key, value)
            return "\n".join(lines)
    if start is None:
        return text.rstrip("\n") + "\n\n[%s]\n%s = %s\n" % (section, key, value)
    lines.append("%s = %s" % (key, value))
    return "\n".join(lines)


def _quoted(value):
    """A value as it must be written so that it reads back the same (quotes keep outer spaces)."""
    if value != value.strip() or (len(value) >= 2 and value[0] == '"' and value[-1] == '"'):
        return '"%s"' % value
    return value


def upgrade(old_text, platform):
    """The file of this version (new settings, new comments, renamed sections) with every value of an older file.
    Settings that this version does not know stay at the end of their section, so that the check still shows them.
    Upgrading an up-to-date file gives the same file."""
    from .ini import IniFile
    old = IniFile.parse(old_text)
    entries = old.entries()
    values = {(s.lower(), k.lower()): v for s, k, v in entries}
    text = default_ini(platform, values.get(("accesspoint", "password"), ""),
                       values.get(("accesspoint", "country"), "") or "IT")
    template = IniFile.parse(text)
    for section, key, value in entries:
        if template.get(section, key) != value:
            text = set_value(text, section, key, _quoted(value))
    return text
