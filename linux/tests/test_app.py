"""The whole program without a real screen (SDL dummy video driver)."""

import io
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest

os.environ["SDL_VIDEODRIVER"] = "dummy"
os.environ["PYGAME_HIDE_SUPPORT_PROMPT"] = "1"

from PIL import Image  # noqa: E402

from lpsbasic import app  # noqa: E402

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def run_program(args, env_extra=None, timeout=60):
    env = dict(os.environ, LPS_BASIC_PLATFORM="linux", **(env_extra or {}))
    return subprocess.run([sys.executable, "-m", "lpsbasic"] + args, cwd=HERE, env=env, capture_output=True,
                          text=True, timeout=timeout)


class CheckModeTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def test_check(self):
        p = os.path.join(self.dir, "lps-basic.ini")
        with open(p, "w") as f:
            f.write("[Services]\nftp_server = builtin\n[Transition]\ntipe = CUT\n")
        r = run_program([p, "--check"])
        self.assertEqual(r.returncode, 1)
        self.assertIn("Line 4: unknown setting 'tipe' in [Transition] (did you mean type?).", r.stdout)
        with open(p, "w") as f:
            f.write("[Services]\nftp_server = builtin\n")
        r = run_program([p, "--check"])
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertEqual(run_program([os.path.join(self.dir, "none.ini"), "--check"]).returncode, 2)


class SessionTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.photos = os.path.join(self.dir, "photos")
        os.mkdir(self.photos)
        self.ini = os.path.join(self.dir, "lps-basic.ini")

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def write_ini(self, extra="", source=""):
        with open(self.ini, "w") as f:
            f.write("[Source]\nlocation = %s\n" % self.photos + source + "[Display]\nfullscreen = false\nwindow_width = 1280\nwindow_height = 720\n"
                    "[Services]\nftp_server = external\n[Transition]\ntype = FADE\nduration_ms = 200\n"
                    "[Logging]\nlog_file = false\n%s" % extra)

    def test_photo_is_shown(self):
        # also when the program starts slowly and the photo is already there before it looks at the folder
        self.write_ini(source="show_existing_at_start = true\n")
        shot = os.path.join(self.dir, "shot.png")

        def drop():
            time.sleep(1.5)
            Image.new("RGB", (1600, 900), (20, 200, 40)).save(os.path.join(self.photos, "IMG_1.jpg"), quality=90)

        threading.Thread(target=drop, daemon=True).start()
        r = run_program([self.ini, "--exit-after", "5"], {"LPS_BASIC_SCREENSHOT": shot})
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("Showing IMG_1.jpg (1600x900", r.stdout)
        self.assertIn("GPU drawing", r.stdout)
        self.assertIn("Transition FADE:", r.stdout)
        px = Image.open(shot).convert("RGB").getpixel((320, 180))
        self.assertTrue(px[1] > 150 and px[0] < 80, px)

    def test_software_drawing_and_slide(self):
        self.write_ini()
        with open(self.ini) as f:
            text = f.read().replace("type = FADE", "type = SLIDE_LEFT")
        with open(self.ini, "w") as f:
            f.write(text)
        shot = os.path.join(self.dir, "shot.png")

        def drop():
            time.sleep(1.5)
            Image.new("RGB", (800, 800), (240, 240, 20)).save(os.path.join(self.photos, "sq.jpg"), quality=90)

        threading.Thread(target=drop, daemon=True).start()
        r = run_program([self.ini, "--exit-after", "5"], {"LPS_BASIC_SCREENSHOT": shot, "LPS_BASIC_RENDERER": "software"})
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("software drawing", r.stdout)
        self.assertIn("Transition SLIDE_LEFT:", r.stdout)
        img = Image.open(shot).convert("RGB")
        self.assertEqual(img.getpixel((20, 180)), (0, 0, 0))           # square photo: black side bars
        px = img.getpixel((320, 180))
        self.assertTrue(px[0] > 200 and px[2] < 80, px)

    def test_errors_are_shown_and_fixed_file_starts(self):
        self.write_ini("[Display]\nfullscreen = maybe\n")  # repeated section and a wrong value

        def fix():
            time.sleep(2.5)
            self.write_ini()

        threading.Thread(target=fix, daemon=True).start()
        r = run_program([self.ini, "--exit-after", "7"])
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("ERROR Settings: Line ", r.stdout)
        self.assertIn("Settings file changed: starting again.", r.stdout)
        self.assertIn("Watcher started.", r.stdout)

    def test_default_file_is_created(self):
        p = os.path.join(self.dir, "new", "lps-basic.ini")
        r = run_program([p, "--exit-after", "2"], {"HOME": self.dir, "USERPROFILE": self.dir})
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertTrue(os.path.isfile(p))
        self.assertIn("Settings file created", r.stdout)


class PathsTest(unittest.TestCase):
    def test_default_config_paths(self):
        os.environ.pop("LPS_BASIC_CONFIG", None)
        self.assertTrue(app.default_config_path("linux").endswith(os.path.join(".config", "lps-basic", "lps-basic.ini")))
        self.assertTrue(app.default_config_path("windows").endswith("lps-basic.ini"))


if __name__ == "__main__":
    unittest.main()
