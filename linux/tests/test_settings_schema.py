"""The settings schema (settings-schema.json) and the parser (config.check) agree: the defaults, the ranges, the
choices and the rules of the schema give the verdict of the parser, with the problem on the right setting.
docs/SETTINGS-DESIGN.md, "The parser stays the authority, the schema is kept in agreement by tests"."""

import base64
import http.client
import json
import os
import re
import shutil
import tempfile
import threading
import unittest

from lpsbasic import config as C
from lpsbasic import settings_schema as S
from lpsbasic import webedit
from lpsbasic.default_ini import default_ini, set_value

PLATFORMS = ("pi", "linux", "windows")
# the parser of these platforms is config.py; on Windows it is windows/src/Config.cs, kept in agreement with the same
# schema by windows/tests/Tests.cs (SchemaAgreement)
PARSER_PLATFORMS = ("pi", "linux")
TYPES = {"bool", "int", "number", "choice", "multichoice", "ipv4", "host", "port", "text", "password", "path", "color", "url"}
# lines of the default file that the form does not show on that platform: settings of the Pi's own Wi-Fi, which only
# the Raspberry Pi has (on Linux and Windows only "external" is possible)
def not_in_form(platform, ident):
    return platform != "pi" and (ident in ("Services.ap_wifi", "Services.dhcp_server") or
                                 ident.split(".")[0] in ("AccessPoint", "DHCP server"))
# settings that are checked only when another one gives them a meaning: (setting, the other settings)
CONTEXT = {
    "Second Wi-Fi.ssid": {"Second Wi-Fi.mode": "access_point", "Second Wi-Fi.password": "second-pass"},
    "Second Wi-Fi.password": {"Second Wi-Fi.mode": "access_point"},
    "Second Wi-Fi.channel": {"Second Wi-Fi.mode": "access_point", "Second Wi-Fi.password": "second-pass"},
    "Second Wi-Fi.address": {"Second Wi-Fi.mode": "access_point", "Second Wi-Fi.password": "second-pass"},
    "Second Wi-Fi.fallback_address": {"Second Wi-Fi.mode": "access_point", "Second Wi-Fi.password": "second-pass"},
}


def fmt(n):
    """A number as a user writes it (never 1e+07)."""
    return str(int(n)) if float(n).is_integer() else ("%.6f" % n).rstrip("0")


def base(platform):
    return default_ini(platform, "secret123")


def problems(text, platform):
    return C.check(text, platform)[1]


def with_changes(platform, changes):
    return S.apply(base(platform), changes, S.for_platform(platform))


