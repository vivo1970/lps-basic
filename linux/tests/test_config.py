import os
import tempfile
import unittest

from lpsbasic import config as C
from lpsbasic.default_ini import default_ini


def check(text, platform="linux"):
    errors = []
    cfg = C.parse(text, platform, errors)
    return cfg, errors


MIN = "[Services]\nftp_server = builtin\n"


class DefaultsTest(unittest.TestCase):
    def test_default_files_are_valid(self):
        for plat in ("pi", "linux", "windows"):
            cfg, errors = check(default_ini(plat, "secret123"), plat)
            self.assertEqual(errors, [], plat)
            self.assertTrue(cfg.builtin_ftp_server)
            self.assertEqual(cfg.extensions, ["jpg", "jpeg"])
        cfg, _ = check(default_ini("pi", "secret123"), "pi")
        self.assertTrue(cfg.builtin_ap_wifi and cfg.builtin_dhcp_server)
        self.assertEqual(cfg.server_address, "192.168.50.1")
        self.assertEqual(cfg.dhcp_pool(), ("192.168.50.100", "192.168.50.199"))
        self.assertEqual((cfg.ap_band, cfg.ap_channel, cfg.ap_country), ("5", 36, "IT"))
        cfg, _ = check(default_ini("linux"))
        self.assertFalse(cfg.builtin_ap_wifi or cfg.builtin_dhcp_server)
        self.assertEqual(cfg.server_address, "")

    def test_pi_default_without_password_is_an_error(self):
        _, errors = check(default_ini("pi"), "pi")
        self.assertEqual(len(errors), 1)
        self.assertIn("[AccessPoint] password is required", errors[0])

    def test_empty_file_uses_defaults_but_needs_folder(self):
        cfg, errors = check("")
        self.assertEqual(len(errors), 1)
        self.assertIn("[Source] location is required with ftp_server = external", errors[0])


class StructureTest(unittest.TestCase):
    def test_line_numbers_and_suggestions(self):
        text = MIN + "[Transition]\ntipe = FADE\nduration_ms = 99999\n"
        _, errors = check(text)
        self.assertEqual(errors, [
            "Line 4: unknown setting 'tipe' in [Transition] (did you mean type?).",
            "Line 5: [Transition] duration_ms = 99999 must be between 0 and 10000.",
        ])

    def test_unknown_section_suggestion(self):
        _, errors = check(MIN + "[Transitoin]\ntype = CUT\n")
        self.assertEqual(errors, ["Line 3: unknown section [Transitoin] (did you mean [Transition]?)."])

    def test_duplicates_malformed_and_before_section(self):
        text = "folder = x\n" + MIN + "[Display]\nfullscreen = true\nFULLSCREEN = false\njust words\n[Display\n"
        _, errors = check(text)
        self.assertEqual(errors, [
            "Line 1: 'folder' is before the first [section].",
            "Line 6: [Display] FULLSCREEN appears again (first on line 5); keep one.",
            "Line 7: 'just words' is not a setting (expected name = value).",
            "Line 8: '[Display' is not a valid section name (expected [Name]).",
        ])

    def test_repeated_section(self):
        _, errors = check(MIN + "[Display]\n[Display]\n")
        self.assertEqual(errors, ["Line 4: section [Display] appears again (first on line 3); keep one."])

    def test_crlf_bom_quotes_case(self):
        text = "﻿[services]\r\nFTP_SERVER = builtin\r\n[ftp]\r\npassword = \"a b\"\r\n"
        cfg, errors = check(text)
        self.assertEqual(errors, [])
        self.assertEqual(cfg.ftp_password, "a b")

    def test_old_ntp_settings_are_ignored(self):
        _, errors = check(MIN + "ntp_server = builtin\n[NTP]\nport = 123\n")
        self.assertEqual(errors, [])


