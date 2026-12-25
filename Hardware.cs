// TuneDeck - everything that talks to the laptop. Nothing outside this file touches hardware.
//   ASUS modes, fans, temperatures : the control device that comes with ASUS laptops (\\.\ATKACPI)
//   Keyboard light, screen          : see Lights.cs
//   CPU boost, priority, top speed : the active Windows power plan
//   GPU clock offsets              : NVIDIA's nvapi64.dll (needs admin)      GPU speed limit and live values : nvml.dll
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]      // never load a library from the program's own folder, which anyone can write to

namespace TuneDeck
{
    enum FanKind { None, Speed, Curve }      // Speed: the laptop takes one speed at a time, so TuneDeck follows the curve itself

    sealed class CpuPower
    {
        public int BoostAc = -1, BoostDc = -1, EppAc = -1, EppDc = -1, MaxAc = -1, MaxDc = -1;       // -1 = leave alone
        public int Epp1Ac = -1, Epp1Dc = -1, Max1Ac = -1, Max1Dc = -1;                               // the same for the fast cores of CPUs with two kinds of cores
        public string Plan;                                                                          // the power plan these belong to, null = the active one
        public static CpuPower Same(int boost, int epp, int max) { return new CpuPower { BoostAc = boost, BoostDc = boost, EppAc = epp, EppDc = epp, MaxAc = max, MaxDc = max, Epp1Ac = epp, Epp1Dc = epp, Max1Ac = max, Max1Dc = max }; }
        public override string ToString() { return string.Join(",", new[] { BoostAc, BoostDc, EppAc, EppDc, MaxAc, MaxDc, Epp1Ac, Epp1Dc, Max1Ac, Max1Dc }); }
        public static CpuPower Parse(string s)
        {
            var v = (s ?? "").Split(','); var n = new[] { -1, -1, -1, -1, -1, -1, -1, -1, -1, -1 }; if (v.Length != 6 && v.Length != 10) return null;
            for (int i = 0; i < v.Length; i++) if (!int.TryParse(v[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return null;
            return new CpuPower { BoostAc = n[0], BoostDc = n[1], EppAc = n[2], EppDc = n[3], MaxAc = n[4], MaxDc = n[5], Epp1Ac = n[6], Epp1Dc = n[7], Max1Ac = n[8], Max1Dc = n[9] };
        }
    }

    sealed class GpuLive { public int Use = -1, Temp = -1, Clock = -1, Memory = -1; public double Watts = -1; public ulong Limits; public bool Asleep; }

    interface IHardware
    {
        string Model { get; }
        FanKind Fans { get; }
        bool HasNvidia { get; }
        bool GpuAsleep { get; }
        bool Admin { get; }
        int GpuMaxClock { get; }
        int CpuTemp(); int GpuTemp(); int FanRpm(int fan);                 // -1 = can't be read. Fan 0 = CPU, 1 = GPU
        bool AsusModes { get; }                                            // false: no ASUS modes here, so SetMode uses Windows' own power modes
        string ReadPowerMode(); bool WritePowerMode(string mode);          // Windows' power mode, to put it back later. null when it isn't used
        int GpuClock();
        bool SetMode(int mode);                                            // 0 balanced (the laptop's normal mode), 1 turbo, 2 silent. Also hands the fans back to the laptop. The mode can be set but not read: asking gives the same number whatever is on
        bool SetFanSpeed(int fan, int percent);
        bool SetFanCurve(int fan, Curve curve);
        CpuPower ReadCpu(); bool WriteCpu(CpuPower p); string PlanNow();
        bool ReadGpu(out int core, out int memory);
        string WriteGpu(int core, int memory);                             // null = done, otherwise what went wrong
        string WriteGpuLimit(int mhz);                                     // 0 = no limit
        GpuLive ReadGpuLive();
        void CpuLive(out int use, out int mhz);
        bool HasLight { get; }                                             // a keyboard light with a few steps. HasEffects: it can breathe. HasColors: and show colours
        bool HasEffects { get; } bool HasColors { get; } bool ScreenHere { get; }
        int LightNow();                                                    // -1 = this laptop doesn't say
        bool SetLight(int level); bool SetEffect(int effect, int rgb);
        int ScreenLight(); bool SetScreenLight(int percent);               // -1 = no screen Windows can dim. Both take a moment
        bool KeysOn();                                                     // asks the laptop to report its special keys. It forgets this at every start of Windows
        void MicLamp(bool on);                                             // the small lamp in the microphone key, on some models
        bool OnBattery();
        void CloseLive();                                                  // lets the GPU go to sleep while nobody is looking
    }

    sealed class RealHardware : IHardware
    {
        // ---------- ASUS ----------
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);
        [DllImport("kernel32", SetLastError = true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inLen, byte[] output, int outLen, out int got, IntPtr overlapped);
        const uint Get = 0x53545344, Set = 0x53564544, Init = 0x54494E49;  // "DSTS" reads a value, "DEVS" changes one, "INIT" switches the signals of the special keys on
        const uint DevMode = 0x00120075, DevVivoMode = 0x00110019, DevCpuTemp = 0x00120094, DevGpuTemp = 0x00120097;
        static readonly uint[] DevRpm = { 0x00110013, 0x00110014 }, DevSpeed = { 0x00110022, 0x00110023 }, DevCurve = { 0x00110024, 0x00110025 };
        readonly SafeFileHandle atk; readonly object gate = new object();

        byte[] Call(uint method, uint device, byte[] data)
        {
            if (atk.IsInvalid) return null;
            var b = new byte[12 + data.Length]; var o = new byte[16]; int got;
            BitConverter.GetBytes(method).CopyTo(b, 0); BitConverter.GetBytes(4 + data.Length).CopyTo(b, 4); BitConverter.GetBytes(device).CopyTo(b, 8); data.CopyTo(b, 12);
            lock (gate) return DeviceIoControl(atk, 0x0022240C, b, b.Length, o, o.Length, out got, IntPtr.Zero) ? o : null;
        }
        int Read(uint device) { var o = Call(Get, device, new byte[4]); if (o == null) return -1; int v = BitConverter.ToInt32(o, 0); return v > 0 && (v & 0x10000) != 0 ? v & 0xFFFF : -1; }       // some models answer -2 for "not here"
        bool Write(uint device, byte[] data) { var o = Call(Set, device, data); return o != null && BitConverter.ToInt32(o, 0) == 1; }

        static int Sane(int t) { return t > 0 && t < 125 ? t : -1; }
        public int CpuTemp() { int t = Sane(Read(DevCpuTemp)); return t >= 0 ? t : ZoneTemp(); }
        // The ASUS sensor for the GPU can lag behind or read low, so NVIDIA's own reading counts too, and the hotter one wins.
        // Asking NVIDIA keeps the GPU awake, so while it does nothing TuneDeck looks away for 20 s at a time to let it fall asleep.
        int idleChecks; DateTime lookAgain; GpuLive lastLive = new GpuLive();
        public int GpuTemp()
        {
            int asus = Sane(Read(DevGpuTemp)); uint t; Util u;
            if (!HasNvidia || DateTime.UtcNow < lookAgain || Asleep() || !OpenNvml() || nvmlDeviceGetTemperature(dev, 0, out t) != 0) return asus;
            idleChecks = nvmlDeviceGetUtilizationRates(dev, out u) == 0 && u.Gpu == 0 ? idleChecks + 1 : 0;
            if (idleChecks >= 5) { idleChecks = 0; lookAgain = DateTime.UtcNow.AddSeconds(20); CloseLive(); }
            return Math.Max(asus, Sane((int)t));
        }
        public int FanRpm(int fan) { int v = Read(DevRpm[fan]); return v < 0 || v > 120 ? -1 : v * 100; }
        public bool AsusModes { get { return rog || vivo; } }
        bool rog, vivo;
        public bool SetMode(int mode)
        {
            if (mode < 0 || mode > 2) return false;
            if (rog) return Write(DevMode, BitConverter.GetBytes(mode));
            if (vivo) return Write(DevVivoMode, BitConverter.GetBytes(mode == 0 ? 0 : 3 - mode));      // Vivobooks and Zenbooks number silent and turbo the other way round
            return WritePowerMode(mode == 2 ? "961cc777-2547-4f9d-8174-7d86181b8a7a" : mode == 1 ? "ded574b5-45a0-4f42-8737-46345c09c238" : Guid.Empty.ToString());
        }
        [DllImport("powrprof")] static extern uint PowerGetActualOverlayScheme(out Guid mode);
        [DllImport("powrprof")] static extern uint PowerSetActiveOverlayScheme(Guid mode);
        public string ReadPowerMode() { Guid g; try { return AsusModes || PowerGetActualOverlayScheme(out g) != 0 ? null : g.ToString(); } catch (EntryPointNotFoundException) { return null; } }
        public bool WritePowerMode(string mode) { Guid g; try { return Guid.TryParse(mode, out g) && PowerSetActiveOverlayScheme(g) == 0; } catch (EntryPointNotFoundException) { return false; } }
        public bool SetFanSpeed(int fan, int percent) { if (fan == 1 && !secondFan) return true; byte v = (byte)(Math.Max(0, Math.Min(100, percent)) * 255 / 100); return Write(DevSpeed[fan], new[] { v, v }); }
        public bool SetFanCurve(int fan, Curve c) { return fan == 1 && !secondFan || Write(DevCurve[fan], c.ToEight()); }

        // ---------- lights ----------
        const uint DevLight = 0x00050021, DevEffect = 0x00100056, DevEffect2 = 0x0010005A, DevMicLamp = 0x00040017; bool light, effects, micLamp; volatile bool screenHere;
        public bool HasLight { get { return light || RogKeyboard.Here; } }
        public bool HasEffects { get { return effects || RogKeyboard.HasEffects; } }
        public bool HasColors { get { return HasEffects && !Glow.OneColor(Model); } }
        public bool ScreenHere { get { return screenHere; } }
        public int LightNow() { int v = light ? Read(DevLight) : -1; return v < 0 || (v & 0x8000) != 0 ? -1 : Math.Min(Glow.Steps, v & 0x7F); }
        public bool SetLight(int level) { bool here = light && Write(DevLight, BitConverter.GetBytes(0x80 | Math.Max(0, Math.Min(Glow.Steps, level)))); return RogKeyboard.Light(level) || here; }
        public bool SetEffect(int effect, int rgb)                         // newer TUF models take it on a second address, in two parts
        {
            if (!effects) return RogKeyboard.Effect(effect, rgb);
            return Write(DevEffect, Glow.TufEffect(0xB4, effect, rgb)) || Write(DevEffect2, Glow.TufEffect(0xB3, effect, rgb)) && Write(DevEffect2, Glow.TufEffect(0xB4, effect, rgb));
        }
        public int ScreenLight() { int v = ScreenLamp.Read(); screenHere = v >= 0; return v; }
        public bool SetScreenLight(int percent) { return ScreenLamp.Write(percent); }
        public bool KeysOn() { var o = Call(Init, 0, new byte[4]); return o != null && BitConverter.ToInt32(o, 0) != 0; }
        public void MicLamp(bool on) { if (micLamp) Write(DevMicLamp, BitConverter.GetBytes(on ? 1 : 0)); }

        // ---------- set-up ----------
        public string Model { get; private set; }
        public FanKind Fans { get; private set; }
        public bool HasNvidia { get; private set; }
        public bool Admin { get; private set; }
        public int GpuMaxClock { get; private set; }

        bool secondFan;                                                    // thin laptops can have just one
        public static bool LooksLikeCurve(byte[] b)                        // 8 rising temperatures, then 8 speeds up to 100%. Models without curves answer with zeros or an error number
        {
            if (b == null || b.Length < 16 || b[0] == 0 || b[7] > 110 || b.Skip(8).All(x => x == 0)) return false;
            for (int i = 0; i < 8; i++) if (b[i + 8] > 100 || i > 0 && b[i] < b[i - 1]) return false; return true;
        }
        public static bool IsAdmin { get { using (var me = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator); } }
        public RealHardware()
        {
            atk = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            Model = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "") as string ?? "").Split('_')[0];
            Admin = IsAdmin;
            rog = Read(DevMode) >= 0; vivo = !rog && Read(DevVivoMode) >= 0;
            Fans = LooksLikeCurve(Call(Get, DevCurve[0], new byte[4])) ? FanKind.Curve : Read(DevSpeed[0]) >= 0 ? FanKind.Speed : FanKind.None;
            secondFan = Fans == FanKind.Curve ? LooksLikeCurve(Call(Get, DevCurve[1], new byte[4])) : Read(DevSpeed[1]) >= 0;
            light = Read(DevLight) >= 0; effects = light && (Read(DevEffect) >= 0 || Read(DevEffect2) >= 0); micLamp = Read(DevMicLamp) >= 0;
            FindGpuNode();
            HasNvidia = node != 0 || OpenNvapi();                          // may be asleep right now; it is only asked when it's awake
            GpuMaxClock = 2100; uint m;
            if (HasNvidia && !Asleep() && OpenNvml() && nvmlDeviceGetMaxClockInfo(dev, 0, out m) == 0 && m > 500) GpuMaxClock = (int)m;
            CpuOpen();
        }

        // ---------- CPU: the active power plan ----------
        [DllImport("powrprof")] static extern uint PowerGetActiveScheme(IntPtr key, out IntPtr scheme);
        [DllImport("powrprof")] static extern uint PowerSetActiveScheme(IntPtr key, ref Guid scheme);
        [DllImport("powrprof")] static extern uint PowerReadACValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof")] static extern uint PowerReadDCValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof")] static extern uint PowerWriteACValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof")] static extern uint PowerWriteDCValueIndex(IntPtr key, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("kernel32")] static extern IntPtr LocalFree(IntPtr p);
        [DllImport("kernel32")] static extern bool GetSystemPowerStatus(byte[] s);
        static Guid cpuGroup = new Guid("54533251-82be-4824-96c1-47b60b740d00"), boost = new Guid("be337238-0d82-4146-a960-4f3749d470c7"), epp = new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6863"), top = new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e100"), epp1 = new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6864"), top1 = new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e101");

        static bool Plan(out Guid g) { IntPtr p; g = Guid.Empty; if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return false; g = (Guid)Marshal.PtrToStructure(p, typeof(Guid)); LocalFree(p); return true; }
        static int Ac(ref Guid plan, ref Guid what) { uint v; return PowerReadACValueIndex(IntPtr.Zero, ref plan, ref cpuGroup, ref what, out v) == 0 ? (int)v : -1; }
        static int Dc(ref Guid plan, ref Guid what) { uint v; return PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref cpuGroup, ref what, out v) == 0 ? (int)v : -1; }
        static bool Put(ref Guid plan, ref Guid what, int ac, int dc)
        {
            bool ok = true;
            if (ac >= 0) ok &= PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref cpuGroup, ref what, (uint)ac) == 0;
            if (dc >= 0) ok &= PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref cpuGroup, ref what, (uint)dc) == 0;
            return ok;
        }
        public string PlanNow() { Guid p; return Plan(out p) ? p.ToString() : null; }
        public CpuPower ReadCpu() { Guid p; if (!Plan(out p)) return new CpuPower(); return new CpuPower { Plan = p.ToString(), BoostAc = Ac(ref p, ref boost), BoostDc = Dc(ref p, ref boost), EppAc = Ac(ref p, ref epp), EppDc = Dc(ref p, ref epp), MaxAc = Ac(ref p, ref top), MaxDc = Dc(ref p, ref top), Epp1Ac = Ac(ref p, ref epp1), Epp1Dc = Dc(ref p, ref epp1), Max1Ac = Ac(ref p, ref top1), Max1Dc = Dc(ref p, ref top1) }; }
        public bool WriteCpu(CpuPower c)
        {
            Guid now, p; if (!Plan(out now)) return false; if (!Guid.TryParse(c.Plan, out p)) p = now;
            bool ok = Put(ref p, ref boost, c.BoostAc, c.BoostDc) & Put(ref p, ref epp, c.EppAc, c.EppDc) & Put(ref p, ref top, c.MaxAc, c.MaxDc);
            Put(ref p, ref epp1, c.Epp1Ac, c.Epp1Dc); Put(ref p, ref top1, c.Max1Ac, c.Max1Dc);      // older Windows versions don't have these two
            if (p != now) return true;                                     // not the plan in use: nothing to switch on, and it may even be gone
            return PowerSetActiveScheme(IntPtr.Zero, ref p) == 0 && ok;        // choosing the same plan again makes Windows use the new values
        }
        public bool OnBattery() { var s = new byte[12]; return GetSystemPowerStatus(s) && s[0] == 0; }

        // live CPU use and speed
        [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh")] static extern uint PdhCollectQueryData(IntPtr query);
        [StructLayout(LayoutKind.Explicit, Size = 16)] struct PdhValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }
        [DllImport("pdh")] static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PdhValue value);
        [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);
        IntPtr query, cUse, cSpeed, cZone; int baseMhz, lastUse = -1, lastMhz = -1; DateTime cpuRead, zoneRead; int zone = -1;

        // Windows' own temperature sensor, for laptops without the ASUS one: the hottest zone, in tenths of a kelvin
        int ZoneTemp()
        {
            if ((DateTime.UtcNow - zoneRead).TotalSeconds < 1) return zone;
            zoneRead = DateTime.UtcNow; zone = -1; if (query == IntPtr.Zero || cZone == IntPtr.Zero || !Collect()) return -1;
            uint size = 0, n; PdhGetFormattedCounterArrayW(cZone, 0x200, ref size, out n, IntPtr.Zero); if (size == 0 || size > 100000) return -1;
            IntPtr m = Marshal.AllocHGlobal((int)size);
            try { if (PdhGetFormattedCounterArrayW(cZone, 0x200, ref size, out n, m) == 0) for (int i = 0; i < n; i++) if (Marshal.ReadInt32(m, i * 24 + 8) <= 1) zone = Math.Max(zone, Sane((int)Math.Round(BitConverter.Int64BitsToDouble(Marshal.ReadInt64(m, i * 24 + 16)) / 10 - 273.15))); }
            finally { Marshal.FreeHGlobal(m); }
            return zone;
        }
        bool Collect() { if ((DateTime.UtcNow - cpuRead).TotalMilliseconds < 700) return true; cpuRead = DateTime.UtcNow; return PdhCollectQueryData(query) == 0; }        // use and speed are averages since the last time, so not too often
        void CpuOpen()
        {
            baseMhz = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", 0) as int? ?? 0;
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return; }
            PdhAddEnglishCounterW(query, @"\Processor(_Total)\% Processor Time", IntPtr.Zero, out cUse); PdhAddEnglishCounterW(query, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out cSpeed); if (PdhAddEnglishCounterW(query, @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out cZone) != 0) cZone = IntPtr.Zero;
            PdhCollectQueryData(query);
        }
        public void CpuLive(out int use, out int mhz)
        {
            use = lastUse; mhz = lastMhz; if (query == IntPtr.Zero || !Collect()) return; PdhValue v;
            if (PdhGetFormattedCounterValue(cUse, 0x200, IntPtr.Zero, out v) == 0 && v.Status <= 1) use = (int)Math.Round(v.Value);
            if (baseMhz > 0 && PdhGetFormattedCounterValue(cSpeed, 0x200, IntPtr.Zero, out v) == 0 && v.Status <= 1) mhz = (int)(v.Value * baseMhz / 100);
            lastUse = use; lastMhz = mhz;
        }

        // ---------- GPU: sleeping? (asking Windows doesn't wake it up) ----------
        [StructLayout(LayoutKind.Sequential)] struct Key { public Guid Id; public uint Pid; }
        [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint inst, string id, uint flags);
        [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint inst, ref Key key, out uint type, byte[] data, ref uint size, uint flags);
        uint node;
        void FindGpuNode()
        {
            try
            {
                using (var pci = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\PCI"))
                    foreach (var d in pci.GetSubKeyNames().Where(n => n.StartsWith("VEN_10DE", StringComparison.OrdinalIgnoreCase)))
                        using (var k = pci.OpenSubKey(d))
                            foreach (var i in k.GetSubKeyNames())
                                using (var e = k.OpenSubKey(i))
                                    if (node == 0 && string.Equals(e.GetValue("ClassGUID") as string, "{4d36e968-e325-11ce-bfc1-08002be10318}", StringComparison.OrdinalIgnoreCase))
                                    { uint found; if (CM_Locate_DevNodeW(out found, @"PCI\" + d + @"\" + i, 0) == 0) node = found; }
            }
            catch (Exception) { }
        }
        public bool GpuAsleep { get { return Asleep(); } }
        void Wake()                                                        // any question to NVIDIA's driver does it; this one is harmless
        {
            if (!Asleep()) return; uint t; if (OpenNvml()) nvmlDeviceGetTemperature(dev, 0, out t);
            for (int i = 0; i < 30 && Asleep(); i++) System.Threading.Thread.Sleep(100);
        }
        bool Asleep()
        {
            if (node == 0) return false;
            var key = new Key { Id = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 32 }; uint type, size = 64; var b = new byte[64];
            return CM_Get_DevNode_PropertyW(node, ref key, out type, b, ref size, 0) == 0 && size >= 8 && BitConverter.ToInt32(b, 4) == 4;
        }

        // ---------- GPU: clock offsets through nvapi ----------
        [DllImport("nvapi64", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)] static extern IntPtr NvFunction(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvInit();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvEnum([Out] IntPtr[] gpus, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int NvStates(IntPtr gpu, byte[] info);
        NvStates getStates, setStates; IntPtr gpu;
        // The "performance states 2.0" block, version 1: a 20-byte header, then 16 states of 456 bytes, each with 8 clocks of 44 bytes after its own 8-byte header
        const int StatesSize = 7316, StateSize = 456, ClockSize = 44;

        bool OpenNvapi()
        {
            if (gpu != IntPtr.Zero) return true;
            try
            {
                var init = Fn<NvInit>(0x0150E828); var list = Fn<NvEnum>(0xE5AC921F); getStates = Fn<NvStates>(0x6FF81213); setStates = Fn<NvStates>(0x0F4DAE6B);
                if (init == null || list == null || getStates == null || setStates == null || init() != 0) return false;
                var all = new IntPtr[64]; int n; if (list(all, out n) != 0 || n < 1) return false;
                gpu = all[0]; return true;
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }
        static T Fn<T>(uint id) where T : class { var p = NvFunction(id); return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T; }
        static byte[] Block() { var b = new byte[StatesSize]; BitConverter.GetBytes(StatesSize | 1 << 16).CopyTo(b, 0); return b; }

        public bool ReadGpu(out int core, out int memory)
        {
            core = memory = 0; Wake(); if (!OpenNvapi()) return false;
            var b = Block(); if (getStates(gpu, b) != 0) return false;
            int states = BitConverter.ToInt32(b, 8), clocks = BitConverter.ToInt32(b, 12); bool found = false;
            for (int s = 0; s < Math.Min(states, 16); s++)
            {
                int at = 20 + s * StateSize; if (BitConverter.ToInt32(b, at) != 0) continue;       // state 0 = full 3D speed
                for (int c = 0; c < Math.Min(clocks, 8); c++)
                {
                    int e = at + 8 + c * ClockSize, domain = BitConverter.ToInt32(b, e), delta = BitConverter.ToInt32(b, e + 12) / 1000;
                    if (domain == 0) { core = delta; found = true; } else if (domain == 4) memory = delta;
                }
            }
            return found;
        }

        public string WriteGpu(int core, int memory)
        {
            core = Math.Max(-Limits.GpuCore, Math.Min(Limits.GpuCore, core)); memory = Math.Max(-Limits.GpuMemory, Math.Min(Limits.GpuMemory, memory));
            int c, m; if (!ReadGpu(out c, out m)) return "the NVIDIA GPU doesn't answer";
            if (c == core && m == memory) return null;
            if (!Admin) return "GPU clocks need administrator rights";
            var b = Block();
            BitConverter.GetBytes(1).CopyTo(b, 8); BitConverter.GetBytes(2).CopyTo(b, 12);                                  // one state (full 3D speed), two clocks
            BitConverter.GetBytes(0).CopyTo(b, 28); BitConverter.GetBytes(core * 1000).CopyTo(b, 28 + 12);                 // 0 = graphics
            BitConverter.GetBytes(4).CopyTo(b, 28 + ClockSize); BitConverter.GetBytes(memory * 1000).CopyTo(b, 28 + ClockSize + 12);      // 4 = memory
            int r = setStates(gpu, b); if (r != 0) return r == -137 ? "GPU clocks need administrator rights" : "NVIDIA refused the clocks (" + r + ")";
            if (!ReadGpu(out c, out m) || Math.Abs(c - core) > 8 || Math.Abs(m - memory) > 8) return "the GPU didn't take the new clocks";
            return null;
        }

        // ---------- GPU: live values and speed limit through nvml ----------
        [StructLayout(LayoutKind.Sequential)] struct Util { public uint Gpu, Memory; }
        const CallingConvention C = CallingConvention.Cdecl;
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlInit_v2();
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlShutdown();
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out Util u);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint t);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceGetClockInfo(IntPtr dev, int type, out uint mhz);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceGetMaxClockInfo(IntPtr dev, int type, out uint mhz);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr dev, out ulong reasons);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceSetGpuLockedClocks(IntPtr dev, uint min, uint max);
        [DllImport("nvml", CallingConvention = C)] static extern int nvmlDeviceResetGpuLockedClocks(IntPtr dev);
        IntPtr dev; bool nvml;
        bool OpenNvml()
        {
            if (nvml) return true;
            try { if (nvmlInit_v2() != 0) return false; nvml = nvmlDeviceGetHandleByIndex_v2(0, out dev) == 0; if (!nvml) nvmlShutdown(); return nvml; }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }
        public void CloseLive() { if (nvml) { nvmlShutdown(); nvml = false; } }        // so the GPU can go to sleep while the window is closed

        public int GpuClock() { uint v; return !Asleep() && OpenNvml() && nvmlDeviceGetClockInfo(dev, 0, out v) == 0 ? (int)v : -1; }
        public string WriteGpuLimit(int mhz)
        {
            if (!Admin) return mhz == 0 ? null : "the GPU speed limit needs administrator rights";
            Wake(); if (!OpenNvml()) return mhz == 0 ? null : "the NVIDIA GPU doesn't answer";
            int r = mhz == 0 ? nvmlDeviceResetGpuLockedClocks(dev) : nvmlDeviceSetGpuLockedClocks(dev, 0, (uint)Math.Max(Limits.GpuLimitMin, mhz));
            return r == 0 || r == 3 && mhz == 0 ? null : r == 3 ? "this GPU has no speed limit" : "NVIDIA refused the speed limit (" + r + ")";
        }

        public GpuLive ReadGpuLive()
        {
            var g = new GpuLive { Asleep = Asleep() }; if (g.Asleep) { CloseLive(); return g; }
            if (DateTime.UtcNow < lookAgain) return lastLive;       // it does nothing, so leave it alone for a moment (see GpuTemp)
            if (!OpenNvml()) return g;
            Util u; uint v; ulong w;
            if (nvmlDeviceGetUtilizationRates(dev, out u) == 0) g.Use = (int)u.Gpu; else { CloseLive(); return g; }
            if (nvmlDeviceGetTemperature(dev, 0, out v) == 0) g.Temp = (int)v;
            if (nvmlDeviceGetClockInfo(dev, 0, out v) == 0) g.Clock = (int)v;
            if (nvmlDeviceGetClockInfo(dev, 2, out v) == 0) g.Memory = (int)v;
            if (nvmlDeviceGetPowerUsage(dev, out v) == 0) g.Watts = v / 1000.0;
            try { if (nvmlDeviceGetCurrentClocksThrottleReasons(dev, out w) == 0) g.Limits = w; } catch (EntryPointNotFoundException) { }       // not in every driver
            return lastLive = g;
        }
    }
}
