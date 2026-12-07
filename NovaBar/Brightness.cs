using System.Runtime.InteropServices;

namespace NovaBar;

/// <summary>
/// Monitor brightness over DDC/CI (the same channel as the monitor's own buttons).
/// DDC/CI is slow (~50 ms per call), so everything runs off the UI thread and slider
/// drags are coalesced: only the latest value is sent.
/// </summary>
internal static class Brightness
{
    delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PHYSICAL_MONITOR
    {
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint count);
    [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint count, [Out] PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] arr);
    [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint cur, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint value);

    const byte VcpBrightness = 0x10;
    static readonly object Lock = new();
    static readonly List<PHYSICAL_MONITOR[]> Arrays = new();
    static readonly List<(IntPtr handle, uint max)> Monitors = new();
    static volatile int _target = -1, _lastSent = -1;
    static int _working;

    public static bool Supported { get; private set; }
    /// <summary>Last known brightness 0–100, or -1.</summary>
    public static int Current { get; private set; } = -1;

    /// <summary>Finds monitors that accept brightness commands. Runs in the background.</summary>
    public static Task InitAsync() => Task.Run(() =>
    {
        lock (Lock)
        {
            CloseAll();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, _, _, _) =>
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint n) || n == 0) return true;
                var arr = new PHYSICAL_MONITOR[n];
                if (!GetPhysicalMonitorsFromHMONITOR(hMon, n, arr)) return true;
                Arrays.Add(arr);
                foreach (var m in arr)
                    if (GetVCPFeatureAndVCPFeatureReply(m.Handle, VcpBrightness, IntPtr.Zero, out uint cur, out uint max) && max > 0)
                    {
                        Monitors.Add((m.Handle, max));
                        if (Current < 0) Current = (int)Math.Round(cur * 100.0 / max);
                    }
                return true;
            }, IntPtr.Zero);
            Supported = Monitors.Count > 0;
        }
    });

    /// <summary>Re-reads the real value (the user may have used the monitor's buttons).</summary>
    public static Task<int> ReadAsync() => Task.Run(() =>
    {
        lock (Lock)
        {
            foreach (var (h, max) in Monitors)
                if (GetVCPFeatureAndVCPFeatureReply(h, VcpBrightness, IntPtr.Zero, out uint cur, out uint mx) && mx > 0)
                    return Current = (int)Math.Round(cur * 100.0 / mx);
            return Current;
        }
    });

    /// <summary>Sets every supported monitor to pct (0–100). Safe to call on every slider tick.</summary>
    public static void Set(int pct)
    {
        pct = Math.Clamp(pct, 0, 100);
        Current = pct;
        _target = pct;
        if (Interlocked.Exchange(ref _working, 1) == 1) return; // a worker is already running; it'll pick this up
        Task.Run(() =>
        {
            try
            {
                while (_target != _lastSent)
                {
                    int value = _target;
                    lock (Lock)
                        foreach (var (h, max) in Monitors)
                            SetVCPFeature(h, VcpBrightness, (uint)Math.Round(value * max / 100.0));
                    _lastSent = value;
                }
            }
            finally
            {
                Interlocked.Exchange(ref _working, 0);
                if (_target != _lastSent) Set(_target); // a value slipped in while the worker was finishing
            }
        });
    }

    static void CloseAll()
    {
        foreach (var arr in Arrays) DestroyPhysicalMonitors((uint)arr.Length, arr);
        Arrays.Clear();
        Monitors.Clear();
        Supported = false;
    }
}
