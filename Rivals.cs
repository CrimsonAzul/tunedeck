// TuneDeck - other programs that change the same settings: finding them, closing them, and switching ASUS's services off and on again.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

namespace TuneDeck
{
    interface ISystem
    {
        bool Admin { get; }
        HashSet<string> Programs();                            // lower case, with .exe
        bool ServiceRuns(string name);
        int ServiceStart(string name);                         // 2 = with Windows, 3 = when needed, 4 = off, -1 = not installed
        bool Close(string exe);
        bool SetService(string name, int start, bool run);
        int Elevate(string arguments);                         // runs TuneDeck once as administrator: its exit code, or -1 when the user said no
    }

    sealed class Rival { public string Name, Note; public string[] Programs = { }, Services = { }; }
    sealed class Found { public Rival Who; public List<string> Programs = new List<string>(), Services = new List<string>(); public bool Running, Off; }      // Off: installed, but its services are switched off

    sealed class Rivals
    {
        // Only things that change modes, fans, power or clocks. ASUS's other services are left alone.
        public static readonly Rival[] Known =
        {
            new Rival { Name = "Armoury Crate", Note = "Sets ASUS modes, fan curves and clocks", Programs = new[] { "armourycrate.exe", "armourycrate.usersessionhelper.exe", "armourycrate.service.exe", "armourycratecontrolinterface.exe" }, Services = new[] { "ArmouryCrateService", "ArmouryCrateControlInterface" } },
            new Rival { Name = "ASUS Optimization", Note = "Changes the ASUS mode and looks after the special keys. When it's off, TuneDeck does that", Programs = new[] { "asusoptimization.exe", "asusoptimizationstartuptask.exe" }, Services = new[] { "ASUSOptimization" } },
            new Rival { Name = "G-Helper", Note = "Sets ASUS modes, fans and clocks", Programs = new[] { "ghelper.exe" } },
            new Rival { Name = "ThrottleStop", Note = "Sets CPU speed and power", Programs = new[] { "throttlestop.exe" } },
            new Rival { Name = "MSI Afterburner", Note = "Sets GPU clocks", Programs = new[] { "msiafterburner.exe" } },
            new Rival { Name = "ASUS GPU Tweak", Note = "Sets GPU clocks", Programs = new[] { "gputweakii.exe", "gputweakiii.exe" } },
            new Rival { Name = "Intel XTU", Note = "Sets CPU speed and power", Programs = new[] { "xtu.exe" }, Services = new[] { "XTU3SERVICE" } },
            new Rival { Name = "Universal x86 Tuning Utility", Note = "Sets CPU and GPU power", Programs = new[] { "universal x86 tuning utility.exe" } },
            new Rival { Name = "FanControl", Note = "Sets fan speeds", Programs = new[] { "fancontrol.exe" } },
            new Rival { Name = "NoteBook FanControl", Note = "Sets fan speeds", Programs = new[] { "notebookfancontrol.exe", "nbfcservice.exe" }, Services = new[] { "NbfcService" } },
            new Rival { Name = "Process Lasso", Note = "Switches power plans", Programs = new[] { "processlasso.exe", "processgovernor.exe" } }
        };

        readonly ISystem sys; readonly Store store;
        public Rivals(ISystem sys, Store store) { this.sys = sys; this.store = store; }
        string Saved { get { return store.PathOf("services.ini"); } }
        public bool CanRestore { get { return File.Exists(Saved); } }

        // andOff: also list what is installed but switched off, for the Settings page
        public List<Found> Look(ICollection<string> running, bool andOff = false)
        {
            var all = new List<Found>();
            foreach (var r in Known)
            {
                var f = new Found { Who = r, Programs = r.Programs.Where(running.Contains).ToList() }; bool installed = false;
                foreach (var s in r.Services) { int start = sys.ServiceStart(s); if (start < 0) continue; installed = true; bool on = sys.ServiceRuns(s); if (on || start == 2) f.Services.Add(s); f.Running |= on; }
                f.Running |= f.Programs.Count > 0; f.Off = f.Programs.Count + f.Services.Count == 0;
                if (!f.Off || andOff && installed) all.Add(f);
            }
            return all;
        }

        // Closes everything that is found. null = done, otherwise what to tell the user. Can take a while (Windows may ask for permission), so never call it on the hardware thread.
        public string Clear()
        {
            bool services = Look(sys.Programs()).Any(f => f.Services.Count > 0); int left = 1;
            if (sys.Admin || !services) left = ClearHere();
            if (left > 0 && !sys.Admin) left = sys.Elevate("--clear");
            return left == 0 ? null : left < 0 ? "Nothing was closed: Windows needs your permission for that." : "Some of them couldn't be closed.";
        }
        public int ClearHere()                                  // how many are still there afterwards
        {
            var found = Look(sys.Programs()); var old = Read();
            foreach (var s in found.SelectMany(f => f.Services)) if (!old.ContainsKey(s)) old[s] = sys.ServiceStart(s) + "," + (sys.ServiceRuns(s) ? 1 : 0);
            if (old.Count > 0 && found.Any(f => f.Services.Count > 0)) Disk.Write(Saved, old.Select(o => o.Key + "=" + o.Value));       // noted before anything changes
            foreach (var s in found.SelectMany(f => f.Services)) sys.SetService(s, 4, false);           // services first, they can start the programs again
            foreach (var p in found.SelectMany(f => f.Programs)) sys.Close(p);
            return Look(sys.Programs()).Count;
        }

