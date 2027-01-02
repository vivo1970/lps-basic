using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace LpsBasic
{
    /// <summary>The JSON reader and writer of the program (texts up to 16 MB).</summary>
    public static class JsonText
    {
        public static JavaScriptSerializer Make()
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 16 * 1024 * 1024;
            return js;
        }
    }

    /// <summary>Small bounded log file next to the program. Never throws.</summary>
    public static class Log
    {
        private static readonly object gate = new object();
        private static string path;
        private static int level = 2;
        private const long MaxBytes = 1024 * 1024;

        public static void Init(bool enabled, int logLevel, string preferredDir)
        {
            level = logLevel;
            path = null;
            if (!enabled) return;
            string[] dirs = new string[]
            {
                preferredDir,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LPS-Basic")
            };
            foreach (string dir in dirs)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string p = Path.Combine(dir, "lps-basic.log");
                    using (new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
                    path = p;
                    return;
                }
                catch (Exception) { }
            }
        }

        public static string FilePath { get { return path; } }
        public static void Info(string format, params object[] args) { Write(2, "INFO ", format, args); }
        public static void Warn(string format, params object[] args) { Write(1, "WARN ", format, args); }
        public static void Error(string format, params object[] args) { Write(0, "ERROR", format, args); }

        private static void Write(int lvl, string tag, string format, object[] args)
        {
            if (path == null || lvl > level) return;
            try
            {
                string msg = args != null && args.Length > 0 ? string.Format(format, args) : format;
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + tag + " " + msg + Environment.NewLine;
                lock (gate)
                {
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > MaxBytes)
                    {
                        string old = path + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
            }
            catch (Exception) { }
        }
    }

    internal static class Native
    {
        public const uint ES_CONTINUOUS = 0x80000000;
        public const uint ES_SYSTEM_REQUIRED = 0x00000001;
        public const uint ES_DISPLAY_REQUIRED = 0x00000002;

        public static readonly IntPtr HWND_TOP = IntPtr.Zero;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

        [DllImport("kernel32.dll")]
        public static extern uint SetThreadExecutionState(uint flags);

        // window frame colours (Windows 10 2004+: dark mode; Windows 11: any caption and text colour)
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_CAPTION_COLOR = 35;
        public const int DWMWA_TEXT_COLOR = 36;

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
