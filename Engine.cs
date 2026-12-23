// TuneDeck - profiles, fan curves and the safety rules. Works on any IHardware, so it can be tested on a simulated laptop.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TuneDeck
{
    static class Disk
    {
        // Written fully to disk first and swapped in afterwards, so a power cut leaves the old file or the new one, never half of one
        public static void Write(string file, IEnumerable<string> lines, bool keepOld = false)      // keepOld: the version before stays next to it as .bak
        {
            string tmp = file + ".new"; var b = System.Text.Encoding.UTF8.GetBytes(string.Join(Environment.NewLine, lines) + Environment.NewLine);
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write)) { f.Write(b, 0, b.Length); f.Flush(true); }
            if (File.Exists(file)) File.Replace(tmp, file, keepOld ? file + ".bak" : null); else File.Move(tmp, file);
        }
    }

    static class Limits
    {
        public const int GpuCore = 250, GpuMemory = 500, GpuLimitMin = 600, KeepSeconds = 15, HeatMin = 55, CpuHeatMax = 95, GpuHeatMax = 87;
        public const int GpuTooHot = 90;                       // GPU goes back to its original clocks
        // The slowest the fans may go at a temperature, whatever the curve says
        public static readonly Curve Floor = Curve.Parse("70:0,75:25,80:45,85:60,90:80,95:100");
    }

    // Fan speed (%) by temperature: straight lines between points, never going down as it gets hotter
    sealed class Curve
    {
        public readonly List<int[]> Points = new List<int[]>();          // { temperature, percent }
        public static Curve Parse(string s)
        {
            var c = new Curve();
            foreach (var p in (s ?? "").Split(','))
            {
                var v = p.Split(':'); int t, f;
                if (v.Length == 2 && int.TryParse(v[0], out t) && int.TryParse(v[1], out f)) c.Points.Add(new[] { Clip(t, 20, 100), Clip(f, 0, 100) });
            }
            c.Tidy(); return c.Points.Count >= 2 ? c : null;
        }
        static int Clip(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }
        public void Tidy()
        {
            var sorted = Points.OrderBy(p => p[0]).ThenBy(p => p[1]).ToList(); Points.Clear(); int most = 0;
            foreach (var p in sorted) { while (Points.Count > 0 && p[0] - Points[Points.Count - 1][0] < 2) Points.RemoveAt(Points.Count - 1); most = Math.Max(most, p[1]); Points.Add(new[] { p[0], most }); }
        }
        public double At(double t)
        {
            if (t <= Points[0][0]) return Points[0][1];
            for (int i = 1; i < Points.Count; i++)
                if (t <= Points[i][0]) { double a = Points[i - 1][0], b = Points[i][0]; return Points[i - 1][1] + (Points[i][1] - Points[i - 1][1]) * (t - a) / (b - a); }
            return Points[Points.Count - 1][1];
        }
        public double Safe(double t) { return Math.Max(At(t), Limits.Floor.At(t)); }
        // laptops that take a whole curve want 8 temperatures, then 8 speeds
        public byte[] ToEight() { var b = new byte[16]; for (int i = 0; i < 8; i++) { int t = 30 + i * 10; if (i == 7) t = 95; b[i] = (byte)t; b[i + 8] = (byte)Math.Round(Safe(t)); } return b; }
        public void Move(int i, int t, int f)                    // neighbours are pushed along, so the line never goes down
        {
            int lo = i == 0 ? 30 : Points[i - 1][0] + 2, hi = i == Points.Count - 1 ? 100 : Points[i + 1][0] - 2;
            Points[i][0] = Clip(t, Math.Min(lo, hi), hi); Points[i][1] = f = Clip(f, 0, 100);
            for (int k = 0; k < Points.Count; k++) { if (k < i) Points[k][1] = Math.Min(Points[k][1], f); else Points[k][1] = Math.Max(Points[k][1], f); }
        }
        public int Add(int t)                                    // returns the new point, or -1 if there's no room
        {
            t = Clip(t, 30, 100); if (Points.Count >= 10 || Points.Any(p => Math.Abs(p[0] - t) < 2)) return -1;
            int at = Points.Count(p => p[0] < t); Points.Insert(at, new[] { t, (int)Math.Round(At(t)) }); return at;
        }
        public bool Remove(int i) { if (Points.Count <= 2 || i < 0 || i >= Points.Count) return false; Points.RemoveAt(i); return true; }
        public Curve Copy() { return Parse(ToString()); }
        public override string ToString() { return string.Join(",", Points.Select(p => p[0] + ":" + p[1])); }
    }

    sealed class Profile
    {
        public string Name = "New profile";
        public int Mode, Boost = -1, Epp = -1, MaxMhz;                              // -1 = leave alone; MaxMhz and GpuLimit: 0 = no limit
        public int GpuCore, GpuMemory, GpuLimit;
        public int CpuHeat, GpuHeat;                                               // stay under this many degrees by slowing down; 0 = no such limit
        public bool OwnFans, BothFans;                                             // BothFans: both fans follow whichever chip needs more
        public Curve[] Fans = { Curve.Parse("40:20,55:30,65:42,75:58,85:80,92:100"), Curve.Parse("40:20,55:30,65:45,75:65,83:90,88:100") };
        public string Kept = "";                                                   // the GPU settings the user has confirmed

        public bool TouchesGpu { get { return GpuCore != 0 || GpuMemory != 0 || GpuLimit != 0; } }
        public string GpuKey { get { return GpuCore + "/" + GpuMemory + "/" + GpuLimit; } }
        public bool Overclocks { get { return GpuCore > 0 || GpuMemory > 0; } }     // lower clocks and a speed limit can't make a GPU unstable
        public bool NeedsConfirming { get { return Overclocks && Kept != GpuKey; } }
        public void RevertGpu()                                                     // back to the last overclock the user kept, or to none
        {
            var v = Kept.Split('/'); int a, b, c;
            if (v.Length == 3 && int.TryParse(v[0], out a) && int.TryParse(v[1], out b) && int.TryParse(v[2], out c) && Math.Abs(a) <= Limits.GpuCore && Math.Abs(b) <= Limits.GpuMemory && c >= 0 && c <= 4000) { GpuCore = a; GpuMemory = b; GpuLimit = c; } else NoOverclock();
        }
        public void NoOverclock() { GpuCore = Math.Min(0, GpuCore); GpuMemory = Math.Min(0, GpuMemory); Kept = ""; }
        public Profile Copy() { var p = FromLines(ToLines().Skip(1)); p.Name = Name; return p; }

        public IEnumerable<string> ToLines()
        {
            yield return "[" + Name + "]";
            yield return "mode=" + Mode; yield return "boost=" + Boost; yield return "epp=" + Epp; yield return "maxmhz=" + MaxMhz;
            yield return "gpucore=" + GpuCore; yield return "gpumemory=" + GpuMemory; yield return "gpulimit=" + GpuLimit; yield return "kept=" + Kept;
            yield return "cpuheat=" + CpuHeat; yield return "gpuheat=" + GpuHeat; yield return "ownfans=" + (OwnFans ? 1 : 0); yield return "bothfans=" + (BothFans ? 1 : 0); yield return "cpufan=" + Fans[0]; yield return "gpufan=" + Fans[1];
        }
        public static Profile FromLines(IEnumerable<string> lines)
        {
            var d = new Dictionary<string, string>(); foreach (var l in lines) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1); }
            Func<string, int, int, int, int> n = delegate(string k, int def, int lo, int hi) { string s; int v; return d.TryGetValue(k, out s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= lo && v <= hi ? v : def; };
            var p = new Profile { Mode = n("mode", 0, 0, 2), Boost = n("boost", -1, -1, 4), Epp = n("epp", -1, -1, 100), MaxMhz = n("maxmhz", 0, 0, 7000), GpuCore = n("gpucore", 0, -Limits.GpuCore, Limits.GpuCore), GpuMemory = n("gpumemory", 0, -Limits.GpuMemory, Limits.GpuMemory), GpuLimit = n("gpulimit", 0, 0, 4000), CpuHeat = n("cpuheat", 0, Limits.HeatMin, Limits.CpuHeatMax), GpuHeat = n("gpuheat", 0, Limits.HeatMin, Limits.GpuHeatMax), OwnFans = n("ownfans", 0, 0, 1) == 1, BothFans = n("bothfans", 0, 0, 1) == 1 };
            if (p.GpuLimit > 0 && p.GpuLimit < Limits.GpuLimitMin) p.GpuLimit = 0;
            string t; if (d.TryGetValue("kept", out t)) p.Kept = t;
            for (int i = 0; i < 2; i++) if (d.TryGetValue(i == 0 ? "cpufan" : "gpufan", out t)) { var c = Curve.Parse(t); if (c != null) p.Fans[i] = c; }
            return p;
        }
    }

    // profiles.ini, rules and the "original settings" snapshot, all next to the program
    sealed class Store
    {
        readonly string folder; public readonly List<Profile> Profiles = new List<Profile>(); public readonly Dictionary<string, string> Rules = new Dictionary<string, string>();       // "ac", "battery", "game:name.exe", and "last" (the one the user picked) -> profile name
        public readonly Dictionary<string, string> Options = new Dictionary<string, string>();       // switches from the Settings page
        public bool FirstRun;
        public Store(string folder) { this.folder = folder; Load(); }
        public string PathOf(string f) { return Path.Combine(folder, f); }

        void Load()
        {
            string main = PathOf("profiles.ini"); Load(main); if (Profiles.Count > 0) return;
            Rules.Clear(); Options.Clear(); bool damaged = File.Exists(main) && new FileInfo(main).Length > 0;
            if (damaged) try { File.Copy(main, PathOf("profiles-damaged.ini"), true); } catch (IOException) { } catch (UnauthorizedAccessException) { }      // the next save would overwrite it
            Load(main + ".bak"); if (Profiles.Count > 0) return;
            FirstRun = true;
            Rules.Clear(); Options.Clear();
            Profiles.Add(new Profile { Name = "Quiet", Mode = 2, Boost = 0, Epp = 70, OwnFans = true, BothFans = true, Fans = new[] { Curve.Parse("45:0,55:18,65:28,75:42,85:65,92:100"), Curve.Parse("45:0,55:18,65:30,75:48,83:75,88:100") } });
            Profiles.Add(new Profile { Name = "Balanced", Mode = 0, Boost = 4, Epp = 33, OwnFans = true, BothFans = true });
            Profiles.Add(new Profile { Name = "Performance", Mode = 1, Boost = 2, Epp = 10, OwnFans = true, BothFans = true, Fans = new[] { Curve.Parse("40:35,55:50,65:65,75:82,83:100"), Curve.Parse("40:35,55:50,65:68,75:88,80:100") } });
        }
        void Load(string file)
        {
            string[] lines; try { lines = File.ReadAllLines(file); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
            string name = null; var part = new List<string>();
            Action done = delegate
            {
                if (name == "rules" || name == "options") foreach (var l in part) { int i = l.IndexOf('='); if (i > 0) (name == "rules" ? Rules : Options)[l.Substring(0, i)] = l.Substring(i + 1); }
                else if (!string.IsNullOrWhiteSpace(name)) { var p = Profile.FromLines(part); if (name.Length > 28) name = name.Substring(0, 28); p.Name = name; for (int i = 2; Find(p.Name) != null; i++) p.Name = name + " " + i; Profiles.Add(p); }
                part.Clear();
            };
            foreach (var l in lines) if (l.StartsWith("[") && l.EndsWith("]")) { done(); name = l.Substring(1, l.Length - 2); } else part.Add(l);
            done();
        }
        public void Save()
        {
            var all = new List<string>(); foreach (var p in Profiles) all.AddRange(p.ToLines());
            all.Add("[rules]"); all.AddRange(Rules.Select(r => r.Key + "=" + r.Value)); all.Add("[options]"); all.AddRange(Options.Select(o => o.Key + "=" + o.Value));
            Disk.Write(PathOf("profiles.ini"), all, true);
        }
        // The starting profiles for a laptop whose fans can't be controlled: a temperature limit instead of fan curves
        public void FitTo(IHardware hw)
        {
            if (!FirstRun || hw.Fans != FanKind.None) return;
            foreach (var p in Profiles) p.OwnFans = false; Profiles[0].CpuHeat = 72; Profiles[1].CpuHeat = 85;
        }
        public Profile Find(string name) { return Profiles.FirstOrDefault(p => p.Name == name); }
    }

    // Keeps a chip under a temperature by lowering its top speed step by step, and gives the speed back as soon as there is room
    sealed class HeatLimit
    {
        readonly int lowest, step, most; double avg = -1, wait = 100; int peak;
        public int Cap { get; private set; }                          // MHz, 0 = not slowing anything down
        public HeatLimit(int lowest, int step, int most) { this.lowest = lowest; this.step = step; this.most = most; }
        public void Reset() { Cap = 0; avg = -1; wait = 100; }

        public bool Step(double seconds, int temp, int target, Func<int> speedNow)     // true = Cap changed
        {
            if (target <= 0) { bool was = Cap > 0; Reset(); return was; }
            if (temp < 0) return false;                               // no reading: hold still
            avg = avg < 0 ? temp : avg + (temp - avg) * (1 - Math.Exp(-seconds / 3)); wait += seconds; double over = avg - target;
            if (over > 0.5 && wait >= 3)
            {
                int now = Cap; if (now == 0) { now = speedNow(); if (now <= 0) return false; peak = Math.Max(peak, now); }
                int next = Math.Max(lowest, now - Math.Max(step, Math.Min(most, (int)(over * step / 2.5) / step * step))); if (next >= now && Cap != 0) return false;
                Cap = next; wait = 0; return true;
            }
            if (over < -2 && Cap > 0 && wait >= 6) { Cap += over < -8 ? 3 * step : step; if (Cap > peak) Cap = 0; wait = 0; return true; }
            return false;
        }
    }

    sealed class FanState { public double Level = -1; public int Held = -1, Sent = -1; public double SinceSent = 1000; }

    sealed class Engine
    {
        readonly IHardware hw; readonly Store store; readonly object gate = new object(); readonly FanState[] fans = { new FanState(), new FanState() };
        string usedCpu, usedGpu, oPower; int usedMode; readonly HeatLimit cpuHeat = new HeatLimit(1200, 100, 400), gpuHeat = new HeatLimit(900, 30, 150); bool ourFans, gpuOk, gpuAllowed, gpuSlept; double keepLeft; int noSensor, hotGpu; readonly int[] refused = new int[2]; double planCheck, pausedFor; bool paused, originalKnown; int oCore, oMemory; bool oGpu; CpuPower oCpu;
        public Profile Active { get; private set; }                                // null = the laptop is in charge
        public bool Waiting { get { return keepLeft > 0; } }
        public int WaitLeft { get { return (int)Math.Ceiling(keepLeft); } }
        public string Message = ""; public bool Warning;                           // the latest thing worth telling the user
        public bool GpuHeldBack { get { return Active != null && Active.NeedsConfirming && hw.Admin && !gpuAllowed; } }       // on, but waiting for the user to say yes to its GPU clocks
        public bool LastEndedBadly; public int CpuTemp = -1, GpuTemp = -1;
        public int CpuCap { get { return cpuHeat.Cap; } }
        public int GpuCap { get { return gpuHeat.Cap; } }                          // MHz the temperature limit holds them at right now, 0 = not needed
        public Func<bool, bool> OnControl = delegate { return true; };             // true when TuneDeck takes over (answer false to stop it), false when it lets go

        public Engine(IHardware hw, Store store)
        {
            this.hw = hw; this.store = store;
            LastEndedBadly = File.Exists(store.PathOf("in-control.flag")) && !Clean(store) || File.Exists(store.PathOf("ended-badly.flag"));
            if (File.Exists(store.PathOf("in-control.flag"))) LoadOriginal();      // never put back after a crash, so the saved values are the real original
        }

        public int FanLevel(int i) { return Active != null && Active.OwnFans && hw.Fans == FanKind.Speed ? (int)Math.Round(fans[i].Level) : -1; }
        void Say(string s, bool warn) { Message = s; Warning = warn; }

        // ---------- the original settings ----------
        void RememberOriginal()
        {
            if (originalKnown) return;
            oCpu = hw.ReadCpu(); oPower = hw.ReadPowerMode(); oGpu = false; originalKnown = true; SaveOriginal();
        }
        void SaveOriginal()                             // the GPU is only in here once TuneDeck is about to change it
        {
            Disk.Write(store.PathOf("original.ini"), new[] { "cpu=" + oCpu, "plan=" + oCpu.Plan, "gpu=" + (oGpu ? oCore + "," + oMemory : ""), "power=" + oPower });
        }
        void LoadOriginal()
        {
            try
            {
                var d = File.ReadAllLines(store.PathOf("original.ini")).Select(l => l.Split(new[] { '=' }, 2)).ToDictionary(x => x[0], x => x[1]);
                oCpu = CpuPower.Parse(d["cpu"]); var g = d["gpu"].Split(','); oGpu = g.Length == 2; if (oGpu) { oCore = int.Parse(g[0]); oMemory = int.Parse(g[1]); }
                originalKnown = oCpu != null; string pm; oPower = d.TryGetValue("power", out pm) && pm != "" ? pm : null; if (originalKnown && d.TryGetValue("plan", out pm) && pm != "") oCpu.Plan = pm;
            }
            catch (Exception) { originalKnown = false; }
        }
        // Windows shutting down isn't a crash, even when there was no time to put everything back
        static bool Clean(Store store) { try { return File.ReadAllText(store.PathOf("in-control.flag")).Trim() == "clean"; } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } }
        public void ShuttingDown() { lock (gate) { if (Active == null) return; try { File.WriteAllText(store.PathOf("in-control.flag"), "clean"); } catch (IOException) { } Release("Windows is shutting down."); } }
        void Flag(bool on)                              // taking control without this mark would leave a crash unnoticed, so that fails loudly
        {
            string f = store.PathOf("in-control.flag"); if (on) { Disk.Write(f, new[] { DateTime.Now.ToString("s") }); return; }
            try { File.Delete(f); File.Delete(store.PathOf("ended-badly.flag")); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ---------- taking and giving back control ----------
        // Turns a profile on, or brings the one that is on up to date. Only what is different gets sent to the laptop, so the fans don't jump at every edit.
        public void Apply(Profile p, bool byHand)
        {
            lock (gate)
            {
                if (Active == null && !OnControl(true)) { Say("The safety helper couldn't start, so nothing was changed.", true); return; }
                if (Active == null)
                    try { RememberOriginal(); Flag(true); }
                    catch (Exception x) { if (!(x is IOException) && !(x is UnauthorizedAccessException)) throw; originalKnown = false; OnControl(false); Say("TuneDeck can't write in its own folder, so nothing was changed.", true); return; }
                bool confirm = p.NeedsConfirming && hw.Admin, same = Active != null && Active.Name == p.Name && Active.GpuKey == p.GpuKey, all = Active == null;
                double left = Waiting && same ? keepLeft : Limits.KeepSeconds;
                Active = p.Copy(); if (!same) hotGpu = 0;
                if (byHand && !p.Overclocks && p.Kept != "") Both(x => x.Kept = "");
                gpuAllowed = !p.NeedsConfirming || byHand; paused = false; List<string> problems; try { problems = Use(all); } catch (Exception x) { problems = new List<string> { "something went wrong: " + x.Message }; }
                keepLeft = confirm && byHand && gpuOk ? left : 0;
                if (p.NeedsConfirming && keepLeft <= 0) gpuAllowed = false;          // it didn't work now, so it must not come on later without the question
                if (problems.Count > 0) Say(p.Name + " is on, but " + string.Join("; ", problems), problems.Any(x => !x.Contains("administrator")));       // the window explains the administrator part itself
                else if (keepLeft > 0) Say("Keep these GPU settings?", false);
                else if (!gpuAllowed) Say(HeldBackText, hw.Admin);
                else Say(p.Name + " is on", false);
            }
        }
        // The running copy and the saved one. What goes to the laptop must never depend on whether the file could be saved.
        void Both(Action<Profile> change)
        {
            change(Active); lock (store) { var p = store.Find(Active.Name); if (p == null) return; change(p); try { store.Save(); } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidOperationException) { } }
        }
        public void Rename(string old, string to) { lock (gate) { if (Active != null && Active.Name == old) Active.Name = to; if (lastWant == old) lastWant = to; if (lastGame == old) lastGame = to; if (backTo == old) backTo = to; } }

        List<string> Use(bool all)
        {
            var p = Active; var bad = new List<string>();
            int mode = p.Mode; bool handBack = ourFans && !p.OwnFans, setMode = all || mode != usedMode || handBack;
            if (setMode) { usedMode = mode; if (!hw.SetMode(mode)) { bad.Add(hw.AsusModes ? "the laptop refused the ASUS mode" : "Windows refused the power mode"); if (handBack && hw.Fans == FanKind.Speed) { hw.SetFanSpeed(0, 100); hw.SetFanSpeed(1, 100); } } }
            if (all) usedCpu = null;
            if (!SendCpu()) bad.Add("Windows refused the CPU settings");
            if (all || GpuNow() != usedGpu) { string e = SendGpu(); if (e != null) bad.Add(e); }
            gpuOk = usedGpu == p.GpuKey;

            bool fresh = all || setMode || !ourFans;        // a new ASUS mode takes the fans back, so they are sent again
            if (fresh) { foreach (var f in fans) { f.Level = -1; f.Held = -1; f.Sent = -1; f.SinceSent = 1000; } noSensor = refused[0] = refused[1] = 0; }
            ourFans = p.OwnFans;
            if (p.OwnFans && hw.Fans == FanKind.Curve && !(hw.SetFanCurve(0, p.Fans[0]) & hw.SetFanCurve(1, p.Fans[1]))) { p.OwnFans = ourFans = false; hw.SetMode(mode); bad.Add("the laptop refused the fan curve"); }
            else if (hw.Fans == FanKind.None) p.OwnFans = ourFans = false;
            else if (p.OwnFans && hw.Fans == FanKind.Speed && fresh) { Fans(0, hw.CpuTemp(), hw.GpuTemp()); foreach (var f in fans) f.SinceSent = 27; }      // sent again 3 s later, in case the mode change was still settling
            return bad;
        }

        static int Lower(int a, int b) { return a == 0 ? b : b == 0 ? a : Math.Min(a, b); }         // of two limits, where 0 = none
        bool SendCpu()
        {
            var c = CpuPower.Same(Active.Boost, Active.Epp, Lower(Active.MaxMhz, cpuHeat.Cap)); c.Plan = oCpu.Plan;
            if (c.BoostAc < 0) { c.BoostAc = oCpu.BoostAc; c.BoostDc = oCpu.BoostDc; }
            if (c.EppAc < 0) { c.EppAc = oCpu.EppAc; c.EppDc = oCpu.EppDc; c.Epp1Ac = oCpu.Epp1Ac; c.Epp1Dc = oCpu.Epp1Dc; }
            if (c.ToString() == usedCpu) return true;
            bool ok = hw.WriteCpu(c); usedCpu = ok ? c.ToString() : null; return ok;
        }
        // Windows, or another program, switched to a different power plan: tidy up the old one and carry on in the new one
        void FollowPlan()
        {
            string now = hw.PlanNow(); if (now == null || oCpu.Plan == null || now == oCpu.Plan) return;
            hw.WriteCpu(oCpu); oCpu = hw.ReadCpu(); try { SaveOriginal(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            usedCpu = null; SendCpu();
        }

        // What the GPU should get now: an overclock only once it's allowed, lower clocks and the limit always. "normal" = nothing
        int CoreNow { get { return gpuAllowed ? Active.GpuCore : Math.Min(0, Active.GpuCore); } }
        int MemoryNow { get { return gpuAllowed ? Active.GpuMemory : Math.Min(0, Active.GpuMemory); } }
        string GpuNow() { return CoreNow == 0 && MemoryNow == 0 && Active.GpuLimit == 0 ? "normal" : CoreNow + "/" + MemoryNow + "/" + Active.GpuLimit; }
        string SendGpu()                                        // null = fine
        {
            string want = GpuNow(); bool own = want != "normal"; usedGpu = null; if (!own && !oGpu && gpuHeat.Cap == 0) { usedGpu = want; return null; }
            if (!oGpu) { oGpu = hw.HasNvidia && hw.ReadGpu(out oCore, out oMemory); if (!oGpu) return "the NVIDIA GPU doesn't answer"; SaveOriginal(); }
            string e = hw.WriteGpu(own ? CoreNow : oCore, own ? MemoryNow : oMemory) ?? hw.WriteGpuLimit(Lower(Active.GpuLimit, gpuHeat.Cap));
            if (e == null) { usedGpu = want; return null; }
            if (own && hw.Admin) { hw.WriteGpu(oCore, oMemory); hw.WriteGpuLimit(gpuHeat.Cap); }          // half of it may have worked: don't leave that on
            return own || hw.Admin ? e : null;
        }

        public void Confirm()
        {
            lock (gate)
            {
                if (keepLeft <= 0 || Active == null) return;
                keepLeft = 0; string key = Active.GpuKey; Both(x => { if (x.GpuKey == key) x.Kept = key; });
                Say(Active.Name + " is on, GPU settings kept", false);
            }
        }

        // only the GPU clocks go back; the rest of the profile stays on
        public void Undo(string why, bool warn)
        {
            lock (gate) { if (Active == null) return; keepLeft = 0; Both(x => x.RevertGpu()); gpuAllowed = true; Use(false); Say(why, warn); }
        }

        // everything goes back to how it was before TuneDeck took over
        public void Release(string why)
        {
            lock (gate)
            {
                keepLeft = 0; ourFans = gpuSlept = false; cpuHeat.Reset(); gpuHeat.Reset(); usedCpu = usedGpu = null; paused = false; bool had = Active != null; Active = null;
                if (!originalKnown) return;
                bool ok = GiveBack(hw, oPower, oCpu, oGpu, oCore, oMemory);
                if (ok) { Flag(false); originalKnown = oGpu = false; Say(why, false); } else Say(why + " Some settings could not be put back. TuneDeck tries again when it closes.", true);
                if (had && ok) OnControl(false);          // otherwise the helper stays, and tries again when TuneDeck closes
            }
        }

        static bool GiveBack(IHardware hw, string power, CpuPower cpu, bool gpu, int core, int memory)
        {
            bool fansOk = hw.AsusModes ? hw.SetMode(0) : power == null || hw.WritePowerMode(power);
            if (!fansOk && hw.Fans == FanKind.Speed) { hw.SetFanSpeed(0, 100); hw.SetFanSpeed(1, 100); }        // loud beats hot
            bool ok = fansOk & hw.WriteCpu(cpu);
            if (gpu) { string a = hw.WriteGpu(core, memory), b = hw.WriteGpuLimit(0); ok &= a == null && b == null; }
            return ok;
        }

        // run by the guard process when TuneDeck itself died
        public static void Rescue(IHardware hw, Store store)
        {
            if (!File.Exists(store.PathOf("in-control.flag"))) return;
            bool clean = Clean(store); var e = new Engine(hw, store); e.Release("");
            if (!clean) try { File.WriteAllText(store.PathOf("ended-badly.flag"), DateTime.Now.ToString("s")); } catch (IOException) { }
        }
        public string HeldBackText { get { return Active == null ? "" : Active.Name + " is on without its GPU clocks, " + (LastEndedBadly ? "because the laptop or TuneDeck was cut off last time." : "because you haven't kept them yet."); } }
        // Overclocked GPU clocks can be why a laptop froze, so after a bad end every profile has to be asked about them again. Fans and CPU settings are fine to use.
        public void Distrust() { lock (store) { bool any = false; foreach (var p in store.Profiles) if (p.Kept != "") { p.Kept = ""; any = true; } if (any) store.Save(); } }
        public void ClearMarks() { try { File.Delete(store.PathOf("ended-badly.flag")); if (!originalKnown) File.Delete(store.PathOf("in-control.flag")); } catch (IOException) { } }

        // ---------- sleep ----------
        // While the laptop sleeps nobody follows the curve, and the fans would stay at their last speed. So the laptop gets them until it wakes up.
        public void Sleeping()
        {
            if (!System.Threading.Monitor.TryEnter(gate, 1500)) return;
            try { if (Active == null || !ourFans || paused) return; paused = hw.SetMode(Active.Mode); pausedFor = 0; } finally { System.Threading.Monitor.Exit(gate); }
        }
        public void AwakeAgain() { lock (gate) { paused = false; foreach (var f in fans) f.Sent = -1; Reapply(); } }

        // ---------- called every second or two ----------
        public void Tick(double seconds)
        {
            lock (gate)
            {
                CpuTemp = hw.CpuTemp(); GpuTemp = hw.GpuTemp();
                if (Active == null) return;
                if (keepLeft > 0 && (keepLeft -= seconds) <= 0) Undo("The new GPU settings weren't kept, so they were undone.", true);
                if (GpuTemp >= Limits.GpuTooHot && gpuAllowed && Active.Overclocks) { if (++hotGpu >= 3) { hotGpu = 0; keepLeft = 0; Both(x => x.NoOverclock()); Use(false); Say("The GPU reached " + GpuTemp + "\u00B0C, so its overclock was removed.", true); } } else hotGpu = 0;
                bool asleep = hw.GpuAsleep; if (gpuSlept && !asleep && usedGpu != "normal") SendGpu();      // in case its clocks were lost while it slept
                gpuSlept = asleep; if ((planCheck += seconds) >= 4) { planCheck = 0; FollowPlan(); }
                if (cpuHeat.Step(seconds, CpuTemp, Active.CpuHeat, delegate { int use, mhz; hw.CpuLive(out use, out mhz); return mhz; })) SendCpu();
                if (hw.Admin && !asleep && gpuHeat.Step(seconds, GpuTemp, Active.GpuHeat, hw.GpuClock)) SendGpu();
                if (paused) { if ((pausedFor += seconds) > 40) AwakeAgain(); }                             // awake, but Windows never said so
                else if (Active.OwnFans && hw.Fans == FanKind.Speed) Fans(seconds, CpuTemp, GpuTemp);
            }
        }

        void Fans(double seconds, int cpu, int gpu)
        {
            var temp = new[] { cpu, gpu };
            if (temp[0] < 0 && temp[1] < 0) { if (++noSensor >= 10) { Release("The temperature sensors stopped answering, so the laptop is controlling the fans again."); Warning = true; return; } if (noSensor < 3) return; }
            else noSensor = 0;
            var want = new double[2];
            for (int i = 0; i < 2; i++)
            {
                var f = fans[i]; int t = temp[i] >= 0 ? temp[i] : temp[1 - i];
                if (t < 0) { want[i] = 100; continue; }
                // follow rises at once, but ignore dips of less than 3 degrees, so the fans don't hunt up and down
                if (f.Held < 0 || t > f.Held) f.Held = t; else if (t < f.Held - 3) f.Held = t + 3;
                want[i] = Active.Fans[i].Safe(f.Held);
            }
            if (Active.BothFans) want[0] = want[1] = Math.Max(want[0], want[1]);
            for (int i = 0; i < 2; i++)
            {
                var f = fans[i];
                if (f.Level < 0 || seconds <= 0) f.Level = want[i];
                else if (want[i] > f.Level) f.Level = want[i] >= 80 ? want[i] : Math.Min(want[i], f.Level + 8 * seconds);
                else f.Level = Math.Max(want[i], f.Level - 2 * seconds);
                int now = (int)Math.Round(f.Level); f.SinceSent += seconds;
                if (now == f.Sent && f.SinceSent < 30) continue;
                if (Math.Abs(now - f.Sent) < 2 && now != 0 && now != 100 && Math.Abs(f.Level - want[i]) > 0.5 && f.SinceSent < 30) continue;
                if (hw.SetFanSpeed(i, now)) { f.Sent = now; f.SinceSent = 0; refused[i] = 0; }
                else if (++refused[i] >= 3) { Release("The laptop stopped accepting fan speeds, so it is controlling the fans again."); Warning = true; return; }
            }
        }

        // ---------- automatic switching ----------
        string lastWant, lastGame, backTo;
        public void Auto(ICollection<string> running)
        {
            if (Waiting) return; string want, was = lastGame; Profile next = null;
            lock (store)
            {
                string game = store.Rules.Where(r => r.Key.StartsWith("game:") && running.Contains(r.Key.Substring(5)) && store.Find(r.Value) != null).Select(r => r.Value).FirstOrDefault(); want = game;
                if (want == null && store.Rules.TryGetValue(hw.OnBattery() ? "battery" : "ac", out want) && store.Find(want) == null) want = null;
                if (game != null && was == null) backTo = Active == null ? "" : Active.Name;
                lastGame = game;
                if (want == lastWant) return;                  // only when something changed, so a choice made by hand stays
                lastWant = want;
                if (want == null && (was == null || Active == null || Active.Name != was)) return;
                next = store.Find(want ?? backTo ?? ""); if (next != null) next = next.Copy();           // the game closed and no other rule applies: back to how it was
            }
            if (next == null) Release(was + " is off, the laptop is in charge again."); else if (Active == null || Active.Name != next.Name) Apply(next, false);
        }
        public void Reapply() { lock (gate) if (Active != null && !Waiting) { gpuAllowed = !Active.NeedsConfirming; Use(true); } }
    }
}
