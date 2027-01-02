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
    public static partial class TestMain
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
            Run("JPEG with gain map (Ultra HDR)", GainMapTests);
            Run("Watcher", WatcherTests);
            Run("Services config", ServicesConfigTests);
            Run("Configuration check (blocking errors)", ConfigCheckTests);
            Run("FTP server", FtpTests);
            Run("FTP connection limit", FtpLimitTests);
            Run("Photos from another FTP server", RemoteSourceTests);
            Run("QR code", QrTests);
            Run("Settings schema and parser agree", SchemaTests);
            Run("Settings page in the browser", WebTests);
            Run("Settings file upgrade", UpgradeTests);
            Run("Settings file location", ConfigPathTests);
            Run("Device name, free space, Export / Import", DeviceAndExportTests);
            Run("Start screen movement", StartMotionTests);
            Run("DHCP leases and packets", DhcpTests);
            Run("Devices list (discovery)", DiscoveryTests);
            Run("Battery of a notebook", BatteryTests);
            Run("Copy the settings to other devices", CopyTests);
            Run("Live Photo Show Manager", ManagerTests);
            Console.WriteLine();
            Console.WriteLine("{0} checks, {1} failed", checks, failures);
            return failures == 0 ? 0 : 1;
        }

        /// <summary>The server answers first and then restarts: give the callback a moment.</summary>
        private static bool Soon(Func<bool> condition)
        {
            for (int i = 0; i < 40; i++) { if (condition()) return true; Thread.Sleep(50); }
            return condition();
        }

        private static void Run(string name, Action test)
        {
            Console.WriteLine(name);
            try { test(); }
            catch (Exception ex) { failures++; Console.WriteLine("  EXCEPTION: " + ex); }
        }

        // ------------------------------------------------------------------ helpers

        private static void UpgradeTests()
        {
            string tpl = WebSettings.DefaultText();
            // a 0.1.0 file: old section names, no [Web], one changed value, one setting this version does not know
            string old = "[Source]\r\nfolder = D:\\Photos\r\n\r\n[FTP]\r\nport = 2121\r\nuser = cam\r\n\r\n" +
                "[DHCP]\r\nlease_minutes = 30\r\n\r\n[Display]\r\nmystery = 1\r\n";
            string up = Program.UpgradedText(old, tpl);
            Check(up != null, "an old file is upgraded");
            List<string> errors = new List<string>();
            IniFile ini = IniFile.Parse(up);
            Check(ini.Get("Source", "location") == "D:\\Photos", "folder kept");
            Check(ini.Get("FTP server", "port") == "2121" && ini.Get("FTP server", "user") == "cam", "[FTP] values moved to [FTP server]");
            Check(ini.Get("DHCP server", "lease_minutes") == "30", "[DHCP] values moved to [DHCP server]");
            Check(ini.Get("Display", "mystery") == "1", "unknown setting kept");
            Check(ini.Get("Web", "password") == Config.DefaultWebPassword, "an old file without a page password gets livephotoshow");
            Check(ini.Get("FTP server", "max_connections") == "8", "new setting with its default");
            Check(!up.Contains("[FTP]\r") && !up.Contains("[FTP]\n"), "old section name gone");
            Check(Program.UpgradedText(up, tpl) == null, "upgrading again changes nothing");
            // an empty password chosen by the user stays empty
            string noWeb = Program.UpgradedText(Config.SetValue(tpl, "Web", "password", ""), tpl);
            Check(noWeb == null, "an up-to-date file with an empty password is left alone");
            // a file whose lines cannot be read is left for the check to show
            Check(Program.UpgradedText("[Source\nfolder = x\n", tpl) == null, "broken file not touched");
            Check(Program.UpgradedText("\uFEFF" + up, tpl) == null, "byte order mark ignored");
            // value with outer spaces keeps its quotes
            string q = Program.UpgradedText("[Source]\nfolder = \"  D:\\\\x  \"\n[Web]\npassword = p\n", tpl);
            Check(q != null && IniFile.Parse(q).Get("Source", "location") == "  D:\\\\x  ", "quoted value read back the same");
            // [Source] folder (0.3.0 and earlier) is read as location and renamed by the upgrade
            Check(up.Contains("\nlocation = D:\\Photos") && !System.Text.RegularExpressions.Regex.IsMatch(up, "(?m)^folder\\s*="),
                "folder renamed to location by the upgrade");
            List<string> fe = new List<string>();
            Config fc = Config.Parse("[Services]\nftp_server = external\n[Source]\nfolder = D:\\Old\n", fe);
            Check(fe.Count == 0 && fc.SourceFolder == "D:\\Old", "old name folder still read: " + string.Join(" | ", fe.ToArray()));
            fe.Clear();
            Config.Parse("[Services]\nftp_server = external\n[Source]\nlocation = D:\\New\nfolder = D:\\Old\n", fe);
            Check(fe.Count == 1 && fe[0].StartsWith("Line 5: [Source] location and its old name folder are both set (lines 4 and 5); keep only location"),
                "location, then folder: " + string.Join(" | ", fe.ToArray()));
            fe.Clear();
            Config.Parse("[Services]\nftp_server = external\n[Source]\nfolder = D:\\Old\nlocation = D:\\New\n", fe);
            Check(fe.Count == 1 && fe[0].StartsWith("Line 5: [Source] location and its old name folder are both set (lines 4 and 5)"),
                "folder, then location: " + string.Join(" | ", fe.ToArray()));
            fe.Clear();
            Config.Parse("[Services]\nftp_server = external\n[Source]\nfolder = ftp://1.2.3\n", fe);
            Check(fe.Count == 1 && fe[0].StartsWith("Line 4: [Source] location"), "errors of the old name point to its line: " + string.Join(" | ", fe.ToArray()));
        }

        private static bool Near(double a, double b) { return Math.Abs(a - b) < 1e-6; }

        private static void StartMotionTests()
        {
            const double seg = StartMotion.PauseSeconds + StartMotion.MoveSeconds, sweep = seg * StartMotion.Steps;
            Check(Near(StartMotion.LogoX(0, 1000, 200), 400), "logo in the middle at the start");
            Check(Near(StartMotion.Spread(0), 0) && StartMotion.Spread(sweep / 2) > 0.99 && StartMotion.Spread(sweep / 4) >= 0 && StartMotion.Spread(sweep / 4) <= 1, "QR blocks together at the start, apart at the ends");
            Check(Near(StartMotion.LogoX(StartMotion.LogoCrossSeconds, 1000, 200), 400), "logo round again after one crossing");
            int back = 0; bool forward = true; double min = 1e9, max = -1e9;
            double prev = StartMotion.LogoX(0, 1000, 200);
            for (int i = 1; i < StartMotion.LogoCrossSeconds * 10; i++)
            {
                double x = StartMotion.LogoX(i / 10.0, 1000, 200);
                if (x < prev) back++; else if (x == prev) forward = false;
                min = Math.Min(min, x); max = Math.Max(max, x);
                prev = x;
            }
            Check(forward && back == 1, "logo moves right without stopping, comes back on the left once");
            Check(min >= -200 && max <= 1000, "logo within its band (" + min + " .. " + max + ")");

            Check(Near(StartMotion.VerticalFraction(0), 0.5), "text and QR code in the middle at the start");
            Check(Near(StartMotion.VerticalFraction(StartMotion.PauseSeconds - 0.1), 0.5), "first a pause");
            Check(Near(StartMotion.VerticalFraction(seg), 0.75), "one step on");
            Check(Near(StartMotion.VerticalFraction(seg + StartMotion.PauseSeconds / 2), 0.75), "still between moves");
            Check(Near(StartMotion.VerticalFraction(2 * seg), 1), "the end of its space");
            Check(Near(StartMotion.VerticalFraction(2 * seg + sweep), 0), "then the other end");
            Check(Near(StartMotion.VerticalFraction(2 * sweep), 0.5), "and round again");
            double last = StartMotion.VerticalFraction(0), jump = 0; bool inside = true;
            for (int i = 1; i < 2 * sweep * 4; i++)
            {
                double v = StartMotion.VerticalFraction(i / 4.0);
                inside &= v >= 0 && v <= 1;
                jump = Math.Max(jump, Math.Abs(v - last));
                last = v;
            }
            Check(inside && jump < 0.1, "between 0 and 1, no jumps (" + jump + ")");
            Check(Near(StartMotion.Offset(1, 500, 200), 300) && Near(StartMotion.Offset(0, 500, 200), 0), "offset within the space");
            Check(Near(StartMotion.Offset(1, 500, 700), -200), "taller than its space: it scrolls");
        }

        private static void DeviceAndExportTests()
        {
            List<string> e = new List<string>();
            Config c = Config.Parse("[Services]\nftp_server = builtin\n[Display]\ndevice_name =  Studio 1 \n", e);
            Check(e.Count == 0 && c.DeviceName == "Studio 1" && c.EffectiveDeviceName == "Studio 1", "device_name read: " + string.Join(" | ", e.ToArray()) + " [" + c.DeviceName + "]");
            Check(Config.Parse("", e).EffectiveDeviceName == Environment.MachineName, "empty device_name = the name of this PC");
            Check(Has(Errors("[Display]\ndevice_name = " + new string('x', 41) + "\n"), "[Display] device_name must be at most 40 characters"), "device_name too long");
            Check(Config.Parse("", e).LowSpaceWarningMb == 2048 && Config.Parse("[Web]\nlow_space_warning_mb = 0\n", e).LowSpaceWarningMb == 0, "low_space_warning_mb");
            Check(Has(Errors("[Web]\nlow_space_warning_mb = -1\n"), "[Web] low_space_warning_mb"), "negative low_space_warning_mb refused");
            DateTime t = new DateTime(2026, 12, 28, 9, 5, 7);
            Check(WebSettings.ExportFileName("Studio PC / à", t) == "lps-basic-Studio-PC-20261228-090507.ini", "export name: " + WebSettings.ExportFileName("Studio PC / à", t));
            Check(WebSettings.ExportFileName("***", t) == "lps-basic-device-20261228-090507.ini", "export name without usable letters");

            string dir = Path.Combine(Path.GetTempPath(), "lps-export-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "lps-basic.ini");
                File.WriteAllText(path, "[Web]\npassword = secret123\n");
                string a = WebSettings.ExportCopy(path, "Pi", t), b = WebSettings.ExportCopy(path, "Pi", t);
                Check(a == "lps-basic-Pi-20261228-090507.ini" && b == "lps-basic-Pi-20261228-090507-2.ini", "same second: a second name (" + a + ", " + b + ")");
                for (int i = 0; i < WebSettings.MaxExports + 3; i++) WebSettings.ExportCopy(path, "Pi", t.AddSeconds(i + 1));
                Check(WebSettings.Exports(path).Count == WebSettings.MaxExports, "only the newest " + WebSettings.MaxExports + " copies are kept");
                Check(WebSettings.ReadExport(path, WebSettings.Exports(path)[0].Name) == "[Web]\npassword = secret123\n", "a copy is read back");
                File.WriteAllText(Path.Combine(dir, "lps-basic-evil.ini"), "x");
                Check(WebSettings.ReadExport(path, "..\\lps-basic-evil.ini") == null && WebSettings.ReadExport(path, "lps-basic.ini") == null &&
                    WebSettings.ReadExport(path, "lps-basic-missing.ini") == null, "names outside the export folder refused");

                c = new Config();
                c.SourceFolder = Path.Combine(dir, "not\\yet");
                Photos.Space s = Photos.FreeSpace(c, Path.Combine(dir, "cache"));
                Check(s.Error == "" && s.Free > 0 && s.Total >= s.Free, "free space of a folder not created yet (its parent): " + s.Free + " " + s.Error);
                c.RemoteHost = "nas";
                Check(Photos.FreeSpace(c, Path.Combine(dir, "cache")).Folder == Path.Combine(dir, "cache"), "location = ftp://: the space of the cache");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        }

        private static void ConfigPathTests()
        {
            string[] pf = { @"C:\Program Files", @"C:\Program Files (x86)" };
            string data = @"C:\ProgramData";
            Func<string, bool> none = delegate(string f) { return false; };
            Check(Program.DefaultConfigPath(@"C:\Program Files\LPS-Basic\", pf, data, none) == @"C:\ProgramData\LPS-Basic\lps-basic.ini",
                "installed under Program Files: ProgramData");
            Check(Program.DefaultConfigPath(@"c:\program files (x86)\LPS-Basic", pf, data, none) == @"C:\ProgramData\LPS-Basic\lps-basic.ini",
                "Program Files (x86), any letter case");
            Check(Program.DefaultConfigPath(@"D:\Tools\LPS-Basic\", pf, data, none) == @"D:\Tools\LPS-Basic\lps-basic.ini",
                "zip copy elsewhere: next to the program");
            Check(Program.DefaultConfigPath(@"C:\Program Files Extra\LPS\", pf, data, none) == @"C:\Program Files Extra\LPS\lps-basic.ini",
                "a folder that only starts like Program Files is not Program Files");
            Func<string, bool> nextExists = delegate(string f) { return f == @"C:\Program Files\LPS-Basic\lps-basic.ini"; };
            Check(Program.DefaultConfigPath(@"C:\Program Files\LPS-Basic\", pf, data, nextExists) == @"C:\Program Files\LPS-Basic\lps-basic.ini",
                "a file next to the program wins");
            Check(Program.DefaultConfigPath(@"D:\x\", new string[] { null, "" }, data, none) == @"D:\x\lps-basic.ini", "no Program Files known");
        }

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
            Check(string.Join(",", c.Extensions.ToArray()) == "jpg,jpeg", "default extensions: jpg, jpeg");
            Check(!c.ShowExistingAtStart, "default show_existing_at_start false");
            Check(!text.Contains("ap_wifi") && !c.BuiltinApWifi, "default ini has no ap_wifi line; access point external");
            Check(c.BuiltinFtpServer && !c.BuiltinDhcpServer && c.ServerAddress == "", "default: built-in FTP, external DHCP, any address");
            w.Clear();
            Config.Parse("[Services]\nap_wifi = external\nftp_server = builtin\n", w);
            Check(w.Count == 0, "ap_wifi = external still accepted without warnings");
            w.Clear();
            c = Config.Parse("[Services]\nftp_server = builtin\n[Display]\nwindow_width = 719\nwindow_height = 1280\n", w);
            Check(w.Count == 1 && w[0].Contains("window_width") && w[0].Contains("720"), "window narrower than 720 refused: " + string.Join(" | ", w.ToArray()));
            w.Clear();
            c = Config.Parse("[Services]\nftp_server = builtin\n[Display]\nwindow_width = 720\nwindow_height = 1280\n", w);
            Check(w.Count == 0 && c.WindowWidth == 720 && c.WindowHeight == 1280, "720 x 1280 window accepted");
            Check(Config.ScreenNotice(1280, 720) == "" && Config.ScreenNotice(720, 1280) == "" && Config.ScreenNotice(3840, 2160) == "", "no notice from 720 up");
            Check(Config.ScreenNotice(1024, 600).Contains("1024 x 600") && Config.ScreenNotice(1024, 600).Contains("at least 720 pixels on the short side"), "notice below 720");

            w.Clear();
            c = Config.Parse(
                "[Source]\nlocation = \"C:\\FTP\\x\"\npoll_interval_seconds = 0,1\nextensions = .JPG; HEIC\nlatest_by=bogus\n" +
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
            Check(c.TransitionMs == 10000, "duration clamped");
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

        /// <summary>Ultra HDR / MPO: a normal JPEG with an MPF segment, then a second JPEG (the gain map) after its EOI.</summary>
        private static byte[] WithGainMap(byte[] primary, byte[] map)
        {
            List<byte> r = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE2, 0, 10, (byte)'M', (byte)'P', (byte)'F', 0, 0, 0, 0, 0 };
            for (int i = 2; i < primary.Length; i++) r.Add(primary[i]);
            r.AddRange(map);
            return r.ToArray();
        }

        private static void GainMapTests()
        {
            byte[] primary = MakeJpeg(240, 160, 0, false), map = MakeJpeg(60, 40, 0, false);
            byte[] full = WithGainMap(primary, map);
            int mapStart = full.Length - map.Length;
            foreach (int len in new int[] { full.Length, mapStart + map.Length / 2 })
            {
                string what = len == full.Length ? "whole file" : "gain map still uploading";
                Check(ImageValidation.Validate(full, len).Verdict == Verdict.Ok, "JPEG with gain map accepted (" + what + ")");
                LoadedImage img = ImageLoader.Decode(full, len, 1, new Config(), BigCanvas());
                Check(img.Bitmap.PixelWidth == 240 && img.Bitmap.PixelHeight == 160, "the primary image is shown (" + what + "): " +
                    img.Bitmap.PixelWidth + "x" + img.Bitmap.PixelHeight);
                Check(Join(SampleCorners(img.Bitmap)) == Join(ExpectedDisplay(1)), "its colours (" + what + ")");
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

            // include_subfolders: up to 8 levels down, hidden folders skipped; off = only the folder itself
            using (Harness h = new Harness(false))
            {
                h.Create();
                h.Watcher.Tick();
                string deep8 = "1\\2\\3\\4\\5\\6\\7\\8", deep9 = deep8 + "\\9";
                foreach (string d in new string[] { "DCIM\\100NZ8", deep9, ".hidden" }) Directory.CreateDirectory(Path.Combine(h.Dir, d));
                h.Write("DCIM\\100NZ8\\a.jpg", jpg, t0.AddSeconds(40));
                Check(h.Watcher.Tick() && h.Shown.Count == 1 && h.Shown[0] == "a.jpg", "photo in a sub-folder shown (default include_subfolders = true)");
                h.Write(deep8 + "\\b.jpg", jpg, t0.AddSeconds(41));
                Check(h.Watcher.Tick() && h.Shown.Count == 2 && h.Shown[1] == "b.jpg", "8 levels down: shown");
                h.Write(deep9 + "\\c.jpg", jpg, t0.AddSeconds(42));
                h.Write(".hidden\\d.jpg", jpg, t0.AddSeconds(43));
                Check(!h.Watcher.Tick() && h.Shown.Count == 2, "9 levels down and hidden folders: not shown");
            }
            using (Harness h = new Harness(false))
            {
                h.Cfg.IncludeSubfolders = false;
                h.Create();
                h.Watcher.Tick();
                Directory.CreateDirectory(Path.Combine(h.Dir, "sub"));
                h.Write("sub\\a.jpg", jpg, t0.AddSeconds(40));
                Check(!h.Watcher.Tick() && h.Shown.Count == 0, "include_subfolders = false: sub-folders not watched");
                h.Write("top.jpg", jpg, t0.AddSeconds(41));
                Check(h.Watcher.Tick() && h.Shown.Count == 1, "include_subfolders = false: the folder itself still watched");
            }
        }
        // ------------------------------------------------------------------ network services

        private static void ServicesConfigTests()
        {
            List<string> w = new List<string>();
            Config c = Config.Parse(
                "[Services]\nap_wifi = builtin\nftp_server = builtin\ndhcp_server = builtin\n" +
                "[Network]\nserver_address = 192.168.50.1\n[FTP server]\nport = 2121\nuser = nikon\npassword = \"a b\"\npassive_ports = 51000-51010\n" +
                "[DHCP server]\npool_start = 192.168.50.20\npool_end = 192.168.50.30\nlease_minutes = 1\nrouter = none\n", w);
            Check(!c.BuiltinApWifi && w.Exists(delegate(string s) { return s.Contains("ap_wifi"); }), "ap_wifi builtin refused on Windows");
            Check(c.BuiltinFtpServer && c.BuiltinDhcpServer, "service flags");
            Check(c.ServerAddress == "192.168.50.1", "server address");
            Check(c.FtpPort == 2121 && c.FtpUser == "nikon" && c.FtpPassword == "a b", "FTP settings");
            Check(c.FtpPassiveFirst == 51000 && c.FtpPassiveLast == 51010, "passive ports");
            Check(c.DhcpPoolStart == "192.168.50.20" && c.DhcpPoolEnd == "192.168.50.30" && c.DhcpRouter == "none", "DHCP settings");
            Check(c.DhcpLeaseMinutes == 5, "lease clamped to 5 minutes");

            w.Clear();
            c = Config.Parse("[Services]\ndhcp_server = builtin\n[Network]\nserver_address = 300.1.2.3\n[FTP server]\npassive_ports = 10-5\nuser = two words\n", w);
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
            Check(e.Count == 1 && Has(e, "between 0 and 10000"), "value out of range is an error");
            e = Errors(ok + "[Transition]\ntype = FADE\ntype = CUT\n");
            Check(e.Count == 1 && Has(e, "Line 5:") && Has(e, "appears again (first on line 4)"), "repeated setting: " + string.Join(" | ", e.ToArray()));
            e = Errors("location = x\n" + ok);
            Check(e.Count == 1 && Has(e, "Line 1:") && Has(e, "before the first [section]"), "setting outside a section");
            e = Errors(ok + "this is not a setting\n");
            Check(e.Count == 1 && Has(e, "Line 3:") && Has(e, "is not a setting"), "malformed line");
            e = Errors(ok + "[Display\n");
            Check(Has(e, "not a valid section name"), "broken section header");

            e = Errors("[Services]\nftp_server = external\n");
            Check(e.Count == 1 && Has(e, "[Source] location is required with ftp_server = external"), "external FTP needs a folder");
            e = Errors("[Services]\nftp_server = builtin\ndhcp_server = builtin\n");
            Check(e.Count == 1 && Has(e, "needs [Network] server_address") && Has(e, "Line 3:"), "built-in DHCP needs server_address");
            e = Errors(ok + "[FTP server]\nport = 50005\n");
            Check(Has(e, "inside passive_ports"), "FTP port inside the passive range");
            e = Errors(ok + "[Network]\nserver_address = 192.168.50.1\n[DHCP server]\npool_start = 192.168.50.200\npool_end = 192.168.50.100\n");
            Check(Has(e, "is after pool_end"), "DHCP pool start after end");
            e = Errors(ok + "[Network]\nserver_address = 192.168.50.1\n[DHCP server]\npool_start = 192.168.50.1\n");
            Check(Has(e, "is the address of this PC"), "DHCP pool containing the server address");
            e = Errors(ok + "[Display]\nstart_image = C:\\does\\not\\exist.png\n");
            Check(Has(e, "file not found"), "missing start image");
            e = Errors(ok + "[Source]\nlocation = C:\\does\\not\\exist\n");
            Check(e.Count == 1 && Has(e, "this folder does not exist on this PC"), "missing folder of the built-in FTP server");
            e = Errors(ok + "[Source]\nlocation = " + Path.GetTempPath() + "\n");
            Check(e.Count == 0, "existing folder of the built-in FTP server accepted");
            e = Errors(ok + "[Source]\nlocation = x\n");
            Check(e.Count == 1 && Has(e, "write the full path of the folder"), "relative folder of the built-in FTP server refused");
            e = Errors("[Services]\nftp_server = external\n[Source]\nlocation = C:\\does\\not\\exist\n");
            Check(e.Count == 0, "folder of another FTP program not checked (it may appear later)");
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

        private static void RemoteConfigTests()
        {
            string ext = "[Services]\nftp_server = external\n[Source]\n";
            List<string> e = new List<string>();
            Config c = Config.Parse(ext + "location = ftp://192.168.1.10\nremote_user = vivo\nremote_password = p w:@x\n", e);
            Check(e.Count == 0 && c.RemoteSource && c.RemoteHost == "192.168.1.10" && c.RemotePort == 21 && c.RemotePath == "/" &&
                c.RemoteUser == "vivo" && c.RemotePassword == "p w:@x" && c.SourceFolder == "ftp://192.168.1.10",
                "ftp:// folder: " + string.Join(" | ", e.ToArray()));
            e.Clear();
            c = Config.Parse(ext + "location = FTP://nas.local:2121/Camera/Z8/\n", e);
            Check(e.Count == 0 && c.RemoteHost == "nas.local" && c.RemotePort == 2121 && c.RemotePath == "/Camera/Z8", "ftp:// with port and folder");
            e.Clear();
            c = Config.Parse(ext + "location = \\\\nas\\photos\n", e);
            Check(e.Count == 0 && !c.RemoteSource && c.SourceFolder == "\\\\nas\\photos", "network share path is a folder");
            string[,] bad = { { "sftp://nas/x", "only ftp:// addresses" }, { "ftp://vivo:pw@192.168.1.10/", "remote_user" },
                { "ftp://192.168.1.10:99999/", "port after ':'" }, { "ftp://192.168.1.300/", "not a valid IPv4" },
                { "ftp:///photos", "write the FTP server's address" } };
            for (int i = 0; i < bad.GetLength(0); i++)
            {
                e = new List<string>();
                c = Config.Parse(ext + "location = " + bad[i, 0] + "\n", e);
                Check(e.Count == 1 && e[0].StartsWith("Line 4: [Source] location") && e[0].Contains(bad[i, 1]) && !c.RemoteSource,
                    "bad remote folder " + bad[i, 0] + ": " + string.Join(" | ", e.ToArray()));
            }
            e = Errors("[Services]\nftp_server = builtin\n[Source]\nlocation = ftp://192.168.1.10/\n");
            Check(Has(e, "needs ftp_server = external"), "ftp:// folder with the built-in FTP server");
            e = Errors(ext + "location = ftp://192.168.1.10/\nremote_user = two words\n");
            Check(Has(e, "[Source] remote_user must be one word"), "remote_user with a space");
            e = new List<string>();
            c = Config.Parse("[Services]\nftp_server = builtin\n", e);
            Check(c.FtpMaxConnections == 8, "default max_connections 8");
            e = new List<string>();
            c = Config.Parse("[Services]\nftp_server = builtin\n[FTP]\nport = 2121\nmax_connections = 3\n[DHCP]\nlease_minutes = 60\n", e);
            Check(e.Count == 0 && c.FtpPort == 2121 && c.FtpMaxConnections == 3 && c.DhcpLeaseMinutes == 60,
                "old section names [FTP] and [DHCP] still work: " + string.Join(" | ", e.ToArray()));
            e = Errors("[Services]\nftp_server = builtin\n[FTP server]\nmax_connections = 0\n");
            Check(Has(e, "[FTP server] max_connections = 0 must be between 1 and 50"), "max_connections range");

            DateTime now = new DateTime(2026, 12, 28, 12, 0, 0);
            RemoteSource.Entry en = RemoteSource.ParseListLine("-rw-r--r--   1 vivo     everyone  5979434 Dec  6 01:13 _Z521554.JPG", now);
            Check(en != null && en.Name == "_Z521554.JPG" && !en.IsDir && en.Size == 5979434 &&
                en.Stamp == (long)(new DateTime(2026, 12, 6, 1, 13, 0) - new DateTime(1970, 1, 1)).TotalSeconds, "LIST line (NAS)");
            en = RemoteSource.ParseListLine("drwxrwxrwx   3 0        0            4096 Dec  6 01:00 @Recycle", now);
            Check(en != null && en.IsDir && en.Name == "@Recycle", "LIST folder line");
            en = RemoteSource.ParseListLine("-rw-r--r-- 1 lps lps        12345 Mar 02  2024 old photo.jpg", now);
            Check(en != null && en.Name == "old photo.jpg" && en.Size == 12345, "LIST line with year and space in the name");
            en = RemoteSource.ParseListLine("-rw-r--r-- 1 owner 77 Dec 31 23:59 a.jpg", new DateTime(2027, 1, 1, 0, 5, 0));
            Check(en != null && en.Stamp == (long)(new DateTime(2026, 12, 31, 23, 59, 0) - new DateTime(1970, 1, 1)).TotalSeconds, "December seen in January is last year");
            Check(RemoteSource.ParseListLine("lrwxrwxrwx 1 a b 4 Dec  6 01:00 link -> x.jpg", now) == null, "links ignored");
            en = RemoteSource.ParseListLine("12-06-26  01:15PM              5781719 DSC_0001.JPG", now);
            Check(en != null && en.Name == "DSC_0001.JPG" && en.Size == 5781719 &&
                en.Stamp == (long)(new DateTime(2026, 12, 6, 13, 15, 0) - new DateTime(1970, 1, 1)).TotalSeconds, "DOS LIST line");
            en = RemoteSource.ParseMlsdLine("modify=20261206001539;perm=adfr;size=5781719;type=file;UNIX.mode=0666; _Z521556.JPG");
            Check(en != null && en.Name == "_Z521556.JPG" && en.Size == 5781719 && !en.IsDir &&
                en.Stamp == (long)(new DateTime(2026, 12, 6, 0, 15, 39) - new DateTime(1970, 1, 1)).TotalSeconds, "MLSD line");
            Check(RemoteSource.ParseMlsdLine("modify=20261206001538;type=cdir; .") == null, "MLSD current folder ignored");
            Check(RemoteSource.SkippedFolder("@Recycle") && RemoteSource.SkippedFolder("#recycle") && !RemoteSource.SkippedFolder("DCIM"), "recycle bins skipped");
        }

        private static void QrTests()
        {
            // the same reference as linux/tests/test_qr.py (checked against the "qrcode" library and a QR reader)
            string[] reference = { "1111111001001100001111111", "1000001000101111001000001", "1011101011111001001011101", "1011101011000101101011101", "1011101010000010001011101", "1000001010010001101000001", "1111111010101010101111111", "0000000011000011100000000", "1011111001110101101111100", "1000010110111110010000010", "1110101100101101001101011", "0010110011000000100010001", "0111111011010100001110111", "1000100011001110000001010", "1011011001000001010101011", "1010000101101001000001001", "1010111011001100111110100", "0000000010100010100011100", "1111111001011000101011111", "1000001011110011100011000", "1011101011110001111111111", "1011101010101101101110111", "1011101011000110010000101", "1000001001001100101111001", "1111111010001011011111111",  };
            bool[,] m = QrCode.Encode("http://192.168.50.1:81");
            bool same = m.GetLength(0) == reference.Length;
            for (int y = 0; same && y < reference.Length; y++)
                for (int x = 0; x < reference.Length; x++)
                    if (m[y, x] != (reference[y][x] == '1')) same = false;
            Check(same, "QR symbol identical to the reference (and to the Python encoder)");
            Check(QrCode.Encode("http://192.168.50.1").GetLength(0) == 25 && QrCode.Encode(new string('x', 100)).GetLength(0) == 41 &&
                QrCode.Encode(new string('x', 213)).GetLength(0) == 57, "QR sizes");
            bool tooLong = false;
            try { QrCode.Encode(new string('x', 214)); } catch (ArgumentException) { tooLong = true; }
            Check(tooLong, "text too long for version 10 refused");
            // start screen cards: the same texts as linux/tests/test_startqr.py
            Check(StartQr.WifiText("LPS-Basic", "password1") == "WIFI:T:WPA;S:LPS-Basic;P:password1;;", "Wi-Fi QR text");
            Check(StartQr.WifiText("a;b,c:d\"e\\f", "p;w") == "WIFI:T:WPA;S:a\\;b\\,c\\:d\\\"e\\\\f;P:p\\;w;;", "Wi-Fi QR text escaped");
            Check(StartQr.WifiText("Open", "") == "WIFI:T:nopass;S:Open;;", "open Wi-Fi QR text");
            Check(StartQr.FtpText("192.168.50.1", 21, "camera", "camera") == "ftp://camera:camera@192.168.50.1/", "LPS Send QR text");
            Check(StartQr.FtpText("192.168.1.5", 2121, "a b", "p@ss:w/rd%") == "ftp://a%20b:p%40ss%3Aw%2Frd%25@192.168.1.5:2121/", "LPS Send QR text encoded");
            Check(StartQr.FtpText("10.0.0.1", 21, "anonymous", "") == "ftp://anonymous@10.0.0.1/", "LPS Send QR without password");
            StartQr.Card card = StartQr.Make(StartQr.Send, new[] { new KeyValuePair<string, string>("ftp://camera:camera@192.168.50.1/", "192.168.50.1") });
            Check(card != null && card.Title == "LPS Send" && card.Entries.Count == 1 && card.Entries[0].Caption == "192.168.50.1", "LPS Send card");
            Check(StartQr.Make(StartQr.Settings, new[] { new KeyValuePair<string, string>(new string('x', 400), "too long") }) == null, "card without codes");
        }

        private static string lastDisposition = "";   // Content-Disposition of the last Http answer

        private static int Http(int port, string method, string path, string password, string body, bool header, out string text)
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + path);
            r.Method = method;
            r.Proxy = null;
            r.Timeout = 10000;
            r.KeepAlive = false;
            if (password != null) r.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("any:" + password));
            if (header) r.Headers["X-Requested-With"] = "lps-basic";
            if (body != null)
            {
                byte[] b = Encoding.UTF8.GetBytes(body);
                r.ContentType = "application/json";
                r.ContentLength = b.Length;
                using (Stream s = r.GetRequestStream()) s.Write(b, 0, b.Length);
            }
            else if (method == "POST") r.ContentLength = 0;
            HttpWebResponse resp;
            try { resp = (HttpWebResponse)r.GetResponse(); }
            catch (WebException ex) { resp = (HttpWebResponse)ex.Response; if (resp == null) throw; }
            lastDisposition = resp.Headers["Content-Disposition"] ?? "";
            using (resp)
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                text = sr.ReadToEnd();
                return (int)resp.StatusCode;
            }
        }

        private static void WebTests()
        {
            List<string> e = new List<string>();
            Config c = Config.Parse("[Services]\nftp_server = builtin\n", e);
            Check(c.WebEditor && c.WebPort == 80 && c.WebPassword == "livephotoshow" && c.WebDefaultPassword, "[Web] defaults: on, port 80, password livephotoshow");
            c = Config.Parse("[Services]\nftp_server = builtin\n[Web]\npassword =\n", e = new List<string>());
            Check(e.Count == 0 && c.WebPassword == "livephotoshow" && c.WebDefaultPassword, "empty page password = livephotoshow (page on)");
            c = Config.Parse("[Services]\nftp_server = builtin\n[Web]\npassword = own-pass\n", e = new List<string>());
            Check(e.Count == 0 && c.WebPassword == "own-pass" && !c.WebDefaultPassword, "own page password");
            foreach (string[] pw4 in new string[][] { new[] { "abcd", "abcd" }, new[] { new string('x', 64), new string('x', 64) },
                new[] { "p\u00e0ss w\u00f6rd", "p\u00e0ss w\u00f6rd" }, new[] { "a;b#c=d:e", "a;b#c=d:e" }, new[] { "\" spaced \"", " spaced " },
                new[] { "\u65e5\u672c\u8a9e\ud83d\ude00", "\u65e5\u672c\u8a9e\ud83d\ude00" } })
            {
                c = Config.Parse("[Services]\nftp_server = builtin\n[Web]\npassword = " + pw4[0] + "\n", e = new List<string>());
                Check(e.Count == 0 && c.WebPassword == pw4[1], "page password of any kind: " + pw4[1]);
            }
            Check(Config.WebPasswordProblem(new string('x', 60) + "\ud83d\ude00\ud83d\ude00\ud83d\ude00\ud83d\ude00") == "", "64 characters with emoji (counted as characters)");
            e = Errors("[Services]\nftp_server = builtin\n[Web]\npassword = abc\n");
            Check(Has(e, "[Web] password must be 4 to 64 characters."), "short page password");
            e = Errors("[Services]\nftp_server = builtin\n[Web]\npassword = " + new string('x', 65) + "\n");
            Check(Has(e, "[Web] password must be 4 to 64 characters."), "long page password");
            e = Errors("[Services]\nftp_server = builtin\n[Web]\npassword = ab\tcd\n");
            Check(Has(e, "[Web] password must not contain control characters"), "control character in the page password");
            e = Errors("[Services]\nftp_server = builtin\n[Web]\nport = 21\n");
            Check(Has(e, "[Web] port = 21 is already used by the FTP server"), "page port = FTP port");
            Check(IniFile.Parse(WebSettings.DefaultText()).Get("Web", "password") == "livephotoshow" &&
                Config.Parse(WebSettings.DefaultText(), e = new List<string>()).WebDefaultPassword && e.Count == 0,
                "first start: default file with the page password livephotoshow");

            string dir = Path.Combine(Path.GetTempPath(), "lps-web-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "lps-basic.ini");
            string good = "[Services]\r\nftp_server = builtin\r\n[Web]\r\npassword = secret123\r\n";
            File.WriteAllText(path, good);
            int restarts = 0;
            c = Config.Load(path, e = new List<string>());
            // A busy port far from the FTP ports (21, 50000 - 50100): the next ports after it are free candidates.
            TcpListener busy = null;
            for (int p = 41000; busy == null && p < 42000; p += 37)
            {
                TcpListener t = new TcpListener(IPAddress.Loopback, p);
                t.ExclusiveAddressUse = true;
                try { t.Start(); busy = t; } catch (SocketException) { }
            }
            c.WebPort = ((IPEndPoint)busy.LocalEndpoint).Port;                 // [Web] port used by another program
            WebSettings web = new WebSettings(path, c, delegate { Interlocked.Increment(ref restarts); });
            try
            {
                web.Start(IPAddress.Loopback, 300);
                Check(web.Running && web.Port > c.WebPort, "busy [Web] port: the next free port (" + web.Port + ")");
                int port = web.Port;
                string text;
                Check(Http(port, "GET", "/", null, null, false, out text) == 401, "page needs the password");
                Check(Http(port, "GET", "/", "wrong-pass", null, false, out text) == 401, "wrong password refused");
                Check(Http(port, "GET", "/", "secret123", null, false, out text) == 200 && text.Contains("/api/schema") && text.Contains("id=\"expert\"") && !text.Contains("{{"), "form page served");
                Check(Http(port, "GET", "/favicon.ico", null, null, false, out text) == 200, "icon without password");
                Check(Http(port, "GET", "/logo.png", null, null, false, out text) == 200 && text.Contains("PNG"), "logo of the page header without password");
                Check(Http(port, "GET", "/api/info", "secret123", null, false, out text) == 200 && text.Contains("\"platform\":\"windows\"") && text.Contains("\"restart\"") &&
                    text.Contains("\"website\":\"https://www.andreavivoda.com/\"") && text.Contains("\"here\":\"on this PC\""), "info: " + text);
                Check(Http(port, "GET", "/api/schema", "secret123", null, false, out text) == 200 && text.Contains("\"platform\":\"windows\"") && text.Contains("\"dhcp_server\"") &&
                    !text.Contains("\"AccessPoint\"") && !text.Contains("\"overrides\"") && !text.Contains("\"platforms\""), "schema of Windows");
                Check(Http(port, "GET", "/api/settings", "secret123", null, false, out text) == 200 && text.Contains("ftp_server = builtin"), "settings loaded");
                Check(Http(port, "GET", "/api/values", "secret123", null, false, out text) == 200 && text.Contains("\"Services.ftp_server\":\"builtin\"") &&
                    text.Contains("\"Transition.duration_ms\":\"800\"") && text.Contains("\"errors\":[]"), "values with the defaults of missing lines");
                string revision = System.Text.RegularExpressions.Regex.Match(text, "\"revision\":\"([0-9a-f]{24})\"").Groups[1].Value;
                Check(revision == SettingsSchema.Revision(good), "revision of the file");
                Check(Http(port, "POST", "/api/validate", "secret123", "{\"changes\":{\"FTP server.port\":\"0\"}}", true, out text) == 200 &&
                    text.Contains("\"field\":\"FTP server.port\"") && text.Contains("\"code\":\"range\"") && text.Contains("Write a port number"), "validate: problem on its field with a hint: " + text);
                Check(Http(port, "POST", "/api/validate", "secret123", "{\"changes\":{\"FTP server.nonsense\":\"1\"}}", true, out text) == 400, "unknown setting refused");
                Check(Http(port, "POST", "/api/validate", "secret123", "{\"changes\":{\"FTP server.user\":\"a\\nb\"}}", true, out text) == 400, "value on two lines refused");
                Check(Http(port, "POST", "/api/validate", "secret123", "{\"changes\": [1", true, out text) == 400, "bad JSON refused");
                Check(Http(port, "POST", "/api/save", "secret123", "{\"revision\":\"" + revision + "\",\"changes\":{\"FTP server.port\":\"0\"}}", true, out text) == 422 &&
                    File.ReadAllText(path) == good, "form: a value with an error is not saved");
                Check(Http(port, "POST", "/api/save", "secret123", "{\"revision\":\"old\",\"changes\":{\"FTP server.port\":\"2121\"}}", true, out text) == 409 &&
                    text.Contains("changed meanwhile") && File.ReadAllText(path) == good, "form: changed meanwhile, not saved");
                Check(Http(port, "POST", "/api/save", "secret123", "{\"revision\":\"" + revision + "\",\"changes\":{\"FTP server.port\":\"2121\"}}", false, out text) == 403, "save needs the page's header");
                Check(Http(port, "POST", "/api/save", "secret123", "{\"revision\":\"" + revision + "\",\"changes\":{\"Services.ftp_server\":\"builtin\"}}", true, out text) == 200 &&
                    text.Contains("\"unchanged\":true") && File.ReadAllText(path) == good && restarts == 0, "form: nothing changed, nothing written, no restart");
                Check(Http(port, "POST", "/api/save", "secret123", "{\"revision\":\"" + revision + "\",\"changes\":{\"FTP server.port\":\"2121\"}}", true, out text) == 200 &&
                    File.ReadAllText(path).Contains("[FTP server]\r\nport = 2121\r\n") && File.Exists(path + ".previous") && Soon(() => restarts == 1), "form: saved (CRLF, previous kept), program restarts");
                Check(Http(port, "POST", "/api/check", "secret123", "{\"text\":\"[Display]\\ntipe = 1\\n\"}", true, out text) == 200 && text.Contains("unknown setting") &&
                    text.Contains("\"values\":{"), "check lists errors, with the values (Import)");
                Check(Http(port, "POST", "/api/save-text", "secret123", "{\"text\":\"[Display]\\ntipe = 1\\n\"}", true, out text) == 422 && File.ReadAllText(path).Contains("port = 2121"), "file with errors not saved");
                string now = File.ReadAllText(path);
                Check(Http(port, "POST", "/api/save-text", "secret123", "{\"revision\":\"" + SettingsSchema.Revision(now) + "\",\"text\":" + WebSettings.Js(now.Replace("\r\n", "\n")) + "}", true, out text) == 200 &&
                    text.Contains("\"unchanged\":true") && restarts == 1, "expert: the same text is not written, no restart");
                Check(Http(port, "POST", "/api/save-text", "secret123", "{\"revision\":\"old\",\"text\":\"[Services]\\nftp_server = builtin\\n\"}", true, out text) == 409, "expert: changed meanwhile");
                Check(Http(port, "POST", "/api/save-text", "secret123", "{\"text\":\"[Services]\\nftp_server = builtin\\n[Web]\\npassword = secret123\\n[FTP server]\\nport = 2122\\n\"}", true, out text) == 200 &&
                    File.ReadAllText(path).Contains("port = 2122\r\n") && Soon(() => restarts == 2), "expert: saved, program restarts");
                Check(Http(port, "GET", "/api/defaults", "secret123", null, false, out text) == 200 && text.Contains("password = secret123") && text.Contains("\"values\":{"), "defaults keep the page password");
                Check(Http(port, "POST", "/api/restart", "secret123", null, false, out text) == 403 && restarts == 2, "Restart needs the page's header");
                Check(Http(port, "POST", "/api/restart", "secret123", null, true, out text) == 200 && Soon(() => restarts == 3), "Restart starts the program again");

                // Delete photos: only photo files of the program's folder, also in sub-folders
                string photos = Path.Combine(dir, "photos");
                Directory.CreateDirectory(Path.Combine(photos, "100NZ6"));
                File.WriteAllBytes(Path.Combine(photos, "a.jpg"), new byte[1000]);
                File.WriteAllBytes(Path.Combine(photos, "b.NEF"), new byte[3000]);
                File.WriteAllBytes(Path.Combine(photos, "notes.txt"), new byte[10]);
                File.WriteAllBytes(Path.Combine(photos, "100NZ6\\c.JPG"), new byte[500]);
                File.WriteAllBytes(Path.Combine(photos, ".d.jpg.1234abcd.lps-upload"), new byte[50]);   // upload in progress
                string oldTemp = Path.Combine(photos, ".e.jpg.1234abcd.lps-upload");                   // upload ended long ago
                File.WriteAllBytes(oldTemp, new byte[70]);
                File.SetLastWriteTimeUtc(oldTemp, DateTime.UtcNow.AddHours(-1));
                c.SourceFolder = photos;
                web.RemoteCache = Path.Combine(dir, "cache");
                Check(Http(port, "GET", "/api/photos", "secret123", null, false, out text) == 200 && text.Contains("\"count\":4,\"bytes\":4570") &&
                    text.Contains("\"note\":\"\""), "photos counted: " + text);
                Check(Http(port, "POST", "/api/delete-photos", "secret123", null, false, out text) == 403 && File.Exists(Path.Combine(photos, "a.jpg")), "delete needs the page's header");
                Check(Http(port, "POST", "/api/delete-photos", "wrong-pass", null, true, out text) == 401, "delete needs the password");
                Check(Http(port, "POST", "/api/delete-photos", "secret123", null, true, out text) == 200 && text.Contains("\"deleted\":4,\"bytes\":4570,\"failed\":0"), "photos deleted: " + text);
                List<string> left = new List<string>();
                foreach (string f in Directory.GetFileSystemEntries(photos)) left.Add(Path.GetFileName(f));
                left.Sort(StringComparer.Ordinal);
                Check(string.Join("|", left.ToArray()) == ".d.jpg.1234abcd.lps-upload|notes.txt", "other files and the upload in progress kept, empty sub-folder removed: " + string.Join("|", left.ToArray()));
                c.BuiltinFtpServer = false;                                                            // the folder of another FTP program: the same rules
                File.WriteAllBytes(Path.Combine(photos, "x.jpg"), new byte[10]);
                Check(Http(port, "POST", "/api/delete-photos", "secret123", null, true, out text) == 200 && text.Contains("\"deleted\":1,\"bytes\":10,") &&
                    !File.Exists(Path.Combine(photos, "x.jpg")) && File.Exists(Path.Combine(photos, "notes.txt")), "photos deleted in the folder of another FTP program: " + text);
                c.SourceFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);    // never in a main folder
                Check(Http(port, "GET", "/api/photos", "secret123", null, false, out text) == 200 && text.Contains("\"count\":0") &&
                    text.Contains("a main folder of this computer"), "no photos deleted in the profile folder: " + text);
                Check(Photos.MainFolder("C:\\") && Photos.MainFolder("D:\\") && Photos.MainFolder("\\\\server\\share") && Photos.MainFolder("") &&
                    !Photos.MainFolder("C:\\Camera") && !Photos.MainFolder(photos), "main folders");
                c.SourceFolder = photos;
                c.BuiltinFtpServer = true;

                // device name, free space, Export / Import
                c.DeviceName = "Studio <PC>";
                Check(Http(port, "GET", "/api/info", "secret123", null, false, out text) == 200 && text.Contains("\"device_name\":\"Studio \\u003cPC\\u003e\"") &&
                    text.Contains("\"export\"") && text.Contains("\"import\""), "device name (escaped) and Export / Import: " + text);
                Check(Http(port, "GET", "/api/space", "secret123", null, false, out text) == 200 && text.Contains("\"warn\":2147483648") &&
                    !text.Contains("\"free\":-1") && text.Contains("\"error\":\"\""), "free space: " + text);
                Check(Http(port, "GET", "/api/download", "secret123", null, false, out text) == 200 && text == File.ReadAllText(path) &&
                    System.Text.RegularExpressions.Regex.IsMatch(lastDisposition, "^attachment; filename=\"lps-basic-Studio-PC-[0-9]{8}-[0-9]{6}\\.ini\"$"),
                    "download of the saved file: " + lastDisposition);
                Check(Http(port, "POST", "/api/export", "secret123", null, false, out text) == 403, "copy on the device needs the page's header");
                Check(Http(port, "POST", "/api/export", "secret123", null, true, out text) == 200 && text.Contains("\"name\":\"lps-basic-Studio-PC-"), "copy saved on the device: " + text);
                string[] copies = Directory.GetFiles(WebSettings.ExportFolder(path));
                Check(copies.Length == 1 && File.ReadAllText(copies[0]) == File.ReadAllText(path) && Path.GetDirectoryName(copies[0]) == Path.Combine(dir, "lps-basic-exports"),
                    "the copy is next to the settings file");
                string copyName = Path.GetFileName(copies[0]);
                Check(Http(port, "GET", "/api/exports", "secret123", null, false, out text) == 200 && text.Contains("\"name\":" + WebSettings.Js(copyName)), "copies listed: " + text);
                Check(Http(port, "GET", "/api/exports/" + copyName, "secret123", null, false, out text) == 200 && text.Contains("port = 2122"), "copy read for Import");
                Check(Http(port, "GET", "/api/exports/lps-basic-x%2F..%2F..%2Flps-basic.ini", "secret123", null, false, out text) == 404 &&
                    Http(port, "GET", "/api/exports/lps-basic.ini", "secret123", null, false, out text) == 404, "only copies of the export folder can be read");
                Check(Http(port, "POST", "/api/delete-export", "secret123", "{\"name\":\"lps-basic.ini\"}", true, out text) == 404 &&
                    Http(port, "POST", "/api/delete-export", "secret123", "{\"name\":\"lps-basic-x/../../lps-basic.ini\"}", true, out text) == 404 &&
                    Http(port, "POST", "/api/delete-export", "secret123", "{\"name\":5}", true, out text) == 404 && File.Exists(path), "delete: only copies of the export folder");
                Check(Http(port, "POST", "/api/delete-export", "secret123", "{\"name\":" + WebSettings.Js(copyName) + "}", false, out text) == 403, "delete needs the header of the page");
                Check(Http(port, "POST", "/api/delete-export", "secret123", "{\"name\":" + WebSettings.Js(copyName) + "}", true, out text) == 200 &&
                    Http(port, "GET", "/api/exports", "secret123", null, false, out text) == 200 && !text.Contains(copyName), "copy deleted: " + text);
                Check(Http(port, "POST", "/api/delete-export", "secret123", "{\"name\":" + WebSettings.Js(copyName) + "}", true, out text) == 404, "deleted copy: gone");
            }
            finally
            {
                web.Stop();
                busy.Stop();
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        private static void FtpLimitTests()
        {
            string root = Path.Combine(Path.GetTempPath(), "lps-ftp-" + Guid.NewGuid().ToString("N"));
            int port = FreeTcpPort();
            List<string> events = new List<string>();
            FtpServer srv = new FtpServer(IPAddress.Loopback, port, "cam", "secret", 52020, 52030, root, null,
                delegate(string e) { lock (events) events.Add(e); }, 2);
            srv.Start();
            try
            {
                FtpClient a = new FtpClient(), b = new FtpClient();
                string answer;
                a.Connect("127.0.0.1", port, 5000); a.Login("cam", "secret", out answer);
                b.Connect("127.0.0.1", port, 5000); b.Login("cam", "secret", out answer);
                Check(a.ListLines("LIST").Count == 0, "data connections do not count");
                bool refused = false;
                FtpClient c = new FtpClient();
                try { c.Connect("127.0.0.1", port, 5000); }
                catch (FtpReplyException ex) { refused = ex.Code == 421; }
                c.Dispose();
                Check(refused, "third client refused with 421");
                lock (events) Check(events.Exists(delegate(string s) { return s.Contains("refused: already 2 connected"); }), "refusal shown on the start screen");
                b.Dispose();
                bool accepted = false;
                for (int i = 0; i < 50 && !accepted; i++)
                {
                    FtpClient d = new FtpClient();
                    try { d.Connect("127.0.0.1", port, 5000); accepted = d.Login("cam", "secret", out answer); }
                    catch (FtpReplyException) { Thread.Sleep(50); }
                    finally { d.Dispose(); }
                }
                Check(accepted, "accepted again after a client has left");
                a.Dispose();
            }
            finally
            {
                srv.Stop();
                try { Directory.Delete(root, true); } catch (Exception) { }
            }
        }

        private static void RemoteSourceTests()
        {
            RemoteConfigTests();
            // the built-in FTP server plays the NAS (it answers LIST only, like servers without MLSD)
            string root = Path.Combine(Path.GetTempPath(), "lps-remote-" + Guid.NewGuid().ToString("N"));
            string share = Path.Combine(root, "share"), cache = Path.Combine(root, "cache");
            Directory.CreateDirectory(share);
            int port = FreeTcpPort();
            FtpServer srv = new FtpServer(IPAddress.Loopback, port, "nas", "secret", 52040, 52060, share, null, null);
            srv.Start();
            DateTime t0 = DateTime.Now.AddHours(-1);
            Action<string, byte[], int> put = delegate(string rel, byte[] data, int minutes)
            {
                string p = Path.Combine(share, rel.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.WriteAllBytes(p, data);
                File.SetLastWriteTime(p, t0.AddMinutes(minutes));
            };
            List<string> got = new List<string>();
            Func<string, bool, bool, string, RemoteSource> make = delegate(string path, bool subfolders, bool existing, string password)
            {
                string text = "[Services]\nftp_server = external\n[Source]\nlocation = ftp://127.0.0.1:" + port + path +
                    "\nremote_user = nas\nremote_password = " + password + "\ninclude_subfolders = " + (subfolders ? "true" : "false") +
                    "\nshow_existing_at_start = " + (existing ? "true" : "false") + "\npoll_interval_seconds = 0.5\n";
                List<string> e = new List<string>();
                Config c = Config.Parse(text, e);
                Check(e.Count == 0, "remote test settings: " + string.Join(" | ", e.ToArray()));
                RemoteSource s = new RemoteSource(c, cache, delegate(string p) { lock (got) got.Add(p); }, null);
                s.PrepareCache();
                return s;
            };
            try
            {
                byte[] newest = MakeJpeg(200, 100, 1, false);
                put("old.jpg", MakeJpeg(64, 48, 1, false), 1);
                RemoteSource s = make("/", false, false, "secret");
                s.Connect();
                Check(!s.Client.Mlsd, "built-in server: LIST is used");
                Check(s.Poll() == null, "photos already on the server are ignored");
                put("a.jpg", MakeJpeg(64, 48, 1, false), 2);
                put("b.jpg", newest, 3);
                string p1 = s.Poll();
                Check(p1 != null && Path.GetFileName(p1) == "b.jpg" && File.ReadAllBytes(p1).Length == newest.Length, "newest of a burst downloaded");
                Check(s.Poll() == null, "older photo of the burst superseded");
                Check(got.Count == 1, "download notification");
                byte[] full = MakeJpeg(600, 400, 1, false);
                put("c.jpg", MakeJpeg(64, 48, 1, false), 4);
                byte[] half = new byte[full.Length / 2];
                Array.Copy(full, half, half.Length);
                put("d.jpg", half, 5);
                string p2 = s.Poll();
                Check(p2 != null && Path.GetFileName(p2) == "c.jpg", "incomplete newest: the newest complete one meanwhile");
                Check(s.Poll() == null, "incomplete photo waits");
                put("d.jpg", full, 6);
                string p3 = s.Poll();
                Check(p3 != null && Path.GetFileName(p3) == "d.jpg", "downloaded when complete");
                Check(s.StatusLines()[0].Contains("connected, 5 photos in the folder"), "status line: " + s.StatusLines()[0]);
                Check(Directory.GetFiles(cache, "*" + RemoteSource.TempSuffix).Length == 0, "no temporary file left in the cache");
                s.Stop();

                put("DCIM/100/x.jpg", MakeJpeg(64, 48, 1, false), 10);
                put("@Recycle/y.jpg", MakeJpeg(64, 48, 1, false), 20);
                s = make("/", true, true, "secret");
                s.Connect();
                string p4 = s.Poll();
                Check(p4 != null && Path.GetFileName(p4) == "x.jpg", "sub-folders, recycle bin skipped: " + p4);
                s.Stop();

                s = make("/", false, false, "wrong");
                bool loginRefused = false;
                try { s.Connect(); }
                catch (Exception ex) { loginRefused = RemoteSource.Describe(ex).Contains("login refused for user 'nas'"); }
                Check(loginRefused, "wrong password reported");
                s = make("/missing", false, false, "secret");
                bool missing = false;
                try { s.Connect(); }
                catch (Exception ex) { missing = RemoteSource.Describe(ex).Contains("folder /missing not found"); }
                Check(missing, "missing folder reported");

                s = make("/", false, false, "secret");
                s.Start();
                for (int i = 0; i < 100 && !s.StatusLines()[0].Contains("connected"); i++) Thread.Sleep(50);
                Check(s.StatusLines()[0].Contains("connected") && s.Problems().Count == 0, "thread connects: " + s.StatusLines()[0]);
                lock (got) got.Clear();
                put("live.jpg", MakeJpeg(64, 48, 1, false), 30);
                for (int i = 0; i < 100; i++) { lock (got) if (got.Count > 0) break; Thread.Sleep(50); }
                lock (got) Check(got.Count == 1 && Path.GetFileName(got[0]) == "live.jpg", "thread downloads a new photo");
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                s.Stop();
                Check(sw.ElapsedMilliseconds < 3000, "stops quickly");
            }
            finally
            {
                srv.Stop();
                try { Directory.Delete(root, true); } catch (Exception) { }
            }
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
