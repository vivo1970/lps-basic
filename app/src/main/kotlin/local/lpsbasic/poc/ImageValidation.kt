package local.lpsbasic.poc

enum class Verdict { OK, INCOMPLETE, INVALID }
enum class ImageKind { UNKNOWN, JPEG, HEIC }

class ValidationResult(val verdict: Verdict, val kind: ImageKind, val reason: String = "")

/** Structural checks on the complete in-memory file. Together with the stability check they decide "fully uploaded". */
object ImageValidation {
    fun validate(d: ByteArray, len: Int = d.size): ValidationResult {
        if (len < 12) return ValidationResult(Verdict.INCOMPLETE, ImageKind.UNKNOWN, "file too short")
        if (u(d, 0) == 0xFF && u(d, 1) == 0xD8) return validateJpeg(d, len)
        if (d[4] == 'f'.code.toByte() && d[5] == 't'.code.toByte() && d[6] == 'y'.code.toByte() && d[7] == 'p'.code.toByte())
            return validateHeic(d, len)
        return ValidationResult(Verdict.INVALID, ImageKind.UNKNOWN, "not a JPEG or HEIC file")
    }

    private fun u(d: ByteArray, i: Int) = d[i].toInt() and 0xFF

    private fun fail(v: Verdict, k: ImageKind, reason: String) = ValidationResult(v, k, reason)

    /**
     * Walks the JPEG marker structure (segment lengths, entropy-coded scans, restart markers) until the real EOI
     * that ends the primary image. A truncated upload never reaches it. Data after EOI is ignored.
     */
    fun validateJpeg(d: ByteArray, len: Int): ValidationResult {
        val k = ImageKind.JPEG
        var sawSof = false
        var sawSos = false
        var p = 2
        while (true) {
            if (p >= len) return fail(Verdict.INCOMPLETE, k, "truncated before end of image")
            if (u(d, p) != 0xFF) return fail(Verdict.INVALID, k, "marker expected at offset $p")
            while (p < len && u(d, p) == 0xFF) p++
            if (p >= len) return fail(Verdict.INCOMPLETE, k, "truncated inside marker")
            val m = u(d, p++)
            if (m == 0xD9) {
                return if (sawSof && sawSos) ValidationResult(Verdict.OK, k)
                else fail(Verdict.INVALID, k, "end of image without a frame/scan")
            }
            if (m == 0x00 || m == 0x01 || m in 0xD0..0xD7) continue
            if (m == 0xD8) return fail(Verdict.INVALID, k, "unexpected start of image marker")
            if (p + 2 > len) return fail(Verdict.INCOMPLETE, k, "truncated segment header")
            val segLen = (u(d, p) shl 8) or u(d, p + 1)
            if (segLen < 2) return fail(Verdict.INVALID, k, "illegal segment length")
            if (p + segLen > len) return fail(Verdict.INCOMPLETE, k, "truncated segment")
            if (m in 0xC0..0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC) sawSof = true
            p += segLen
            if (m == 0xDA) {
                sawSos = true
                // entropy-coded data: skip stuffed 0xFF00 and restart markers, stop at the next real marker
                while (true) {
                    var ff = p
                    while (ff < len && d[ff] != 0xFF.toByte()) ff++
                    if (ff >= len) return fail(Verdict.INCOMPLETE, k, "truncated scan data")
                    var q = ff + 1
                    while (q < len && u(d, q) == 0xFF) q++
                    if (q >= len) return fail(Verdict.INCOMPLETE, k, "truncated scan data")
                    val mm = u(d, q)
                    if (mm == 0x00 || mm in 0xD0..0xD7) { p = q + 1; continue }
                    p = q - 1 // at the 0xFF that precedes the next marker
                    break
                }
            }
        }
    }

    /** The EXIF orientation (1 to 8) of a JPEG, 1 when it has none: needed before Android 9, where BitmapFactory
     *  ignores it. Reads the APP1 "Exif" segment before the image data (TIFF header, IFD0, tag 0x0112). */
    fun jpegOrientation(d: ByteArray, len: Int = d.size): Int {
        if (len < 4 || u(d, 0) != 0xFF || u(d, 1) != 0xD8) return 1
        var p = 2
        while (p + 4 <= len) {
            if (u(d, p) != 0xFF) return 1
            val m = u(d, p + 1)
            if (m == 0xFF) { p++; continue }
            if (m == 0xDA || m == 0xD9) return 1
            if (m == 0x01 || m in 0xD0..0xD7) { p += 2; continue }
            val segLen = (u(d, p + 2) shl 8) or u(d, p + 3)
            if (segLen < 2) return 1
            val start = p + 4
            val end = minOf(len, p + 2 + segLen)
            if (m == 0xE1 && end - start >= 14 && String(d, start, 6, Charsets.ISO_8859_1) == "Exif\u0000\u0000")
                return tiffOrientation(d, start + 6, end)
            p += 2 + segLen
        }
        return 1
    }

