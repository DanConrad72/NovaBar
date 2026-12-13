using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NovaBar;

public partial class App : Application
{
    Mutex? _mutex;
    EventWaitHandle? _exitSignal;
    MainWindow? _main;
    bool _cleanedUp, _isDock;
    public static bool SafeMode { get; private set; }
    /// <summary>Dev aid: "--snapshot out.png" renders the dock to an image and exits.</summary>
    public static string? SnapshotPath { get; private set; }
    public static bool SnapshotSettings { get; private set; }
    /// <summary>Dev aid: "--perf-snapshot out.png" renders the Performance window (after a few live readings).</summary>
    public static bool SnapshotPerf { get; private set; }
    /// <summary>Dev aid: no Claude usage / weather requests.</summary>
    public static bool NoNetwork { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args.Select(a => a.ToLowerInvariant()).ToArray();

        if (args.Contains("--exit"))
        {
            if (EventWaitHandle.TryOpenExisting("NovaBar.Exit", out var ev)) ev.Set();
            Shutdown();
            return;
        }
        if (args.Contains("--restore"))
        {
            TaskbarHider.RestoreFromFile();
            DesktopIconsSwitch.Set(true); // in case the drawer had hidden them
            try { File.Delete(System.IO.Path.Combine(Config.Dir, "desktop-icons-hidden.txt")); } catch { }
            Shutdown();
            return;
        }

        int dp = Array.IndexOf(args, "--desktop-preview"); // dev aid: list the tidy groups without moving anything
        if (dp >= 0 && dp + 1 < e.Args.Length)
        {
            File.WriteAllLines(e.Args[dp + 1], DesktopOrganizer.Preview().Select(i => $"{i.X,5},{i.Y,5} | {i.Group,-14} | {i.Name}"));
            Shutdown();
            return;
        }
        int rc = Array.IndexOf(args, "--claude-renew-check"); // dev aid: run the login renewal once, report the outcome
        if (rc >= 0 && rc + 1 < e.Args.Length)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var outcome = Task.Run(() => ClaudeLogin.RenewAsync(null)).GetAwaiter().GetResult();
            File.WriteAllText(e.Args[rc + 1], $"claude: {ClaudeLogin.FindClaude() ?? "(not found)"}\noutcome: {outcome}\nms: {sw.ElapsedMilliseconds}\n");
            Shutdown();
            return;
        }
        if (args.Contains("--tidy-desktop")) { Log("tidy: " + DesktopOrganizer.Tidy(args.Contains("--right"))); Shutdown(); return; }
        if (args.Contains("--undo-desktop")) { Log("undo tidy: " + DesktopOrganizer.Undo()); Shutdown(); return; }

        if (args.Contains("--install"))
        {
            Install(launch: !args.Contains("--no-launch"));
            Shutdown();
            return;
        }
        // Someone double-clicked a downloaded NovaBar.exe: offer to install it (or to update the installed copy).
        if (e.Args.Length == 0 && !Installer.IsInstalledCopy)
        {
            bool update = File.Exists(Installer.InstalledExe);
            var answer = MessageBox.Show(update
                    ? "Update the installed NovaBar to this version?\nYour settings are kept.\n\nYes: update    No: just run this copy"
                    : "Install NovaBar on this PC?\n\nIt adds a Desktop and Start menu icon and starts with Windows. " +
                      "No admin rights needed, and you can uninstall it any time from Settings → Apps.\n\n" +
                      "Yes: install    No: just try it without installing",
                "NovaBar", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes) Install(launch: true);
            if (answer != MessageBoxResult.No) { Shutdown(); return; }
        }
        if (args.Contains("--uninstall"))
        {
            if (MessageBox.Show("Remove NovaBar from this PC?\nYour Windows taskbar will come back.", "NovaBar",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                Installer.Uninstall();
            Shutdown();
            return;
        }

        _mutex = new Mutex(true, "NovaBar.SingleInstance", out bool first);
        if (!first && args.Contains(Autostart.Arg)) { Shutdown(); return; } // already running: nothing to do
        if (!first)
        {
            // NovaBar is already running: clicking its icon again opens the Customize window.
            AllowSetForegroundWindow(-1); // let the running dock bring its window to the front
            if (EventWaitHandle.TryOpenExisting("NovaBar.Customize", out var cust)) { cust.Set(); cust.Dispose(); }
            Shutdown();
            return;
        }
        bool openCustomize = args.Contains("--customize");

        int snap = Array.IndexOf(args, "--snapshot");
        if (snap >= 0 && snap + 1 < e.Args.Length) SnapshotPath = e.Args[snap + 1];
        int ssnap = Array.IndexOf(args, "--settings-snapshot");
        if (ssnap >= 0 && ssnap + 1 < e.Args.Length) { SnapshotPath = e.Args[ssnap + 1]; SnapshotSettings = true; }
        int psnap = Array.IndexOf(args, "--perf-snapshot");
        if (psnap >= 0 && psnap + 1 < e.Args.Length) { SnapshotPath = e.Args[psnap + 1]; SnapshotPerf = true; }
        NoNetwork = args.Contains("--no-network") || SnapshotPath != null;
        SafeMode = args.Contains("--safe") || SnapshotPath != null; // don't touch the Windows taskbar / work area

        _isDock = true; // from here on this process is the (only) running dock

        // Software rendering: no Direct3D device = tens of MB less memory for a small, mostly static UI.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        DispatcherUnhandledException += (_, ev) => { Log(ev.Exception.ToString()); ev.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => { Log(ev.ExceptionObject?.ToString() ?? "?"); Cleanup(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
        SessionEnding += (_, _) => Cleanup();

        // Lets "NovaBar.exe --exit" close the running dock gracefully.
        _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "NovaBar.Exit");
        ThreadPool.RegisterWaitForSingleObject(_exitSignal, (_, _) => Dispatcher.BeginInvoke(Quit), null, -1, true);

        // Lets a second launch (Desktop / Start menu icon) open the Customize window of this running dock.
        _customizeSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "NovaBar.Customize");
        ThreadPool.RegisterWaitForSingleObject(_customizeSignal,
            (_, _) => Dispatcher.BeginInvoke(() => _main?.OpenSettings()), null, -1, false);

        _main = new MainWindow();
        _main.Show();
        if (openCustomize && SnapshotPath == null)
            Dispatcher.BeginInvoke(() => _main.OpenSettings(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    EventWaitHandle? _customizeSignal;

    static void Install(bool launch)
    {
        try { Installer.Install(launch); }
        catch (Exception ex)
        {
            Log("install: " + ex);
            MessageBox.Show("NovaBar couldn't be installed:\n" + ex.Message, "NovaBar", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    public void Quit()
    {
        Cleanup();
        Shutdown();
    }

    void Cleanup()
    {
        // Only the process running the dock owns the taskbar state. A second launch that just hands over to the
        // running dock (Desktop icon, tray, --exit, --install…) must not "restore" the taskbar on its way out.
        if (_cleanedUp || !_isDock) return;
        _cleanedUp = true;
        try { _main?.Cleanup(); } catch { }
        try { TaskbarHider.Restore(); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cleanup();
        base.OnExit(e);
    }

    public static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(Config.Dir);
            var path = System.IO.Path.Combine(Config.Dir, "error.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }
}
