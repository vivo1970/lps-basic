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
        cfg.window_width, cfg.window_height = 800, 480
        cfg.screen_rotation = rotation
        with mock.patch.dict(os.environ, {"LPS_BASIC_RENDERER": "software"}):
            d = Display(cfg, "test", [])
        self.addCleanup(d.close)
        qr = [[(x + y) % 2 == 0 for x in range(21)] for y in range(21)]
        d.set_text([("Live Photo Show Basic", "title"), ("Waiting for the first photo", "")], [(qr, "Settings")])
        return d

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
        self.assertEqual(d.canvas.stage, (480, 800))
        d.draw()


if __name__ == "__main__":
    unittest.main()
