using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NovaBar;

/// <summary>
/// "Tidy desktop": lines up your real desktop icons in neat columns, one group per column
/// (Office, Development, Creative, Games, Entertainment, Folders, Documents…). Icons are moved by Explorer itself
/// through the desktop's shell view (IFolderView), the same interface Explorer uses for "Sort by", so nothing on
/// the desktop is moved, renamed or deleted, only repositioned. The previous layout is saved first: Undo restores it.
/// </summary>
internal static class DesktopOrganizer
{
    // ───────── groups ─────────

    public sealed record Group(string Name, string[] Keywords);

    /// <summary>Column order on the desktop. Checked top to bottom for apps; first match wins.</summary>
    static readonly Group[] AppGroups =
    [
        new("Development", ["visual studio", "vscode", "code.exe", "code - insiders", "jetbrains", "intellij", "pycharm", "webstorm", "rider",
            "android studio", "packet tracer", "cisco", "github", "git ", "git bash", "terminal", "powershell", "command prompt", "python",
            "node.js", "docker", "postman", "unity hub", "unity", "unreal", "xampp", "mysql", "wireshark", "putty", "virtualbox", "vmware", "notepad++", "sublime", "cursor", "arduino"]),
        new("Games", ["steam", "epic games", "epicgames", "riot", "valorant", "league of legends", "roblox", "minecraft", "battle.net",
            "ubisoft", "uplay", "ea app", "origin", "gog galaxy", "xbox", "game", "genshin", "fortnite", "rockstar", "playnite", "bluestacks", "ldplayer", "nox", "hoyoplay"]),
        new("Creative", ["blender", "figma", "adobe", "photoshop", "illustrator", "premiere", "after effects", "lightroom", "indesign", "davinci", "resolve",
            "obs", "camfx", "capcut", "canva", "gimp", "krita", "inkscape", "audacity", "fl studio", "ableton", "live studio", "streamlabs", "clip studio", "affinity", "filmora", "sketchup", "autocad", "fusion 360", "paint"]),
        new("Office", ["word", "winword", "excel", "powerpoint", "powerpnt", "onenote", "outlook", "access", "publisher", "teams", "zoom", "notion",
            "obsidian", "acrobat", "pdf", "libreoffice", "wps", "slack", "calculator", "todo", "evernote"]),
        new("Entertainment", ["netflix", "spotify", "youtube", "loktv", "tiktok", "discord", "vlc", "prime video", "disney", "hulu", "twitch",
            "messenger", "whatsapp", "telegram", "instagram", "facebook", "viber", "media player", "music", "movies", "itunes", "apple tv", "crunchyroll"]),
        new("Internet", ["chrome", "edge", "firefox", "brave", "opera", "vivaldi", "browser", "internet"]),
    ];

    public const string SysGroup = "System", Apps = "Other apps", Folders = "Folders", Documents = "Documents";

    /// <summary>All group names in desktop column order.</summary>
    public static readonly string[] Order =
        [SysGroup, .. AppGroups.Select(g => g.Name), Apps, Folders, Documents];

