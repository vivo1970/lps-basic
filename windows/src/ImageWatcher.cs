using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace LpsBasic
{
    /// <summary>
    /// One worker thread: scans the source folder periodically, picks the newest new/changed file, loads it
    /// only when it is complete and valid, and hands it to the presenter. No queue: only the newest valid image counts.
    /// </summary>
    public sealed class ImageWatcher
    {
        private const int MaxTriesPerTick = 4;
        private const long IncompleteGiveUpMs = 60000;

        private readonly Config cfg;
        private readonly Func<CanvasInfo> canvas;
        private readonly Action<LoadedImage> onImage;
        private readonly Action<string> onStatus;

        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly ManualResetEvent idle = new ManualResetEvent(true);
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        // path -> revision key already handled (baseline, shown, superseded or rejected)
        private readonly Dictionary<string, string> seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // path -> revision that was found incomplete, and since when (ms)
        private sealed class IncompleteInfo { public string Key; public long FirstMs; }
        private readonly Dictionary<string, IncompleteInfo> incompleteSince = new Dictionary<string, IncompleteInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private Thread thread;
        private bool baselineDone;
        private string lastStatus = "";

        public ImageWatcher(Config cfg, Func<CanvasInfo> canvas, Action<LoadedImage> onImage, Action<string> onStatus)
        {
            this.cfg = cfg;
            this.canvas = canvas;
            this.onImage = onImage;
            this.onStatus = onStatus ?? delegate(string s) { };
            baselineDone = cfg.ShowExistingAtStart;
        }

        public void Start()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "LPS-Watcher";
            thread.Start();
        }

        public void Stop()
        {
            stop.Set();
            Thread t = thread;
            if (t != null && t.IsAlive && Thread.CurrentThread != t) t.Join(3000);
        }

        /// <summary>Called by the presenter when the transition has finished and a new image may be prepared.</summary>
        public void SignalIdle() { idle.Set(); }

        /// <summary>Scan now instead of waiting for the next poll (called when the built-in FTP server has received a file).</summary>
        public void Wake() { wake.Set(); }

        private void Run()
        {
            Log.Info("Watcher started. Folder: {0}", cfg.SourceFolder);
            int intervalMs = (int)(cfg.PollIntervalSeconds * 1000);
            while (!stop.WaitOne(0))
            {
                try { Tick(); }
                catch (Exception ex) { Log.Error("Scan failed: {0}", ex); }
                if (WaitHandle.WaitAny(new WaitHandle[] { stop, wake }, intervalMs) == 0) break;
            }
            Log.Info("Watcher stopped.");
        }

        /// <summary>One polling pass. Returns true if an image was presented. Public for tests.</summary>
        public bool Tick()
        {
            List<FileCandidate> files;
            try
            {
                files = Scan();
                SetStatus("");
            }
            catch (Exception ex)
            {
                SetStatus("Source folder not available: " + ex.Message);
                return false;
            }

            if (!baselineDone)
            {
                foreach (FileCandidate f in files) seen[f.Path] = f.Key;
                baselineDone = true;
                Log.Info("Baseline: {0} existing file(s) ignored.", files.Count);
                return false;
            }

            Prune(files);
            List<FileCandidate> fresh = new List<FileCandidate>();
            foreach (FileCandidate f in files)
            {
                string key;
                if (!seen.TryGetValue(f.Path, out key) || key != f.Key) fresh.Add(f);
            }
            if (fresh.Count == 0) return false;
            fresh.Sort(delegate(FileCandidate a, FileCandidate b)
            {
                int c = b.Stamp.CompareTo(a.Stamp);
                return c != 0 ? c : string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
            });

            int tries = 0;
            for (int i = 0; i < fresh.Count && tries < MaxTriesPerTick; i++)
            {
                FileCandidate c = fresh[i];
                tries++;
                // do not prepare the next frame while a transition is still running
                while (!idle.WaitOne(200)) { if (stop.WaitOne(0)) return false; }
                if (stop.WaitOne(0)) return false;

                Stopwatch sw = Stopwatch.StartNew();
                LoadOutcome r = ImageLoader.Load(c, cfg, canvas(), stop);
                if (stop.WaitOne(0)) return false;

                if (r.Status == LoadStatus.Ok)
                {
                    // everything older than the presented image is superseded
                    for (int j = i; j < fresh.Count; j++) seen[fresh[j].Path] = fresh[j].Key;
                    Log.Info("Showing {0} ({1}x{2}, loaded in {3} ms)", c.Name, r.Image.SourceWidth, r.Image.SourceHeight, sw.ElapsedMilliseconds);
                    idle.Reset();
                    onImage(r.Image);
                    return true;
                }

                if (r.Status == LoadStatus.Rejected)
                {
                    seen[c.Path] = c.Key;
                    Log.Warn("Rejected {0}: {1}", c.Name, r.Reason);
                }
                else
                {
                    long now = clock.ElapsedMilliseconds;
                    IncompleteInfo info;
                    if (!incompleteSince.TryGetValue(c.Path, out info) || info.Key != c.Key)
                    {
                        info = new IncompleteInfo();
                        info.Key = c.Key;
                        info.FirstMs = now;
                        incompleteSince[c.Path] = info;
                    }
                    if (now - info.FirstMs > IncompleteGiveUpMs)
                    {
                        seen[c.Path] = c.Key;
                        Log.Warn("Giving up on {0}: still incomplete after {1} s ({2})", c.Name, IncompleteGiveUpMs / 1000, r.Reason);
                    }
                    else
                    {
                        Log.Info("Not ready: {0} ({1}); will retry.", c.Name, r.Reason);
                    }
                }
            }
            return false;
        }

        private void Prune(List<FileCandidate> files)
        {
            HashSet<string> present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FileCandidate f in files) present.Add(f.Path);
            List<string> gone = new List<string>();
            foreach (string p in seen.Keys) if (!present.Contains(p)) gone.Add(p);
            foreach (string p in gone) seen.Remove(p);
            List<string> goneInc = new List<string>();
            foreach (string p in incompleteSince.Keys) if (!present.Contains(p)) goneInc.Add(p);
            foreach (string p in goneInc) incompleteSince.Remove(p);
        }

        private void SetStatus(string s)
        {
            if (s == lastStatus) return;
            lastStatus = s;
            if (s.Length > 0) Log.Warn(s);
            onStatus(s);
        }

        /// <summary>include_subfolders: how many levels below the photo folder are watched (as on Android and Linux).</summary>
        public const int MaxSubfolderDepth = 8;

        private List<FileCandidate> Scan()
        {
            DirectoryInfo dir = new DirectoryInfo(cfg.SourceFolder);
            if (!dir.Exists) throw new DirectoryNotFoundException("'" + cfg.SourceFolder + "' not found");
            List<FileCandidate> list = new List<FileCandidate>();
            Collect(dir, 0, list);
            return list;
        }

        /// <summary>Photos of one folder and (include_subfolders) of its sub-folders. Names starting with "." (hidden,
        /// such as uploads in progress), links to other folders and sub-folders that cannot be read are skipped.</summary>
        private void Collect(DirectoryInfo dir, int depth, List<FileCandidate> list)
        {
            foreach (FileSystemInfo item in dir.EnumerateFileSystemInfos())
            {
                if (item.Name.StartsWith(".")) continue;
                DirectoryInfo sub = item as DirectoryInfo;
                if (sub != null)
                {
                    if (!cfg.IncludeSubfolders || depth >= MaxSubfolderDepth || (sub.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    try { Collect(sub, depth + 1, list); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (System.Security.SecurityException) { }
                    continue;
                }
                FileInfo fi = item as FileInfo;
                if (fi == null) continue;
                string ext = fi.Extension;
                if (ext.Length < 2) continue;
                if (!cfg.Extensions.Contains(ext.Substring(1).ToLowerInvariant())) continue;
                FileCandidate c = new FileCandidate();
                c.Path = fi.FullName;
                c.Name = fi.Name;
                c.Size = fi.Length;
                c.WriteTicks = fi.LastWriteTimeUtc.Ticks;
                c.CreateTicks = fi.CreationTimeUtc.Ticks;
                switch (cfg.LatestBy)
                {
                    case LatestBy.Created: c.Stamp = c.CreateTicks; break;
                    case LatestBy.Modified: c.Stamp = c.WriteTicks; break;
                    default: c.Stamp = Math.Max(c.CreateTicks, c.WriteTicks); break;
                }
                list.Add(c);
            }
        }
    }
}
