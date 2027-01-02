"""The photos stored by Live Photo Show Basic, and "Delete photos" of the settings page.

The folders of the photos shown:
  - ftp_server = builtin: the folder where the built-in FTP server stores the received photos;
  - ftp_server = external: the folder where the other FTP program stores them (the photo folder of [Source]);
  - location = ftp://...: the cache of the photos downloaded from the other FTP server.
Never a main folder (the root of a disk, or the home folder): there the photos may be the user's own. The page
shows the number of photos and the folder, and asks before deleting. Only photo files are deleted (the extensions of [Source] plus common photo and RAW types, and
temporary files of uploads that ended long ago), also in sub-folders; empty sub-folders are removed afterwards.
Other files are kept. Same rules as windows/src/Photos.cs and app/.../PhotoCleaner.kt.

On the Raspberry Pi the settings page runs in a locked-down service that cannot open the home folders, so it asks
systemd to run "python3 -m lpsbasic.photos count|delete|space <settings> <result.json>" as the player's user
(lps-basic-photos@.service, see setup-pi.sh) and reads the result file.
"""

import json
import os
import sys
import time

PHOTO_EXTENSIONS = {
    "jpg", "jpeg", "jpe", "heic", "heif", "hif", "png", "tif", "tiff", "webp",
    # RAW files that cameras often send together with the JPEG
    "nef", "nrw", "cr2", "cr3", "crw", "arw", "srf", "sr2", "raf", "rw2", "rwl", "orf", "dng", "pef", "srw",
    "x3f", "3fr", "iiq", "erf", "mos", "mrw", "kdc",
}
TEMP_SUFFIXES = (".lps-part", ".lps-upload")
TEMP_MIN_AGE_S = 120        # a temporary file this recent may still be an upload in progress
MAX_DEPTH = 8


def default_photo_folder():
    return os.path.join(os.path.expanduser("~"), "Pictures", "LPS-Basic")


def main_folder(folder):
    """Is the folder the root of a disk or the home folder? Delete photos never deletes there."""
    d = os.path.normcase(os.path.abspath(os.path.expanduser(folder)))
    return os.path.dirname(d) == d or d == os.path.normcase(os.path.abspath(os.path.expanduser("~")))


def folders(cfg):
    """(folders that hold the photos shown, note). The note explains why nothing can be deleted."""
    if cfg.remote_source:
        from .remote import default_cache_folder
        return [default_cache_folder()], ""
    folder = cfg.source_folder or default_photo_folder()
    if main_folder(folder):
        return [], ("The photo folder is %s, a main folder of this device: Live Photo Show Basic does not delete photos "
                    "there. Choose a folder only for the photos, or delete them by hand." % folder)
    return [folder], ""


def space_folder(cfg):
    """The folder whose disk holds the photos: the photo folder (also of another FTP program), or the cache of the
    photos downloaded with location = ftp://..."""
    if cfg.remote_source:
        from .remote import default_cache_folder
        return default_cache_folder()
    return cfg.source_folder or default_photo_folder()


def space(cfg):
    """{"folder", "free", "total"} (bytes) of the disk where the photos are stored, or {"folder", "error"}. A folder
    that does not exist yet: its parent."""
    folder = space_folder(cfg)
    d = os.path.abspath(folder)
    while not os.path.isdir(d):
        parent = os.path.dirname(d)
        if parent == d:
            return {"folder": folder, "error": "the folder is not available"}
        d = parent
    try:
        st = os.statvfs(d) if hasattr(os, "statvfs") else None
        if st is not None:
            return {"folder": folder, "free": st.f_bavail * st.f_frsize, "total": st.f_blocks * st.f_frsize}
        import shutil
        u = shutil.disk_usage(d)
        return {"folder": folder, "free": u.free, "total": u.total}
    except OSError as ex:
        return {"folder": folder, "error": ex.strerror or str(ex)}


def _is_photo(name, extensions, now, mtime):
    low = name.lower()
    if low.endswith(TEMP_SUFFIXES):
        return now - mtime >= TEMP_MIN_AGE_S
    dot = low.rfind(".")
    return dot >= 0 and (low[dot + 1:] in extensions or low[dot + 1:] in PHOTO_EXTENSIONS)


def _photo_files(folder, extensions, now):
    """(path, size) of the photo files in the folder and its sub-folders."""
    result = []

    def walk(d, depth):
        try:
            entries = list(os.scandir(d))
        except OSError:
            return
        for e in entries:
            try:
                if e.is_symlink():
                    continue
                if e.is_dir():
                    if depth < MAX_DEPTH:
                        walk(e.path, depth + 1)
                elif e.is_file():
                    st = e.stat()
                    if _is_photo(e.name, extensions, now, st.st_mtime):
                        result.append((e.path, st.st_size))
            except OSError:
                continue

    if os.path.isdir(folder):
        walk(folder, 0)
    return result


def count(cfg):
    """{"folders", "count", "bytes", "note"}: what Delete photos would delete."""
    fl, note = folders(cfg)
    exts = {e.lower() for e in cfg.extensions}
    now = time.time()
    files = [f for d in fl for f in _photo_files(d, exts, now)]
    return {"folders": fl, "count": len(files), "bytes": sum(s for _, s in files), "note": note}


def delete(cfg):
    """Deletes the program's photos. {"folders", "deleted", "bytes", "failed", "note"}."""
    fl, note = folders(cfg)
    exts = {e.lower() for e in cfg.extensions}
    now = time.time()
    deleted = failed = freed = 0
    for d in fl:
        for path, size in _photo_files(d, exts, now):
            try:
                os.remove(path)
                deleted += 1
                freed += size
            except OSError:
                failed += 1
        _remove_empty_subfolders(d)
    return {"folders": fl, "deleted": deleted, "bytes": freed, "failed": failed, "note": note}


def _remove_empty_subfolders(root):
    if not os.path.isdir(root):
        return
    for d, subdirs, files in os.walk(root, topdown=False):
        if os.path.abspath(d) == os.path.abspath(root) or os.path.islink(d):
            continue
        try:
            os.rmdir(d)     # only succeeds when empty
        except OSError:
            pass


def size_text(n):
    if n >= 1024 ** 3:
        return "%.1f GB" % (n / 1024 ** 3)
    if n >= 1024 ** 2:
        return "%.1f MB" % (n / 1024 ** 2)
    return "%d KB" % ((n + 1023) // 1024)


def main(argv=None):
    """python3 -m lpsbasic.photos count|delete|space <settings file> [<result.json>]"""
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) < 2 or argv[0] not in ("count", "delete", "space"):
        print("usage: python3 -m lpsbasic.photos count|delete|space <settings file> [<result.json>]", file=sys.stderr)
        return 2
    from . import config as config_mod
    from .info import platform_name
    errors = []
    cfg = config_mod.load(argv[1], platform_name(), errors)
    if errors:
        result = {"error": "the settings file has errors: correct them first"}
    else:
        result = {"count": count, "delete": delete, "space": space}[argv[0]](cfg)
    result["time"] = time.time()
    text = json.dumps(result)
    if len(argv) > 2:
        tmp = argv[2] + ".tmp"
        with open(tmp, "w", encoding="utf-8") as f:
            f.write(text)
        os.replace(tmp, argv[2])
    else:
        print(text)
    return 0 if "error" not in result else 1


if __name__ == "__main__":
    sys.exit(main())
