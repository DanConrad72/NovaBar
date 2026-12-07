using System.Runtime.InteropServices;
using System.Windows;

namespace NovaBar;

/// <summary>
/// Closes a menu/flyout when you click anywhere outside it — even in another app.
/// The dock never takes focus (so it doesn't steal it from your apps), which means WPF's own
/// "close on deactivate" never fires. A low-level mouse hook is installed only while
/// something is open, so it costs nothing the rest of the time. Clicks are never blocked.
/// </summary>
internal static class OutsideClick
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

    static readonly HookProc Proc = OnMouse;
    static IntPtr _hook;
    static Action? _close;
    static Func<IntPtr, bool>? _isInside;
    static readonly uint SelfPid = (uint)Environment.ProcessId;

    /// <summary>Default: anything in NovaBar counts as inside (WPF menus handle clicks on the dock themselves).</summary>
    public static bool InOwnProcess(IntPtr rootHwnd)
    {
        Native.GetWindowThreadProcessId(rootHwnd, out uint pid);
        return pid == SelfPid;
    }

    public static void Watch(Action close, Func<IntPtr, bool>? isInside = null)
    {
        CloseCurrent();
        _close = close;
        _isInside = isInside ?? InOwnProcess;
        if (_hook == IntPtr.Zero)
            _hook = SetWindowsHookEx(14 /* WH_MOUSE_LL */, Proc, GetModuleHandle(null), 0);
    }

    /// <summary>Stops watching (call when the menu/flyout closes on its own).</summary>
    public static void Stop(Action? close = null)
    {
        if (close != null && close != _close) return; // a newer popup took over
        _close = null;
        _isInside = null;
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }

    public static void CloseCurrent()
    {
        var c = _close;
        Stop();
        c?.Invoke();
    }

    static IntPtr OnMouse(int code, IntPtr w, IntPtr l)
    {
        int msg = (int)w;
        if (code >= 0 && _close != null && (msg == 0x0201 || msg == 0x0204 || msg == 0x0207)) // L/R/M button down
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            IntPtr root = GetAncestor(WindowFromPoint(info.pt), 2 /* GA_ROOT */);
            if (!(_isInside?.Invoke(root) ?? true))
            {
                var close = _close;
                // never block the click; just close our popup right after
                Application.Current?.Dispatcher.BeginInvoke(() => { Stop(close); close?.Invoke(); });
            }
        }
        return CallNextHookEx(_hook, code, w, l);
    }
}
