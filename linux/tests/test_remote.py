import datetime
import os
import shutil
import tempfile
import time
import unittest

from lpsbasic import config as C
from lpsbasic import remote
from lpsbasic.ftp import FtpService
from lpsbasic.remote import RemoteSource, parse_list_line, parse_mlsd_modify

from .test_images import jpeg
from .test_network import free_port


def utc(seconds):
    return datetime.datetime.fromtimestamp(seconds, datetime.timezone.utc).replace(tzinfo=None)


class ParseTest(unittest.TestCase):
    def test_unix_list_lines(self):
        now = datetime.datetime(2026, 12, 28, 12, 0)
        e = parse_list_line("-rw-r--r--   1 vivo     everyone  5979434 Dec  6 01:13 _Z521554.JPG", now)
        self.assertEqual(e[:3], ("_Z521554.JPG", False, 5979434))
        self.assertEqual(utc(e[3]), datetime.datetime(2026, 12, 6, 1, 13))
        e = parse_list_line("drwxrwxrwx   3 0        0            4096 Dec  6 01:00 @Recycle", now)
        self.assertEqual(e[:2], ("@Recycle", True))
        e = parse_list_line("-rw-r--r-- 1 lps lps        12345 Mar 02  2024 old photo.jpg", now)
        self.assertEqual(e[:3], ("old photo.jpg", False, 12345))
        self.assertEqual(utc(e[3]).year, 2024)
        e = parse_list_line("-rw-r--r-- 1 owner 77 Dec 31 23:59 a.jpg", datetime.datetime(2027, 1, 1, 0, 5))
        self.assertEqual(utc(e[3]).year, 2026)   # last year's December
        self.assertIsNone(parse_list_line("lrwxrwxrwx 1 a b 4 Dec  6 01:00 link -> x.jpg", now))
        self.assertIsNone(parse_list_line("total 24", now))

    def test_dos_list_lines(self):
        e = parse_list_line("12-06-26  01:15PM              5781719 DSC_0001.JPG")
        self.assertEqual(e[:3], ("DSC_0001.JPG", False, 5781719))
        self.assertEqual(utc(e[3]), datetime.datetime(2026, 12, 6, 13, 15))
        self.assertEqual(parse_list_line("12-06-2026  09:00       <DIR>          Z8")[:2], ("Z8", True))

    def test_mlsd_modify(self):
        self.assertEqual(parse_mlsd_modify("20261206001539"),
                         (datetime.datetime(2026, 12, 6, 0, 15, 39) - datetime.datetime(1970, 1, 1)).total_seconds())
        self.assertAlmostEqual(parse_mlsd_modify("20261206001539.250") % 1, 0.25)
        self.assertEqual(parse_mlsd_modify("bad"), 0.0)

    def test_skipped_folders(self):
        for name in ("@Recycle", "#recycle", ".hidden", "@eaDir"):
            self.assertTrue(remote.skipped_folder(name), name)
        self.assertFalse(remote.skipped_folder("DCIM"))


