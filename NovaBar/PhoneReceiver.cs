using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// Android phone → this PC. A phone's browser can't share the phone's screen, so this uses Windows' own
/// Miracast receiver, the "Wireless Display" app (a free optional Windows feature): the phone casts with its
/// Smart View / Screen cast button, and Windows asks you to allow it (and can ask for a PIN).
/// Safety: the PC can only be found for casting while NovaBar has the Wireless Display app open. NovaBar
/// closes it when you press Stop in Customize and, as safety nets, at the time limit, when the PC is locked
/// or the screen turns off, and when NovaBar exits. Nothing is installed or changed behind your back: adding
/// the feature and the projection settings are done in Windows' own Settings.
/// </summary>
internal sealed class PhoneReceiver
{
    /// <summary>The Wireless Display (Connect) app's package family.</summary>
    const string Family = "Microsoft.PPIProjection_cw5n1h2txyewy";
    const string EnglishName = "Wireless Display";

    readonly MainWindow _main;
    readonly DispatcherTimer _timer;
    string? _appId;
    long _nameSearchAt = long.MinValue;
    bool _searching;
    int _minutes;
    long _startedAt;

    public bool Running { get; private set; }
    public DateTime EndsAt { get; private set; }
    /// <summary>Why it stopped or couldn't start; shown in Customize.</summary>
    public string? Note { get; private set; }
    /// <summary>Raised on the UI thread when anything above changes, and every 2 seconds while receiving.</summary>
    public event Action? Changed;

