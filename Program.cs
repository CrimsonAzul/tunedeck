// TuneDeck - start-up, the background loop, the tray icon and the helper process that undoes everything if TuneDeck dies.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("TuneDeck")]
[assembly: AssemblyDescription("Fan curves, CPU and GPU tuning for ASUS laptops")]
[assembly: AssemblyVersion("0.4.2.0")]

namespace TuneDeck
{
    // Level = the fan speed TuneDeck asked for, Real = the one the fans have, both in percent
    sealed class Live { public int CpuTemp = -1, GpuTemp = -1, CpuUse = -1, CpuMhz = -1; public int[] Rpm = { -1, -1 }, Level = { -1, -1 }, Real = { -1, -1 }; public GpuLive Gpu = new GpuLive(); }

    // One background thread does everything that touches the laptop, so two things never happen at once
    sealed class Host
    {
        public readonly IHardware Hw; public readonly Store Store; public readonly Engine Engine; public readonly bool Demo; public readonly ISystem Sys; public readonly Rivals Rivals;
        public volatile List<Found> Others = new List<Found>();                  // programs and services that change the same settings
        public volatile Live Now = new Live(); public volatile bool WindowOpen; public volatile HashSet<string> Running = new HashSet<string>();
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>(); readonly Thread loop; volatile bool stop;
        readonly string folder; EventWaitHandle beat; Process guard;

        public Host(IHardware hw, Store store, string folder, bool demo, bool useGuard, ISystem sys)
        {
            Sys = sys; Rivals = new Rivals(sys, store); Hw = hw; Store = store; Demo = demo; this.folder = folder; Engine = new Engine(hw, store);
            if (useGuard) Engine.OnControl = delegate(bool on) { return on ? StartGuard() : StopGuard(); };
            loop = new Thread(Loop) { IsBackground = true, Name = "hardware" };
        }
        public void Start() { loop.Start(); }
        public void Do(Action a) { try { jobs.Add(a); } catch (InvalidOperationException) { } }
        // The user picked a profile, or changed the one that is on. It is remembered, so it comes back the next time TuneDeck starts.
        public void Turn(Profile p) { Remember(p.Name); var copy = p.Copy(); Do(delegate { Engine.Apply(copy, true); }); }
        public void Off() { Remember(null); Do(delegate { Engine.Release("The laptop is in charge."); }); }
        void Remember(string name)
        {
            lock (Store) { string now; Store.Rules.TryGetValue("last", out now); if (now == name) return; if (name == null) Store.Rules.Remove("last"); else Store.Rules["last"] = name; try { Store.Save(); } catch (Exception e) { Log(e.ToString()); } }
        }
        public void TurnOnLast() { string name; Profile p; if (Store.Rules.TryGetValue("last", out name) && (p = Store.Find(name)) != null) { var copy = p.Copy(); Do(delegate { Engine.Apply(copy, false); }); } }