class SchemaFormatTest(unittest.TestCase):
    def test_every_setting_is_described(self):
        full = S.load()
        ids = set()
        for sec in full["sections"]:
            for x in sec["settings"]:
                ident = x.get("section", sec["name"]) + "." + x["key"]
                self.assertNotIn(ident, ids)
                ids.add(ident)
                self.assertIn(x["type"], TYPES, ident)
                for k in ("label", "help", "default", "level"):
                    self.assertIn(k, x, ident)
                self.assertIn(x["level"], ("basic", "advanced"), ident)
                if x["type"] in ("int", "number"):
                    self.assertLess(x["min"], x["max"], ident)
                if x["type"] in ("choice", "multichoice"):
                    self.assertTrue(x["options"], ident)
        for r in full["rules"]:
            self.assertIn(r["level"], ("error", "warning"), r["id"])
            self.assertTrue(r["fields"] and r["message"] and r["form_message"], r["id"])
            for f in r["fields"]:
                self.assertIn(f, ids, r["id"])

    def test_form_details(self):
        """The parts the form adds to a setting: a card of another section, sliders inside the range, menus."""
        pi = S.for_platform("pi")
        self.assertEqual(S.setting(pi, "Services", "ftp_server")[0], "Services")       # shown with the photos
        self.assertEqual(S.load()["sections"][0]["settings"][0]["key"], "ftp_server")
        widgets = {"radio", "select", "select_other", "ftp_location"}
        for sec, x in S.settings(S.load()):
            ident = sec + "." + x["key"]
            if "widget" in x:
                self.assertIn(x["widget"], widgets, ident)
            if x.get("widget") in ("radio", "select", "select_other"):
                self.assertTrue(x["options"], ident)
            if x.get("widget") == "select_other":
                self.assertTrue(x["other"]["label"] and x["other"]["input_label"], ident)
            if x.get("widget") == "ftp_location":
                self.assertIsNotNone(S.setting(pi, *x["mode_field"].split(".")), ident)
            if "slider" in x:
                lo, hi = x["slider"]
                self.assertLess(lo, hi, ident)
                scale = x.get("form_scale", {}).get("factor", 1)
                self.assertGreaterEqual(lo * scale, x["min"], ident)
                self.assertLessEqual(hi * scale, x["max"], ident)
        # notes and titles that depend on other settings: their conditions name settings of the schema
        ids = {sec + "." + x["key"] for sec, x in S.settings(S.load())}

        def fields(cond):
            for k in ("all", "any"):
                for c in cond.get(k, []):
                    yield from fields(c)
            if "not" in cond:
                yield from fields(cond["not"])
            if "field" in cond:
                yield cond["field"]
            for k in ("wifi_adapters", "usb_adapters", "five_ghz_adapters"):
                if k in cond:
                    self.assertEqual(len(cond[k]), 2)
        for sec in S.load()["sections"]:
            for n in sec.get("notes", []) + sec.get("label_when", []):
                self.assertTrue(n.get("text") or n.get("label"), sec["name"])
                for f in fields(n["when"]):
                    self.assertIn(f, ids, sec["name"])
        # every choice of a list is a good value for the parser (with the setting its "when" asks for)
        for sec, x in S.settings(pi):
            if x.get("widget") not in ("select", "select_other"):
                continue
            for o in x["options"]:
                changes = {sec + "." + x["key"]: o["value"]}
                if "when" in o:
                    changes[o["when"]["field"]] = o["when"]["is"]
                got = [p["text"] for p in problems(with_changes("pi", changes), "pi")
                       if (p["section"], p["key"]) == (sec, x["key"])]
                self.assertEqual(got, [], changes)
        # the values of the menus are good values for the parser
        for ident, good in (("Display.monitor", "2"), ("DHCP server.router", "self"), ("DHCP server.router", "none"),
                            ("DHCP server.router", "192.168.50.254")):
            got = [p["text"] for p in problems(with_changes("pi", {ident: good}), "pi")]
            self.assertEqual(got, [], ident)
        got = [p["code"] for p in problems(with_changes("pi", {"DHCP server.router": ""}), "pi")]
        self.assertEqual(got, ["empty"])

    def test_platform_schemas(self):
        pi, linux = S.for_platform("pi"), S.for_platform("linux")
        names = lambda sch: [s["name"] for s in sch["sections"]]
        self.assertIn("AccessPoint", names(pi))
        self.assertNotIn("AccessPoint", names(linux))
        self.assertNotIn("DHCP server", names(linux))
        self.assertIsNone(S.setting(linux, "Services", "ap_wifi"))
        self.assertIsNotNone(S.setting(S.for_platform("windows"), "Display", "always_on_top"))
        self.assertIsNone(S.setting(pi, "Display", "always_on_top"))
        self.assertNotIn("ap-dhcp-together", [r["id"] for r in linux["rules"]])
        for sch in (pi, linux, S.for_platform("windows"), S.for_platform("android")):
            self.assertNotIn("platforms", json.dumps(sch))
            self.assertNotIn("overrides", json.dumps(sch))
        # Windows: its own built-in DHCP server (Setup B), its own texts
        win = S.for_platform("windows")
        self.assertEqual(S.setting(win, "Services", "dhcp_server")[1]["default"], "external")
        self.assertEqual(S.setting(pi, "Services", "dhcp_server")[1]["default"], "builtin")
        self.assertIn("DHCP server", names(win))
        self.assertNotIn("AccessPoint", names(win))
        self.assertIn("heic", [o["value"] for o in S.setting(win, "Source", "extensions")[1]["options"]])
        self.assertNotIn("heic", [o["value"] for o in S.setting(pi, "Source", "extensions")[1]["options"]])
        self.assertIn("Setup B", json.dumps([s for s in win["sections"] if s["name"] == "Services"][0]["notes"]))
        self.assertIn("dhcp-needs-address", [r["id"] for r in win["rules"]])
        # Android: Camera Port by default, its hotspot, no window or network settings of a computer
        android = S.for_platform("android")
        self.assertEqual(names(android), ["Source", "Display", "Transition", "FTP server", "Hotspot", "Web", "Battery", "Validation"])
        # the battery: phones and notebooks (Windows), not the Raspberry Pi
        self.assertNotIn("Battery", names(pi))
        self.assertEqual([x["label"] for x in win["sections"] if x["name"] == "Battery"], ["Battery of this notebook"])
        self.assertEqual([x["label"] for x in android["sections"] if x["name"] == "Battery"], ["Battery of this phone"])
        self.assertEqual(S.setting(android, "Services", "ftp_server")[1]["default"], "external")
        self.assertEqual(S.setting(android, "FTP server", "port")[1]["default"], "2121")
        self.assertEqual(S.setting(android, "Web", "port")[1]["min"], 1024)
        self.assertIsNone(S.setting(android, "Display", "fullscreen"))
        self.assertIsNone(S.setting(pi, "Display", "screen_orientation"))
        self.assertTrue(S.setting(android, "Source", "location")[1]["local_first"])
        self.assertEqual(sorted(r["id"] for r in android["rules"]),
                         ["builtin-location-empty", "ftp-port-passive", "hotspot-needs-ssid", "web-port-ftp"])
        self.assertNotIn("Hotspot", names(pi))

    def test_hints(self):
        pi = S.for_platform("pi")
        hint = lambda sec, key: S.hint(S.setting(pi, sec, key)[1])
        self.assertEqual(hint("FTP server", "port"), "Write a port number from 1 to 65535. Examples: 21, 2121.")
        self.assertEqual(hint("Source", "poll_interval_seconds"), "Write a number from 0.5 to 60 seconds.")
        self.assertEqual(hint("Validation", "stability_ms"), "Write a whole number from 0 to 10000 ms.")
        self.assertEqual(hint("Display", "fullscreen"), "Write true or false.")
        self.assertEqual(hint("AccessPoint", "band"), "Write one of: 5, 2.4.")
        self.assertEqual(hint("AccessPoint", "password"), "Write a password of 8 to 63 characters.")
        self.assertIn("Empty = the host name of this device.", hint("Display", "device_name"))