    static readonly HashSet<string> ProgramExt = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".url", ".appref-ms", ".bat", ".cmd", ".msc" };

    public sealed record Icon(string Name, string Path, string Group, int X = 0, int Y = 0);

    /// <summary>Which group an icon belongs in. path is its parsing name (a file path, or ::{GUID} for Recycle Bin etc.).</summary>
    public static string Classify(string name, string path)
    {
        if (path.StartsWith("::", StringComparison.Ordinal) || path.Length == 0) return SysGroup; // Recycle Bin, This PC…
        if (name.Equals("NovaBar", StringComparison.OrdinalIgnoreCase)) return SysGroup;
        if (Directory.Exists(path)) return Folders;

        string ext = System.IO.Path.GetExtension(path);
        string target = "", haystack;
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) target = ShortcutTarget(path);
        else if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) target = UrlTarget(path);

        // A shortcut to a document or a folder belongs with documents / folders, not apps.
        if (target.Length > 0 && !target.Contains("://") && !target.StartsWith("::", StringComparison.Ordinal))
        {
            if (Directory.Exists(target)) return Folders;
            string tExt = System.IO.Path.GetExtension(target);
            if (tExt.Length > 0 && !ProgramExt.Contains(tExt)) return Documents;
        }
        else if (!ProgramExt.Contains(ext)) return Documents;

        haystack = (name + " " + System.IO.Path.GetFileName(target) + " " + target).ToLowerInvariant();
        foreach (var g in AppGroups)
            if (g.Keywords.Any(k => haystack.Contains(k))) return g.Name;
        return Apps;
    }

    // Resolving a shortcut is the slow part of grouping: remember each one until the .lnk file changes.
    static readonly Dictionary<string, (DateTime stamp, string target)> _lnkCache = new(StringComparer.OrdinalIgnoreCase);
    static object? _wsh;

    static string ShortcutTarget(string lnk)
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(lnk);
            if (_lnkCache.TryGetValue(lnk, out var hit) && hit.stamp == stamp) return hit.target;
            if (_wsh == null && Type.GetTypeFromProgID("WScript.Shell") is { } shellType) _wsh = Activator.CreateInstance(shellType);
            if (_wsh == null) return "";
            dynamic link = ((dynamic)_wsh).CreateShortcut(lnk);
            string t = link.TargetPath ?? "";
            Marshal.FinalReleaseComObject(link);
            if (_lnkCache.Count > 500) _lnkCache.Clear();
            _lnkCache[lnk] = (stamp, t);
            return t;
        }
        catch { return ""; }
    }
    /// <summary>Where a .lnk points (cached), or "".</summary>
    public static string LinkTarget(string lnk) => ShortcutTarget(lnk);

    public static bool CreateShortcut(string lnk, string target)
    {
        try
        {
            if (_wsh == null && Type.GetTypeFromProgID("WScript.Shell") is { } shellType) _wsh = Activator.CreateInstance(shellType);
            if (_wsh == null) return false;
            dynamic link = ((dynamic)_wsh).CreateShortcut(lnk);
            link.TargetPath = target;
            if (File.Exists(target) && System.IO.Path.GetDirectoryName(target) is { } dir) link.WorkingDirectory = dir;
            link.Save();
            Marshal.FinalReleaseComObject(link);
            return true;
        }
        catch (Exception ex) { App.Log("shortcut: " + ex.Message); return false; }
    }

    static string UrlTarget(string url)
    {
        try
        {
            foreach (var line in File.ReadLines(url))
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) return line[4..].Trim();
        }
        catch { }
        return "";
    }

    // ───────── tidy / undo ─────────

    static string BackupFile => System.IO.Path.Combine(Config.Dir, "desktop-layout.json");
    public static bool CanUndo => File.Exists(BackupFile);

    /// <summary>The desktop icons and the group each one would go in (for the Customize window).</summary>
    public static List<Icon> Preview()
    {
        using var desk = Desktop.Open();
        if (desk == null) return new();
        return desk.Items().Select(i => new Icon(i.Name, i.Path, Classify(i.Name, i.Path), i.Pos.X, i.Pos.Y)).ToList();
    }

    /// <summary>Arranges the icons; returns a short summary, or an error message.</summary>
    public static string Tidy(bool rightSide)
    {
        using var desk = Desktop.Open();
        if (desk == null) return "Couldn't reach the desktop (is Explorer running?)";
        var items = desk.Items();
        if (items.Count == 0) return "Your desktop has no icons.";

        // 1. remember the current layout, so Undo can put everything back
        var backup = new LayoutBackup
        {
            AutoArrange = desk.AutoArrange,
            Icons = items.Select(i => new SavedIcon { Path = i.Path, X = i.Pos.X, Y = i.Pos.Y }).ToList(),
        };
        // Already tidied before: keep the layout from before the *first* tidy, so Undo always gets you back to yours.
        try
        {
            Directory.CreateDirectory(Config.Dir);
            if (!File.Exists(BackupFile))
                File.WriteAllText(BackupFile, JsonSerializer.Serialize(backup, DesktopJson.Default.LayoutBackup));
        }
        catch (Exception ex) { App.Log("desktop backup: " + ex.Message); return "Couldn't save the current layout, so nothing was moved."; }

        // 2. the grid: Explorer's icon spacing, starting where the icons start today, down to the dock
        var sp = desk.Spacing;
        var (area, origin) = WorkAreaInView();
        int left = Math.Max(area.Left, Math.Min(items.Min(i => i.Pos.X), area.Left + sp.X));
        int top = Math.Max(area.Top, Math.Min(items.Min(i => i.Pos.Y), area.Top + sp.Y));
        int rows = Math.Max(1, (area.Bottom - top) / sp.Y);
        int rightCol = Math.Min(area.Right - sp.X, Math.Max(items.Max(i => i.Pos.X), area.Right - sp.X * 2));

        // 3. one group per column (a big group continues in the next column), alphabetical inside a group
        var placed = new List<(Desktop.Item item, Native.POINT pt)>();
        int col = 0;
        var groups = items.Select(i => (i, g: Classify(i.Name, i.Path)))
            .GroupBy(x => x.g).OrderBy(g => Array.IndexOf(Order, g.Key));
        foreach (var g in groups)
        {
            int row = 0;
            // Recycle Bin / This PC first, then A→Z
            foreach (var (item, _) in g.OrderBy(x => x.i.Path.StartsWith("::", StringComparison.Ordinal) ? 0 : 1).ThenBy(x => x.i.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (row == rows) { row = 0; col++; }
                int x = rightSide ? rightCol - col * sp.X : left + col * sp.X;
                placed.Add((item, new Native.POINT { X = x, Y = top + row * sp.Y }));
                row++;
            }
            col++;
        }

        // 4. hand the positions to Explorer (auto-arrange would ignore them, so it's switched off)
        if (desk.AutoArrange) desk.AutoArrange = false;
        if (!desk.Position(placed)) return "Windows didn't accept the new positions.";
        int groupsUsed = groups.Count();
        return $"Tidied {items.Count} icons into {groupsUsed} groups.";
    }

    public static string Undo()
    {
        if (!File.Exists(BackupFile)) return "Nothing to undo.";
        LayoutBackup? backup;
        try { backup = JsonSerializer.Deserialize(File.ReadAllText(BackupFile), DesktopJson.Default.LayoutBackup); }
        catch { backup = null; }
        if (backup == null) return "The saved layout couldn't be read.";

        using var desk = Desktop.Open();
        if (desk == null) return "Couldn't reach the desktop (is Explorer running?)";
        var byPath = backup.Icons.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var moves = desk.Items()
            .Where(i => byPath.ContainsKey(i.Path))
            .Select(i => (i, new Native.POINT { X = byPath[i.Path].X, Y = byPath[i.Path].Y }))
            .ToList();
        desk.Position(moves);
        if (backup.AutoArrange) desk.AutoArrange = true;
        try { File.Delete(BackupFile); } catch { }
        return $"Restored {moves.Count} icons to where they were.";
    }

    /// <summary>The primary screen's work area (above the dock), in desktop-view coordinates (physical pixels).</summary>
    static (Native.RECT area, Native.POINT origin) WorkAreaInView()
    {
        var wa = new Native.RECT();
        Native.SystemParametersInfo(0x0030 /* SPI_GETWORKAREA */, 0, ref wa, 0);
        // the desktop view spans all monitors and starts at the virtual screen's top-left corner
        int vx = Native.GetSystemMetrics(76 /* SM_XVIRTUALSCREEN */), vy = Native.GetSystemMetrics(77 /* SM_YVIRTUALSCREEN */);
        return (new Native.RECT { Left = wa.Left - vx, Top = wa.Top - vy, Right = wa.Right - vx, Bottom = wa.Bottom - vy }, new Native.POINT { X = vx, Y = vy });
    }

    // ───────── watch for new icons ─────────

    static List<FileSystemWatcher>? _watchers;
    static System.Windows.Threading.DispatcherTimer? _autoTimer;

    /// <summary>Keeps the desktop tidy: re-tidies a few seconds after icons are added or removed.</summary>
    public static void SetAutoTidy(bool on, Func<bool> rightSide)
    {
        if (_watchers != null) { foreach (var w in _watchers) w.Dispose(); _watchers = null; }
        _autoTimer?.Stop();
        if (!on) return;
        _autoTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _autoTimer.Tick += (_, _) => { _autoTimer.Stop(); Tidy(rightSide()); };
        _watchers = new();
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) }.Distinct())
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var w = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, InternalBufferSize = 4096 };
                FileSystemEventHandler h = (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { _autoTimer.Stop(); _autoTimer.Start(); });
                w.Created += h;
                w.Deleted += h;
                w.Renamed += (s, e) => h(s, e);
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { App.Log("desktop watcher: " + ex.Message); }
        }
    }

    // ───────── one icon's spot (the file converter puts a converted file where the original was) ─────────

    /// <summary>Where a file's icon sits on the desktop; null if it isn't on the desktop or the desktop arranges itself.</summary>
    public static Native.POINT? IconPosition(string path)
    {
        using var desk = Desktop.Open();
        if (desk == null || desk.AutoArrange) return null;
        return desk.Items().FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase))?.Pos;
    }

    /// <summary>Moves a file's desktop icon to <paramref name="pt"/> and selects it. False if the icon isn't there (yet).</summary>
    public static bool PlaceIcon(string path, Native.POINT pt)
    {
        using var desk = Desktop.Open();
        var item = desk?.Items().FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        return item != null && desk!.Position([(item, pt)], select: true);
    }

    // ───────── the desktop's shell view (COM) ─────────

    sealed class Desktop : IDisposable
    {
        public sealed record Item(IntPtr Pidl, string Name, string Path, Native.POINT Pos);

        readonly IFolderView2 _view;
        readonly List<IntPtr> _pidls = new();

        Desktop(IFolderView2 view) => _view = view;

        public static Desktop? Open()
        {
            try
            {
                var shellWindows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
                object loc = 0 /* CSIDL_DESKTOP */, root = null!;
                var disp = shellWindows.FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */);
                var sp = (IServiceProvider)disp;
                var sidTop = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"); // SID_STopLevelBrowser
                var iidBrowser = typeof(IShellBrowser).GUID;
                var browser = (IShellBrowser)sp.QueryService(ref sidTop, ref iidBrowser);
                browser.QueryActiveShellView(out object view);
                return new Desktop((IFolderView2)view);
            }
            catch (Exception ex)
            {
                App.Log("desktop view: " + ex.Message);
                return null;
            }
        }

        public List<Item> Items()
        {
            var list = new List<Item>();
            _view.ItemCount(2 /* SVGIO_ALLVIEW */, out int n);
            for (int i = 0; i < n; i++)
            {
                if (_view.Item(i, out IntPtr pidl) != 0 || pidl == IntPtr.Zero) continue;
                _pidls.Add(pidl);
                _view.GetItemPosition(pidl, out var pt);
                // desktop items are children of the namespace root, so their ID lists are absolute
                string name = Name(pidl, 0 /* SIGDN_NORMALDISPLAY */);
                string path = Name(pidl, unchecked((int)0x80028000) /* SIGDN_DESKTOPABSOLUTEPARSING */);
                list.Add(new Item(pidl, name, path, pt));
            }
            return list;
        }

        static string Name(IntPtr pidl, int sigdn)
        {
            if (SHGetNameFromIDList(pidl, sigdn, out IntPtr p) != 0 || p == IntPtr.Zero) return "";
            try { return Marshal.PtrToStringUni(p) ?? ""; }
            finally { Marshal.FreeCoTaskMem(p); }
        }

        public Native.POINT Spacing
        {
            get
            {
                var pt = new Native.POINT();
                _view.GetSpacing(ref pt);
                if (pt.X < 40 || pt.Y < 40) _view.GetDefaultSpacing(out pt);
                return pt;
            }
        }

        public bool AutoArrange
        {
            get { _view.GetCurrentFolderFlags(out uint f); return (f & 1 /* FWF_AUTOARRANGE */) != 0; }
            set => _view.SetCurrentFolderFlags(1, value ? 1u : 0u);
        }

        public bool Position(List<(Item item, Native.POINT pt)> moves, bool select = false)
        {
            if (moves.Count == 0) return true;
            var pidls = moves.Select(m => m.item.Pidl).ToArray();
            var pts = moves.Select(m => m.pt).ToArray();
            uint flags = 0x80 /* SVSI_POSITIONITEM */;
            if (select) flags |= 0x1 /* SVSI_SELECT */ | 0x4 /* SVSI_DESELECTOTHERS */ | 0x10 /* SVSI_FOCUSED */;
            return _view.SelectAndPositionItems((uint)pidls.Length, pidls, pts, flags) == 0;
        }

        public void Dispose()
        {
            foreach (var p in _pidls) Marshal.FreeCoTaskMem(p);
            _pidls.Clear();
            Marshal.ReleaseComObject(_view);
        }
    }

    [DllImport("shell32.dll")] static extern int SHGetNameFromIDList(IntPtr pidl, int sigdn, out IntPtr name);

    // Only the vtable slots NovaBar calls are typed; the placeholders keep the other slots in order.
    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register(); void RegisterPending(); void Revoke(); void OnNavigate(); void OnActivated();
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int pHWND, int swfwOptions);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object QueryService(ref Guid service, ref Guid riid);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp(); void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB();
        void SetStatusTextSB(); void EnableModelessSB(); void TranslateAcceleratorSB(); void BrowseObject();
        void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    [ComImport, Guid("1AF3A467-214F-4298-908E-06B03E0B39F9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView2
    {
        // IFolderView
        void GetCurrentViewMode(); void SetCurrentViewMode(); void GetFolder();
        [PreserveSig] int Item(int index, out IntPtr pidl);
        void ItemCount(uint flags, out int count);
        void Items();
        void GetSelectionMarkedItem(); void GetFocusedItem();
        void GetItemPosition(IntPtr pidl, out Native.POINT pt);
        void GetSpacing(ref Native.POINT pt);
        void GetDefaultSpacing(out Native.POINT pt);
        [PreserveSig] int GetAutoArrange();
        void SelectItem();
        [PreserveSig] int SelectAndPositionItems(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
            [MarshalAs(UnmanagedType.LPArray)] Native.POINT[] apt, uint flags);
        // IFolderView2
        void SetGroupBy(); void GetGroupBy(); void SetViewProperty(); void GetViewProperty();
        void SetTileViewProperties(); void SetExtendedTileViewProperties(); void SetText();
        void SetCurrentFolderFlags(uint mask, uint flags);
        void GetCurrentFolderFlags(out uint flags);
    }

    public sealed class SavedIcon { public string Path { get; set; } = ""; public int X { get; set; } public int Y { get; set; } }
    public sealed class LayoutBackup { public bool AutoArrange { get; set; } public List<SavedIcon> Icons { get; set; } = new(); }
}

[JsonSerializable(typeof(DesktopOrganizer.LayoutBackup))]
internal partial class DesktopJson : JsonSerializerContext { }
