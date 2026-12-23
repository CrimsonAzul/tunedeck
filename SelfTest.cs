// Tests for TuneDeck, all on the simulated laptop. Build with:  build.ps1 -Out test.exe -Extra SelfTest.cs     Run:  test.exe <empty folder>
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TuneDeck
{
    static class SelfTest
    {
        static readonly List<string> log = new List<string>(); static int bad; static string root;
        static void Check(string what, bool ok, object got = null) { log.Add((ok ? "ok    " : "FAIL  ") + what + (ok || got == null ? "" : "   got: " + got)); if (!ok) bad++; }
        static string Dir(string n) { var d = Path.Combine(root, n); if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); return d; }
        sealed class Kit { public SimHardware Hw; public Store Store; public Engine E; public string Dir; }
        static int made;
        static Kit New() { var d = Dir("t" + ++made); var k = new Kit { Dir = d, Hw = new SimHardware(null), Store = new Store(d) }; k.E = new Engine(k.Hw, k.Store); return k; }
        static void Run(Kit k, double seconds) { for (double t = 0; t < seconds; t++) { k.Hw.Step(1); k.E.Tick(1); } }

        [STAThread]
        static int Main(string[] a)
        {
            root = Path.GetFullPath(a[0]); Directory.CreateDirectory(root);
            if (a.Length > 1 && a[1] == "real") { RealLook(); File.WriteAllLines(Path.Combine(root, "result.txt"), log); return bad; }
            System.Windows.Forms.Application.EnableVisualStyles(); System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
            string part = a.Length > 1 ? a[1] : "";          // "engine", "random", "window" or "monkey" runs only that part, so they can run side by side
            foreach (var t in part == "window" ? new Action[] { WindowTest, NoFansWindow, SettingsWindow } : part == "monkey" ? new Action[] { MonkeyWindow, SmallWindows, WindowLeak } : part == "random" ? new Action[] { MonkeyEngine } : part == "mouse" ? new Action[] { MouseTest } : new Action[] { Audit, AuditFiles, Interfering, HeatLimits, NoFans, Updates, PopupSizes, Curves, Files, OnOff, FollowsCurve, Absolute, NoHunting, Edits, Hot, Sensors, Refusals, Keep, Admin, Sleeping, Crash, Shutdown, Rules, Last, CurveLaptops }.Concat(part == "engine" ? new Action[0] : new Action[] { MonkeyEngine, WindowTest, NoFansWindow, SettingsWindow, MonkeyWindow, SmallWindows, WindowLeak }))
                try { t(); } catch (Exception e) { Check(t.Method.Name + " crashed: " + e, false); }
            log.Add((log.Count - bad) + " passed, " + bad + " failed"); File.WriteAllLines(Path.Combine(root, "result.txt"), log); return bad;
        }

        static SimSystem Nobody() { var s = new SimSystem((x, y) => 0); s.Open.Clear(); s.Services.Clear(); return s; }
        static SimSystem Crowd(Store store) { return new SimSystem((s, what) => what == "--clear" ? new Rivals(s, store).ClearHere() : new Rivals(s, store).RestoreHere()); }

        static void Audit()
        {
            var k = New(); var p = k.Store.Find("Performance"); p.GpuCore = 120; k.E.Apply(p, true); using (File.Open(k.Store.PathOf("profiles.ini"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) { Run(k, 17); Check("an overclock is undone even while the settings file is locked", k.Hw.Core == 0 && !k.E.Waiting, k.Hw.State()); }
            

            k = New(); k.E.Apply(k.Store.Find("Quiet"), true); Run(k, 5); k.E.Sleeping(); Check("going to sleep gives the fans back", k.Hw.LaptopFans && k.E.Active != null); Run(k, 20); Check("and leaves them alone", k.Hw.LaptopFans); k.E.AwakeAgain(); Check("waking up takes them again", !k.Hw.LaptopFans); k.E.Sleeping(); Run(k, 60); Check("also when Windows never says it woke up", !k.Hw.LaptopFans);
            k = New(); k.E.Apply(k.Store.Find("Balanced"), true); Run(k, 5); k.Hw.RefuseOneFan = 1; k.Hw.CpuLoad = 1; for (int i = 0; i < 40 && k.E.Active != null; i++) Run(k, 1); Check("one fan that stops listening is noticed", k.E.Active == null && k.Hw.LaptopFans && k.E.Warning, k.E.Message);

            k = New(); p = k.Store.Find("Balanced"); p.GpuCore = -100; p.GpuLimit = 1500; k.E.Apply(p, true); Check("lower clocks and a limit need no confirming", k.Hw.Core == -100 && k.Hw.Limit == 1500 && !k.E.Waiting); for (int i = 0; i < 5; i++) { k.Hw.Gpu = 92; k.E.Tick(1); } Check("a hot GPU keeps its underclock", k.Hw.Core == -100 && k.Hw.Limit == 1500, k.Hw.State());
            p.GpuCore = 90; k.E.Apply(p, true); Check("(overclock with a limit asks)", k.E.Waiting && k.Hw.Core == 90); k.E.Undo("x", false); Check("undoing an overclock keeps the limit", k.Hw.Core == 0 && k.Hw.Limit == 1500 && p.GpuLimit == 1500, k.Hw.State());
            p.GpuCore = 90; p.Kept = ""; k.E.Release("off"); k.E.Apply(p, false); Check("a rule leaves out the overclock but not the limit", k.Hw.Core == 0 && k.Hw.Limit == 1500 && k.E.GpuHeldBack, k.Hw.State());
            k = New(); k.Hw.RefuseLimit = true; p = k.Store.Find("Balanced"); p.GpuCore = 80; p.GpuLimit = 1500; k.E.Apply(p, true); Check("when half of the GPU settings fail, the overclock isn't left on", k.Hw.Core == 0 && !k.E.Waiting && k.E.Warning, k.Hw.State() + " " + k.E.Message);

            k = New(); string mine = k.Hw.Plan.ToString(); k.E.Apply(k.Store.Find("Performance"), true); var other = CpuPower.Parse("4,4,50,60,0,0,50,60,0,0"); k.Hw.SwitchPlan("plan-b", other); Run(k, 6); Check("another power plan: the first one is put back", k.Hw.OtherPlans["plan-a"].ToString() == mine, k.Hw.OtherPlans["plan-a"]); Check("and the new one gets the profile", k.Hw.Plan.BoostAc == 2 && k.Hw.Plan.EppAc == 10, k.Hw.Plan); k.E.Release("off"); Check("Off restores the new one too", k.Hw.Plan.ToString() == "4,4,50,60,0,0,50,60,0,0" && k.Hw.OtherPlans["plan-a"].ToString() == mine, k.Hw.Plan);
            k = New(); k.Hw.CpuLoad = 1; k.E.Apply(new Profile { Boost = 2, CpuHeat = 75 }, true); Run(k, 60); int cap = k.E.CpuCap; k.E.Reapply(); Check("plugging in or out doesn't lift the temperature limit", cap > 0 && k.E.CpuCap == cap && k.Hw.Plan.MaxAc == cap, cap + " " + k.E.CpuCap + " " + k.Hw.Plan.MaxAc);
            k = New(); string was = k.Hw.State(); Directory.CreateDirectory(k.Store.PathOf("in-control.flag.new")); k.E.Apply(k.Store.Find("Performance"), true); Check("a folder it can't write in: nothing is changed", k.E.Active == null && k.Hw.State() == was && k.E.Warning, k.E.Message);
            k = New(); p = k.Store.Find("Quiet"); k.E.Apply(p, true); k.E.Rename("Quiet", "Silent night"); Check("renaming reaches the running profile", k.E.Active.Name == "Silent night");
            var ok = new byte[] { 30, 40, 50, 60, 70, 80, 90, 100, 0, 5, 10, 20, 40, 60, 80, 100 }; var error = new byte[16]; BitConverter.GetBytes(-2).CopyTo(error, 0); var falling = (byte[])ok.Clone(); falling[3] = 20; Check("only a real fan curve counts as fan curve support", RealHardware.LooksLikeCurve(ok) && !RealHardware.LooksLikeCurve(error) && !RealHardware.LooksLikeCurve(new byte[16]) && !RealHardware.LooksLikeCurve(falling) && !RealHardware.LooksLikeCurve(null));
        }

        static void AuditFiles()
        {
            var d = Dir("auditfiles"); var s = new Store(d); s.Find("Quiet").Epp = 77; s.Rules["ac"] = "Quiet"; s.Save(); s.Save(); string f = s.PathOf("profiles.ini"); File.WriteAllBytes(f, new byte[700]); var t = new Store(d); Check("a settings file ruined by a power cut is replaced by its backup", t.Find("Quiet").Epp == 77 && t.Rules["ac"] == "Quiet" && !t.FirstRun); Check("and the ruined one is kept aside", File.Exists(s.PathOf("profiles-damaged.ini")));
            File.WriteAllBytes(f, new byte[700]); File.WriteAllText(f + ".bak", "junk"); t = new Store(d); Check("both ruined: the starting profiles, and no leftovers", t.FirstRun && t.Profiles.Count == 3 && t.Rules.Count == 0);
            File.WriteAllLines(f, new[] { "[Same]", "epp=1", "[Same]", "epp=2", "[" + new string('x', 90) + "]", "cpufan=50:10,51:20,51:30,52:40,90:100" }); t = new Store(d); Check("doubled and endless names are repaired", t.Profiles.Count == 3 && t.Profiles[1].Name == "Same 2" && t.Profiles[2].Name.Length == 28, string.Join("|", t.Profiles.Select(p => p.Name))); var c = t.Profiles[2].Fans[0]; bool apart = true; for (int i = 1; i < c.Points.Count; i++) apart &= c.Points[i][0] - c.Points[i - 1][0] >= 2; Check("points on top of each other are pulled apart", apart && c.Points.Count >= 2, c);
            var p2 = Profile.FromLines(new[] { "gpucore=50", "kept=9999/9999/-5" }); p2.RevertGpu(); Check("a tampered 'kept' value is never used", p2.GpuCore == 0 && p2.GpuMemory == 0 && p2.GpuLimit == 0);
        }

        // Thousands of random actions with random failures. Whatever happens, these must stay true.
        static void MonkeyEngine()
        {
            string wrong = null; int steps = 0; string[] lastStory = { };
            for (int seed = 1; seed <= 60 && wrong == null; seed++)
            {
                var r = new Random(seed); var k = New(); var hw = k.Hw; hw.IsAdmin = seed % 4 != 0; hw.Kind = seed % 7 == 0 ? FanKind.None : seed % 5 == 0 ? FanKind.Curve : FanKind.Speed; if (seed % 7 == 0) hw.PowerMode = "mine"; string plan0 = hw.Plan.ToString(), planB = "4,4,50,60,0,0,50,60,0,0"; bool gpuTrouble = false; string did = ""; var story = new Queue<string>();
                k.Store.Rules["ac"] = "Balanced"; k.Store.Rules["game:g.exe"] = "Performance";
                try
                {
                    for (int n = 0; n < 250 && wrong == null; n++, steps++)
                    {
                        var p = k.Store.Profiles[r.Next(k.Store.Profiles.Count)]; int what = r.Next(22); did = seed + "/" + n + ": action " + what;
                        switch (what)
                        {
                            case 0: case 1: p.GpuCore = r.Next(-50, 51) * 5; p.GpuMemory = r.Next(-3, 4) * 100; p.GpuLimit = r.Next(3) == 0 ? r.Next(600, 2000) : 0; k.E.Apply(p.Copy(), true); break;
                            case 2: p.CpuHeat = r.Next(2) * r.Next(60, 90); p.GpuHeat = r.Next(2) * r.Next(60, 85); p.OwnFans = r.Next(4) > 0; p.BothFans = r.Next(2) == 0; p.Mode = r.Next(3); p.Boost = r.Next(-1, 5); p.Epp = r.Next(-1, 101); p.MaxMhz = r.Next(2) * r.Next(1000, 5000); k.E.Apply(p.Copy(), true); break;
                            case 3: p.Fans[r.Next(2)].Move(0, r.Next(20, 110), r.Next(-10, 120)); k.E.Apply(p.Copy(), true); break;
                            case 4: k.E.Apply(p.Copy(), false); break; case 5: k.E.Confirm(); break; case 6: k.E.Undo("undone", false); break; case 7: k.E.Release("off"); break;
                            case 8: k.E.Sleeping(); break; case 9: k.E.AwakeAgain(); break; case 10: k.E.Reapply(); break; case 11: hw.Battery = !hw.Battery; break;
                            case 12: k.E.Auto(new HashSet<string>(r.Next(2) == 0 ? new[] { "g.exe" } : new string[0])); break; case 13: hw.SwitchPlan(hw.PlanId == "plan-a" ? "plan-b" : "plan-a", CpuPower.Parse(planB)); Run(k, 5); break;
                            case 14: hw.CpuLoad = r.NextDouble(); hw.GpuLoad = r.NextDouble(); break; case 15: hw.DeadSensors = r.Next(3) == 0; break; case 16: hw.RefuseFans = r.Next(4) == 0; break; case 17: hw.RefuseOneFan = r.Next(4) == 0 ? r.Next(2) : -1; break;
                            case 18: hw.RefuseGpu = r.Next(3) == 0; hw.RefuseLimit = r.Next(3) == 0; gpuTrouble |= hw.RefuseGpu; break; case 19: hw.GpuAsleep = r.Next(2) == 0; break; case 20: hw.RefuseMode = r.Next(5) == 0; break; default: Run(k, r.Next(1, 25)); break;
                        }
                        if (r.Next(3) == 0) Run(k, r.Next(1, 6)); var a = k.E.Active; story.Enqueue(what + ":" + (a == null ? "off" : p.Name.Substring(0, 1) + a.Name.Substring(0, 1) + " " + a.GpuKey + " kept " + a.Kept) + (k.E.Waiting ? " waiting" : "") + " hw " + hw.Core + "/" + hw.Memory + "/" + hw.Limit + (hw.RefuseLimit ? " RL" : "") + (hw.RefuseGpu ? " RG" : "")); if (story.Count > 9) story.Dequeue(); if (hw.Core == 0 && hw.Memory == 0) gpuTrouble = hw.RefuseGpu;
                        if (!gpuTrouble && (hw.Core > 0 || hw.Memory > 0) && (a == null || !k.E.Waiting && a.NeedsConfirming)) wrong = did + ": an overclock is on that nobody kept. " + hw.State();
                        if (hw.Core > 250 || hw.Core < -250 || hw.Memory > 500 || hw.Memory < -500) wrong = did + ": GPU clocks out of range";
                        if (a != null && a.OwnFans && hw.Kind == FanKind.Speed && !hw.LaptopFans && !hw.RefuseFans && hw.RefuseOneFan < 0 && !hw.RefuseMode) { Run(k, 12); a = k.E.Active; if (a != null && a.OwnFans && !hw.LaptopFans && !hw.DeadSensors) { double lo = a.Fans[0].At(hw.CpuTemp()), hi = a.Fans[1].At(hw.GpuTemp() < 0 ? hw.CpuTemp() : hw.GpuTemp()), line = a.BothFans ? Math.Max(lo, hi) : lo, most = a.BothFans ? Math.Max(a.Fans[0].Top, a.Fans[1].Top) : a.Fans[0].Top; if (hw.Fan[0] > most) wrong = did + ": the CPU fan is at " + hw.Fan[0] + "%, but the line ends at " + most; else if (hw.Fan[0] < Math.Min(line, Math.Min(a.Fans[0].At(hw.CpuTemp() - 4), 100)) - 12) wrong = did + ": the CPU fan is at " + hw.Fan[0] + "% with " + hw.CpuTemp() + " degrees, and the line says " + line; } }
                    }
                    hw.RefuseFans = hw.RefuseGpu = hw.RefuseLimit = hw.RefuseMode = hw.DeadSensors = false; hw.RefuseOneFan = -1; k.E.Tick(1); k.E.Release("end"); if (hw.PlanId != "plan-a") hw.SwitchPlan("plan-a", null); CpuPower b;
                    if (wrong == null && (hw.Core != 0 || hw.Memory != 0 || hw.Limit != 0 || !hw.LaptopFans || hw.Plan.ToString() != plan0 || hw.OtherPlans.TryGetValue("plan-b", out b) && b.ToString() != planB || hw.PowerMode != (seed % 7 == 0 ? "mine" : null) || File.Exists(k.Store.PathOf("in-control.flag")))) wrong = "seed " + seed + ": not everything was put back. " + hw.State() + " / " + (hw.OtherPlans.TryGetValue("plan-b", out b) ? b.ToString() : "") + " " + k.E.Message;
                }
                catch (Exception e) { wrong = did + ": " + e; }
                lastStory = story.ToArray();
            }
            if (wrong != null) wrong += "\r\n      before that: " + string.Join("\r\n        ", lastStory); Check(steps + " random actions with random failures: no overclock without a yes, fans never above the line, everything put back", wrong == null, wrong);
        }

        static void Interfering()
        {
            var store = new Store(Dir("rivals")); var sys = Crowd(store); var r = new Rivals(sys, store); sys.Open.Add("notepad.exe"); sys.Services["Spooler"] = new[] { 2, 1 };
            var found = r.Look(sys.Programs()); Check("finds Armoury Crate, ASUS Optimization and G-Helper", string.Join(",", found.Select(f => f.Who.Name)) == "Armoury Crate,ASUS Optimization,G-Helper" && found.All(f => f.Running), string.Join(",", found.Select(f => f.Who.Name)));
            sys.SaysNo = true; string no = r.Clear(); Check("saying no to Windows leaves the services alone, and says so", no != null && no.Contains("permission") && sys.ServiceRuns("ArmouryCrateService") && !r.CanRestore, no);
            sys.SaysNo = false; int before = sys.Asked; Check("closing them all works, with one question", r.Clear() == null && sys.Asked == before + 1 && r.Look(sys.Programs()).Count == 0, sys.Asked - before); Check("other programs and services are left alone", sys.Open.SetEquals(new[] { "notepad.exe" }) && sys.ServiceRuns("Spooler") && sys.ServiceStart("Spooler") == 2);
            Check("ASUS's services are off for good", sys.ServiceStart("ArmouryCrateService") == 4 && !sys.ServiceRuns("ArmouryCrateService")); Check("and can be turned back on exactly as they were", r.CanRestore && r.Restore() == null && sys.ServiceStart("ArmouryCrateService") == 2 && sys.ServiceRuns("ASUSOptimization") && !r.CanRestore);
            sys.Services.Clear(); sys.Open.Add("ghelper.exe"); before = sys.Asked; Check("a plain program needs no permission", r.Clear() == null && sys.Asked == before && !r.CanRestore);
            sys.Services["ArmouryCrateService"] = new[] { 4, 0 }; sys.Services["Spooler"] = new[] { 4, 0 }; File.WriteAllLines(store.PathOf("services.ini"), new[] { "Spooler=2,1", "ArmouryCrateService=2,1", "evil", "ArmouryCrateService=9,9" }); r.Restore(); Check("a tampered file can't switch on other services", sys.ServiceStart("Spooler") == 4 && sys.ServiceStart("ArmouryCrateService") == 2);
        }

        static void HeatLimits()
        {
            var k = New(); k.Hw.Kind = FanKind.None; k.Hw.CpuLoad = 1; k.Hw.GpuLoad = 1; string was = k.Hw.State(); var p = new Profile { Name = "Cool", Boost = 2, CpuHeat = 80, GpuHeat = 70 }; k.E.Apply(p, true); Run(k, 120);
            double top = 0, low = 200, gtop = 0; int writes = k.Hw.CpuWrites; for (int i = 0; i < 300; i++) { Run(k, 1); top = Math.Max(top, k.Hw.Cpu); low = Math.Min(low, k.Hw.Cpu); gtop = Math.Max(gtop, k.Hw.Gpu); }
            var free = New(); free.Hw.CpuLoad = free.Hw.GpuLoad = 1; free.Hw.Kind = FanKind.None; free.E.Apply(new Profile { Boost = 2 }, true); Run(free, 200); Check("(without a limit it gets hotter)", free.Hw.Cpu > 90 && free.Hw.Gpu > 75, free.Hw.Cpu + " " + free.Hw.Gpu);
            Check("a hard-working CPU stays under 80, without being slowed more than needed", top <= 81.5 && low >= 75, low.ToString("0.0") + " to " + top.ToString("0.0") + " at " + k.E.CpuCap); Check("and the GPU under 70", gtop <= 71.5 && k.E.GpuCap > 900, gtop.ToString("0.0") + " at " + k.E.GpuCap); Check("it settles instead of changing all the time", k.Hw.CpuWrites - writes <= 45, k.Hw.CpuWrites - writes + " changes in 5 minutes");
            k.Hw.CpuLoad = k.Hw.GpuLoad = 0.2; Run(k, 240); Check("when it cools down, full speed comes back", k.E.CpuCap == 0 && k.Hw.Plan.MaxAc == 0 && k.E.GpuCap == 0 && k.Hw.Limit == 0, k.E.CpuCap + " " + k.E.GpuCap);
            k.Hw.CpuLoad = k.Hw.GpuLoad = 1; Run(k, 60); Check("(slowed again)", k.E.CpuCap > 0 && k.E.GpuCap > 0); p.CpuHeat = p.GpuHeat = 0; k.E.Apply(p, true); Run(k, 2); Check("switching the limit off gives the speed back at once", k.Hw.Plan.MaxAc == 0 && k.Hw.Limit == 0, k.Hw.State());
            p.CpuHeat = 70; p.MaxMhz = 3000; k.E.Apply(p, true); Run(k, 100); Check("works together with a CPU speed limit", k.Hw.Plan.MaxAc > 0 && k.Hw.Plan.MaxAc <= 3000 && k.Hw.Plan.Max1Ac == k.Hw.Plan.MaxAc, k.Hw.Plan.MaxAc); k.E.Release("off"); Check("and Off still restores everything", k.Hw.State() == was, k.Hw.State());
            k = New(); k.Hw.IsAdmin = false; k.Hw.GpuLoad = 1; k.E.Apply(new Profile { GpuHeat = 60 }, true); Run(k, 60); Check("without admin the GPU is left alone", k.Hw.Limit == 0 && k.E.GpuCap == 0); k = New(); k.E.Apply(new Profile { CpuHeat = 60 }, true); k.Hw.DeadSensors = true; Run(k, 30); Check("no temperature, no guessing", k.E.CpuCap == 0);
        }

        static void NoFans()
        {
            var d = Dir("nofans"); string file = Path.Combine(d, "sim.ini"); var hw = new SimHardware(file) { Kind = FanKind.None, PowerMode = "mine" }; var s = new Store(d); s.FitTo(hw); Check("a laptop without fan control starts with temperature limits instead", s.Profiles.All(p => !p.OwnFans) && s.Find("Balanced").CpuHeat == 85);
            string was = hw.State(); var e = new Engine(hw, s); e.Apply(s.Find("Quiet"), true); Check("no ASUS modes: Windows' power mode is used, without complaints", hw.PowerMode == "mode2" && !e.Warning, hw.PowerMode + " " + e.Message); e.Release("off"); Check("and put back afterwards", hw.State() == was && !e.Warning, hw.State());
            e.Apply(s.Find("Performance"), true); var after = new SimHardware(file) { Kind = FanKind.None }; Engine.Rescue(after, new Store(d)); Check("after a crash too", after.PowerMode == "mine", after.State()); var old = new Profile { Name = "Old", OwnFans = true }; e.Apply(old, true); Check("a profile with fan curves works there as well", !e.Warning && !e.Active.OwnFans, e.Message);
            var ten = CpuPower.Parse("1,2,3,4,5,6,7,8,9,10"); Check("settings for two kinds of cores survive, and old files still load", ten.ToString() == "1,2,3,4,5,6,7,8,9,10" && CpuPower.Parse("0,0,33,50,0,0").Epp1Ac == -1);
        }

        static void Updates()
        {
            Func<string, string, string, string> rel = (tag, extra, asset) => "{\"tag_name\":\"" + tag + "\"," + extra + "\"body\":\"## New\\n- **Faster**\",\"assets\":[" + asset + "]}"; Func<string, string, string> file = (name, url) => "{\"name\":\"" + name + "\",\"size\":113152,\"digest\":\"sha256:ab\",\"browser_download_url\":\"" + url + "\"}"; string home = "https://github.com/CrimsonAzul/tunedeck/releases/download/";
            Func<string, Updater.Release> read = json => Updater.Newest(json, "tunedeck", "TuneDeck.exe", "https://github.com"); string good = file("TuneDeck.exe", home + "v0.3.0/TuneDeck.exe");
            var r = read("[" + rel("v0.2.0", "", good) + "," + rel("v0.10.1", "\"prerelease\":true,", good) + "," + rel("v0.9.0", "", good) + "]"); Check("picks the newest version, by number", r != null && r.Version == new Version(0, 10, 1) && r.Size == 113152 && r.Digest == "sha256:ab", r == null ? null : r.Version); Check("shows the notes as plain text", r.Notes == "New\r\n- Faster", r.Notes);
            Check("ignores drafts", read("[" + rel("v9.0.0", "\"draft\":true,", good) + "]") == null); Check("ignores releases without the program", read("[" + rel("v9.0.0", "", file("Other.exe", home + "x/Other.exe")) + "]") == null && read("[" + rel("v9.0.0", "", "") + "]") == null); Check("ignores downloads from anywhere else", read("[" + rel("v9.0.0", "", file("TuneDeck.exe", "https://evil.example/TuneDeck.exe")) + "]") == null && read("[" + rel("v9.0.0", "", file("TuneDeck.exe", "https://github.com/someone/tunedeck/releases/download/v9/TuneDeck.exe")) + "]") == null);
            Check("ignores odd version names and empty answers", read("[" + rel("latest", "", good) + "]") == null && read("[]") == null && read("{\"message\":\"rate limit\"}") == null);
        }

        static void PopupSizes()
        {
            Updater.Setup("TuneDeck", "TuneDeck", "tunedeck", "x"); string few = "- The right-click menu stays open. In 1.1.0 it closed again right away, also from the icon near the clock.", many = string.Join("\r\n", Enumerable.Range(1, 40).Select(i => "- Change number " + i + " with a few more words, so that this line has to wrap around at least once"));
            Check("a popup nobody asked for doesn't take the keyboard, one you asked for does", !Updater.PopupTakesKeyboard(false) && Updater.PopupTakesKeyboard(true), Updater.PopupTakesKeyboard(false) + " " + Updater.PopupTakesKeyboard(true));
            string error = "The update didn't work, so you still have 0.2.0. TuneDeck didn't close. Close it yourself, then try again.";
            foreach (float k in new[] { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.5f, 3f }) { string bad = Updater.PopupProblems(k, few, null, Path.Combine(root, "popup-" + (int)(k * 100) + ".png")) + Updater.PopupProblems(k, many, null, k == 1.25f ? Path.Combine(root, "popup-long.png") : null) + Updater.PopupProblems(k, "", error, k == 1.25f ? Path.Combine(root, "popup-error.png") : null); Check("the update popup fits at " + (int)(k * 100) + "% screen scaling", bad == "", bad); }
        }

        static void Curves()
        {
            var c = Curve.Parse("40:20,60:40,80:100");
            Check("between two points it's a straight line", c.At(50) == 30 && c.At(70) == 70, c.At(50) + " " + c.At(70)); Check("below and above the ends it stays flat", c.At(10) == 20 && c.At(99) == 100);
            Check("a falling curve is straightened", Curve.Parse("40:50,60:20,80:70").ToString() == "40:50,60:50,80:70"); Check("nonsense is refused", Curve.Parse("hello") == null && Curve.Parse("") == null && Curve.Parse("50:20") == null);
            c.Move(1, 200, 90); Check("a point can't pass its neighbour", c.Points[1][0] == 78, c); c.Move(1, 60, 10); Check("pulling a point down takes the earlier ones along", c.ToString() == "40:10,60:10,80:100", c);
            c.Move(0, 45, 60); Check("pushing a point up takes the later ones along", c.ToString() == "45:60,60:60,80:100", c); int i = c.Add(70); Check("a new point lands on the line", i == 2 && c.Points[2][1] == 80, c); Check("no two points on top of each other", c.Add(71) == -1);
            Check("two points always remain", c.Remove(0) && c.Remove(0) && !c.Remove(0) && c.Points.Count == 2);
            var zero = Curve.Parse("40:0,100:0"); Check("a 0% curve means 0%, however hot", zero.At(60) == 0 && zero.At(90) == 0 && zero.At(100) == 0 && zero.Top == 0);
            var r = new Random(1); bool ok = true; for (int n = 0; n < 5000; n++) { var q = c.Copy(); if (r.Next(3) == 0) q.Add(r.Next(20, 110)); q.Move(r.Next(q.Points.Count), r.Next(-50, 200), r.Next(-50, 200)); for (int k = 1; k < q.Points.Count; k++) ok &= q.Points[k][0] > q.Points[k - 1][0] && q.Points[k][1] >= q.Points[k - 1][1]; ok &= q.Points.All(p => p[0] >= 30 && p[0] <= 100 && p[1] >= 0 && p[1] <= 100); c = q; }
            Check("5000 random edits never make an invalid curve", ok, c);
        }

        static void Files()
        {
            var d = Dir("files"); var s = new Store(d); Check("starts with 3 profiles, no rules", s.Profiles.Count == 3 && s.Rules.Count == 0); Check("no starting profile overclocks", s.Profiles.All(p => !p.TouchesGpu));
            var x = s.Profiles[1]; x.GpuCore = 70; x.GpuMemory = 235; x.Kept = x.GpuKey; x.MaxMhz = 3500; x.Fans[0].Move(0, 42, 33); s.Rules["game:roblox.exe"] = x.Name; s.Save(); s.Save();
            var t = new Store(d); Check("everything survives saving", t.Profiles.Count == 3 && string.Join("|", t.Profiles[1].ToLines()) == string.Join("|", x.ToLines()) && t.Rules["game:roblox.exe"] == x.Name && !t.Profiles[1].NeedsConfirming);
            var p2 = Profile.FromLines(new[] { "gpucore=9999", "gpumemory=-9999", "gpulimit=5", "maxmhz=banana", "cpufan=x", "mode=7" }); Check("a damaged file can't ask for wild values", p2.GpuCore == 0 && p2.GpuMemory == 0 && p2.GpuLimit == 0 && p2.MaxMhz == 0 && p2.Mode == 0 && p2.Fans[0] != null);
        }

        static void OnOff()
        {
            var k = New(); string was = k.Hw.State(); Run(k, 5); Check("does nothing until a profile is on", k.Hw.State() == was && k.Hw.FanWrites == 0);
            k.E.Apply(k.Store.Find("Performance"), true); Check("turning on sets mode, CPU and fans", k.Hw.ModeNow == 1 && k.Hw.Plan.BoostAc == 2 && k.Hw.Plan.EppAc == 10 && !k.Hw.LaptopFans, k.Hw.State()); Check("and leaves a mark in case of a crash", File.Exists(k.Store.PathOf("in-control.flag")));
            k.E.Release("off"); Check("Off means ASUS Balanced, also after Turbo", k.Hw.ModeNow == 0 && k.Hw.LaptopFans); k.E.Apply(k.Store.Find("Performance"), true);
            k.E.Apply(k.Store.Find("Quiet"), true); k.E.Release("off"); Check("turning off restores everything exactly", k.Hw.State() == was, k.Hw.State()); Check("and clears the mark", !File.Exists(k.Store.PathOf("in-control.flag")));
            var leave = new Profile { Name = "Leave" }; k.E.Apply(leave, true); Check("a new profile changes nothing by itself", k.Hw.State() == was, k.Hw.State()); k.E.Release("off");
        }

        static void FollowsCurve()
        {
            var k = New(); var p = k.Store.Find("Balanced"); p.BothFans = false; k.E.Apply(p, true); k.Hw.CpuLoad = 0.7; Run(k, 90);
            Check("fan settles on the curve", Math.Abs(k.Hw.Fan[0] - p.Fans[0].At(k.Hw.CpuTemp())) <= 5, k.Hw.Fan[0] + "% at " + k.Hw.CpuTemp()); Check("each fan has its own speed", Math.Abs(k.Hw.Fan[0] - k.Hw.Fan[1]) > 1, k.Hw.Fan[0] + " " + k.Hw.Fan[1]);
            p.BothFans = true; k.E.Apply(p, true); Run(k, 60); Check("'work together' runs both at the higher need", Math.Abs(k.Hw.Fan[0] - k.Hw.Fan[1]) <= 1, k.Hw.Fan[0] + " " + k.Hw.Fan[1]);
        }

        // The line is absolute: no heat, spike or earlier speed ever puts a fan above it, and nothing else gets changed because of heat
        static void Absolute()
        {
            foreach (int f in new[] { 0, 25, 50, 75, 100 })
            {
                var k = New(); var p = k.Store.Find("Performance"); p.GpuCore = 75; p.Kept = p.GpuKey; foreach (var c in p.Fans) c.Flat(100); k.E.Apply(p, true); k.Hw.CpuLoad = k.Hw.GpuLoad = 1; Run(k, 60);
                foreach (var c in p.Fans) c.Flat(f); k.E.Apply(p, true); double lo = 200, hi = -1; k.E.Tick(1); for (int i = 0; i < 400; i++) { k.Hw.Step(1); if (i % 40 == 5) k.Hw.Cpu = 99; if (i % 60 == 9) k.Hw.Gpu = 95; k.E.Tick(1); foreach (var x in k.Hw.Fan) { lo = Math.Min(lo, x); hi = Math.Max(hi, x); } }
                Check("a line at " + f + "% keeps both fans at exactly " + f + "%, also at 99 degrees", lo == f && hi == f, lo + " to " + hi); Check("and the CPU, the GPU and the saved profile are left alone", k.Hw.Plan.MaxAc == 0 && k.E.CpuCap == 0 && k.Hw.Core == 75 && k.Hw.Limit == 0 && k.Store.Find("Performance").GpuCore == 75 && !k.E.Warning, k.Hw.State() + " " + k.E.Message);
            }
            var s = New(); var q = s.Store.Find("Balanced"); q.BothFans = false; q.Fans[0] = Curve.Parse("40:20,90:70"); s.E.Apply(q, true); double off = 0, over = 0; var r = new Random(4); foreach (int t in Enumerable.Range(0, 60).Select(n => r.Next(35, 100))) { for (int i = 0; i < 9; i++) { s.Hw.Cpu = t; s.Hw.Gpu = 50; s.E.Tick(1); over = Math.Max(over, s.Hw.Fan[0] - 70); } off = Math.Max(off, Math.Abs(s.Hw.Fan[0] - q.Fans[0].At(t))); }
            Check("on a sloped line the fan is where the line says, within seconds", off <= 1.6, "off by " + off.ToString("0.0")); Check("and never above the end of the line", over <= 0, over);
            s = New(); q = s.Store.Find("Quiet"); foreach (var c in q.Fans) c.Flat(50); s.E.Apply(q, true); s.Hw.DeadSensors = true; double most = 0; for (int i = 0; i < 9; i++) { s.E.Tick(1); most = Math.Max(most, s.Hw.Fan[0]); } Check("without a temperature it stays within the line as well", most == 50, most);
            s = New(); q = s.Store.Find("Performance"); foreach (var c in q.Fans) c.Flat(50); q.BothFans = false; s.E.Apply(q, true); Run(s, 5); s.E.Sleeping(); s.Hw.Cpu = 90; s.Hw.Step(1); q.Fans[1].Flat(60); s.E.Apply(q, true); s.E.Tick(1); Check("an edit right after waking up sets both fans at once", s.Hw.Fan[0] == 50 && !s.Hw.LaptopFans, s.Hw.Fan[0] + " " + s.Hw.Fan[1]);
        }

        static double Peak(Kit k) { double worst = 0; for (int i = 0; i < 300; i++) { Run(k, 1); worst = Math.Max(worst, k.Hw.Cpu); } return worst; }

        static void NoHunting()
        {
            var k = New(); k.E.Apply(k.Store.Find("Balanced"), true); Run(k, 60); int before = k.Hw.FanWrites; var r = new Random(2);
            for (int i = 0; i < 120; i++) { k.Hw.Cpu = 70 + r.Next(0, 2); k.Hw.Gpu = 60; k.E.Tick(1); } int n = k.Hw.FanWrites - before; Check("a wobbling temperature doesn't make the fans hunt", n <= 24, n + " changes in 2 minutes");
            k.Hw.Cpu = 93; k.E.Tick(1); Check("a sudden spike gets full cooling at once", k.Hw.Fan[0] >= 95, k.Hw.Fan[0]);
        }

        static void Hot()
        {
            var k = New(); var p = k.Store.Find("Performance"); p.GpuCore = 100; p.Kept = p.GpuKey; k.E.Apply(p, false); Check("a confirmed overclock is applied", k.Hw.Core == 100, k.Hw.State());
            for (int i = 0; i < 20; i++) { k.Hw.Gpu = 95; k.E.Tick(1); } Check("a hot GPU keeps its overclock, because the user set it", k.Hw.Core == 100 && !k.E.Warning && p.GpuCore == 100 && p.Kept == p.GpuKey, k.Hw.State());
        }

        static void Sensors()
        {
            var k = New(); string was = k.Hw.State(); k.E.Apply(k.Store.Find("Quiet"), true); k.Hw.DeadSensors = true; for (int i = 0; i < 4; i++) k.E.Tick(1); Check("no temperature: the fans go to the highest speed of the line", k.Hw.Fan[0] == k.E.Active.Fans[0].Top && k.Hw.Fan[0] == 100, k.Hw.Fan[0]);
            for (int i = 0; i < 8; i++) k.E.Tick(1); Check("still none: the laptop takes over again", k.E.Active == null && k.Hw.State() == was && k.E.Warning, k.Hw.State());
        }

        static void Refusals()
        {
            var k = New(); string was = k.Hw.State(); k.Hw.RefuseFans = true; k.E.Apply(k.Store.Find("Quiet"), true); Run(k, 5); Check("fans refused: gives control back and says so", k.E.Active == null && k.Hw.State() == was && k.E.Warning, k.E.Message);
            k = New(); k.Hw.RefuseGpu = true; var p = k.Store.Find("Balanced"); p.GpuCore = 50; k.E.Apply(p, true); Check("GPU refused: the rest works, and it says so", k.E.Active != null && !k.E.Waiting && k.E.Message.Contains("refused"), k.E.Message);
            k = New(); k.E.Apply(k.Store.Find("Quiet"), true); k.Hw.RefuseMode = true; k.E.Release("off"); Check("can't give the fans back: loud, not hot", k.Hw.Fan[0] == 100 && k.E.Warning && File.Exists(k.Store.PathOf("in-control.flag")), k.E.Message);
            k = New(); was = k.Hw.State(); k.E.OnControl = on => false; k.E.Apply(k.Store.Find("Quiet"), true); Check("no safety helper: nothing is changed", k.E.Active == null && k.Hw.State() == was && k.E.Warning, k.E.Message);
        }

        static void Keep()
        {
            var k = New(); string was = k.Hw.State(); var p = k.Store.Find("Performance"); p.GpuCore = 120; p.GpuMemory = 200; k.E.Apply(p, true); Check("new GPU clocks ask to be kept", k.E.Waiting && k.Hw.Core == 120);
            Run(k, 16); Check("no answer: only the GPU clocks are undone", k.Hw.Core == 0 && k.Hw.Memory == 0 && k.E.Active != null && !k.Hw.LaptopFans && k.E.Warning, k.Hw.State()); Check("and the saved profile shows that", !p.TouchesGpu && !new Store(k.Dir).Find("Performance").TouchesGpu); p.GpuCore = 120; p.GpuMemory = 200; k.E.Apply(p, true); k.E.Confirm(); Run(k, 20); Check("kept: stays", k.Hw.Core == 120 && !new Store(k.Dir).Find("Performance").NeedsConfirming);
            p.GpuCore = 200; k.E.Apply(p, true); Run(k, 5); int wait = k.E.WaitLeft; p.Epp = 20; k.E.Apply(p, true); Check("other clocks ask again, and other edits don't restart the countdown", k.E.Waiting && k.E.WaitLeft == wait && k.Hw.Plan.EppAc == 20, k.E.WaitLeft); k.E.Undo("Undone.", false); Check("undo goes to the kept ones, not to zero", k.Hw.Core == 120 && k.E.Active != null && k.E.Active.GpuCore == 120 && p.GpuCore == 120, k.Hw.State()); p.GpuCore = p.GpuMemory = 0; k.E.Apply(p, true); p.GpuCore = 40; k.E.Apply(p, true); k.E.Undo("Undone.", false); Check("after going back to normal clocks, undo means normal", k.Hw.Core == 0 && p.GpuCore == 0, k.Hw.State());
            k.E.Apply(k.Store.Find("Quiet"), true); Check("a profile without GPU clocks puts them back", k.Hw.Core == 0 && k.Hw.Memory == 0);
            var n = k.Store.Find("Balanced"); n.GpuCore = 60; k.E.Apply(n, false); Check("unconfirmed clocks are never turned on by a rule", k.Hw.Core == 0 && k.E.Active.Name == "Balanced" && k.E.GpuHeldBack, k.Hw.State()); k.E.Apply(n, true); Check("saying yes by hand uses them, and asks to keep them", k.Hw.Core == 60 && k.E.Waiting && !k.E.GpuHeldBack);
            k = New(); k.Hw.RefuseMode = true; p = k.Store.Find("Balanced"); p.GpuCore = 60; k.E.Apply(p, true); Check("another problem doesn't skip the question", k.Hw.Core == 60 && k.E.Waiting);
        }

        static void Admin()
        {
            var k = New(); k.Hw.IsAdmin = false; var p = k.Store.Find("Balanced"); p.GpuCore = 60; p.GpuLimit = 1700; k.E.Apply(p, true); Check("without admin: fans and CPU work, GPU is explained", k.Hw.Core == 0 && k.Hw.Limit == 0 && !k.Hw.LaptopFans && k.E.Message.Contains("administrator") && !k.E.Waiting, k.E.Message); k.E.Release("off"); Check("and it can still be turned off cleanly", !k.E.Warning, k.E.Message);
        }

        static void Sleeping()
        {
            var k = New(); k.Hw.GpuAsleep = true; string was = k.Hw.State(); k.E.Apply(k.Store.Find("Quiet"), true); Run(k, 5); Check("a sleeping GPU doesn't bother a profile that ignores it", k.E.Active != null && !k.E.Warning, k.E.Message); k.E.Release("off"); Check("nor turning it off", !k.E.Warning && k.Hw.State() == was, k.E.Message);
            Check("and leaves it asleep", k.Hw.GpuAsleep); var p = k.Store.Find("Performance"); p.GpuCore = 50; p.Kept = p.GpuKey; k.E.Apply(p, false); Check("a GPU profile wakes it and sets its clocks", k.Hw.Core == 50 && !k.E.Warning, k.E.Message);
            k.Hw.GpuAsleep = true; Run(k, 3); k.Hw.Core = 0; Check("(it sleeps and forgets its clocks)", k.Hw.GpuAsleep); k.Hw.GpuAsleep = false; Run(k, 2); Check("when it wakes up it gets them again", k.Hw.Core == 50, k.Hw.State());
            k = New(); k.Hw.GpuGone = true; p = k.Store.Find("Performance"); p.GpuCore = 50; k.E.Apply(p, true); Check("no GPU at all: says so", k.E.Message.Contains("doesn't answer") && !k.E.Waiting, k.E.Message);
        }

        static void Crash()
        {
            var d = Dir("crash"); string file = Path.Combine(d, "sim.ini"); var hw = new SimHardware(file); string was = hw.State(); var s = new Store(d); var p = s.Find("Performance"); p.GpuCore = 90; new Engine(hw, s).Apply(p, true); Check("(the simulated laptop is changed)", new SimHardware(file).State() != was);
            var after = new SimHardware(file); Engine.Rescue(after, new Store(d)); Check("the helper restores everything after a crash", after.State() == was, after.State()); var e = new Engine(after, new Store(d)); Check("the next start knows about it", e.LastEndedBadly); var st = new Store(d); st.Find("Performance").GpuCore = 90; st.Find("Performance").Kept = "90/0/0"; st.Save(); e = new Engine(after, st); e.Distrust(); e.ClearMarks(); e.Apply(st.Find("Performance"), false); Check("then fans and CPU come back, the overclock waits for a yes", after.ModeNow == 1 && after.Core == 0 && e.GpuHeldBack && e.Message.Contains("cut off"), e.Message); e.Release("off"); Check("the start after that is normal again", !new Engine(after, new Store(d)).LastEndedBadly);
            Engine.Rescue(after, new Store(d)); Check("nothing to rescue: nothing happens", after.State() == was && !File.Exists(Path.Combine(d, "ended-badly.flag")));
        }

        static void Shutdown()
        {
            var d = Dir("shutdown"); string file = Path.Combine(d, "sim.ini"); var hw = new SimHardware(file); string was = hw.State(); var s = new Store(d); var e = new Engine(hw, s); e.Apply(s.Find("Performance"), true); e.ShuttingDown(); Check("Windows shutting down puts everything back", hw.State() == was && !File.Exists(Path.Combine(d, "in-control.flag")), hw.State()); Check("and isn't seen as a crash", !new Engine(hw, new Store(d)).LastEndedBadly);
            e.Apply(s.Find("Quiet"), true); File.WriteAllText(Path.Combine(d, "in-control.flag"), "clean"); var next = new SimHardware(file); Engine.Rescue(next, new Store(d)); Check("even when there was no time to finish", next.State() == was && !new Engine(next, new Store(d)).LastEndedBadly, next.State());
            e.Apply(s.Find("Quiet"), true); File.WriteAllBytes(Path.Combine(d, "in-control.flag"), new byte[19]); next = new SimHardware(file); Engine.Rescue(next, new Store(d)); Check("a power cut is", next.State() == was && new Engine(next, new Store(d)).LastEndedBadly);
        }

        static void Edits()
        {
            var k = New(); var p = k.Store.Find("Balanced"); k.E.Apply(p, true); Run(k, 60); int modes = k.Hw.ModeWrites; double fan = k.Hw.Fan[0], biggest = 0;
            for (int i = 0; i < 20; i++) { p.Fans[0].Move(1, 55, 30 + i % 3); p.Epp = 30 + i; k.E.Apply(p, true); Run(k, 1); biggest = Math.Max(biggest, Math.Abs(k.Hw.Fan[0] - fan)); fan = k.Hw.Fan[0]; } Check("20 quick edits: no mode change, no fan jumps", k.Hw.ModeWrites == modes && biggest <= 10 && k.Hw.Plan.EppAc == 49 && !k.Hw.LaptopFans, k.Hw.ModeWrites - modes + " mode changes, biggest jump " + biggest);
            p.Fans[0] = Curve.Parse("40:90,100:100"); k.E.Apply(p, true); Run(k, 15); Check("a new curve is followed within seconds", k.Hw.Fan[0] >= 90, k.Hw.Fan[0]); p.OwnFans = false; k.E.Apply(p, true); Check("switching the curve off gives the fans back", k.Hw.LaptopFans); p.OwnFans = true; k.E.Apply(p, true); Run(k, 1); Check("and on again takes them", !k.Hw.LaptopFans);
        }

        static void Last()
        {
            var d = Dir("last"); var hw = new SimHardware(null); var s = new Store(d); var h = new Host(hw, s, d, false, false, Nobody()); h.Start(); h.Turn(s.Find("Quiet")); Thread.Sleep(600); Check("(on)", h.Engine.Active != null); h.Quit(); Check("(quit)", hw.LaptopFans);
            s = new Store(d); h = new Host(hw, s, d, false, false, Nobody()); h.Start(); h.TurnOnLast(); Thread.Sleep(600); Check("the last profile comes back at the next start", h.Engine.Active != null && h.Engine.Active.Name == "Quiet" && !hw.LaptopFans); h.Off(); Thread.Sleep(300); h.Quit();
            s = new Store(d); h = new Host(hw, s, d, false, false, Nobody()); h.Start(); h.TurnOnLast(); Thread.Sleep(600); Check("but not after choosing Off", h.Engine.Active == null && hw.LaptopFans); h.Quit();
        }

        static void Rules()
        {
            var k = New(); var none = new HashSet<string>(); var game = new HashSet<string> { "game.exe" }; string was = k.Hw.State();
            k.E.Auto(none); Check("no rules: nothing turns on", k.E.Active == null); k.Store.Rules["game:game.exe"] = "Performance"; k.E.Auto(game); Check("starting the game turns its profile on", k.E.Active != null && k.E.Active.Name == "Performance"); k.E.Auto(none); Check("closing it goes back to how it was", k.E.Active == null && k.Hw.State() == was, k.Hw.State());
            k.E.Apply(k.Store.Find("Quiet"), true); k.E.Auto(game); k.E.Auto(none); Check("also when another profile was on", k.E.Active.Name == "Quiet"); k.Store.Rules["ac"] = "Balanced"; k.Store.Rules["battery"] = "Quiet"; k.E.Auto(none); Check("plugged in", k.E.Active.Name == "Balanced"); k.Hw.Battery = true; k.E.Auto(none); Check("on battery", k.E.Active.Name == "Quiet");
            k.E.Auto(game); Check("a game beats the power rule", k.E.Active.Name == "Performance"); k.E.Auto(none); Check("and then the power rule applies again", k.E.Active.Name == "Quiet"); k.E.Apply(k.Store.Find("Performance"), true); k.E.Auto(none); Check("a choice made by hand stays", k.E.Active.Name == "Performance");
        }

        static void CurveLaptops()
        {
            var k = New(); k.Hw.Kind = FanKind.Curve; k.E.Apply(k.Store.Find("Balanced"), true); Check("laptops that take a whole curve get one", !k.Hw.LaptopFans && k.Hw.FanWrites == 0); var b = Curve.Parse("40:0,100:0").ToEight(); var u = Curve.Parse("40:20,90:70").ToEight(); Check("exactly as drawn", b.Length == 16 && b.Skip(8).All(x => x == 0) && u[14] == 70 && u[15] == 70 && u[9] == 20 && u[11] == 40, string.Join(",", u));
            k = New(); k.Hw.Kind = FanKind.Curve; k.Hw.RefuseCurve = true; k.E.Apply(k.Store.Find("Balanced"), true); Check("curve refused: the laptop keeps its fans", k.Hw.LaptopFans && !k.E.Active.OwnFans && k.E.Warning, k.E.Message);
        }

        // ---------- the window ----------
        static void Pump(int ms) { var f = new DispatcherFrame(); var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += delegate { t.Stop(); f.Continue = false; }; t.Start(); Dispatcher.PushFrame(f); }
        static void Shot(Window w, string name) { w.UpdateLayout(); var c = (FrameworkElement)w.Content; var b = new RenderTargetBitmap((int)(c.ActualWidth * 1.25), (int)(c.ActualHeight * 1.25), 120, 120, PixelFormats.Pbgra32); var bg = new DrawingVisual(); using (var g = bg.RenderOpen()) g.DrawRectangle(w.Background, null, new Rect(0, 0, c.ActualWidth, c.ActualHeight)); b.Render(bg); b.Render(c); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(Path.Combine(root, name))) e.Save(f); }
        static T G<T>(Deck d, string n) where T : class { return (T)(object)d.View.FindName(n); }
        static void Click(ButtonBase b) { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b)); }

        // "test.exe <folder> real": opens the window on the real laptop with everything off. Only reads.
        static void RealLook()
        {
            var d = Dir("real"); var hw = new RealHardware(); var store = new Store(d); var host = new Host(hw, store, d, false, false, Nobody()); string cpu = hw.ReadCpu().ToString(); int c0, m0, c1, m1; bool g = hw.ReadGpu(out c0, out m0);
            log.Add("model " + hw.Model + " | fans " + hw.Fans + " | NVIDIA " + hw.HasNvidia + " max " + hw.GpuMaxClock + " | admin " + hw.Admin + "  | cpu plan " + cpu + " | GPU offsets " + (g ? c0 + "," + m0 : "unreadable") + " | on battery " + hw.OnBattery());
            var zone = typeof(RealHardware).GetMethod("ZoneTemp", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance); for (int i = 0; i < 4; i++) { log.Add("ASUS CPU sensor " + hw.CpuTemp() + ", Windows' own " + zone.Invoke(hw, null)); Thread.Sleep(1100); }
            var sys = new RealSystem(hw.Admin, d); foreach (var k in Rivals.Known.SelectMany(k => k.Services)) log.Add("service " + k + ": start " + sys.ServiceStart(k) + ", running " + sys.ServiceRuns(k)); log.Add("interfering now: " + string.Join(", ", new Rivals(sys, store).Look(sys.Programs()).Select(f => f.Who.Name + (f.Running ? " (running)" : ""))) + "."); log.Add("ASUS modes " + hw.AsusModes + ", Windows power mode to restore: " + (hw.ReadPowerMode() ?? "none, not used"));
            host.Start(); var deck = new Deck(host); deck.Build(); var w = deck.View; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.Top = 0; w.ShowInTaskbar = false; w.ShowActivated = false; w.Show();
            for (int i = 0; i < 5; i++) { Pump(2000); var l = host.Now; log.Add(string.Format("CPU {0} C {1}% {2} MHz | GPU {3} C (nvml {4}) {5}% {6} MHz mem {7} {8:0.0} W reasons 0x{9:X} | fans {10} {11}", l.CpuTemp, l.CpuUse, l.CpuMhz, l.GpuTemp, l.Gpu.Temp, l.Gpu.Use, l.Gpu.Clock, l.Gpu.Memory, l.Gpu.Watts, l.Gpu.Limits, l.Rpm[0], l.Rpm[1])); }
            Shot(w, "real.png"); w.Close(); hw.ReadGpu(out c1, out m1); Check("nothing on the laptop changed", host.Engine.Active == null && hw.ReadCpu().ToString() == cpu && c0 == c1 && m0 == m1);
        }

        static void WindowTest()
        {
            var d = Dir("window"); var hw = new SimHardware(null); var store = new Store(d); var host = new Host(hw, store, d, false, false, Nobody()); host.Start(); var deck = new Deck(host);
            deck.Build(); var w = deck.View; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.Top = 0; w.ShowInTaskbar = false; w.ShowActivated = false; w.Show(); Pump(2500);
            Check("live values arrive", G<TextBlock>(deck, "CpuBig").Text.Contains("\u00B0") && G<TextBlock>(deck, "GpuSub").Text.Contains("W"), G<TextBlock>(deck, "GpuSub").Text); Check("opening the window changes nothing", hw.LaptopFans && hw.ModeNow == 0); Shot(w, "1-off.png");
            var list = G<ListBox>(deck, "List"); var bar = G<TextBlock>(deck, "BarText"); Check("starts on Off, with the rest greyed out", list.SelectedIndex == 0 && !G<FrameworkElement>(deck, "Body").IsEnabled && G<TextBox>(deck, "Title").Text == "Off");
            list.SelectedIndex = 2; Pump(1500); Check("picking a profile turns it on", host.Engine.Active != null && host.Engine.Active.Name == "Balanced" && hw.ModeNow == 0 && G<FrameworkElement>(deck, "Body").IsEnabled && bar.Text.StartsWith("Balanced is on"), bar.Text); Shot(w, "2-on.png");
            ((RadioButton)G<UniformGrid>(deck, "BoostSeg").Children[1]).IsChecked = true; Pump(1500); Check("a change applies by itself, and is saved", hw.Plan.BoostAc == 0 && new Store(d).Find("Balanced").Boost == 0, hw.State());
            G<Slider>(deck, "Core").Value = 70; G<Slider>(deck, "Mem").Value = 235; Pump(1500); Check("GPU clocks too, then it asks to keep them", hw.Core == 70 && hw.Memory == 235 && host.Engine.Waiting && bar.Text.StartsWith("Keep"), bar.Text); Shot(w, "3-keep.png"); Click(G<Button>(deck, "BarA")); Pump(1200); Check("Keep keeps", !host.Engine.Waiting && hw.Core == 70, bar.Text);
            G<Slider>(deck, "Core").Value = 150; Pump(1500); Check("(applied)", hw.Core == 150); Click(G<Button>(deck, "BarB")); Pump(1500); Check("Undo puts the slider back as well", hw.Core == 70 && G<Slider>(deck, "Core").Value == 70 && !host.Engine.Waiting, G<Slider>(deck, "Core").Value); hw.GpuLoad = 0.97;
            var title = G<TextBox>(deck, "Title"); title.Text = "My [game]"; title.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, 0, title, null) { RoutedEvent = System.Windows.Input.Keyboard.LostKeyboardFocusEvent }); Pump(1200); Check("renaming keeps it on", store.Find("My game") != null && host.Engine.Active.Name == "My game" && list.SelectedIndex == 2 && new Store(d).Rules["last"] == "My game", string.Join(",", store.Profiles.Select(p => p.Name)));
            host.Turn(store.Find("Quiet")); Pump(1800); Check("a change from the tray shows in the window", list.SelectedIndex == 1 && title.Text == "Quiet", title.Text); Click(G<Button>(deck, "New")); Pump(1500); Check("a new profile is on right away, changing nothing yet", title.Text == "New profile" && store.Profiles.Count == 4 && host.Engine.Active.Name == "New profile" && hw.LaptopFans && hw.ModeNow == 0 && hw.Core == 0, hw.State());
            Click(G<Button>(deck, "PreCool")); Pump(1500); Check("a preset is used at once", G<CheckBox>(deck, "OwnFans").IsChecked == true && !hw.LaptopFans); var ac = G<CheckBox>(deck, "OnAc"); ac.IsChecked = true; Click(ac); Pump(1200); Check("rules are saved", new Store(d).Rules["ac"] == "New profile" && new Store(d).Profiles.Count == 4);
            var chart = (CurveView)G<Border>(deck, "ChartHost").Child; string gpuBefore; store.Find("New profile").BothFans = false; G<ListBox>(deck, "List").SelectedIndex = 1; Pump(300); G<ListBox>(deck, "List").SelectedIndex = 4; Pump(900); var np = store.Find("New profile"); gpuBefore = np.Fans[1].ToString(); G<RadioButton>(deck, "EditCpu").IsChecked = true;
            Check("the percentages are buttons, the rest of the chart isn't", chart.PercentAt(new Point(20, 12)) == 100 && chart.PercentAt(new Point(20, chart.ActualHeight - 28)) == 0 && chart.PercentAt(new Point(200, 12)) == -1 && chart.PercentAt(new Point(20, 12 + (chart.ActualHeight - 40) / 8)) == -1);
            chart.SetAll(50); Pump(1500); Check("a percentage sets the fan you're editing, and applies by itself", np.Fans[0].Points.All(z => z[1] == 50) && np.Fans[1].ToString() == gpuBefore && host.Engine.Active.Fans[0].Points.All(z => z[1] == 50), np.Fans[0] + " / " + np.Fans[1]);
            np.BothFans = true; G<CheckBox>(deck, "BothFans").IsChecked = true; Click(G<CheckBox>(deck, "BothFans")); chart.SetAll(75); Pump(1500); Check("or both fans when they work together", np.Fans.All(f => f.Points.All(z => z[1] == 75)) && new Store(d).Find("New profile").Fans[1].Points.All(z => z[1] == 75) && host.Engine.Active.Fans.All(f => f.Points.All(z => z[1] == 75)), np.Fans[0] + " / " + np.Fans[1] + " fans " + hw.Fan[0] + " " + hw.Fan[1]);
            hw.IsAdmin = false; G<Slider>(deck, "Core").Value = 30; Pump(1500); Check("asks for admin when needed", (string)G<Button>(deck, "BarA").Content == "Restart as administrator" && hw.Core == 0, bar.Text); w.Width = 980; w.Height = 660; lock (store) store.Rules["game:robloxplayerbeta.exe"] = "New profile"; Pump(700); Shot(w, "4-small-admin.png"); lock (store) store.Rules.Clear();
            list.SelectedIndex = 0; Pump(1500); Check("Off gives everything back", host.Engine.Active == null && hw.LaptopFans && hw.ModeNow == 0 && bar.Text.StartsWith("Off"), bar.Text); Shot(w, "5-off.png"); list.SelectedIndex = 1; Pump(1200);
            w.Close(); Check("closing the window leaves the program running", deck.View == null && !host.WindowOpen); host.Quit(); Check("quitting gives everything back", hw.LaptopFans && hw.ModeNow == 0 && hw.Plan.BoostAc == 0, hw.State());
        }

        static Deck Open(Host host) { var deck = new Deck(host); deck.Build(); var w = deck.View; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.Top = 0; w.ShowInTaskbar = false; w.ShowActivated = false; w.Show(); return deck; }

        static void NoFansWindow()
        {
            var d = Dir("nofanswindow"); var hw = new SimHardware(null) { Kind = FanKind.None, PowerMode = "mine", CpuLoad = 1, GpuLoad = 0.9 }; var store = new Store(d); store.FitTo(hw); var host = new Host(hw, store, d, false, false, Nobody()); host.Start(); var deck = Open(host); G<ListBox>(deck, "List").SelectedIndex = 2; Pump(1500);
            Check("no fan control: the temperature limit takes its place", !G<RadioButton>(deck, "TabFans").IsVisible && G<FrameworkElement>(deck, "HeatView").IsVisible && !G<FrameworkElement>(deck, "FanView").IsVisible && G<TextBlock>(deck, "ModeText").Text == "Windows power mode"); G<Slider>(deck, "CpuHeat").Value = 70; Pump(9000);
            Check("the slider works, and it says what it's doing", host.Engine.Active.CpuHeat == 70 && host.Engine.CpuCap > 0 && G<TextBlock>(deck, "HeatText").Text.StartsWith("Holding the CPU"), G<TextBlock>(deck, "HeatText").Text); Check("and it's saved", new Store(d).Find("Balanced").CpuHeat == 70); Shot(deck.View, "6-nofans.png"); deck.View.Close(); host.Quit(); Check("quitting gives it all back", hw.PowerMode == "mine" && hw.Plan.MaxAc == 0, hw.State());
        }

        static void SettingsWindow()
        {
            var d = Dir("settingswindow"); var hw = new SimHardware(null); var store = new Store(d); var sys = Crowd(store); var host = new Host(hw, store, d, false, false, sys); host.Start(); var deck = Open(host); Pump(5000); var bar = G<TextBlock>(deck, "BarText");
            Check("warns about programs that interfere", bar.Text.StartsWith("Armoury Crate, ASUS Optimization and G-Helper are running too"), bar.Text); Shot(deck.View, "7-rivals.png"); Click(G<Button>(deck, "BarB")); Pump(300); Check("Details opens the Settings page", G<FrameworkElement>(deck, "SettingsView").IsVisible && !G<FrameworkElement>(deck, "MainView").IsVisible && G<StackPanel>(deck, "Others").Children.Count == 3); Shot(deck.View, "8-settings.png");
            Click(G<Button>(deck, "ClearAll")); Pump(1000); Check("one click closes them all", sys.Open.Count == 0 && !sys.ServiceRuns("ArmouryCrateService") && G<TextBlock>(deck, "ClearText").Text == "They're closed." && !G<Button>(deck, "ClearAll").IsVisible, G<TextBlock>(deck, "ClearText").Text); Click(G<Button>(deck, "RestoreServices")); Pump(1000); Check("and the services can come back", sys.ServiceRuns("ArmouryCrateService") && !G<Button>(deck, "RestoreServices").IsVisible);
            var auto = G<CheckBox>(deck, "AutoClose"); auto.IsChecked = true; Click(auto); Pump(1000); Check("the switch is saved", new Store(d).Options.ContainsKey("autoclose")); Click(G<Button>(deck, "CloseSettings")); sys.Open.Add("ghelper.exe"); Pump(4500); Check("nothing is closed while TuneDeck is off", sys.Open.Contains("ghelper.exe")); G<ListBox>(deck, "List").SelectedIndex = 1; Pump(5000); Check("with a profile on, it closes them by itself, but not the services", !sys.Open.Contains("ghelper.exe") && sys.ServiceRuns("ArmouryCrateService"));
            G<RadioButton>(deck, "TabHeat").IsChecked = true; Pump(200); Check("laptops with fan control get the temperature limit too", G<FrameworkElement>(deck, "HeatView").IsVisible && !G<CheckBox>(deck, "OwnFans").IsVisible); deck.View.Close(); host.Quit();
        }

        // Random clicks all over the window, while profiles also change from outside
        static void MonkeyWindow()
        {
            var d = Dir("monkey"); var hw = new SimHardware(null); var store = new Store(d); var sys = Crowd(store); var host = new Host(hw, store, d, false, false, sys); host.Start(); var deck = Open(host); string bad = null; int clicks = 0; var r = new Random(7);
            DispatcherUnhandledExceptionEventHandler catcher = delegate(object s, DispatcherUnhandledExceptionEventArgs e) { bad = bad ?? e.Exception.ToString(); e.Handled = true; }; deck.View.Dispatcher.UnhandledException += catcher;
            string[] buttons = { "New", "Copy", "PreQuiet", "PreNormal", "PreCool", "BarA", "BarB", "OpenSettings", "CloseSettings", "ClearAll", "RestoreServices" }, checks = { "OwnFans", "BothFans", "OnAc", "OnBattery", "AutoClose" }, sliders = { "MaxMhz", "Core", "Mem", "Limit", "CpuHeat", "GpuHeat" }, segs = { "ModeSeg", "BoostSeg", "EppSeg" };
            for (int n = 0; n < 420 && bad == null; n++, clicks++)
            {
                try
                {
                    switch (r.Next(9))
                    {
                        case 0: var b = G<Button>(deck, buttons[r.Next(buttons.Length)]); if (b.IsEnabled && b.IsVisible && store.Profiles.Count < 12) Click(b); break;
                        case 1: var c = G<CheckBox>(deck, checks[r.Next(checks.Length)]); if (c.IsEnabled) { c.IsChecked = c.IsChecked != true; Click(c); } break;
                        case 2: case 3: var l = G<Slider>(deck, sliders[r.Next(sliders.Length)]); if (l.IsEnabled) l.Value = l.Minimum + r.NextDouble() * (l.Maximum - l.Minimum); break;
                        case 4: var g = G<UniformGrid>(deck, segs[r.Next(segs.Length)]); if (g.IsEnabled) ((RadioButton)g.Children[r.Next(g.Children.Count)]).IsChecked = true; break;
                        case 5: var list = G<ListBox>(deck, "List"); list.SelectedIndex = r.Next(list.Items.Count); break;
                        case 6: var t = G<TextBox>(deck, "Title"); t.Text = "P" + r.Next(6) + (r.Next(5) == 0 ? "[=\"" : ""); t.RaiseEvent(new System.Windows.Input.KeyboardFocusChangedEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, 0, t, null) { RoutedEvent = System.Windows.Input.Keyboard.LostKeyboardFocusEvent }); break;
                        case 7: if (r.Next(3) == 0) host.Off(); else host.Turn(store.Profiles[r.Next(store.Profiles.Count)]); break;
                        default: hw.CpuLoad = r.NextDouble(); hw.GpuLoad = r.NextDouble(); hw.Battery = r.Next(2) == 0; hw.IsAdmin = r.Next(5) > 0; if (r.Next(6) == 0) sys.Open.Add("ghelper.exe"); break;
                    }
                    Pump(r.Next(4) == 0 ? 160 : 25);
                }
                catch (Exception e) { bad = e.ToString(); }
            }
            Pump(1500); Check(clicks + " random clicks in the window: no crash", bad == null, bad); hw.IsAdmin = true; Check("no profile got lost or doubled", store.Profiles.Select(p => p.Name).Distinct().Count() == store.Profiles.Count && store.Profiles.Count >= 3); var on = host.Engine.Active; string shown = G<TextBox>(deck, "Title").Text; Check("the window shows what is really on", shown == (on == null ? "Off" : on.Name), shown + " / " + (on == null ? "off" : on.Name));
            Check("no errors in the log", !File.Exists(store.PathOf("errors.log")), File.Exists(store.PathOf("errors.log")) ? File.ReadAllText(store.PathOf("errors.log")).Substring(0, 300) : ""); deck.View.Dispatcher.UnhandledException -= catcher; deck.View.Close(); host.Quit(); Check("and everything is put back at the end", hw.LaptopFans && hw.ModeNow == 0 && hw.Core == 0 && hw.Memory == 0 && hw.Limit == 0 && hw.Plan.ToString() == "0,0,33,50,0,0,33,50,0,0", hw.State());
        }

        static void SmallWindows()
        {
            var d = Dir("small"); var hw = new SimHardware(null); var store = new Store(d); var host = new Host(hw, store, d, false, false, Nobody()); host.Start(); var deck = Open(host); G<ListBox>(deck, "List").SelectedIndex = 2; Pump(1300); var w = deck.View; var page = G<ScrollViewer>(deck, "MainView");
            foreach (var size in new[] { new[] { 1280, 672, 150 }, new[] { 1097, 570, 175 }, new[] { 960, 492, 200 } })
            {
                w.Width = size[0]; w.Height = size[1]; Pump(250); var root0 = (FrameworkElement)w.Content; bool ok = true; string which = "";
                foreach (var n in new[] { "List", "New", "OpenSettings", "AtStart", "Title", "Bar", "CpuBig", "FanBig", "Tabs", "OwnFans", "ChartHost", "PreCool", "ModeSeg", "OnAc", "Games" }) { var c = G<FrameworkElement>(deck, n); var at = c.TransformToAncestor(root0).TransformBounds(new Rect(0, 0, c.ActualWidth, c.ActualHeight)); double floor = c.IsDescendantOf(page) ? at.Bottom - page.ScrollableHeight : at.Bottom; if (c.ActualHeight < 8 || at.Right > root0.ActualWidth + 1 || floor > root0.ActualHeight + 1) { ok = false; which += n + " "; } }
                var apart = new[] { "Tabs", "EditCpu", "EditGpu", "OwnFans", "BothFans", "ChartHost", "CurveHint", "PreQuiet", "PreCool" }.Select(n => new { n, c = G<FrameworkElement>(deck, n) }).Select(z => new { z.n, box = z.c.TransformToAncestor(root0).TransformBounds(new Rect(0.5, 0.5, Math.Max(0, z.c.ActualWidth - 1), Math.Max(0, z.c.ActualHeight - 1))) }).ToArray();
                foreach (var one in apart) foreach (var two in apart) if (string.CompareOrdinal(one.n, two.n) < 0 && one.box.IntersectsWith(two.box)) { ok = false; which += one.n + " covers " + two.n + " "; }
                double chart = G<FrameworkElement>(deck, "ChartHost").ActualHeight; Check("a 1920x1080 screen at " + size[2] + "%: everything fits, chart " + Math.Round(chart) + " high", ok && chart >= 120, which + chart); Shot(w, "small-" + size[2] + ".png");
            }
            w.Close(); host.Quit();
        }

        static WeakReference opened; static void OpenAndClose(Host h, Deck deck) { deck.Build(); var w = deck.View; w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.ShowInTaskbar = false; w.ShowActivated = false; w.Show(); Pump(120); w.Close(); opened = new WeakReference(w); }
        static void WindowLeak()
        {
            var d = Dir("leak"); var hw = new SimHardware(null); var store = new Store(d); var host = new Host(hw, store, d, false, false, Nobody()); host.Start(); var deck = new Deck(host); for (int i = 0; i < 4; i++) OpenAndClose(host, deck); Func<long> used = delegate { for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Pump(30); } return GC.GetTotalMemory(true); };
            long before = used(); int handles = System.Diagnostics.Process.GetCurrentProcess().HandleCount; for (int i = 0; i < 20; i++) OpenAndClose(host, deck); long after = used(); int more = System.Diagnostics.Process.GetCurrentProcess().HandleCount - handles; Check("opening the window 20 more times leaks nothing", after - before < 1500000 && more < 60, (after - before) / 1024 + " KB, " + more + " handles, last window still there: " + opened.IsAlive); host.Quit();
        }

        // "test.exe <folder> mouse": real clicks on the percentages, so the mouse pointer moves by itself for a few seconds
        [System.Runtime.InteropServices.DllImport("user32")] static extern bool SetCursorPos(int x, int y);
        [System.Runtime.InteropServices.DllImport("user32")] static extern bool GetCursorPos(out System.Drawing.Point p);
        [System.Runtime.InteropServices.DllImport("user32")] static extern void mouse_event(uint what, int x, int y, uint data, IntPtr extra);
        [System.Runtime.InteropServices.DllImport("user32")] static extern IntPtr WindowFromPoint(System.Drawing.Point p);
        [System.Runtime.InteropServices.DllImport("user32")] static extern bool GetLastInputInfo(uint[] info);
        static void MouseTest()
        {
            var d = Dir("mouse"); var hw = new SimHardware(null); var store = new Store(d); var host = new Host(hw, store, d, false, false, Nobody()); host.Start(); var deck = Open(host); var w = deck.View; w.Left = 60; w.Top = 40; w.Topmost = true; G<ListBox>(deck, "List").SelectedIndex = 2; Pump(1200);
            Func<bool> calm = delegate { var i = new uint[] { 8, 0 }; return GetLastInputInfo(i) && unchecked((uint)Environment.TickCount - i[1]) > 2500; }; for (int i = 0; i < 400 && !calm(); i++) Pump(200);
            System.Drawing.Point was; GetCursorPos(out was); var chart = (CurveView)G<Border>(deck, "ChartHost").Child; IntPtr mine = new System.Windows.Interop.WindowInteropHelper(w).Handle; var p = store.Find("Balanced");
            Check("nothing is set before the first click", p.Fans[0].ToString() == "40:20,55:30,65:42,75:58,85:80,92:100", p.Fans[0]);
            try
            {
                foreach (int percent in new[] { 75, 25, 100, 0 })
                {
                    var at = chart.PointToScreen(new Point(22, 12 + (100 - percent) / 100.0 * (chart.ActualHeight - 40))); System.Drawing.Point real = new System.Drawing.Point(); bool there = false;
                    for (int tries = 0; tries < 40 && !there; tries++) { for (int i = 0; i < 100 && tries > 0 && !calm(); i++) Pump(100); SetCursorPos((int)at.X, (int)at.Y); Pump(200); GetCursorPos(out real); there = real.X == (int)at.X && real.Y == (int)at.Y && WindowFromPoint(real) == mine; }      // someone may be using the mouse: never click anywhere else
                    if (!there) { Check("(the mouse was free)", false); return; } if (percent == 75) { Shot(w, "9-percent.png"); GetCursorPos(out real); if (real.X != (int)at.X) SetCursorPos((int)at.X, (int)at.Y); Pump(60); }
                    mouse_event(2, 0, 0, 0, IntPtr.Zero); Pump(60); mouse_event(4, 0, 0, 0, IntPtr.Zero); Pump(1300); double need = percent; Check("a real click on " + percent + "%", p.Fans.All(f => f.Points.All(z => z[1] == percent)), p.Fans[0] + " / " + p.Fans[1]); if (percent == 75) { for (int i = 0; i < 40 && Math.Abs(hw.Fan[0] - need) > 1; i++) Pump(250); Check("and the fans go there", Math.Abs(hw.Fan[0] - need) <= 1 && Math.Abs(hw.Fan[1] - need) <= 1, hw.Fan[0] + " " + hw.Fan[1]); }
                }
            }
            finally { SetCursorPos(was.X, was.Y); w.Close(); host.Quit(); }
        }
    }
}
