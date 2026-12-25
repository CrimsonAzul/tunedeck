// TuneDeck - hotkeys: normal key combinations, the laptop's own special keys, muting the microphone, and the small message on the screen.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace TuneDeck
{
    // A key as it is kept in the settings: "3:77" = Ctrl+Alt+M (1 Alt, 2 Ctrl, 4 Shift, 8 Windows), "asus:124" = one of the laptop's own keys
    static class Keys
    {
        public static readonly Dictionary<int, string> Special = new Dictionary<int, string> { { 124, "Microphone key" }, { 56, "Armoury Crate key" }, { 147, "Armoury Crate key" }, { 174, "Fn + F5" }, { 153, "Fn + F5" }, { 197, "Fn + F2" }, { 196, "Fn + F3" }, { 178, "Fn + Left" }, { 179, "Fn + F4" }, { 16, "Fn + F7" }, { 32, "Fn + F8" }, { 138, "Fn + V" }, { 158, "Fn + C" }, { 181, "Fn + Enter" } };
        // What they do on their own, the way they're printed on the keyboard
        public static readonly Dictionary<int, string> Natural = new Dictionary<int, string> { { 124, "mic" }, { 56, "open" }, { 147, "open" }, { 174, "next" }, { 153, "next" }, { 197, "light-" }, { 196, "light+" }, { 179, "effect" }, { 178, "effect" }, { 16, "screen-" }, { 32, "screen+" } };
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern uint MapVirtualKeyW(uint code, uint kind);

        public static bool Split(string s, out int mods, out int vk)
        {
            mods = vk = 0; var p = (s ?? "").Split(':'); return p.Length == 2 && p[0] != "asus" && int.TryParse(p[0], out mods) && int.TryParse(p[1], out vk) && mods >= 0 && mods < 16 && vk > 0 && vk < 255;
        }
        public static int AsusId(string s) { int id; return s != null && s.StartsWith("asus:") && int.TryParse(s.Substring(5), out id) ? id : -1; }
        public static bool Valid(string s) { int m, vk; return AsusId(s) >= 0 || Split(s, out m, out vk) && Allowed(m, vk); }
        // Without Ctrl, Alt or Windows a key would stop working for typing, so only keys nobody types with
        public static bool Allowed(int mods, int vk) { return (mods & 11) != 0 || vk >= 0x7C && vk <= 0x87 || vk == 0x13 || vk == 0x91; }
        public static string Name(string s)
        {
            int id = AsusId(s), m, vk; string n; if (id >= 0) return Special.TryGetValue(id, out n) ? n : "Special key " + id; if (!Split(s, out m, out vk)) return "";
            return ((m & 2) != 0 ? "Ctrl + " : "") + ((m & 1) != 0 ? "Alt + " : "") + ((m & 4) != 0 ? "Shift + " : "") + ((m & 8) != 0 ? "Win + " : "") + KeyName(vk);
        }
        static string KeyName(int vk)
        {
            if (vk >= 0x30 && vk <= 0x39 || vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString(); if (vk >= 0x60 && vk <= 0x69) return "Num " + (vk - 0x60);
            switch (vk) { case 0x21: return "Page Up"; case 0x22: return "Page Down"; case 0x20: return "Space"; case 0x0D: return "Enter"; case 0x2C: return "Print Screen"; case 0x91: return "Scroll Lock"; case 0x13: return "Pause"; case 0x08: return "Backspace"; case 0x6A: return "Num *"; case 0x6B: return "Num +"; case 0x6D: return "Num -"; case 0x6E: return "Num ."; case 0x6F: return "Num /"; }
            if (vk >= 0xBA && vk <= 0xE2) { uint c = MapVirtualKeyW((uint)vk, 2) & 0x7FFF; if (c > 32) return ((char)c).ToString(); }       // depends on the keyboard's language
            return KeyInterop.KeyFromVirtualKey(vk).ToString();
        }
    }

    sealed class KeyAction { public string Id, Name, Icon; public bool Repeat; public Action Run; }

    sealed class HotKeys : IDisposable
    {
        [DllImport("user32", SetLastError = true)] static extern bool RegisterHotKey(IntPtr w, int id, uint mods, uint vk);
        [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr w, int id);
        [DllImport("user32")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        readonly Host host; readonly Store store; readonly Lights lights; readonly Dispatcher ui; readonly HwndSource window; readonly Dictionary<int, string> on = new Dictionary<int, string>(); ManagementEventWatcher asus; int nextId = 1;
        public readonly HashSet<string> Taken = new HashSet<string>();     // actions whose keys another program already uses
        public readonly Notice Notice; public Action ToggleWindow = delegate { }; public Action<string> Recorded; // Recorded: set while the Settings page waits for a key
        public Func<bool> AsusServiceRuns = delegate { try { using (var s = new ServiceController("ASUSOptimization")) return s.Status == ServiceControllerStatus.Running; } catch (InvalidOperationException) { return false; } };
        public Func<string> ToggleMic = Mic.Toggle; public bool Pretend;    // Pretend: the demo and the tests don't touch the real keyboard

        public HotKeys(Host host, Lights lights, bool pretend)
        {
            this.host = host; store = host.Store; this.lights = lights; Pretend = pretend; ui = Dispatcher.CurrentDispatcher; Notice = new Notice();
            if (pretend) { SwitchOn(); return; }
            window = new HwndSource(new HwndSourceParameters("TuneDeckKeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }); window.AddHook(Hook);
            try { asus = new ManagementEventWatcher(@"root\wmi", "SELECT * FROM AsusAtkWmiEvent"); asus.EventArrived += delegate(object s, EventArrivedEventArgs e) { try { int id = Convert.ToInt32(e.NewEvent["EventID"]); ui.BeginInvoke(new Action(delegate { Pressed(id); })); } catch (Exception x) { host.Log(x.ToString()); } }; asus.Start(); }
            catch (Exception) { asus = null; }                             // not an ASUS laptop, or an old one
            SwitchOn();
        }
        // Without this the laptop keeps quiet about its special keys. Needed after every start of Windows, and again after sleep to be sure.
        public void SwitchOn() { if (AsusKeys && !(Pretend && host.Hw is RealHardware)) host.Do(delegate { if (!host.Hw.KeysOn()) host.Log("The laptop didn't accept the command to report its special keys"); }); }
        public bool AsusKeys { get { return asus != null || Pretend && host.Hw.AsusModes; } }

        // ---------- what a key can do ----------
        public List<KeyAction> Actions()
        {
            var a = new List<KeyAction>(); var hw = host.Hw;
            Add(a, "mic", "Mute or unmute the microphone", "\uE720", false, Microphone);
            Add(a, "sound", "Mute or unmute the sound", "\uE767", false, delegate { Tap(0xAD); });
            Add(a, "play", "Play or pause", "\uE768", false, delegate { Tap(0xB3); });
            Add(a, "track", "Next song", "\uE893", false, delegate { Tap(0xB0); });
            Add(a, "open", "Open or close TuneDeck", "\uE713", false, delegate { ToggleWindow(); });
            Add(a, "next", "Next profile", "\uE8AB", false, Next);
            string[] names; lock (store) names = store.Profiles.Select(p => p.Name).ToArray();
            foreach (var n in names) { string name = n; Add(a, "profile:" + name, "Turn on \u201C" + name + "\u201D", "\uE945", false, delegate { TurnOn(name); }); }
            Add(a, "off", "Turn TuneDeck off (the laptop decides)", "\uE7E8", false, delegate { host.Off(); Notice.Show("\uE7E8", "Off: the laptop decides"); });
            if (hw.HasLight) { Add(a, "light+", "Keyboard light brighter", "\uE765", true, delegate { Light(1); }); Add(a, "light-", "Keyboard light dimmer", "\uE765", true, delegate { Light(-1); }); }
            if (hw.HasEffects) Add(a, "effect", hw.HasColors ? "Next keyboard colour" : "Next keyboard effect", "\uE790", false, delegate { lights.NextEffect(); Notice.Show("\uE765", hw.HasColors ? "Keyboard colour" : "Keyboard light: " + Glow.Effect[lights.Effect].ToLowerInvariant(), -1, hw.HasColors ? lights.Color : -1); });
            if (hw.ScreenHere) { Add(a, "screen+", "Screen brighter", "\uE706", true, delegate { ScreenBy(1); }); Add(a, "screen-", "Screen dimmer", "\uE706", true, delegate { ScreenBy(-1); }); }
            return a;
        }
        static void Add(List<KeyAction> a, string id, string name, string icon, bool repeat, Action run) { a.Add(new KeyAction { Id = id, Name = name, Icon = icon, Repeat = repeat, Run = run }); }
        void Tap(byte vk) { if (Pretend) return; keybd_event(vk, 0, 1, UIntPtr.Zero); keybd_event(vk, 0, 3, UIntPtr.Zero); }
        void Light(int by) { lights.Step(by); Notice.Show("\uE765", "Keyboard light: " + Glow.Level[lights.Level].ToLowerInvariant(), lights.Level / (double)Glow.Steps); }
        void ScreenBy(int by) { System.Threading.ThreadPool.QueueUserWorkItem(delegate { lights.StepScreen(by); int now = lights.Screen; ui.BeginInvoke(new Action(delegate { if (now >= 0) Notice.Show("\uE706", "Screen: " + now + "%", now / 100.0); })); }); }
        void Microphone()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string r; try { r = ToggleMic(); } catch (Exception e) { host.Log(e.ToString()); r = "none"; }
                if (r == "off" || r == "on") host.Do(delegate { host.Hw.MicLamp(r == "off"); });
                ui.BeginInvoke(new Action(delegate { if (r == "off") Notice.Show("\uF781", "Microphone is off", -1, 0xFF5A4D); else if (r == "on") Notice.Show("\uE720", "Microphone is on", -1, 0x0AAC23); else Notice.Show("\uE720", "No microphone found"); }));
            });
        }
        void TurnOn(string name) { Profile p; lock (store) p = store.Find(name); if (p == null) return; host.Turn(p); Notice.Show("\uE945", name); }
        void Next()
        {
            string[] names; lock (store) names = store.Profiles.Select(p => p.Name).ToArray(); if (names.Length == 0) return;
            string last; lock (store) store.Rules.TryGetValue("last", out last); TurnOn(names[(Array.IndexOf(names, last) + 1) % names.Length]);      // "last" is what the user picked, also when it is still being applied
        }

        // ---------- which key does what ----------
        public string KeyOf(string action) { string k; lock (store) return store.Options.TryGetValue("key." + action, out k) && Keys.Valid(k) ? k : null; }
        public bool SpecialOn { get { lock (store) return !store.Options.ContainsKey("nospecial"); } set { lock (store) { if (value) store.Options.Remove("nospecial"); else store.Options["nospecial"] = "1"; } Save(); } }
        // Gives an action a key, or takes it away (null). A key can only do one thing, so another action loses it. Returns what went wrong, or null.
        public string Assign(string action, string key)
        {
            lock (store) { if (key != null) foreach (var o in store.Options.Where(o => o.Key.StartsWith("key.") && o.Value == key && o.Key != "key." + action).Select(o => o.Key).ToArray()) store.Options.Remove(o); if (key == null) store.Options.Remove("key." + action); else store.Options["key." + action] = key; }
            Apply(); if (!Taken.Contains(action)) { Save(); return null; }
            lock (store) store.Options.Remove("key." + action); Apply(); Save(); return "Another program already uses " + Keys.Name(key) + ". Try a different one.";
        }
        void Save() { try { lock (store) store.Save(); } catch (Exception e) { host.Log(e.ToString()); } }
        public void Renamed(string old, string now) { lock (store) { string k; if (store.Options.TryGetValue("key.profile:" + old, out k)) { store.Options.Remove("key.profile:" + old); if (now != null) store.Options["key.profile:" + now] = k; } } Apply(); }

        public void Apply()                                                // tells Windows which combinations are ours
        {
            Release(); Taken.Clear();
            foreach (var a in Actions())
            {
                int m, vk; if (!Keys.Split(KeyOf(a.Id), out m, out vk) || !Keys.Allowed(m, vk)) continue; int id = nextId++;
                if (Pretend || RegisterHotKey(window.Handle, id, (uint)m | (a.Repeat ? 0u : 0x4000u), (uint)vk)) on[id] = a.Id; else Taken.Add(a.Id);
            }
        }
        public void Release() { if (!Pretend) foreach (var id in on.Keys) UnregisterHotKey(window.Handle, id); on.Clear(); }       // also while a new key is being chosen, so pressing an old one doesn't do anything
        IntPtr Hook(IntPtr w, int msg, IntPtr id, IntPtr l, ref bool handled) { string a; if (msg == 0x0312 && on.TryGetValue(id.ToInt32(), out a)) { handled = true; Do(a); } return IntPtr.Zero; }
        public bool Do(string action) { var a = Actions().FirstOrDefault(x => x.Id == action); if (a == null) return false; try { a.Run(); } catch (Exception e) { host.Log(e.ToString()); } return true; }

        public void Pressed(int id)                                        // one of the laptop's own keys
        {
            if (Recorded != null) { if (Keys.Special.ContainsKey(id)) Recorded("asus:" + id); return; }
            string mine = Actions().Select(a => a.Id).FirstOrDefault(a => KeyOf(a) == "asus:" + id), natural; if (mine != null) { Do(mine); return; }
            if (SpecialOn && Keys.Natural.TryGetValue(id, out natural) && !AsusServiceRuns()) Do(natural);        // ASUS's own service, when it runs, already does this
        }
        public void Dispose() { Release(); if (asus != null) { try { asus.Stop(); } catch (Exception) { } asus.Dispose(); asus = null; } if (window != null) window.Dispose(); Notice.Close(); }
    }

    // ---------- the microphone ----------
    static class Mic
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Devices { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IDevices { [PreserveSig] int All(int flow, int state, out IList list); [PreserveSig] int Default(int flow, int role, out IDevice d); }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IList { [PreserveSig] int Count(out uint n); [PreserveSig] int Item(uint i, out IDevice d); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IDevice { [PreserveSig] int Activate(ref Guid what, int where, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o); [PreserveSig] int Properties(int access, out IProperties p); [PreserveSig] int Id([MarshalAs(UnmanagedType.LPWStr)] out string id); }
        [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Id; public int Pid; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] struct Variant { [FieldOffset(0)] public ushort Kind; [FieldOffset(8)] public int Number; }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IProperties { [PreserveSig] int Count(out uint n); [PreserveSig] int At(uint i, out PropertyKey k); [PreserveSig] int Value(ref PropertyKey k, out Variant v); }
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IVolume { [PreserveSig] int A(IntPtr p); [PreserveSig] int B(IntPtr p); [PreserveSig] int C(out uint n); [PreserveSig] int D(float v, IntPtr c); [PreserveSig] int E(float v, IntPtr c); [PreserveSig] int F(out float v); [PreserveSig] int G(out float v); [PreserveSig] int H(uint c, float v, IntPtr x); [PreserveSig] int I(uint c, float v, IntPtr x); [PreserveSig] int J(uint c, out float v); [PreserveSig] int K(uint c, out float v); [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool on, IntPtr c); [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool on); }

        public sealed class One { public string Id; public bool Default, Real, Muted; internal object Volume; }
        // The microphones programs listen to: Windows' default ones, and every real microphone or headset. Virtual cables stay as they are, unless one is the default.
        public static List<One> List()
        {
            var found = new List<One>(); var all = (IDevices)new Devices(); var first = new HashSet<string>(); IDevice d; string id;
            foreach (int role in new[] { 2, 0 }) if (all.Default(1, role, out d) == 0 && d.Id(out id) == 0) first.Add(id);       // 2 = for calls, 0 = for everything else
            IList list; uint n; if (all.All(1, 1, out list) != 0 || list.Count(out n) != 0) return found;
            for (uint i = 0; i < n; i++)
            {
                if (list.Item(i, out d) != 0 || d.Id(out id) != 0) continue; var one = new One { Id = id, Default = first.Contains(id) };
                IProperties p; Variant v; var form = new PropertyKey { Id = new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), Pid = 0 }; if (d.Properties(0, out p) == 0 && p.Value(ref form, out v) == 0 && v.Kind == 19) one.Real = v.Number == 4 || v.Number == 5;
                if (!one.Default && !one.Real) continue; var what = typeof(IVolume).GUID; bool m; if (d.Activate(ref what, 23, IntPtr.Zero, out one.Volume) != 0) continue;
                ((IVolume)one.Volume).GetMute(out m); one.Muted = m; found.Add(one);
            }
            return found;
        }
        public static bool Set(One one, bool muted) { bool now; return ((IVolume)one.Volume).SetMute(muted, IntPtr.Zero) >= 0 && ((IVolume)one.Volume).GetMute(out now) == 0 && now == muted; }
        public static string Toggle() { var all = List(); if (all.Count == 0) return "none"; bool off = !(all.FirstOrDefault(o => o.Default) ?? all[0]).Muted; bool ok = false; foreach (var o in all) ok |= Set(o, off); return ok ? off ? "off" : "on" : "none"; }
    }

    // ---------- the small message at the bottom of the screen ----------
    sealed class Notice
    {
        [DllImport("user32")] static extern int GetWindowLongW(IntPtr w, int i);
        [DllImport("user32")] static extern int SetWindowLongW(IntPtr w, int i, int v);
        Window w; TextBlock icon, text; Border bar, fill; DispatcherTimer timer; public string Last = ""; public bool Quiet = false;       // Quiet: for the tests
        void Build()
        {
            icon = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 20, Foreground = Paint.Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            text = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Paint.Ink, VerticalAlignment = VerticalAlignment.Center };
            fill = new Border { Background = Paint.Ink, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left }; bar = new Border { Background = Paint.Of("#444444"), CornerRadius = new CornerRadius(2), Height = 4, Margin = new Thickness(0, 9, 0, 0), Child = fill };
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; words.Children.Add(text); words.Children.Add(bar); var row = new DockPanel(); DockPanel.SetDock(icon, Dock.Left); row.Children.Add(icon); row.Children.Add(words);
            w = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), Title = "TuneDeck message", Content = new Border { Background = Paint.Of("#F2202020"), BorderBrush = Paint.Of("#3A3A3A"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 13, 22, 14), MinWidth = 190, Child = row } };
            w.SourceInitialized += delegate { var h = new WindowInteropHelper(w).Handle; SetWindowLongW(h, -20, GetWindowLongW(h, -20) | 0x08000000 | 0x20 | 0x80); };       // never takes the focus or a click
            w.SizeChanged += delegate { Place(); }; timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            timer.Tick += delegate { timer.Stop(); var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180)); a.Completed += delegate { if (w != null && !timer.IsEnabled) w.Hide(); }; w.BeginAnimation(UIElement.OpacityProperty, a); };
        }
        void Place() { var r = SystemParameters.WorkArea; w.Left = r.Left + (r.Width - w.ActualWidth) / 2; w.Top = r.Bottom - w.ActualHeight - 60; }
        public void Show(string sign, string words, double level = -1, int color = -1)
        {
            Last = words; if (Quiet) return; if (w == null) Build(); timer.Stop();
            icon.Text = sign; icon.Foreground = color < 0 ? Paint.Ink : new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color)); text.Text = words;
            bar.Visibility = level < 0 ? Visibility.Collapsed : Visibility.Visible; bar.Width = 190; fill.Width = Math.Max(0, Math.Min(1, level)) * 190;
            w.BeginAnimation(UIElement.OpacityProperty, null); w.Opacity = 1; if (!w.IsVisible) w.Show(); w.UpdateLayout(); Place(); timer.Start();
        }
        public Window View { get { return w; } }
        public void Close() { if (w != null) { timer.Stop(); w.Close(); w = null; } }
    }
}
