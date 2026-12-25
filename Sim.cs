// TuneDeck - a simulated laptop, for "TuneDeck.exe --demo" and the tests. It heats up, cools down and can be told to misbehave.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

#pragma warning disable 649      // the misbehaving switches are only set by the tests
namespace TuneDeck
{
    sealed class SimHardware : IHardware
    {
        public double Cpu = 62, Gpu = 55, CpuLoad = 0.45, GpuLoad = 0.55;
        public readonly double[] Fan = { 40, 40 };             // what the fans really do, in %
        public bool LaptopFans = true;                         // true = the laptop runs its own fans
        public int ModeNow = 0, Core, Memory, Limit; public CpuPower Plan = new CpuPower { BoostAc = 0, BoostDc = 0, EppAc = 33, EppDc = 50, MaxAc = 0, MaxDc = 0, Epp1Ac = 33, Epp1Dc = 50, Max1Ac = 0, Max1Dc = 0 };
        public bool IsAdmin = true, Battery, DeadSensors, RefuseFans, RefuseMode, RefuseCurve, RefuseGpu, RefuseLimit, GpuGone; public int RefuseOneFan = -1; public string PlanId = "plan-a"; public readonly Dictionary<string, CpuPower> OtherPlans = new Dictionary<string, CpuPower>(); public bool GpuAsleep { get; set; } public int ModeWrites, CpuWrites; public string PowerMode; public double Zone = 1;       // PowerMode: set = a laptop without ASUS modes
        public FanKind Kind = FanKind.Speed; public int FanWrites;
        readonly string file;                                  // so a second process can see, and undo, what the first one did

        public SimHardware(string file)
        {
            this.file = file; if (file == null || !File.Exists(file)) return;
            var d = File.ReadAllLines(file).Select(l => l.Split('=')).ToDictionary(x => x[0], x => x[1]);
            ModeNow = int.Parse(d["mode"]); Plan = CpuPower.Parse(d["cpu"]); Core = int.Parse(d["core"]); Memory = int.Parse(d["memory"]); Limit = int.Parse(d["limit"]); LaptopFans = d["fans"] == "laptop"; if (d.ContainsKey("power")) PowerMode = d["power"];
        }
        void Save() { if (file != null) File.WriteAllLines(file, new[] { "mode=" + ModeNow, "cpu=" + Plan, "core=" + Core, "memory=" + Memory, "limit=" + Limit, "fans=" + (LaptopFans ? "laptop" : "tunedeck") }.Concat(PowerMode == null ? new string[0] : new[] { "power=" + PowerMode })); }
        public string State() { return ModeNow + " | " + Plan + " | " + Core + "," + Memory + "," + Limit + " | " + (LaptopFans ? "laptop fans" : "own fans") + (PowerMode == null ? "" : " | " + PowerMode); }

        public void Step(double s)
        {
            if (LaptopFans) { Fan[0] = Math.Max(20, Math.Min(100, (Cpu - 35) * 1.5)); Fan[1] = Math.Max(20, Math.Min(100, (Gpu - 35) * 1.7)); }
            double speed = Plan.BoostAc > 0 ? 4300 : 3200, now = Plan.MaxAc > 0 ? Math.Min(speed, Plan.MaxAc) : speed, gpuNow = Math.Min(Limit > 0 ? Limit : 9999, 1700 + Core) / 1700.0;
            double c = 40 + CpuLoad * (Plan.BoostAc > 0 ? 90 : 62) * Math.Pow(now / speed, 1.6) * (1.15 - 0.5 * Fan[0] / 100), g = 38 + GpuLoad * 70 * Math.Pow(gpuNow, 1.6) * (1.15 - 0.5 * Fan[1] / 100), k = 1 - Math.Exp(-s / 10);
            Cpu += (c - Cpu) * k; Gpu += (g - Gpu) * k;
        }

