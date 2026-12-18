using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace NovaBar;

/// <summary>
/// Notices a double-click of the mouse wheel (middle button) over File Explorer or the desktop. A low-level mouse hook
/// on its own thread, so a busy dock never makes the mouse lag: it only looks at middle-button presses, lets every
/// click through untouched, and reads nothing else (no keys, no other clicks, no movement).
/// </summary>
internal sealed class MiddleDoubleClick : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public POINT pt; }
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPhysicalPoint(POINT pt);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

    const int WH_MOUSE_LL = 14, WM_MBUTTONDOWN = 0x0207;
    const uint WM_QUIT = 0x0012, GA_ROOT = 2;

    readonly Action<int, int> _onDouble;
    readonly HookProc _proc;
    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    uint _threadId;
    uint _lastTime;
    POINT _last;
    bool _armed;

    /// <param name="onDouble">Called on the hook thread with the click's physical screen position: keep it short.</param>
    public MiddleDoubleClick(Action<int, int> onDouble)
    {
        _onDouble = onDouble;
        _proc = OnMouse;
        _thread = new Thread(Loop) { IsBackground = true, Name = "NovaBar wheel watch" };
        _thread.Start();
        _ready.Wait(2000);
    }

    void Loop()
    {
        _threadId = Native.GetCurrentThreadId();
        var hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        _ready.Set();
        if (hook == IntPtr.Zero) { App.Log("wheel watch: hook failed " + Marshal.GetLastWin32Error()); return; }
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { } // the hook needs a message loop on its thread
        UnhookWindowsHookEx(hook);
    }

    IntPtr OnMouse(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && (int)w == WM_MBUTTONDOWN)
        {
            var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            int cx = Math.Max(4, Native.GetSystemMetrics(36 /* SM_CXDOUBLECLK */)), cy = Math.Max(4, Native.GetSystemMetrics(37));
            bool isDouble = _armed && ms.time - _lastTime <= GetDoubleClickTime()
                            && Math.Abs(ms.pt.X - _last.X) <= cx && Math.Abs(ms.pt.Y - _last.Y) <= cy;
            if (isDouble)
            {
                _armed = false;
                if (OverFiles(ms.pt)) _onDouble(ms.pt.X, ms.pt.Y);
            }
            else { _armed = true; _lastTime = ms.time; _last = ms.pt; }
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    /// <summary>Only File Explorer windows and the desktop: a wheel double-click anywhere else is left alone.</summary>
    static bool OverFiles(POINT pt)
    {
        var h = WindowFromPhysicalPoint(pt);
        if (h == IntPtr.Zero) return false;
        var root = Native.GetAncestor(h, GA_ROOT);
        var sb = new StringBuilder(64);
        Native.GetClassName(root, sb, sb.Capacity);
        return sb.ToString() is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _ready.Dispose();
    }
}

/// <summary>
/// Which file is under a screen point in File Explorer or on the desktop. Windows' accessibility interface (UI
/// Automation) finds the item there and selects it, as a click would; Explorer's own scripting interface then gives
/// the selected item's full path. Requiring the two to agree on the name means the wrong file is never picked.
/// </summary>
internal static class ShellFileAt
{
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPhysicalPoint(POINT pt);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    /// <summary>The file's full path, or null when the point isn't on a file (empty space, a folder, a drive…).</summary>
    public static Task<string?> FindAsync(int x, int y) => StaThread.Run(() =>
    {
        SetThreadDpiAwarenessContext(-4); // per-monitor aware: the point is in physical pixels
        try { return Find(x, y); }
        catch (Exception ex) { App.Log("wheel find: " + ex.Message); return null; }
    });

