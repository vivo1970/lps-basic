"""Turns a candidate file into a ready-to-show frame: stability check, read into memory, structural
validation and decoding of the same bytes, orientation, fitting to the screen. Runs on the watcher thread.

A frame is a Pillow RGB image of exactly the screen size, in screen orientation (screen_rotation already applied),
with the photo centred on the background colour. The display only has to copy it.
"""

import io
import os
import time

from PIL import Image

from . import validation

Image.MAX_IMAGE_PIXELS = None  # the program's own limit (max_megapixels) applies
_TRANSPOSE = getattr(Image, "Transpose", None)                       # Pillow >= 9.1
_BICUBIC = getattr(getattr(Image, "Resampling", Image), "BICUBIC")
MAX_FILE_BYTES = 400 * 1024 * 1024

OK, INCOMPLETE, REJECTED = "ok", "incomplete", "rejected"

# Pillow transpose operations (names differ between Pillow versions: use the numeric values)
FLIP_LEFT_RIGHT, FLIP_TOP_BOTTOM, ROTATE_90, ROTATE_180, ROTATE_270, TRANSPOSE, TRANSVERSE = range(7)
# EXIF orientation -> the operation that makes the photo upright (as Pillow's ImageOps.exif_transpose)
_EXIF_OPS = {2: FLIP_LEFT_RIGHT, 3: ROTATE_180, 4: FLIP_TOP_BOTTOM, 5: TRANSPOSE, 6: ROTATE_270, 7: TRANSVERSE, 8: ROTATE_90}
# clockwise degrees -> Pillow operation (Pillow's ROTATE_n turns counter-clockwise)
_CW_OPS = {90: ROTATE_270, 180: ROTATE_180, 270: ROTATE_90}


class Candidate:
    __slots__ = ("path", "name", "size", "mtime_ns", "ctime_ns", "stamp")

    def __init__(self, path, name, size, mtime_ns, ctime_ns, stamp):
        self.path, self.name, self.size = path, name, size
        self.mtime_ns, self.ctime_ns, self.stamp = mtime_ns, ctime_ns, stamp

    @property
    def key(self):
        return "%d|%d|%d" % (self.size, self.mtime_ns, self.ctime_ns)


class Loaded:
    def __init__(self, frame, name, source_size):
        self.frame = frame              # PIL RGB image, screen size, screen orientation
        self.name = name
        self.source_size = source_size  # (w, h) of the original photo


class Outcome:
    def __init__(self, status, reason="", image=None):
        self.status, self.reason, self.image = status, reason, image


class Canvas:
    """Size of the presentation area in pixels before screen_rotation (the 'stage'), and of the screen."""

    def __init__(self, screen_w, screen_h, rotation):
        self.screen = (screen_w, screen_h)
        self.rotation = rotation
        self.stage = (screen_h, screen_w) if rotation in (90, 270) else (screen_w, screen_h)


def load(cand, cfg, canvas, stopping=lambda: False):
    try:
        try:
            st = os.stat(cand.path)
        except FileNotFoundError:
            return Outcome(INCOMPLETE, "file disappeared")
        if st.st_size == 0:
            return Outcome(INCOMPLETE, "empty file")
        if st.st_size > MAX_FILE_BYTES:
            return Outcome(REJECTED, "file larger than 400 MB")
        size, mtime = st.st_size, st.st_mtime_ns

        if cfg.stability_ms > 0:
            end = time.monotonic() + cfg.stability_ms / 1000.0
            while time.monotonic() < end:
                if stopping():
                    return Outcome(INCOMPLETE, "stopping")
                time.sleep(min(0.05, max(0.0, end - time.monotonic())))
        if not _unchanged(cand.path, size, mtime):
            return Outcome(INCOMPLETE, "file is still changing")

        try:
            with open(cand.path, "rb") as f:
                data = f.read(size + 1)
        except OSError as ex:
            return Outcome(INCOMPLETE, "file not readable yet (%s)" % ex)
        if len(data) != size:
            return Outcome(INCOMPLETE, "file is still changing")
        if not _unchanged(cand.path, size, mtime):
            return Outcome(INCOMPLETE, "file changed while reading")

        v = validation.validate(data)
        if v.verdict == validation.INCOMPLETE:
            return Outcome(INCOMPLETE, v.reason)
        if v.verdict == validation.INVALID:
            return Outcome(REJECTED, v.reason)
        orientation = validation.exif_orientation(data, v.exif_tiff_offset)
        return Outcome(OK, image=decode(data, orientation, cfg, canvas, cand.name))
    except _Reject as ex:
        return Outcome(REJECTED, str(ex))
    except Exception as ex:  # a damaged photo must never stop the show
        return Outcome(REJECTED, "decoding failed: %s" % ex)


def _transpose(img, op):
    return img.transpose(_TRANSPOSE(op) if _TRANSPOSE else op)


class _Reject(Exception):
    pass


def _unchanged(path, size, mtime):
    try:
        st = os.stat(path)
    except OSError:
        return False
    return st.st_size == size and st.st_mtime_ns == mtime


def decode(data, orientation, cfg, canvas, name=""):
    """Decodes the validated bytes at (about) the final size, makes the photo upright, applies
    match_screen_orientation, fits it into the stage and turns the whole stage by screen_rotation."""
    img = Image.open(io.BytesIO(data))
    w, h = img.size
    if w <= 0 or h <= 0:
        raise _Reject("invalid image dimensions")
    if w * h > cfg.max_megapixels * 1e6:
        raise _Reject("image has %.1f Mpx, limit is %.0f Mpx" % (w * h / 1e6, cfg.max_megapixels))

    ops = []
    if orientation in _EXIF_OPS:
        ops.append(_EXIF_OPS[orientation])
    upright_swapped = orientation in (5, 6, 7, 8)
    sw, sh = canvas.stage
    if cfg.match_screen_orientation and sw > 0 and sh > 0:
        dw, dh = (h, w) if upright_swapped else (w, h)
        if (dh > dw and not sh > sw) or (dw > dh and sh > sw):
            ops.append(ROTATE_270 if cfg.match_rotation_clockwise else ROTATE_90)
            upright_swapped = not upright_swapped
    # size of the photo on the stage, in its final orientation
    fw, fh = (h, w) if upright_swapped else (w, h)
    scale = min(sw / fw, sh / fh)
    tw, th = max(1, round(fw * scale)), max(1, round(fh * scale))

    if cfg.scale_to_screen and scale < 1:
        # JPEG: decode directly at 1/2, 1/4 or 1/8 of the size, never below the target size
        img.draft("RGB", (th, tw) if upright_swapped else (tw, th))
    img = img.convert("RGB")
    for op in ops:
        img = _transpose(img, op)
    if img.size != (tw, th):
        img = img.resize((tw, th), _BICUBIC, reducing_gap=2.0 if img.width > tw * 2 else None)

    stage = Image.new("RGB", (sw, sh), cfg.background_color)
    stage.paste(img, ((sw - tw) // 2, (sh - th) // 2))
    if canvas.rotation in _CW_OPS:
        stage = _transpose(stage, _CW_OPS[canvas.rotation])
    return Loaded(stage, name, (w, h))


def load_start_image(path, cfg, canvas):
    """Start picture (any format Pillow reads), fitted like a photo. Raises on failure."""
    with open(path, "rb") as f:
        data = f.read()
    img = Image.open(io.BytesIO(data))
    orientation = 1
    try:
        orientation = int(img.getexif().get(0x0112, 1))
    except Exception:
        pass
    return decode(data, orientation, cfg, canvas, os.path.basename(path)).frame