class AgreementTest(unittest.TestCase):
    def test_defaults_of_the_schema_are_the_default_file(self):
        for platform in PARSER_PLATFORMS:
            schema = S.for_platform(platform)
            text = base(platform)
            values = S.values(text, schema)
            from lpsbasic.ini import IniFile
            ini = IniFile.parse(text)
            for sec, key, value in ini.entries():
                ident = sec + "." + key
                found = S.setting(schema, sec, key)
                if found is None:
                    self.assertTrue(not_in_form(platform, ident), "%s: %s is not in the schema" % (platform, ident))
                    continue
                if found[1]["type"] == "password" and sec == "AccessPoint":
                    continue                      # the default file gets the Wi-Fi password of the setup
                self.assertEqual(found[1]["default"], value, "%s: default of %s" % (platform, ident))
                self.assertEqual(values[ident], value)

    def test_the_parser_knows_every_setting(self):
        for platform in PARSER_PLATFORMS:
            schema = S.for_platform(platform)
            text = base(platform)
            for sec, x in S.settings(schema):
                text = set_value(text, sec, x["key"], x["default"] or "")
            unknown = [p["text"] for p in problems(text, platform) if p["code"] == "unknown"]
            self.assertEqual(unknown, [], platform)

    def _bad_values(self, x):
        t = x["type"]
        if t in ("int", "number"):
            step = 1 if t == "int" else 0.1
            yield fmt(x["min"] - step)
            yield fmt(x["max"] + step)
            yield "many"
        elif t == "port":
            yield from ("0", "65536", "port")
        elif t == "bool":
            yield "maybe"
        elif t in ("choice", "multichoice"):
            yield "nonsense"
            if x.get("min_count"):
                yield ""
        elif t == "ipv4":
            yield from ("192.168.50", "300.1.1.1")
        elif t == "color":
            yield "red-ish"
        elif t == "password" and x.get("min_len"):
            yield "x" * (x["min_len"] - 1)
            yield "x" * (x["max_len"] + 1)
        elif t == "text" and x.get("max_len"):
            yield "x" * (x["max_len"] + 1)

    def test_wrong_values_are_errors_on_their_setting(self):
        for platform in PARSER_PLATFORMS:
            schema = S.for_platform(platform)
            for sec, x in S.settings(schema):
                ident = sec + "." + x["key"]
                for bad in self._bad_values(x):
                    changes = dict(CONTEXT.get(ident, {}))
                    changes[ident] = bad
                    found = [p for p in problems(with_changes(platform, changes), platform)
                             if (p["section"], p["key"]) == (sec, x["key"]) and p["level"] == "error"]
                    self.assertTrue(found, "%s: %s = %r gives no error on that setting" % (platform, ident, bad))

    def test_good_values_are_not_errors(self):
        for platform in PARSER_PLATFORMS:
            schema = S.for_platform(platform)
            for sec, x in S.settings(schema):
                ident = sec + "." + x["key"]
                goods = [o["value"] for o in x.get("options", [])] if x["type"] == "choice" else []
                if x["type"] in ("int", "number"):
                    goods = [fmt(x["min"]), fmt(x["max"])]
                if x["type"] == "bool":
                    goods = ["true", "false"]
                for good in goods:
                    changes = dict(CONTEXT.get(ident, {}))
                    changes[ident] = good
                    rules = {r["id"] for r in S.load()["rules"]}       # a good value may still conflict with others
                    own = [p["text"] for p in problems(with_changes(platform, changes), platform)
                           if (p["section"], p["key"]) == (sec, x["key"]) and p["code"] not in rules]
                    self.assertEqual(own, [], "%s: %s = %r" % (platform, ident, good))


