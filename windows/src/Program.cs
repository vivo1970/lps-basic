using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("Live Photo Show Basic")]
[assembly: AssemblyProduct("Live Photo Show Basic")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace LpsBasic
{
    public static class Program
    {
        public const string DefaultConfigName = "lps-basic.ini";

        [STAThread]
        public static int Main(string[] args)
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            string cfgPath = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(exeDir, DefaultConfigName);

            if (!File.Exists(cfgPath))
            {
                try
                {
                    WriteDefaultConfig(cfgPath);
                    MessageBox.Show("A configuration file has been created:\n\n" + cfgPath +
                        "\n\nCheck the [Services] and [Network] sections (and [Source] folder if you use an external FTP server), " +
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

            using (Mutex single = new Mutex(false, "LpsBasic.SingleInstance"))
            {
                // One instance only. Wait briefly so that a restart right after closing still works.
                bool owned;
                try { owned = single.WaitOne(10000, false); }
                catch (AbandonedMutexException) { owned = true; } // previous instance crashed
                if (!owned)
                {
                    MessageBox.Show("Live Photo Show Basic is already running. Press Esc in its window to close it.",
                        AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }

                Log.Init(cfg.LogFile, cfg.LogLevel, exeDir);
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
                single.ReleaseMutex();
                return rc;
            }
        }

        private static void WriteDefaultConfig(string path)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LpsBasic.default.ini"))
            {
                if (s == null) throw new InvalidOperationException("Default configuration resource is missing.");
                using (FileStream fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    s.CopyTo(fs);
            }
        }
    }
}
