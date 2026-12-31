"""The settings schema (settings-schema.json, docs/SETTINGS-DESIGN.md): every setting of lps-basic.ini with its type,
range, default, explanation and examples, and the rules between settings. It describes the settings for the form of
the settings page; config.check stays the authority on errors (the tests keep the two in agreement).

Shared with the Windows edition (embedded in its program) and, in its own copy, with Live Photo Show Send.
"""

import copy
import hashlib
import json
import os

from .default_ini import _quoted, set_value
from .ini import IniFile

SCHEMA_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "settings-schema.json")
_cache = {}


def load():
    """The whole schema (all platforms)."""
    if "all" not in _cache:
        with open(SCHEMA_FILE, "r", encoding="utf-8") as f:
            _cache["all"] = json.load(f)
    return _cache["all"]


def _here(item, platform):
    return platform in item.get("platforms", [platform])


def _resolve(item, platform):
    """The attributes of one platform written over the common ones ("overrides": {"windows": {...}})."""
    item.update(item.pop("overrides", {}).get(platform, {}))


def for_platform(platform):
    """The schema of one platform: settings and rules of other platforms removed, "defaults" resolved to "default",
    the "overrides" of that platform applied (texts, options and defaults that differ, for example on Windows)."""
    key = "platform:" + platform
    if key not in _cache:
        full = copy.deepcopy(load())
        sections = []
        for sec in full["sections"]:
            if not _here(sec, platform):
                continue
            _resolve(sec, platform)
            settings = []
            for x in sec["settings"]:
                if not _here(x, platform):
                    continue
                _resolve(x, platform)
                if platform in x.get("defaults", {}):
                    x["default"] = x["defaults"][platform]
                x.pop("defaults", None)
                x.pop("platforms", None)
                settings.append(x)
            sec.pop("platforms", None)
            sec["settings"] = settings
            if settings:
                sections.append(sec)
        ids = {x.get("section", s["name"]) + "." + x["key"] for s in sections for x in s["settings"]}
        rules = []
        for r in full.get("rules", []):
            if _here(r, platform):
                r.pop("platforms", None)
                r["fields"] = [f for f in r.get("fields", []) if f in ids]
                rules.append(r)
        full.pop("platforms", None)
        full["platform"] = platform
        full["sections"] = sections
        full["rules"] = rules
        _cache[key] = full
    return _cache[key]


def settings(schema):
    """[(section of the file, setting dict)] in schema order. A setting shown in the card of another section names its
    own section of the file ("section"): [Services] ftp_server in the card of the photos."""
    return [(x.get("section", s["name"]), x) for s in schema["sections"] for x in s["settings"]]


def setting(schema, section, key):
    if not section or not key:
        return None
    for sec, x in settings(schema):
        if sec.lower() == section.lower() and x["key"].lower() == key.lower():
            return sec, x
    return None


def _num(x):
    return str(int(x)) if float(x).is_integer() else str(x)


def hint(x):
    """What can be written, shown with every problem of a setting (the same sentences as Live Photo Show Send)."""
    t = x.get("type", "")
    unit = " " + x["unit"] if x.get("unit") else ""
    ex = [e for e in x.get("examples", []) if e]
    values = ", ".join(o["value"] for o in x.get("options", []))
    if t == "bool":
        base = "Write true or false."
    elif t in ("int", "number"):
        base = "Write a %snumber from %s to %s%s." % ("whole " if t == "int" else "", _num(x["min"]), _num(x["max"]), unit)
    elif t == "port":
        base = "Write a port number from 1 to 65535."
    elif t == "choice":
        base = "Write one of: %s." % values
    elif t == "multichoice":
        base = "Write %s: %s, separated by commas." % (
            "at least %d of" % x["min_count"] if x.get("min_count") else "any of", values)
    elif t == "host":
        base = "Write an IPv4 address such as %s, or a name." % (ex[0] if ex else "192.168.50.1")
    elif t == "ipv4":
        base = "Write an IPv4 address such as %s." % (ex[0] if ex else "192.168.50.1")
    elif t == "path":
        base = "Write a full path such as %s." % ex[0] if ex else "Write a full path."
    elif t == "color":
        base = "Write a colour as #RRGGBB, for example #000000."
    elif t == "text":
        if x.get("pattern_help"):
            base = "Write %s." % x["pattern_help"]
        elif x.get("max_len"):
            base = "Write at most %d characters." % x["max_len"]
        else:
            base = "Write a text."
    elif t == "password":
        base = ("Write a password of %d to %d characters." % (x["min_len"], x.get("max_len") or 64)
                if x.get("min_len") else "Write the password.")
    else:
        base = ""
    empty = " Empty = %s." % x["empty_means"] if x.get("allow_empty") and x.get("empty_means") else ""
    more = " Examples: %s." % ", ".join(ex) if t in ("text", "host", "port") and len(ex) > 1 else ""
    return base + empty + more


def revision(text):
    """A short hash of the file: two people saving the same device cannot overwrite each other without seeing it."""
    return hashlib.sha256(text.encode("utf-8")).hexdigest()[:24]


def values(text, schema):
    """{"Section.key": value as written, or the default when the file has no such line} of every setting."""
    ini = IniFile.parse(text)
    result = {}
    for sec, x in settings(schema):
        v = ini.get(sec, x["key"])
        result[sec + "." + x["key"]] = x.get("default", "") if v is None else v
    return result


class ChangeError(ValueError):
    pass


def apply(text, changes, schema):
    """The text with the changed values written into it (comments and the other lines kept). Raises ChangeError for
    a setting the schema does not know or a value that cannot be written on one line."""
    if not isinstance(changes, dict):
        raise ChangeError("changes must be an object")
    for ident, value in changes.items():
        sec, _, key = str(ident).rpartition(".")
        found = setting(schema, sec, key)
        if found is None:
            raise ChangeError("unknown setting: %s" % ident)
        if not isinstance(value, str) or "\n" in value or "\r" in value:
            raise ChangeError("the value of %s must be one line of text" % ident)
        text = set_value(text, found[0], found[1]["key"], _quoted(value))
    return text


def report(problems, schema):
    """{"errors": [...], "warnings": [...]}: the problems of config.check, each with "field" ("Section.key" when the
    form shows that setting, else null) and "hint" (what can be written)."""
    out = {"errors": [], "warnings": []}
    for p in problems:
        q = dict(p)
        found = setting(schema, p.get("section"), p.get("key"))
        q["field"] = found[0] + "." + found[1]["key"] if found else None
        q["hint"] = hint(found[1]) if found else ""
        out["errors" if p.get("level") == "error" else "warnings"].append(q)
    return out