# A case that triggers each rule (on the Raspberry Pi default file); the problem must carry the rule's id and be on
# one of the rule's settings.
RULE_CASES = {
    "ap-dhcp-together": {"Services.dhcp_server": "external"},
    "ap-needs-password": {"AccessPoint.password": ""},
    "channel-band": {"AccessPoint.channel": "6"},
    "location-needed": {"Services.ftp_server": "external", "Source.location": ""},
    "remote-needs-external": {"Source.location": "ftp://192.168.1.10/photos"},
    "dhcp-needs-address": None,                       # cannot happen on the Pi: the Pi's own Wi-Fi gives the address
    "server-address-host": {"Network.server_address": "192.168.50.255"},
    "ftp-port-passive": {"FTP server.port": "50010"},
    "pool-order": {"DHCP server.pool_start": "192.168.50.150", "DHCP server.pool_end": "192.168.50.120"},
    "pool-is-server": {"DHCP server.pool_start": "192.168.50.1"},
    "pool-network": {"DHCP server.pool_start": "192.168.60.100"},
    "web-port-ftp": {"Web.port": "21"},
    "wifi2-needs-ssid": {"Second Wi-Fi.mode": "client", "Second Wi-Fi.ssid": ""},
    "wifi2-same-ssid": {"Second Wi-Fi.mode": "client", "Second Wi-Fi.ssid": "LPS-Basic"},
    "wifi2-needs-ap": {"Services.ap_wifi": "external", "Services.dhcp_server": "external",
                       "Second Wi-Fi.mode": "access_point", "Second Wi-Fi.password": "second-pass"},
    "wifi2-needs-password": {"Second Wi-Fi.mode": "access_point"},
    "wifi2-address-network": {"Second Wi-Fi.mode": "access_point", "Second Wi-Fi.password": "second-pass",
                              "Second Wi-Fi.address": "192.168.50.20"},
    "builtin-location-empty": None,                   # Android only (checked by the Android host checks)
    "hotspot-needs-ssid": None,                       # Android only
}


