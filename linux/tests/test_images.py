import io
import os
import shutil
import tempfile
import time
import unittest

from PIL import Image

from lpsbasic import config as C
from lpsbasic import imaging, validation
from lpsbasic.watcher import Watcher


def jpeg(w=640, h=480, color=(200, 30, 30), orientation=None, quality=85, mark_right=False):
    img = Image.new("RGB", (w, h), color)
    if mark_right:  # yellow band along the right edge of the stored image
        img.paste((230, 200, 40), (w - w // 10, 0, w, h))
    buf = io.BytesIO()
    kw = {}
    if orientation:
        exif = Image.Exif()
        exif[0x0112] = orientation
        kw["exif"] = exif
    img.save(buf, "JPEG", quality=quality, **kw)
    return buf.getvalue()


def cfg(**kw):
    c = C.Config()
    c.stability_ms = 0
    for k, v in kw.items():
        setattr(c, k, v)
    return c


class ValidationTest(unittest.TestCase):
    def test_complete_and_truncated(self):
        d = jpeg(800, 600, orientation=6)
        r = validation.validate(d)
        self.assertEqual(r.verdict, validation.OK)
        self.assertEqual(validation.exif_orientation(d, r.exif_tiff_offset), 6)
        for cut in (10, 200, len(d) // 2, len(d) - 2, len(d) - 1):
            self.assertEqual(validation.validate(d[:cut]).verdict, validation.INCOMPLETE, cut)
        self.assertEqual(validation.validate(d + b"trailing data").verdict, validation.OK)

    def test_progressive_and_restart_markers(self):
        img = Image.effect_noise((500, 400), 60).convert("RGB")
        for kw in ({"progressive": True}, {"restart_marker_blocks": 1}):
            buf = io.BytesIO()
            img.save(buf, "JPEG", **kw)
            d = buf.getvalue()
            self.assertEqual(validation.validate(d).verdict, validation.OK, kw)
            self.assertEqual(validation.validate(d[:-2]).verdict, validation.INCOMPLETE, kw)

    def test_not_jpeg(self):
        self.assertEqual(validation.validate(b"\x00" * 100).verdict, validation.INVALID)
        heic = b"\x00\x00\x00\x18ftypheic" + b"\x00" * 100
        r = validation.validate(heic)
        self.assertEqual(r.verdict, validation.INVALID)
        self.assertIn("HEIC", r.reason)
        self.assertEqual(validation.validate(b"\xff\xd8\xff").verdict, validation.INCOMPLETE)

    def test_no_exif(self):
        d = jpeg()
        r = validation.validate(d)
        self.assertEqual(r.exif_tiff_offset, -1)
        self.assertEqual(validation.exif_orientation(d, -1), 1)


class DecodeTest(unittest.TestCase):
    def frame(self, data, orientation, c, screen=(1280, 720), rotation=0):
        canvas = imaging.Canvas(screen[0], screen[1], rotation)
        return imaging.decode(data, orientation, c, canvas).frame

    def test_jpeg_with_gain_map_shows_its_primary_image(self):
        # Ultra HDR / MPO: a normal JPEG, then a second JPEG (the gain map) after its EOI, listed in an MPF segment.
        # Shown as the normal (SDR) photo; a file whose gain map is still uploading is shown the same way.
        primary = Image.new("RGB", (1600, 1200), (200, 30, 30))
        gain_map = Image.new("RGB", (400, 300), (30, 30, 200))
        buf = io.BytesIO()
        primary.save(buf, "MPO", save_all=True, append_images=[gain_map], quality=85)
        data = buf.getvalue()
        self.assertIn(b"MPF\x00", data[:2000])
        second = data.index(b"\xff\xd8", 4)
        while data[second:second + 3] != b"\xff\xd8\xff" or data.rfind(b"\xff\xd9", 0, second) < 0:
            second = data.index(b"\xff\xd8", second + 2)
        for d in (data, data[:second + (len(data) - second) // 2]):
            r = validation.validate(d)
            self.assertEqual(r.verdict, validation.OK)
            f = self.frame(d, 1, cfg())
            self.assertGreater(f.getpixel((640, 360))[0], 150)   # the red primary image, not the blue map
            self.assertLess(f.getpixel((640, 360))[2], 80)

    def test_fit_landscape_and_portrait(self):
        f = self.frame(jpeg(4000, 3000), 1, cfg())
        self.assertEqual(f.size, (1280, 720))
        self.assertEqual(f.getpixel((640, 360))[0] > 150, True)  # photo in the centre
        self.assertEqual(f.getpixel((50, 360)), (0, 0, 0))      # 4:3 on 16:9: black side bars
        self.assertNotEqual(f.getpixel((170, 360)), (0, 0, 0))  # photo starts at x = 160

    def test_exif_6_turns_clockwise(self):
        f = self.frame(jpeg(3000, 2000, (40, 90, 160), orientation=6, mark_right=True), 6, cfg())
        # upright the photo is portrait: 720 high, 480 wide, centred; the stored right edge is now at the bottom
        self.assertEqual(f.getpixel((640, 700))[:2], f.getpixel((640, 715))[:2])
        r, g, b = f.getpixel((640, 710))
        self.assertTrue(r > 180 and g > 150 and b < 100, (r, g, b))
        r, g, b = f.getpixel((640, 10))
        self.assertTrue(b > 120, (r, g, b))
        self.assertEqual(f.getpixel((300, 360)), (0, 0, 0))

    def test_exif_8_and_3(self):
        f = self.frame(jpeg(3000, 2000, (40, 90, 160), mark_right=True), 8, cfg())
        r, g, b = f.getpixel((640, 10))           # orientation 8: stored right edge goes to the top
        self.assertTrue(r > 180 and b < 100, (r, g, b))
        f = self.frame(jpeg(3000, 2000, (40, 90, 160), mark_right=True), 3, cfg())
        r, g, b = f.getpixel((150, 360))          # orientation 3: right edge goes to the left (photo x 100-1180)
        self.assertTrue(r > 180 and b < 100, (r, g, b))

    def test_screen_rotation_and_match(self):
        # screen turned: stage is 720x1280 (portrait); frame is still screen-sized
        f = self.frame(jpeg(3000, 2000, (40, 90, 160), mark_right=True), 1, cfg(), rotation=90)
        self.assertEqual(f.size, (1280, 720))
        # landscape photo on a portrait stage: 720 wide, 480 high, centred; turned clockwise for the screen
        self.assertEqual(f.getpixel((100, 360)), (0, 0, 0))    # stage bottom (empty) -> screen left
        r, g, b = f.getpixel((640, 700))          # stage right edge -> screen bottom
        self.assertTrue(r > 180 and b < 100, (r, g, b))
        f = self.frame(jpeg(2000, 3000), 1, cfg(match_screen_orientation=True))
        self.assertNotEqual(f.getpixel((100, 360)), (0, 0, 0))  # portrait photo turned to fill a landscape screen

    def test_small_photo_is_enlarged_and_megapixel_limit(self):
        f = self.frame(jpeg(320, 180), 1, cfg())
        self.assertNotEqual(f.getpixel((5, 5)), (0, 0, 0))
        with self.assertRaises(Exception):
            self.frame(jpeg(4000, 3000), 1, cfg(max_megapixels=10))

    def test_background_color(self):
        f = self.frame(jpeg(1000, 1000), 1, cfg(background_color=(10, 20, 30)))
        self.assertEqual(f.getpixel((5, 5)), (10, 20, 30))


class WatcherTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.shown = []

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def make(self, **kw):
        c = cfg(source_folder=self.dir, **kw)
        w = Watcher(c, lambda: imaging.Canvas(640, 360, 0), lambda img: self.shown.append(img.name))
        return w

    def write(self, name, data, age=0):
        p = os.path.join(self.dir, name)
        with open(p, "wb") as f:
            f.write(data)
        if age:
            t = time.time() - age
            os.utime(p, (t, t))
        return p

    def test_baseline_then_newest(self):
        self.write("old.jpg", jpeg())
        w = self.make()
        self.assertFalse(w.tick())         # baseline
        self.assertFalse(w.tick())
        self.write("a.jpg", jpeg(), age=20)
        self.write("b.JPG", jpeg(), age=10)
        self.write("notes.txt", b"x")
        self.write(".hidden.jpg.1234.lps-part", jpeg())
        self.assertTrue(w.tick())
        self.assertEqual(self.shown, ["b.JPG"])
        w.signal_idle()
        self.assertFalse(w.tick())         # a.jpg was superseded
        self.assertEqual(self.shown, ["b.JPG"])

    def test_show_existing_and_changed_file(self):
        p = self.write("x.jpg", jpeg())
        w = self.make(show_existing_at_start=True)
        self.assertTrue(w.tick())
        w.signal_idle()
        self.write("x.jpg", jpeg(320, 200))
        os.utime(p, (time.time() + 5, time.time() + 5))
        self.assertTrue(w.tick())
        self.assertEqual(self.shown, ["x.jpg", "x.jpg"])

    def test_incomplete_newest_falls_back_and_retries(self):
        w = self.make()
        w.tick()
        full = jpeg()
        self.write("one.jpg", full, age=10)
        self.write("two.jpg", full[: len(full) // 2])
        self.assertTrue(w.tick())
        self.assertEqual(self.shown, ["one.jpg"])
        w.signal_idle()
        self.write("two.jpg", full)
        self.assertTrue(w.tick())
        self.assertEqual(self.shown, ["one.jpg", "two.jpg"])

    def test_gives_up_on_incomplete_and_rejects_corrupt(self):
        w = self.make()
        w.tick()
        full = jpeg()
        self.write("cut.jpg", full[:300])
        self.write("bad.jpg", b"\xff\xd8" + b"\x00" * 500, age=5)
        clock = [1000.0]
        w.clock = lambda: clock[0]
        self.assertFalse(w.tick())
        clock[0] += 61
        self.assertFalse(w.tick())
        self.assertFalse(w.tick())  # both are now settled: nothing more to try
        self.assertEqual(self.shown, [])
        self.assertEqual(len(w._seen), 2)

    def test_missing_folder_status(self):
        statuses = []
        c = cfg(source_folder=os.path.join(self.dir, "missing"))
        w = Watcher(c, lambda: imaging.Canvas(640, 360, 0), lambda i: None, statuses.append)
        w.tick()
        self.assertTrue(statuses and "Source folder not available" in statuses[0])

    def test_subfolders(self):
        os.mkdir(os.path.join(self.dir, "sub"))
        w = self.make(include_subfolders=True)
        w.tick()
        self.write(os.path.join("sub", "deep.jpg"), jpeg())
        self.assertTrue(w.tick())
        self.assertEqual(self.shown, ["deep.jpg"])

    def test_subfolder_depth_and_hidden(self):
        deep8 = os.path.join(*"12345678")
        deep9 = os.path.join(deep8, "9")
        for d in (deep9, ".hidden"):
            os.makedirs(os.path.join(self.dir, d))
        w = self.make()                    # include_subfolders = true is the default
        w.tick()
        self.write(os.path.join(deep8, "b.jpg"), jpeg(), age=5)
        self.assertTrue(w.tick())
        self.assertEqual(self.shown, ["b.jpg"])
        w.signal_idle()
        self.write(os.path.join(deep9, "c.jpg"), jpeg())
        self.write(os.path.join(".hidden", "d.jpg"), jpeg())
        self.assertFalse(w.tick())         # 9 levels down and hidden folders are not watched
        self.assertEqual(self.shown, ["b.jpg"])

    def test_subfolders_off(self):
        os.mkdir(os.path.join(self.dir, "sub"))
        w = self.make(include_subfolders=False)
        w.tick()
        self.write(os.path.join("sub", "a.jpg"), jpeg())
        self.assertFalse(w.tick())
        self.write("top.jpg", jpeg())
        self.assertTrue(w.tick())
        self.assertEqual(self.shown, ["top.jpg"])


if __name__ == "__main__":
    unittest.main()
