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
        public static readonly Brush Ink = Of("#EFEFEF"), Soft = Of("#9C9C9C"), Card = Of("#191919"), Grid = Of("#2C2C2C"), Tip = Of("#333333"), Good = Of("#0AAC23"), Warn = Of("#FAB219");
        public static readonly Brush[] Fan = { Of("#3987E5"), Of("#D95926") };
        public static readonly string[] FanName = { "CPU fan", "GPU fan" };
    }

    // The fan curve editor
    sealed class CurveView : FrameworkElement
    {
        const double Left = 40, Right = 16, Top = 12, Bottom = 28; const int MinT = 30, MaxT = 100;
        public Curve[] Curves; public int Editing; public bool Off, Both; public int[] Temps = { -1, -1 }, Levels = { -1, -1 };      // Off: the line isn't used now. Both: the fans work together, so one speed is for the two of them
        public Action Changed = delegate { }; public object Sync = new object(); int drag = -1, sel = -1, hot = -1; Point mouse; bool over;
        static readonly Typeface face = new Typeface("Segoe UI");

        public CurveView() { Focusable = true; FocusVisualStyle = null; ClipToBounds = true; System.Windows.Automation.AutomationProperties.SetName(this, "Fan curve. Tab picks a point, arrow keys move it, Insert adds one, Delete removes it."); }
        double X(double t) { return Left + (Math.Max(MinT, t) - MinT) / (MaxT - MinT) * (ActualWidth - Left - Right); }
        double Y(double p) { return Top + (100 - p) / 100 * (ActualHeight - Top - Bottom); }
        int T(double x) { return (int)Math.Round(MinT + (x - Left) / (ActualWidth - Left - Right) * (MaxT - MinT)); }
        int P(double y) { return (int)Math.Round(100 - (y - Top) / (ActualHeight - Top - Bottom) * 100); }
        FormattedText Text(string s, Brush b, double size) { return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip); }
        // The numbers on the left are buttons: they set the whole curve to that speed
        public int PercentAt(Point m) { if (Off || m.X < 0 || m.X > Left - 3) return -1; for (int p = 0; p <= 100; p += 25) if (Math.Abs(m.Y - Y(p)) <= 12) return p; return -1; }
        public void SetAll(int percent) { lock (Sync) for (int i = 0; i < 2; i++) if (Both || i == Editing) Curves[i].Flat(percent); sel = -1; Changed(); InvalidateVisual(); }
        int Near(Point m) { int best = -1; double d = 16 * 16; for (int i = 0; i < Curves[Editing].Points.Count; i++) { var p = Curves[Editing].Points[i]; double dx = X(p[0]) - m.X, dy = Y(p[1]) - m.Y; if (dx * dx + dy * dy < d) { d = dx * dx + dy * dy; best = i; } } return best; }

        protected override void OnRender(DrawingContext g)
        {
            double w = ActualWidth, h = ActualHeight; if (w < 120 || h < 90 || Curves == null) return;
            g.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            var grid = new Pen(Paint.Grid, 1);
            for (int p = 0; p <= 100; p += 25) { g.DrawLine(grid, new Point(Left, Y(p)), new Point(w - Right, Y(p))); var t = Text(p + "%", p == hot ? Paint.Ink : Paint.Soft, 11); if (p == hot) g.DrawRoundedRectangle(Paint.Tip, null, new Rect(Left - 14 - t.Width, Y(p) - t.Height / 2 - 3, t.Width + 12, t.Height + 6), 4, 4); g.DrawText(t, new Point(Left - 8 - t.Width, Y(p) - t.Height / 2)); }
            for (int c = MinT; c <= MaxT; c += 10) { var t = Text(c + "\u00B0", Paint.Soft, 11); g.DrawText(t, new Point(X(c) - t.Width / 2, h - Bottom + 7)); }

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
            if (Off) g.Pop();
            // The two dots are live: the temperature of each chip and the speed its fan really has, whoever controls it. They never take their height from the line.
            for (int i = 0; i < 2; i++) if (Temps[i] >= 0 && Levels[i] >= 0)
            {
                var dot = new Point(X(Math.Min(MaxT, Temps[i])), Y(Levels[i]));
                g.DrawLine(new Pen(Paint.Fan[i], 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) }, new Point(dot.X, Y(0)), dot);
                g.DrawEllipse(Paint.Card, new Pen(Paint.Fan[i], 2), dot, 5, 5);
            }
            if (Off) return;

            if (hot >= 0 && drag < 0)            // what a click on this number would do
            {
                g.DrawLine(new Pen(Paint.Ink, 1) { DashStyle = new DashStyle(new double[] { 4, 4 }, 0) }, new Point(Left, Y(hot)), new Point(w - Right, Y(hot)));
                var say = Text("Set " + (Both ? "both fans" : "the " + Paint.FanName[Editing]) + " to " + hot + "%", Paint.Ink, 12); double sy = hot >= 75 ? Y(hot) + 8 : Y(hot) - 32;
                g.DrawRoundedRectangle(Paint.Tip, null, new Rect(Left + 10, sy, say.Width + 20, 24), 6, 6); g.DrawText(say, new Point(Left + 20, sy + 12 - say.Height / 2)); return;
            }
            // read-out under the mouse, or for the point being moved
            int show = drag >= 0 ? drag : over ? -2 : IsKeyboardFocused ? sel : -1; if (show == -1) return;
            int at = show >= 0 && show < Curves[Editing].Points.Count ? Curves[Editing].Points[show][0] : Math.Max(MinT, Math.Min(MaxT, T(mouse.X)));
            if (show < 0) g.DrawLine(new Pen(Paint.Soft, 1), new Point(X(at), Top), new Point(X(at), Y(0)));
            var rows = new[] { Text(at + "\u00B0C", Paint.Ink, 12), Text(Paint.FanName[0] + "  " + Math.Round(Curves[0].At(at)) + "%", Paint.Ink, 12), Text(Paint.FanName[1] + "  " + Math.Round(Curves[1].At(at)) + "%", Paint.Ink, 12) };
            double tw = rows.Max(r => r.Width) + 34, tx = X(at) + 14; if (tx + tw > w - 4) tx = X(at) - 14 - tw;
            g.DrawRoundedRectangle(Paint.Tip, null, new Rect(tx, Top + 2, tw, 62), 6, 6);
            g.DrawText(rows[0], new Point(tx + 10, Top + 7));
            for (int i = 0; i < 2; i++) { g.DrawEllipse(Paint.Fan[i], null, new Point(tx + 14, Top + 33 + i * 17), 4, 4); g.DrawText(rows[i + 1], new Point(tx + 24, Top + 25 + i * 17)); }
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (Off || Curves == null) return; var m = e.GetPosition(this); var c = Curves[Editing]; int i = Near(m), pct = PercentAt(m); Focus(); e.Handled = true;
            if (pct >= 0) { if (e.ChangedButton == MouseButton.Left) SetAll(pct); return; }
            if (e.ChangedButton == MouseButton.Right) { bool gone; lock (Sync) gone = i >= 0 && c.Remove(i); if (gone) { sel = -1; Changed(); } }
            else if (e.ChangedButton == MouseButton.Left)
            {
                if (i < 0 && e.ClickCount == 2) { lock (Sync) if ((i = c.Add(T(m.X))) >= 0) c.Move(i, c.Points[i][0], P(m.Y)); if (i >= 0) Changed(); }
                if (i >= 0) { drag = sel = i; CaptureMouse(); }
            }
            InvalidateVisual();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            mouse = e.GetPosition(this); over = true; if (Curves == null) return;
            if (drag >= 0 && drag < Curves[Editing].Points.Count) { lock (Sync) Curves[Editing].Move(drag, T(mouse.X), P(mouse.Y)); Changed(); } else { hot = PercentAt(mouse); Cursor = hot >= 0 || !Off && Near(mouse) >= 0 ? Cursors.Hand : Cursors.Arrow; }
            InvalidateVisual();
        }
        protected override void OnMouseUp(MouseButtonEventArgs e) { drag = -1; ReleaseMouseCapture(); InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { over = false; hot = -1; InvalidateVisual(); }
        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { if (sel < 0) sel = 0; InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Off || Curves == null) return; var c = Curves[Editing]; if (sel < 0 || sel >= c.Points.Count) sel = 0; var p = c.Points[sel]; bool back = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            lock (Sync)
            {
            if (e.Key == Key.Tab) { int next = sel + (back ? -1 : 1); if (next < 0 || next >= c.Points.Count) return; sel = next; }       // Tab leaves the chart after the last point
            else if (e.Key == Key.Left) c.Move(sel, p[0] - 1, p[1]); else if (e.Key == Key.Right) c.Move(sel, p[0] + 1, p[1]);
            else if (e.Key == Key.Up) c.Move(sel, p[0], p[1] + 1); else if (e.Key == Key.Down) c.Move(sel, p[0], p[1] - 1);
            else if (e.Key == Key.Delete) { if (c.Remove(sel)) sel = Math.Min(sel, c.Points.Count - 1); }
            else if (e.Key == Key.Insert) { int next = sel + 1 < c.Points.Count ? c.Points[sel + 1][0] : 100, i = c.Add((p[0] + next) / 2); if (i >= 0) sel = i; }
            else return;
            }
            e.Handled = true; if (e.Key != Key.Tab) Changed(); InvalidateVisual();
        }
    }

    // CPU and GPU temperature over the last three minutes, with their limits
    sealed class HistoryView : FrameworkElement
    {
        const double Left = 40, Right = 64, Top = 10, Bottom = 24; const int Low = 30, High = 100, Span = 180;
        readonly List<int[]> past = new List<int[]>(); readonly List<DateTime> when = new List<DateTime>(); public int[] Limit = { 0, 0 }; Point mouse; bool over; static readonly Typeface face = new Typeface("Segoe UI");
        public HistoryView() { ClipToBounds = true; System.Windows.Automation.AutomationProperties.SetName(this, "CPU and GPU temperature over the last three minutes"); }
        public void Add(int cpu, int gpu, DateTime t) { past.Add(new[] { cpu, gpu }); when.Add(t); while (when.Count > 0 && (t - when[0]).TotalSeconds > Span + 5) { when.RemoveAt(0); past.RemoveAt(0); } InvalidateVisual(); }
        FormattedText Text(string s, Brush b, double size) { return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip); }
        protected override void OnMouseMove(MouseEventArgs e) { mouse = e.GetPosition(this); over = true; InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { over = false; InvalidateVisual(); }

        protected override void OnRender(DrawingContext g)
        {
            double w = ActualWidth, h = ActualHeight; if (w < 160 || h < 80) return; g.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            var now = when.Count > 0 ? when[when.Count - 1] : DateTime.UtcNow; Func<DateTime, double> x = t => w - Right - (now - t).TotalSeconds / Span * (w - Left - Right); Func<double, double> y = v => Top + (High - Math.Max(Low, Math.Min(High, v))) / (High - Low) * (h - Top - Bottom);
            var grid = new Pen(Paint.Grid, 1); int step = h < 200 ? 20 : 10;
            for (int v = High; v >= Low; v -= step) { g.DrawLine(grid, new Point(Left, y(v)), new Point(w - Right, y(v))); var t = Text(v + "\u00B0", Paint.Soft, 11); g.DrawText(t, new Point(Left - 8 - t.Width, y(v) - t.Height / 2)); }
            for (int m = 0; m <= 3; m++) { var t = Text(m == 0 ? "now" : m + " min ago", Paint.Soft, 11); g.DrawText(t, new Point(Math.Max(0, w - Right - m * 60.0 / Span * (w - Left - Right) - t.Width / 2), h - Bottom + 6)); }
            var ends = new double[2];
            for (int i = 0; i < 2; i++)
            {
                if (Limit[i] > 0) g.DrawLine(new Pen(Paint.Fan[i], 1) { DashStyle = new DashStyle(new double[] { 5, 4 }, 0) }, new Point(Left, y(Limit[i])), new Point(w - Right, y(Limit[i])));
                var line = new StreamGeometry(); using (var c = line.Open()) { bool open = false; for (int k = 0; k < past.Count; k++) { if (past[k][i] < 0 || (now - when[k]).TotalSeconds > Span) { open = false; continue; } var p = new Point(x(when[k]), y(past[k][i])); if (open) c.LineTo(p, true, true); else { c.BeginFigure(p, false, false); open = true; } } }
                g.DrawGeometry(null, new Pen(Paint.Fan[i], 2) { LineJoin = PenLineJoin.Round }, line);
                ends[i] = past.Count > 0 && past[past.Count - 1][i] >= 0 ? y(past[past.Count - 1][i]) : -1; if (ends[i] >= 0) g.DrawEllipse(Paint.Fan[i], new Pen(Paint.Card, 2), new Point(w - Right, ends[i]), 5, 5);
            }
            if (past.Count == 0) return; var last = past[past.Count - 1]; double[] at = { ends[0], ends[1] };
            if (ends[0] >= 0 && ends[1] >= 0 && Math.Abs(ends[0] - ends[1]) < 15) { double mid = (ends[0] + ends[1]) / 2; bool cpuUp = ends[0] <= ends[1]; at[0] = mid + (cpuUp ? -7.5 : 7.5); at[1] = mid + (cpuUp ? 7.5 : -7.5); }      // keep the two labels apart
            for (int i = 0; i < 2; i++) if (ends[i] >= 0) { var t = Text((i == 0 ? "CPU " : "GPU ") + last[i] + "\u00B0", Paint.Ink, 12); g.DrawText(t, new Point(w - Right + 9, at[i] - t.Height / 2)); }

            if (!over || mouse.X < Left || mouse.X > w - Right) return; int best = 0; for (int k = 1; k < when.Count; k++) if (Math.Abs(x(when[k]) - mouse.X) < Math.Abs(x(when[best]) - mouse.X)) best = k;
            double mx = x(when[best]); if (mx < Left) return; g.DrawLine(new Pen(Paint.Soft, 1), new Point(mx, Top), new Point(mx, h - Bottom));
            var rows = new[] { Text(Math.Round((now - when[best]).TotalSeconds) + " s ago", Paint.Ink, 12), Text("CPU  " + (past[best][0] < 0 ? "\u2013" : past[best][0] + "\u00B0C"), Paint.Ink, 12), Text("GPU  " + (past[best][1] < 0 ? "\u2013" : past[best][1] + "\u00B0C"), Paint.Ink, 12) };
            double tw = rows.Max(r => r.Width) + 34, tx = mx + 12; if (tx + tw > w - Right) tx = mx - 12 - tw; g.DrawRoundedRectangle(Paint.Tip, null, new Rect(tx, Top + 2, tw, 62), 6, 6); g.DrawText(rows[0], new Point(tx + 10, Top + 7));
            for (int i = 0; i < 2; i++) { g.DrawEllipse(Paint.Fan[i], null, new Point(tx + 14, Top + 33 + i * 17), 4, 4); g.DrawText(rows[i + 1], new Point(tx + 24, Top + 25 + i * 17)); }
        }
    }

    sealed class Deck
    {
        readonly Host host; readonly Store store; Window w; Profile cur; bool loading; CurveView chart; HistoryView history; Live seen; List<Found> othersSeen; volatile bool clearing; DispatcherTimer timer, saver; string barState = "", shownGpu; int asked; volatile int served; bool off; Action barA, barB;
        public Action<string> RestartAsAdmin = delegate { }; public readonly Lights Lights; public readonly HotKeys Keys; string recording; Button recordingBox; DateTime screenRead;
        public Deck(Host host, Lights lights = null, HotKeys keys = null) { this.host = host; store = host.Store; Lights = lights ?? new Lights(host); Keys = keys ?? new HotKeys(host, Lights, true); }
        public bool InFront { get { return w != null && w.IsActive; } }
        public Window View { get { return w; } }
        T Get<T>(string name) where T : class { var o = w.FindName(name) as T; if (o == null) throw new InvalidOperationException("Window.xaml has no " + name); return o; }
        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int what, ref int value, int size);

        public void Close() { if (w != null) w.Close(); }
        public void Open()
        {
            if (w != null) { if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; Front(); return; }
            Build(); w.Show(); Front();
        }
        void Front() { w.Activate(); if (!w.IsActive) { w.Topmost = true; w.Topmost = false; w.Activate(); } }       // after one of the laptop's own keys, Windows doesn't always let a window come forward

        public void Build()
        {
            barState = ""; onName = null;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml")) w = (Window)XamlReader.Load(s);
            w.SourceInitialized += delegate { int on = 1; DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref on, 4); };       // dark title bar
            w.StateChanged += delegate { host.WindowOpen = w.WindowState != WindowState.Minimized; };       // nobody looks at a minimized window, so measure less and let the GPU sleep
            var room = SystemParameters.WorkArea; if (w.Height > room.Height) w.Height = Math.Max(w.MinHeight, room.Height); if (w.Width > room.Width) w.Width = Math.Max(w.MinWidth, room.Width);      // small or scaled screens
            w.Closed += delegate { timer.Stop(); if (saver.IsEnabled) Flush(); host.WindowOpen = false; w = null; };
            if (host.Demo) w.Title = "TuneDeck (demo: a simulated laptop, nothing real is changed)";
            Get<TextBlock>("Model").Text = host.Hw.Model;
            saver = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) }; saver.Tick += delegate { if (Mouse.LeftButton != MouseButtonState.Pressed) Flush(); };       // not in the middle of a drag
            chart = new CurveView { Sync = store }; Get<Border>("ChartHost").Child = chart; chart.Changed = Edited; history = new HistoryView(); Get<Border>("HistoryHost").Child = history; seen = null; othersSeen = null;

            var list = Get<ListBox>("List"); list.SelectionChanged += delegate { var it = list.SelectedItem as ListBoxItem; if (it != null && !loading) { Settings(false); Choose((Profile)it.Tag); } }; list.PreviewMouseLeftButtonUp += delegate { Settings(false); };
            Get<Button>("New").Click += delegate { var p = new Profile { Name = Free("New profile") }; lock (store) store.Profiles.Add(p); Fill(); Choose(p); };
            Get<Button>("Copy").Click += delegate { var p = cur.Copy(); p.Name = Free(cur.Name); lock (store) store.Profiles.Add(p); Fill(); Choose(p); };
            Get<Button>("Delete").Click += delegate
            {
                if (store.Profiles.Count < 2 || MessageBox.Show(w, "Delete the profile \"" + cur.Name + "\"? The laptop takes over until you pick another one.", "TuneDeck", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                lock (store) { foreach (var r in store.Rules.Where(r => r.Value == cur.Name).Select(r => r.Key).ToArray()) store.Rules.Remove(r); store.Profiles.Remove(cur); }
                Keys.Renamed(cur.Name, null); cur = store.Profiles[0]; Fill(); Choose(null);
            };
            var title = Get<TextBox>("Title"); title.LostKeyboardFocus += delegate { Rename(title.Text); }; title.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) { Rename(title.Text); chart.Focus(); } else if (e.Key == Key.Escape) { title.Text = off ? "Off" : cur.Name; chart.Focus(); } };
            Get<Button>("BarA").Click += delegate { if (barA != null) barA(); Refresh(); }; Get<Button>("BarB").Click += delegate { if (barB != null) barB(); Refresh(); };

            Check("OwnFans", v => cur.OwnFans = v); Check("BothFans", v => cur.BothFans = v);
            Get<RadioButton>("EditCpu").Checked += delegate { chart.Editing = 0; chart.InvalidateVisual(); }; Get<RadioButton>("EditGpu").Checked += delegate { chart.Editing = 1; chart.InvalidateVisual(); };
            Preset("PreQuiet", "45:0,55:18,65:28,75:42,85:65,92:100", "45:0,55:18,65:30,75:48,83:75,88:100"); Preset("PreNormal", "40:20,55:30,65:42,75:58,85:80,92:100", "40:20,55:30,65:45,75:65,83:90,88:100"); Preset("PreCool", "40:35,55:50,65:65,75:82,83:100", "40:35,55:50,65:68,75:88,80:100");
            Segments("ModeSeg", v => cur.Mode = v); Segments("BoostSeg", v => cur.Boost = v); Segments("EppSeg", v => cur.Epp = v);
            var limit = Get<Slider>("Limit"); limit.Maximum = Math.Ceiling(host.Hw.GpuMaxClock / 15.0) * 15 + 15;
            Slide("MaxMhz", v => cur.MaxMhz = v >= 5100 ? 0 : v); Slide("Core", v => cur.GpuCore = v); Slide("Mem", v => cur.GpuMemory = v); Slide("Limit", v => cur.GpuLimit = v >= limit.Maximum ? 0 : v);
            Slide("CpuHeat", v => cur.CpuHeat = v > Limits.CpuHeatMax ? 0 : v); Slide("GpuHeat", v => cur.GpuHeat = v > Limits.GpuHeatMax ? 0 : v);
            Get<RadioButton>("TabFans").Checked += delegate { Tab(); }; Get<RadioButton>("TabHeat").Checked += delegate { Tab(); };
            Get<Button>("OpenSettings").Click += delegate { Settings(true); }; Get<Button>("CloseSettings").Click += delegate { Settings(false); };
            Get<Button>("ClearAll").Click += delegate { Clear(); }; Get<Button>("RestoreServices").Click += delegate { InBackground("Turning them back on...", host.Rivals.Restore, "The services are back on."); };
            Option("AutoClose", "autoclose"); Get<TextBlock>("VersionText").Text = "This is TuneDeck " + Updater.Current + ". Once a day it asks GitHub whether there's a newer one. Nothing is downloaded until you say yes.";
            var auto = Get<CheckBox>("AutoUpdate"); auto.IsChecked = Updater.Enabled; auto.Click += delegate { Updater.Enabled = auto.IsChecked == true; }; Get<Button>("CheckUpdate").Click += delegate { if (!host.Demo) Updater.Look(true); };
            if (!host.Hw.AsusModes) { var m = Get<TextBlock>("ModeText"); m.Text = "Windows power mode"; m.ToolTip = "This laptop has no ASUS modes, so TuneDeck uses the ones from Windows"; int n = 0; foreach (RadioButton r in Get<UniformGrid>("ModeSeg").Children) r.Content = new[] { "Save power", "Balanced", "Fast" }[n++]; }
            Rule("OnAc", "ac"); Rule("OnBattery", "battery");
            var start = Get<CheckBox>("AtStart"); start.IsChecked = !host.Demo && Program.StartsWithWindows; start.IsEnabled = !host.Demo; start.Click += delegate { Program.StartsWithWindows = start.IsChecked == true; };

            if (host.Hw.Fans == FanKind.None) { Get<RadioButton>("TabFans").Visibility = Visibility.Collapsed; Get<RadioButton>("TabHeat").IsChecked = true; }      // no fan control here: hold the temperature instead
            Get<TextBlock>("CurveHint").Text = "Drag points or click a %. Double-click adds, right-click removes.";
            if (host.Hw.Fans == FanKind.Curve) Get<CheckBox>("BothFans").Visibility = Visibility.Collapsed;         // there the laptop follows the curve by itself
            if (!host.Hw.HasNvidia) Get<StackPanel>("GpuBox").Visibility = Get<StackPanel>("GpuHeatBox").Visibility = Visibility.Collapsed; Tab();
            Get<TextBlock>("CantText").Text = (host.Hw.HasNvidia ? "" : "No NVIDIA GPU found. ") + "Not in TuneDeck: power limits in watts, and CPU voltage.";

            LightControls(); KeyControls();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; timer.Tick += delegate { Refresh(); }; timer.Start();
            host.WindowOpen = true; asked = served; if (cur == null || !store.Profiles.Contains(cur)) cur = store.Profiles[0]; Fill(); var now = host.Engine.Active; Reveal(now == null ? null : store.Find(now.Name)); Refresh();
        }

        void Tab()
        {
            bool heat = Get<RadioButton>("TabHeat").IsChecked == true; Get<FrameworkElement>("HeatView").Visibility = heat ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("FanView").Visibility = heat ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------- the Settings page ----------
        void Settings(bool open) { Get<FrameworkElement>("SettingsView").Visibility = open ? Visibility.Visible : Visibility.Collapsed; Get<FrameworkElement>("MainView").Visibility = open ? Visibility.Collapsed : Visibility.Visible; if (open) { ShowOthers(); ShowKeys(); } else StopRecording(); }
        void Option(string name, string key) { var c = Get<CheckBox>(name); c.IsChecked = store.Options.ContainsKey(key); c.Click += delegate { lock (store) { if (c.IsChecked == true) store.Options[key] = "1"; else store.Options.Remove(key); } saver.Stop(); saver.Start(); }; }
        void Clear() { InBackground("Closing them...", host.Rivals.Clear, "They're closed."); }
        void InBackground(string busy, Func<string> work, string done)       // never on the hardware thread: Windows may be waiting for the user's permission
        {
            if (clearing) return; clearing = true; var ui = w.Dispatcher; Get<TextBlock>("ClearText").Text = busy; ShowOthers();
            System.Threading.Tasks.Task.Run(delegate { string r; try { r = work(); host.Others = host.Rivals.Look(host.Sys.Programs(), true); } catch (Exception e) { r = "That didn't work: " + e.Message; } return r; })
                .ContinueWith(t => ui.BeginInvoke(new Action(delegate { clearing = false; if (w == null) return; Get<TextBlock>("ClearText").Text = t.Result ?? done; if (t.Result != null && Get<FrameworkElement>("SettingsView").Visibility != Visibility.Visible) { host.Engine.Message = t.Result; host.Engine.Warning = true; } ShowOthers(); Refresh(); })));
        }
        void ShowOthers()
        {
            var box = Get<StackPanel>("Others"); var all = othersSeen = host.Others; box.Children.Clear();
            foreach (var f in all)
            {
                var row = new DockPanel { Margin = new Thickness(0, 5, 0, 5) }; var s = new TextBlock { Text = f.Running ? "Running" : f.Off ? "Off" : "Starts with Windows", Foreground = f.Running ? Paint.Warn : f.Off ? Paint.Good : Paint.Soft, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(s, Dock.Right); row.Children.Add(s);
                var text = new StackPanel(); text.Children.Add(new TextBlock { Text = f.Who.Name + (f.Who.Services.Length > 0 && (f.Off || f.Services.Count > 0) ? "  (service)" : ""), FontWeight = FontWeights.SemiBold }); text.Children.Add(new TextBlock { Text = f.Who.Note, Foreground = Paint.Soft, FontSize = 12, TextWrapping = TextWrapping.Wrap }); row.Children.Add(text); box.Children.Add(row);
            }
            bool any = all.Any(f => !f.Off); if (!any) box.Children.Add(new TextBlock { Text = "\u2713  Nothing is interfering right now.", Foreground = Paint.Soft, Margin = new Thickness(0, 5, 0, 0) });
            bool admin = !host.Sys.Admin && all.Any(f => f.Services.Count > 0); var close = Get<Button>("ClearAll"); close.Visibility = any ? Visibility.Visible : Visibility.Collapsed; close.IsEnabled = !clearing; close.Content = admin ? "Close them all (asks for permission)" : "Close them all";
            var back = Get<Button>("RestoreServices"); back.Visibility = host.Rivals.CanRestore ? Visibility.Visible : Visibility.Collapsed; back.IsEnabled = !clearing;
        }

        // ---------- keyboard light and screen: the same for every profile ----------
        void LightControls()
        {
            var hw = host.Hw; Get<FrameworkElement>("KeyLightBox").Visibility = hw.HasLight ? Visibility.Visible : Visibility.Collapsed; Get<FrameworkElement>("OpenEffects").Visibility = hw.HasEffects ? Visibility.Visible : Visibility.Collapsed;
            var key = Get<Slider>("KeyLight"); key.ValueChanged += delegate { if (!loading) { Lights.SetLevel((int)key.Value); ShowLights(); } }; var screen = Get<Slider>("ScreenLight"); screen.ValueChanged += delegate { if (!loading) { Lights.SetScreen((int)screen.Value); ShowLights(); } };
            var popup = Get<Popup>("Effects"); var open = Get<Button>("OpenEffects"); popup.PlacementTarget = open; DateTime closed = DateTime.MinValue; popup.Closed += delegate { closed = DateTime.UtcNow; }; open.Click += delegate { if ((DateTime.UtcNow - closed).TotalMilliseconds > 200) popup.IsOpen = true; };       // a click on the button also closes it
            var seg = Get<UniformGrid>("EffectSeg"); for (int i = 0; i < (hw.HasColors ? Glow.Effect.Length : 2); i++) { int n = i; var b = new RadioButton { Content = Glow.Effect[i], Style = (Style)w.FindResource("Seg"), GroupName = "effect", FontSize = 12 }; b.Checked += delegate { if (loading) return; Lights.SetEffect(n, Lights.Color); ShowLights(); }; seg.Children.Add(b); }
            Get<FrameworkElement>("ColorBox").Visibility = Get<FrameworkElement>("ColorDot").Visibility = hw.HasColors ? Visibility.Visible : Visibility.Collapsed; Get<TextBlock>("LightNote").Text = hw.HasColors ? "The same for every profile." : "This keyboard has lamps of one colour, so there's no colour to pick. The same for every profile.";
            var swatches = Get<UniformGrid>("Swatches"); if (hw.HasColors) foreach (int c in Glow.Colors) { int color = c; var b = new Button { Background = Fill(c), Width = 40, Height = 30, Padding = new Thickness(0), Margin = new Thickness(0, 0, 0, 7), Tag = c }; System.Windows.Automation.AutomationProperties.SetName(b, "Colour #" + c.ToString("X6")); b.Click += delegate { Lights.SetEffect(Lights.Effect == 2 ? 0 : Lights.Effect, color); ShowLights(); }; swatches.Children.Add(b); }
            var hue = Get<Slider>("Hue"); hue.ValueChanged += delegate { if (!loading) { Lights.SetEffect(Lights.Effect == 2 ? 0 : Lights.Effect, OfHue(hue.Value)); ShowLights(); } }; screenRead = DateTime.MinValue; ShowLights();
        }
        static Brush Fill(int rgb) { var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b; }
        public static int OfHue(double h) { Func<double, int> part = delegate(double n) { double k = (n + h / 60) % 6; return (int)Math.Round(255 * (1 - Math.Max(0, Math.Min(1, Math.Min(k, 4 - k))))); }; return part(5) << 16 | part(3) << 8 | part(1); }
        static double HueOf(int c) { var m = System.Drawing.Color.FromArgb(c >> 16 & 255, c >> 8 & 255, c & 255); return m.GetHue(); }
        void ShowLights()
        {
            loading = true; var key = Get<Slider>("KeyLight"); if (Lights.Level >= 0) key.Value = Lights.Level; Get<TextBlock>("KeyLightText").Text = Lights.Level < 0 ? "Not set" : Glow.Level[Lights.Level]; Get<System.Windows.Shapes.Ellipse>("ColorDot").Fill = Fill(Lights.Color);
            var screen = Get<Slider>("ScreenLight"); Get<FrameworkElement>("ScreenBox").Visibility = host.Hw.ScreenHere ? Visibility.Visible : Visibility.Collapsed; if (Lights.Screen >= 0 && !screen.IsMouseCaptureWithin) { screen.Value = Lights.Screen; } Get<TextBlock>("ScreenText").Text = Lights.Screen < 0 ? "" : Lights.Screen + "%";
            Get<FrameworkElement>("LightsBox").Visibility = host.Hw.HasLight || host.Hw.ScreenHere ? Visibility.Visible : Visibility.Collapsed; int i = 0; foreach (RadioButton r in Get<UniformGrid>("EffectSeg").Children) r.IsChecked = i++ == Lights.Effect;
            var hue = Get<Slider>("Hue"); if (!hue.IsMouseCaptureWithin) hue.Value = HueOf(Lights.Color); Get<UniformGrid>("Swatches").Opacity = Lights.Effect == 2 ? 0.45 : 1; loading = false;
        }

        // ---------- hotkeys ----------
        void KeyControls()
        {
            var special = Get<CheckBox>("SpecialKeys"); special.IsChecked = Keys.SpecialOn; special.Click += delegate { Keys.SpecialOn = special.IsChecked == true; ShowKeys(); };
            special.Visibility = Get<FrameworkElement>("SpecialText").Visibility = Keys.AsusKeys ? Visibility.Visible : Visibility.Collapsed; Get<TextBlock>("KeyText").Text = "";
            w.PreviewKeyDown += delegate(object s, KeyEventArgs e) { if (recording == null) return; e.Handled = true; var k = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key; Typed(k, (int)Keyboard.Modifiers); }; w.Deactivated += delegate { StopRecording(); }; w.Closing += delegate { StopRecording(); };
        }
        public void Typed(Key k, int mods)
        {
            if (recording == null || k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt || k == Key.LeftShift || k == Key.RightShift || k == Key.LWin || k == Key.RWin || k == Key.DeadCharProcessed) return;
            if (mods == 0 && k == Key.Escape) { StopRecording(); return; } if (mods == 0 && (k == Key.Back || k == Key.Delete)) { Chose(null); return; }
            int vk = KeyInterop.VirtualKeyFromKey(k); if (vk <= 0) return; if (!TuneDeck.Keys.Allowed(mods, vk)) { Get<TextBlock>("KeyText").Text = "Hold Ctrl, Alt or the Windows key as well. Otherwise that key would stop working everywhere else."; return; }
            Chose(mods + ":" + vk);
        }
        void Chose(string key) { string id = recording; recording = null; Keys.Recorded = null; string problem = Keys.Assign(id, key); ShowKeys(); Get<TextBlock>("KeyText").Text = problem ?? ""; }
        void Record(string id, Button box) { StopRecording(); recording = id; recordingBox = box; Keys.Release(); Keys.Recorded = Chose; box.Content = "Press keys\u2026"; box.Background = Paint.Of("#3A4A66"); Get<TextBlock>("KeyText").Text = ""; }
        void StopRecording() { if (recording == null) return; recording = null; Keys.Recorded = null; Keys.Apply(); if (w != null) ShowKeys(); }
        void ShowKeys()
        {
            bool asus = Keys.AsusKeys, busy = asus && Keys.AsusServiceRuns(); var special = Get<CheckBox>("SpecialKeys"); special.IsEnabled = !busy;
            Get<TextBlock>("SpecialText").Text = busy ? "ASUS Optimization is running and looks after these keys itself." : "The microphone key, the Armoury Crate key (opens TuneDeck), Fn + F5 (next profile) and the keyboard light keys. ASUS's own program isn't running, so TuneDeck does it.";
            var natural = new Dictionary<string, string>(); if (asus && !busy && Keys.SpecialOn) foreach (var n in TuneDeck.Keys.Natural) if (!natural.ContainsKey(n.Value)) natural[n.Value] = TuneDeck.Keys.Special[n.Key];
            var box = Get<StackPanel>("KeyRows"); box.Children.Clear();
            foreach (var a in Keys.Actions())
            {
                string id = a.Id, key = Keys.KeyOf(id), also; var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), Tag = id };
                var clear = new Button { Content = "\u2715", Style = (Style)w.FindResource("Quiet"), Padding = new Thickness(8, 5, 8, 5), Visibility = key == null ? Visibility.Hidden : Visibility.Visible, ToolTip = "Clear" }; System.Windows.Automation.AutomationProperties.SetName(clear, "Clear: " + a.Name); clear.Click += delegate { StopRecording(); Keys.Assign(id, null); ShowKeys(); }; DockPanel.SetDock(clear, Dock.Right); row.Children.Add(clear);
                var pick = new Button { Content = key == null ? "Not set" : TuneDeck.Keys.Name(key), MinWidth = 170, Foreground = key == null ? Paint.Soft : Paint.Ink }; System.Windows.Automation.AutomationProperties.SetName(pick, a.Name + ": " + pick.Content); pick.Click += delegate { Record(id, pick); }; DockPanel.SetDock(pick, Dock.Right); row.Children.Add(pick);
                if (natural.TryGetValue(id, out also)) { var t = new TextBlock { Text = also, Foreground = Paint.Soft, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 12, 0) }; DockPanel.SetDock(t, Dock.Right); row.Children.Add(t); }
                row.Children.Add(new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }); box.Children.Add(row);
            }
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
            Reveal(p); if (p == null) host.Off(); else host.Turn(p); Asked();
        }
        void Asked() { int n = ++asked; host.Do(delegate { served = n; }); }       // until the hardware thread has got this far, what is on is older than what the user picked
        void Reveal(Profile p)                       // null = off: the last profile stays visible, greyed out
        {
            off = p == null; var list = Get<ListBox>("List"); loading = true; list.SelectedIndex = off ? 0 : 1 + store.Profiles.IndexOf(p); loading = false;
            Get<FrameworkElement>("Body").IsEnabled = Get<FrameworkElement>("Auto").IsEnabled = !off;
            foreach (var n in new[] { "Tabs", "FanSwitches", "FanPresets", "HeatView", "Tuning", "Auto" }) Get<FrameworkElement>(n).Opacity = off ? 0.35 : 1;       // the graph itself stays bright, because its dots are live
            Get<TextBox>("Title").IsReadOnly = off; Get<Button>("Copy").Visibility = Get<Button>("Delete").Visibility = off ? Visibility.Hidden : Visibility.Visible;
            Show(p ?? cur);
        }

        void Rename(string to)
        {
            if (off) return; to = new string(to.Where(c => c != '[' && c != ']' && c != '=' && c != '"' && !char.IsControl(c)).ToArray()).Trim();
            if (to.Length == 0 || to == cur.Name || to == "rules" || to == "options") { Get<TextBox>("Title").Text = cur.Name; return; }
            string old = cur.Name; to = Free(to); lock (store) { cur.Name = to; foreach (var r in store.Rules.Where(r => r.Value == old).Select(r => r.Key).ToArray()) store.Rules[r] = to; }
            string next = to; host.Do(delegate { host.Engine.Rename(old, next); }); Asked(); Keys.Renamed(old, next);      // after anything that is still waiting with the old name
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
            var active = host.Engine.Active; string onNow = active == null ? null : active.Name;
            foreach (ListBoxItem it in Get<ListBox>("List").Items)
            {
                var p = (Profile)it.Tag; var box = (StackPanel)it.Content; box.Children.Clear(); bool on = p != null && onNow == p.Name;
                var top = new DockPanel(); if (on) { var t = new TextBlock { Text = "\u25CF On", Foreground = Paint.Good, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(t, Dock.Right); top.Children.Add(t); }
                top.Children.Add(new TextBlock { Text = p == null ? "Off" : p.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }); box.Children.Add(top);
                box.Children.Add(new TextBlock { Text = p == null ? "The laptop decides" : Summary(p), Foreground = Paint.Soft, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
                System.Windows.Automation.AutomationProperties.SetName(it, (p == null ? "Off" : p.Name) + (on ? ", on" : ""));
            }
        }
        static string Summary(Profile p)
        {
            var s = new List<string>(); s.Add(p.Mode == 2 ? "Silent" : p.Mode == 1 ? "Turbo" : "Balanced");
            if (p.Boost == 0) s.Add("no boost"); if (p.GpuCore != 0) s.Add("GPU " + Signed(p.GpuCore)); else if (p.GpuLimit > 0) s.Add("GPU " + p.GpuLimit); if (p.CpuHeat > 0) s.Add("CPU under " + p.CpuHeat + "\u00B0"); if (p.OwnFans) s.Add("own fans");
            return string.Join(", ", s);
        }
        static string Signed(int v) { return v > 0 ? "+" + v : v < 0 ? "\u2212" + -v : "0"; }

        void Show(Profile p)
        {
            cur = p; loading = true;
            Get<TextBox>("Title").Text = off ? "Off" : p.Name; shownGpu = p.GpuKey; Get<CheckBox>("OwnFans").IsChecked = p.OwnFans; Get<CheckBox>("BothFans").IsChecked = p.BothFans;
            Pick("ModeSeg", p.Mode); Pick("BoostSeg", p.Boost); Pick("EppSeg", p.Epp);
            Get<Slider>("MaxMhz").Value = p.MaxMhz == 0 ? 5100 : p.MaxMhz; Get<Slider>("Core").Value = p.GpuCore; Get<Slider>("Mem").Value = p.GpuMemory; var l = Get<Slider>("Limit"); l.Value = p.GpuLimit == 0 ? l.Maximum : p.GpuLimit; Get<Slider>("CpuHeat").Value = p.CpuHeat == 0 ? 96 : p.CpuHeat; Get<Slider>("GpuHeat").Value = p.GpuHeat == 0 ? 88 : p.GpuHeat;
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
            Get<TextBlock>("CpuHeatText").Text = cur.CpuHeat == 0 ? "No limit" : cur.CpuHeat + "\u00B0C"; Get<TextBlock>("GpuHeatText").Text = cur.GpuHeat == 0 ? "No limit" : cur.GpuHeat + "\u00B0C"; history.Limit = new[] { cur.CpuHeat, cur.GpuHeat }; history.InvalidateVisual();
            Get<CheckBox>("BothFans").IsEnabled = cur.OwnFans; chart.Off = off || !cur.OwnFans; chart.Both = cur.BothFans && host.Hw.Fans != FanKind.Curve; chart.InvalidateVisual();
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
                string exe, title; try { if (p.MainWindowHandle == IntPtr.Zero || p.MainWindowTitle.Length == 0) continue; exe = p.ProcessName.ToLowerInvariant() + ".exe"; title = p.MainWindowTitle; } catch (InvalidOperationException) { continue; } catch (System.ComponentModel.Win32Exception) { continue; } if (exe == "tunedeck.exe" || exe == "explorer.exe" || exe == "applicationframehost.exe" || exe == "textinputhost.exe" || !seen.Add(exe)) continue;
                var it = new MenuItem { Header = new TextBlock { Text = exe.Replace(".exe", "") + "  (" + (title.Length > 40 ? title.Substring(0, 40) + "\u2026" : title) + ")" } }; it.Click += delegate { lock (store) store.Rules["game:" + exe] = cur.Name; Edited(); }; menu.Items.Add(it);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "Start the game first, then add it here", IsEnabled = false });
            menu.IsOpen = true;
        }

        // ---------- live values and the message bar, twice a second ----------
        static string Num(int v, string unit) { return v < 0 ? "\u2013" : v + unit; }
        string onName;

        public void Refresh()
        {
            if (w == null || cur == null || w.WindowState == WindowState.Minimized) return; var l = host.Now; var e = host.Engine; var on = e.Active;
            Get<TextBlock>("CpuBig").Text = Num(l.CpuTemp, "\u00B0C"); Get<TextBlock>("CpuSub").Text = Num(l.CpuUse, "%") + (l.CpuMhz > 0 ? "  \u00B7  " + (l.CpuMhz / 1000.0).ToString("0.0") + " GHz" : "");
            var g = l.Gpu; Get<TextBlock>("GpuBig").Text = Num(l.GpuTemp >= 0 ? l.GpuTemp : g.Temp, "\u00B0C");
            Get<TextBlock>("GpuSub").Text = g.Asleep ? "Asleep, saving power" : Num(g.Use, "%") + (g.Clock > 0 ? "  \u00B7  " + g.Clock + " MHz" : "") + (g.Watts >= 0 ? "  \u00B7  " + Math.Round(g.Watts) + " W" : ""); Get<TextBlock>("GpuWhy").Text = Held(g.Limits, g.Use);
            Get<TextBlock>("FanBig").Text = l.Rpm[0] < 0 && l.Rpm[1] < 0 ? "\u2013" : Num(l.Rpm[0], "") + " / " + Num(l.Rpm[1], "");
            Get<TextBlock>("FanSub").Text = "rpm  \u00B7  " + (on == null || !on.OwnFans ? "the laptop decides" : l.Level[0] >= 0 ? "set to " + l.Level[0] + "% / " + l.Level[1] + "%" : "following your curve");
            if (chart.Temps[0] != l.CpuTemp || chart.Temps[1] != l.GpuTemp || !chart.Levels.SequenceEqual(l.Real)) { chart.Temps = new[] { l.CpuTemp, l.GpuTemp }; chart.Levels = l.Real; chart.InvalidateVisual(); }

            string name = on == null ? "" : on.Name; if (name != onName) { onName = name; Side(); }
            if (served == asked && name != (off ? "" : cur.Name)) { var there = on == null ? null : store.Find(name); if (on == null || there != null) { Reveal(there); return; } }       // a rule, the tray menu or a safety stop changed it
            if (shownGpu != cur.GpuKey && !saver.IsEnabled) Show(cur);                                                            // the GPU clocks were undone
            Get<Button>("Delete").IsEnabled = store.Profiles.Count > 1;
            ShowLights(); if ((DateTime.UtcNow - screenRead).TotalSeconds > 3) { screenRead = DateTime.UtcNow; System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { Lights.ReadScreen(); } catch (Exception x) { host.Log(x.ToString()); } }); }       // the screen can also be dimmed elsewhere

            if (seen != l) { seen = l; if (l.CpuTemp >= 0 || l.GpuTemp >= 0) history.Add(l.CpuTemp, l.GpuTemp, DateTime.UtcNow); }
            var held = new List<string>(); if (e.CpuCap > 0) held.Add("Holding the CPU at " + (e.CpuCap / 1000.0).ToString("0.0") + " GHz."); if (e.GpuCap > 0) held.Add("Holding the GPU at " + e.GpuCap + " MHz.");
            Get<TextBlock>("HeatText").Text = (held.Count > 0 ? string.Join(" ", held) : off || cur.CpuHeat + cur.GpuHeat == 0 ? "" : "Cool enough, so nothing is slowed down.") + (!off && cur.GpuHeat > 0 && !host.Hw.Admin ? " The GPU limit needs administrator rights." : "");
            if (othersSeen != host.Others && !clearing) ShowOthers();
            var rival = host.Others.Where(f => f.Running).Select(f => f.Who.Name).ToList();
            if (e.Waiting) Bar("wait", "\uE7BA", Paint.Warn, "Keep these GPU settings? If you do nothing, they're undone in " + e.WaitLeft + " s.", "Keep", delegate { host.Do(e.Confirm); }, "Undo", delegate { host.Do(delegate { e.Undo("GPU settings undone.", false); }); });
            else if (e.GpuHeldBack) Bar("held", "\uE7BA", Paint.Warn, e.HeldBackText, "Use them", delegate { e.Warning = false; host.Turn(cur); }, null, null);
            else if (e.Warning) Bar("warn" + e.Message, "\uE7BA", Paint.Warn, e.Message, "OK", delegate { e.Warning = false; e.Message = ""; }, null, null);
            else if (clearing) Bar("clearing", "\uE946", Paint.Soft, "Closing them. Windows may ask for your permission.", null, null, null, null);
            else if (rival.Count > 0) Bar("rival" + rival.Count, "\uE7BA", Paint.Warn, (rival.Count == 1 ? rival[0] + " is" : string.Join(", ", rival.Take(rival.Count - 1)) + " and " + rival.Last() + " are") + " running too, and " + (rival.Count == 1 ? "changes" : "change") + " the same settings.", rival.Count == 1 ? "Close it" : "Close them", Clear, "Details", delegate { Settings(true); });
            else if (off) Bar("off", "\uE946", Paint.Soft, "Off: the laptop decides everything. Pick a profile on the left to turn it on.", null, null, null, null);
            else if ((cur.TouchesGpu || cur.GpuHeat > 0) && !host.Hw.Admin) Bar("admin", "\uE7EF", Paint.Soft, cur.Name + " is on, except its GPU settings: those need administrator rights.", "Restart as administrator", delegate { if (saver.IsEnabled) Flush(); RestartAsAdmin(cur.Name); }, null, null);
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