class ValuesTest(unittest.TestCase):
    def test_wrong_values(self):
        text = MIN + ("[Display]\nfullscreen = maybe\nmonitor = 0\nbackground_color = red\nscreen_rotation = 45\n"
                      "[Source]\npoll_interval_seconds = abc\nlatest_by = newest\n"
                      "[FTP server]\nport = 50050\npassive_ports = 50000-49000\nuser = a b\n")
        _, errors = check(text)
        joined = "\n".join(errors)
        for expected in ("fullscreen = 'maybe' must be true or false",
                         "monitor = '0' must be 'primary' or a number 1-16",
                         "background_color = 'red' is not a colour",
                         "screen_rotation = '45' is not valid (0, 90, 180, 270)",
                         "poll_interval_seconds = 'abc' is not a number",
                         "latest_by = 'newest' is not valid (created, modified, either)",
                         "passive_ports = '50000-49000' must look like 50000-50100",
                         "user must be one word without spaces"):
            self.assertIn(expected, joined)

    def test_window_at_least_720(self):
        cfg, errors = check(MIN + "[Display]\nwindow_width = 719\nwindow_height = 720\n")
        self.assertEqual(len(errors), 1, errors)
        self.assertIn("window_width", errors[0])
        self.assertIn("720", errors[0])
        cfg, errors = check(MIN + "[Display]\nwindow_width = 720\nwindow_height = 1280\n")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.window_width, cfg.window_height), (720, 1280))

    def test_port_inside_passive_range(self):
        _, errors = check(MIN + "[FTP server]\nport = 50010\n")
        self.assertEqual(errors, ["Line 4: [FTP server] port = 50010 is inside passive_ports 50000-50100."])

    def test_colors(self):
        self.assertEqual(C.parse_color("#102030"), (16, 32, 48))
        self.assertEqual(C.parse_color("#fff"), (255, 255, 255))
        self.assertEqual(C.parse_color("#FF102030"), (16, 32, 48))
        self.assertEqual(C.parse_color("Black"), (0, 0, 0))
        self.assertIsNone(C.parse_color("#12345"))

    def test_transitions(self):
        cfg, errors = check(MIN + "[Transition]\ntype = slide-left\nrandom_set = fade, cut, random\n")
        self.assertEqual(cfg.transition, "SLIDE_LEFT")
        self.assertEqual(cfg.random_set, ["FADE", "CUT"])
        self.assertEqual(len(errors), 1)
        self.assertIn("random_set contains 'random'", errors[0])

    def test_start_image_must_exist(self):
        _, errors = check(MIN + "[Display]\nstart_image = /no/such/file.jpg\n")
        self.assertIn("start_image = '/no/such/file.jpg': file not found", errors[0])
        with tempfile.NamedTemporaryFile(suffix=".png", delete=False) as f:
            name = f.name
        try:
            _, errors = check(MIN + "[Display]\nstart_image = %s\n" % name)
            self.assertEqual(errors, [])
        finally:
            os.remove(name)

    def test_builtin_folder_must_exist(self):
        _, errors = check(MIN + "[Source]\nlocation = /no/such/folder\n")
        self.assertEqual(len(errors), 1)
        self.assertIn("location = '/no/such/folder': this folder does not exist on this device", errors[0])
        with tempfile.TemporaryDirectory() as d:
            _, errors = check(MIN + "[Source]\nlocation = %s\n" % d)
            self.assertEqual(errors, [])
        _, errors = check(MIN + "[Source]\nlocation = x\n")
        self.assertEqual(len(errors), 1)
        self.assertIn("location = 'x': write the full path of the folder", errors[0])
        # the folder of another FTP program may appear later (a share, a USB disk): not checked
        _, errors = check("[Services]\nftp_server = external\n[Source]\nlocation = /no/such/folder\n")
        self.assertEqual(errors, [])


