// TuneDeck - the window: looks come from Window.xaml, behaviour is here. Nothing in this file talks to the laptop directly.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace TuneDeck
{
    static class Paint
    {
        public static Brush Of(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        public static readonly Brush Ink = Of("#EFEFEF"), Soft = Of("#9C9C9C"), Card = Of("#191919"), Grid = Of("#2C2C2C"), Zone = Of("#242424"), Tip = Of("#333333"), Good = Of("#0AAC23"), Warn = Of("#FAB219");
        public static readonly Brush[] Fan = { Of("#3987E5"), Of("#D95926") };
        public static readonly string[] FanName = { "CPU fan", "GPU fan" };
    }

    // The fan curve editor
    sealed class CurveView : FrameworkElement
    {
        const double Left = 40, Right = 16, Top = 12, Bottom = 28; const int MinT = 30, MaxT = 100;
        public Curve[] Curves; public int Editing; public bool Off; public int[] Temps = { -1, -1 }, Levels = { -1, -1 };
        public Action Changed = delegate { }; int drag = -1, sel = -1; Point mouse; bool over;
        static readonly Typeface face = new Typeface("Segoe UI");

        public CurveView() { Focusable = true; FocusVisualStyle = null; ClipToBounds = true; System.Windows.Automation.AutomationProperties.SetName(this, "Fan curve. Tab picks a point, arrow keys move it, Insert adds one, Delete removes it."); }
        double X(double t) { return Left + (Math.Max(MinT, t) - MinT) / (MaxT - MinT) * (ActualWidth - Left - Right); }
        double Y(double p) { return Top + (100 - p) / 100 * (ActualHeight - Top - Bottom); }
        int T(double x) { return (int)Math.Round(MinT + (x - Left) / (ActualWidth - Left - Right) * (MaxT - MinT)); }
        int P(double y) { return (int)Math.Round(100 - (y - Top) / (ActualHeight - Top - Bottom) * 100); }
        FormattedText Text(string s, Brush b, double size) { return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip); }
        int Near(Point m) { int best = -1; double d = 16 * 16; for (int i = 0; i < Curves[Editing].Points.Count; i++) { var p = Curves[Editing].Points[i]; double dx = X(p[0]) - m.X, dy = Y(p[1]) - m.Y; if (dx * dx + dy * dy < d) { d = dx * dx + dy * dy; best = i; } } return best; }

        protected override void OnRender(DrawingContext g)
        {
            double w = ActualWidth, h = ActualHeight; if (w < 120 || h < 90 || Curves == null) return;
            g.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            var grid = new Pen(Paint.Grid, 1);
            for (int p = 0; p <= 100; p += 25) { g.DrawLine(grid, new Point(Left, Y(p)), new Point(w - Right, Y(p))); var t = Text(p + "%", Paint.Soft, 11); g.DrawText(t, new Point(Left - 8 - t.Width, Y(p) - t.Height / 2)); }
            for (int c = MinT; c <= MaxT; c += 10) { var t = Text(c + "\u00B0", Paint.Soft, 11); g.DrawText(t, new Point(X(c) - t.Width / 2, h - Bottom + 7)); }

            // the slowest the fans may go
            var zone = new StreamGeometry(); using (var z = zone.Open()) { z.BeginFigure(new Point(X(Limits.Floor.Points[0][0]), Y(0)), true, true); foreach (var p in Limits.Floor.Points) z.LineTo(new Point(X(p[0]), Y(p[1])), true, false); z.LineTo(new Point(X(100), Y(100)), true, false); z.LineTo(new Point(X(100), Y(0)), true, false); }
            g.DrawGeometry(Paint.Zone, null, zone);
            var zt = Text("Always cooled at least this much", Paint.Soft, 11); if (w > 420) g.DrawText(zt, new Point(w - Right - zt.Width - 8, Y(0) - zt.Height - 5));

            if (Off) g.PushOpacity(0.3);
            for (int n = 0; n < 2; n++)
            {
                int i = n == 0 ? 1 - Editing : Editing; bool front = i == Editing; var line = Curves[i].Points;
                if (!front) g.PushOpacity(0.45);
                var geo = new StreamGeometry(); using (var c = geo.Open()) { c.BeginFigure(new Point(X(MinT), Y(line[0][1])), false, false); foreach (var p in line) c.LineTo(new Point(X(p[0]), Y(p[1])), true, true); c.LineTo(new Point(X(MaxT), Y(line[line.Count - 1][1])), true, true); }
                g.DrawGeometry(null, new Pen(Paint.Fan[i], 2) { LineJoin = PenLineJoin.Round }, geo);
                if (front) for (int k = 0; k < line.Count; k++) { bool s = k == sel && IsKeyboardFocused; g.DrawEllipse(s ? Paint.Ink : Paint.Fan[i], new Pen(Paint.Card, 2), new Point(X(line[k][0]), Y(line[k][1])), k == drag || s ? 8 : 6.5, k == drag || s ? 8 : 6.5); }
                if (!front) g.Pop();
            }
            // where each chip is right now
            for (int i = 0; i < 2; i++) if (Temps[i] >= MinT)
            {
                double x = X(Math.Min(MaxT, Temps[i])), y = Y(Levels[i] >= 0 ? Levels[i] : Curves[i].Safe(Temps[i]));
                g.DrawLine(new Pen(Paint.Fan[i], 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) }, new Point(x, Y(0)), new Point(x, y));
                g.DrawEllipse(Paint.Card, new Pen(Paint.Fan[i], 2), new Point(x, y), 5, 5);
            }
            if (Off) { g.Pop(); return; }

            // read-out under the mouse, or for the point being moved
            int show = drag >= 0 ? drag : over ? -2 : IsKeyboardFocused ? sel : -1; if (show == -1) return;
            int at = show >= 0 && show < Curves[Editing].Points.Count ? Curves[Editing].Points[show][0] : Math.Max(MinT, Math.Min(MaxT, T(mouse.X)));
            if (show < 0) g.DrawLine(new Pen(Paint.Soft, 1), new Point(X(at), Top), new Point(X(at), Y(0)));
            var rows = new[] { Text(at + "\u00B0C", Paint.Ink, 12), Text(Paint.FanName[0] + "  " + Math.Round(Curves[0].Safe(at)) + "%", Paint.Ink, 12), Text(Paint.FanName[1] + "  " + Math.Round(Curves[1].Safe(at)) + "%", Paint.Ink, 12) };
            double tw = rows.Max(r => r.Width) + 34, tx = X(at) + 14; if (tx + tw > w - 4) tx = X(at) - 14 - tw;
            g.DrawRoundedRectangle(Paint.Tip, null, new Rect(tx, Top + 2, tw, 62), 6, 6);
            g.DrawText(rows[0], new Point(tx + 10, Top + 7));
            for (int i = 0; i < 2; i++) { g.DrawEllipse(Paint.Fan[i], null, new Point(tx + 14, Top + 33 + i * 17), 4, 4); g.DrawText(rows[i + 1], new Point(tx + 24, Top + 25 + i * 17)); }
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (Off || Curves == null) return; var m = e.GetPosition(this); var c = Curves[Editing]; int i = Near(m); Focus(); e.Handled = true;
            if (e.ChangedButton == MouseButton.Right) { if (i >= 0 && c.Remove(i)) { sel = -1; Changed(); } }
            else if (e.ChangedButton == MouseButton.Left)
            {
                if (i < 0 && e.ClickCount == 2 && (i = c.Add(T(m.X))) >= 0) { c.Move(i, c.Points[i][0], P(m.Y)); Changed(); }
                if (i >= 0) { drag = sel = i; CaptureMouse(); }
            }
            InvalidateVisual();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            mouse = e.GetPosition(this); over = true; if (Curves == null) return;
            if (drag >= 0) { Curves[Editing].Move(drag, T(mouse.X), P(mouse.Y)); Changed(); } else Cursor = !Off && Near(mouse) >= 0 ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        }
        protected override void OnMouseUp(MouseButtonEventArgs e) { drag = -1; ReleaseMouseCapture(); InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { over = false; InvalidateVisual(); }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { if (sel < 0) sel = 0; InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Off || Curves == null) return; var c = Curves[Editing]; if (sel < 0 || sel >= c.Points.Count) sel = 0; var p = c.Points[sel]; bool back = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (e.Key == Key.Tab) { int next = sel + (back ? -1 : 1); if (next < 0 || next >= c.Points.Count) return; sel = next; }       // Tab leaves the chart after the last point
            else if (e.Key == Key.Left) c.Move(sel, p[0] - 1, p[1]); else if (e.Key == Key.Right) c.Move(sel, p[0] + 1, p[1]);
            else if (e.Key == Key.Up) c.Move(sel, p[0], p[1] + 1); else if (e.Key == Key.Down) c.Move(sel, p[0], p[1] - 1);
            else if (e.Key == Key.Delete) { if (c.Remove(sel)) sel = Math.Min(sel, c.Points.Count - 1); }
            else if (e.Key == Key.Insert) { int next = sel + 1 < c.Points.Count ? c.Points[sel + 1][0] : 100, i = c.Add((p[0] + next) / 2); if (i >= 0) sel = i; }
            else return;
            e.Handled = true; if (e.Key != Key.Tab) Changed(); InvalidateVisual();
        }
    }

    sealed class Deck
    {
        readonly Host host; readonly Store store; Window w; Profile cur; bool loading; CurveView chart; DispatcherTimer timer, saver; string barState = "", choosing, shownGpu; DateTime chosenAt; bool off; Action barA, barB;
        public Action<string> RestartAsAdmin = delegate { };
        public Deck(Host host) { this.host = host; store = host.Store; }
        public Window View { get { return w; } }
        T Get<T>(string name) where T : class { var o = w.FindName(name) as T; if (o == null) throw new InvalidOperationException("Window.xaml has no " + name); return o; }
        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int what, ref int value, int size);

        public void Close() { if (w != null) w.Close(); }
        public void Open()
        {
            if (w != null) { if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; w.Activate(); return; }
            Build(); w.Show(); w.Activate();
        }

        public void Build()
        {
            barState = ""; onName = null;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml")) w = (Window)XamlReader.Load(s);
            w.SourceInitialized += delegate { int on = 1; DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref on, 4); };       // dark title bar
            w.Closed += delegate { timer.Stop(); if (saver.IsEnabled) Flush(); host.WindowOpen = false; w = null; };
            if (host.Demo) w.Title = "TuneDeck (demo: a simulated laptop, nothing real is changed)";
            Get<TextBlock>("Model").Text = host.Hw.Model;
            saver = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) }; saver.Tick += delegate { if (Mouse.LeftButton != MouseButtonState.Pressed) Flush(); };       // not in the middle of a drag
            chart = new CurveView(); Get<Border>("ChartHost").Child = chart; chart.Changed = Edited;

            var list = Get<ListBox>("List"); list.SelectionChanged += delegate { var it = list.SelectedItem as ListBoxItem; if (it != null && !loading) Choose((Profile)it.Tag); };
            Get<Button>("New").Click += delegate { var p = new Profile { Name = Free("New profile") }; lock (store) store.Profiles.Add(p); Fill(); Choose(p); };
            Get<Button>("Copy").Click += delegate { var p = cur.Copy(); p.Name = Free(cur.Name); lock (store) store.Profiles.Add(p); Fill(); Choose(p); };
            Get<Button>("Delete").Click += delegate
            {
                if (store.Profiles.Count < 2 || MessageBox.Show(w, "Delete the profile \"" + cur.Name + "\"? The laptop takes over until you pick another one.", "TuneDeck", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                lock (store) { foreach (var r in store.Rules.Where(r => r.Value == cur.Name).Select(r => r.Key).ToArray()) store.Rules.Remove(r); store.Profiles.Remove(cur); }
                cur = store.Profiles[0]; Fill(); Choose(null);
            };
            var title = Get<TextBox>("Title"); title.LostKeyboardFocus += delegate { Rename(title.Text); }; title.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { Rename(title.Text); chart.Focus(); } };
            Get<Button>("BarA").Click += delegate { if (barA != null) barA(); Refresh(); }; Get<Button>("BarB").Click += delegate { if (barB != null) barB(); Refresh(); };

            Check("OwnFans", v => cur.OwnFans = v); Check("BothFans", v => cur.BothFans = v);
            Get<RadioButton>("EditCpu").Checked += delegate { chart.Editing = 0; chart.InvalidateVisual(); }; Get<RadioButton>("EditGpu").Checked += delegate { chart.Editing = 1; chart.InvalidateVisual(); };
            Preset("PreQuiet", "45:0,55:18,65:28,75:42,85:65,92:100", "45:0,55:18,65:30,75:48,83:75,88:100"); Preset("PreNormal", "40:20,55:30,65:42,75:58,85:80,92:100", "40:20,55:30,65:45,75:65,83:90,88:100"); Preset("PreCool", "40:35,55:50,65:65,75:82,83:100", "40:35,55:50,65:68,75:88,80:100");
            Segments("ModeSeg", v => cur.Mode = v); Segments("BoostSeg", v => cur.Boost = v); Segments("EppSeg", v => cur.Epp = v);
            var limit = Get<Slider>("Limit"); limit.Maximum = Math.Ceiling(host.Hw.GpuMaxClock / 15.0) * 15 + 15;
            Slide("MaxMhz", v => cur.MaxMhz = v >= 5100 ? 0 : v); Slide("Core", v => cur.GpuCore = v); Slide("Mem", v => cur.GpuMemory = v); Slide("Limit", v => cur.GpuLimit = v >= limit.Maximum ? 0 : v);
            Rule("OnAc", "ac"); Rule("OnBattery", "battery");
            var start = Get<CheckBox>("AtStart"); start.IsChecked = !host.Demo && Program.StartsWithWindows; start.IsEnabled = !host.Demo; start.Click += delegate { Program.StartsWithWindows = start.IsChecked == true; };

            if (host.Hw.Fans == FanKind.None) { Get<CheckBox>("OwnFans").IsEnabled = false; Get<TextBlock>("CurveHint").Text = "This model doesn't let programs control its fans."; }
            else Get<TextBlock>("CurveHint").Text = "Drag points. Double-click adds, right-click removes.";
            if (host.Hw.Fans == FanKind.Curve) Get<CheckBox>("BothFans").Visibility = Visibility.Collapsed;         // there the laptop follows the curve by itself
            if (!host.Hw.HasNvidia) Get<StackPanel>("GpuBox").Visibility = Visibility.Collapsed;
            Get<TextBlock>("CantText").Text = (host.Hw.HasNvidia ? "" : "No NVIDIA GPU found. ") + "Not in TuneDeck: power limits in watts, and CPU voltage.";

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; timer.Tick += delegate { Refresh(); }; timer.Start();
            host.WindowOpen = true; choosing = null; if (cur == null || !store.Profiles.Contains(cur)) cur = store.Profiles[0]; Fill(); Reveal(host.Engine.Active == null ? null : store.Find(host.Engine.Active.Name)); Refresh();
        }

        // ---------- wiring helpers ----------
        void Check(string name, Action<bool> set) { var c = Get<CheckBox>(name); c.Click += delegate { set(c.IsChecked == true); Edited(); }; }
        void Segments(string name, Action<int> set) { foreach (RadioButton r in Get<UniformGrid>(name).Children) { var b = r; b.Checked += delegate { if (loading) return; set(int.Parse((string)b.Tag, CultureInfo.InvariantCulture)); Edited(); }; } }
        void Slide(string name, Action<int> set) { var s = Get<Slider>(name); s.ValueChanged += delegate { if (loading) return; set((int)s.Value); Edited(); }; }
        void Preset(string name, string cpu, string gpu) { Get<Button>(name).Click += delegate { cur.Fans[0] = Curve.Parse(cpu); cur.Fans[1] = Curve.Parse(gpu); cur.OwnFans = host.Hw.Fans != FanKind.None; Edited(); Show(cur); }; }
        void Rule(string name, string key) { var c = Get<CheckBox>(name); c.Click += delegate { lock (store) { if (c.IsChecked == true) store.Rules[key] = cur.Name; else store.Rules.Remove(key); } Edited(); }; }
        string Free(string name) { if (name.Length > 20) name = name.Substring(0, 20); string n = name; for (int i = 2; store.Find(n) != null; i++) n = name + " " + i; return n; }

        void Edited() { if (loading) return; shownGpu = cur.GpuKey; saver.Stop(); saver.Start(); Labels(); Refresh(); }
        void Flush()                                 // a moment after the last change: save it, and apply it
        {
            saver.Stop(); try { lock (store) store.Save(); } catch (Exception e) { host.Engine.Message = "Couldn't save the profiles: " + e.Message; host.Engine.Warning = true; }
            if (!off) host.Turn(cur);
        }

        // ---------- the list always shows what is on ----------
        void Choose(Profile p)
        {
            if (saver.IsEnabled) Flush();
            choosing = p == null ? "" : p.Name; chosenAt = DateTime.UtcNow; Reveal(p); if (p == null) host.Off(); else host.Turn(p);
        }
        void Reveal(Profile p)                       // null = off: the last profile stays visible, greyed out
        {
            off = p == null; var list = Get<ListBox>("List"); loading = true; list.SelectedIndex = off ? 0 : 1 + store.Profiles.IndexOf(p); loading = false;
            foreach (var n in new[] { "Body", "Auto" }) { var b = Get<FrameworkElement>(n); b.IsEnabled = !off; b.Opacity = off ? 0.35 : 1; }
            Get<TextBox>("Title").IsReadOnly = off; Get<Button>("Copy").Visibility = Get<Button>("Delete").Visibility = off ? Visibility.Hidden : Visibility.Visible;
            Show(p ?? cur);
        }

        void Rename(string to)
        {
            if (off) return; to = new string(to.Where(c => c != '[' && c != ']' && c != '=' && c != '"' && !char.IsControl(c)).ToArray()).Trim();
            if (to.Length == 0 || to == cur.Name || to == "rules") { Get<TextBox>("Title").Text = cur.Name; return; }
            string old = cur.Name; to = Free(to); lock (store) { cur.Name = to; foreach (var r in store.Rules.Where(r => r.Value == old).Select(r => r.Key).ToArray()) store.Rules[r] = to; }
            if (host.Engine.Active != null && host.Engine.Active.Name == old) host.Engine.Active.Name = to;
            Edited(); Fill(); Reveal(cur);
        }

        // ---------- showing a profile ----------
        void Fill()
        {
            var list = Get<ListBox>("List"); loading = true; list.Items.Clear(); list.Items.Add(new ListBoxItem { Content = new StackPanel() });
            foreach (var p in store.Profiles) list.Items.Add(new ListBoxItem { Tag = p, Content = new StackPanel() });
            loading = false; Side();
        }
        void Side()
        {
            foreach (ListBoxItem it in Get<ListBox>("List").Items)
            {
                var p = (Profile)it.Tag; var box = (StackPanel)it.Content; box.Children.Clear(); bool on = p != null && host.Engine.Active != null && host.Engine.Active.Name == p.Name;
                var top = new DockPanel(); if (on) { var t = new TextBlock { Text = "\u25CF On", Foreground = Paint.Good, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(t, Dock.Right); top.Children.Add(t); }
                top.Children.Add(new TextBlock { Text = p == null ? "Off" : p.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }); box.Children.Add(top);
                box.Children.Add(new TextBlock { Text = p == null ? "The laptop decides" : Summary(p), Foreground = Paint.Soft, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                System.Windows.Automation.AutomationProperties.SetName(it, (p == null ? "Off" : p.Name) + (on ? ", on" : ""));
            }
        }
        static string Summary(Profile p)
        {
            var s = new List<string>(); s.Add(p.Mode == 2 ? "Silent" : p.Mode == 1 ? "Turbo" : "Balanced");
            if (p.Boost == 0) s.Add("no boost"); if (p.GpuCore != 0) s.Add("GPU " + Signed(p.GpuCore)); else if (p.GpuLimit > 0) s.Add("GPU " + p.GpuLimit); if (p.OwnFans) s.Add("own fans");
            return string.Join(", ", s);
        }
        static string Signed(int v) { return v > 0 ? "+" + v : v < 0 ? "\u2212" + -v : "0"; }

        void Show(Profile p)
        {
            cur = p; loading = true;
            Get<TextBox>("Title").Text = off ? "Off" : p.Name; shownGpu = p.GpuKey; Get<CheckBox>("OwnFans").IsChecked = p.OwnFans; Get<CheckBox>("BothFans").IsChecked = p.BothFans;
            Pick("ModeSeg", p.Mode); Pick("BoostSeg", p.Boost); Pick("EppSeg", p.Epp);
            Get<Slider>("MaxMhz").Value = p.MaxMhz == 0 ? 5100 : p.MaxMhz; Get<Slider>("Core").Value = p.GpuCore; Get<Slider>("Mem").Value = p.GpuMemory; var l = Get<Slider>("Limit"); l.Value = p.GpuLimit == 0 ? l.Maximum : p.GpuLimit;
            loading = false; chart.Curves = p.Fans; Labels(); Refresh();
        }
        void Pick(string name, int value)            // the nearest choice, so a hand-edited value still shows something
        {
            var all = Get<UniformGrid>(name).Children.Cast<RadioButton>().ToArray(); int best = 0;
            for (int i = 1; i < all.Length; i++) { int v = int.Parse((string)all[i].Tag), b = int.Parse((string)all[best].Tag); if (value >= 0 && v >= 0 && (b < 0 || Math.Abs(v - value) < Math.Abs(b - value))) best = i; }
            all[best].IsChecked = true;
        }
        void Labels()
        {
            Get<TextBlock>("MaxMhzText").Text = cur.MaxMhz == 0 ? "No limit" : (cur.MaxMhz / 1000.0).ToString("0.0", CultureInfo.CurrentCulture) + " GHz";
            Get<TextBlock>("CoreText").Text = cur.GpuCore == 0 ? "Normal" : Signed(cur.GpuCore) + " MHz"; Get<TextBlock>("MemText").Text = cur.GpuMemory == 0 ? "Normal" : Signed(cur.GpuMemory) + " MHz"; Get<TextBlock>("LimitText").Text = cur.GpuLimit == 0 ? "No limit" : cur.GpuLimit + " MHz";
            Get<CheckBox>("BothFans").IsEnabled = cur.OwnFans; chart.Off = !cur.OwnFans; chart.InvalidateVisual();
            loading = true; string r; Get<CheckBox>("OnAc").IsChecked = store.Rules.TryGetValue("ac", out r) && r == cur.Name; Get<CheckBox>("OnBattery").IsChecked = store.Rules.TryGetValue("battery", out r) && r == cur.Name; loading = false;
            Games(); Side();
        }

        // ---------- programs that turn a profile on ----------
        void Games()
        {
            var box = Get<WrapPanel>("Games"); box.Children.Clear();
            foreach (var k in store.Rules.Where(r => r.Key.StartsWith("game:") && r.Value == cur.Name).Select(r => r.Key).ToArray())
            {
                string key = k; var b = new Button { Content = k.Substring(5).Replace(".exe", "") + "  \u2715", Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4), ToolTip = "Remove" };
                b.Click += delegate { lock (store) store.Rules.Remove(key); Edited(); }; box.Children.Add(b);
            }
            var add = new Button { Content = "+ Program", Style = (Style)w.FindResource("Quiet") }; add.Click += delegate { PickProgram(add); }; box.Children.Add(add);
        }
        void PickProgram(Button at)
        {
            var menu = new ContextMenu { PlacementTarget = at, Placement = PlacementMode.Top }; var seen = new HashSet<string>();
            foreach (var p in Process.GetProcesses().OrderBy(p => p.ProcessName))
            {
                try { if (p.MainWindowHandle == IntPtr.Zero || p.MainWindowTitle.Length == 0) continue; } catch (Exception) { continue; }
                string exe = p.ProcessName.ToLowerInvariant() + ".exe", title = p.MainWindowTitle; if (exe == "tunedeck.exe" || exe == "explorer.exe" || exe == "applicationframehost.exe" || exe == "textinputhost.exe" || !seen.Add(exe)) continue;
                var it = new MenuItem { Header = new TextBlock { Text = p.ProcessName + "  (" + (title.Length > 40 ? title.Substring(0, 40) + "\u2026" : title) + ")" } }; it.Click += delegate { lock (store) store.Rules["game:" + exe] = cur.Name; Edited(); }; menu.Items.Add(it);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Start the game first, then add it here", IsEnabled = false });
            menu.IsOpen = true;
        }

        // ---------- live values and the message bar, twice a second ----------
        static readonly string[][] rivals = { new[] { "ghelper.exe", "G-Helper" }, new[] { "armourycrate.exe", "Armoury Crate" }, new[] { "armourycrate.service.exe", "Armoury Crate" }, new[] { "throttlestop.exe", "ThrottleStop" }, new[] { "msiafterburner.exe", "MSI Afterburner" }, new[] { "fancontrol.exe", "FanControl" } };
        static string Num(int v, string unit) { return v < 0 ? "\u2013" : v + unit; }
        static bool Same(Profile a, Profile b) { return a.ToLines().Skip(1).Where(l => !l.StartsWith("kept=")).SequenceEqual(b.ToLines().Skip(1).Where(l => !l.StartsWith("kept="))); }
        string onName;

        public void Refresh()
        {
            if (w == null || cur == null) return; var l = host.Now; var e = host.Engine; var on = e.Active;
            Get<TextBlock>("CpuBig").Text = Num(l.CpuTemp, "\u00B0C"); Get<TextBlock>("CpuSub").Text = Num(l.CpuUse, "%") + (l.CpuMhz > 0 ? "  \u00B7  " + (l.CpuMhz / 1000.0).ToString("0.0") + " GHz" : "");
            var g = l.Gpu; Get<TextBlock>("GpuBig").Text = Num(l.GpuTemp >= 0 ? l.GpuTemp : g.Temp, "\u00B0C");
            Get<TextBlock>("GpuSub").Text = g.Asleep ? "Asleep, saving power" : Num(g.Use, "%") + (g.Clock > 0 ? "  \u00B7  " + g.Clock + " MHz" : "") + (g.Watts >= 0 ? "  \u00B7  " + Math.Round(g.Watts) + " W" : ""); Get<TextBlock>("GpuWhy").Text = Held(g.Limits, g.Use);
            Get<TextBlock>("FanBig").Text = l.Rpm[0] < 0 && l.Rpm[1] < 0 ? "\u2013" : Num(l.Rpm[0], "") + " / " + Num(l.Rpm[1], "");
            Get<TextBlock>("FanSub").Text = "rpm  \u00B7  " + (on == null || !on.OwnFans ? "the laptop decides" : l.Level[0] >= 0 ? "set to " + l.Level[0] + "% / " + l.Level[1] + "%" : "following your curve");
            if (chart.Temps[0] != l.CpuTemp || chart.Temps[1] != l.GpuTemp || !chart.Levels.SequenceEqual(l.Level)) { chart.Temps = new[] { l.CpuTemp, l.GpuTemp }; chart.Levels = on != null && on.Name == cur.Name && Same(on, cur) ? l.Level : new[] { -1, -1 }; chart.InvalidateVisual(); }

            string name = on == null ? "" : on.Name; if (name != onName) { onName = name; Side(); }
            if (choosing != null && (choosing == name || (DateTime.UtcNow - chosenAt).TotalSeconds > 8)) choosing = null;
            if (choosing == null && name != (off ? "" : cur.Name)) { Reveal(on == null ? null : store.Find(name)); return; }       // a rule, the tray menu or a safety stop changed it
            if (shownGpu != cur.GpuKey && !saver.IsEnabled) Show(cur);                                                            // the GPU clocks were undone
            Get<Button>("Delete").IsEnabled = store.Profiles.Count > 1;

            var rival = rivals.FirstOrDefault(r => host.Running.Contains(r[0]));
            if (e.Waiting) Bar("wait", "\uE7BA", Paint.Warn, "Keep these GPU settings? If you do nothing, they're undone in " + e.WaitLeft + " s.", "Keep", delegate { host.Do(e.Confirm); }, "Undo", delegate { host.Do(delegate { e.Undo("GPU settings undone.", false); }); });
            else if (e.GpuHeldBack) Bar("held", "\uE7BA", Paint.Warn, e.HeldBackText, "Use them", delegate { e.Warning = false; host.Turn(cur); }, null, null);
            else if (e.Warning) Bar("warn" + e.Message, "\uE7BA", Paint.Warn, e.Message, "OK", delegate { e.Warning = false; e.Message = ""; }, null, null);
            else if (rival != null) Bar("rival" + rival[1], "\uE7BA", Paint.Warn, rival[1] + " is running too. Close one of the two, or they'll keep changing each other's settings.", null, null, null, null);
            else if (off) Bar("off", "\uE946", Paint.Soft, "Off: the laptop decides everything. Pick a profile on the left to turn it on.", null, null, null, null);
            else if (cur.TouchesGpu && !host.Hw.Admin) Bar("admin", "\uE7EF", Paint.Soft, cur.Name + " is on, except its GPU clocks: those need administrator rights.", "Restart as administrator", delegate { if (saver.IsEnabled) Flush(); RestartAsAdmin(cur.Name); }, null, null);
            else Bar("on", "\uE73E", Paint.Good, cur.Name + " is on. Changes apply by themselves.", null, null, null, null);
        }
        static string Held(ulong r, int use) { return use < 60 ? "" : (r & 0x60) != 0 ? "  \u00B7  slowed by heat" : (r & 0x84) != 0 ? "  \u00B7  at its power limit" : ""; }
        void Bar(string state, string icon, Brush color, string text, string a, Action doA, string b, Action doB)
        {
            barA = doA; barB = doB; var t = Get<TextBlock>("BarText"); if (t.Text != text) t.Text = text; if (state == barState) return; barState = state;
            var i = Get<TextBlock>("BarIcon"); i.Text = icon; i.Foreground = color;
            foreach (var x in new[] { new { B = Get<Button>("BarA"), T = a }, new { B = Get<Button>("BarB"), T = b } }) { x.B.Content = x.T; x.B.Visibility = x.T == null ? Visibility.Collapsed : Visibility.Visible; }
        }
    }
}