    private fun tiffOrientation(d: ByteArray, t: Int, end: Int): Int {
        val little = when {
            u(d, t) == 'I'.code && u(d, t + 1) == 'I'.code -> true
            u(d, t) == 'M'.code && u(d, t + 1) == 'M'.code -> false
            else -> return 1
        }
        fun u16(i: Int): Int = if (i < t || i + 2 > end) -1 else if (little) u(d, i) or (u(d, i + 1) shl 8) else (u(d, i) shl 8) or u(d, i + 1)
        fun u32(i: Int): Long = if (i < t || i + 4 > end) -1L
            else if (little) (u16(i).toLong() or (u16(i + 2).toLong() shl 16)) else ((u16(i).toLong() shl 16) or u16(i + 2).toLong())
        if (u16(t + 2) != 42) return 1
        val ifd = u32(t + 4)
        if (ifd < 8 || ifd > end - t) return 1
        val pos = t + ifd.toInt()
        val n = u16(pos)
        for (i in 0 until maxOf(n, 0)) {
            val e = pos + 2 + 12 * i
            if (e + 12 > end) return 1
            if (u16(e) == 0x0112) return if (u16(e + 2) == 3) u16(e + 8).takeIf { it in 1..8 } ?: 1 else 1
        }
        return 1
    }

    /** HEIC/HEIF is an ISO box file: the top-level boxes must tile the file exactly, with ftyp, meta and mdat present. */
    fun validateHeic(d: ByteArray, len: Int): ValidationResult {
        val k = ImageKind.HEIC
        var ftyp = false
        var meta = false
        var mdat = false
        var brandOk = false
        var pos = 0L
        while (pos < len) {
            if (pos + 8 > len) return fail(Verdict.INCOMPLETE, k, "truncated box header")
            var size = u32(d, pos.toInt())
            val type = String(CharArray(4) { (d[(pos + 4 + it).toInt()].toInt() and 0xFF).toChar() })
            var header = 8
            if (size == 1L) {
                if (pos + 16 > len) return fail(Verdict.INCOMPLETE, k, "truncated box header")
                size = (u32(d, pos.toInt() + 8) shl 32) or u32(d, pos.toInt() + 12)
                header = 16
            } else if (size == 0L) {
                size = len - pos // box runs to the end of the file
            }
            if (size < header) return fail(Verdict.INVALID, k, "illegal box size")
            if (pos == 0L && type != "ftyp") return fail(Verdict.INVALID, k, "ftyp box expected first")
            if (pos + size > len) return fail(Verdict.INCOMPLETE, k, "truncated '$type' box")
            when (type) {
                "ftyp" -> {
                    ftyp = true
                    // major_brand (4) + minor_version (4) + compatible brands (4 each)
                    val end = pos + size
                    var b = pos + header
                    while (b + 4 <= end) {
                        val brand = String(CharArray(4) { (d[(b + it).toInt()].toInt() and 0xFF).toChar() })
                        if (brand in HEIF_BRANDS) brandOk = true
                        b += if (b == pos + header) 8 else 4
                    }
                }
                "meta" -> meta = true
                "mdat" -> mdat = true
            }
            pos += size
        }
        if (!ftyp) return fail(Verdict.INVALID, k, "no ftyp box")
        if (!brandOk) return fail(Verdict.INVALID, k, "unsupported HEIF brand")
        if (!meta || !mdat) return fail(Verdict.INCOMPLETE, k, "meta/mdat box missing")
        return ValidationResult(Verdict.OK, k)
    }

    private val HEIF_BRANDS = setOf("heic", "heix", "hevc", "hevx", "heim", "heis", "mif1", "msf1")

    private fun u32(d: ByteArray, o: Int): Long =
        (u(d, o).toLong() shl 24) or (u(d, o + 1).toLong() shl 16) or (u(d, o + 2).toLong() shl 8) or u(d, o + 3).toLong()
}
