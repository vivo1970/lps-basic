"""One player at a time.

A second copy (for example started by hand over SSH while the service lps-basic runs) would fight the first one for
the screen and the FTP port. The lock is an flock on a small file, released by the system when the process ends,
also after a crash. The settings check (--check) and the other services do not take it.
"""

import os
import tempfile
import time

try:
    import fcntl
except ImportError:         # Windows: the Windows edition is the C# program, which has its own check
    fcntl = None

LOCK_NAME = "lps-basic.lock"
_held = None                # (path, file descriptor) while this process holds the lock


def lock_dir():
    """/run/lock (shared by all users, emptied at boot), otherwise the temporary folder."""
    d = "/run/lock"
    if os.path.isdir(d) and os.access(d, os.W_OK | os.X_OK):
        return d
    return tempfile.gettempdir()


def _open(path):
    # read-only is enough for flock, and works on a file created by another user (sticky /run/lock, /tmp)
    for _ in range(3):
        try:
            return os.open(path, os.O_RDONLY)
        except FileNotFoundError:
            pass
        try:
            fd = os.open(path, os.O_RDWR | os.O_CREAT | os.O_EXCL, 0o644)
            os.fchmod(fd, 0o644)
            return fd
        except FileExistsError:
            continue        # created by another copy at the same moment: open it
    return os.open(path, os.O_RDONLY)


def acquire(wait_s=10.0, directory=None):
    """True when this process may run the player. Waits up to wait_s so that a restart (the old copy still
    closing) works."""
    global _held
    if fcntl is None:
        return True
    path = os.path.join(directory or lock_dir(), LOCK_NAME)
    if _held is not None and _held[0] == path:
        return True
    try:
        fd = _open(path)
    except OSError:
        return True         # no place for a lock file: better to run than to refuse
    deadline = time.monotonic() + wait_s
    while True:
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            _held = (path, fd)
            return True
        except OSError:
            if time.monotonic() >= deadline:
                os.close(fd)
                return False
            time.sleep(0.25)


def release():
    global _held
    if _held is not None:
        try:
            os.close(_held[1])      # closing the file releases the flock
        except OSError:
            pass
        _held = None


def lock_path():
    return os.path.join(lock_dir(), LOCK_NAME)
