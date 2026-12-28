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
        self.assertIn("[Source] folder is required with ftp_server = external", errors[0])


class StructureTest(unittest.TestCase):
    def test_line_numbers_and_suggestions(self):
        text = MIN + "[Transition]\ntipe = FADE\nduration_ms = 99999\n"
        _, errors = check(text)
        self.assertEqual(errors, [
            "Line 4: unknown setting 'tipe' in [Transition] (did you mean type?).",
            "Line 5: [Transition] duration_ms = 99999 must be between 0 and 5000.",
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
                      "[FTP]\nport = 50050\npassive_ports = 50000-49000\nuser = a b\n")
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

    def test_port_inside_passive_range(self):
        _, errors = check(MIN + "[FTP]\nport = 50010\n")
        self.assertEqual(errors, ["Line 4: [FTP] port = 50010 is inside passive_ports 50000-50100."])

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
        _, errors = check("[Services]\nap_wifi = external\ndhcp_server = builtin\nftp_server = builtin\n", "pi")
        self.assertIn("dhcp_server = builtin needs ap_wifi = builtin", errors[0])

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
        self.assertIn("channel = '36' is not valid for band = 2.4 (1 to 13)", errors[0])
        _, errors = check(base + "password = sécret123\n", "pi")
        self.assertIn("no accented letters", errors[0])

    def test_dhcp_pool_rules(self):
        base = ("[Services]\nap_wifi = builtin\ndhcp_server = builtin\nftp_server = builtin\n[AccessPoint]\n"
                "password = secret123\n[Network]\nserver_address = 10.1.2.1\n[DHCP]\n")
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


if __name__ == "__main__":
    unittest.main()
