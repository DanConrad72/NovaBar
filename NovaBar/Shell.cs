using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace NovaBar;

/// <summary>Registers the dock as an AppBar so maximized windows stop above it.</summary>
internal sealed class AppBar
{
    readonly IntPtr _hwnd;
    bool _registered;
    public bool IsRegistered => _registered;
    public uint CallbackMessage { get; private set; }

    public AppBar(IntPtr hwnd) => _hwnd = hwnd;

    Native.APPBARDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
        hWnd = _hwnd,
        uCallbackMessage = CallbackMessage,
        uEdge = Native.ABE_BOTTOM,
    };

    public void Register()
    {
        if (_registered) return;
        CallbackMessage = Native.RegisterWindowMessage("NovaBar.AppBarMessage");
        var d = Data();
        _registered = Native.SHAppBarMessage(Native.ABM_NEW, ref d) != UIntPtr.Zero;
    }

    /// <summary>
    /// Reserves heightPx at the bottom of the primary screen; returns the reserved rect.
    /// hugBottom: claim the very bottom of the screen. Used while the Windows taskbar is hidden: it is still
    /// registered on the bottom edge, and Windows would otherwise sometimes stack the dock on top of it
    /// (48 px too high) whenever it counts the hidden taskbar's space.
    /// </summary>
    public Native.RECT SetPos(int heightPx, bool hugBottom)
    {
        int sw = Native.GetSystemMetrics(0), sh = Native.GetSystemMetrics(1);
        var d = Data();
        d.rc = new Native.RECT { Left = 0, Top = sh - heightPx, Right = sw, Bottom = sh };
        if (!_registered) return d.rc;
        Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref d);
        if (hugBottom) { d.rc.Left = 0; d.rc.Right = sw; d.rc.Bottom = sh; }
        d.rc.Top = d.rc.Bottom - heightPx;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref d);
        return d.rc;
    }

    public void Unregister()
    {
        if (!_registered) return;
        var d = Data();
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref d);
        _registered = false;
    }
}

/// <summary>Hides the Windows taskbar and always puts it back on exit (state survives crashes).</summary>
internal static class TaskbarHider
{
    static readonly string StateFile = System.IO.Path.Combine(Config.Dir, "taskbar-state.txt");
    static bool _hidden;
    static int _original;
    public static bool Peeking { get; private set; }
    public static bool IsHidden => _hidden;

    static IntPtr Tray => Native.FindWindow("Shell_TrayWnd", null);

    static IEnumerable<IntPtr> AllTrays()
    {
        var t = Tray;
        if (t != IntPtr.Zero) yield return t;
        IntPtr s = IntPtr.Zero;
        while ((s = Native.FindWindowEx(IntPtr.Zero, s, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) yield return s;
    }

    static int GetState(IntPtr tray)
    {
        var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = tray };
        return (int)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d);
    }