class RulesTest(unittest.TestCase):
    def test_every_rule_has_a_case(self):
        self.assertEqual(sorted(RULE_CASES), sorted(r["id"] for r in S.load()["rules"]))

    def test_the_parser_gives_each_rule(self):
        rules = {r["id"]: r for r in S.load()["rules"]}
        for rid, changes in RULE_CASES.items():
            if changes is None:
                continue
            got = [p for p in problems(with_changes("pi", changes), "pi") if p["code"] == rid]
            self.assertTrue(got, "%s: not given" % rid)
            for p in got:
                self.assertIn(p["section"] + "." + p["key"], rules[rid]["fields"], rid)
            self.assertEqual([p for p in problems(base("pi"), "pi") if p["code"] == rid], [], rid)

    def test_the_parser_has_no_other_rules(self):
        """Every code of config.py that is not a word of one setting is a rule of the schema."""
        words = {"bool", "number", "range", "choice", "ipv4", "invalid", "empty", "spaces", "length", "long",
                 "pi-only", "not-found", "heic-not-here", "syntax", "duplicate", "unknown"}
        with open(C.__file__, encoding="utf-8") as f:
            codes = set(re.findall(r'code="([a-z0-9-]+)"', f.read()))
        here = [r["id"] for r in S.load()["rules"] if set(r.get("platforms", PARSER_PLATFORMS)) & set(PARSER_PLATFORMS)]
        self.assertEqual(sorted(codes - words), sorted(here))


class StructuredProblemsTest(unittest.TestCase):
    def test_problem_fields(self):
        text = base("pi").replace("port = 21", "port = 0").replace("type = FADE", "tipe = FADE")
        ps = problems(text, "pi")
        port = [p for p in ps if p["key"] == "port" and p["section"] == "FTP server"][0]
        self.assertEqual((port["code"], port["level"]), ("range", "error"))
        self.assertEqual(port["message"], "= 0 must be between 1 and 65535.")
        self.assertTrue(port["text"].startswith("Line %d: [FTP server] port = 0" % port["line"]))
        unknown = [p for p in ps if p["code"] == "unknown"][0]
        self.assertEqual((unknown["section"], unknown["key"]), ("Transition", "tipe"))
        self.assertIn("did you mean type?", unknown["text"])
        errors = []
        C.parse(text, "pi", errors)
        self.assertEqual(errors, [p["text"] for p in ps])      # the screen shows the same lines as before

    def test_syntax_problem_has_no_setting(self):
        ps = problems(base("pi") + "\nthis is not a setting\n", "pi")
        p = [p for p in ps if p["code"] == "syntax"][0]
        self.assertIsNone(p["key"])
        rep = S.report(ps, S.for_platform("pi"))
        self.assertIsNone(rep["errors"][0]["field"])

    def test_apply_keeps_comments_and_refuses_unknown(self):
        pi = S.for_platform("pi")
        text = S.apply(base("pi"), {"Transition.duration_ms": "300", "Display.device_name": "  Hall  "}, pi)
        self.assertIn("duration_ms = 300", text)
        self.assertIn('device_name = "  Hall  "', text)        # outer spaces kept by quotes
        self.assertIn("; Duration in milliseconds (0 - 10000). Not used by CUT.", text)
        with self.assertRaises(S.ChangeError):
            S.apply(base("pi"), {"Transition.speed": "3"}, pi)
        with self.assertRaises(S.ChangeError):
            S.apply(base("pi"), {"Transition.type": "CUT\n[Web]\neditor = false"}, pi)
        with self.assertRaises(S.ChangeError):
            S.apply(base("linux"), {"AccessPoint.ssid": "x"}, S.for_platform("linux"))


class FormApiTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.path = os.path.join(self.dir, "lps-basic.ini")
        with open(self.path, "w", newline="\n") as f:
            f.write(base("pi"))
        self.srv = webedit.make_server(self.path, "pi", 0, "127.0.0.1")
        self.port = self.srv.server_address[1]
        threading.Thread(target=self.srv.serve_forever, daemon=True).start()

    def tearDown(self):
        self.srv.shutdown()
        self.srv.server_close()
        shutil.rmtree(self.dir, ignore_errors=True)

    def call(self, method, path, body=None, headers=None):
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        h = {"Authorization": "Basic " + base64.b64encode(b"any:livephotoshow").decode()}
        if body is not None:
            h.update({"Content-Type": "application/json", "X-LPS": "1"})
            body = json.dumps(body)
        h.update(headers or {})
        c.request(method, path, body=body, headers=h)
        r = c.getresponse()
        data = r.read()
        c.close()
        try:
            return r.status, json.loads(data)
        except ValueError:
            return r.status, data.decode()

    def file(self):
        with open(self.path) as f:
            return f.read()

    def test_restart(self):
        """Restart: a request file that the program watches; the settings file is not touched."""
        self.srv.restart_file = os.path.join(self.dir, "restart")
        before = self.file()
        self.assertIn("restart", self.call("GET", "/api/info")[1]["features"])
        self.assertEqual(self.call("POST", "/api/restart")[0], 403)                 # not sent by the page
        self.assertFalse(os.path.exists(self.srv.restart_file))
        self.assertEqual(self.call("POST", "/api/restart", {}), (200, {"ok": True}))
        self.assertTrue(os.path.exists(self.srv.restart_file))
        self.assertEqual(self.file(), before)

    def test_info_and_schema(self):
        status, info = self.call("GET", "/api/info")
        self.assertEqual((status, info["product"], info["platform"]), (200, "lps-basic", "pi"))
        self.assertIsInstance(info["wifi_adapters"], list)          # on Windows: [] (no /sys/class/net)
        status, schema = self.call("GET", "/api/schema")
        self.assertEqual(schema["platform"], "pi")
        self.assertIn("AccessPoint", [s["name"] for s in schema["sections"]])

    def test_values_validate_save(self):
        status, v = self.call("GET", "/api/values")
        self.assertEqual((status, v["errors"]), (200, []))
        self.assertEqual(v["values"]["FTP server.port"], "21")
        self.assertEqual(v["values"]["AccessPoint.ssid"], "LPS-Basic")
        # a wrong value: on its field, with what can be written; nothing written
        status, rep = self.call("POST", "/api/validate", {"changes": {"FTP server.port": "70000"}})
        self.assertEqual(status, 200)
        e = rep["errors"][0]
        self.assertEqual((e["field"], e["code"]), ("FTP server.port", "range"))
        self.assertEqual(e["hint"], "Write a port number from 1 to 65535. Examples: 21, 2121.")
        # a rule: its id, on one of its fields
        status, rep = self.call("POST", "/api/validate", {"changes": {"Services.dhcp_server": "external"}})
        self.assertEqual(rep["errors"][0]["code"], "ap-dhcp-together")
        before = self.file()
        status, rep = self.call("POST", "/api/save", {"revision": v["revision"], "changes": {"FTP server.port": "70000"}})
        self.assertEqual(status, 422)
        self.assertEqual(self.file(), before)                 # never saved with an error
        status, saved = self.call("POST", "/api/save", {"revision": v["revision"], "changes": {"Transition.type": "CUT"}})
        self.assertEqual(status, 200)
        self.assertIn("type = CUT", self.file())
        self.assertIn("; CUT, FADE, SLIDE_LEFT", self.file())   # the comments stay
        self.assertEqual(saved["values"]["Transition.type"], "CUT")
        self.assertNotEqual(saved["revision"], v["revision"])
        # the old revision: someone else saved meanwhile
        status, conflict = self.call("POST", "/api/save", {"revision": v["revision"], "changes": {"Transition.type": "FADE"}})
        self.assertEqual(status, 409)
        self.assertIn("changed meanwhile", conflict["message"])
        self.assertEqual(conflict["values"]["Transition.type"], "CUT")
        self.assertIn("type = CUT", self.file())

    def test_bad_requests(self):
        self.assertEqual(self.call("POST", "/api/validate", {"changes": {"Transition.speed": "1"}})[0], 400)
        self.assertEqual(self.call("POST", "/api/validate", {"changes": {"Transition.type": "CUT\nx = 1"}})[0], 400)
        self.assertEqual(self.call("POST", "/api/validate", {"changes": {}}, headers={"X-LPS": "0"})[0], 403)
        c = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        c.request("POST", "/api/validate", body="[1, 2]", headers={
            "Authorization": "Basic " + base64.b64encode(b"any:livephotoshow").decode(), "X-LPS": "1",
            "Content-Type": "application/json"})
        self.assertEqual(c.getresponse().status, 400)
        c.close()

    def test_expert_mode(self):
        status, t = self.call("GET", "/api/text")
        self.assertEqual(status, 200)
        bad = t["text"].replace("type = FADE", "tipe = FADE")
        status, rep = self.call("POST", "/api/check", {"text": bad})
        self.assertIn("did you mean type?", rep["errors"][0]["text"])
        # Import shows a file in the form: the check gives its values too
        status, rep = self.call("POST", "/api/check", {"text": t["text"].replace("type = FADE", "type = SLIDE_UP")})
        self.assertEqual(rep["errors"], [])
        self.assertEqual(rep["values"]["Transition.type"], "SLIDE_UP")
        self.assertEqual(rep["values"]["Services.ftp_server"], "builtin")
        self.assertEqual(self.call("POST", "/api/save-text", {"revision": t["revision"], "text": bad})[0], 422)
        good = t["text"].replace("type = FADE", "type = CUT")
        status, r = self.call("POST", "/api/save-text", {"revision": t["revision"], "text": good})
        self.assertEqual(status, 200)
        self.assertIn("type = CUT", self.file())
        # the same text again: nothing written (the program and the Wi-Fi do not start again)
        stamp = os.stat(self.path).st_mtime_ns
        status, r = self.call("POST", "/api/save-text", {"revision": r["revision"], "text": good})
        self.assertEqual((status, r.get("unchanged")), (200, True))
        self.assertEqual(os.stat(self.path).st_mtime_ns, stamp)
        status, r = self.call("POST", "/api/save-text", {"revision": t["revision"], "text": t["text"]})
        self.assertEqual(status, 409)
        self.assertIn("type = CUT", r["text"])

    def test_defaults_keep_wifi(self):
        with open(self.path, "w", newline="\n") as f:
            f.write(set_value(base("pi"), "AccessPoint", "ssid", "My Show"))
        status, d = self.call("GET", "/api/defaults")
        self.assertEqual(d["values"]["AccessPoint.ssid"], "My Show")
        self.assertEqual(d["values"]["AccessPoint.password"], "secret123")
        self.assertIn("ssid = My Show", d["text"])


if __name__ == "__main__":
    unittest.main()