class PlatformTest(unittest.TestCase):
    def test_heic_is_refused(self):
        _, errors = check(MIN + "[Source]\nextensions = jpg, heic\n", "pi")
        self.assertEqual(len(errors), 1)
        self.assertIn("HEIC/HEIF photos are not supported on the Raspberry Pi", errors[0])
        _, errors = check(MIN + "[Source]\nextensions = jpg, HIF\n", "linux")
        self.assertIn("not supported yet on Linux", errors[0])
        _, errors = check(MIN + "[Source]\nextensions = png\n", "linux")
        self.assertIn("contains 'png' (allowed: jpg, jpeg)", errors[0])

    def test_access_point_only_on_pi(self):
        text = "[Services]\nap_wifi = builtin\ndhcp_server = builtin\nftp_server = builtin\n[AccessPoint]\npassword = secret123\n"
        _, errors = check(text, "linux")
        self.assertEqual(len(errors), 2)
        self.assertIn("ap_wifi = builtin is only available on the Raspberry Pi", errors[0])
        self.assertIn("dhcp_server = builtin is only available on the Raspberry Pi", errors[1])
        cfg, errors = check(text, "pi")
        self.assertEqual(errors, [])
        self.assertEqual(cfg.server_address, "192.168.50.1")

    def test_pi_services_must_match(self):
        _, errors = check("[Services]\nap_wifi = builtin\ndhcp_server = external\nftp_server = builtin\n"
                          "[AccessPoint]\npassword = secret123\n", "pi")
        self.assertEqual(len(errors), 1)
        self.assertIn("dhcp_server = external does not work with ap_wifi = builtin", errors[0])
        # an external access point on the Ethernet port, the Pi gives the addresses there
        cfg, errors = check("[Services]\nap_wifi = external\ndhcp_server = builtin\nftp_server = builtin\n", "pi")
        self.assertEqual(errors, [])
        self.assertEqual(cfg.server_address, "192.168.50.1")

    def test_access_point_values(self):
        base = "[Services]\nap_wifi = builtin\ndhcp_server = builtin\nftp_server = builtin\n[AccessPoint]\n"
        _, errors = check(base + "password = short\nband = 6\nchannel = 52\ncountry = ITA\ninterface = wlan 1\n", "pi")
        joined = "\n".join(errors)
        for expected in ("password must be 8 to 63 characters", "band = '6' is not valid (5, 2.4)",
                         "channel = '52' is not valid for band = 5", "country = 'ITA' must be a two-letter country code",
                         "interface = 'wlan 1' must be auto or a network interface name"):
            self.assertIn(expected, joined)
        cfg, errors = check(base + "password = secret123\nband = 2.4\nchannel =\ncountry = de\n", "pi")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.ap_band, cfg.ap_channel, cfg.ap_country), ("2.4", 6, "DE"))
        _, errors = check(base + "password = secret123\nband = 2.4\nchannel = 36\n", "pi")
        self.assertIn("channel = '36' is not valid for band = 2.4 (auto, or 1 to 13)", errors[0])
        _, errors = check(base + "password = sécret123\n", "pi")
        self.assertIn("no accented letters", errors[0])

    def test_web_settings(self):
        base = ("[Services]\nap_wifi = builtin\ndhcp_server = builtin\nftp_server = builtin\n[AccessPoint]\n"
                "password = secret123\n[Web]\n")
        cfg, errors = check(base, "pi")
        self.assertEqual(errors, [])
        self.assertTrue(cfg.web_editor)
        # no [Web] password (or an empty one): the starting password of every device, not the Wi-Fi password
        self.assertEqual((cfg.web_port, cfg.web_login_password(), cfg.web_default_password()), (80, "livephotoshow", True))
        cfg, errors = check(base + "password =\n", "pi")
        self.assertEqual((errors, cfg.web_login_password(), cfg.web_default_password()), ([], "livephotoshow", True))
        cfg, errors = check(base + "password = other-pass\nport = 8080\n", "pi")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.web_port, cfg.web_login_password(), cfg.web_default_password()), (8080, "other-pass", False))
        # 4 to 64 characters of any kind: accented letters, symbols, ; and #, spaces (outer ones in quotes)
        for pw, expected in (("abcd", "abcd"), ("x" * 64, "x" * 64), ("pàss wörd", "pàss wörd"), ("a;b#c=d:e", "a;b#c=d:e"),
                             ('" spaced "', " spaced "), ("日本語です", "日本語です")):
            cfg, errors = check(base + "password = %s\n" % pw, "pi")
            self.assertEqual((errors, cfg.web_login_password()), ([], expected), pw)
        for pw in ("abc", "x" * 65):
            _, errors = check(base + "password = %s\n" % pw, "pi")
            self.assertIn("[Web] password must be 4 to 64 characters.", errors[0])
        _, errors = check(base + "password = ab\tcd\n", "pi")
        self.assertIn("[Web] password must not contain control characters", errors[0])
        from lpsbasic.default_ini import default_ini
        from lpsbasic import settings_schema
        for platform in ("pi", "linux", "windows", "android"):
            if platform != "android":
                cfg, errors = check(default_ini(platform, "secret123"), platform)
                self.assertEqual((errors, cfg.web_login_password()), ([], "livephotoshow"), platform)
            web = settings_schema.setting(settings_schema.for_platform(platform), "Web", "password")[1]
            self.assertEqual((web["default"], web["min_len"], web["max_len"]), ("livephotoshow", 4, 64), platform)
            self.assertIn("livephotoshow", web["default_warning"])
        _, errors = check(base + "port = 21\n", "pi")
        self.assertIn("[Web] port = 21 is already used by the FTP server", errors[0])
        _, errors = check(base + "port = 50050\n", "pi")
        self.assertIn("[Web] port = 50050 is already used by the FTP server", errors[0])
        cfg, errors = check(MIN + "[Web]\neditor = false\nport = 21\n", "linux")
        self.assertEqual(errors, [])  # known names everywhere; only checked on the Pi
        cfg, errors = check("[Services]\nftp_server = builtin\n", "pi")
        self.assertEqual((errors, cfg.web_login_password()), ([], "livephotoshow"))

    def test_battery_names_known(self):
        """[Battery] of an Android or Windows file reads without errors here (used only there)."""
        _, errors = check(MIN + "[Battery]\npage_warning = 40\nscreen_warning = 10\n")
        self.assertEqual(errors, [])
        _, errors = check(MIN + "[Battery]\npage_warning = 140\n")
        self.assertIn("[Battery] page_warning = 140 must be between 0 and 100", errors[0])

    def test_ftp_max_connections(self):
        cfg, errors = check(MIN)
        self.assertEqual((errors, cfg.ftp_max_connections), ([], 8))
        cfg, errors = check(MIN + "[FTP server]\nmax_connections = 1\n")
        self.assertEqual((errors, cfg.ftp_max_connections), ([], 1))
        _, errors = check(MIN + "[FTP server]\nmax_connections = 0\n")
        self.assertIn("[FTP server] max_connections = 0 must be between 1 and 50", errors[0])

    def test_remote_ftp_folder(self):
        ext = "[Services]\nftp_server = external\n[Source]\n"
        cfg, errors = check(ext + "location = ftp://192.168.1.10\nremote_user = vivo\nremote_password = p w:@x\n")
        self.assertEqual(errors, [])
        self.assertTrue(cfg.remote_source)
        self.assertEqual((cfg.remote_host, cfg.remote_port, cfg.remote_path), ("192.168.1.10", 21, "/"))
        self.assertEqual((cfg.remote_user, cfg.remote_password), ("vivo", "p w:@x"))
        self.assertEqual(cfg.source_folder, "ftp://192.168.1.10")
        cfg, errors = check(ext + "location = FTP://nas.local:2121/Camera/Z8/\n")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.remote_host, cfg.remote_port, cfg.remote_path, cfg.remote_user),
                         ("nas.local", 2121, "/Camera/Z8", ""))
        cfg, errors = check(ext + "location = /home/me/photos\n")
        self.assertEqual(errors, [])
        self.assertFalse(cfg.remote_source)
        for bad, text in (("sftp://nas/x", "only ftp:// addresses"), ("ftp://vivo:pw@192.168.1.10/", "remote_user"),
                          ("ftp://192.168.1.10:99999/", "port after ':'"), ("ftp://192.168.1.300/", "not a valid IPv4"),
                          ("ftp:///photos", "write the FTP server's address")):
            cfg, errors = check(ext + "location = %s\n" % bad)
            self.assertEqual(len(errors), 1, bad)
            self.assertIn(text, errors[0])
            self.assertTrue(errors[0].startswith("Line 4: [Source] location"), errors[0])
            self.assertFalse(cfg.remote_source)
        _, errors = check("[Services]\nftp_server = builtin\n[Source]\nlocation = ftp://192.168.1.10/\n")
        self.assertIn("needs ftp_server = external", errors[0])
        _, errors = check(ext + "location = ftp://192.168.1.10/\nremote_user = two words\n")
        self.assertIn("[Source] remote_user must be one word", errors[0])

    def test_old_section_names_still_work(self):
        cfg, errors = check(MIN + "[FTP]\nport = 2121\nmax_connections = 3\n[DHCP]\nlease_minutes = 60\n")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.ftp_port, cfg.ftp_max_connections, cfg.dhcp_lease_minutes), (2121, 3, 60))
        _, errors = check(MIN + "[FTP]\nport = 0\n")
        self.assertEqual(errors, ["Line 4: [FTP server] port = 0 must be between 1 and 65535."])

    def test_upgrade_keeps_values_and_adds_new_settings(self):
        from lpsbasic.default_ini import set_value, upgrade
        old = default_ini("pi", "secret123", "DE").replace("[FTP server]", "[FTP]").replace("[DHCP server]", "[DHCP]")
        old = "\n".join(l for l in old.split("\n") if not l.startswith(("max_connections", "remote_", "; Case 3")))
        old = set_value(set_value(old, "AccessPoint", "ssid", "MyNet"), "FTP", "password", '" two words "')
        old += "\n[NTP]\nport = 123\n"
        new = upgrade(old, "pi")
        cfg, errors = check(new, "pi")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.ap_ssid, cfg.ap_password, cfg.ap_country, cfg.ftp_password),
                         ("MyNet", "secret123", "DE", " two words "))
        self.assertIn("[FTP server]", new)
        self.assertNotIn("[FTP]", new)
        self.assertIn("max_connections = 8", new)
        self.assertIn("remote_user =", new)
        self.assertIn("[NTP]\nport = 123", new)                 # unknown to the template: kept
        self.assertEqual(upgrade(new, "pi"), new)               # nothing more to do
        self.assertEqual(upgrade(default_ini("linux"), "linux"), default_ini("linux"))

    def test_device_name_and_low_space(self):
        cfg, errors = check(MIN + "[Display]\ndevice_name =  Studio 1 \n")
        self.assertEqual((errors, cfg.device_name, C.effective_device_name(cfg)), ([], "Studio 1", "Studio 1"))
        cfg, _ = check(MIN)
        self.assertTrue(C.effective_device_name(cfg))          # the host name
        self.assertEqual(cfg.low_space_warning_mb, 2048)
        _, errors = check(MIN + "[Display]\ndevice_name = " + "x" * 41 + "\n")
        self.assertTrue(errors and "device_name must be at most 40 characters" in errors[0], errors)
        _, errors = check(MIN + "[Web]\nlow_space_warning_mb = -1\n")
        self.assertTrue(errors and "low_space_warning_mb" in errors[0], errors)

    def test_folder_is_the_old_name_of_location(self):
        from lpsbasic.default_ini import upgrade
        ext = "[Services]\nftp_server = external\n[Source]\n"
        cfg, errors = check(ext + "folder = /srv/photos\n")
        self.assertEqual((errors, cfg.source_folder), ([], "/srv/photos"))
        _, errors = check(ext + "folder = ftp://1.2.3\n")
        self.assertTrue(len(errors) == 1 and errors[0].startswith("Line 4: [Source] location"), errors)
        for text in ("location = /a\nfolder = /b\n", "folder = /b\nlocation = /a\n"):
            _, errors = check(ext + text)
            self.assertEqual(errors, ["Line 5: [Source] location and its old name folder are both set (lines 4 and 5); "
                                      "keep only location."])
        old = default_ini("linux").replace("\nlocation =", "\nfolder = /srv/photos")
        new = upgrade(old, "linux")
        self.assertIn("\nlocation = /srv/photos\n", new)
        self.assertNotIn("\nfolder =", new)

    def test_dhcp_pool_rules(self):
        base = ("[Services]\nap_wifi = builtin\ndhcp_server = builtin\nftp_server = builtin\n[AccessPoint]\n"
                "password = secret123\n[Network]\nserver_address = 10.1.2.1\n[DHCP server]\n")
        cfg, errors = check(base, "pi")
        self.assertEqual(errors, [])
        self.assertEqual(cfg.dhcp_pool(), ("10.1.2.100", "10.1.2.199"))
        _, errors = check(base + "pool_start = 10.1.3.10\npool_end = 10.1.2.5\n", "pi")
        joined = "\n".join(errors)
        self.assertIn("pool_start = 10.1.3.10 is after pool_end = 10.1.2.5", joined)
        self.assertIn("pool_start = 10.1.3.10 is not in the network of server_address 10.1.2.1", joined)
        _, errors = check(base + "pool_start = 10.1.2.1\n", "pi")
        self.assertIn("is the address of this device", errors[0])
        _, errors = check(base.replace("10.1.2.1", "10.1.2.255"), "pi")
        self.assertIn("the last number must be 1 to 254", errors[0])
        _, errors = check(base.replace("10.1.2.1", "10.1.2"), "pi")
        self.assertIn("is not an IPv4 address", errors[0])


