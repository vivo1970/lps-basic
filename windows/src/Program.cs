using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("Live Photo Show Basic")]
[assembly: AssemblyProduct("Live Photo Show Basic")]
[assembly: AssemblyVersion("0.3.4.0")]
[assembly: AssemblyFileVersion("0.3.4.0")]

namespace LpsBasic
{
    public static class Program
    {
        public const string DefaultConfigName = "lps-basic.ini";

        /// <summary>Used by the installer: creates the settings file (with its own settings page password) if it is
        /// missing, then exits without opening a window.</summary>
        public const string CreateConfigOption = "--create-config";

        /// <summary>The settings file used when none is given on the command line.</summary>
        public static string DefaultConfigPath(string exeDir)
        {
            return DefaultConfigPath(exeDir,
                new string[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                               Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) },
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), File.Exists);
        }

        /// <summary>A file next to the program wins (the zip copy, or a file put there on purpose). A program installed
        /// under Program Files (by the installer), where it cannot write, uses ProgramData\LPS-Basic\lps-basic.ini:
        /// one file for all users of the PC. Otherwise the file is created next to the program.</summary>
        public static string DefaultConfigPath(string exeDir, string[] programFiles, string commonAppData, Func<string, bool> exists)
        {
            string next = Path.Combine(exeDir, DefaultConfigName);
            if (exists(next)) return next;
            string dir = Path.GetFullPath(exeDir).TrimEnd('\\') + "\\";
            foreach (string pf in programFiles)
            {
                if (string.IsNullOrEmpty(pf)) continue;
                string root = Path.GetFullPath(pf).TrimEnd('\\') + "\\";
                if (dir.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(Path.Combine(commonAppData, "LPS-Basic"), DefaultConfigName);
            }
            return next;
        }

        private static int CreateConfig(string path)
        {
            try
            {
                if (File.Exists(path)) return 0;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                WriteDefaultConfig(path);
                return 0;
            }
            catch (Exception) { return 1; }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            if (args.Length > 0 && args[0] == CreateConfigOption) return CreateConfig(DefaultConfigPath(exeDir));
            string cfgPath = args.Length > 0 ? Path.GetFullPath(args[0]) : DefaultConfigPath(exeDir);

            if (!File.Exists(cfgPath))
            {
                try
                {
                    WriteDefaultConfig(cfgPath);
                    MessageBox.Show("A configuration file has been created:\n\n" + cfgPath +
                        "\n\nCheck the [Services] and [Network] sections (and [Source] location if you use an external FTP server), " +
                        "then start Live Photo Show Basic again.",
                        AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Cannot create the configuration file " + cfgPath + ":\n" + ex.Message,
                        AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return 0;
            }

            // One copy only, checked before anything else (a second copy must not rewrite the settings file or
            // open windows). Global: also against a copy started by another Windows user on this PC.
            Mutex single = null;
            bool owned = false;
            try
            {
                single = new Mutex(false, @"Global\LpsBasic.SingleInstance");
                // wait briefly so that a restart right after closing still works
                try { owned = single.WaitOne(10000, false); }
                catch (AbandonedMutexException) { owned = true; } // previous copy crashed
            }
            catch (UnauthorizedAccessException) { }              // created by a copy of another user
            if (!owned)
            {
                if (single != null) single.Dispose();
                MessageBox.Show("Live Photo Show Basic is already running on this PC. Press Esc in its window to close it.",
                    AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }
            try { return Run(cfgPath, exeDir); }
            finally
            {
                single.ReleaseMutex();
                single.Dispose();
            }
        }

        private static int Run(string cfgPath, string exeDir)
        {
            string upgradeNote = UpgradeConfig(cfgPath);

            // The configuration is checked before anything runs: with any error Live Photo Show Basic does not start.
            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            List<string> errors = new List<string>();
            Config cfg = Config.Load(cfgPath, errors);
            if (errors.Count > 0)
            {
                ProblemWindow pw = new ProblemWindow(cfgPath, errors, null, 0);
                pw.ShowDialog();
                if (pw.Result != ProblemWindow.Outcome.ConfigFixed) return 2;
                cfg = pw.FixedConfig;
            }
            List<string> warnings = new List<string>();   // run-time notes shown on the start screen
            // an update of the settings file only goes to the log; a failure is shown on the start screen
            if (upgradeNote != null && upgradeNote.StartsWith(UpgradeFailed, StringComparison.Ordinal)) warnings.Add(upgradeNote);

            {
                Log.Init(cfg.LogFile, cfg.LogLevel, Path.GetDirectoryName(cfgPath));   // next to the settings file
                if (upgradeNote != null) Log.Info(upgradeNote);
                Log.Info("{0} {1} starting. Config: {2}", AppInfo.Name, AppInfo.Version, cfgPath);
                if (cfg.BuiltinFtpServer && cfg.SourceFolder.Length == 0)
                {
                    // the built-in FTP server needs a folder: use Pictures\LPS-Basic unless one is configured
                    cfg.SourceFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "LPS-Basic");
                    Log.Info("Photo folder not set: using {0}", cfg.SourceFolder);
                }
                if (cfg.BuiltinFtpServer)
                {
                    try { Directory.CreateDirectory(cfg.SourceFolder); }
                    catch (Exception ex) { warnings.Add("Cannot create the photo folder " + cfg.SourceFolder + ": " + ex.Message); }
                }
                Log.Info("Services: FTP {0}, DHCP {1}, Wi-Fi access point external",
                    cfg.BuiltinFtpServer ? "built-in" : "external", cfg.BuiltinDhcpServer ? "built-in" : "external");

                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Log.Error("Unhandled exception: {0}", e.ExceptionObject);
                };

                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                {
                    Log.Error("UI exception (continuing): {0}", e.Exception);
                    e.Handled = true; // a live presentation must keep running
                };
                int rc = app.Run(new MainWindow(cfg, warnings, cfgPath));
                Log.Info("Exit.");
                return rc;
            }
        }

        /// <summary>A settings file written by an older version gets the new settings and comments of this version,
        /// with all its values kept (the old file stays as .previous). Returns a note for the log (an update) or for the
        /// start screen (a failure), or null.</summary>
        private const string UpgradeFailed = "Cannot update the settings file to this version: ";

        private static string UpgradeConfig(string path)
        {
            try
            {
                string old = File.ReadAllText(path, System.Text.Encoding.UTF8);
                string text = UpgradedText(old, WebSettings.DefaultText(), WebSettings.NewPassword());
                if (text == null) return null;
                WebSettings.Save(path, text);
                return "The settings file was updated to this version (your values are kept; the old file is " +
                    Path.GetFileName(path) + ".previous).";
            }
            catch (Exception ex)
            {
                return UpgradeFailed + ex.Message;
            }
        }

        /// <summary>The upgraded text, or null when the file is already up to date or cannot be read safely
        /// (lines with errors: the check shows them first). A file from before the settings page gets its own password.</summary>
        public static string UpgradedText(string old, string template, string newPassword)
        {
            if (old.Length > 0 && old[0] == '\uFEFF') old = old.Substring(1);
            IniFile ini = IniFile.Parse(old);
            if (ini.HasStructuralProblems) return null;
            string text = Config.Upgrade(old, template);
            bool hasPassword = false;
            foreach (string[] e in ini.Entries())
                if (string.Equals(e[0], "Web", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e[1], "password", StringComparison.OrdinalIgnoreCase)) hasPassword = true;
            if (!hasPassword) text = Config.SetValue(text, "Web", "password", newPassword);
            if (Normalized(text) == Normalized(old)) return null;
            return text;
        }

        private static string Normalized(string s)
        {
            string[] lines = s.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            for (int i = 0; i < lines.Length; i++) lines[i] = lines[i].TrimEnd();
            return string.Join("\n", lines);
        }

        private static void WriteDefaultConfig(string path)
        {
            // with its own password, so that the settings page in the browser works from the start
            string text = Config.SetValue(WebSettings.DefaultText(), "Web", "password", WebSettings.NewPassword());
            using (FileStream fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                byte[] b = new System.Text.UTF8Encoding(false).GetBytes(text);
                fs.Write(b, 0, b.Length);
            }
        }
    }
}
