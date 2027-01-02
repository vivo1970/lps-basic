using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace LpsBasic
{
    /// <summary>
    /// The photos stored by Live Photo Show Basic, for "Delete photos" of the settings page. Same rules as
    /// linux/lpsbasic/photos.py: the folder of the photos shown (the built-in FTP server's folder, the folder of another
    /// FTP program with ftp_server = external, or the cache of the photos downloaded from another FTP server), never a
    /// main folder (the root of a disk, or the user's profile folder), and only photo files (the extensions of [Source]
    /// plus common photo and RAW types, and temporary files of uploads that ended long ago), also in sub-folders; empty
    /// sub-folders are removed afterwards. Other files are kept. The page shows the number and the folder and asks first.
    /// </summary>
    public static class Photos
    {
        public static readonly string[] PhotoExtensions = {
            "jpg", "jpeg", "jpe", "heic", "heif", "hif", "png", "tif", "tiff", "webp",
            // RAW files that cameras often send together with the JPEG
            "nef", "nrw", "cr2", "cr3", "crw", "arw", "srf", "sr2", "raf", "rw2", "rwl", "orf", "dng", "pef", "srw",
            "x3f", "3fr", "iiq", "erf", "mos", "mrw", "kdc"
        };
        private static readonly string[] TempSuffixes = { ".lps-part", ".lps-upload" };
        private const double TempMinAgeSeconds = 120;   // a temporary file this recent may still be an upload in progress
        private const int MaxDepth = 8;

        public sealed class Result
        {
            public List<string> Folders = new List<string>();
            public string Note = "";
            public int Count;          // photos found (count) or deleted (delete)
            public long Bytes;
            public int Failed;
        }

        /// <summary>The folders that hold the photos shown; note = why nothing can be deleted.</summary>
        public static List<string> Folders(Config cfg, string remoteCache, out string note)
        {
            note = "";
            List<string> list = new List<string>();
            if (cfg.RemoteSource) list.Add(remoteCache);
            else if (MainFolder(cfg.SourceFolder))
                note = "The photo folder is " + cfg.SourceFolder + ", a main folder of this computer: Live Photo Show Basic does not " +
                       "delete photos there. Choose a folder only for the photos, or delete them by hand.";
            else list.Add(cfg.SourceFolder);
            return list;
        }

        /// <summary>The root of a disk or a share, or the user's profile folder: Delete photos never deletes there.</summary>
        public static bool MainFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return true;
            try
            {
                string d = Path.GetFullPath(folder).TrimEnd('\\', '/');
                string root = Path.GetPathRoot(Path.GetFullPath(folder)) ?? "";
                if (d.Length <= root.TrimEnd('\\', '/').Length) return true;
                string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
                return profile.Length > 0 && string.Equals(d, profile, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return true; }
        }

        public sealed class Space
        {
            public string Folder = "";
            public long Free = -1, Total = -1;   // bytes; -1 = unknown
            public string Error = "";
        }

        /// <summary>Free space of the disk where the photos are stored (the photo folder, also of another FTP program,
        /// or the cache of the photos downloaded with location = ftp://...). A folder not created yet: its parent.</summary>
        public static Space FreeSpace(Config cfg, string remoteCache)
        {
            Space s = new Space();
            s.Folder = cfg.RemoteSource ? remoteCache : cfg.SourceFolder;
            if (string.IsNullOrEmpty(s.Folder)) { s.Error = "no photo folder"; return s; }
            try
            {
                string dir = Path.GetFullPath(s.Folder);
                while (dir != null && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir);
                if (dir == null) { s.Error = "the folder is not available"; return s; }
                ulong free, total, totalFree;
                if (!GetDiskFreeSpaceEx(dir, out free, out total, out totalFree))
                {
                    s.Error = new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return s;
                }
                s.Free = (long)free;
                s.Total = (long)total;
            }
            catch (Exception ex) { s.Error = ex.Message; }
            return s;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetDiskFreeSpaceEx(string directory, out ulong freeForUser, out ulong total, out ulong totalFree);

        public static Result Count(Config cfg, string remoteCache) { return Run(cfg, remoteCache, false); }

        public static Result Delete(Config cfg, string remoteCache) { return Run(cfg, remoteCache, true); }

        private static Result Run(Config cfg, string remoteCache, bool delete)
        {
            Result r = new Result();
            r.Folders = Folders(cfg, remoteCache, out r.Note);
            HashSet<string> exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string e in PhotoExtensions) exts.Add(e);
            foreach (string e in cfg.Extensions) exts.Add(e);
            DateTime now = DateTime.UtcNow;
            foreach (string folder in r.Folders)
            {
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                List<FileInfo> files = new List<FileInfo>();
                Collect(new DirectoryInfo(folder), 0, exts, now, files);
                foreach (FileInfo f in files)
                {
                    if (!delete) { r.Count++; r.Bytes += f.Length; continue; }
                    long size = f.Length;
                    try
                    {
                        if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                        f.Delete();
                        r.Count++;
                        r.Bytes += size;
                    }
                    catch (Exception) { r.Failed++; }
                }
                if (delete) RemoveEmptySubfolders(new DirectoryInfo(folder), true);
            }
            return r;
        }

        private static void Collect(DirectoryInfo dir, int depth, HashSet<string> exts, DateTime now, List<FileInfo> files)
        {
            FileSystemInfo[] entries;
            try { entries = dir.GetFileSystemInfos(); }
            catch (Exception) { return; }
            foreach (FileSystemInfo e in entries)
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;   // links and junctions are not followed
                DirectoryInfo d = e as DirectoryInfo;
                if (d != null)
                {
                    if (depth < MaxDepth) Collect(d, depth + 1, exts, now, files);
                    continue;
                }
                FileInfo f = (FileInfo)e;
                if (IsPhoto(f, exts, now)) files.Add(f);
            }
        }

        private static bool IsPhoto(FileInfo f, HashSet<string> exts, DateTime now)
        {
            string name = f.Name;
            foreach (string s in TempSuffixes)
                if (name.EndsWith(s, StringComparison.OrdinalIgnoreCase))
                    return (now - f.LastWriteTimeUtc).TotalSeconds >= TempMinAgeSeconds;
            int dot = name.LastIndexOf('.');
            return dot >= 0 && exts.Contains(name.Substring(dot + 1));
        }

        private static void RemoveEmptySubfolders(DirectoryInfo dir, bool isRoot)
        {
            DirectoryInfo[] subs;
            try { subs = dir.GetDirectories(); }
            catch (Exception) { return; }
            foreach (DirectoryInfo d in subs)
                if ((d.Attributes & FileAttributes.ReparsePoint) == 0) RemoveEmptySubfolders(d, false);
            if (isRoot) return;
            try { if (dir.GetFileSystemInfos().Length == 0) dir.Delete(); }
            catch (Exception) { }
        }

        public static string SizeText(long n)
        {
            if (n >= 1024L * 1024 * 1024) return (n / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB";
            if (n >= 1024L * 1024) return (n / (1024.0 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";
            return ((n + 1023) / 1024).ToString(System.Globalization.CultureInfo.InvariantCulture) + " KB";
        }
    }
}
