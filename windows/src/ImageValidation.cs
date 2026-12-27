using System;

namespace LpsBasic
{
    public enum ImageKind { Unknown, Jpeg, Heic }
    public enum Verdict { Ok, Incomplete, Invalid }

    public sealed class ValidationResult
    {
        public Verdict Verdict;
        public ImageKind Kind;
        public string Reason = "";
        /// <summary>Offset of the TIFF header of the EXIF block (JPEG), or -1.</summary>
        public int ExifTiffOffset = -1;

        public static ValidationResult Make(Verdict v, ImageKind k, string reason)
        {
            ValidationResult r = new ValidationResult();
            r.Verdict = v; r.Kind = k; r.Reason = reason;
            return r;
        }
    }

    /// <summary>Structural checks on the complete in-memory file. These decide "fully uploaded" together with the stability check.</summary>
    public static class ImageValidation
    {
        public static ValidationResult Validate(byte[] d, int len)
        {
            if (len < 12) return ValidationResult.Make(Verdict.Incomplete, ImageKind.Unknown, "file too short");
            if (d[0] == 0xFF && d[1] == 0xD8) return ValidateJpeg(d, len);
            if (d[4] == 'f' && d[5] == 't' && d[6] == 'y' && d[7] == 'p') return ValidateHeic(d, len);
            return ValidationResult.Make(Verdict.Invalid, ImageKind.Unknown, "not a JPEG or HEIC file");
        }

