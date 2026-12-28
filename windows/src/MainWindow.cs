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
        private readonly Grid startPanel = new Grid();               // logo band (top), the moving text below it
        private readonly Grid logoBand = new Grid();                 // the logo scrolls through it
        private readonly Image logoImage = new Image();
        private readonly Grid textArea = new Grid();                 // the text block moves up and down in it
        private readonly StackPanel textBlock = new StackPanel();    // status text and contact address
        private readonly TextBlock contactText = new TextBlock();
        private readonly TranslateTransform logoMove = new TranslateTransform();
        private readonly TranslateTransform textMove = new TranslateTransform();
        private readonly TranslateTransform qrMove = new TranslateTransform();
        private readonly Stopwatch motionClock = new Stopwatch();  // time since the start screen appeared
        private bool motionOn;
        private readonly StackPanel qrPanel = new StackPanel();      // QR code of the settings page, bottom right
        private readonly TextBlock qrCaption = new TextBlock();
        private readonly Image qrImage = new Image();
        private string qrText = "";
        private WebSettings web;
        private readonly Random rng = new Random();
        private Image current;
        private ImageWatcher watcher;
        private NetworkServices services;
        private RemoteSource remote;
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

            Title = AppInfo.Name + " - " + cfg.EffectiveDeviceName;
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
                SourceInitialized += delegate { DarkFrame(); };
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
            statusText.Margin = new Thickness(40, 0, 40, 0);
            logoImage.Source = LoadLogo();
            logoImage.Stretch = Stretch.Uniform;
            logoImage.HorizontalAlignment = HorizontalAlignment.Left;
            logoImage.RenderTransform = logoMove;
            RenderOptions.SetBitmapScalingMode(logoImage, BitmapScalingMode.HighQuality);
            contactText.Text = AppInfo.Contact;
            contactText.Foreground = statusText.Foreground;
            contactText.HorizontalAlignment = HorizontalAlignment.Center;
            // a link to the website (where one can also write an e-mail); the hand shows even where the cursor is hidden
            contactText.TextDecorations = TextDecorations.Underline;
            contactText.Cursor = Cursors.Hand;
            contactText.ToolTip = AppInfo.Website;
            contactText.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                try { Process.Start(new ProcessStartInfo(AppInfo.Website) { UseShellExecute = true }); }
                catch (Exception ex) { Log.Warn("Cannot open {0}: {1}", AppInfo.Website, ex.Message); }
            };
            // Everything moves against burn-in (StartMotion): the logo through its band, the text block and the QR code
            // up and down in opposite directions. Their positions are set for every frame while the start screen shows.
            logoBand.ClipToBounds = true;
            logoBand.Children.Add(logoImage);
            textBlock.VerticalAlignment = VerticalAlignment.Top;
            textBlock.RenderTransform = textMove;
            textBlock.Children.Add(statusText);
            textBlock.Children.Add(contactText);
            textArea.ClipToBounds = true;
            textArea.Children.Add(textBlock);
            startPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            startPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(logoBand, 0);
            Grid.SetRow(textArea, 1);
            startPanel.Children.Add(logoBand);
            startPanel.Children.Add(textArea);
            startPanel.Visibility = cfg.ShowStatusText ? Visibility.Visible : Visibility.Collapsed;
            Panel.SetZIndex(startPanel, 100);
            stage.Children.Add(startPanel);

            qrCaption.Text = "Settings";
            qrCaption.Foreground = statusText.Foreground;
            qrCaption.HorizontalAlignment = HorizontalAlignment.Center;
            qrCaption.Margin = new Thickness(0, 0, 0, 4);
            RenderOptions.SetBitmapScalingMode(qrImage, BitmapScalingMode.NearestNeighbor);
            qrImage.Stretch = Stretch.Fill;
            qrPanel.Children.Add(qrCaption);
            qrPanel.Children.Add(qrImage);
            qrPanel.HorizontalAlignment = HorizontalAlignment.Right;
            qrPanel.VerticalAlignment = VerticalAlignment.Top;
            qrPanel.RenderTransform = qrMove;
            qrPanel.Visibility = Visibility.Collapsed;
            Panel.SetZIndex(qrPanel, 101);
            stage.Children.Add(qrPanel);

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
            SetMotion(startPanel.Visibility == Visibility.Visible);
            Activate();

            if (started) return;
            started = true;
            Config watchCfg = cfg;
            if (cfg.RemoteSource)
            {
                // photos from another FTP server: downloaded into a cache folder, which the watcher shows from
                remote = new RemoteSource(cfg, RemoteSource.DefaultCacheFolder(),
                    delegate(string path) { ImageWatcher w = watcher; if (w != null) w.Wake(); },
                    delegate { Dispatcher.BeginInvoke(new Action(UpdateStatusText)); });
                try { remote.PrepareCache(); }
                catch (Exception ex)
                {
                    string w = "Cannot use the cache folder " + remote.Cache + ": " + ex.Message;
                    warnings.Add(w);
                    Log.Warn(w);
                }
                watchCfg = cfg.Clone();
                watchCfg.SourceFolder = remote.Cache;
                watchCfg.IncludeSubfolders = false;
                watchCfg.ShowExistingAtStart = true;   // the cache is empty at start; RemoteSource decides
            }
            watcher = new ImageWatcher(watchCfg, delegate { return canvasInfo; }, OnWatcherImage, OnWatcherStatus);
            watcher.Start();
            if (remote != null) remote.Start();
            services = new NetworkServices(cfg,
                delegate(string path) { ImageWatcher w = watcher; if (w != null) w.Wake(); },
                delegate { Dispatcher.BeginInvoke(new Action(UpdateStatusText)); });
            services.Start();

            // settings page in the browser; Save and Restart start the program again (start screen, new settings)
            if (cfg.WebEditor && cfg.WebPassword.Length > 0)
            {
                web = new WebSettings(configPath, cfg, delegate
                {
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate
                    {
                        System.Threading.Thread.Sleep(500);   // the answer reaches the browser first
                        Dispatcher.BeginInvoke(new Action(Restart));
                    });
                });
                WebSettings w = web;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    w.Start(System.Net.IPAddress.Any, 5000);
                    Dispatcher.BeginInvoke(new Action(UpdateStatusText));
                });
            }

            // addresses and service states can change (access point plugged in later): refresh the start screen
            statusTimer = new DispatcherTimer();
            statusTimer.Interval = TimeSpan.FromSeconds(3);
            statusTimer.Tick += delegate
            {
                if (!cfg.Fullscreen) UpdateTitle();          // the addresses can change at any time
                if (!imageShown) UpdateStatusText();
                else if (cfg.Fullscreen) statusTimer.Stop();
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
            if (remote != null) list.AddRange(remote.Problems());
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
        /// <summary>QR code of the settings page address in the bottom right corner (black on white, 4-module border).</summary>
        private void ShowQr(string url)
        {
            if (url == null) { qrPanel.Visibility = Visibility.Collapsed; qrText = ""; TextSides(); return; }
            qrPanel.Visibility = Visibility.Visible;
            TextSides();
            if (url == qrText) return;
            qrText = url;
            bool[,] m;
            try { m = QrCode.Encode(url); }
            catch (ArgumentException) { qrPanel.Visibility = Visibility.Collapsed; TextSides(); return; }
            int n = m.GetLength(0), side = n + 8;
            byte[] px = new byte[side * side];
            for (int i = 0; i < px.Length; i++) px[i] = 255;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    if (m[y, x]) px[(y + 4) * side + x + 4] = 0;
            BitmapSource bmp = BitmapSource.Create(side, side, 96, 96, PixelFormats.Gray8, null, px, side);
            bmp.Freeze();
            qrImage.Source = bmp;
        }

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
            qrCaption.FontSize = statusText.FontSize;
            contactText.FontSize = statusText.FontSize;
            double edge = Math.Max(16, stage.Height / 30);
            logoImage.Height = Math.Max(48, stage.Height / 7);
            logoImage.Margin = new Thickness(0, edge, 0, edge / 2);
            contactText.Margin = new Thickness(0, edge / 2, 0, edge);
            double side = Math.Min(stage.Width, stage.Height) / 4;
            qrImage.Width = qrImage.Height = side;
            double m = Math.Max(20, Math.Min(stage.Width, stage.Height) / 30);
            qrPanel.Margin = new Thickness(m, 0, m, 0);
            TextSides();
            Log.Info("Stage {0}x{1} px (layout {2:F0}x{3:F0}, scale {4:F2})",
                canvasInfo.Width, canvasInfo.Height, stage.Width, stage.Height, dpi.DpiScaleX);
        }

        /// <summary>The text keeps clear of the QR code at the side (it moves over the whole height).</summary>
        private void TextSides()
        {
            double side = 40;
            if (qrPanel.Visibility == Visibility.Visible) side = Math.Max(side, qrImage.Width + qrPanel.Margin.Left + qrPanel.Margin.Right);
            statusText.Margin = new Thickness(side, 0, side, 0);
        }

        /// <summary>Starts or stops the movement of the start screen (stopped while photos are shown: no work).</summary>
        private void SetMotion(bool on)
        {
            if (on == motionOn) return;
            motionOn = on;
            if (on)
            {
                motionClock.Restart();
                CompositionTarget.Rendering += OnMotionFrame;
            }
            else
            {
                CompositionTarget.Rendering -= OnMotionFrame;
                motionClock.Stop();
            }
        }

        private void OnMotionFrame(object sender, EventArgs e)
        {
            double t = motionClock.Elapsed.TotalSeconds;
            logoMove.X = Math.Round(StartMotion.LogoX(t, logoBand.ActualWidth, logoImage.ActualWidth));
            double f = StartMotion.VerticalFraction(t);
            textMove.Y = Math.Round(StartMotion.Offset(f, textArea.ActualHeight, textBlock.ActualHeight));
            // the QR code: in the same space as the text (below the logo band), the other way
            double top = logoBand.ActualHeight, space = stage.Height - qrPanel.Margin.Left - top;
            qrMove.Y = Math.Round(top + StartMotion.Offset(1 - f, space, qrPanel.ActualHeight));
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
                startPanel.Visibility = Visibility.Collapsed;
                qrPanel.Visibility = Visibility.Collapsed;
                SetMotion(false);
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
            List<string> lines = new List<string>();   // shown with one empty line between them
            lines.Add(AppInfo.Name + " " + AppInfo.Version + "   -   " + cfg.EffectiveDeviceName);
            if (cfg.SourceFolder.Length == 0) lines.Add("No photo location configured. Edit [Source] location of lps-basic.ini.");
            else if (sourceStatus.Length > 0) lines.Add(sourceStatus);
            else lines.Add("Waiting for the first photo in " + cfg.SourceFolder);
            if (services != null)
            {
                if (remote != null) lines.AddRange(remote.StatusLines());
                lines.AddRange(services.StatusLines());
            }
            int n = 0;
            foreach (string w in warnings)
            {
                if (n++ >= 6) { lines.Add("..."); break; }
                lines.Add("! " + w);
            }
            string url = null;
            if (cfg.WebEditor)
            {
                // the camera network's address first, then the PC's addresses on its other networks (phones there)
                List<string> addrs = NetworkServices.LocalAddresses(cfg.ServerAddress);
                foreach (string a in NetworkServices.LocalAddresses("")) if (!addrs.Contains(a)) addrs.Add(a);
                if (cfg.WebPassword.Length == 0) lines.Add("Settings page in the browser: off (set [Web] password)");
                else if (web == null || (!web.Running && web.Error.Length == 0)) lines.Add("Settings page in the browser: starting...");
                else if (web.Error.Length > 0) lines.Add("Settings page in the browser not running: " + web.Error);
                else
                {
                    string suffix = web.Port == 80 ? "" : ":" + web.Port;
                    List<string> urls = new List<string>();
                    for (int i = 0; i < addrs.Count && i < 2; i++) urls.Add("http://" + addrs[i] + suffix);
                    if (urls.Count > 0) url = urls[0];
                    lines.Add("Settings in the browser:  " + (urls.Count > 0 ? string.Join("  or  ", urls.ToArray()) : "(no network)") +
                        "   (Password: " + cfg.WebPassword + ")" + (web.Port != cfg.WebPort ? "   (port " + cfg.WebPort + " is used by another program)" : ""));
                }
            }
            ShowQr(url);
            lines.Add("Settings: " + configPath + "   (Esc = quit)");
            statusText.Text = string.Join("\n\n", lines.ToArray());
        }

        /// <summary>Window title (fullscreen = false): device name, then the addresses and ports of the FTP server and
        /// of the settings page, for example "Live Photo Show Basic - Studio PC - FTP 192.168.1.20:21 - Web 192.168.1.20:80".</summary>
        private void UpdateTitle()
        {
            List<string> parts = new List<string>();
            parts.Add(AppInfo.Name);
            parts.Add(cfg.EffectiveDeviceName);
            if (services != null && cfg.BuiltinFtpServer && services.FtpRunning)
                parts.Add("FTP " + WithPort(NetworkServices.LocalAddresses(cfg.ServerAddress), cfg.FtpPort));
            if (web != null && web.Running)
                parts.Add("Web " + WithPort(NetworkServices.LocalAddresses(""), web.Port));
            string title = string.Join("  -  ", parts.ToArray());
            if (Title != title) Title = title;
        }

        private static string WithPort(List<string> addrs, int port)
        {
            if (addrs.Count == 0) return "(no network)";
            List<string> list = new List<string>();
            foreach (string a in addrs) list.Add(a + ":" + port);
            return string.Join(", ", list.ToArray());
        }

        /// <summary>Black window frame with white title text (Windows 11; Windows 10: the dark frame).</summary>
        private void DarkFrame()
        {
            try
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int on = 1, black = 0x000000, white = 0xFFFFFF;          // COLORREF = 0x00BBGGRR
                Native.DwmSetWindowAttribute(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
                Native.DwmSetWindowAttribute(h, Native.DWMWA_CAPTION_COLOR, ref black, 4);
                Native.DwmSetWindowAttribute(h, Native.DWMWA_TEXT_COLOR, ref white, 4);
            }
            catch (Exception ex) { Log.Info("Window frame colours not available: {0}", ex.Message); }
        }

        private static BitmapSource LoadLogo()
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("LpsBasic.logo.png"))
                {
                    BitmapImage bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = s;
                    bi.EndInit();
                    bi.Freeze();
                    return bi;
                }
            }
            catch (Exception) { return null; }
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
            startPanel.Visibility = Visibility.Collapsed;
            qrPanel.Visibility = Visibility.Collapsed;
            SetMotion(false);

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
            SetMotion(false);
            if (statusTimer != null) statusTimer.Stop();
            if (startupTimer != null) startupTimer.Stop();
            if (services != null) { services.Stop(); services = null; }
            if (remote != null) { remote.Stop(); remote = null; }
            if (web != null) { web.Stop(); web = null; }
            if (watcher != null) { watcher.Stop(); watcher = null; }
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
        }
    }
}