        public string Name = "Simulated laptop"; public string Model { get { return Name; } }
        public FanKind Fans { get { return Kind; } }
        public bool HasNvidia { get { return true; } }
        public bool Admin { get { return IsAdmin; } }
        public int GpuMaxClock { get { return 2100; } }
        public int CpuTemp() { return DeadSensors ? -1 : (int)Cpu; }
        public int GpuTemp() { return DeadSensors || GpuAsleep ? -1 : (int)Gpu; }
        public int TopRpm = 6600; public bool NoRpm;
        public int FanRpm(int fan) { return NoRpm ? -1 : FanScale.Rpm(fan, Fan[fan], TopRpm); }
        public bool AsusModes { get { return PowerMode == null; } }
        public string ReadPowerMode() { return PowerMode; }
        public bool WritePowerMode(string mode) { PowerMode = mode; Save(); return true; }
        public int GpuClock() { return Math.Min(Limit > 0 ? Limit : 9999, 1700 + Core); }
        public bool SetMode(int mode) { if (RefuseMode) return false; if (PowerMode != null) return WritePowerMode("mode" + mode); ModeWrites++; ModeNow = mode; LaptopFans = true; Save(); return true; }
        public void SwitchPlan(string id, CpuPower values) { OtherPlans[PlanId] = Plan; CpuPower had; Plan = OtherPlans.TryGetValue(id, out had) ? had : values; PlanId = id; }
        public string PlanNow() { return PlanId; }
        public bool SetFanSpeed(int fan, int percent) { if (RefuseFans || fan == RefuseOneFan) return false; bool first = LaptopFans; LaptopFans = false; Fan[fan] = percent; FanWrites++; if (first) Save(); return true; }
        public bool SetFanCurve(int fan, Curve c) { if (RefuseCurve) return false; LaptopFans = false; Save(); return true; }
        public CpuPower ReadCpu() { var c = CpuPower.Parse(Plan.ToString()); c.Plan = PlanId; return c; }
        public bool WriteCpu(CpuPower p) { CpuWrites++; var c = CpuPower.Parse(p.ToString()); if (p.Plan != null && p.Plan != PlanId) OtherPlans[p.Plan] = c; else Plan = c; Save(); return true; }
        public bool ReadGpu(out int core, out int memory) { if (!GpuGone) GpuAsleep = false; core = Core; memory = Memory; return !GpuGone; }
        public string WriteGpu(int core, int memory)
        {
            if (GpuGone) return "the NVIDIA GPU doesn't answer"; GpuAsleep = false;
            if (core == Core && memory == Memory) return null;
            if (!IsAdmin) return "GPU clocks need administrator rights";
            if (RefuseGpu) return "NVIDIA refused the clocks (-1)";
            Core = core; Memory = memory; Save(); return null;
        }
        public string WriteGpuLimit(int mhz) { if (RefuseLimit && mhz > 0) return "this GPU has no speed limit"; if (!IsAdmin) return mhz == 0 ? null : "the GPU speed limit needs administrator rights"; Limit = mhz; Save(); return null; }
        public GpuLive ReadGpuLive() { return GpuAsleep ? new GpuLive { Asleep = true } : new GpuLive { Use = (int)(GpuLoad * 100), Temp = (int)Gpu, Clock = Math.Min(Limit > 0 ? Limit : 9999, 1700 + Core), Memory = 7001 + Memory, Watts = 25 + GpuLoad * 55, Limits = GpuLoad > 0.9 ? 4UL : 0UL }; }
        public void CpuLive(out int use, out int mhz) { use = (int)(CpuLoad * 100); mhz = Plan.BoostAc > 0 ? 4300 : 3200; if (Plan.MaxAc > 0) mhz = Math.Min(mhz, Plan.MaxAc); }
        public bool OnBattery() { return Battery; }
        public int LightLevel = 1, LightEffect = -1, LightColor = -1, LightWrites, Screen = 60; public bool NoLight, OneColor, TellsLight, NoScreen, MicLampOn;
        public bool HasLight { get { return !NoLight; } }
        public bool HasEffects { get { return !NoLight; } }
        public bool HasColors { get { return !NoLight && !OneColor; } }
        public bool ScreenHere { get { return !NoScreen; } }
        public int LightNow() { return TellsLight ? LightLevel : -1; }
        public bool SetLight(int level) { LightWrites++; LightLevel = level; return true; }
        public bool SetEffect(int effect, int rgb) { LightEffect = effect; LightColor = rgb; return true; }
        public int ScreenLight() { return NoScreen ? -1 : Screen; }
        public bool SetScreenLight(int percent) { Screen = percent; return !NoScreen; }
        public int KeysOnCalls; public bool KeysOn() { KeysOnCalls++; return true; }
        public void MicLamp(bool on) { MicLampOn = on; }
        public void CloseLive() { }
    }
}