        /// <summary>
        /// Walks the JPEG marker structure (segment lengths, entropy-coded scans, restart markers) until the
        /// real EOI that ends the primary image. A truncated upload never reaches it. Data after EOI is ignored.
        /// </summary>
        public static ValidationResult ValidateJpeg(byte[] d, int len)
        {
            ValidationResult res = new ValidationResult();
            res.Kind = ImageKind.Jpeg;
            bool sawSof = false, sawSos = false;
            int p = 2;
            while (true)
            {
                if (p >= len) return Fail(res, Verdict.Incomplete, "truncated before end of image");
                if (d[p] != 0xFF) return Fail(res, Verdict.Invalid, "marker expected at offset " + p);
                while (p < len && d[p] == 0xFF) p++;
                if (p >= len) return Fail(res, Verdict.Incomplete, "truncated inside marker");
                int m = d[p++];
                if (m == 0xD9)
                {
                    if (!sawSof || !sawSos) return Fail(res, Verdict.Invalid, "end of image without a frame/scan");
                    res.Verdict = Verdict.Ok;
                    return res;
                }
                if (m == 0x00 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) continue;
                if (m == 0xD8) return Fail(res, Verdict.Invalid, "unexpected start of image marker");
                if (p + 2 > len) return Fail(res, Verdict.Incomplete, "truncated segment header");
                int segLen = (d[p] << 8) | d[p + 1];
                if (segLen < 2) return Fail(res, Verdict.Invalid, "illegal segment length");
                if (p + segLen > len) return Fail(res, Verdict.Incomplete, "truncated segment");
                int body = p + 2;
                if (m == 0xE1 && res.ExifTiffOffset < 0 && segLen >= 8 &&
                    d[body] == 'E' && d[body + 1] == 'x' && d[body + 2] == 'i' && d[body + 3] == 'f' &&
                    d[body + 4] == 0 && d[body + 5] == 0)
                    res.ExifTiffOffset = body + 6;
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC) sawSof = true;
                p += segLen;
                if (m == 0xDA)
                {
                    sawSos = true;
                    // entropy-coded data: skip stuffed 0xFF00 and restart markers, stop at the next real marker
                    while (true)
                    {
                        if (p >= len) return Fail(res, Verdict.Incomplete, "truncated scan data");
                        int ff = Array.IndexOf(d, (byte)0xFF, p, len - p);
                        if (ff < 0) return Fail(res, Verdict.Incomplete, "truncated scan data");
                        int q = ff + 1;
                        while (q < len && d[q] == 0xFF) q++;
                        if (q >= len) return Fail(res, Verdict.Incomplete, "truncated scan data");
                        int mm = d[q];
                        if (mm == 0x00 || (mm >= 0xD0 && mm <= 0xD7)) { p = q + 1; continue; }
                        p = q - 1; // at the 0xFF that precedes the next marker
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// HEIC/HEIF is an ISO box file: the top-level boxes must tile the file exactly, with ftyp, meta and mdat present.
        /// </summary>
        public static ValidationResult ValidateHeic(byte[] d, int len)
        {
            ValidationResult res = new ValidationResult();
            res.Kind = ImageKind.Heic;
            bool ftyp = false, meta = false, mdat = false, brandOk = false;
            long pos = 0;
            while (pos < len)
            {
                if (pos + 8 > len) return Fail(res, Verdict.Incomplete, "truncated box header");
                long size = ReadU32(d, (int)pos);
                string type = new string(new char[] { (char)d[pos + 4], (char)d[pos + 5], (char)d[pos + 6], (char)d[pos + 7] });
                int header = 8;
                if (size == 1)
                {
                    if (pos + 16 > len) return Fail(res, Verdict.Incomplete, "truncated box header");
                    size = ((long)ReadU32(d, (int)pos + 8) << 32) | ReadU32(d, (int)pos + 12);
                    header = 16;
                }
                else if (size == 0)
                {
                    size = len - pos; // box runs to the end of file
                }
                if (size < header) return Fail(res, Verdict.Invalid, "illegal box size");
                if (pos == 0 && type != "ftyp") return Fail(res, Verdict.Invalid, "ftyp box expected first");
                if (pos + size > len) return Fail(res, Verdict.Incomplete, "truncated '" + type + "' box");
                if (type == "ftyp")
                {
                    ftyp = true;
                    // major_brand (4) + minor_version (4) + compatible brands (4 each)
                    long end = pos + size;
                    for (long b = pos + header; b + 4 <= end; b += (b == pos + header ? 8 : 4))
                    {
                        string brand = new string(new char[] { (char)d[b], (char)d[b + 1], (char)d[b + 2], (char)d[b + 3] });
                        if (IsHeifBrand(brand)) brandOk = true;
                    }
                }
                else if (type == "meta") meta = true;
                else if (type == "mdat") mdat = true;
                pos += size;
            }
            if (!ftyp) return Fail(res, Verdict.Invalid, "no ftyp box");
            if (!brandOk) return Fail(res, Verdict.Invalid, "unsupported HEIF brand");
            if (!meta || !mdat) return Fail(res, Verdict.Incomplete, "meta/mdat box missing");
            res.Verdict = Verdict.Ok;
            return res;
        }

        private static bool IsHeifBrand(string b)
        {
            switch (b)
            {
                case "heic": case "heix": case "hevc": case "hevx": case "heim": case "heis":
                case "mif1": case "msf1":
                    return true;
            }
            return false;
        }

        private static ValidationResult Fail(ValidationResult r, Verdict v, string reason)
        {
            r.Verdict = v; r.Reason = reason;
            return r;
        }

        private static long ReadU32(byte[] d, int o)
        {
            return ((long)d[o] << 24) | ((long)d[o + 1] << 16) | ((long)d[o + 2] << 8) | d[o + 3];
        }
    }

    public static class ExifOrientation
    {
        /// <summary>Reads the orientation (1-8) from a TIFF block. Returns 1 when absent or invalid.</summary>
        public static int ReadTiff(byte[] d, int t, int len)
        {
            if (t < 0 || t + 8 > len) return 1;
            bool le;
            if (d[t] == 'I' && d[t + 1] == 'I') le = true;
            else if (d[t] == 'M' && d[t + 1] == 'M') le = false;
            else return 1;
            if (U16(d, t + 2, le) != 42) return 1;
            long ifd = (long)t + U32(d, t + 4, le);
            if (ifd + 2 > len) return 1;
            int n = U16(d, (int)ifd, le);
            for (int i = 0; i < n; i++)
            {
                long e = ifd + 2 + (long)i * 12;
                if (e + 12 > len) break;
                if (U16(d, (int)e, le) != 0x0112) continue;
                if (U16(d, (int)e + 2, le) != 3 || U32(d, (int)e + 4, le) < 1) return 1;
                int v = U16(d, (int)e + 8, le);
                return (v >= 1 && v <= 8) ? v : 1;
            }
            return 1;
        }

        /// <summary>Finds the EXIF item of a HEIC file ("Exif\0\0" followed by a TIFF header) and reads its orientation.</summary>
        public static int ReadHeic(byte[] d, int len)
        {
            int p = 0;
            while (p + 10 < len)
            {
                int e = Array.IndexOf(d, (byte)'E', p, len - p - 10);
                if (e < 0) return 1;
                if (d[e + 1] == 'x' && d[e + 2] == 'i' && d[e + 3] == 'f' && d[e + 4] == 0 && d[e + 5] == 0 &&
                    ((d[e + 6] == 'I' && d[e + 7] == 'I') || (d[e + 6] == 'M' && d[e + 7] == 'M')))
                    return ReadTiff(d, e + 6, len);
                p = e + 1;
            }
            return 1;
        }

        private static int U16(byte[] d, int o, bool le)
        {
            return le ? (d[o] | (d[o + 1] << 8)) : ((d[o] << 8) | d[o + 1]);
        }

        private static long U32(byte[] d, int o, bool le)
        {
            return le
                ? ((long)d[o] | ((long)d[o + 1] << 8) | ((long)d[o + 2] << 16) | ((long)d[o + 3] << 24))
                : (((long)d[o] << 24) | ((long)d[o + 1] << 16) | ((long)d[o + 2] << 8) | d[o + 3]);
        }
    }
}
