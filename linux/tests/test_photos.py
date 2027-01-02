import json
import os
import shutil
import tempfile
import unittest
from unittest import mock

from lpsbasic import config as C
from lpsbasic import photos


class PhotosTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()

    def tearDown(self):
        shutil.rmtree(self.dir, ignore_errors=True)

    def touch(self, rel, n=100):
        p = os.path.join(self.dir, rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "wb") as f:
            f.write(b"x" * n)
        return p

    def test_folders(self):
        c = C.Config()
        c.builtin_ftp_server, c.source_folder = True, "/x/received"
        self.assertEqual(photos.folders(c), (["/x/received"], ""))
        c.source_folder = ""
        self.assertEqual(photos.folders(c)[0], [photos.default_photo_folder()])
        c.builtin_ftp_server, c.source_folder = False, "/srv/ftp"           # the folder of another FTP program
        self.assertEqual(photos.folders(c), (["/srv/ftp"], ""))
        c.source_folder = os.path.expanduser("~")                          # never a main folder
        self.assertEqual(photos.folders(c)[0], [])
        self.assertIn("a main folder", photos.folders(c)[1])
        c.source_folder = "/srv/ftp"
        c.remote_host = "192.168.1.10"
        with mock.patch("lpsbasic.remote.default_cache_folder", return_value="/cache"):
            self.assertEqual(photos.folders(c), (["/cache"], ""))

    def test_delete_only_photos_and_empty_subfolders(self):
        c = C.Config()
        c.builtin_ftp_server, c.source_folder = True, self.dir
        c.extensions = ["jpg", "xyz"]
        self.touch("a.jpg"); self.touch("b.xyz"); self.touch("c.cr3"); self.touch("readme.md")
        self.touch(os.path.join("sub", "deep", "d.jpg")); self.touch(os.path.join("keep", "e.txt"))
        self.assertEqual(photos.count(c)["count"], 4)
        r = photos.delete(c)
        self.assertEqual((r["deleted"], r["bytes"], r["failed"]), (4, 400, 0))
        self.assertEqual(sorted(os.listdir(self.dir)), ["keep", "readme.md"])

    def test_main_writes_result_file(self):
        ini = os.path.join(self.dir, "lps-basic.ini")
        folder = os.path.join(self.dir, "p")
        with open(ini, "w") as f:
            f.write("[Source]\nlocation = %s\n[Services]\nftp_server = builtin\n" % folder)
        os.makedirs(folder)
        self.touch(os.path.join("p", "x.jpg"), 2048)
        out = os.path.join(self.dir, "count.json")
        self.assertEqual(photos.main(["count", ini, out]), 0)
        with open(out) as f:
            r = json.load(f)
        self.assertEqual((r["count"], r["bytes"]), (1, 2048))
        self.assertIn("time", r)
        self.assertEqual(photos.main(["delete", ini, out]), 0)
        self.assertFalse(os.path.exists(os.path.join(folder, "x.jpg")))
        self.assertEqual(photos.main(["nonsense"]), 2)

    def test_size_text(self):
        self.assertEqual(photos.size_text(1), "1 KB")
        self.assertEqual(photos.size_text(5 * 1024 ** 2), "5.0 MB")
        self.assertEqual(photos.size_text(3 * 1024 ** 3 // 2), "1.5 GB")


if __name__ == "__main__":
    unittest.main()
