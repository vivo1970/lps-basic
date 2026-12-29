"""Movement of the start screen against burn-in (motion.py, display.py)."""

import os
import unittest
from unittest import mock

os.environ["SDL_VIDEODRIVER"] = "dummy"
os.environ["PYGAME_HIDE_SUPPORT_PROMPT"] = "1"

from lpsbasic import motion  # noqa: E402
from lpsbasic.config import Config  # noqa: E402

SEG = motion.PAUSE_S + motion.MOVE_S
SWEEP = SEG * motion.STEPS


class MotionTest(unittest.TestCase):
    def test_logo_starts_in_the_middle_and_crosses_without_stopping(self):
        self.assertAlmostEqual(motion.logo_x(0, 1000, 200), 400)
        xs = [motion.logo_x(t / 10.0, 1000, 200) for t in range(0, int(motion.LOGO_CROSS_S * 10))]
        jumps = [b - a for a, b in zip(xs, xs[1:])]
        self.assertTrue(all(j > 0 for j in jumps if j > -600), "moves right all the time")
        self.assertEqual(sum(1 for j in jumps if j < 0), 1, "comes back on the left once per crossing")
        self.assertGreaterEqual(min(xs), -200)
        self.assertLessEqual(max(xs), 1000)
        self.assertAlmostEqual(motion.logo_x(motion.LOGO_CROSS_S, 1000, 200), 400)

    def test_vertical_steps_pauses_and_ends(self):
        f = motion.vertical_fraction
        self.assertAlmostEqual(f(0), 0.5)                        # the middle at the start
        self.assertAlmostEqual(f(motion.PAUSE_S - 0.1), 0.5)     # first a pause
        self.assertAlmostEqual(f(SEG), 0.75)                     # one step on
        self.assertAlmostEqual(f(SEG + motion.PAUSE_S / 2), 0.75)
        self.assertAlmostEqual(f(2 * SEG), 1.0)                  # the end of its space
        self.assertAlmostEqual(f(2 * SEG + SWEEP), 0.0)          # the other end
        self.assertAlmostEqual(f(2 * SWEEP), 0.5)                # and round again
        values = [f(t / 4.0) for t in range(int(2 * SWEEP * 4))]
        self.assertTrue(all(0.0 <= v <= 1.0 for v in values))
        steps = [abs(b - a) for a, b in zip(values, values[1:])]
        self.assertLess(max(steps), 0.1, "no jumps")

    def test_offset(self):
        self.assertEqual(motion.offset(0.0, 500, 200), 0)
        self.assertEqual(motion.offset(1.0, 500, 200), 300)
        self.assertEqual(motion.offset(1.0, 500, 700), -200)    # taller than its space: it scrolls