        void Loop()
        {
            var clock = Stopwatch.StartNew(); double last = 0, lastSlow = -100; bool wasOpen = true;
            while (!stop)
            {
                Action job; int wait = (int)Math.Max(0, (WindowOpen ? 1000 : 2000) - (clock.Elapsed.TotalSeconds - last) * 1000);
                if (jobs.TryTake(out job, wait)) { Try(job); continue; }
                double now = clock.Elapsed.TotalSeconds, passed = Math.Min(5, now - last); last = now;
                Try(delegate
                {
                    var sim = Hw as SimHardware; if (sim != null) sim.Step(passed);
                    if (WindowOpen || Engine.Active != null) Engine.Tick(passed); else Engine.CpuTemp = Engine.GpuTemp = -1;
                    if (now - lastSlow >= 4)
                    {
                        lastSlow = now;
                        bool close, games; lock (Store) { close = Engine.Active != null && Store.Options.ContainsKey("autoclose"); games = Store.Rules.Keys.Any(k => k.StartsWith("game:")); }
                        if (WindowOpen || close || games) Running = Sys.Programs();
                        if (WindowOpen || close) Others = Rivals.Look(Running, WindowOpen);
                        if (close) foreach (var x in Others.SelectMany(o => o.Programs)) if (!stubborn.Contains(x) && !Sys.Close(x)) stubborn.Add(x);
                        Engine.Auto(Running);
                        if (Engine.Active != null && beat != null && (guard == null || guard.HasExited)) StartGuard();
                    }
                    if (WindowOpen) Look(); else if (wasOpen) Hw.CloseLive();
                    wasOpen = WindowOpen;
                });
                if (beat != null) beat.Set();
            }
        }
        void Try(Action a) { try { a(); } catch (Exception e) { Engine.Message = "Something went wrong: " + e.Message; Engine.Warning = true; Log(e.ToString()); } }
        string lastError; // the same error every second would fill the disk
        public void Log(string s) { if (s == lastError) return; lastError = s; try { var f = new FileInfo(Store.PathOf("errors.log")); if (f.Exists && f.Length > 200000) f.Delete(); File.AppendAllText(Store.PathOf("errors.log"), DateTime.Now.ToString("s") + " " + s + Environment.NewLine); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

        void Look()
        {
            var l = new Live { CpuTemp = Engine.CpuTemp, GpuTemp = Engine.GpuTemp, Gpu = Hw.ReadGpuLive() };
            Hw.CpuLive(out l.CpuUse, out l.CpuMhz);
            for (int i = 0; i < 2; i++) { l.Rpm[i] = Hw.FanRpm(i); l.Level[i] = Engine.FanLevel(i); l.Real[i] = Engine.RealLevel(i, l.Rpm[i]); }
            Now = l;
        }
        readonly HashSet<string> stubborn = new HashSet<string>();                 // couldn't be closed without administrator rights, so don't keep trying

        // ---------- the helper ----------
        // Started through a third copy that ends at once. That way the helper doesn't count as a child of this program, and "End task" can't take both down together.
        bool StartGuard()
        {
            if (guard != null && !guard.HasExited) return true; int me = Process.GetCurrentProcess().Id;
            if (beat == null) beat = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TuneDeckBeat" + me);
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--start-guard " + GuardArguments(me, Demo, folder)) { UseShellExecute = false })) { if (!p.WaitForExit(8000) || p.ExitCode <= 0) { Log("The safety helper didn't start"); return false; } guard = Process.GetProcessById(p.ExitCode); }
                return true;
            }
            catch (Exception e) { Log(e.ToString()); return false; }
        }
        static string GuardArguments(int pid, bool demo, string folder) { return pid + (demo ? " --demo" : "") + " --folder \"" + folder.TrimEnd('\\') + "\""; }
        public static int LaunchGuard(int pid, bool demo, string folder) { using (var p = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--guard " + GuardArguments(pid, demo, folder)) { UseShellExecute = false })) return p.Id; }
        bool StopGuard() { if (guard != null) { try { if (!guard.HasExited) guard.Kill(); } catch (Exception) { } guard.Dispose(); guard = null; } return true; }

        public void Shutdown() { var done = new ManualResetEvent(false); Do(delegate { try { Engine.ShuttingDown(); } finally { done.Set(); } }); done.WaitOne(4000); }

        // Gives everything back, then stops. Waits a few seconds at most.
        public void Quit()
        {
            var done = new ManualResetEvent(false);
            Do(delegate { try { Engine.Release("Off"); Hw.CloseLive(); } finally { stop = true; done.Set(); } });
            done.WaitOne(8000);
        }

        // A second copy of TuneDeck that only waits. If the first one disappears or freezes while in control, it puts the original settings back.
        public static void Guard(int pid, string folder, Func<IHardware> hardware)
        {
            var store = new Store(folder); Process main = null; EventWaitHandle beat = null;
            try { main = Process.GetProcessById(pid); beat = EventWaitHandle.OpenExisting(@"Local\TuneDeckBeat" + pid); } catch (Exception) { }
            if (main != null && beat != null)
            {
                var ended = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(main.Handle, false) }; int missed = 0;
                while (true)
                {
                    int r = WaitHandle.WaitAny(new WaitHandle[] { ended, beat }, 15000);
                    if (r == 0) break;
                    if (r == 1) { missed = 0; continue; }
                    if (++missed >= 2) { try { main.Kill(); main.WaitForExit(3000); } catch (Exception) { } break; }
                }
            }
            Engine.Rescue(hardware(), store);
        }
    }

    // Windows' own notice that the laptop goes to sleep or wakes up. The answer has to come before it sleeps, so this doesn't wait in any queue.
    sealed class SleepWatch
    {
        delegate uint Notice(IntPtr context, uint what, IntPtr data);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct Subscription { public Notice Callback; public IntPtr Context; }
        [System.Runtime.InteropServices.DllImport("powrprof")] static extern uint PowerRegisterSuspendResumeNotification(uint flags, ref Subscription who, out IntPtr handle);
        Subscription mine; readonly IntPtr handle; public readonly bool Works;
        public SleepWatch(Action sleeping, Action awake)
        {
            mine = new Subscription { Callback = delegate(IntPtr c, uint what, IntPtr d) { try { if (what == 4) sleeping(); else if (what == 7 || what == 18) awake(); } catch (Exception) { } return 0; } };
            try { Works = PowerRegisterSuspendResumeNotification(2, ref mine, out handle) == 0; } catch (EntryPointNotFoundException) { }
        }
    }

    static class Program
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static string Arg(string[] a, string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }
        static string Exe { get { return Assembly.GetExecutingAssembly().Location; } }
        static bool Has(string[] a, string name) { return Array.IndexOf(a, name) >= 0; }

#if !SELFTEST
        [STAThread]
        static void Main(string[] args)
        {
            Updater.Setup("TuneDeck", "TuneDeck", "tunedeck", @"Local\TuneDeckQuit"); if (Updater.Handle(args)) return;
            bool demo = Has(args, "--demo"); string folder = Arg(args, "--folder") ?? (demo ? Path.Combine(Path.GetTempPath(), "TuneDeckDemo") : Path.GetDirectoryName(Exe));
            Directory.CreateDirectory(folder);
            Func<IHardware> hardware = delegate { return demo ? (IHardware)new SimHardware(Path.Combine(folder, "sim.ini")) : new RealHardware(); };
            int pid; if (int.TryParse(Arg(args, "--start-guard"), out pid)) { Environment.ExitCode = Host.LaunchGuard(pid, demo, folder); return; }
            if (int.TryParse(Arg(args, "--guard"), out pid)) { Host.Guard(pid, folder, hardware); return; }
            if (Has(args, "--clear") || Has(args, "--restore-services"))          // started as administrator by the Settings page, for just this
            {
                var r = new Rivals(new RealSystem(RealHardware.IsAdmin, folder), new Store(folder)); Environment.ExitCode = Has(args, "--clear") ? r.ClearHere() : r.RestoreHere(); return;
            }
            if (int.TryParse(Arg(args, "--after"), out pid)) try { Process.GetProcessById(pid).WaitForExit(20000); } catch (ArgumentException) { } catch (System.ComponentModel.Win32Exception) { }

            string name = demo ? "TuneDeckDemo" : "TuneDeck"; bool first, isNew, leave = Has(args, "--quit");
            EventWaitHandle show, bye; Mutex one;
            try { show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + name + "Show", out isNew); bye = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + name + "Quit", out isNew); one = new Mutex(true, @"Local\" + name, out first); }
            catch (UnauthorizedAccessException) { if (!leave) MessageBox.Show("TuneDeck is already running as administrator. Look for its icon in the tray.", "TuneDeck"); return; }
            if (!first) { (leave ? bye : show).Set(); return; }
            if (leave) return;

            var hw = hardware(); var store = new Store(folder); store.FitTo(hw);
            ISystem sys = demo ? (ISystem)new SimSystem((s, what) => what == "--clear" ? new Rivals(s, store).ClearHere() : new Rivals(s, store).RestoreHere()) : new RealSystem(hw.Admin, folder);
            try { store.Save(); } catch (Exception e) { MessageBox.Show("TuneDeck can't save its settings in its own folder, so it can't run from there. Move it to a folder of your own.\n\n" + e.Message, "TuneDeck"); return; }
            Engine.Rescue(hw, store);                                       // if the laptop lost power while TuneDeck was in control
            var host = new Host(hw, store, folder, demo, true, sys); if (host.Engine.LastEndedBadly) { host.Engine.Distrust(); host.Engine.ClearMarks(); }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var lights = new Lights(host); var keys = new HotKeys(host, lights, demo); var deck = new Deck(host, lights, keys); keys.ToggleWindow = delegate { if (deck.InFront) deck.Close(); else deck.Open(); };
            using (var tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Exe), Text = "TuneDeck", Visible = true })
            {
                bool quitting = false;
                Action quit = delegate { if (quitting) return; quitting = true; tray.Visible = false; deck.Close(); keys.Dispose(); lights.Flush(); host.Quit(); app.Shutdown(); };
                Func<string, bool> restart = delegate(string again) { try { Process.Start(new ProcessStartInfo(Exe, again) { Verb = "runas" }).Dispose(); } catch (System.ComponentModel.Win32Exception) { return false; } quit(); return true; };       // the user can still say no, and then nothing happens; the new one waits for this one to end
                deck.RestartAsAdmin = delegate(string profile) { restart("--after " + Process.GetCurrentProcess().Id + " --use \"" + profile + "\"" + (demo ? " --demo" : "") + " --folder \"" + folder.TrimEnd('\\') + "\""); };
                var menu = new Forms.ContextMenu();
                menu.Popup += delegate
                {
                    menu.MenuItems.Clear(); var active = host.Engine.Active;
                    foreach (var p in store.Profiles.ToArray()) { var it = p; menu.MenuItems.Add(new Forms.MenuItem(p.Name, delegate { host.Turn(it); }) { RadioCheck = true, Checked = active != null && active.Name == p.Name }); }
                    menu.MenuItems.Add(new Forms.MenuItem("Off (the laptop decides)", delegate { host.Off(); }) { RadioCheck = true, Checked = active == null });
                    menu.MenuItems.Add("-"); menu.MenuItems.Add("Open TuneDeck", delegate { deck.Open(); }); if (!demo) menu.MenuItems.Add("Check for updates", delegate { Updater.Look(true); }); menu.MenuItems.Add("Exit", delegate { quit(); });
                };
                menu.MenuItems.Add("-");                                    // an empty menu would never open
                tray.ContextMenu = menu; tray.MouseClick += delegate(object s, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) deck.Open(); };

                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; string told = null;
                timer.Tick += delegate
                {
                    if (show.WaitOne(0)) deck.Open(); if (bye.WaitOne(0)) { quit(); return; }
                    var a = host.Engine.Active; string t = "TuneDeck: " + (a == null ? "off" : a.Name) + (host.Engine.CpuTemp > 0 ? "\nCPU " + host.Engine.CpuTemp + "\u00B0C" : "") + (host.Engine.GpuTemp > 0 ? "  GPU " + host.Engine.GpuTemp + "\u00B0C" : "");
                    if (t.Length > 63) t = t.Substring(0, 63); if (tray.Text != t) tray.Text = t;          // Windows allows no more
                    string news = host.Engine.Warning ? host.Engine.Message : null; if (news != told) { told = news; if (!string.IsNullOrEmpty(news) && !host.WindowOpen) tray.ShowBalloonTip(6000, "TuneDeck", news, Forms.ToolTipIcon.Warning); }
                };
                timer.Start();
                bool battery = hw.OnBattery();                                // Windows also reports every percent of battery, which needs nothing
                SystemEvents.PowerModeChanged += delegate(object s, PowerModeChangedEventArgs e)
                {
                    if (e.Mode == PowerModes.Suspend) host.Engine.Sleeping(); else if (e.Mode == PowerModes.Resume) { host.Do(host.Engine.AwakeAgain); host.Do(lights.Restore); keys.SwitchOn(); }
                    else { bool now = hw.OnBattery(); if (now != battery) { battery = now; host.Do(host.Engine.Reapply); } }
                };
                var sleep = new SleepWatch(host.Engine.Sleeping, delegate { host.Do(host.Engine.AwakeAgain); host.Do(lights.Restore); keys.SwitchOn(); });      // laptops that never fully sleep don't always tell programs the usual way
                app.SessionEnding += delegate { host.Shutdown(); };
                app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e) { host.Log(e.Exception.ToString()); e.Handled = true; };      // a hiccup in the window shouldn't end the fan control
                AppDomain.CurrentDomain.UnhandledException += delegate { host.Quit(); };
                host.Start(); host.Do(lights.Restore); keys.Apply(); System.Threading.Tasks.Task.Run(new Action(lights.ReadScreen)).ContinueWith(t => app.Dispatcher.BeginInvoke(new Action(keys.Apply)));      // only now is it known whether the screen can be dimmed
                string use = Arg(args, "--use"); var chosen = use == null ? null : store.Find(use); if (chosen != null) host.Turn(chosen); else host.TurnOnLast();
                if (!Has(args, "--tray")) deck.Open();
                if (!demo) Updater.Begin(delegate { return "--folder \"" + folder.TrimEnd('\\') + "\"" + (host.WindowOpen ? "" : " --tray"); });
                app.Run(); GC.KeepAlive(sleep);
            }
            GC.KeepAlive(one);
        }
#endif

        public static bool StartsWithWindows
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("TuneDeck") != null; }
            set { using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) if (value) k.SetValue("TuneDeck", "\"" + Exe + "\" --tray"); else k.DeleteValue("TuneDeck", false); }
        }
    }
}
