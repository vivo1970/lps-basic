using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LpsBasic.Tests
{
    public static class TestMain
    {
        private static int checks, failures;

        private static void Check(bool ok, string what)
        {
            checks++;
            if (!ok) { failures++; Console.WriteLine("  FAIL: " + what); }
        }

        [STAThread]
        public static int Main()
        {
            Run("Config", ConfigTests);
            Run("JPEG validation", JpegValidationTests);
            Run("EXIF orientation parsing", ExifParseTests);
            Run("Orientation pixels (8 EXIF values)", OrientationPixelTests);
            Run("Match screen orientation / scaling / pixel cap", DecodeOptionTests);
            Run("HEIC container validation", HeicTests);
            Run("Watcher", WatcherTests);
            Run("Services config", ServicesConfigTests);
            Run("Configuration check (blocking errors)", ConfigCheckTests);
            Run("FTP server", FtpTests);
            Run("DHCP leases and packets", DhcpTests);
            Console.WriteLine();
            Console.WriteLine("{0} checks, {1} failed", checks, failures);
            return failures == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            Console.WriteLine(name);
            try { test(); }
            catch (Exception ex) { failures++; Console.WriteLine("  EXCEPTION: " + ex); }
        }

        // ------------------------------------------------------------------ helpers

        private static readonly byte[][] Quad =
        {
            new byte[] { 255, 0, 0 },     // 0 TL red
            new byte[] { 0, 200, 0 },     // 1 TR green
            new byte[] { 0, 0, 255 },     // 2 BL blue
            new byte[] { 255, 255, 0 }    // 3 BR yellow
        };

        public static byte[] MakeJpeg(int w, int h, int orientation, bool bigEndian)
        {
            byte[] px = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int q = (y < h / 2 ? 0 : 2) + (x < w / 2 ? 0 : 1);
                    int o = (y * w + x) * 4;
                    px[o] = Quad[q][2]; px[o + 1] = Quad[q][1]; px[o + 2] = Quad[q][0]; px[o + 3] = 255;
                }
            BitmapSource bs = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            JpegBitmapEncoder enc = new JpegBitmapEncoder();
            enc.QualityLevel = 95;
            enc.Frames.Add(BitmapFrame.Create(bs));
            byte[] jpeg;
            using (MemoryStream ms = new MemoryStream()) { enc.Save(ms); jpeg = ms.ToArray(); }
            if (orientation <= 0) return jpeg;

            List<byte> tiff = new List<byte>();
            if (bigEndian)
                tiff.AddRange(new byte[] { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0 });
            else
                tiff.AddRange(new byte[] { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0 });
            List<byte> app1 = new List<byte>();
            app1.AddRange(new byte[] { 0xFF, 0xE1 });
            int segLen = 2 + 6 + tiff.Count;
            app1.Add((byte)(segLen >> 8)); app1.Add((byte)segLen);
            app1.AddRange(new byte[] { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 });
            app1.AddRange(tiff);
            List<byte> result = new List<byte>();
            result.Add(0xFF); result.Add(0xD8);
            result.AddRange(app1);
            for (int i = 2; i < jpeg.Length; i++) result.Add(jpeg[i]);
            return result.ToArray();
        }

        private static int ColorClass(byte b, byte g, byte r)
        {
            int best = 0; long bestD = long.MaxValue;
            for (int i = 0; i < 4; i++)
            {
                long dr = r - Quad[i][0], dg = g - Quad[i][1], db = b - Quad[i][2];
                long d = dr * dr + dg * dg + db * db;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>Colour classes at the four quadrant centres of the displayed bitmap: [TL, TR, BL, BR].</summary>
        private static int[] SampleCorners(BitmapSource src)
        {
            FormatConvertedBitmap fc = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = fc.PixelWidth, h = fc.PixelHeight;
            byte[] px = new byte[w * h * 4];
            fc.CopyPixels(px, w * 4, 0);
            int[] fx = { w / 4, 3 * w / 4 };
            int[] fy = { h / 4, 3 * h / 4 };
            int[] res = new int[4];
            for (int yi = 0; yi < 2; yi++)
                for (int xi = 0; xi < 2; xi++)
                {
                    int o = (fy[yi] * w + fx[xi]) * 4;
                    res[yi * 2 + xi] = ColorClass(px[o], px[o + 1], px[o + 2]);
                }
            return res;
        }

        private static string Opp(string s)
        {
            switch (s) { case "T": return "B"; case "B": return "T"; case "L": return "R"; default: return "L"; }
        }

        /// <summary>Where each stored corner (0 TL, 1 TR, 2 BL, 3 BR) is displayed for an EXIF orientation, from the EXIF specification table.</summary>
        private static int[] ExpectedDisplay(int orientation)
        {
            string[] rowSide = { "", "T", "T", "B", "B", "L", "R", "R", "L" };
            string[] colSide = { "", "L", "R", "R", "L", "T", "T", "B", "B" };
            string sr = rowSide[orientation], sc = colSide[orientation];
            int[] display = new int[4]; // index = display position, value = stored corner colour class
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < 2; c++)
                {
                    string h, v;
                    bool rowIsVertical = sr == "T" || sr == "B";
                    string rs = r == 0 ? sr : Opp(sr);
                    string cs = c == 0 ? sc : Opp(sc);
                    if (rowIsVertical) { v = rs; h = cs; } else { h = rs; v = cs; }
                    int pos = (v == "T" ? 0 : 2) + (h == "L" ? 0 : 1);
                    display[pos] = r * 2 + c;
                }
            return display;
        }

        private static string Join(int[] a) { return string.Join(",", Array.ConvertAll(a, delegate(int i) { return i.ToString(); })); }

        // ------------------------------------------------------------------ tests

        private static void ConfigTests()
        {
            List<string> w = new List<string>();
            string text;
            using (StreamReader sr = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("LpsBasic.default.ini")))
                text = sr.ReadToEnd();
            Config c = Config.Parse(text, w);
            Check(w.Count == 0, "default ini parses without warnings: " + string.Join(" | ", w.ToArray()));
            Check(c.SourceFolder == "", "default folder empty");
            Check(c.Transition == TransitionType.Fade && c.TransitionMs == 800, "default transition");
            Check(c.Extensions.Contains("heic") && c.Extensions.Contains("jpg"), "default extensions");
            Check(!c.ShowExistingAtStart, "default show_existing_at_start false");
            Check(!text.Contains("ap_wifi") && !c.BuiltinApWifi, "default ini has no ap_wifi line; access point external");
            Check(c.BuiltinFtpServer && !c.BuiltinDhcpServer && c.ServerAddress == "", "default: built-in FTP, external DHCP, any address");
            w.Clear();
            Config.Parse("[Services]\nap_wifi = external\nftp_server = builtin\n", w);
            Check(w.Count == 0, "ap_wifi = external still accepted without warnings");

            w.Clear();
            c = Config.Parse(
                "[Source]\nfolder = \"C:\\FTP\\x\"\npoll_interval_seconds = 0,1\nextensions = .JPG; HEIC\nlatest_by=bogus\n" +
                "[Display]\nscreen_rotation = 45\nmonitor = 3\nbackground_color = #102030\n" +
                "[Transition]\ntype = slide-left\nduration_ms = 99999\nrandom_set = fade, cut, nonsense\n" +
                "[Services]\nftp_server = builtin\nfoo = bar\n[Nope]\nx=1\n", w);
            Check(c.SourceFolder == "C:\\FTP\\x", "quoted folder");
            Check(Math.Abs(c.PollIntervalSeconds - 0.5) < 1e-9, "poll clamped to 0.5");
            Check(c.Extensions.Count == 2 && c.Extensions[0] == "jpg" && c.Extensions[1] == "heic", "extensions normalised");
            Check(c.LatestBy == LatestBy.Either, "bad latest_by keeps default");
            Check(c.ScreenRotation == 0, "bad rotation keeps default");
            Check(c.Monitor == 3, "monitor number");
            Check(c.BackgroundColor.R == 0x10 && c.BackgroundColor.G == 0x20 && c.BackgroundColor.B == 0x30, "background colour");
            Check(c.Transition == TransitionType.SlideLeft, "slide-left accepted");
            Check(c.TransitionMs == 5000, "duration clamped");
            Check(c.RandomSet.Count == 2, "random_set keeps valid entries");
            Check(c.BuiltinFtpServer, "builtin flag recorded");
            Check(w.Count >= 6, "warnings produced (" + w.Count + ")");
            Check(w.Exists(delegate(string s) { return s.Contains("unknown setting"); }), "unknown keys reported");

            foreach (string name in new string[] { "CUT", "FADE", "SLIDE_LEFT", "SLIDE_RIGHT", "SLIDE_UP", "SLIDE_DOWN", "RANDOM", "random" })
            {
                TransitionType t;
                Check(Config.TryTransition(name, out t), "transition name " + name);
            }
        }

        private static void JpegValidationTests()
        {
            byte[] jpeg = MakeJpeg(240, 160, 6, false);
            ValidationResult ok = ImageValidation.Validate(jpeg, jpeg.Length);
            Check(ok.Verdict == Verdict.Ok && ok.Kind == ImageKind.Jpeg, "complete JPEG is Ok: " + ok.Reason);
            Check(ok.ExifTiffOffset > 0 && ExifOrientation.ReadTiff(jpeg, ok.ExifTiffOffset, jpeg.Length) == 6, "EXIF found by validator");

            int notIncomplete = 0;
            for (int cut = 12; cut < jpeg.Length; cut += Math.Max(1, jpeg.Length / 200))
            {
                ValidationResult r = ImageValidation.Validate(jpeg, cut);
                if (r.Verdict == Verdict.Ok) notIncomplete++;
            }
            Check(notIncomplete == 0, "no truncated JPEG is accepted (" + notIncomplete + " accepted)");
            Check(ImageValidation.Validate(jpeg, jpeg.Length - 1).Verdict == Verdict.Incomplete, "missing last EOI byte is Incomplete");
            Check(ImageValidation.Validate(jpeg, jpeg.Length - 2).Verdict == Verdict.Incomplete, "missing EOI is Incomplete");

            byte[] padded = new byte[jpeg.Length + 5000];
            Array.Copy(jpeg, padded, jpeg.Length);
            Check(ImageValidation.Validate(padded, padded.Length).Verdict == Verdict.Ok, "data after EOI is tolerated");

            byte[] zeros = new byte[jpeg.Length];
            Array.Copy(jpeg, zeros, jpeg.Length / 2);
            Check(ImageValidation.Validate(zeros, zeros.Length).Verdict != Verdict.Ok, "preallocated zero-filled upload is not accepted");

            byte[] garbage = new byte[2000];
            new Random(1).NextBytes(garbage);
            garbage[0] = 0xFF; garbage[1] = 0xD8;
            Check(ImageValidation.Validate(garbage, garbage.Length).Verdict != Verdict.Ok, "random data is not accepted");
            byte[] text = Encoding.ASCII.GetBytes("this is plainly not an image file at all");
            Check(ImageValidation.Validate(text, text.Length).Verdict == Verdict.Invalid, "text file is Invalid");
        }

        private static void ExifParseTests()
        {
            for (int o = 1; o <= 8; o++)
                foreach (bool be in new bool[] { false, true })
                {
                    byte[] j = MakeJpeg(64, 48, o, be);
                    ValidationResult v = ImageValidation.Validate(j, j.Length);
                    Check(v.Verdict == Verdict.Ok && ExifOrientation.ReadTiff(j, v.ExifTiffOffset, j.Length) == o,
                        "orientation " + o + (be ? " big-endian" : " little-endian"));
                }
            byte[] none = MakeJpeg(64, 48, 0, false);
            ValidationResult vn = ImageValidation.Validate(none, none.Length);
            Check(ExifOrientation.ReadTiff(none, vn.ExifTiffOffset, none.Length) == 1, "no EXIF means orientation 1");
            Check(ExifOrientation.ReadTiff(new byte[] { 1, 2, 3 }, 0, 3) == 1, "garbage TIFF means orientation 1");
        }

        private static CanvasInfo BigCanvas() { return new CanvasInfo(4000, 4000); }

        private static void OrientationPixelTests()
        {
            Config cfg = new Config();
            for (int o = 1; o <= 8; o++)
            {
                byte[] j = MakeJpeg(240, 160, o, false);
                LoadedImage img = ImageLoader.Decode(j, j.Length, o, cfg, BigCanvas());
                bool swapped = o >= 5;
                Check(img.Bitmap.IsFrozen, "bitmap frozen for orientation " + o);
                Check(swapped ? (img.Bitmap.PixelWidth == 160 && img.Bitmap.PixelHeight == 240)
                              : (img.Bitmap.PixelWidth == 240 && img.Bitmap.PixelHeight == 160),
                      "dimensions for orientation " + o + ": " + img.Bitmap.PixelWidth + "x" + img.Bitmap.PixelHeight);
                int[] got = SampleCorners(img.Bitmap);
                int[] exp = ExpectedDisplay(o);
                Check(Join(got) == Join(exp), "corner colours for orientation " + o + ": got " + Join(got) + " expected " + Join(exp));
            }
        }

        private static void DecodeOptionTests()
        {
            byte[] j = MakeJpeg(240, 160, 0, false);

            // match screen orientation: landscape photo on a portrait canvas
            Config cfg = new Config();
            cfg.MatchScreenOrientation = true;
            cfg.MatchRotationClockwise = true;
            LoadedImage cw = ImageLoader.Decode(j, j.Length, 1, cfg, new CanvasInfo(1080, 1920));
            Check(cw.Bitmap.PixelWidth == 160 && cw.Bitmap.PixelHeight == 240, "landscape photo turned for portrait canvas");
            Check(Join(SampleCorners(cw.Bitmap)) == "2,0,3,1", "clockwise: got " + Join(SampleCorners(cw.Bitmap)));
            cfg.MatchRotationClockwise = false;
            LoadedImage ccw = ImageLoader.Decode(j, j.Length, 1, cfg, new CanvasInfo(1080, 1920));
            Check(Join(SampleCorners(ccw.Bitmap)) == "1,3,0,2", "counter-clockwise: got " + Join(SampleCorners(ccw.Bitmap)));
            LoadedImage same = ImageLoader.Decode(j, j.Length, 1, cfg, new CanvasInfo(1920, 1080));
            Check(same.Bitmap.PixelWidth == 240, "landscape photo untouched on landscape canvas");
            // portrait-by-EXIF photo: stored landscape + orientation 6 is portrait, so a portrait canvas leaves it alone
            LoadedImage portrait = ImageLoader.Decode(j, j.Length, 6, cfg, new CanvasInfo(1080, 1920));
            Check(portrait.Bitmap.PixelWidth == 160 && Join(SampleCorners(portrait.Bitmap)) == Join(ExpectedDisplay(6)), "EXIF-portrait photo not turned again");

            // scaling to screen
            cfg = new Config();
            LoadedImage small = ImageLoader.Decode(j, j.Length, 1, cfg, new CanvasInfo(100, 100));
            Check(small.Bitmap.PixelWidth == 100 && Math.Abs(small.Bitmap.PixelHeight - 66.7) <= 1, "scaled to screen: " + small.Bitmap.PixelWidth + "x" + small.Bitmap.PixelHeight);
            cfg.ScaleToScreen = false;
            LoadedImage full = ImageLoader.Decode(j, j.Length, 1, cfg, new CanvasInfo(100, 100));
            Check(full.Bitmap.PixelWidth == 240, "scale_to_screen=false keeps original size");

            // pixel cap
            cfg = new Config();
            cfg.MaxMegapixels = 0.01;
            bool rejected = false;
            string path = Path.Combine(Path.GetTempPath(), "lps-cap-" + Guid.NewGuid().ToString("N") + ".jpg");
            File.WriteAllBytes(path, j);
            try
            {
                cfg.StabilityMs = 0;
                FileCandidate fc = new FileCandidate();
                fc.Path = path; fc.Name = "cap.jpg";
                LoadOutcome o = ImageLoader.Load(fc, cfg, BigCanvas(), new ManualResetEvent(false));
                rejected = o.Status == LoadStatus.Rejected && o.Reason.Contains("Mpx");
            }
            finally { File.Delete(path); }
            Check(rejected, "image above max_megapixels is rejected");
        }

        private static void HeicTests()
        {
            byte[] heic = MakeHeic(true, true, "heic", null);
            Check(ImageValidation.Validate(heic, heic.Length).Verdict == Verdict.Ok, "synthetic HEIC is Ok");
            int accepted = 0;
            for (int cut = 12; cut < heic.Length; cut++)
                if (ImageValidation.Validate(heic, cut).Verdict == Verdict.Ok) accepted++;
            Check(accepted == 0, "no truncated HEIC accepted (" + accepted + ")");
            Check(ImageValidation.Validate(MakeHeic(true, false, "heic", null), MakeHeic(true, false, "heic", null).Length).Verdict == Verdict.Incomplete, "HEIC without mdat is Incomplete");
            byte[] wrong = MakeHeic(true, true, "isom", null);
            Check(ImageValidation.Validate(wrong, wrong.Length).Verdict == Verdict.Invalid, "non-HEIF brand is Invalid");

            byte[] exifTiff = new byte[] { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 8, 0, 0, 0, 0, 0, 0 };
            byte[] withExif = MakeHeic(true, true, "heic", exifTiff);
            Check(ExifOrientation.ReadHeic(withExif, withExif.Length) == 8, "HEIC EXIF orientation found");
            Check(ExifOrientation.ReadHeic(heic, heic.Length) == 1, "HEIC without EXIF means 1");
        }

        private static byte[] MakeHeic(bool meta, bool mdat, string brand, byte[] exifTiff)
        {
            List<byte> b = new List<byte>();
            Action<string, byte[]> box = delegate(string type, byte[] payload)
            {
                int size = 8 + payload.Length;
                b.Add((byte)(size >> 24)); b.Add((byte)(size >> 16)); b.Add((byte)(size >> 8)); b.Add((byte)size);
                b.AddRange(Encoding.ASCII.GetBytes(type));
                b.AddRange(payload);
            };
            List<byte> ftyp = new List<byte>();
            ftyp.AddRange(Encoding.ASCII.GetBytes(brand));
            ftyp.AddRange(new byte[] { 0, 0, 0, 0 });
            if (brand == "isom") ftyp.AddRange(Encoding.ASCII.GetBytes("iso2"));
            else { ftyp.AddRange(Encoding.ASCII.GetBytes("mif1")); ftyp.AddRange(Encoding.ASCII.GetBytes("heic")); }
            box("ftyp", ftyp.ToArray());
            if (meta) box("meta", new byte[40]);
            if (mdat)
            {
                List<byte> payload = new List<byte>();
                payload.AddRange(new byte[100]);
                if (exifTiff != null)
                {
                    payload.AddRange(new byte[] { 0, 0, 0, 6 });
                    payload.AddRange(new byte[] { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 });
                    payload.AddRange(exifTiff);
                }
                payload.AddRange(new byte[50]);
                box("mdat", payload.ToArray());
            }
            return b.ToArray();
        }

        // ------------------------------------------------------------------ watcher

        private sealed class Harness : IDisposable
        {
            public readonly string Dir = Path.Combine(Path.GetTempPath(), "lps-watch-" + Guid.NewGuid().ToString("N"));
            public readonly List<string> Shown = new List<string>();
            public string Status = "";
            public ImageWatcher Watcher;
            public Config Cfg = new Config();

            public Harness(bool showExisting)
            {
                Directory.CreateDirectory(Dir);
                Cfg.SourceFolder = Dir;
                Cfg.StabilityMs = 100;
                Cfg.ShowExistingAtStart = showExisting;
            }

            public void Create() { Watcher = new ImageWatcher(Cfg, delegate { return BigCanvas(); }, OnImage, delegate(string s) { Status = s; }); }
            private void OnImage(LoadedImage i) { Shown.Add(i.FileName); Watcher.SignalIdle(); }
            public void Write(string name, byte[] data, DateTime utc)
            {
                string p = Path.Combine(Dir, name);
                File.WriteAllBytes(p, data);
                File.SetLastWriteTimeUtc(p, utc);
                File.SetCreationTimeUtc(p, utc);
            }
            public void Dispose() { try { Directory.Delete(Dir, true); } catch (Exception) { } }
        }

        private static void WatcherTests()
        {
            byte[] jpg = MakeJpeg(240, 160, 1, false);
            DateTime t0 = DateTime.UtcNow.AddMinutes(-10);

            // baseline: existing photos ignored, new ones shown
            using (Harness h = new Harness(false))
            {
                h.Write("old1.jpg", jpg, t0);
                h.Write("old2.jpg", jpg, t0.AddSeconds(1));
                h.Create();
                Check(!h.Watcher.Tick() && h.Shown.Count == 0, "existing files are ignored at start");
                h.Write("new1.JPG", jpg, t0.AddSeconds(30));
                Check(h.Watcher.Tick() && h.Shown.Count == 1 && h.Shown[0] == "new1.JPG", "new file (upper-case extension) is shown");
                Check(!h.Watcher.Tick() && h.Shown.Count == 1, "an unchanged file is not shown again");
                h.Write("note.txt", jpg, t0.AddSeconds(40));
                h.Write("new2.jpg.filepart", jpg, t0.AddSeconds(41));
                Check(!h.Watcher.Tick() && h.Shown.Count == 1, "other extensions are ignored");
                h.Write("new1.JPG", MakeJpeg(200, 100, 1, false), t0.AddSeconds(50));
                Check(h.Watcher.Tick() && h.Shown.Count == 2, "a rewritten file is shown again");
            }

            // show_existing_at_start shows the newest and skips the older ones
            using (Harness h = new Harness(true))
            {
                h.Write("a.jpg", jpg, t0);
                h.Write("c.jpg", jpg, t0.AddSeconds(20));
                h.Write("b.jpg", jpg, t0.AddSeconds(10));
                h.Create();
                Check(h.Watcher.Tick() && h.Shown.Count == 1 && h.Shown[0] == "c.jpg", "newest existing file is shown");
                Check(!h.Watcher.Tick() && h.Shown.Count == 1, "older files are superseded, not shown later");
            }

            // several arrive between two polls: only the newest is shown
            using (Harness h = new Harness(false))
            {
                h.Create();
                h.Watcher.Tick();
                h.Write("p1.jpg", jpg, t0.AddSeconds(1));
                h.Write("p3.jpg", jpg, t0.AddSeconds(3));
                h.Write("p2.jpg", jpg, t0.AddSeconds(2));
                Check(h.Watcher.Tick() && h.Shown.Count == 1 && h.Shown[0] == "p3.jpg", "only the newest of several new files is shown");
                Check(!h.Watcher.Tick() && h.Shown.Count == 1, "no backlog of skipped photos");
            }

            // file held open by a writer, then truncated, then completed
            using (Harness h = new Harness(false))
            {
                h.Create();
                h.Watcher.Tick();
                string p = Path.Combine(h.Dir, "slow.jpg");
                using (FileStream w = new FileStream(p, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    w.Write(jpg, 0, jpg.Length / 2);
                    w.Flush();
                    Check(!h.Watcher.Tick() && h.Shown.Count == 0, "file still open for writing is not shown");
                }
                Check(!h.Watcher.Tick() && h.Shown.Count == 0, "closed but truncated file is not shown");
                using (FileStream w = new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.Read))
                    w.Write(jpg, jpg.Length / 2, jpg.Length - jpg.Length / 2);
                Check(h.Watcher.Tick() && h.Shown.Count == 1 && h.Shown[0] == "slow.jpg", "file is shown once complete");
            }

            // the newest is incomplete: the preceding complete one is shown meanwhile, the newest later
            using (Harness h = new Harness(false))
            {
                h.Create();
                h.Watcher.Tick();
                h.Write("ready.jpg", jpg, t0.AddSeconds(1));
                byte[] half = new byte[jpg.Length / 2];
                Array.Copy(jpg, half, half.Length);
                h.Write("partial.jpg", half, t0.AddSeconds(2));
                Check(h.Watcher.Tick() && h.Shown.Count == 1 && h.Shown[0] == "ready.jpg", "falls back to the preceding complete file");
                h.Write("partial.jpg", jpg, t0.AddSeconds(3));
                Check(h.Watcher.Tick() && h.Shown.Count == 2 && h.Shown[1] == "partial.jpg", "the newest is shown when complete");
            }

            // corrupt stable file: rejected once, other files still work
            using (Harness h = new Harness(false))
            {
                h.Create();
                h.Watcher.Tick();
                byte[] bad = new byte[3000];
                new Random(7).NextBytes(bad);
                bad[0] = 0xFF; bad[1] = 0xD8;
                h.Write("bad.jpg", bad, t0.AddSeconds(5));
                Check(!h.Watcher.Tick() && h.Shown.Count == 0, "corrupt file is not shown");
                h.Write("good.jpg", jpg, t0.AddSeconds(6));
                Check(h.Watcher.Tick() && h.Shown.Count == 1 && h.Shown[0] == "good.jpg", "a good file after a corrupt one is shown");
            }

            // missing folder: reported, and recovers when it appears
            using (Harness h = new Harness(false))
            {
                string missing = Path.Combine(h.Dir, "later");
                h.Cfg.SourceFolder = missing;
                h.Create();
                Check(!h.Watcher.Tick() && h.Status.Contains("not available"), "missing folder is reported: " + h.Status);
                Directory.CreateDirectory(missing);
                h.Watcher.Tick(); // baseline of the (empty) folder
                Check(h.Status == "", "status cleared when the folder appears");
                File.WriteAllBytes(Path.Combine(missing, "x.jpg"), jpg);
                Check(h.Watcher.Tick() && h.Shown.Count == 1, "photo shown after the folder appeared");
            }
        }
        // ------------------------------------------------------------------ network services

        private static void ServicesConfigTests()
        {
            List<string> w = new List<string>();
            Config c = Config.Parse(
                "[Services]\nap_wifi = builtin\nftp_server = builtin\ndhcp_server = builtin\n" +
                "[Network]\nserver_address = 192.168.50.1\n[FTP]\nport = 2121\nuser = nikon\npassword = \"a b\"\npassive_ports = 51000-51010\n" +
                "[DHCP]\npool_start = 192.168.50.20\npool_end = 192.168.50.30\nlease_minutes = 1\nrouter = none\n", w);
            Check(!c.BuiltinApWifi && w.Exists(delegate(string s) { return s.Contains("ap_wifi"); }), "ap_wifi builtin refused on Windows");
            Check(c.BuiltinFtpServer && c.BuiltinDhcpServer, "service flags");
            Check(c.ServerAddress == "192.168.50.1", "server address");
            Check(c.FtpPort == 2121 && c.FtpUser == "nikon" && c.FtpPassword == "a b", "FTP settings");
            Check(c.FtpPassiveFirst == 51000 && c.FtpPassiveLast == 51010, "passive ports");
            Check(c.DhcpPoolStart == "192.168.50.20" && c.DhcpPoolEnd == "192.168.50.30" && c.DhcpRouter == "none", "DHCP settings");
            Check(c.DhcpLeaseMinutes == 5, "lease clamped to 5 minutes");

            w.Clear();
            c = Config.Parse("[Services]\ndhcp_server = builtin\n[Network]\nserver_address = 300.1.2.3\n[FTP]\npassive_ports = 10-5\nuser = two words\n", w);
            Check(c.ServerAddress == "", "invalid address ignored");
            Check(w.Exists(delegate(string s) { return s.Contains("not an IPv4"); }), "invalid address reported");
            Check(w.Exists(delegate(string s) { return s.Contains("needs [Network] server_address"); }), "DHCP without address reported");
            Check(c.FtpPassiveFirst == 50000 && c.FtpUser == "camera", "bad passive range / user keep defaults");

            w.Clear();
            Config.Parse("[Services]\nftp_server = builtin\nntp_server = builtin\n[NTP]\nport = 123\n", w);
            Check(w.Count == 0, "old NTP settings are ignored without warnings: " + string.Join(" | ", w.ToArray()));
        }

        private static List<string> Errors(string ini)
        {
            List<string> e = new List<string>();
            Config.Parse(ini, e);
            return e;
        }

        private static bool Has(List<string> errors, string part)
        {
            return errors.Exists(delegate(string s) { return s.Contains(part); });
        }

        private static void ConfigCheckTests()
        {
            const string ok = "[Services]\nftp_server = builtin\n";
            Check(Errors(ok).Count == 0, "minimal valid file: " + string.Join(" | ", Errors(ok).ToArray()));

            List<string> e = Errors(ok + "[Transition]\ntipe = FADE\n");
            Check(e.Count == 1 && Has(e, "Line 4:") && Has(e, "unknown setting 'tipe'") && Has(e, "did you mean type?"),
                "misspelt name: line number and suggestion: " + string.Join(" | ", e.ToArray()));
            e = Errors(ok + "[Transiton]\ntype = FADE\n");
            Check(e.Count == 1 && Has(e, "Line 3:") && Has(e, "unknown section [Transiton]") && Has(e, "did you mean [Transition]?"),
                "misspelt section: " + string.Join(" | ", e.ToArray()));
            e = Errors(ok + "[Transition]\ntype = FADEE\n");
            Check(e.Count == 1 && Has(e, "Line 4:") && Has(e, "type = 'FADEE' is not valid"), "wrong value with line number: " + string.Join(" | ", e.ToArray()));
            e = Errors(ok + "[Transition]\nduration_ms = 99999\n");
            Check(e.Count == 1 && Has(e, "between 0 and 5000"), "value out of range is an error");
            e = Errors(ok + "[Transition]\ntype = FADE\ntype = CUT\n");
            Check(e.Count == 1 && Has(e, "Line 5:") && Has(e, "appears again (first on line 4)"), "repeated setting: " + string.Join(" | ", e.ToArray()));
            e = Errors("folder = x\n" + ok);
            Check(e.Count == 1 && Has(e, "Line 1:") && Has(e, "before the first [section]"), "setting outside a section");
            e = Errors(ok + "this is not a setting\n");
            Check(e.Count == 1 && Has(e, "Line 3:") && Has(e, "is not a setting"), "malformed line");
            e = Errors(ok + "[Display\n");
            Check(Has(e, "not a valid section name"), "broken section header");

            e = Errors("[Services]\nftp_server = external\n");
            Check(e.Count == 1 && Has(e, "[Source] folder is required with ftp_server = external"), "external FTP needs a folder");
            e = Errors("[Services]\nftp_server = builtin\ndhcp_server = builtin\n");
            Check(e.Count == 1 && Has(e, "needs [Network] server_address") && Has(e, "Line 3:"), "built-in DHCP needs server_address");
            e = Errors(ok + "[FTP]\nport = 50005\n");
            Check(Has(e, "inside passive_ports"), "FTP port inside the passive range");
            e = Errors(ok + "[Network]\nserver_address = 192.168.50.1\n[DHCP]\npool_start = 192.168.50.200\npool_end = 192.168.50.100\n");
            Check(Has(e, "is after pool_end"), "DHCP pool start after end");
            e = Errors(ok + "[Network]\nserver_address = 192.168.50.1\n[DHCP]\npool_start = 192.168.50.1\n");
            Check(Has(e, "is the address of this PC"), "DHCP pool containing the server address");
            e = Errors(ok + "[Display]\nstart_image = C:\\does\\not\\exist.png\n");
            Check(Has(e, "file not found"), "missing start image");
            e = Errors(ok + "startup_timeout_seconds = 5\n");
            Check(Has(e, "between 0 and 3600") == false && e.Count == 0, "startup timeout 5 s accepted");

            e = Errors(ok + "[Transition]\ntipe = FADE\n[Nope]\nx = 1\n[Display]\nfullscreen = maybe\n");
            Check(e.Count == 3 && e[0].StartsWith("Line 4:") && e[1].StartsWith("Line 5:") && e[2].StartsWith("Line 8:"),
                "several errors listed in file order: " + string.Join(" | ", e.ToArray()));

            string path = Path.Combine(Path.GetTempPath(), "lps-missing-" + Guid.NewGuid().ToString("N") + ".ini");
            e = new List<string>();
            Config.Load(path, e);
            Check(e.Count == 1 && Has(e, "cannot be read"), "unreadable file is an error");
        }

        private static string FtpUrl(int port, string path) { return "ftp://127.0.0.1:" + port + path; }

        private static FtpWebRequest Ftp(int port, string path, string method, string user, string pass)
        {
            FtpWebRequest r = (FtpWebRequest)WebRequest.Create(FtpUrl(port, path));
            r.Method = method;
            r.Credentials = new NetworkCredential(user, pass);
            r.UsePassive = true;
            r.UseBinary = true;
            r.KeepAlive = false;
            r.Timeout = 10000;
            r.Proxy = null;
            return r;
        }

        private static void FtpUpload(int port, string path, byte[] data, bool passive)
        {
            FtpWebRequest r = Ftp(port, path, WebRequestMethods.Ftp.UploadFile, "cam", "secret");
            r.UsePassive = passive;
            using (Stream s = r.GetRequestStream()) s.Write(data, 0, data.Length);
            using (FtpWebResponse resp = (FtpWebResponse)r.GetResponse()) { }
        }

        private static int FreeTcpPort()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        private static void FtpTests()
        {
            Check(FtpServer.CombineVirtual("/", "a/b/../c") == "/a/c", "path normalisation");
            Check(FtpServer.CombineVirtual("/a", "../../..") == "/", ".. never leaves the root");
            Check(FtpServer.CombineVirtual("/", "x:stream") == null, "alternate data stream names refused");
            Check(FtpServer.CombineVirtual("/a", "/b") == "/b", "absolute path");

            string root = Path.Combine(Path.GetTempPath(), "lps-ftp-" + Guid.NewGuid().ToString("N"));
            int port = FreeTcpPort();
            List<string> uploaded = new List<string>();
            List<string> events = new List<string>();
            FtpServer srv = new FtpServer(IPAddress.Loopback, port, "cam", "secret", 52000, 52010, root,
                delegate(string p, IPAddress a) { lock (uploaded) uploaded.Add(p); },
                delegate(string e) { lock (events) events.Add(e); });
            srv.Start();
            try
            {
                Check(srv.ToLocal("/") != null && srv.ToLocal("/x/y.jpg").StartsWith(Path.GetFullPath(root)), "local mapping inside root");

                byte[] jpg = MakeJpeg(240, 160, 6, false);
                FtpUpload(port, "/DSC_0001.JPG", jpg, true);
                string target = Path.Combine(root, "DSC_0001.JPG");
                Check(File.Exists(target) && File.ReadAllBytes(target).Length == jpg.Length, "passive upload stored completely");
                Check(uploaded.Count == 1 && uploaded[0] == target, "upload notification");
                Check(Directory.GetFiles(root, "*" + FtpServer.TempSuffix, SearchOption.AllDirectories).Length == 0, "no temporary file left");

                FtpUpload(port, "/DSC_0002.JPG", jpg, false);
                Check(File.Exists(Path.Combine(root, "DSC_0002.JPG")), "active-mode upload stored");

                using (FtpWebResponse r = (FtpWebResponse)Ftp(port, "/Z8", WebRequestMethods.Ftp.MakeDirectory, "cam", "secret").GetResponse()) { }
                using (FtpWebResponse r = (FtpWebResponse)Ftp(port, "/Z8", WebRequestMethods.Ftp.MakeDirectory, "cam", "secret").GetResponse()) { }
                Check(Directory.Exists(Path.Combine(root, "Z8")), "MKD creates a folder (and accepts an existing one)");
                FtpUpload(port, "/Z8/a.jpg", jpg, true);
                Check(File.Exists(Path.Combine(root, "Z8", "a.jpg")), "upload into a sub-folder");

                string listing;
                using (FtpWebResponse r = (FtpWebResponse)Ftp(port, "/", WebRequestMethods.Ftp.ListDirectoryDetails, "cam", "secret").GetResponse())
                using (StreamReader sr = new StreamReader(r.GetResponseStream())) listing = sr.ReadToEnd();
                Check(listing.Contains("DSC_0001.JPG") && listing.Contains("Z8"), "LIST shows files and folders");

                long size;
                using (FtpWebResponse r = (FtpWebResponse)Ftp(port, "/DSC_0001.JPG", WebRequestMethods.Ftp.GetFileSize, "cam", "secret").GetResponse())
                    size = r.ContentLength;
                Check(size == jpg.Length, "SIZE");

                FtpWebRequest ren = Ftp(port, "/DSC_0002.JPG", WebRequestMethods.Ftp.Rename, "cam", "secret");
                ren.RenameTo = "renamed.jpg";
                using (FtpWebResponse r = (FtpWebResponse)ren.GetResponse()) { }
                Check(File.Exists(Path.Combine(root, "renamed.jpg")) && !File.Exists(Path.Combine(root, "DSC_0002.JPG")), "RNFR/RNTO");

                bool refused = false;
                try { using (Ftp(port, "/", WebRequestMethods.Ftp.ListDirectory, "cam", "wrong").GetResponse()) { } }
                catch (WebException) { refused = true; }
                Check(refused && events.Exists(delegate(string e) { return e.Contains("refused"); }), "wrong password refused and reported");

                bool outside = false;
                try { FtpUpload(port, "/../../evil.jpg", jpg, true); }
                catch (WebException) { outside = true; }
                Check(!File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root)), "evil.jpg")), "upload cannot escape the root (" + outside + ")");

                // a transfer that breaks off leaves nothing under the final name
                using (TcpClient c = new TcpClient("127.0.0.1", port))
                {
                    NetworkStream ns = c.GetStream();
                    StreamReader rd = new StreamReader(ns);
                    StreamWriter wr = new StreamWriter(ns);
                    wr.NewLine = "\r\n"; wr.AutoFlush = true;
                    rd.ReadLine();
                    wr.WriteLine("USER cam"); rd.ReadLine();
                    wr.WriteLine("PASS secret"); rd.ReadLine();
                    wr.WriteLine("EPSV");
                    string epsv = rd.ReadLine();
                    int a = epsv.IndexOf("|||"), b = epsv.LastIndexOf('|');
                    int dport = int.Parse(epsv.Substring(a + 3, b - a - 3));
                    wr.WriteLine("STOR broken.jpg");
                    using (TcpClient d = new TcpClient("127.0.0.1", dport))
                    {
                        rd.ReadLine(); // 150
                        d.GetStream().Write(jpg, 0, jpg.Length / 2);
                        d.Client.LingerState = new LingerOption(true, 0);   // reset instead of a clean close
                        d.Client.Close();
                    }
                    string end = rd.ReadLine();
                    Check(end.StartsWith("426") || end.StartsWith("226"), "broken transfer answered: " + end);
                    // A reset is normally detected (426). If the OS reports a clean end instead, the half file
                    // is still caught later by the JPEG validation of the watcher.
                    if (end.StartsWith("426")) Check(!File.Exists(Path.Combine(root, "broken.jpg")), "aborted upload not stored under its name");
                    Check(Directory.GetFiles(root, "*" + FtpServer.TempSuffix).Length == 0, "aborted upload temp file removed");
                    wr.WriteLine("QUIT");
                }
            }
            finally
            {
                srv.Stop();
                try { Directory.Delete(root, true); } catch (Exception) { }
            }
        }

        private static void DhcpTests()
        {
            uint server = Ip4.ToUint(IPAddress.Parse("192.168.50.1"));
            uint first, last;
            DhcpServer.DefaultPool(server, 0xFFFFFF00, out first, out last);
            Check(Ip4.ToText(first) == "192.168.50.100" && Ip4.ToText(last) == "192.168.50.199", "default pool");

            DateTime now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            DhcpLeases l = new DhcpLeases(server + 99, server + 101, server, TimeSpan.FromMinutes(30)); // .100 - .102
            l.Now = delegate { return now; };
            uint a = l.Offer("AA:00:00:00:00:01", 0);
            Check(Ip4.ToText(a) == "192.168.50.100", "first offer");
            uint b = l.Offer("AA:00:00:00:00:02", 0);
            Check(b != a && b != 0, "offered address held for the first client");
            Check(l.Request("AA:00:00:00:00:01", a, "Z8"), "request of offered address accepted");
            Check(!l.Request("AA:00:00:00:00:02", a, null), "address of another client refused");
            Check(!l.Request("AA:00:00:00:00:01", Ip4.ToUint(IPAddress.Parse("192.168.69.120")), null), "address from another network refused (NAK)");
            Check(!l.Request("AA:00:00:00:00:01", server, null), "server address never given out");
            Check(l.Offer("AA:00:00:00:00:01", 0) == a, "a client gets its address again");
            uint c = l.Offer("AA:00:00:00:00:03", 0);
            Check(c != 0 && c != a && c != b, "third client gets the last address");
            Check(l.Offer("AA:00:00:00:00:04", 0) == 0, "pool exhausted");
            now = now.AddMinutes(2);   // offers to clients 2 and 3 expire, they never requested
            Check(l.Offer("AA:00:00:00:00:04", 0) != 0, "unconfirmed offers are freed after a minute");
            l.Release("AA:00:00:00:00:01", a);
            Check(l.Request("AA:00:00:00:00:05", a, null), "released address can be reused");

            // packet round trip: DISCOVER -> parse -> OFFER
            byte[] d = new byte[300];
            d[0] = 1; d[1] = 1; d[2] = 6;
            d[4] = 0x12; d[5] = 0x34; d[6] = 0x56; d[7] = 0x78;
            d[10] = 0x80;
            byte[] mac = { 0x00, 0x1B, 0x2C, 0x3D, 0x4E, 0x5F };
            Array.Copy(mac, 0, d, 28, 6);
            d[236] = 99; d[237] = 130; d[238] = 83; d[239] = 99;
            int o = 240;
            d[o++] = 53; d[o++] = 1; d[o++] = 1;
            d[o++] = 12; d[o++] = 4; d[o++] = (byte)'N'; d[o++] = (byte)'I'; d[o++] = (byte)'K'; d[o++] = (byte)'Z';
            d[o++] = 255;
            DhcpPacket p = DhcpPacket.Parse(d, d.Length);
            Check(p != null && p.MessageType == DhcpPacket.Discover && p.Mac == "00:1B:2C:3D:4E:5F" && p.OptionText(12) == "NIKZ", "DISCOVER parsed");
            List<KeyValuePair<byte, byte[]>> opts = new List<KeyValuePair<byte, byte[]>>();
            opts.Add(new KeyValuePair<byte, byte[]>(1, new byte[] { 255, 255, 255, 0 }));
            byte[] reply = p.BuildReply(DhcpPacket.Offer, server + 99, server, opts);
            Check(reply.Length >= 300 && reply[0] == 2 && reply[4] == 0x12 && reply[7] == 0x78, "OFFER header (op, xid)");
            Check(Ip4.ToText(Ip4.ToUint(reply, 16)) == "192.168.50.100" && Ip4.ToText(Ip4.ToUint(reply, 20)) == "192.168.50.1", "OFFER yiaddr/siaddr");
            Check(reply[10] == 0x80 && reply[28] == 0x00 && reply[33] == 0x5F, "OFFER keeps broadcast flag and MAC");
            reply[0] = 1;  // parse it back as if it were a request to read the options
            DhcpPacket back = DhcpPacket.Parse(reply, reply.Length);
            Check(back != null && back.MessageType == DhcpPacket.Offer && Ip4.ToText(back.OptionAddress(54)) == "192.168.50.1", "OFFER options (type, server id)");
            Check(DhcpPacket.Parse(new byte[100], 100) == null, "short packet ignored");
        }
    }
}