    static string? Find(int x, int y)
    {
        var root = Native.GetAncestor(WindowFromPhysicalPoint(new POINT { X = x, Y = y }), 2);
        var sb = new StringBuilder(64);
        Native.GetClassName(root, sb, sb.Capacity);
        bool explorer = sb.ToString() is "CabinetWClass" or "ExploreWClass";

        var el = AutomationElement.FromPoint(new System.Windows.Point(x, y));
        var walker = TreeWalker.ControlViewWalker;
        for (int i = 0; el != null && i < 5; i++)
        {
            var type = el.Current.ControlType;
            if (type == ControlType.ListItem || type == ControlType.DataItem) break;
            if (type == ControlType.List || type == ControlType.Pane || type == ControlType.Window || type == ControlType.Tree) return null; // not on an item
            el = walker.GetParent(el);
        }
        if (el == null) return null;
        var ct = el.Current.ControlType;
        if (ct != ControlType.ListItem && ct != ControlType.DataItem) return null;
        string name = el.Current.Name;
        if (string.IsNullOrEmpty(name)) return null;
        if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sel)) ((SelectionItemPattern)sel).Select();
        else return null;

        // Explorer applies the selection right away; give it a moment if it's busy
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var path = explorer ? FromExplorer(root, name) : FromDesktop(name);
            if (path != null) return path;
            Thread.Sleep(60);
        }
        return null;
    }

    static string? FromExplorer(IntPtr root, string name)
    {
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return null;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic windows = shell.Windows();
            int n = windows.Count;
            for (int i = 0; i < n; i++)
            {
                try
                {
                    object? item = windows.Item(i);
                    if (item is null) continue;
                    dynamic w = item;
                    if (new IntPtr((long)w.HWND) != root) continue; // every tab of a window shares its HWND
                    if (Selected(w.Document, name) is { } path) return path;
                }
                catch { } // a window closing meanwhile
            }
            return null;
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    /// <summary>
    /// Selects <paramref name="path"/> in every File Explorer window showing its folder, so after a conversion your eye
    /// lands on the new file right where the old one was. Explorer needs a moment to list a new file: tries for ~3 s.
    /// </summary>
    public static Task<bool> SelectInExplorerAsync(string path) => StaThread.Run(() =>
    {
        string dir = Path.GetDirectoryName(path) ?? "", name = Path.GetFileName(path);
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return false;
        for (int attempt = 0; attempt < 16; attempt++)
        {
            bool seen = false, done = false;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic windows = shell.Windows();
                int n = windows.Count;
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        object? o = windows.Item(i);
                        if (o is null) continue;
                        dynamic w = o;
                        dynamic doc = w.Document;
                        if (!string.Equals((string)doc.Folder.Self.Path, dir, StringComparison.OrdinalIgnoreCase)) continue;
                        seen = true;
                        object? item = doc.Folder.ParseName(name);
                        if (item is null) continue;
                        // ParseName reads the disk, so the view may not list the file yet; then SelectItem quietly does nothing
                        doc.SelectItem(item, 1 | 4 | 8 | 16); // select, deselect others, scroll into view, focus
                        foreach (dynamic sel in doc.SelectedItems())
                            if (string.Equals((string)sel.Path, path, StringComparison.OrdinalIgnoreCase)) done = true;
                    }
                    catch { }
                }
            }
            catch (Exception ex) { App.Log("convert select: " + ex.Message); return false; }
            finally { Marshal.FinalReleaseComObject(shell); }
            if (done || !seen) return done;
            Thread.Sleep(250);
        }
        return false;
    });

    /// <summary>The one selected item of a folder view, if its name is the one that was clicked and it's a file.</summary>
    static string? Selected(dynamic view, string name)
    {
        dynamic items = view.SelectedItems();
        if ((int)items.Count != 1) return null;
        dynamic item = items.Item(0);
        string itemName = item.Name, path = item.Path;
        if (!string.Equals(itemName, name, StringComparison.CurrentCultureIgnoreCase)) return null;
        return File.Exists(path) ? path : null; // folders, drives, Control Panel items: not files
    }

    // the desktop isn't in Shell.Application.Windows(): reach its folder view through IShellWindows.FindWindowSW
    static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    static readonly Guid IID_IShellWindows = new("85CB6900-4D95-11CF-960C-0080C7F4EE85");
    static readonly Guid IID_IServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    static readonly Guid IID_IDispatch = new("00020400-0000-0000-C000-000000000046");

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct VARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public long value; }

    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint ctx, in Guid iid, out IntPtr ppv);

    static unsafe string? FromDesktop(string name)
    {
        IntPtr windows = 0, disp = 0, provider = 0, browser = 0, view = 0, folderView = 0;
        try
        {
            if (CoCreateInstance(CLSID_ShellWindows, 0, 0x4 | 0x1 /* LOCAL_SERVER | INPROC_SERVER */, IID_IShellWindows, out windows) < 0) return null;
            var loc = new VARIANT { vt = 3 /* VT_I4 */, value = 0 /* CSIDL_DESKTOP */ };
            var empty = default(VARIANT);
            int hwnd;
            // IShellWindows::FindWindowSW(loc, locRoot, SWC_DESKTOP, &hwnd, SWFO_NEEDDISPATCH, &disp)
            var find = (delegate* unmanaged[Stdcall]<IntPtr, VARIANT*, VARIANT*, int, int*, int, IntPtr*, int>)(*(*(IntPtr**)windows + 15));
            if (find(windows, &loc, &empty, 8, &hwnd, 1, &disp) != 0 || disp == 0) return null;
            if (Marshal.QueryInterface(disp, in IID_IServiceProvider, out provider) < 0) return null;
            var sid = SID_STopLevelBrowser; var iidBrowser = IID_IShellBrowser;
            var query = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, IntPtr*, int>)(*(*(IntPtr**)provider + 3));
            if (query(provider, &sid, &iidBrowser, &browser) < 0 || browser == 0) return null;
            // IShellBrowser::QueryActiveShellView
            var active = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(*(IntPtr**)browser + 15));
            if (active(browser, &view) < 0 || view == 0) return null;
            // IShellView::GetItemObject(SVGIO_BACKGROUND, IID_IDispatch) → the view's scripting object (IShellFolderViewDual)
            var iidDisp = IID_IDispatch;
            var getObj = (delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)(*(*(IntPtr**)view + 15));
            if (getObj(view, 0, &iidDisp, &folderView) < 0 || folderView == 0) return null;
            object o = Marshal.GetObjectForIUnknown(folderView);
            try { return Selected((dynamic)o, name); }
            finally { Marshal.ReleaseComObject(o); }
        }
        finally
        {
            foreach (var p in new[] { folderView, view, browser, provider, disp, windows })
                if (p != 0) Marshal.Release(p);
        }
    }
}