class RemoteSourceTest(unittest.TestCase):
    """A local FTP server plays the NAS; files written into its folder play the camera's uploads."""

    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.share = os.path.join(self.root, "share")
        self.cache = os.path.join(self.root, "cache")
        os.makedirs(self.share)
        self.port = free_port()
        self.srv = FtpService("127.0.0.1", self.port, "nas", "secret", 52100, 52150, self.share, None, None)
        self.srv.start()
        self.t0 = time.time() - 3600
        self.sources = []

    def tearDown(self):
        for s in self.sources:
            s.stop()
        self.srv.stop()
        shutil.rmtree(self.root, ignore_errors=True)

    def source(self, mlsd=True, **kw):
        c = C.Config()
        c.remote_host, c.remote_port, c.remote_path = "127.0.0.1", self.port, kw.pop("path", "/")
        c.remote_user, c.remote_password = "nas", kw.pop("password", "secret")
        c.poll_interval_seconds = 0.5
        for k, v in kw.items():
            setattr(c, k, v)
        s = RemoteSource(c, self.cache, on_downloaded=self.downloaded.append)
        s.prepare_cache()
        self.sources.append(s)
        s._connect()
        if not mlsd:
            s._mlsd = False   # as with a server without MLSD: the LIST answer is read
        return s

    downloaded = None

    def put(self, rel, data, minutes):
        """A photo on the "NAS", modified 'minutes' after the start of the test (LIST shows minutes only)."""
        p = os.path.join(self.share, *rel.split("/"))
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "wb") as f:
            f.write(data)
        t = self.t0 + 60 * minutes
        os.utime(p, (t, t))
        return p

    def run_both(self, test):
        for mlsd in (True, False):
            with self.subTest(mlsd=mlsd):
                self.tearDown()
                self.setUp()
                self.downloaded = []
                test(mlsd)

    def test_baseline_then_newest_of_a_burst(self):
        def t(mlsd):
            self.put("old.jpg", jpeg(), 1)
            s = self.source(mlsd)
            self.assertIsNone(s.poll())                      # photos already there are ignored
            self.put("a.jpg", jpeg(color=(1, 2, 3)), 2)
            newest = jpeg(color=(9, 9, 9))
            self.put("b.jpg", newest, 3)
            path = s.poll()
            self.assertEqual(os.path.basename(path), "b.jpg")
            with open(path, "rb") as f:
                self.assertEqual(f.read(), newest)
            self.assertEqual(self.downloaded, [path])
            self.assertIsNone(s.poll())                      # a.jpg was superseded
            self.assertEqual(sorted(os.listdir(self.cache)), ["b.jpg"])
            self.put("a.jpg", jpeg(color=(4, 4, 4)), 4)       # changed on the server: shown again
            self.assertEqual(os.path.basename(s.poll()), "a.jpg")
            self.assertEqual(s.status_lines()[0][:30], "Photos from the FTP server ftp")
        self.run_both(t)

    def test_incomplete_upload_waits(self):
        def t(mlsd):
            s = self.source(mlsd)
            s.poll()
            full = jpeg(1200, 800)
            self.put("c.jpg", jpeg(), 2)
            self.put("d.jpg", full[: len(full) // 2], 3)    # still being uploaded to the NAS
            self.assertEqual(os.path.basename(s.poll()), "c.jpg")    # the newest complete one meanwhile
            self.assertIsNone(s.poll())
            self.put("d.jpg", full, 4)
            self.assertEqual(os.path.basename(s.poll()), "d.jpg")
            self.put("e.jpg", b"not a photo at all", 5)
            self.assertIsNone(s.poll())
            self.assertIsNone(s.poll())
        self.run_both(t)

    def test_show_existing_and_subfolders(self):
        def t(mlsd):
            self.put("DCIM/100/x.jpg", jpeg(), 2)
            self.put("@Recycle/y.jpg", jpeg(), 5)            # the NAS recycle bin is not looked at
            self.put("z.jpg", jpeg(), 1)
            s = self.source(mlsd, include_subfolders=True, show_existing_at_start=True)
            self.assertEqual(os.path.basename(s.poll()), "x.jpg")
            s2 = self.source(mlsd, path="/DCIM/100", show_existing_at_start=True)
            self.assertEqual(os.path.basename(s2.poll()), "x.jpg")
        self.run_both(t)

    def test_cache_keeps_the_newest(self):
        old = remote.KEEP_IN_CACHE
        remote.KEEP_IN_CACHE = 2
        try:
            self.downloaded = []
            s = self.source()
            s.poll()
            for i in range(4):
                self.put("p%d.jpg" % i, jpeg(), 2 + i)
                s.poll()
                os.utime(os.path.join(self.cache, "p%d.jpg" % i), (self.t0 + i, self.t0 + i))
            self.assertEqual(sorted(os.listdir(self.cache)), ["p2.jpg", "p3.jpg"])
        finally:
            remote.KEEP_IN_CACHE = old

    def test_login_and_folder_problems(self):
        self.downloaded = []
        with self.assertRaises(remote.LoginRefused) as ctx:
            self.source(password="wrong")
        self.assertIn("login refused for user 'nas'", str(ctx.exception))
        with self.assertRaises(remote.FolderNotFound) as ctx:
            self.source(path="/missing")
        self.assertIn("folder /missing not found", str(ctx.exception))
        self.assertIn("connection refused", remote.describe_error(ConnectionRefusedError(), 21))

    def test_thread_reports_and_recovers(self):
        self.downloaded = []
        c = C.Config()
        c.remote_host, c.remote_port, c.remote_path = "127.0.0.1", self.port, "/"
        c.remote_user, c.remote_password = "nas", "secret"
        c.poll_interval_seconds = 0.5
        s = RemoteSource(c, self.cache, on_downloaded=self.downloaded.append)
        s.prepare_cache()
        self.sources.append(s)
        s.start()
        for _ in range(100):
            if "connected" in s.status_lines()[0]:
                break
            time.sleep(0.05)
        self.assertIn("connected, 0 photos in the folder", s.status_lines()[0])
        self.assertEqual(s.problems(), [])
        self.put("live.jpg", jpeg(), 10)
        for _ in range(100):
            if self.downloaded:
                break
            time.sleep(0.05)
        self.assertEqual([os.path.basename(p) for p in self.downloaded], ["live.jpg"])
        t0 = time.monotonic()
        s.stop()
        self.assertLess(time.monotonic() - t0, 3)


if __name__ == "__main__":
    unittest.main()
