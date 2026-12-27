using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace LpsBasic
{
    /// <summary>
    /// Lists problems that keep Live Photo Show Basic from working, with "Open lps-basic.ini" and "Exit" (and "Keep waiting" for
    /// problems found at run time). The configuration file is checked again automatically whenever it is saved.
    /// </summary>
    public sealed class ProblemWindow : Window
    {
        public enum Outcome { Exit, ConfigFixed, KeepWaiting, Resolved }

        public Outcome Result;
        public Config FixedConfig;

        private readonly string configPath;
        private readonly Func<List<string>> runtimeProblems;   // null: configuration errors only
        private readonly TextBlock intro = new TextBlock();
        private readonly TextBox list = new TextBox();
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private DateTime lastWrite;
        private List<string> configErrors;

        /// <param name="configErrors">Errors of the configuration file (may be empty in run-time mode).</param>
        /// <param name="runtimeProblems">Run-time mode: returns the problems still present (empty = solved).</param>
        /// <param name="waitedSeconds">Run-time mode: how long Live Photo Show Basic has been waiting.</param>
        public ProblemWindow(string configPath, List<string> configErrors, Func<List<string>> runtimeProblems, int waitedSeconds)
        {
            this.configPath = configPath;
            this.configErrors = configErrors;
            this.runtimeProblems = runtimeProblems;
            Result = runtimeProblems == null ? Outcome.Exit : Outcome.KeepWaiting;   // closing with X

            Title = AppInfo.Name + (runtimeProblems == null ? " - configuration errors" : " - not ready");
            Width = 820; Height = 480; MinWidth = 500; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            ShowInTaskbar = true;
            Background = SystemColors.WindowBrush;

            DockPanel root = new DockPanel();
            root.Margin = new Thickness(16);

            intro.TextWrapping = TextWrapping.Wrap;
            intro.Margin = new Thickness(0, 0, 0, 10);
            intro.FontSize = 14;
            DockPanel.SetDock(intro, Dock.Top);
            root.Children.Add(intro);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 12, 0, 0);
            DockPanel.SetDock(buttons, Dock.Bottom);
            buttons.Children.Add(MakeButton("Open lps-basic.ini", OpenConfig, true));
            if (runtimeProblems != null)
                buttons.Children.Add(MakeButton("Keep waiting", delegate { Finish(Outcome.KeepWaiting); }, false));
            buttons.Children.Add(MakeButton("Exit", delegate { Finish(Outcome.Exit); }, false));
            root.Children.Add(buttons);

            list.IsReadOnly = true;
            list.TextWrapping = TextWrapping.Wrap;
            list.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            list.FontFamily = new FontFamily("Consolas");
            list.FontSize = 13;
            root.Children.Add(list);
            Content = root;

            try { lastWrite = File.GetLastWriteTimeUtc(configPath); } catch (Exception) { }
            RefreshList(waitedSeconds);

            timer.Interval = TimeSpan.FromSeconds(1);
            timer.Tick += delegate { Check(waitedSeconds); };
            timer.Start();
            Closed += delegate { timer.Stop(); };
        }

        private Button MakeButton(string text, RoutedEventHandler click, bool isDefault)
        {
            Button b = new Button();
            b.Content = text;
            b.MinWidth = 110;
            b.Padding = new Thickness(12, 4, 12, 4);
            b.Margin = new Thickness(8, 0, 0, 0);
            b.IsDefault = isDefault;
            b.Click += click;
            return b;
        }

        private void Finish(Outcome o)
        {
            Result = o;
            Close();
        }

        private void RefreshList(int waitedSeconds)
        {
            List<string> lines = new List<string>();
            if (runtimeProblems == null)
            {
                intro.Text = AppInfo.Name + " cannot start: the configuration file contains errors.\n" + configPath +
                    "\n\nCorrect them and save the file: " + AppInfo.Name + " checks it again automatically and then starts.";
            }
            else
            {
                intro.Text = AppInfo.Name + " has been waiting " + waitedSeconds + " seconds, but these problems are not solved yet. " +
                    "This window closes by itself when they are solved. If you change the configuration file and save it, " +
                    AppInfo.Name + " restarts with the new settings.";
                lines.AddRange(runtimeProblems());
                if (configErrors.Count > 0) { lines.Add(""); lines.Add("Errors in the saved configuration file:"); }
            }
            lines.AddRange(configErrors);
            string text = string.Join(Environment.NewLine, lines.ToArray());
            if (list.Text != text) list.Text = text;   // unchanged text keeps the scroll position
        }

        private void Check(int waitedSeconds)
        {
            DateTime w;
            try { w = File.GetLastWriteTimeUtc(configPath); } catch (Exception) { return; }
            if (w != lastWrite)
            {
                lastWrite = w;
                List<string> errors = new List<string>();
                Config c = Config.Load(configPath, errors);
                configErrors = errors;
                if (errors.Count == 0)
                {
                    FixedConfig = c;
                    Finish(Outcome.ConfigFixed);
                    return;
                }
                RefreshList(waitedSeconds);
                return;
            }
            if (runtimeProblems != null)
            {
                List<string> now = runtimeProblems();
                if (now.Count == 0 && configErrors.Count == 0) { Finish(Outcome.Resolved); return; }
                RefreshList(waitedSeconds);
            }
        }

        private void OpenConfig(object sender, RoutedEventArgs e)
        {
            try { Process.Start("notepad.exe", "\"" + configPath + "\""); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Cannot open the editor: " + ex.Message + "\n\nOpen this file yourself:\n" + configPath,
                    AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
