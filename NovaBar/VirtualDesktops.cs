using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace NovaBar;

/// <summary>
/// Windows' virtual desktops (Task View's "Desktop 1, Desktop 2…"). The list and the current desktop are read from
/// where Explorer keeps them (HKCU\…\Explorer\VirtualDesktops), and Windows tells NovaBar the moment they change, so
/// there's no polling. Switching, adding and closing use Windows' own keyboard shortcuts (Win+Ctrl+←/→, Win+Ctrl+D,
/// Win+Ctrl+F4), not Explorer's private desktop interfaces, which change with Windows updates.
/// </summary>
internal sealed class VirtualDesktops : IDisposable
{
    const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    public sealed record Desktop(Guid Id, string Name);

    /// <summary>Raised on the thread that created this object, after the list or the current desktop changed.</summary>
    public event Action? Changed;

    public IReadOnlyList<Desktop> All { get; private set; } = [];
    /// <summary>0-based index of the desktop on screen (0 if unknown).</summary>
    public int Current { get; private set; }

    readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    readonly AutoResetEvent _signal = new(false);
    SafeRegistryHandle? _key;
    RegisteredWaitHandle? _wait;
    int _pending;
    bool _disposed;

    public VirtualDesktops()
    {
        Read();
        Watch();
    }

    /// <summary>"Desktop 2", or the name you gave it in Task View.</summary>
    public string NameOf(int i) => i >= 0 && i < All.Count && All[i].Name.Length > 0 ? All[i].Name : $"Desktop {i + 1}";

    void Read()
    {
        var list = new List<Desktop>();
        int current = 0;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (k?.GetValue("VirtualDesktopIDs") is byte[] ids)
            {
                Guid cur = k.GetValue("CurrentVirtualDesktop") is byte[] c && c.Length == 16 ? new Guid(c) : Guid.Empty;
                for (int i = 0; i + 16 <= ids.Length; i += 16)
                {
                    var id = new Guid(ids.AsSpan(i, 16));
                    string name = "";
                    using (var d = k.OpenSubKey($@"Desktops\{id:B}")) name = (d?.GetValue("Name") as string)?.Trim() ?? "";
                    if (id == cur) current = list.Count;
                    list.Add(new Desktop(id, name));
                }
            }
        }
        catch (Exception ex) { App.Log("desktops: " + ex.Message); }
        if (list.Count == 0) list.Add(new Desktop(Guid.Empty, "")); // the key appears once a second desktop has ever been made
        All = list;
        Current = Math.Clamp(current, 0, list.Count - 1);
    }

    // ───────────────────────────── change notification ─────────────────────────────

    [DllImport("advapi32.dll")]
    static extern int RegOpenKeyEx(IntPtr root, string subKey, int options, int access, out SafeRegistryHandle result);
    [DllImport("advapi32.dll")]
    static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, uint filter, SafeWaitHandle evt, bool async);

    static readonly IntPtr HKEY_CURRENT_USER = unchecked((IntPtr)(int)0x80000001);
    const int KEY_NOTIFY = 0x0010, KEY_READ = 0x20019;
    const uint REG_NOTIFY_CHANGE_NAME = 1, REG_NOTIFY_CHANGE_LAST_SET = 4, REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

    void Watch()
    {
        if (_key == null || _key.IsInvalid)
        {
            // Explorer creates the key the first time a second desktop is made: watch Explorer's key until then
            if (RegOpenKeyEx(HKEY_CURRENT_USER, KeyPath, 0, KEY_NOTIFY | KEY_READ, out var k) != 0
                && RegOpenKeyEx(HKEY_CURRENT_USER, @"Software\Microsoft\Windows\CurrentVersion\Explorer", 0, KEY_NOTIFY | KEY_READ, out k) != 0)
                return;
            _key = k;
        }
        RegNotifyChangeKeyValue(_key, true, REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC, _signal.SafeWaitHandle, true);
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => OnSignal(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    void OnSignal()
    {
        if (_disposed) return;
        _wait?.Unregister(null);
        Watch(); // re-arm first, so nothing is missed meanwhile
        // Explorer writes several values per change: tell the UI once, a moment later
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        Task.Delay(60).ContinueWith(_ =>
        {
            Volatile.Write(ref _pending, 0);
            if (_disposed) return;
            if (_ui != null) _ui.Post(_ => Refresh(), null);
            else Refresh();
        });
    }

    void Refresh()
    {
        if (_disposed) return;
        var before = (All.Count, Current, string.Join("|", All.Select(d => d.Name)));
        Read();
        if (before != (All.Count, Current, string.Join("|", All.Select(d => d.Name)))) Changed?.Invoke();
    }

    // ───────────────────────────── switching ─────────────────────────────

    const byte VK_LWIN = 0x5B, VK_CONTROL = 0x11, VK_LEFT = 0x25, VK_RIGHT = 0x27, VK_D = 0x44, VK_F4 = 0x73, VK_TAB = 0x09;
    bool _switching;

    /// <summary>Goes to desktop <paramref name="target"/> (0-based), one Win+Ctrl+arrow step at a time.</summary>
    public async void SwitchTo(int target)
    {
        if (_switching) return;
        Read(); // the freshest position, in case a notification is still on its way
        target = Math.Clamp(target, 0, All.Count - 1);
        int steps = target - Current;
        if (steps == 0) return;
        _switching = true;
        try
        {
            for (int i = 0; i < Math.Abs(steps); i++)
            {
                Native.TapKeys(VK_LWIN, VK_CONTROL, steps > 0 ? VK_RIGHT : VK_LEFT);
                await Task.Delay(90);
            }
        }
        finally { _switching = false; }
    }

    public void Next() { if (Current < All.Count - 1) SwitchTo(Current + 1); }
    public void Previous() { if (Current > 0) SwitchTo(Current - 1); }

    /// <summary>A new, empty desktop, which Windows switches to.</summary>
    public void Add() => Native.TapKeys(VK_LWIN, VK_CONTROL, VK_D);

    /// <summary>Closes the desktop on screen. Its windows aren't closed: Windows moves them to the desktop next to it.</summary>
    public void CloseCurrent() { if (All.Count > 1) Native.TapKeys(VK_LWIN, VK_CONTROL, VK_F4); }

    /// <summary>Task View: every desktop and window, to drag windows between desktops or rename them.</summary>
    public static void TaskView() => Native.TapKeys(VK_LWIN, VK_TAB);

    public void Dispose()
    {
        _disposed = true;
        _wait?.Unregister(null);
        _key?.Dispose();
        _signal.Dispose();
    }
}
