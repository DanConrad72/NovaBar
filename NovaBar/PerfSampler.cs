using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NovaBar;

/// <summary>
/// Live per-app CPU and memory, the way Task Manager measures them: one NtQuerySystemInformation call returns every
/// process with its CPU time and private working set (no handle per process, no access-denied gaps, no WMI or
/// performance counters). Processes are grouped into apps by executable, and each app gets a smoothed CPU average
/// so a one-second spike doesn't jump to the top of the list. Only used while the Performance window is open.
/// </summary>
internal sealed class PerfSampler : IDisposable
{
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int needed);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

    const uint QueryLimited = 0x1000, Terminate = 0x0001;

    /// <summary>One app: all the processes of one executable.</summary>
    public sealed class App
    {
        public string Key = "", Name = "", Path = "", Exe = "";
        public readonly List<uint> Pids = new();
        public readonly List<IntPtr> Windows = new();   // its visible top-level windows
        public double Cpu, CpuAvg;                       // % of the whole machine, now and smoothed
        public long Mem;                                 // private working set, bytes (Task Manager's "Memory")
        public bool System, Self, Foreground;
        public long FirstSeen;                           // Stopwatch timestamp
        public double Impact;                            // how hard it's working the PC (CPU and memory share)
        public bool HasWindow => Windows.Count > 0;
        public int Count => Pids.Count;
    }

    public sealed class Snapshot
    {
        public List<App> Apps = new();                   // your apps (not Windows itself)
        public App Windows = new() { Key = "\0windows", Name = "Windows and services", System = true };
        public int Processes;
        public double Cpu;                               // whole machine, %
        public double MemPct, MemUsedGb, MemTotalGb;
        public long MemTotal;
    }

    IntPtr _buf;
    int _bufLen;
    long _lastStamp;
    readonly Dictionary<(uint pid, long create), long> _lastCpu = new();
    Dictionary<string, App> _prevApps = new();
    readonly Dictionary<(uint pid, long create), string?> _paths = new();
    static readonly Dictionary<string, string> s_names = new(StringComparer.OrdinalIgnoreCase);
    readonly SystemStats _sys = new();
    readonly uint _session, _self = (uint)Environment.ProcessId;
    readonly string _windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    readonly StringBuilder _sb = new(1024);

    // Windows itself: never offered for closing, whatever its path says
    static readonly HashSet<string> Core = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Memory Compression", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe",
        "lsass.exe", "lsaiso.exe", "svchost.exe", "fontdrvhost.exe", "dwm.exe", "explorer.exe", "sihost.exe", "ctfmon.exe",
        "audiodg.exe", "spoolsv.exe", "MsMpEng.exe", "NisSrv.exe", "SecurityHealthService.exe", "SecurityHealthSystray.exe",
        "SearchHost.exe", "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "TextInputHost.exe", "RuntimeBroker.exe",
        "ApplicationFrameHost.exe", "dllhost.exe", "conhost.exe", "taskhostw.exe", "WmiPrvSE.exe", "SearchIndexer.exe",
        "LockApp.exe", "Widgets.exe", "WidgetService.exe", "smartscreen.exe", "wlanext.exe", "unsecapp.exe",
    };

    public PerfSampler()
    {
        ProcessIdToSessionId(_self, out _session);
        _sys.Cpu(); // primes the machine-wide CPU reading
    }

    public void Dispose()
    {
        if (_buf != IntPtr.Zero) { Marshal.FreeHGlobal(_buf); _buf = IntPtr.Zero; }
    }

    /// <summary>Takes a reading. The first one has no CPU figures yet (CPU is time used between two readings).</summary>
    public Snapshot Sample()
    {
        var snap = new Snapshot { Cpu = _sys.Cpu() };
        var (pct, used, total) = SystemStats.Memory();
        snap.MemPct = pct;
        snap.MemUsedGb = used;
        snap.MemTotalGb = total;
        snap.MemTotal = (long)(total * 1024 * 1024 * 1024);
        if (IntPtr.Size != 8 || !Query()) return snap;

        long now = Stopwatch.GetTimestamp();
        double dt = _lastStamp == 0 ? 0 : (now - _lastStamp) / (double)Stopwatch.Frequency;
        _lastStamp = now;
        double cpuScale = dt > 0 ? 100.0 / (dt * 1e7 * Environment.ProcessorCount) : 0;

        var windows = VisibleWindows(out uint fgPid);
        var apps = new Dictionary<string, App>();
        var seen = new HashSet<(uint, long)>();
        int offset = 0;
        while (true)
        {
            IntPtr p = _buf + offset;
            int next = Marshal.ReadInt32(p, 0);
            long privateWs = Marshal.ReadInt64(p, 8);
            long create = Marshal.ReadInt64(p, 32);
            long cpuTime = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48); // user + kernel, 100 ns units
            ushort nameLen = (ushort)Marshal.ReadInt16(p, 56);
            IntPtr nameBuf = Marshal.ReadIntPtr(p, 64);
            uint pid = (uint)Marshal.ReadIntPtr(p, 80).ToInt64();
            uint session = (uint)Marshal.ReadInt32(p, 100);

            if (pid != 0) // not the "System Idle Process"
            {
                snap.Processes++;
                string name = nameBuf != IntPtr.Zero && nameLen > 0 ? Marshal.PtrToStringUni(nameBuf, nameLen / 2) : pid == 4 ? "System" : "?";
                var id = (pid, create);
                seen.Add(id);
                double cpu = 0;
                if (_lastCpu.TryGetValue(id, out long before) && cpuScale > 0) cpu = Math.Max(0, (cpuTime - before) * cpuScale);
                _lastCpu[id] = cpuTime;

                string? path = PathOf(id, session);
                bool system = session != _session || path == null || Core.Contains(name) ||
                    path.StartsWith(_windir, StringComparison.OrdinalIgnoreCase);
                App app;
                if (system) app = snap.Windows;
                else
                {
                    string key = path!.ToLowerInvariant();
                    if (!apps.TryGetValue(key, out app!))
                        apps[key] = app = new App { Key = key, Path = path, Exe = name, Name = FriendlyName(path, name), Self = pid == _self };
                }
                app.Pids.Add(pid);
                app.Cpu += cpu;
                app.Mem += privateWs;
                if (pid == _self) app.Self = true;
                if (pid == fgPid) app.Foreground = true;
                if (windows.TryGetValue(pid, out var hw)) app.Windows.AddRange(hw);
            }
            if (next == 0) break;
            offset += next;
        }
        // forget processes that have ended
        if (_lastCpu.Count > seen.Count)
            foreach (var k in _lastCpu.Keys.Where(k => !seen.Contains(k)).ToList()) { _lastCpu.Remove(k); _paths.Remove(k); }

        double totalMem = Math.Max(1, snap.MemTotal);
        foreach (var a in apps.Values.Append(snap.Windows))
        {
            // smoothed CPU: about the last 5 seconds, so a blip doesn't reorder everything
            if (_prevApps.TryGetValue(a.Key, out var prev))
            {
                a.CpuAvg = dt > 0 ? prev.CpuAvg + (a.Cpu - prev.CpuAvg) * 0.35 : prev.CpuAvg;
                a.FirstSeen = prev.FirstSeen;
            }
            else
            {
                a.CpuAvg = a.Cpu;
                a.FirstSeen = now;
            }
            a.Cpu = Math.Min(100, a.Cpu);
            a.CpuAvg = Math.Min(100, a.CpuAvg);
            a.Impact = a.CpuAvg + 100.0 * a.Mem / totalMem * 0.6;
            a.System = a.System || a == snap.Windows;
        }
        snap.Apps = apps.Values.OrderByDescending(a => a.Impact).ToList();
        _prevApps = apps.Values.Append(snap.Windows).ToDictionary(a => a.Key);
        return snap;
    }

    /// <summary>Seconds since this app was first seen in a reading.</summary>
    public static double Age(App a) => (Stopwatch.GetTimestamp() - a.FirstSeen) / (double)Stopwatch.Frequency;

    bool Query()
    {
        for (int tries = 0; tries < 4; tries++)
        {
            if (_buf == IntPtr.Zero) { _bufLen = Math.Max(_bufLen, 1 << 20); _buf = Marshal.AllocHGlobal(_bufLen); }
            int status = NtQuerySystemInformation(5 /* SystemProcessInformation */, _buf, _bufLen, out int needed);
            if (status == 0) return true;
            if (status != unchecked((int)0xC0000004) /* STATUS_INFO_LENGTH_MISMATCH */) return false;
            Marshal.FreeHGlobal(_buf);
            _buf = IntPtr.Zero;
            _bufLen = Math.Max(needed, _bufLen) + (128 << 10); // processes come and go: leave some room
        }
        return false;
    }

    string? PathOf((uint pid, long create) id, uint session)
    {
        if (_paths.TryGetValue(id, out var cached)) return cached;
        string? path = null;
        if (session == _session && id.pid > 4)
        {
            IntPtr h = Native.OpenProcess(QueryLimited, false, id.pid);
            if (h != IntPtr.Zero)
            {
                _sb.Clear();
                int size = _sb.Capacity;
                if (Native.QueryFullProcessImageName(h, 0, _sb, ref size)) path = _sb.ToString(0, size);
                Native.CloseHandle(h);
            }
        }
        _paths[id] = path;
        return path;
    }

    /// <summary>The app's own name ("Google Chrome", "Spotify"), from its file's description.</summary>
    static string FriendlyName(string path, string exe)
    {
        lock (s_names)
            if (s_names.TryGetValue(path, out var n)) return n;
        string name = "";
        try
        {
            var v = FileVersionInfo.GetVersionInfo(path);
            name = (v.FileDescription ?? "").Trim();
            if (name.Length is 0 or > 48 || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = (v.ProductName ?? "").Trim();
        }
        catch { }
        if (name.Length is 0 or > 48)
        {
            name = System.IO.Path.GetFileNameWithoutExtension(exe);
            if (name.Length > 0) name = char.ToUpperInvariant(name[0]) + name[1..];
        }
        lock (s_names) s_names[path] = name;
        return name;
    }

    /// <summary>Visible app windows (the ones you'd see on the taskbar), by process; and which process is in front.</summary>
    static Dictionary<uint, List<IntPtr>> VisibleWindows(out uint foregroundPid)
    {
        var map = new Dictionary<uint, List<IntPtr>>();
        var sb = new StringBuilder(64);
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || Native.GetWindowTextLength(h) == 0) return true;
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            // Store apps live inside ApplicationFrameHost's frame: the app is the process behind its core window
            sb.Clear();
            Native.GetClassName(h, sb, sb.Capacity);
            if (sb.ToString() == "ApplicationFrameWindow")
            {
                uint inner = 0;
                Native.EnumChildWindows(h, (c, _) =>
                {
                    Native.GetWindowThreadProcessId(c, out uint cp);
                    if (cp != pid) { inner = cp; return false; }
                    return true;
                }, IntPtr.Zero);
                if (inner != 0) pid = inner;
            }
            if (!map.TryGetValue(pid, out var list)) map[pid] = list = new List<IntPtr>();
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out foregroundPid);
        return map;
    }

    /// <summary>Asks the app to close, as if you clicked its X: it can save your work or ask first.</summary>
    public static void Close(App a)
    {
        foreach (var h in a.Windows) Native.PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>Ends every process of the app at once (unsaved work is lost). Returns how many Windows refused.</summary>
    public static int End(App a)
    {
        int refused = 0;
        foreach (uint pid in a.Pids)
        {
            IntPtr h = Native.OpenProcess(Terminate, false, pid);
            if (h == IntPtr.Zero) { refused++; continue; }
            if (!TerminateProcess(h, 1)) refused++;
            Native.CloseHandle(h);
        }
        return refused;
    }
}
