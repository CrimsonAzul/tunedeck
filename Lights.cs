// TuneDeck - the keyboard light and the brightness of the screen.
//   ASUS TUF, Vivobook, Zenbook : the same control device as the fans (see Hardware.cs)
//   ASUS ROG                    : the keyboard itself, over USB
//   Screen                      : Windows' own brightness control (WMI)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TuneDeck
{
    static class Glow
    {
        public const int Steps = 3;                                        // off, low, medium, high
        public static readonly string[] Level = { "Off", "Low", "Medium", "High" }, Effect = { "Steady", "Breathing", "Cycle", "Strobe" };
        public static readonly byte[] EffectCode = { 0, 1, 2, 10 };        // ASUS's numbers for them
        public static readonly int[] Colors = { 0xFFFFFF, 0xFF0000, 0xFF6A00, 0xFFD000, 0x30FF00, 0x00FFC0, 0x0090FF, 0x2000FF, 0xA000FF, 0xFF0090 };
        // These have lamps of one colour. They accept a colour like all the others, but nothing happens.
        static readonly string[] onlyOne = { "GA401", "GA502IU", "FX516P", "FX517Z", "X13", "FA617N", "FA617X" };
        public static bool OneColor(string model) { return onlyOne.Any(m => (model ?? "").IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0); }
        public static byte[] TufEffect(byte step, int effect, int rgb) { return new byte[] { step, EffectCode[effect], (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 0xEB }; }       // 0xEB = normal speed
    }

    // ROG keyboards sit on USB. They take short messages on ASUS's own channels: 0x5A for the brightness, 0x5D for effects and colours.
    static class RogKeyboard
    {
        [DllImport("hid")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid")] static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid")] static extern int HidP_GetCaps(IntPtr data, byte[] caps);
        [DllImport("hid")] static extern int HidP_GetValueCaps(int kind, byte[] caps, ref ushort count, IntPtr data);
        [DllImport("hid")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] message, int length);
        [StructLayout(LayoutKind.Sequential)] struct Face { public int Size; public Guid Kind; public int Flags; public IntPtr Reserved; }
        [DllImport("setupapi", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid kind, IntPtr name, IntPtr window, uint flags);
        [DllImport("setupapi")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid kind, uint index, ref Face face);
        [DllImport("setupapi", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref Face face, IntPtr detail, uint size, out uint need, IntPtr info);
        [DllImport("setupapi")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr template);

        // The keyboards built into ASUS laptops
        static readonly HashSet<int> known = new HashSet<int> { 0x1A30, 0x1854, 0x1869, 0x1866, 0x19B6, 0x1822, 0x1837, 0x184A, 0x183D, 0x1807, 0x17E0, 0x1ABE, 0x1B4C, 0x1B6E, 0x1B2C, 0x8854, 0x1CE7, 0x1CE6, 0x1BF2, 0x1BF3, 0x1CD7, 0x1CD8 };
        sealed class Port { public string Path; public int Length; public HashSet<int> Channels = new HashSet<int>(); }
        static List<Port> ports; static bool greeted;

        static List<string> Paths()
        {
            var found = new List<string>(); Guid hid; HidD_GetHidGuid(out hid); var set = SetupDiGetClassDevsW(ref hid, IntPtr.Zero, IntPtr.Zero, 0x12); if (set == new IntPtr(-1)) return found;
            try
            {
                for (uint i = 0; ; i++)
                {
                    var f = new Face { Size = Marshal.SizeOf(typeof(Face)) }; if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref f)) break;
                    uint need; SetupDiGetDeviceInterfaceDetailW(set, ref f, IntPtr.Zero, 0, out need, IntPtr.Zero); if (need < 8 || need > 4096) continue;
                    var m = Marshal.AllocHGlobal((int)need); try { Marshal.WriteInt32(m, 8); if (SetupDiGetDeviceInterfaceDetailW(set, ref f, m, need, out need, IntPtr.Zero)) found.Add(Marshal.PtrToStringUni(m + 4)); } finally { Marshal.FreeHGlobal(m); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return found;
        }
        static SafeFileHandle Open(string path) { return CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }
        static List<Port> Ports()
        {
            if (ports != null) return ports; var all = new List<Port>();
            try
            {
                foreach (var path in Paths())
                {
                    var id = Regex.Match(path, "vid_0b05&pid_([0-9a-f]{4})", RegexOptions.IgnoreCase); if (!id.Success || !known.Contains(int.Parse(id.Groups[1].Value, NumberStyles.HexNumber))) continue;
                    using (var h = Open(path))
                    {
                        IntPtr data; if (h.IsInvalid || !HidD_GetPreparsedData(h, out data)) continue;
                        try
                        {
                            var caps = new byte[64]; if (HidP_GetCaps(data, caps) != 0x110000) continue; var p = new Port { Path = path, Length = BitConverter.ToUInt16(caps, 8) };
                            ushort n = BitConverter.ToUInt16(caps, 60); if (p.Length < 17 || n == 0 || n > 200) continue;
                            var list = new byte[n * 72]; if (HidP_GetValueCaps(2, list, ref n, data) != 0x110000) continue;
                            for (int i = 0; i < n; i++) p.Channels.Add(list[i * 72 + 2]); if (p.Channels.Contains(0x5A) || p.Channels.Contains(0x5D)) all.Add(p);
                        }
                        finally { HidD_FreePreparsedData(data); }
                    }
                }
            }
            catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
            return ports = all;
        }
        static bool Send(params byte[][] messages)
        {
            bool ok = false;
            foreach (var p in Ports().Where(p => p.Channels.Contains(messages[0][0])))
                using (var h = Open(p.Path)) { if (h.IsInvalid) continue; bool all = true; foreach (var m in messages) { var b = new byte[Math.Max(p.Length, m.Length)]; m.CopyTo(b, 0); all &= HidD_SetFeature(h, b, b.Length); } ok |= all; }
            return ok;
        }
        static void Greet()                                                // they listen after hearing ASUS's name
        {
            if (greeted) return; greeted = true; var name = Encoding.ASCII.GetBytes("ASUS Tech.Inc.");
            Send(new byte[] { 0x5A }.Concat(name).ToArray()); Send(new byte[] { 0x5D, 0xB9 }, new byte[] { 0x5D }.Concat(name).ToArray(), new byte[] { 0x5D, 0x05, 0x20, 0x31, 0x00, 0x1A });
        }
        public static bool Here { get { return Ports().Count > 0; } }
        public static bool HasEffects { get { return Ports().Any(p => p.Channels.Contains(0x5D)); } }
        public static bool Light(int level) { if (!Here) return false; Greet(); return Send(new byte[] { 0x5A, 0xBA, 0xC5, 0xC4, (byte)level }); }
        public static byte[] EffectMessage(int effect, int rgb) { return new byte[] { 0x5D, 0xB3, 0, Glow.EffectCode[effect], (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 0xEB, 0, (byte)(effect == 1 ? 1 : 0), 0, 0, 0, 0, 0, 0, 0 }; }
        public static bool Effect(int effect, int rgb) { if (!HasEffects) return false; Greet(); return Send(EffectMessage(effect, rgb), new byte[] { 0x5D, 0xB5, 0, 0, 0 }, new byte[] { 0x5D, 0xB4 }); }
    }

    static class ScreenLamp                                                // the laptop's own screen, through Windows
    {
        static ManagementObject First(string kind) { using (var q = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM " + kind + " WHERE Active = TRUE")) foreach (ManagementObject o in q.Get()) return o; return null; }
        public static int Read() { try { using (var o = First("WmiMonitorBrightness")) return o == null ? -1 : Convert.ToInt32(o["CurrentBrightness"]); } catch (ManagementException) { return -1; } catch (UnauthorizedAccessException) { return -1; } catch (COMException) { return -1; } }
        public static bool Write(int percent) { try { using (var o = First("WmiMonitorBrightnessMethods")) { if (o == null) return false; o.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, (byte)Math.Max(0, Math.Min(100, percent)) }); return true; } } catch (ManagementException) { return false; } catch (UnauthorizedAccessException) { return false; } catch (COMException) { return false; } }
    }

    // What the user chose for the lights. The same for every profile, and put back when TuneDeck starts and when the laptop wakes up.
    sealed class Lights
    {
        readonly Host host; readonly IHardware hw; readonly Store store; readonly Timer saver; int wantScreen = -1, screenBusy;
        public volatile int Level = -1, Effect, Color = 0xFFFFFF, Screen = -1;      // Level -1: never set here, and most laptops can't be asked. Screen -1: no screen Windows can dim
        public Lights(Host host)
        {
            this.host = host; hw = host.Hw; store = host.Store; saver = new Timer(delegate { try { lock (store) store.Save(); } catch (Exception e) { host.Log(e.ToString()); } });
            Level = Math.Min(Glow.Steps, Number("light.level", hw.HasLight ? hw.LightNow() : -1)); Effect = Math.Max(0, Math.Min(Glow.Effect.Length - 1, Number("light.effect", 0))); Color = Number("light.color", 0xFFFFFF) & 0xFFFFFF;
        }
        int Number(string key, int otherwise) { string s; int v; lock (store) return store.Options.TryGetValue(key, out s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 0 ? v : otherwise; }
        void Keep(string key, int value) { lock (store) store.Options[key] = value.ToString(CultureInfo.InvariantCulture); saver.Change(700, Timeout.Infinite); }
        bool Chosen(string key) { lock (store) return store.Options.ContainsKey(key); }

        public void SetLevel(int level) { level = Math.Max(0, Math.Min(Glow.Steps, level)); if (!hw.HasLight) return; Level = level; Keep("light.level", level); host.Do(delegate { if (Level == level) hw.SetLight(level); }); }       // while a slider moves, only the last one counts
        public void Step(int by) { SetLevel((Level < 0 ? 1 : Level) + by); }
        public void SetEffect(int effect, int color)
        {
            if (!hw.HasEffects) return; Effect = effect; Color = color; Keep("light.effect", effect); Keep("light.color", color);
            host.Do(delegate { if (Effect == effect && Color == color) hw.SetEffect(effect, color); }); if (Level <= 0) SetLevel(2);      // nobody picks a colour to see it dark
        }
        public void NextEffect()                                           // colours where there are some, otherwise effects
        {
            if (hw.HasColors) SetEffect(Effect > 1 ? 0 : Effect, Glow.Colors[(Array.IndexOf(Glow.Colors, Color) + 1) % Glow.Colors.Length]); else SetEffect(Effect == 0 ? 1 : 0, Color);
        }
        public void Restore() { if (Chosen("light.level") && hw.HasLight) hw.SetLight(Level); if (Chosen("light.effect") && hw.HasEffects) hw.SetEffect(Effect, Color); }      // on the hardware thread

        public void ReadScreen() { if (screenBusy == 0) Screen = hw.ScreenLight(); }       // takes a moment: not on the window's thread
        public void SetScreen(int percent)
        {
            Screen = percent = Math.Max(0, Math.Min(100, percent)); wantScreen = percent; if (Interlocked.Exchange(ref screenBusy, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate { try { int did; do { did = wantScreen; hw.SetScreenLight(did); } while (did != wantScreen); } catch (Exception e) { host.Log(e.ToString()); } finally { screenBusy = 0; } });
        }
        public void StepScreen(int by) { int now = Screen < 0 ? hw.ScreenLight() : Screen; if (now >= 0) SetScreen(by > 0 ? (now / 10 + 1) * 10 : (now + 9) / 10 * 10 - 10); }
        public void Flush() { saver.Change(Timeout.Infinite, Timeout.Infinite); }
    }
}