        public string Restore()
        {
            int left = sys.Admin ? RestoreHere() : sys.Elevate("--restore-services");
            return left == 0 ? null : left < 0 ? "Nothing changed: Windows needs your permission for that." : "Some services couldn't be turned back on.";
        }
        public int RestoreHere()
        {
            var old = Read(); int bad = 0;
            foreach (var o in old) { var v = o.Value.Split(','); if (!sys.SetService(o.Key, v[0] == "2" ? 2 : 3, v[1] == "1")) bad++; }
            if (bad == 0) File.Delete(Saved); return bad;
        }
        // The file sits in a folder anyone can write to, and is used as administrator: only services from the list above count
        Dictionary<string, string> Read()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); if (!CanRestore) return d;
            foreach (var l in File.ReadAllLines(Saved)) { var p = l.Split('='); if (p.Length == 2 && (p[1] == "2,0" || p[1] == "2,1" || p[1] == "3,0" || p[1] == "3,1") && Known.Any(k => k.Services.Contains(p[0]))) d[p[0]] = p[1]; }
            return d;
        }
    }

    sealed class RealSystem : ISystem
    {
        readonly string folder; public RealSystem(bool admin, string folder) { Admin = admin; this.folder = folder; }
        public bool Admin { get; private set; }

        public HashSet<string> Programs()
        {
            var all = new HashSet<string>();
            foreach (var p in Process.GetProcesses()) { all.Add(p.ProcessName.ToLowerInvariant() + ".exe"); p.Dispose(); }
            return all;
        }
        public bool Close(string exe)
        {
            bool ok = true;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                try { p.Kill(); ok &= p.WaitForExit(3000); } catch (Win32Exception) { ok = false; } catch (InvalidOperationException) { } finally { p.Dispose(); }
            return ok;
        }

        [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ChangeServiceConfigW(SafeHandle service, uint type, uint start, uint error, string path, string group, IntPtr tag, string depends, string account, string password, string display);
        static readonly Dictionary<string, DateTime> absent = new Dictionary<string, DateTime>();       // asking for a service that isn't installed is slow, so once a minute is enough
        static T Ask<T>(string name, T missing, Func<ServiceController, T> ask)
        {
            lock (absent) { DateTime t; if (absent.TryGetValue(name, out t) && (DateTime.UtcNow - t).TotalSeconds < 60) return missing; }
            using (var s = new ServiceController(name)) try { return ask(s); } catch (InvalidOperationException e) { var w = e.InnerException as Win32Exception; if (w != null && w.NativeErrorCode == 1060) lock (absent) absent[name] = DateTime.UtcNow; return missing; } catch (Win32Exception) { return missing; }
        }
        public bool ServiceRuns(string name) { return Ask(name, false, s => s.Status == ServiceControllerStatus.Running || s.Status == ServiceControllerStatus.StartPending); }
        public int ServiceStart(string name) { return Ask(name, -1, s => (int)s.StartType); }
        public bool SetService(string name, int start, bool run)
        {
            return Ask(name, false, s =>
            {
                if (!ChangeServiceConfigW(s.ServiceHandle, 0xFFFFFFFF, (uint)start, 0xFFFFFFFF, null, null, IntPtr.Zero, null, null, null, null)) return false;
                try
                {
                    if (run && s.Status == ServiceControllerStatus.Stopped) { s.Start(); s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15)); }
                    else if (!run && start == 4 && s.Status != ServiceControllerStatus.Stopped) { s.Stop(); s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15)); }
                }
                catch (System.ServiceProcess.TimeoutException) { return false; }
                return true;
            });
        }
        public int Elevate(string arguments)
        {
            try { using (var p = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, arguments + " --folder \"" + folder.TrimEnd('\\') + "\"") { Verb = "runas" })) { p.WaitForExit(); return Math.Max(0, p.ExitCode); } }
            catch (Win32Exception) { return -1; }
        }
    }

    // For --demo and the tests: pretends Armoury Crate and G-Helper are there, and never touches a real program or service
    sealed class SimSystem : ISystem
    {
        public bool IsAdmin, SaysNo = false; public readonly HashSet<string> Open = new HashSet<string> { "armourycrate.exe", "ghelper.exe" }; public int Asked;
        public readonly Dictionary<string, int[]> Services = new Dictionary<string, int[]> { { "ArmouryCrateService", new[] { 2, 1 } }, { "ASUSOptimization", new[] { 2, 1 } } };      // { start, running }
        readonly Func<SimSystem, string, int> elevated; public SimSystem(Func<SimSystem, string, int> elevated) { this.elevated = elevated; }
        public bool Admin { get { return IsAdmin; } }
        public HashSet<string> Programs() { return new HashSet<string>(Open); }
        public bool ServiceRuns(string n) { int[] s; return Services.TryGetValue(n, out s) && s[1] == 1; }
        public int ServiceStart(string n) { int[] s; return Services.TryGetValue(n, out s) ? s[0] : -1; }
        public bool Close(string exe) { return Open.Remove(exe); }
        public bool SetService(string n, int start, bool run) { if (!IsAdmin || !Services.ContainsKey(n)) return false; Services[n] = new[] { start, run ? 1 : 0 }; return true; }
        public int Elevate(string a) { Asked++; if (SaysNo) return -1; IsAdmin = true; try { return elevated(this, a); } finally { IsAdmin = false; } }
    }
}
