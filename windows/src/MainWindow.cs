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
        private readonly RectangleGeometry textClip = new RectangleGeometry();   // the text's band when it scrolls
        private string screenNotice = "";                                          // the screen is smaller than 720 px
        private readonly List<KeyValuePair<string, TranslateTransform>> cardSlides = new List<KeyValuePair<string, TranslateTransform>>();
        private double cardShift;                                                  // how far the two QR blocks go apart
        private bool cardsBeside;                                                  // the cards in a column beside the text
        // the text and the QR cards of the start screen a quarter smaller than on the Raspberry Pi: a PC screen is
        // usually seen from nearer than a TV
        private const double StartScale = 0.75;
        private readonly TextBlock contactText = new TextBlock();
        private readonly TranslateTransform logoMove = new TranslateTransform();
        private readonly TranslateTransform textMove = new TranslateTransform();
        private readonly TranslateTransform cardMove = new TranslateTransform();
        private readonly Stopwatch motionClock = new Stopwatch();  // time since the start screen appeared
        private bool motionOn;
        private readonly WrapPanel cardRow = new WrapPanel();        // QR cards (StartQr) in a row below the text
        private List<StartQr.Card> cards = new List<StartQr.Card>();
        private string cardsKey = "";                                // what the row shows (texts and stage size)
        private double cardGap;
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
        // a notebook on battery: a blinking box over the photos or the start screen ([Battery] screen_warning)
        private readonly Border batteryBox = new Border();
        private readonly TextBlock batteryTitle = new TextBlock();
        private readonly TextBlock batteryText = new TextBlock();
        private readonly BatteryAlertSchedule batterySchedule = new BatteryAlertSchedule();
        private readonly Stopwatch batteryClock = Stopwatch.StartNew();
        private readonly SolidColorBrush batteryBack = new SolidColorBrush(Color.FromRgb(198, 40, 40));
        private DispatcherTimer batteryTimer;
        private BatteryReading battery;
        private long batteryReadAt = -100000;
        private string batteryShown = "";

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
                // window_width x window_height is the inside of the window (the picture), as on Linux; the frame
                // comes around it. Then the window is resized freely.
                outer.Width = cfg.WindowWidth;
                outer.Height = cfg.WindowHeight;
                SizeToContent = SizeToContent.WidthAndHeight;
                Loaded += delegate { SizeToContent = SizeToContent.Manual; outer.Width = double.NaN; outer.Height = double.NaN; };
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
            // Everything moves against burn-in (StartMotion): the logo through its band, the text block and the row of
            // QR cards up and down in opposite directions, each in its own band below the logo. Their positions are set
            // for every frame while the start screen shows.
            logoBand.ClipToBounds = true;
            logoBand.Children.Add(logoImage);
            textBlock.VerticalAlignment = VerticalAlignment.Top;
            textBlock.RenderTransform = textMove;
            textBlock.Children.Add(statusText);
            textBlock.Children.Add(contactText);
            textArea.ClipToBounds = true;
            textArea.Children.Add(textBlock);
            cardRow.Orientation = Orientation.Horizontal;
            cardRow.HorizontalAlignment = HorizontalAlignment.Center;
            cardRow.VerticalAlignment = VerticalAlignment.Top;
            cardRow.RenderTransform = cardMove;
            cardRow.Visibility = Visibility.Collapsed;
            textArea.Children.Add(cardRow);
            startPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            startPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(logoBand, 0);
            Grid.SetRow(textArea, 1);
            startPanel.Children.Add(logoBand);
            startPanel.Children.Add(textArea);
            startPanel.Visibility = cfg.ShowStatusText ? Visibility.Visible : Visibility.Collapsed;
            Panel.SetZIndex(startPanel, 100);
            stage.Children.Add(startPanel);

            batteryTitle.Foreground = Brushes.White;
            batteryTitle.FontWeight = FontWeights.Bold;
            batteryTitle.TextWrapping = TextWrapping.Wrap;
            batteryText.Foreground = Brushes.White;
            batteryText.TextWrapping = TextWrapping.Wrap;
            StackPanel batteryPanel = new StackPanel();
            batteryPanel.Children.Add(batteryTitle);
            batteryPanel.Children.Add(batteryText);
            batteryBox.Child = batteryPanel;
            batteryBox.Background = batteryBack;
            batteryBox.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 82, 82));
            batteryBox.HorizontalAlignment = HorizontalAlignment.Center;
            batteryBox.VerticalAlignment = VerticalAlignment.Bottom;
            batteryBox.Visibility = Visibility.Collapsed;
            batteryBox.IsHitTestVisible = false;
            Panel.SetZIndex(batteryBox, 200);                // above the photos and the start screen
            stage.Children.Add(batteryBox);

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
            if (cfg.WebEditor)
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

            batteryTimer = new DispatcherTimer();
            batteryTimer.Interval = TimeSpan.FromMilliseconds(BatteryAlertSchedule.BlinkMs);
            batteryTimer.Tick += delegate { UpdateBatteryBox(); };
            batteryTimer.Start();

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
        /// <summary>The QR cards below the text; rebuilt only when their texts or the stage size change.</summary>
        private void ShowCards(List<StartQr.Card> list, string key)
        {
            key += "|" + stage.Width + "x" + stage.Height + "|" + statusText.Text.Length;
            if (key == cardsKey) return;
            cardsKey = key;
            cards = list;
            LayoutCards();
        }

        /// <summary>The largest QR codes with which the row of cards fits the width and, below the text, the height.</summary>
        private void LayoutCards()
        {
            cardRow.Children.Clear();
            SetBeside(false, 0, 0);
            if (cards.Count == 0 || stage.Width < 1) { cardRow.Visibility = Visibility.Collapsed; return; }
            cardRow.Visibility = Visibility.Visible;
            double s = Math.Min(stage.Width, stage.Height);
            double m = Math.Max(20, Math.Floor(s / 30));
            double edge = Math.Max(16, Math.Floor(s / 30));
            double avail = stage.Height - (logoImage.Height + edge * 1.5);
            double room = Math.Floor(s / 20);   // kept free for the up and down movement
            textBlock.Measure(new Size(stage.Width, double.PositiveInfinity));
            double textH = textBlock.DesiredSize.Height;
            int nMax = 0;
            foreach (StartQr.Card c in cards) foreach (StartQr.Entry e in c.Entries) nMax = Math.Max(nMax, e.Modules.GetLength(0) + 8);
            // a quarter smaller (StartScale) than the smallest on the Raspberry Pi, a fifth of the shorter side: a PC
            // screen is seen from near; down to a sixth of it, below that the text scrolls in its band
            double minSide = Math.Max(2 * nMax, Math.Floor(s / 6 * StartScale));
            double maxSide = Math.Max(minSide, Math.Floor(s / 5 * StartScale));
            double side = maxSide;
            bool fits;
            while (true)
            {
                PlaceCards(side, stage.Width - 2 * m);
                fits = textH + cardGap + cardRow.DesiredSize.Height + room <= avail;
                if (fits || side <= minSide) break;
                side = Math.Max(minSide, Math.Floor(side * 0.93));
            }
            if (fits || stage.Width <= stage.Height) return;
            // a wide screen with a long text: the text on the left, the cards in a column on the right, each moving up
            // and down through the whole height (the other way)
            double overStacked = textH + cardGap + cardRow.DesiredSize.Height + room - avail;
            double colMax = Math.Floor((stage.Width - 3 * m) * 0.45);
            double textW, besideH, colH, besideSide = maxSide;
            while (true)
            {
                PlaceCards(besideSide, colMax);
                colH = cardRow.DesiredSize.Height;
                textW = Math.Floor(stage.Width - 3 * m - cardRow.DesiredSize.Width);
                statusText.Margin = new Thickness(0);
                textBlock.Measure(new Size(textW, double.PositiveInfinity));
                besideH = textBlock.DesiredSize.Height;
                statusText.Margin = new Thickness(40, 0, 40, 0);
                if ((colH + room <= avail && besideH + room <= avail) || besideSide <= minSide) break;
                besideSide = Math.Max(minSide, Math.Floor(besideSide * 0.93));
            }
            if (Math.Max(besideH, colH) + room - avail < overStacked) SetBeside(true, textW, m);
            else PlaceCards(side, stage.Width - 2 * m);
        }

        /// <summary>The cards with QR codes of the given side, wrapped at maxWidth, measured.</summary>
        private void PlaceCards(double side, double maxWidth)
        {
            cardGap = Math.Max(12, side / 6);
            cardRow.MaxWidth = maxWidth;
            cardRow.Children.Clear();
            cardSlides.Clear();
            foreach (StartQr.Card c in cards) cardRow.Children.Add(CardVisual(c, side));
            cardRow.Measure(new Size(maxWidth, double.PositiveInfinity));
            // Settings is the second block, apart from Wi-Fi and LPS Send; in one line they also move sideways, from
            // the middle apart: room on each side
            bool oneLine = false, both = false, other = false;
            double first = 0;
            foreach (UIElement e in cardRow.Children) { e.Measure(new Size(maxWidth, double.PositiveInfinity)); first = Math.Max(first, e.DesiredSize.Height); }
            oneLine = cardRow.DesiredSize.Height < first * 1.5;
            foreach (StartQr.Card c in cards) { if (c.Kind == StartQr.Settings) both = true; else other = true; }
            cardShift = oneLine && both && other ? Math.Max(0, Math.Min((stage.Width - cardRow.DesiredSize.Width) / 2, 4 * Math.Max(20, Math.Floor(Math.Min(stage.Width, stage.Height) / 30)))) : 0;
        }

        /// <summary>The text on the left (textWidth wide) and the cards on the right, or the cards centred below the text.</summary>
        private void SetBeside(bool on, double textWidth, double margin)
        {
            cardsBeside = on;
            textBlock.Width = on ? textWidth : double.NaN;
            textBlock.HorizontalAlignment = on ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            textBlock.Margin = new Thickness(on ? margin : 0, 0, 0, 0);
            statusText.Margin = on ? new Thickness(0) : new Thickness(40, 0, 40, 0);
            cardRow.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            cardRow.Margin = new Thickness(0, 0, on ? margin : 0, 0);
        }

        private static Color CardColor(string kind)
        {
            if (kind == StartQr.Wifi) return Color.FromRgb(47, 128, 237);
            if (kind == StartQr.Send) return Color.FromRgb(39, 174, 96);
            return Color.FromRgb(242, 153, 74);
        }

        /// <summary>One card: the title on a band of the card's colour, the QR codes side by side (black on white with the
        /// 4-module quiet zone), the caption of each below it, a frame around.</summary>
        private UIElement CardVisual(StartQr.Card c, double side)
        {
            SolidColorBrush brush = new SolidColorBrush(CardColor(c.Kind));
            brush.Freeze();
            double pad = Math.Max(6, Math.Floor(side / 14));
            TranslateTransform slide = new TranslateTransform();   // the sideways movement of its block
            cardSlides.Add(new KeyValuePair<string, TranslateTransform>(c.Kind, slide));
            Border frame = new Border
            {
                RenderTransform = slide,
                BorderBrush = brush, BorderThickness = new Thickness(Math.Max(2, side / 60)),
                CornerRadius = new CornerRadius(pad), Margin = new Thickness(cardGap / 2, 0, cardGap / 2, cardGap)
            };
            StackPanel body = new StackPanel();
            Border head = new Border { Background = brush, CornerRadius = new CornerRadius(pad * 0.6, pad * 0.6, 0, 0), Padding = new Thickness(pad, pad / 4, pad, pad / 4) };
            head.Child = new TextBlock
            {
                Text = c.Title, FontSize = Math.Min(statusText.FontSize * 1.6, side * 0.2), FontWeight = FontWeights.Bold,
                Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center
            };
            body.Children.Add(head);
            StackPanel columns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(pad) };
            for (int i = 0; i < c.Entries.Count; i++)
            {
                StartQr.Entry e = c.Entries[i];
                StackPanel col = new StackPanel { Margin = new Thickness(i > 0 ? pad : 0, 0, 0, 0) };
                Image img = new Image { Source = QrBitmap(e.Modules), Width = side, Height = side, Stretch = Stretch.Fill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                col.Children.Add(img);
                if (e.Caption.Length > 0)
                    col.Children.Add(new TextBlock
                    {
                        Text = e.Caption, FontSize = Math.Min(statusText.FontSize * 1.15, side * 0.13), Foreground = brush,
                        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, pad / 2, 0, 0)
                    });
                columns.Children.Add(col);
            }
            body.Children.Add(columns);
            frame.Child = body;
            return frame;
        }

        /// <summary>Black modules on white with the 4-module quiet zone, one pixel per module (scaled when drawn).</summary>
        private static BitmapSource QrBitmap(bool[,] m)
        {
            int n = m.GetLength(0), side = n + 8;
            byte[] px = new byte[side * side];
            for (int i = 0; i < px.Length; i++) px[i] = 255;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    if (m[y, x]) px[(y + 4) * side + x + 4] = 0;
            BitmapSource bmp = BitmapSource.Create(side, side, 96, 96, PixelFormats.Gray8, null, px, side);
            bmp.Freeze();
            return bmp;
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
            // everything of the start screen in proportion to the short side (the same look from 1280 x 720 up, also turned)
            double s = Math.Min(stage.Width, stage.Height);
            statusText.FontSize = Math.Max(14, Math.Floor(s / 36 * StartScale));
            contactText.FontSize = statusText.FontSize;
            double edge = Math.Max(16, Math.Floor(s / 30));
            logoImage.Height = Math.Max(48, Math.Floor(s / 7));
            logoImage.Margin = new Thickness(0, edge, 0, edge / 2);
            contactText.Margin = new Thickness(0, edge / 2, 0, edge);
            cardsKey = "";              // the cards are laid out again for the new size
            LayoutCards();
            string notice = Config.ScreenNotice(canvasInfo.Width, canvasInfo.Height);
            if (notice != screenNotice)
            {
                screenNotice = notice;
                if (notice.Length > 0) Log.Warn(notice);
            }
            Log.Info("Stage {0}x{1} px (layout {2:F0}x{3:F0}, scale {4:F2})",
                canvasInfo.Width, canvasInfo.Height, stage.Width, stage.Height, dpi.DpiScaleX);
        }

        /// <summary>The low battery box: read every 10 s, blinking while it shows (BatteryAlertSchedule).</summary>
        private void UpdateBatteryBox()
        {
            long now = batteryClock.ElapsedMilliseconds;
            if (now - batteryReadAt >= 10000) { batteryReadAt = now; battery = BatteryWatch.Read(); }
            BatteryReading r = battery;
            bool low = BatteryAdvice.ScreenLow(r, cfg);
            if (r == null || !batterySchedule.Visible(low, r.Level, now))
            {
                if (batteryBox.Visibility != Visibility.Collapsed) { batteryBox.Visibility = Visibility.Collapsed; batteryShown = ""; }
                return;
            }
            string title = "Low battery: " + r.Level + "%";
            List<string> lines = new List<string> { BatteryAdvice.State(r, r.MinutesLeft) };
            foreach (string a in BatteryAdvice.Advice(r)) lines.Add("\u2022 " + a);
            string body = string.Join("\n", lines.ToArray());
            string key = title + "\n" + body + "\n" + stage.Width + "x" + stage.Height;
            if (key != batteryShown && stage.Width > 0 && stage.Height > 0)
            {
                batteryShown = key;
                // large enough to read from a few steps away, in proportion to the screen
                double s = Math.Min(stage.Width, stage.Height);
                batteryTitle.Text = title;
                batteryText.Text = body;
                batteryTitle.FontSize = Math.Max(20, s * 0.06);
                batteryText.FontSize = Math.Max(13, s * 0.033);
                batteryText.LineHeight = batteryText.FontSize * 1.25;
                batteryBox.Padding = new Thickness(s * 0.03);
                batteryBox.CornerRadius = new CornerRadius(s * 0.02);
                batteryBox.BorderThickness = new Thickness(Math.Max(3, s * 0.006));
                batteryBox.Width = stage.Width * (stage.Width > stage.Height ? 0.8 : 0.94);
                batteryBox.Margin = new Thickness(0, 0, 0, stage.Height * 0.03);
            }
            batteryBack.Color = BatteryAlertSchedule.BlinkOn(now) ? Color.FromRgb(198, 40, 40) : Color.FromRgb(26, 26, 26);
            batteryBox.Visibility = Visibility.Visible;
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
            double total = textArea.ActualHeight, textH = textBlock.ActualHeight;
            double dx = Math.Round(cardShift * StartMotion.Spread(t));
            foreach (KeyValuePair<string, TranslateTransform> k in cardSlides) k.Value.X = k.Key == StartQr.Settings ? dx : -dx;
            double rowH = cardRow.Visibility == Visibility.Visible ? cardRow.ActualHeight : 0;
            if (rowH <= 0) { if (textBlock.Clip != null) textBlock.Clip = null; return; }
            if (cardsBeside)
            {
                // side by side: each through the whole height, the other way
                if (textBlock.Clip != null) textBlock.Clip = null;
                cardMove.Y = Math.Round(StartMotion.Offset(1 - f, total, rowH));
                return;
            }
            // the text in its band at the top, the row of cards in the band below it, the other way
            double slack = total - textH - cardGap - rowH;
            double band = slack >= 0 ? textH + slack / 2 : Math.Max(statusText.FontSize * 1.4, total - cardGap - rowH);
            textMove.Y = Math.Round(StartMotion.Offset(f, band, textH));
            // taller than its band: it scrolls through it, only the part inside the band is drawn (never behind the
            // QR codes)
            if (slack >= 0) { if (textBlock.Clip != null) textBlock.Clip = null; }
            else
            {
                textClip.Rect = new Rect(0, -textMove.Y, textBlock.ActualWidth, Math.Round(band));
                if (textBlock.Clip != textClip) textBlock.Clip = textClip;
            }
            cardMove.Y = Math.Round(band + cardGap + StartMotion.Offset(1 - f, total - band - cardGap, rowH));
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
            if (screenNotice.Length > 0) lines.Add("! " + screenNotice);
            int n = 0;
            foreach (string w in warnings)
            {
                if (n++ >= 6) { lines.Add("..."); break; }
                lines.Add("! " + w);
            }
            List<KeyValuePair<string, string>> settingsQr = new List<KeyValuePair<string, string>>();
            if (cfg.WebEditor)
            {
                // the camera network's address first, then the PC's addresses on its other networks (phones there)
                List<string> addrs = NetworkServices.LocalAddresses(cfg.ServerAddress);
                foreach (string a in NetworkServices.LocalAddresses("")) if (!addrs.Contains(a)) addrs.Add(a);
                if (web == null || (!web.Running && web.Error.Length == 0)) lines.Add("Settings page in the browser: starting...");
                else if (web.Error.Length > 0) lines.Add("Settings page in the browser not running: " + web.Error);
                else
                {
                    string suffix = web.Port == 80 ? "" : ":" + web.Port;
                    List<string> urls = new List<string>();
                    for (int i = 0; i < addrs.Count && i < 2; i++) urls.Add("http://" + addrs[i] + suffix);
                    foreach (string u in urls) settingsQr.Add(new KeyValuePair<string, string>(u, u.Substring(7)));
                    lines.Add("Settings in the browser:  " + (urls.Count > 0 ? string.Join("  or  ", urls.ToArray()) : "(no network)") +
                        "   (Password: " + cfg.WebPassword + (cfg.WebDefaultPassword ? ", still the default: change it in the settings" : "") + ")" + (web.Port != cfg.WebPort ? "   (port " + cfg.WebPort + " is used by another program)" : ""));
                }
            }
            lines.Add("Settings: " + configPath + "   (Esc = quit)");
            // the first line (program, version, computer name) in bold
            string body = string.Join("\n\n", lines.ToArray());
            int nl = body.IndexOf('\n');
            statusText.Inlines.Clear();
            statusText.Inlines.Add(new System.Windows.Documents.Run(nl < 0 ? body : body.Substring(0, nl)) { FontWeight = FontWeights.Bold });
            if (nl >= 0) statusText.Inlines.Add(new System.Windows.Documents.Run(body.Substring(nl)));
            // LPS Send: the built-in FTP server at the camera network's address, then the PC's other addresses
            List<KeyValuePair<string, string>> sendQr = new List<KeyValuePair<string, string>>();
            if (services != null && cfg.BuiltinFtpServer && services.FtpRunning)
            {
                List<string> ftpAddrs = NetworkServices.LocalAddresses(cfg.ServerAddress);
                if (cfg.ServerAddress.Length == 0 || ftpAddrs.Count == 0) ftpAddrs = NetworkServices.LocalAddresses("");
                string port = cfg.FtpPort == 21 ? "" : ":" + cfg.FtpPort;
                for (int i = 0; i < ftpAddrs.Count && i < 2; i++)
                    sendQr.Add(new KeyValuePair<string, string>(StartQr.FtpText(ftpAddrs[i], cfg.FtpPort, cfg.FtpUser, cfg.FtpPassword), ftpAddrs[i] + port));
            }
            List<StartQr.Card> list = new List<StartQr.Card>();
            StringBuilder key = new StringBuilder();
            foreach (KeyValuePair<string, List<KeyValuePair<string, string>>> g in new[] {
                new KeyValuePair<string, List<KeyValuePair<string, string>>>(StartQr.Send, sendQr),
                new KeyValuePair<string, List<KeyValuePair<string, string>>>(StartQr.Settings, settingsQr) })
            {
                StartQr.Card c = StartQr.Make(g.Key, g.Value);
                if (c != null) list.Add(c);
                foreach (KeyValuePair<string, string> e in g.Value) key.Append(e.Key).Append('|').Append(e.Value).Append('|');
            }
            ShowCards(list, key.ToString());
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
            if (batteryTimer != null) batteryTimer.Stop();
            if (startupTimer != null) startupTimer.Stop();
            if (services != null) { services.Stop(); services = null; }
            if (remote != null) { remote.Stop(); remote = null; }
            if (web != null) { web.Stop(); web = null; }
            if (watcher != null) { watcher.Stop(); watcher = null; }
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
        }
    }
}