    public PhoneReceiver(MainWindow main)
    {
        _main = main;
        _timer = new DispatcherTimer(DispatcherPriority.Background, main.Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => OnTimer();
    }

    /// <summary>The name your phone lists this PC under.</summary>
    public static string PcName
    {
        get { try { return System.Net.Dns.GetHostName(); } catch { return Environment.MachineName; } }
    }

    /// <summary>Whether Windows' Wireless Display app is installed. Cheap; safe to call often.</summary>
    public bool Installed
    {
        get
        {
            _appId ??= PackagedApps.AppIdsOfFamily(Family).FirstOrDefault();
            if (_appId == null) SearchByName();
            return _appId != null;
        }
    }

    /// <summary>Fallback in case the app's package is named differently: look it up by name in the Start
    /// menu's app list (on its own thread, at most every 5 seconds).</summary>
    void SearchByName()
    {
        if (_searching || Environment.TickCount64 - _nameSearchAt < 5000) return;
        _searching = true;
        _nameSearchAt = Environment.TickCount64;
        var t = new Thread(() =>
        {
            string? id = PackagedApps.FindByName(EnglishName);
            _main.Dispatcher.BeginInvoke(() =>
            {
                _searching = false;
                if (id != null && _appId == null) { _appId = id; Changed?.Invoke(); }
            });
        }) { IsBackground = true, Name = "NovaBar app lookup" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>Opens Windows' Wireless Display app, so the phone can find this PC.</summary>
    public void Start()
    {
        if (Running || !Installed) return;
        Note = null;
        try
        {
            PackagedApps.Activate(_appId!);
        }
        catch (Exception ex)
        {
            App.Log("wireless display: " + ex.Message);
            Note = "Windows' Wireless Display app couldn't be opened: " + ex.Message;
            Changed?.Invoke();
            return;
        }
        _minutes = _main.Cfg.MirrorMinutes;
        EndsAt = DateTime.Now.AddMinutes(_minutes);
        Running = true;
        _startedAt = Environment.TickCount64;
        _timer.Start();
        Changed?.Invoke();
    }

    /// <summary>Closes the Wireless Display app: the PC can't be found for casting any more, and a phone
    /// that's casting is disconnected. <paramref name="note"/> says why (null = you stopped it).</summary>
    public void Stop(string? note, bool toast = false)
    {
        if (!Running) return;
        Running = false;
        _timer.Stop();
        if (_appId != null)
            foreach (var p in PackagedApps.ProcessesOf(_appId))
                using (p)
                {
                    try { p.Kill(); } catch (Exception ex) { App.Log("wireless display stop: " + ex.Message); }
                }
        Note = note;
        if (toast && note != null) _main.ShowMirrorToast("Phone mirroring ended", note);
        Changed?.Invoke();
    }

    void OnTimer()
    {
        if (!Running) return;
        if (DateTime.Now >= EndsAt)
        {
            Stop($"The {ScreenMirror.MinutesText(_minutes)} time limit was reached.", toast: true);
            return;
        }
        if (Environment.TickCount64 - _startedAt < 8000) { Changed?.Invoke(); return; } // still opening
        var procs = PackagedApps.ProcessesOf(_appId!);
        if (procs.Count == 0)
        {
            Running = false; // you closed the Wireless Display window yourself
            _timer.Stop();
            Note = "The Wireless Display window was closed, so this PC can't be found for casting any more.";
        }
        foreach (var p in procs) p.Dispose();
        Changed?.Invoke();
    }
}

/// <summary>Packaged (Store / system) apps: find one, start it, and find its processes, with plain Windows calls.</summary>
internal static unsafe class PackagedApps
{
    /// <summary>The app IDs ("family!app") of an installed package family; empty if it isn't installed.</summary>
    public static List<string> AppIdsOfFamily(string family)
    {
        var result = new List<string>();
        try
        {
            uint count = 0, length = 0;
            int rc = GetPackagesByPackageFamily(family, ref count, null, ref length, null);
            if (count == 0 || rc != 122 /* ERROR_INSUFFICIENT_BUFFER */) return result;
            var names = new IntPtr[count];
            var buffer = new char[length];
            fixed (IntPtr* n = names)
            fixed (char* b = buffer)
            {
                if (GetPackagesByPackageFamily(family, ref count, n, ref length, b) != 0) return result;
                for (int i = 0; i < count; i++)
                {
                    string fullName = Marshal.PtrToStringUni(n[i])!;
                    if (OpenPackageInfoByFullName(fullName, 0, out var info) != 0) continue;
                    try
                    {
                        uint size = 0, ids = 0;
                        if (GetPackageApplicationIds(info, ref size, null, out ids) != 122 || size == 0) continue;
                        var bytes = new byte[size];
                        fixed (byte* p = bytes)
                        {
                            if (GetPackageApplicationIds(info, ref size, p, out ids) != 0) continue;
                            var ptrs = (IntPtr*)p; // an array of string pointers into the same buffer
                            for (int k = 0; k < ids; k++) result.Add(Marshal.PtrToStringUni(ptrs[k])!);
                        }
                    }
                    finally { ClosePackageInfo(info); }
                }
            }
        }
        catch (Exception ex) { App.Log("packaged app lookup: " + ex.Message); }
        return result;
    }

    /// <summary>An app's ID by its name in the Start menu's app list. Call on an STA thread.</summary>
    public static string? FindByName(string name)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (dynamic item in folder.Items())
            {
                string itemName = item.Name, path = item.Path;
                if (string.Equals(itemName, name, StringComparison.OrdinalIgnoreCase) && path.Contains('!')) return path;
            }
        }
        catch (Exception ex) { App.Log("app list lookup: " + ex.Message); }
        return null;
    }

    static readonly Guid CLSID_ApplicationActivationManager = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");
    static readonly Guid IID_IApplicationActivationManager = new("2e941141-7f97-4756-ba1d-9decde894a3d");

    /// <summary>Starts (or brings forward) a packaged app, the way the Start menu does. Returns its process id.</summary>
    public static uint Activate(string appId)
    {
        int hr = CoCreateInstance(CLSID_ApplicationActivationManager, IntPtr.Zero, 4 /* CLSCTX_LOCAL_SERVER */, IID_IApplicationActivationManager, out var mgr);
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            uint pid = 0;
            fixed (char* id = appId)
            fixed (char* args = "")
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, char*, char*, int, uint*, int>)(*(IntPtr**)mgr)[3])(mgr, id, args, 0, &pid); // ActivateApplication
            Marshal.ThrowExceptionForHR(hr);
            return pid;
        }
        finally { Marshal.Release(mgr); }
    }

    /// <summary>The running processes that belong to a packaged app. Dispose them.</summary>
    public static List<Process> ProcessesOf(string appId)
    {
        var result = new List<Process>();
        var buffer = new char[512];
        foreach (var p in Process.GetProcesses())
        {
            bool mine = false;
            IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)p.Id);
            if (h != IntPtr.Zero)
            {
                try
                {
                    uint len = (uint)buffer.Length;
                    fixed (char* b = buffer)
                        mine = GetApplicationUserModelId(h, ref len, b) == 0 && len > 1 &&
                               appId.AsSpan().Equals(buffer.AsSpan(0, (int)len - 1), StringComparison.OrdinalIgnoreCase);
                }
                finally { Native.CloseHandle(h); }
            }
            if (mine) result.Add(p);
            else p.Dispose();
        }
        return result;
    }

    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr obj);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr* fullNames, ref uint bufferLength, char* buffer);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int OpenPackageInfoByFullName(string fullName, uint reserved, out IntPtr info);
    [DllImport("kernel32.dll")] static extern int GetPackageApplicationIds(IntPtr info, ref uint bufferLength, byte* buffer, out uint count);
    [DllImport("kernel32.dll")] static extern int ClosePackageInfo(IntPtr info);
    [DllImport("kernel32.dll")] static extern int GetApplicationUserModelId(IntPtr process, ref uint length, char* id);
}