    static void SetState(IntPtr tray, int state)
    {
        var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = tray, lParam = (IntPtr)state };
        Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
    }

    public static void Hide()
    {
        var tray = Tray;
        if (tray == IntPtr.Zero) return;
        if (!_hidden)
        {
            // If a previous run crashed, the file holds the user's real setting.
            if (!(File.Exists(StateFile) && int.TryParse(File.ReadAllText(StateFile), out _original)))
            {
                _original = GetState(tray);
                try { Directory.CreateDirectory(Config.Dir); File.WriteAllText(StateFile, _original.ToString()); } catch { }
            }
            SetState(tray, Native.ABS_AUTOHIDE | (_original & Native.ABS_ALWAYSONTOP));
            _hidden = true;
        }
        Peeking = false;
        foreach (var t in AllTrays()) Native.ShowWindow(t, Native.SW_HIDE);
    }

    /// <summary>Called by the timer: Windows likes to bring the taskbar back (Start menu, explorer restarts).</summary>
    public static void EnsureHidden(IntPtr foreground)
    {
        if (!_hidden || Peeking) return;
        if (IsShellUi(foreground)) return; // Start / search / tray flyout open
        foreach (var t in AllTrays())
            if (Native.IsWindowVisible(t)) Native.ShowWindow(t, Native.SW_HIDE);
    }

    static string ClassOf(IntPtr h)
    {
        var sb = new System.Text.StringBuilder(64);
        Native.GetClassName(h, sb, 64);
        return sb.ToString();
    }

    /// <summary>Start, search, the taskbar itself, the hidden-icons flyout or a tray icon's menu.</summary>
    public static bool IsShellUi(IntPtr foreground)
    {
        if (ClassOf(foreground) is "Windows.UI.Core.CoreWindow" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "XamlExplorerHostIslandWindow" or "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow")
            return true;
        var menu = Native.FindWindow("#32768", null); // a tray icon's right-click menu
        return menu != IntPtr.Zero && Native.IsWindowVisible(menu);
    }

    /// <summary>The hidden-icons flyout, or a tray icon's right-click menu, is on screen.</summary>
    public static bool TrayFlyoutOpen()
    {
        foreach (var cls in new[] { "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow", "#32768" })
        {
            var h = Native.FindWindow(cls, null);
            if (h != IntPtr.Zero && Native.IsWindowVisible(h)) return true;
        }
        return false;
    }

    public static bool IsTaskbar(IntPtr h) => ClassOf(h) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    /// <summary>
    /// "Show tray icons": opens Windows' hidden-icons flyout on its own, next to the dock, while the Windows
    /// taskbar itself stays hidden. Win+B gives the (invisible) notification area keyboard focus, then Enter
    /// opens the flyout.
    /// </summary>
    public static async void OpenTray()
    {
        if (!_hidden) return;
        Peeking = true;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt == 1)
            {
                // fallback: some Windows builds only accept Win+B while the taskbar window is shown
                foreach (var t in AllTrays()) Native.ShowWindow(t, Native.SW_SHOWNA);
            }
            Native.TapKeys(Native.VK_LWIN, (byte)'B');
            // Only press Enter if the taskbar really has focus, so the key can never land in another app.
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(60);
                if (ClassOf(Native.GetForegroundWindow()) != "Shell_TrayWnd") continue;
                Native.TapKeys(0x0D /* VK_RETURN */);
                // keep the taskbar out of sight: the flyout is a window of its own and stays open
                for (int j = 0; j < 15 && !TrayFlyoutOpen(); j++) await Task.Delay(40);
                foreach (var t in AllTrays()) Native.ShowWindow(t, Native.SW_HIDE);
                return;
            }
        }
    }

    public static void EndPeek()
    {
        if (!Peeking) return;
        Peeking = false;
        // close the flyout if it's still open (Esc only when the flyout itself has focus)
        if (ClassOf(Native.GetForegroundWindow()) is "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow")
            Native.TapKeys(0x1B /* VK_ESCAPE */);
        if (_hidden) foreach (var t in AllTrays()) Native.ShowWindow(t, Native.SW_HIDE);
    }

    public static void ExplorerRestarted() { _hidden = false; Hide(); }

    public static void Restore()
    {
        if (!_hidden) { RestoreFromFile(); return; }
        var tray = Tray;
        if (tray != IntPtr.Zero) SetState(tray, _original);
        foreach (var t in AllTrays()) Native.ShowWindow(t, Native.SW_SHOWNA);
        _hidden = false;
        Peeking = false;
        try { File.Delete(StateFile); } catch { }
    }

    /// <summary>Repairs the taskbar after a crash / kill (NovaBar.exe --restore).</summary>
    public static void RestoreFromFile()
    {
        if (!File.Exists(StateFile)) return;
        var tray = Tray;
        if (tray != IntPtr.Zero && int.TryParse(File.ReadAllText(StateFile), out int s)) SetState(tray, s);
        foreach (var t in AllTrays()) Native.ShowWindow(t, Native.SW_SHOWNA);
        try { File.Delete(StateFile); } catch { }
    }
}

/// <summary>CPU / RAM / battery via cheap kernel calls (no PerformanceCounter, no WMI).</summary>
internal sealed class SystemStats
{
    long _idle, _total;

    public double Cpu()
    {
        if (!Native.GetSystemTimes(out long idle, out long kernel, out long user)) return 0;
        long total = kernel + user; // kernel time includes idle
        long dIdle = idle - _idle, dTotal = total - _total;
        _idle = idle; _total = total;
        return dTotal <= 0 ? 0 : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    public static (double pct, double usedGb, double totalGb) Memory()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (!Native.GlobalMemoryStatusEx(ref m)) return (0, 0, 0);
        const double GB = 1024.0 * 1024 * 1024;
        return (m.dwMemoryLoad, (m.ullTotalPhys - m.ullAvailPhys) / GB, m.ullTotalPhys / GB);
    }

    public static (bool present, int pct, bool charging) Battery()
    {
        if (!Native.GetSystemPowerStatus(out var s) || s.BatteryFlag == 128 || s.BatteryFlag == 255 || s.BatteryLifePercent > 100)
            return (false, 0, false);
        return (true, s.BatteryLifePercent, s.ACLineStatus == 1);
    }
}

/// <summary>Optional weather from open-meteo.com (no key). Only created if lat/lon are configured.</summary>
internal sealed class Weather
{
    static HttpClient _http => Net.Http;

    public async Task<(string glyph, string temp)?> FetchAsync(double lat, double lon, string unit)
    {
        try
        {
            string u = unit.StartsWith("f", StringComparison.OrdinalIgnoreCase) ? "fahrenheit" : "celsius";
            string url = FormattableString.Invariant(
                $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.###}&longitude={lon:0.###}&current=temperature_2m,weather_code,is_day&temperature_unit={u}");
            await using var s = await _http.GetStreamAsync(url);
            using var doc = await JsonDocument.ParseAsync(s);
            var cur = doc.RootElement.GetProperty("current");
            double t = cur.GetProperty("temperature_2m").GetDouble();
            int code = cur.GetProperty("weather_code").GetInt32();
            bool day = cur.TryGetProperty("is_day", out var d) && d.GetInt32() == 1;
            string glyph = code switch
            {
                0 => day ? "☀" : "☾",
                1 or 2 or 3 => "⛅",
                45 or 48 => "≋",
                >= 71 and <= 77 or 85 or 86 => "❄",
                >= 95 => "⚡",
                _ => "☂",
            };
            return (glyph, $"{Math.Round(t)}°");
        }
        catch (Exception ex) { App.Log("weather: " + ex.Message); return null; }
    }
}
