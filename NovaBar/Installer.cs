using System.Diagnostics;
using Microsoft.Win32;

namespace NovaBar;

/// <summary>
/// "NovaBar.exe --install": copies NovaBar to %LOCALAPPDATA%\Programs\NovaBar, adds Desktop and Start menu
/// icons (which open the Customize window), starts it with Windows, and lists it in Settings → Apps so it
/// can be uninstalled like any other app. No admin rights needed.
/// </summary>
internal static class Installer
{
    public static string InstallDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "NovaBar");
    public static string InstalledExe => Path.Combine(InstallDir, "NovaBar.exe");
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NovaBar.lnk");
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NovaBar.lnk");
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NovaBar";

    public static bool IsInstalledCopy =>
        string.Equals(Path.GetDirectoryName(Environment.ProcessPath), InstallDir, StringComparison.OrdinalIgnoreCase);

    public static void Install(bool launch)
    {
        StopRunningDock();

        string sourceDir = AppContext.BaseDirectory.TrimEnd('\\');
        if (!string.Equals(sourceDir, InstallDir, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(InstallDir);
            foreach (var file in Directory.GetFiles(sourceDir))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is ".exe" or ".dll" or ".json")
                    File.Copy(file, Path.Combine(InstallDir, Path.GetFileName(file)), overwrite: true);
            }
        }

        const string tip = "Customize your NovaBar dock";
        CreateShortcut(DesktopLink, InstalledExe, "--customize", tip);
        CreateShortcut(StartMenuLink, InstalledExe, "--customize", tip);
        RefreshShellIcons();

        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            long sizeKb = Directory.GetFiles(InstallDir).Sum(f => new FileInfo(f).Length) / 1024;
            k.SetValue("DisplayName", "NovaBar");
            k.SetValue("DisplayIcon", InstalledExe);
            k.SetValue("DisplayVersion", typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"); // the <Version> in NovaBar.csproj
            k.SetValue("Publisher", "NovaBar");
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
            k.SetValue("EstimatedSize", (int)sizeKb, RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        // The dock starts with Windows (turn off in Customize → Behavior). Keep the user's choice on updates.
        if (!File.Exists(Path.Combine(Config.Dir, "config.json")) || Autostart.IsEnabled) Autostart.Set(true, InstalledExe);

        if (launch) Process.Start(new ProcessStartInfo(InstalledExe, "--customize") { UseShellExecute = true })?.Dispose();
    }

    public static void Uninstall()
    {
        StopRunningDock();
        TaskbarHider.RestoreFromFile();
        if (File.Exists(Path.Combine(Config.Dir, "desktop-icons-hidden.txt"))) DesktopIconsSwitch.Set(true);

        TryDelete(DesktopLink);
        TryDelete(StartMenuLink);
        Autostart.Set(false);
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }

        // The running exe can't delete itself: remove the folder a moment after we exit.
        if (Directory.Exists(InstallDir))
        {
            Process.Start(new ProcessStartInfo("cmd.exe",
                $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{InstallDir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            })?.Dispose();
        }

        System.Windows.MessageBox.Show(
            "NovaBar has been removed and your Windows taskbar is back.\n\nYour settings are kept in %APPDATA%\\NovaBar in case you reinstall.",
            "NovaBar", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    /// <summary>Asks a running dock to close cleanly (it restores the Windows taskbar), then waits for it.</summary>
    static void StopRunningDock()
    {
        if (EventWaitHandle.TryOpenExisting("NovaBar.Exit", out var ev)) { ev.Set(); ev.Dispose(); }
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("NovaBar"))
        {
            using (p)
            {
                if (p.Id == me) continue;
                try
                {
                    if (!p.WaitForExit(6000)) { p.Kill(); p.WaitForExit(2000); }
                }
                catch { }
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern void SHChangeNotify(int eventId, uint flags, string? item1, IntPtr item2);

    /// <summary>Makes Explorer redraw NovaBar's icon (desktop, Start menu, drawer) after an update changed it, instead of its cached copy.</summary>
    static void RefreshShellIcons()
    {
        try
        {
            foreach (var p in new[] { InstalledExe, DesktopLink, StartMenuLink })
                SHChangeNotify(0x2000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, p, IntPtr.Zero);
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, null, IntPtr.Zero); // flushes Explorer's icon cache
        }
        catch { }
    }

    static void CreateShortcut(string linkPath, string target, string args, string description)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic lnk = shell.CreateShortcut(linkPath);
            lnk.TargetPath = target;
            lnk.Arguments = args;
            lnk.WorkingDirectory = Path.GetDirectoryName(target);
            lnk.IconLocation = target + ",0";
            lnk.Description = description;
            lnk.Save();
        }
        catch (Exception ex) { App.Log("shortcut: " + ex.Message); }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
