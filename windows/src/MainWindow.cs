using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace LpsBasic
{
    /// <summary>Full-screen black stage with two image layers; transitions are GPU-composited WPF animations.</summary>
    public sealed class MainWindow : Window
    {
        private readonly Config cfg;
        private readonly List<string> warnings;
        private readonly string configPath;
        private DispatcherTimer startupTimer;
        private DateTime problemSince = DateTime.MinValue;   // MinValue = no problem at the moment
        private bool problemWindowOpen;
        private readonly Grid outer = new Grid();
        private readonly Grid stage = new Grid();
        private readonly Image imgA = new Image();
        private readonly Image imgB = new Image();
        private readonly TextBlock statusText = new TextBlock();
        private readonly Random rng = new Random();
        private Image current;
        private ImageWatcher watcher;
        private NetworkServices services;
        private DispatcherTimer statusTimer;
        private volatile CanvasInfo canvasInfo = new CanvasInfo(1920, 1080);
        private bool imageShown;
        private string sourceStatus = "";
        private TransitionType lastRandom = TransitionType.Cut;
        private bool started;

        public MainWindow(Config cfg, List<string> warnings, string configPath)
        {
            this.cfg = cfg;
            this.warnings = warnings;
            this.configPath = configPath;

            Title = AppInfo.Name;
            Background = new SolidColorBrush(cfg.BackgroundColor);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            if (cfg.Fullscreen)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                Topmost = cfg.AlwaysOnTop;
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = 0; Top = 0; Width = 640; Height = 360;
                Opacity = 0; // invisible until it has been moved to its monitor (avoids a visible jump)
                if (cfg.HideCursor) Cursor = Cursors.None;
            }
            else
            {
                Width = cfg.WindowWidth;
                Height = cfg.WindowHeight;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            outer.ClipToBounds = true;
            outer.Background = Background;
            stage.HorizontalAlignment = HorizontalAlignment.Center;
            stage.VerticalAlignment = VerticalAlignment.Center;
            stage.ClipToBounds = true;
            stage.RenderTransformOrigin = new Point(0.5, 0.5);
            stage.RenderTransform = new RotateTransform(cfg.ScreenRotation);

            foreach (Image img in new Image[] { imgA, imgB })
            {
                img.Stretch = Stretch.Uniform;
                img.StretchDirection = StretchDirection.Both;
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                img.RenderTransform = new TranslateTransform();
                stage.Children.Add(img);
            }
            current = imgA;

            statusText.Foreground = new SolidColorBrush(Color.FromRgb(150, 150, 150));
            statusText.TextAlignment = TextAlignment.Center;
            statusText.TextWrapping = TextWrapping.Wrap;
            statusText.HorizontalAlignment = HorizontalAlignment.Center;
            statusText.VerticalAlignment = VerticalAlignment.Center;
            statusText.Margin = new Thickness(40);
            statusText.Visibility = cfg.ShowStatusText ? Visibility.Visible : Visibility.Collapsed;
            Panel.SetZIndex(statusText, 100);
            stage.Children.Add(statusText);

            outer.Children.Add(stage);
            Content = outer;

            outer.SizeChanged += delegate { UpdateStage(); };
            Loaded += OnLoaded;
            KeyDown += OnKeyDown;
            Closing += delegate { Shutdown(); };
        }

        // The window is positioned in device pixels only after it is loaded: before that WPF does not yet
        // know the monitor DPI and would interpret the pixel size as device-independent units.
        // If Windows reports a DPI change (monitor with another scaling), place the window again.
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (cfg.Fullscreen && IsLoaded)
                Dispatcher.BeginInvoke(new Action(PlaceFullscreen), DispatcherPriority.Send);
        }

        private void PlaceFullscreen()
        {
            Forms.Screen[] screens = Forms.Screen.AllScreens;
            Forms.Screen target = Forms.Screen.PrimaryScreen;
            if (cfg.Monitor >= 1)
            {
                if (cfg.Monitor <= screens.Length) target = screens[cfg.Monitor - 1];
                else
                {
                    string w = "Monitor " + cfg.Monitor + " not found (" + screens.Length + " available); using primary.";
                    warnings.Add(w);
                    Log.Warn(w);
                }
            }
            System.Drawing.Rectangle b = target.Bounds;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(hwnd, cfg.AlwaysOnTop ? Native.HWND_TOPMOST : Native.HWND_TOP,
                b.X, b.Y, b.Width, b.Height, Native.SWP_NOACTIVATE);
            Opacity = 1;
            Log.Info("Fullscreen on {0} ({1}x{2} px at {3},{4})", target.DeviceName, b.Width, b.Height, b.X, b.Y);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (cfg.Fullscreen) PlaceFullscreen();
            if (cfg.KeepAwake)
                Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_DISPLAY_REQUIRED | Native.ES_SYSTEM_REQUIRED);
            UpdateStage();
            LoadStartImage();
            UpdateStatusText();
            Activate();

            if (started) return;
            started = true;
            watcher = new ImageWatcher(cfg, delegate { return canvasInfo; }, OnWatcherImage, OnWatcherStatus);
            watcher.Start();
            services = new NetworkServices(cfg,
                delegate(string path) { ImageWatcher w = watcher; if (w != null) w.Wake(); },
                delegate { Dispatcher.BeginInvoke(new Action(UpdateStatusText)); });
            services.Start();

            // addresses and service states can change (access point plugged in later): refresh the start screen
            statusTimer = new DispatcherTimer();
            statusTimer.Interval = TimeSpan.FromSeconds(3);
            statusTimer.Tick += delegate
            {
                if (imageShown) statusTimer.Stop();
                else UpdateStatusText();
            };
            statusTimer.Start();

            // Problems that do not solve themselves within startup_timeout_seconds (before the first photo) open the
            // problem window. Each problem period is timed from when it started; "Keep waiting" restarts the time.
            if (cfg.StartupTimeoutSeconds > 0)
            {
                startupTimer = new DispatcherTimer();
                startupTimer.Interval = TimeSpan.FromSeconds(1);
                startupTimer.Tick += delegate { CheckStartupProblems(); };
                startupTimer.Start();
            }
        }

        private List<string> CurrentProblems()
        {
            List<string> list = new List<string>();
            if (imageShown) return list;
            if (services != null) list.AddRange(services.Problems());
            if (sourceStatus.Length > 0) list.Add(sourceStatus);
            return list;
        }

        private void CheckStartupProblems()
        {
            if (imageShown) { startupTimer.Stop(); return; }
            if (problemWindowOpen) return;
            List<string> problems = CurrentProblems();
            if (problems.Count == 0) { problemSince = DateTime.MinValue; return; }
            if (problemSince == DateTime.MinValue) problemSince = DateTime.UtcNow;
            int waited = (int)(DateTime.UtcNow - problemSince).TotalSeconds;
            if (waited < cfg.StartupTimeoutSeconds) return;

            problemWindowOpen = true;
            Log.Warn("Not ready after {0} s: {1}", waited, string.Join(" | ", problems.ToArray()));
            ProblemWindow pw = new ProblemWindow(configPath, new List<string>(), CurrentProblems, waited);
            pw.Owner = this;
            pw.ShowDialog();
            problemWindowOpen = false;
            switch (pw.Result)
            {
                case ProblemWindow.Outcome.Exit:
                    Log.Info("Exit chosen in the problem window.");
                    Close();
                    break;
                case ProblemWindow.Outcome.ConfigFixed:
                    Restart();
                    break;
                case ProblemWindow.Outcome.KeepWaiting:
                    problemSince = DateTime.UtcNow;
                    break;
                default:
                    problemSince = DateTime.MinValue;
                    break;
            }
        }

        /// <summary>Starts a new instance with the (corrected) configuration file and closes this one.</summary>
        private void Restart()
        {
            try
            {
                Log.Info("Configuration changed: restarting.");
                Process.Start(Assembly.GetExecutingAssembly().Location, "\"" + configPath + "\"");
                Close();
            }
            catch (Exception ex) { Log.Error("Restart failed: {0}", ex.Message); }
        }

        private void UpdateStage()
        {
            double w = outer.ActualWidth, h = outer.ActualHeight;
            if (w < 1 || h < 1) return;
            bool swap = cfg.ScreenRotation == 90 || cfg.ScreenRotation == 270;
            stage.Width = swap ? h : w;
            stage.Height = swap ? w : h;
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            canvasInfo = new CanvasInfo((int)Math.Round(stage.Width * dpi.DpiScaleX), (int)Math.Round(stage.Height * dpi.DpiScaleY));
            statusText.FontSize = Math.Max(14, stage.Height / 40);
            Log.Info("Stage {0}x{1} px (layout {2:F0}x{3:F0}, scale {4:F2})",
                canvasInfo.Width, canvasInfo.Height, stage.Width, stage.Height, dpi.DpiScaleX);
        }

        private void LoadStartImage()
        {
            if (cfg.StartImage.Length == 0) return;
            try
            {
                BitmapImage bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(Path.GetFullPath(cfg.StartImage));
                bi.EndInit();
                bi.Freeze();
                current.Source = bi;
                statusText.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                string w = "start_image could not be loaded: " + ex.Message;
                warnings.Add(w);
                Log.Warn(w);
            }
        }

        // ---- status text on the start screen

        private void OnWatcherStatus(string s)
        {
            Dispatcher.BeginInvoke(new Action(delegate { sourceStatus = s; UpdateStatusText(); }));
        }

        private void UpdateStatusText()
        {
            if (imageShown || !cfg.ShowStatusText || (current.Source != null && cfg.StartImage.Length > 0)) return;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(AppInfo.Name + " " + AppInfo.Version);
            sb.AppendLine();
            if (cfg.SourceFolder.Length == 0) sb.AppendLine("No source folder configured. Edit the [Source] section of lps-basic.ini.");
            else if (sourceStatus.Length > 0) sb.AppendLine(sourceStatus);
            else sb.AppendLine("Waiting for the first photo in " + cfg.SourceFolder);
            if (services != null)
            {
                List<string> lines = services.StatusLines();
                if (lines.Count > 0) sb.AppendLine();
                foreach (string l in lines) sb.AppendLine(l);
            }
            int n = 0;
            foreach (string w in warnings)
            {
                if (n++ >= 6) { sb.AppendLine("..."); break; }
                sb.AppendLine("! " + w);
            }
            sb.AppendLine();
            sb.AppendLine("Settings: " + configPath + "   (Esc = quit)");
            statusText.Text = sb.ToString().TrimEnd();
        }

        // ---- presentation

        private void OnWatcherImage(LoadedImage img)
        {
            Dispatcher.BeginInvoke(new Action(delegate { Present(img); }));
        }

        private TransitionType ChooseTransition()
        {
            if (cfg.Transition != TransitionType.Random) return cfg.Transition;
            List<TransitionType> set = cfg.RandomSet;
            if (set.Count == 1) return set[0];
            TransitionType t;
            do { t = set[rng.Next(set.Count)]; } while (t == lastRandom);
            lastRandom = t;
            return t;
        }

        private static void Reset(Image img)
        {
            img.BeginAnimation(UIElement.OpacityProperty, null);
            TranslateTransform tt = (TranslateTransform)img.RenderTransform;
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.BeginAnimation(TranslateTransform.YProperty, null);
            tt.X = 0; tt.Y = 0;
            img.Opacity = 1;
        }

        private void Present(LoadedImage li)
        {
            Image prev = current;
            Image next = (current == imgA) ? imgB : imgA;
            TransitionType t = ChooseTransition();

            Reset(next);
            Reset(prev);
            next.Source = li.Bitmap;
            Panel.SetZIndex(next, 2);
            Panel.SetZIndex(prev, 1);
            current = next;
            imageShown = true;
            statusText.Visibility = Visibility.Collapsed;

            bool done = false;
            Action finish = delegate
            {
                if (done) return;
                done = true;
                Reset(next);
                Reset(prev);
                prev.Source = null;
                if (watcher != null) watcher.SignalIdle();
            };

            if (t == TransitionType.Cut || cfg.TransitionMs <= 0)
            {
                finish();
                return;
            }

            Duration dur = new Duration(TimeSpan.FromMilliseconds(cfg.TransitionMs));
            double W = Math.Max(1, stage.ActualWidth), H = Math.Max(1, stage.ActualHeight);
            TranslateTransform nt = (TranslateTransform)next.RenderTransform;
            TranslateTransform pt = (TranslateTransform)prev.RenderTransform;
            IEasingFunction ease = new CubicEase { EasingMode = EasingMode.EaseInOut };

            switch (t)
            {
                case TransitionType.Fade:
                {
                    DoubleAnimation a = new DoubleAnimation(0, 1, dur);
                    a.Completed += delegate { finish(); };
                    next.Opacity = 0;
                    next.BeginAnimation(UIElement.OpacityProperty, a);
                    break;
                }
                case TransitionType.SlideLeft:
                    Slide(nt, pt, TranslateTransform.XProperty, W, -W, dur, ease, finish); break;
                case TransitionType.SlideRight:
                    Slide(nt, pt, TranslateTransform.XProperty, -W, W, dur, ease, finish); break;
                case TransitionType.SlideUp:
                    Slide(nt, pt, TranslateTransform.YProperty, H, -H, dur, ease, finish); break;
                case TransitionType.SlideDown:
                    Slide(nt, pt, TranslateTransform.YProperty, -H, H, dur, ease, finish); break;
                default:
                    finish(); break;
            }
        }

        // The new image enters from 'from' while the old one is pushed out to 'prevTo'.
        private static void Slide(TranslateTransform nt, TranslateTransform pt, DependencyProperty prop,
            double from, double prevTo, Duration dur, IEasingFunction ease, Action finish)
        {
            DoubleAnimation inA = new DoubleAnimation(from, 0, dur);
            inA.EasingFunction = ease;
            inA.Completed += delegate { finish(); };
            DoubleAnimation outA = new DoubleAnimation(0, prevTo, dur);
            outA.EasingFunction = ease;
            if (prop == TranslateTransform.XProperty) nt.X = from; else nt.Y = from;
            nt.BeginAnimation(prop, inA);
            pt.BeginAnimation(prop, outA);
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) Close();
        }

        private void Shutdown()
        {
            if (statusTimer != null) statusTimer.Stop();
            if (startupTimer != null) startupTimer.Stop();
            if (services != null) { services.Stop(); services = null; }
            if (watcher != null) { watcher.Stop(); watcher = null; }
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
        }
    }
}