class StartScreenTest(unittest.TestCase):
    def make(self, rotation=0):
        from lpsbasic.display import Display
        cfg = Config()
        cfg.fullscreen = False
        cfg.window_width, cfg.window_height = 1280, 720
        cfg.screen_rotation = rotation
        with mock.patch.dict(os.environ, {"LPS_BASIC_RENDERER": "software"}):
            d = Display(cfg, "test", [])
        self.addCleanup(d.close)
        qr = [[(x + y) % 2 == 0 for x in range(21)] for y in range(21)]
        d.set_text([("Live Photo Show Basic", "title"), ("Waiting for the first photo", "")],
                   [("settings", "Settings", [(qr, "Wi-Fi LPS-Basic")])])
        return d

    def test_three_cards_never_cover_the_text(self):
        from lpsbasic.display import Display
        from lpsbasic import startqr
        for size in ((1280, 720), (1920, 1080), (720, 1280), (1080, 1920)):
            cfg = Config()
            cfg.fullscreen = False
            cfg.window_width, cfg.window_height = size
            with mock.patch.dict(os.environ, {"LPS_BASIC_RENDERER": "software"}):
                d = Display(cfg, "test", [])
            self.addCleanup(d.close)
            cards = [startqr.card(startqr.WIFI, [(startqr.wifi_text("LPS-Basic", "password1"), "LPS-Basic")]),
                     startqr.card(startqr.SEND, [(startqr.ftp_text("192.168.50.1", 21, "camera", "camera"), "192.168.50.1")]),
                     startqr.card(startqr.SETTINGS, [("http://192.168.50.1", "Wi-Fi LPS-Basic"), ("http://192.168.1.206", "192.168.1.206")])]
            lines = [("Live Photo Show Basic 0.4.0   -   pi", "title"), ("Waiting for the first photo", "status"),
                     ("Wi-Fi network for the camera:  LPS-Basic   Password: password1", "status"),
                     ("Camera FTP settings:  server 192.168.50.1   port 21   user camera   password camera", "status")]
            d.set_text(lines, cards)
            self.assertEqual([p[1] for p in d.overlay], ["logo", "text", "qr"])
            sw, sh = d.canvas.stage
            text, row = d.overlay[1], d.overlay[2]
            self.assertLessEqual(row[4], sw, size)                          # the row fits the width
            for t in range(0, int(2 * SWEEP), 2):
                pos = d.start_positions(t)
                self.assertLessEqual(pos[1][1] + text[5], pos[2][1] + 1, (size, t))   # text above the cards
                self.assertLessEqual(pos[2][1] + row[5], sh + 1, (size, t))
            d.draw()

    def test_text_taller_than_its_band_is_cut_to_it(self):
        from lpsbasic.display import Display
        from lpsbasic import startqr
        for rotation in (0, 90, 180, 270):
            cfg = Config()
            cfg.fullscreen = False
            cfg.window_width, cfg.window_height = (720, 1280) if rotation in (0, 180) else (1280, 720)
            cfg.screen_rotation = rotation
            with mock.patch.dict(os.environ, {"LPS_BASIC_RENDERER": "software"}):
                d = Display(cfg, "test", [])
            self.addCleanup(d.close)
            cards = [startqr.card(startqr.WIFI, [(startqr.wifi_text("LPS-Basic", "password1"), "LPS-Basic")]),
                     startqr.card(startqr.SEND, [(startqr.ftp_text("192.168.50.1", 21, "camera", "camera"), "192.168.50.1")])]
            lines = [("A long line of the start screen number %d that wraps on a narrow screen, with more words to make it wrap" % i, "status") for i in range(24)]
            d.set_text(lines, cards)
            text, row = d.overlay[1], d.overlay[2]
            self.assertGreater(text[5], text[7], rotation)                  # taller than its band: it scrolls
            drawn = []
            real = d.backend.draw
            d.backend.draw = lambda img, x, y, alpha=255, src=None: (drawn.append((img, x, y, src)), real(img, x, y, alpha, src))
            for t in (0, SWEEP / 3, SWEEP / 2, SWEEP):
                drawn.clear()
                with mock.patch("lpsbasic.display.time.monotonic", return_value=(d._motion_t0 or 0) + t):
                    d.dirty = True
                    d.draw()
                cut = [e for e in drawn if e[0] is text[0]]
                self.assertEqual(len(cut), 1, (rotation, t))
                _img, x, y, src = cut[0]
                self.assertIsNotNone(src)
                band = text[7]
                self.assertEqual(src[3] if rotation in (0, 180) else src[2], band, (rotation, t))
                # on the screen: inside the band, never over the logo or the QR codes
                sw, sh = d.canvas.stage
                if rotation == 0:
                    self.assertEqual((y, src[3]), (text[6], band))
                elif rotation == 180:
                    self.assertEqual(y, sh - text[6] - band)
                elif rotation == 90:
                    self.assertEqual(x, sh - text[6] - band)
                else:
                    self.assertEqual(x, text[6])

    def test_long_text_on_a_wide_screen_beside_the_cards(self):
        from lpsbasic.display import Display
        from lpsbasic import startqr
        cfg = Config()
        cfg.fullscreen = False
        cfg.window_width, cfg.window_height = 1280, 720
        with mock.patch.dict(os.environ, {"LPS_BASIC_RENDERER": "software"}):
            d = Display(cfg, "test", [])
        self.addCleanup(d.close)
        cards = [startqr.card(startqr.SEND, [(startqr.ftp_text("192.168.1.212", 21, "camera", "camera"), "192.168.1.212"),
                                             (startqr.ftp_text("192.168.60.1", 21, "camera", "camera"), "192.168.60.1")]),
                 startqr.card(startqr.SETTINGS, [("http://192.168.1.212", "192.168.1.212"), ("http://192.168.60.1", "192.168.60.1")])]
        lines = [("Status line number %d of a long start screen text" % i, "status") for i in range(11)]
        d.set_text(lines, cards)
        text, row = d.overlay[1], d.overlay[2]
        self.assertLess(text[2] + text[4], row[2], "the text on the left, the cards on the right")
        for t in range(0, int(2 * SWEEP), 2):
            pos = d.start_positions(t)
            self.assertGreaterEqual(pos[1][1], text[6] - 1, t)                      # the whole text in its band
            self.assertLessEqual(pos[1][1] + text[5], text[6] + text[7] + 1, t)
            self.assertLessEqual(pos[2][1] + row[5], 720 + 1, t)
        d.set_text(lines[:3], cards)                                                # a short text: below it
        self.assertEqual(d.overlay[1][2], 0)
        self.assertGreater(d.overlay[2][6], d.overlay[1][6])

    def test_parts_move_in_opposite_directions(self):
        d = self.make()
        self.assertTrue(d.moving)
        kinds = [p[1] for p in d.overlay]
        self.assertEqual(kinds, ["logo", "text", "qr"])
        start = d.start_positions(0)
        down = d.start_positions(2 * SEG)
        self.assertNotEqual(start[0][0], d.start_positions(5)[0][0])         # logo: x moves
        self.assertEqual(start[0][1], d.start_positions(5)[0][1])            # in its band
        self.assertGreater(down[1][1], start[1][1])                          # text down
        self.assertLess(down[2][1], start[2][1])                             # QR code up
        sw, sh = d.canvas.stage
        for t in range(0, int(2 * SWEEP), 3):
            for part, (x, y) in zip(d.overlay, d.start_positions(t)):
                w, h = part[4], part[5]
                if part[1] != "logo":
                    self.assertGreaterEqual(y, part[6] - 1)
                    self.assertLessEqual(y + h, sh + 1)
        self.assertGreater(start[1][1], start[0][1])                         # text below the logo band
        d.draw()
        self.assertTrue(d.draw() is False and d.moving)                      # drawn again every frame

    def test_photo_stops_it(self):
        d = self.make()
        d.present(d.to_image(__import__("PIL.Image", fromlist=["Image"]).new("RGB", d.backend.size)))
        self.assertFalse(d.moving)

    def test_turned_screen(self):
        from lpsbasic.display import _to_screen
        self.assertEqual(_to_screen(10, 20, 30, 40, 800, 480, 0), (10, 20))
        self.assertEqual(_to_screen(10, 20, 30, 40, 480, 800, 90), (800 - 20 - 40, 10))
        self.assertEqual(_to_screen(10, 20, 30, 40, 800, 480, 180), (800 - 10 - 30, 480 - 20 - 40))
        self.assertEqual(_to_screen(10, 20, 30, 40, 480, 800, 270), (20, 480 - 10 - 30))
        d = self.make(rotation=90)
        self.assertEqual(d.canvas.stage, (720, 1280))
        d.draw()

    def test_layout_in_proportion_to_the_short_side(self):
        from lpsbasic.display import Display
        sizes = {}
        for size in ((1280, 720), (720, 1280), (1920, 1080), (3840, 2160)):
            cfg = Config()
            cfg.fullscreen = False
            cfg.window_width, cfg.window_height = size
            warnings = []
            with mock.patch.dict(os.environ, {"LPS_BASIC_RENDERER": "software"}):
                d = Display(cfg, "test", warnings)
            self.addCleanup(d.close)
            sizes[size] = d.font_size
            self.assertEqual(warnings, [], size)
        self.assertEqual(sizes[(1280, 720)], sizes[(720, 1280)])               # the same turned
        self.assertEqual(sizes[(1920, 1080)], 30)
        self.assertEqual(sizes[(3840, 2160)], 2 * sizes[(1920, 1080)])

    def test_small_screen_notice(self):
        from lpsbasic.display import Display
        cfg = Config()
        cfg.fullscreen = False
        cfg.window_width, cfg.window_height = 800, 480     # a test window: the settings file asks at least 720
        warnings = []
        with mock.patch.dict(os.environ, {"LPS_BASIC_RENDERER": "software"}):
            d = Display(cfg, "test", warnings)
        self.addCleanup(d.close)
        self.assertEqual(len(warnings), 1)
        self.assertIn("800 x 480", warnings[0])
        self.assertIn("at least 720 pixels on the short side", warnings[0])


if __name__ == "__main__":
    unittest.main()
