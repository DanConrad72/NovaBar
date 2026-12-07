using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaBar;

internal readonly record struct Win(IntPtr Hwnd, uint Pid, string Exe);

/// <summary>Enumerates the windows that belong on a taskbar (same rules as Alt+Tab).</summary>
internal sealed class WindowTracker
{
    readonly uint _selfPid = (uint)Environment.ProcessId;
    Dictionary<uint, string> _pidExe = new(), _nextPidExe = new();
    readonly List<Win> _result = new();
    readonly StringBuilder _sb = new(256);
    readonly Native.EnumWindowsProc _proc, _childProc;
    uint _uwpFramePid, _uwpChildPid;

    public WindowTracker()
    {
        _proc = OnWindow;
        _childProc = OnChild;
    }

    public List<Win> Enumerate()
    {
        _result.Clear();
        _nextPidExe.Clear();
        Native.EnumWindows(_proc, IntPtr.Zero);
        (_pidExe, _nextPidExe) = (_nextPidExe, _pidExe); // drop exited pids
        return _result;
    }

    bool OnWindow(IntPtr h, IntPtr _)
    {
        if (!IsTaskWindow(h)) return true;
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == _selfPid) return true;
        string exe = ExeFor(pid);
        if (exe.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            _uwpFramePid = pid; _uwpChildPid = 0;
            Native.EnumChildWindows(h, _childProc, IntPtr.Zero);
            if (_uwpChildPid != 0) { pid = _uwpChildPid; exe = ExeFor(pid); }
        }
        _result.Add(new Win(h, pid, exe));
        return true;
    }

    bool OnChild(IntPtr h, IntPtr _)
    {
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid != _uwpFramePid) { _uwpChildPid = pid; return false; }
        return true;
    }

    bool IsTaskWindow(IntPtr h)
    {
        if (!Native.IsWindowVisible(h)) return false;
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
        if (!appWindow)
        {
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || (ex & Native.WS_EX_NOACTIVATE) != 0) return false;
            if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return false;
        }
        if (Native.GetWindowTextLength(h) == 0) return false;
        if (Native.IsCloaked(h)) return false;
        _sb.Clear();
        Native.GetClassName(h, _sb, 256);
        string cls = _sb.ToString();
        return cls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow");
    }

    string ExeFor(uint pid)
    {
        if (_nextPidExe.TryGetValue(pid, out var e)) return e;
        if (!_pidExe.TryGetValue(pid, out e))
        {
            e = "";
            IntPtr hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (Native.QueryFullProcessImageName(hp, 0, sb, ref size)) e = sb.ToString();
                Native.CloseHandle(hp);
            }
        }
        _nextPidExe[pid] = e;
        return e;
    }

    public static string Title(IntPtr h)
    {
        int len = Native.GetWindowTextLength(h);
        if (len <= 0) return "";
        var sb = new StringBuilder(len + 1);
        Native.GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool IsFullscreen(IntPtr h)
    {
        if (h == IntPtr.Zero || !Native.GetWindowRect(h, out var r)) return false;
        var sb = new StringBuilder(64);
        Native.GetClassName(h, sb, 64);
        if (sb.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return false;
        int sw = Native.GetSystemMetrics(0), sh = Native.GetSystemMetrics(1);
        return r.Left <= 0 && r.Top <= 0 && r.Right >= sw && r.Bottom >= sh;
    }
}

/// <summary>Small, frozen icon bitmaps cached per executable.</summary>
internal static class IconCache
{
    const int Size = 64;
    static readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? ForExe(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return null;
        if (_icons.TryGetValue(exe, out var img)) return img;
        img = null;
        try
        {
            var icons = new IntPtr[1];
            var ids = new uint[1];
            if (File.Exists(exe) && Native.PrivateExtractIcons(exe, 0, Size, Size, icons, ids, 1, 0) > 0 && icons[0] != IntPtr.Zero)
            {
                img = FromHIcon(icons[0]);
                Native.DestroyIcon(icons[0]);
            }
        }
        catch { }
        if (img == null && (File.Exists(exe) || Directory.Exists(exe)))
        {
            var info = new Native.SHFILEINFO();
            Native.SHGetFileInfo(exe, 0, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.SHFILEINFO>(), Native.SHGFI_ICON | Native.SHGFI_LARGEICON);
            if (info.hIcon != IntPtr.Zero) { img = FromHIcon(info.hIcon); Native.DestroyIcon(info.hIcon); }
        }
        if (img != null) _icons[exe] = img; // don't cache failures: window icon fallback may succeed
        return img;
    }

    public static ImageSource? ForWindow(IntPtr hwnd)
    {
        IntPtr h = IntPtr.Zero;
        Native.SendMessageTimeout(hwnd, Native.WM_GETICON, (IntPtr)1, IntPtr.Zero, 2, 100, out h);
        if (h == IntPtr.Zero) Native.SendMessageTimeout(hwnd, Native.WM_GETICON, (IntPtr)2, IntPtr.Zero, 2, 100, out h);
        if (h == IntPtr.Zero) h = Native.GetClassLongPtr(hwnd, Native.GCLP_HICON);
        if (h == IntPtr.Zero) h = Native.GetClassLongPtr(hwnd, Native.GCLP_HICONSM);
        return h == IntPtr.Zero ? null : FromHIcon(h); // not owned by us: don't destroy
    }

    static ImageSource? FromHIcon(IntPtr h)
    {
        try
        {
            var bmp = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>Forget icons/names of apps that are no longer on the dock (keeps memory flat over days).</summary>
    public static void Prune(IEnumerable<string> keep)
    {
        var set = new HashSet<string>(keep.Where(k => !string.IsNullOrEmpty(k)), StringComparer.OrdinalIgnoreCase);
        foreach (var k in _icons.Keys.Where(k => !set.Contains(k)).ToList()) _icons.Remove(k);
        foreach (var k in _names.Keys.Where(k => !set.Contains(k)).ToList()) _names.Remove(k);
    }

    public static string NameFor(string exe, string fallback)
    {
        if (string.IsNullOrEmpty(exe)) return fallback;
        if (_names.TryGetValue(exe, out var n)) return n;
        string file = System.IO.Path.GetFileNameWithoutExtension(exe);
        n = file;
        if (file.Equals("explorer", StringComparison.OrdinalIgnoreCase)) n = "File Explorer";
        else
        {
            try
            {
                var desc = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(desc) && desc.Length < 40) n = desc;
            }
            catch { }
        }
        if (string.IsNullOrEmpty(n)) n = fallback;
        _names[exe] = n;
        return n;
    }
}
