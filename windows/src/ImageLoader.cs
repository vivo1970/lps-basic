using System;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LpsBasic
{
    public sealed class CanvasInfo
    {
        public readonly int Width;   // pixels of the logical presentation area (after screen rotation)
        public readonly int Height;
        public CanvasInfo(int w, int h) { Width = w; Height = h; }
    }

    public sealed class FileCandidate
    {
        public string Path;
        public string Name;
        public long Size;
        public long WriteTicks;
        public long CreateTicks;
        public long Stamp;
        public string Key { get { return Size + "|" + WriteTicks + "|" + CreateTicks; } }
    }

    public sealed class LoadedImage
    {
        public BitmapSource Bitmap;   // frozen, upright, ready to display with Stretch=Uniform
        public string FileName;
        public int SourceWidth;
        public int SourceHeight;
    }

    public enum LoadStatus { Ok, Incomplete, Rejected }

    public sealed class LoadOutcome
    {
        public LoadStatus Status;
        public string Reason = "";
        public LoadedImage Image;
        public static LoadOutcome Fail(LoadStatus s, string reason)
        {
            LoadOutcome o = new LoadOutcome();
            o.Status = s; o.Reason = reason;
            return o;
        }
    }

    /// <summary>
    /// Turns a candidate file into a displayable bitmap: stability check, exclusive read into memory,
    /// structural validation and decoding of the same bytes, orientation. Runs on the worker thread.
    /// </summary>
    public static class ImageLoader
    {
        private const long MaxFileBytes = 400L * 1024 * 1024;

        public static LoadOutcome Load(FileCandidate c, Config cfg, CanvasInfo canvas, WaitHandle stop)
        {
            try
            {
                FileInfo fi = new FileInfo(c.Path);
                if (!fi.Exists) return LoadOutcome.Fail(LoadStatus.Incomplete, "file disappeared");
                if (fi.Length == 0) return LoadOutcome.Fail(LoadStatus.Incomplete, "empty file");
                if (fi.Length > MaxFileBytes) return LoadOutcome.Fail(LoadStatus.Rejected, "file larger than 400 MB");
                long size = fi.Length, write = fi.LastWriteTimeUtc.Ticks;

                if (cfg.StabilityMs > 0 && stop.WaitOne(cfg.StabilityMs))
                    return LoadOutcome.Fail(LoadStatus.Incomplete, "stopping");
                fi.Refresh();
                if (!fi.Exists || fi.Length != size || fi.LastWriteTimeUtc.Ticks != write)
                    return LoadOutcome.Fail(LoadStatus.Incomplete, "file is still changing");

                byte[] data;
                try
                {
                    // FileShare.Read fails while a writer (FTP server) still holds the file open for writing.
                    using (FileStream fs = new FileStream(c.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (fs.Length != size) return LoadOutcome.Fail(LoadStatus.Incomplete, "file is still changing");
                        data = new byte[size];
                        int got = 0;
                        while (got < data.Length)
                        {
                            int n = fs.Read(data, got, data.Length - got);
                            if (n <= 0) break;
                            got += n;
                        }
                        if (got != data.Length) return LoadOutcome.Fail(LoadStatus.Incomplete, "short read");
                    }
                }
                catch (IOException ex)
                {
                    return LoadOutcome.Fail(LoadStatus.Incomplete, "file not readable yet (" + ex.Message + ")");
                }
                catch (UnauthorizedAccessException ex)
                {
                    return LoadOutcome.Fail(LoadStatus.Incomplete, "access denied (" + ex.Message + ")");
                }

                fi.Refresh();
                if (!fi.Exists || fi.Length != size || fi.LastWriteTimeUtc.Ticks != write)
                    return LoadOutcome.Fail(LoadStatus.Incomplete, "file changed while reading");

                int len = data.Length;
                ValidationResult v = ImageValidation.Validate(data, len);
                if (v.Verdict == Verdict.Incomplete) return LoadOutcome.Fail(LoadStatus.Incomplete, v.Reason);
                if (v.Verdict == Verdict.Invalid) return LoadOutcome.Fail(LoadStatus.Rejected, v.Reason);

                int exif = 1;
                if (v.Kind == ImageKind.Jpeg) exif = ExifOrientation.ReadTiff(data, v.ExifTiffOffset, len);
                else if (cfg.HeicOrientation == HeicOrientation.Exif) exif = ExifOrientation.ReadHeic(data, len);

                LoadedImage img = Decode(data, len, exif, cfg, canvas);
                img.FileName = c.Name;
                LoadOutcome ok = new LoadOutcome();
                ok.Status = LoadStatus.Ok;
                ok.Image = img;
                return ok;
            }
            catch (RejectException ex)
            {
                return LoadOutcome.Fail(LoadStatus.Rejected, ex.Message);
            }
            catch (Exception ex)
            {
                string hint = ex is NotSupportedException || ex is System.Runtime.InteropServices.COMException || ex is FileFormatException
                    ? " (for HEIC install the Microsoft HEIF and HEVC video extensions)" : "";
                return LoadOutcome.Fail(LoadStatus.Rejected, "decoding failed: " + ex.Message + hint);
            }
        }

        private sealed class RejectException : Exception
        {
            public RejectException(string m) : base(m) { }
        }

        /// <summary>Decodes the validated bytes, scales down to the screen if configured, and applies EXIF/match-screen orientation once.</summary>
        public static LoadedImage Decode(byte[] data, int len, int exifOrientation, Config cfg, CanvasInfo canvas)
        {
            int w, h;
            using (MemoryStream probe = new MemoryStream(data, 0, len, false))
            {
                BitmapDecoder dec = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                BitmapFrame f = dec.Frames[0];
                w = f.PixelWidth; h = f.PixelHeight;
            }
            if (w <= 0 || h <= 0) throw new RejectException("invalid image dimensions");
            if ((double)w * h > cfg.MaxMegapixels * 1000000.0)
                throw new RejectException(string.Format("image has {0:F1} Mpx, limit is {1:F0} Mpx", (double)w * h / 1e6, cfg.MaxMegapixels));

            BitmapImage bi = new BitmapImage();
            using (MemoryStream ms = new MemoryStream(data, 0, len, false))
            {
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                if (cfg.ScaleToScreen && canvas != null)
                {
                    int limit = Math.Max(canvas.Width, canvas.Height);
                    if (limit >= 64 && Math.Max(w, h) > limit)
                    {
                        if (w >= h) bi.DecodePixelWidth = limit; else bi.DecodePixelHeight = limit;
                    }
                }
                bi.EndInit();
            }
            bi.Freeze();

            BitmapSource result = bi;
            int rotate = 0;
            bool flip = false;
            ExifToTransform(exifOrientation, out flip, out rotate);

            if (cfg.MatchScreenOrientation && canvas != null && canvas.Width > 0 && canvas.Height > 0)
            {
                bool swapped = rotate == 90 || rotate == 270;
                int dw = swapped ? bi.PixelHeight : bi.PixelWidth;
                int dh = swapped ? bi.PixelWidth : bi.PixelHeight;
                bool imagePortrait = dh > dw, imageLandscape = dw > dh;
                bool canvasPortrait = canvas.Height > canvas.Width;
                if ((imagePortrait && !canvasPortrait) || (imageLandscape && canvasPortrait))
                    rotate = (rotate + (cfg.MatchRotationClockwise ? 90 : 270)) % 360;
            }

            result = ApplyTransform(result, flip, rotate);
            LoadedImage li = new LoadedImage();
            li.Bitmap = result;
            li.SourceWidth = w;
            li.SourceHeight = h;
            return li;
        }

        /// <summary>EXIF orientation (1-8) as "mirror horizontally first, then rotate clockwise".</summary>
        public static void ExifToTransform(int orientation, out bool flipHorizontal, out int rotateClockwise)
        {
            flipHorizontal = false;
            rotateClockwise = 0;
            switch (orientation)
            {
                case 2: flipHorizontal = true; break;
                case 3: rotateClockwise = 180; break;
                case 4: flipHorizontal = true; rotateClockwise = 180; break;
                case 5: flipHorizontal = true; rotateClockwise = 270; break;
                case 6: rotateClockwise = 90; break;
                case 7: flipHorizontal = true; rotateClockwise = 90; break;
                case 8: rotateClockwise = 270; break;
            }
        }

        public static BitmapSource ApplyTransform(BitmapSource src, bool flipHorizontal, int rotateClockwise)
        {
            if (!flipHorizontal && rotateClockwise == 0) return src;
            BitmapSource s = src;
            if (flipHorizontal) s = new TransformedBitmap(s, new ScaleTransform(-1, 1));
            if (rotateClockwise != 0) s = new TransformedBitmap(s, new RotateTransform(rotateClockwise));
            CachedBitmap cached = new CachedBitmap(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            cached.Freeze();
            return cached;
        }
    }
}
