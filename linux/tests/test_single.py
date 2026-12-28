import os
import shutil
import subprocess
import sys
import tempfile
import unittest

from lpsbasic import single


@unittest.skipIf(single.fcntl is None, "flock is only available on Linux / macOS")
class SingleInstanceTest(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()

    def tearDown(self):
        single.release()
        shutil.rmtree(self.dir, ignore_errors=True)

    def other_copy(self, wait_s):
        """Exit code of another process asking for the same lock: 0 = got it, 1 = refused."""
        code = ("import sys; from lpsbasic import single; "
                "sys.exit(0 if single.acquire(%r, %r) else 1)" % (wait_s, self.dir))
        root = os.path.dirname(os.path.dirname(os.path.abspath(single.__file__)))
        return subprocess.run([sys.executable, "-c", code], cwd=root, timeout=30).returncode

    def test_second_copy_is_refused(self):
        self.assertTrue(single.acquire(0, self.dir))
        self.assertTrue(single.acquire(0, self.dir))        # the same process may ask again
        self.assertEqual(self.other_copy(0.5), 1)
        single.release()
        self.assertEqual(self.other_copy(0.5), 0)            # free again once the first copy ends

    def test_lock_is_released_when_the_holder_ends(self):
        self.assertEqual(self.other_copy(0), 0)
        self.assertEqual(self.other_copy(0), 0)


if __name__ == "__main__":
    unittest.main()
