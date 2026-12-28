"""Structural checks on the complete in-memory file; together with the stability check they decide
"fully uploaded". Same rules as the Windows edition (JPEG only: HEIC is not offered by this program yet)."""

import re

OK, INCOMPLETE, INVALID = "ok", "incomplete", "invalid"
_NEXT_MARKER = re.compile(rb"\xff[\x01-\xcf\xd8-\xfe]")


class Result:
    def __init__(self, verdict, reason="", exif_tiff_offset=-1):
        self.verdict = verdict
        self.reason = reason
        self.exif_tiff_offset = exif_tiff_offset


def validate(d):
    if len(d) < 12:
        return Result(INCOMPLETE, "file too short")
    if d[0] == 0xFF and d[1] == 0xD8:
        return validate_jpeg(d)
    if d[4:8] == b"ftyp":
        return Result(INVALID, "HEIC/HEIF file: not supported by this version (JPEG only)")
    return Result(INVALID, "not a JPEG file")


def validate_jpeg(d):
    """Walks the JPEG marker structure (segment lengths, entropy-coded scans, restart markers) until the real
    EOI that ends the primary image. A truncated upload never reaches it. Data after EOI is ignored."""
    n = len(d)
    saw_sof = saw_sos = False
    exif = -1
    p = 2
    while True:
        if p >= n:
            return Result(INCOMPLETE, "truncated before end of image", exif)
        if d[p] != 0xFF:
            return Result(INVALID, "marker expected at offset %d" % p, exif)
        while p < n and d[p] == 0xFF:
            p += 1
        if p >= n:
            return Result(INCOMPLETE, "truncated inside marker", exif)
        m = d[p]
        p += 1
        if m == 0xD9:
            if not saw_sof or not saw_sos:
                return Result(INVALID, "end of image without a frame/scan", exif)
            return Result(OK, "", exif)
        if m in (0x00, 0x01) or 0xD0 <= m <= 0xD7:
            continue
        if m == 0xD8:
            return Result(INVALID, "unexpected start of image marker", exif)
        if p + 2 > n:
            return Result(INCOMPLETE, "truncated segment header", exif)
        seg = (d[p] << 8) | d[p + 1]
        if seg < 2:
            return Result(INVALID, "illegal segment length", exif)
        if p + seg > n:
            return Result(INCOMPLETE, "truncated segment", exif)
        body = p + 2
        if m == 0xE1 and exif < 0 and seg >= 8 and d[body:body + 6] == b"Exif\0\0":
            exif = body + 6
        if 0xC0 <= m <= 0xCF and m not in (0xC4, 0xC8, 0xCC):
            saw_sof = True
        p += seg
        if m == 0xDA:
            saw_sos = True
            # entropy-coded data: stuffed 0xFF00 and restart markers 0xFFD0-D7 belong to it; the scan ends at the
            # first 0xFF followed by any other marker byte (searched in C by the regular expression)
            found = _NEXT_MARKER.search(d, p)
            if found is None:
                return Result(INCOMPLETE, "truncated scan data", exif)
            p = found.start()


def exif_orientation(d, t):
    """Orientation (1-8) from the TIFF block at offset t. 1 when absent or invalid."""
    n = len(d)
    if t < 0 or t + 8 > n:
        return 1
    if d[t:t + 2] == b"II":
        le = True
    elif d[t:t + 2] == b"MM":
        le = False
    else:
        return 1

    def u16(o):
        return (d[o] | (d[o + 1] << 8)) if le else ((d[o] << 8) | d[o + 1])

    def u32(o):
        return int.from_bytes(d[o:o + 4], "little" if le else "big")

    if u16(t + 2) != 42:
        return 1
    ifd = t + u32(t + 4)
    if ifd + 2 > n:
        return 1
    for i in range(u16(ifd)):
        e = ifd + 2 + i * 12
        if e + 12 > n:
            break
        if u16(e) != 0x0112:
            continue
        if u16(e + 2) != 3 or u32(e + 4) < 1:
            return 1
        v = u16(e + 8)
        return v if 1 <= v <= 8 else 1
    return 1
