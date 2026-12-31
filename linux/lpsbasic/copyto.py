"""Copy settings to other devices (docs/SETTINGS-DESIGN.md, section 8).

The page in the browser cannot write into the page of another device (another address), so it asks its own device
(POST /api/copy) to do it: this module sends the settings to the settings page of each other device, the way the
form does it there (GET /api/info, GET /api/values, POST /api/save), with the page password of that device. Each
device checks the settings itself and saves them only without errors. Only to devices of the same kind (product and
platform) and only to private addresses. The same rules in Windows (SettingsCopy.cs) and Android (SettingsCopy.kt).
"""

import base64
import json
import re
import urllib.error
import urllib.request

from .config import DEFAULT_WEB_PASSWORD
from .discovery import is_private

TIMEOUT_S = 8
MAX_TARGETS = 50


def target_base(url):
    """http://<private IPv4>:<port> of a device of the Devices list, or ValueError."""
    m = re.match(r"^http://(\d{1,3}(?:\.\d{1,3}){3})(?::(\d{1,5}))?/?$", str(url).strip())
    if not m or not is_private(m.group(1)):
        raise ValueError("not a device on the local network: %s" % url)
    port = int(m.group(2) or 80)
    if not 1 <= port <= 65535:
        raise ValueError("bad port: %s" % url)
    return "http://%s:%d" % (m.group(1), port)


def _call(base, method, path, password, body=None):
    """(HTTP status, JSON answer or {}) of the settings page of another device; status 0 = cannot be reached."""
    headers = {"Authorization": "Basic " + base64.b64encode(("lps:" + password).encode("utf-8")).decode("ascii")}
    data = None
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        headers["Content-Type"] = "application/json"
        headers["X-LPS"] = "1"
    req = urllib.request.Request(base + path, data=data, method=method, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=TIMEOUT_S) as r:
            status, raw = r.status, r.read()
    except urllib.error.HTTPError as ex:
        with ex:
            status, raw = ex.code, ex.read()
    except (OSError, ValueError):
        return 0, {}
    try:
        answer = json.loads(raw.decode("utf-8"))
    except (ValueError, UnicodeDecodeError):
        answer = {}
    return status, answer if isinstance(answer, dict) else {}


def copy_to(url, values, password, product, platform, call=_call):
    """Sends values ({"Section.key": text}) to one device: {url, device_name, status, count, message}.
    status: copied, same, password (wrong page password), errors (the device refused them), other (another kind of
    device), unreachable, invalid (not a local address)."""
    result = {"url": url, "device_name": "", "status": "", "count": 0, "message": ""}
    try:
        base = target_base(url)
    except ValueError as ex:
        result.update(status="invalid", message=str(ex))
        return result
    password = password or DEFAULT_WEB_PASSWORD
    code, info = call(base, "GET", "/api/info", password)
    if code == 0:
        result.update(status="unreachable", message="cannot be reached")
        return result
    if code == 401:
        result.update(status="password", message="wrong page password")
        return result
    if code != 200:
        result.update(status="unreachable", message="answered %d" % code)
        return result
    result["device_name"] = str(info.get("device_name") or "")
    if info.get("product") != product or info.get("platform") != platform:
        result.update(status="other", message="another kind of device (%s, %s)" % (info.get("name") or info.get("product"),
                                                                                  info.get("platform")))
        return result
    for _ in range(2):                         # a second time when it was saved there meanwhile (409)
        code, now = call(base, "GET", "/api/values", password)
        if code != 200 or not isinstance(now.get("values"), dict):
            result.update(status="unreachable", message="cannot read its settings (%d)" % code)
            return result
        theirs = now["values"]
        changes = {k: v for k, v in values.items() if isinstance(v, str) and k in theirs and theirs[k] != v}
        if not changes:
            result.update(status="same", message="already the same")
            return result
        code, saved = call(base, "POST", "/api/save", password, {"revision": now.get("revision", ""), "changes": changes})
        if code == 409:
            continue
        if code == 200:
            result.update(status="copied", count=len(changes), message="%d setting%s copied" % (len(changes), "" if len(changes) == 1 else "s"))
        elif code == 422:
            errors = saved.get("errors") or []
            first = errors[0].get("text") or errors[0].get("message") if errors and isinstance(errors[0], dict) else ""
            result.update(status="errors", message="not saved: " + (first or "the settings have errors there"))
        elif code == 401:
            result.update(status="password", message="wrong page password")
        else:
            result.update(status="unreachable", message="not saved (%d)" % code)
        return result
    result.update(status="unreachable", message="changed there meanwhile: copy again")
    return result


def copy_all(body, product, platform, call=_call):
    """/api/copy: {"targets": [url], "values": {...}, "password": ""} -> {"results": [...]}; ValueError for a bad body."""
    targets, values, password = body.get("targets"), body.get("values"), body.get("password", "")
    if not isinstance(targets, list) or not targets or len(targets) > MAX_TARGETS or not isinstance(values, dict) \
            or not isinstance(password, str) or not all(isinstance(t, str) for t in targets):
        raise ValueError("bad request")
    return {"results": [copy_to(t, values, password, product, platform, call) for t in targets]}
