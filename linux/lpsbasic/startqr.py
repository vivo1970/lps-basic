"""QR codes of the start screen in three groups, drawn as coloured cards by the display:

- Wi-Fi: the standard Wi-Fi QR code (WIFI:T:WPA;S:name;P:password;;): a phone camera joins the Pi's Wi-Fi with it.
- LPS Send: the FTP server as ftp://user:password@address[:port]/ for the Live Photo Show Send app.
- Settings: the address of the settings page in the browser.

The same texts are built by windows/src/StartQr.cs and the Android edition (StartQr.kt).
"""

from urllib.parse import quote

from . import qr

WIFI, SEND, SETTINGS = "wifi", "send", "settings"
TITLES = {WIFI: "Wi-Fi", SEND: "LPS Send", SETTINGS: "Settings"}


def wifi_text(ssid, password):
    """Wi-Fi QR text as phone cameras read it; \\ ; , : and " are escaped with a backslash."""
    def esc(s):
        return "".join("\\" + c if c in '\\;,:"' else c for c in s)
    if password:
        return "WIFI:T:WPA;S:%s;P:%s;;" % (esc(ssid), esc(password))
    return "WIFI:T:nopass;S:%s;;" % esc(ssid)


def ftp_text(host, port, user, password):
    """ftp://user:password@host[:port]/ with user and password percent-encoded (any character is allowed)."""
    auth = quote(user, safe="")
    if password:
        auth += ":" + quote(password, safe="")
    return "ftp://%s@%s%s/" % (auth, host, "" if port == 21 else ":%d" % port)


def card(kind, entries):
    """(kind, title, [(rows, caption)]) for the entries [(text, caption)] that fit in a QR code; None if none fits."""
    out = []
    for text, caption in entries:
        try:
            out.append((qr.encode(text), caption))
        except ValueError:      # too long for a QR code of the start screen (version 10)
            pass
    return (kind, TITLES[kind], out) if out else None