class SecondWifiTest(unittest.TestCase):
    def parse(self, platform="pi", **values):
        from lpsbasic.default_ini import set_value
        text = default_ini(platform, "secret123")
        if platform != "pi":
            text += "\n[Second Wi-Fi]\n"
        for k, v in values.items():
            text = set_value(text, "Second Wi-Fi", k, v)
        errors = []
        return C.parse(text, platform, errors), errors

    def test_default_is_off(self):
        cfg, errors = self.parse()
        self.assertEqual((cfg.wifi2_mode, errors), ("off", []))

    def test_client(self):
        cfg, errors = self.parse(mode="client", ssid="Home Wi-Fi", password="home-pass-1")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.wifi2_mode, cfg.wifi2_ssid, cfg.wifi2_password), ("client", "Home Wi-Fi", "home-pass-1"))
        self.assertEqual(self.parse(mode="client", ssid="Cafe")[1], [])            # open network
        self.assertIn("ssid is required", self.parse(mode="client", ssid="")[1][0])
        self.assertEqual(self.parse()[0].wifi2_ssid, "LPS-WiFi-2")              # the default name
        self.assertIn("8 to 63", self.parse(mode="client", ssid="Home", password="short")[1][0])
        self.assertIn("network of [AccessPoint] itself", self.parse(mode="client", ssid="LPS-Basic")[1][0])

    def test_client_address(self):
        cfg, errors = self.parse(mode="client", ssid="Home")
        self.assertEqual((errors, cfg.wifi2_address), ([], ""))                   # empty: from the DHCP server
        cfg, errors = self.parse(mode="client", ssid="Home", address="192.168.1.50")
        self.assertEqual((errors, cfg.wifi2_address), ([], "192.168.1.50"))       # fixed
        self.assertIn("network of the cameras", self.parse(mode="client", ssid="Home", address="192.168.50.20")[1][0])
        self.assertIn("1 to 254", self.parse(mode="client", ssid="Home", address="192.168.1.255")[1][0])
        self.assertIn("not an IPv4 address", self.parse(mode="client", ssid="Home", address="home")[1][0])

    def test_access_point_fallback_address(self):
        base = dict(mode="access_point", ssid="LPS-2G", password="other1234")
        self.assertIn("\nfallback_address = 192.168.51.1\n", default_ini("pi", "secret123"))
        self.assertEqual(self.parse(**base)[0].wifi2_address, "192.168.51.1")
        cfg, errors = self.parse(fallback_address="192.168.70.1", **base)
        self.assertEqual((errors, cfg.wifi2_address, cfg.wifi2_pool()[0]), ([], "192.168.70.1", "192.168.70.100"))
        self.assertEqual(self.parse(fallback_address="192.168.70.1", address="192.168.80.1", **base)[0].wifi2_address,
                         "192.168.80.1")                                        # address wins
        errors = self.parse(fallback_address="192.168.70.150", **base)[1]
        self.assertTrue(errors and "fallback_address = 192.168.70.150" in errors[0] and "100 - 199" in errors[0], errors)
        self.assertEqual(self.parse(fallback_address="", **base)[0].wifi2_address, "192.168.51.1")

    def test_access_point(self):
        cfg, errors = self.parse(mode="access_point", ssid="LPS-2G", password="other1234")
        self.assertEqual(errors, [])
        self.assertEqual((cfg.wifi2_address, cfg.wifi2_channel, cfg.wifi2_pool()),
                         ("192.168.51.1", 1, ("192.168.51.100", "192.168.51.199")))
        self.assertIn("password is required", self.parse(mode="access_point", ssid="LPS-2G")[1][0])
        self.assertIn("already the name of [AccessPoint]",
                      self.parse(mode="access_point", ssid="LPS-Basic", password="other1234")[1][0])
        self.assertIn("1 to 13", self.parse(mode="access_point", ssid="X", password="other1234", channel="36")[1][0])
        self.assertIn("same network", self.parse(mode="access_point", ssid="X", password="other1234",
                                                 address="192.168.50.7")[1][0])
        self.assertIn("100 - 199", self.parse(mode="access_point", ssid="X", password="other1234",
                                              address="192.168.60.150")[1][0])
        self.assertEqual(self.parse(mode="access_point", ssid="X", password="other1234", channel="6")[0].wifi2_channel, 6)

    def test_access_point_channel_away_from_2_4_ghz_network(self):
        from lpsbasic.default_ini import set_value
        text = set_value(set_value(default_ini("pi", "secret123"), "AccessPoint", "band", "2.4"), "AccessPoint", "channel", "")
        for k, v in (("mode", "access_point"), ("ssid", "X"), ("password", "other1234")):
            text = set_value(text, "Second Wi-Fi", k, v)
        errors = []
        cfg = C.parse(text, "pi", errors)
        self.assertEqual((errors, cfg.ap_channel, cfg.wifi2_channel), ([], 6, 11))

    def test_only_on_the_pi(self):
        cfg, errors = self.parse("linux", mode="client", ssid="Home")
        self.assertIn("only available on the Raspberry Pi", errors[0])
        self.assertEqual(self.parse("linux", mode="off")[1], [])


if __name__ == "__main__":
    unittest.main()
