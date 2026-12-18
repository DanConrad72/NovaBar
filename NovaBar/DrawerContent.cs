using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace NovaBar;

/// <summary>
/// What's inside the drawer: favorites, your desktop icons in groups (built-in and your own), recent downloads,
/// folder peek, quick notes, and dropping files in. Built each time the drawer opens, thrown away when it closes.
/// </summary>
internal sealed partial class DrawerWindow
{
    /// <summary>Drag data marking "a tile from this drawer" (so dropping it on a group regroups instead of copying).</summary>
    const string InternalFormat = "NovaBar.DrawerPath";
    const string FavKey = "\u0001fav", DlKey = "\u0001dl";
    const int PeekLimit = 300, DownloadCount = 6;
    static readonly Brush DropBrush = Frozen(0x30, 0x7F, 0xB2, 0xFF);

    enum Kind { Desktop, Favorite, Peek, Download }

    readonly record struct DItem(FrameworkElement El, string Name, string Section, Action Open);
    readonly record struct DSection(string Key, FrameworkElement Root, FrameworkElement Body, bool KeepWhenEmpty);

    readonly List<DItem> _items = new();
    readonly List<DSection> _sections = new();
    readonly List<FrameworkElement> _searchHidden = new();
    readonly Dictionary<string, (StackPanel row, TextBlock title)> _titles = new();
    List<DesktopOrganizer.Icon> _desktop = new();
    int _gen;
    string _countNormal = "";

    HashSet<string> Collapsed => _collapsedSet ??= new HashSet<string>(Cfg.DrawerCollapsed);
    HashSet<string>? _collapsedSet;

    /// <summary>
    /// Icons are fetched at 48 px (a size nearly every app ships) and scaled down to 36: crisp, never a small icon
    /// blown up. Asking for more makes Windows frame apps that have no big icon in a white box.
    /// </summary>
    int IconPx => (int)Math.Max(48, Math.Round(36 * _dpi));
    ScrollViewer? Scroll => _groups.Parent as ScrollViewer;

    // ───────────────────────────── building ─────────────────────────────

    void BuildContent()
    {
        ClearContent();
        if (_peekPath != null) BuildPeek(_peekPath); else BuildHome();
        _searchHint.Text = _peekPath != null ? "Search this folder" : "Search desktop";
        Filter();
    }

    /// <summary>Rebuild in place (after a regroup, rename, drop…), keeping the scroll position.</summary>
    void RebuildKeepScroll()
    {
        if (!_open) return;
        double offset = Scroll?.VerticalOffset ?? 0;
        BuildContent();
        if (Scroll is { } sv) { sv.UpdateLayout(); sv.ScrollToVerticalOffset(offset); }
        KickIcons();
    }

    void RebuildSoon() => Dispatcher.BeginInvoke(RebuildKeepScroll, DispatcherPriority.Background);

    void ClearContent()
    {
        _gen++;
        _pendingIcons.Clear();
        _groups.Children.Clear();
        _items.Clear();
        _sections.Clear();
        _searchHidden.Clear();
        _titles.Clear();
        _highlighted = null;
    }

    void BuildHome()
    {
        _desktop = DesktopOrganizer.Preview();
        // forget the group of anything that's gone (so a new file with the same name starts fresh)
        if (_fileOps == 0)
        {
            var stale = Cfg.DrawerGroupOf.Keys.Where(k => !k.StartsWith("::", StringComparison.Ordinal) && !File.Exists(k) && !Directory.Exists(k)).ToList();
            foreach (var k in stale) Cfg.DrawerGroupOf.Remove(k);
            if (stale.Count > 0) _main.SaveConfig();
        }
        var keep = _desktop.Select(i => i.Path).Concat(Cfg.DrawerFavorites).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _icons.Keys.Where(k => !keep.Contains(k)).ToList()) _icons.Remove(gone);
        SetCount(_desktop.Count == 1 ? "1 item" : $"{_desktop.Count} items");
        UpdateIconsToggle();

        // ★ favorites
        var favs = Favorites();
        if (favs.Count > 0)
        {
            var wrap = Wrap();
            foreach (var (name, path) in favs) AddTile(wrap, name, path, Kind.Favorite, FavKey, _icons);
            AddSection(FavKey, "Favorites", favs.Count, wrap, glyph: "", dropFavorite: true);
        }
        else
        {
            var hint = Hint("Right-click an icon → Add to favorites, or drag it here.");
            AddSection(FavKey, "Favorites", 0, hint, glyph: "", dropFavorite: true, keepWhenEmpty: true);
        }

        // the groups: yours first, then the automatic ones
        var groups = AllGroups();
        var byGroup = _desktop.GroupBy(i => GroupOf(i, groups)).ToDictionary(g => g.Key, g => g.ToList());
        if (_desktop.Count == 0)
            _groups.Children.Add(Hint("Your desktop is empty. Drop files here to put them on it."));
        foreach (var g in groups)
        {
            bool custom = Cfg.DrawerCustomGroups.Contains(g);
            byGroup.TryGetValue(g, out var list);
            if ((list == null || list.Count == 0) && !custom) continue;
            var wrap = Wrap();
            if (list != null)
                foreach (var icon in list.OrderBy(i => i.Path.StartsWith("::", StringComparison.Ordinal) ? 0 : 1).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase))
                    AddTile(wrap, icon.Name, icon.Path, Kind.Desktop, g, _icons);
            else
                wrap.Children.Add(Hint("Drag icons here."));
            string group = g;
            AddSection(g, Display(g), list?.Count ?? 0, wrap, menu: m => GroupMenu(m, group), dropGroup: g, keepWhenEmpty: custom);
        }

        var newGroup = new Button
        {
            Content = GlyphText("", "New group"), Background = Brushes.Transparent, Foreground = DimBrush, BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5, 10, 5), Margin = new Thickness(2, 2, 0, 8), FontSize = 12, Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Left, Template = PillTemplate(), ToolTip = "Make your own group, then drag icons into it",
        };
        newGroup.Click += (_, _) => { string g = NewGroup(); RebuildKeepScroll(); BeginRename(g); };
        _groups.Children.Add(newGroup);
        _searchHidden.Add(newGroup);

        AddDownloads();
    }

    WrapPanel Wrap() => new() { Margin = new Thickness(0, 2, 0, 6) };

    TextBlock Hint(string text) => new()
    {
        Text = text, Foreground = DimBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 2, 6, 8),
    };

    static StackPanel GlyphText(string glyph, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    void AddTile(Panel wrap, string name, string path, Kind kind, string section, Dictionary<string, BitmapSource?> cache)
    {
        var tile = Tile(name, path, kind, cache);
        wrap.Children.Add(tile);
        _items.Add(new DItem(tile, name, section, () => OpenItem(path)));
    }

    /// <summary>A collapsible section: header (click to fold, right-click for options) + body. Can be a drop target.</summary>
    Border AddSection(string key, string title, int count, FrameworkElement body, Action<ContextMenu>? menu = null,
        string? dropGroup = null, bool dropFavorite = false, bool keepWhenEmpty = false, FrameworkElement? action = null, string? glyph = null)
    {
        bool collapsed = Collapsed.Contains(key);
        var chevron = new TextBlock { Text = collapsed ? "" : "", FontFamily = Icons, FontSize = 9, Foreground = DimBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
        var titleText = new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = DimBrush, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(chevron);
        if (glyph != null) row.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 10, Foreground = DimBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(titleText);
        if (count > 0) row.Children.Add(new TextBlock { Text = $"  {count}", FontSize = 11, Foreground = DimBrush, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        var headerDock = new DockPanel { LastChildFill = true };
        if (action != null) { DockPanel.SetDock(action, Dock.Right); headerDock.Children.Add(action); }
        headerDock.Children.Add(row);
        var header = new Border { Background = Brushes.Transparent, Padding = new Thickness(4, 6, 4, 4), Cursor = Cursors.Hand, Child = headerDock };
        header.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindParent<TextBox>(d) != null) return; // renaming
            bool hide = body.Visibility == Visibility.Visible;
            body.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            chevron.Text = hide ? "" : "";
            if (hide) Collapsed.Add(key); else Collapsed.Remove(key);
            Cfg.DrawerCollapsed = Collapsed.ToList();
            _main.SaveConfig();
        };
        if (menu != null)
            header.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var m = new ContextMenu();
                menu(m);
                if (m.Items.Count == 0) return;
                m.PlacementTarget = header;
                m.IsOpen = true;
            };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);
        var root = new Border { CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Child = stack, Margin = new Thickness(0, 0, 0, 2) };
        if (dropGroup != null || dropFavorite)
        {
            root.DragEnter += (_, e) => SectionDragOver(root, e, dropGroup);
            root.DragOver += (_, e) => SectionDragOver(root, e, dropGroup);
            root.DragLeave += (_, e) => { if (!StillInside(root, e)) { Highlight(null); RestoreHint(); } };
            root.Drop += (_, e) => SectionDrop(root, e, dropGroup);
        }
        _groups.Children.Add(root);
        _sections.Add(new DSection(key, root, body, keepWhenEmpty));
        _titles[key] = (row, titleText);
        return root;
    }

    static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var cur = d; cur != null; cur = cur is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
            if (cur is T t) return t;
        return null;
    }

    // ───────────────────────────── tiles ─────────────────────────────

    FrameworkElement Tile(string name, string path, Kind kind, Dictionary<string, BitmapSource?> cache)
    {
        var img = new Image { Width = 36, Height = 36, Margin = new Thickness(0, 2, 0, 5) };
        QueueIcon(img, path, IconPx, cache);
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var label = new TextBlock
        {
            Text = name, Foreground = TextBrush, FontSize = 11, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 30, LineHeight = 14,
        };
        var stack = new StackPanel();
        stack.Children.Add(img);
        stack.Children.Add(label);
        var tile = new Border
        {
            Width = TileW, Height = 82, Margin = new Thickness(0, 0, 0, 2), Padding = new Thickness(4, 6, 4, 4),
            CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Child = stack, Cursor = Cursors.Hand,
            ToolTip = name,
        };
        MakeInteractive(tile, name, path, kind);
        return tile;
    }

    FrameworkElement DownloadRow(string name, string path, DateTime time, long size, bool isDir)
    {
        var img = new Image { Width = 24, Height = 24, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        QueueIcon(img, path, (int)Math.Round(48 * _dpi), _dlIcons);
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = name, Foreground = TextBrush, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = Ago(time) + " · " + (isDir ? "Folder" : Size(size)), Foreground = DimBrush, FontSize = 11 });
        var dock = new DockPanel();
        DockPanel.SetDock(img, Dock.Left);
        dock.Children.Add(img);
        dock.Children.Add(texts);
        var row = new Border { Padding = new Thickness(6, 5, 6, 5), CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = dock, Cursor = Cursors.Hand, ToolTip = path };
        MakeInteractive(row, name, path, Kind.Download);
        return row;
    }

    /// <summary>Hover, click to open, right-click menu, and drag (out to other apps, or onto a group / favorites here).</summary>
    void MakeInteractive(Border el, string name, string path, Kind kind)
    {
        el.MouseEnter += (_, _) => el.Background = HoverBrush;
        el.MouseLeave += (_, _) => el.Background = Brushes.Transparent;
        bool virtualItem = path.StartsWith("::", StringComparison.Ordinal);
        bool internalDrag = kind is Kind.Desktop or Kind.Favorite;
        Point down = default;
        bool pressed = false;
        el.MouseLeftButtonDown += (_, e) => { pressed = true; down = e.GetPosition(el); };
        el.MouseMove += (_, e) =>
        {
            if (!pressed || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(el);
            if (Math.Abs(p.X - down.X) < 6 && Math.Abs(p.Y - down.Y) < 6) return;
            pressed = false;
            if (virtualItem && !internalDrag) return;
            var data = new DataObject();
            if (!virtualItem) data.SetData(DataFormats.FileDrop, new[] { path });
            if (internalDrag) data.SetData(InternalFormat, path);
            bool wasPinned = _pinned;
            _pinned = true; // don't slide away mid-drag
            // Copy/Link only: dragging out never moves the file off your desktop
            try { DragDrop.DoDragDrop(el, data, virtualItem ? DragDropEffects.Copy : DragDropEffects.Copy | DragDropEffects.Link); }
            catch (Exception ex) { App.Log("drawer drag: " + ex.Message); }
            _pinned = wasPinned;
            Highlight(null);
            RestoreHint();
        };
        el.MouseLeftButtonUp += (_, _) =>
        {
            if (!pressed) return;
            pressed = false;
            OpenItem(path);
        };
        el.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowItemMenu(name, path, kind, el); };
        // double-click with the mouse wheel: the convert wheel (the drawer stays out while it's up)
        el.MouseDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Middle || e.ClickCount != 2 || virtualItem || !_main.FileConverterOn || !File.Exists(path)) return;
            e.Handled = true;
            bool wasPinned = _pinned;
            _pinned = true;
            ConvertWheel.Open(path, () =>
            {
                _pinned = wasPinned;
                if (!File.Exists(path)) RebuildSoon(); // converted: the tile becomes the new file, in the same place
            });
        };
    }

    void ShowItemMenu(string name, string path, Kind kind, FrameworkElement el)
    {
        bool virtualItem = path.StartsWith("::", StringComparison.Ordinal);
        string ext = virtualItem ? "" : IOPath.GetExtension(path).ToLowerInvariant();
        string? folder = virtualItem ? null : FolderTarget(path);
        var m = new ContextMenu();
        if (folder != null)
        {
            AddItem(m, "Open here", () => Peek(folder));
            AddItem(m, "Open in File Explorer", () => Launch(folder));
        }
        else
        {
            AddItem(m, "Open", () => Launch(path));
            if (ext is ".exe" or ".lnk") AddItem(m, "Run as administrator", () => { Close(animate: true); Run(path, null, "runas"); });
        }
        m.Items.Add(new Separator());
        AddItem(m, IsFavorite(path) ? "Remove from favorites" : "Add to favorites", () => ToggleFavorite(path));
        if (OnDesktop(path)) m.Items.Add(GroupSubmenu(path));
        if (kind == Kind.Download && !virtualItem)
            AddItem(m, "Move to Desktop", () => DropOnDesktop(new[] { path }, move: true, group: null));
        if (!virtualItem)
        {
            m.Items.Add(new Separator());
            AddItem(m, "Show in File Explorer", () => { Close(animate: true); Run("explorer.exe", "/select," + Q(path)); });
            AddItem(m, "Copy path", () => { try { Clipboard.SetText(path); } catch { } });
            // Only things that live on the desktop, in the folder being browsed, or in Downloads: a favorite that
            // points into e.g. Program Files is removed from favorites instead, never deleted.
            if (kind is Kind.Desktop or Kind.Peek or Kind.Download || OnDesktop(path))
            {
                m.Items.Add(new Separator());
                AddItem(m, "Delete", () => Delete(path));
            }
        }
        m.PlacementTarget = el;
        m.IsOpen = true;
    }

    void OpenItem(string path)
    {
        string? folder = path.StartsWith("::", StringComparison.Ordinal) ? null : FolderTarget(path);
        if (folder != null) Peek(folder); else Launch(path);
    }

    /// <summary>The folder a path is (or a shortcut points to), else null.</summary>
    static string? FolderTarget(string path)
    {
        try
        {
            if (Directory.Exists(path)) return path;
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string t = DesktopOrganizer.LinkTarget(path);
                if (t.Length > 0 && Directory.Exists(t)) return t;
            }
        }
        catch { }
        return null;
    }

    void Launch(string path)
    {
        Close(animate: true);
        if (path.StartsWith("::", StringComparison.Ordinal)) Run("explorer.exe", "shell:" + path); // Recycle Bin, This PC…
        else Run(path, null);
    }

    void Run(string file, string? args, string? verb = null)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args ?? "") { UseShellExecute = true };
            if (verb != null) psi.Verb = verb;
            Process.Start(psi)?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // UAC prompt cancelled
        catch (Exception ex) { App.Log("drawer open: " + ex.Message); }
    }

    static string Q(string s) => "\"" + s + "\"";

    static string DisplayName(string path)
    {
        string ext = IOPath.GetExtension(path);
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
            return IOPath.GetFileNameWithoutExtension(path);
        return LeafName(path);
    }

    static string LeafName(string path)
    {
        string leaf = IOPath.GetFileName(IOPath.TrimEndingDirectorySeparator(path));
        return leaf.Length > 0 ? leaf : path.Length >= 2 ? $"Drive ({path[..2]})" : path;
    }

    // ───────────────────────────── icons (lazy, cached) ─────────────────────────────

    // Desktop icons are cached between opens (a few KB each) and preloaded in the background shortly after start-up,
    // so the drawer slides out instantly. Folder-peek and download icons use their own small caches.
    readonly Dictionary<string, BitmapSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, BitmapSource?> _peekIcons = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, BitmapSource?> _dlIcons = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<(Image img, string path, int px, Dictionary<string, BitmapSource?> cache)> _pendingIcons = new();
    bool _iconLoop;

    void QueueIcon(Image img, string path, int px, Dictionary<string, BitmapSource?> cache)
    {
        if (cache.TryGetValue(path, out var hit)) img.Source = hit;
        else _pendingIcons.Enqueue((img, path, px, cache)); // loaded right after the drawer starts sliding
    }

    void KickIcons()
    {
        if (_iconLoop || _pendingIcons.Count == 0) return;
        _iconLoop = true;
        Dispatcher.BeginInvoke(LoadPendingIcons, DispatcherPriority.Background);
    }

    void LoadPendingIcons()
    {
        if (_pendingIcons.Count == 0) { _iconLoop = false; return; }
        var (img, path, px, cache) = _pendingIcons.Dequeue();
        if (!cache.TryGetValue(path, out var src)) cache[path] = src = ShellIcons.Get(path, px);
        img.Source = src;
        Dispatcher.BeginInvoke(LoadPendingIcons, DispatcherPriority.Background); // one at a time: the slide stays smooth
    }

    /// <summary>Warms the caches a few seconds after start-up, at idle priority.</summary>
    void Prewarm()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_open) return;
            int px = IconPx;
            var queue = new Queue<string>(DesktopOrganizer.Preview().Select(i => i.Path).Concat(Cfg.DrawerFavorites));
            void Next()
            {
                if (queue.Count == 0 || _open) return;
                string p = queue.Dequeue();
                if (!_icons.ContainsKey(p)) _icons[p] = ShellIcons.Get(p, px);
                Dispatcher.BeginInvoke(Next, DispatcherPriority.ApplicationIdle);
            }
            Next();
        };
        timer.Start();
    }

    // ───────────────────────────── search ─────────────────────────────

    void Filter()
    {
        string q = _search.Text.Trim();
        _searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var it in _items)
            it.El.Visibility = q.Length == 0 || it.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var s in _sections)
        {
            bool any = _items.Any(t => t.Section == s.Key && t.El.Visibility == Visibility.Visible);
            s.Root.Visibility = any || (q.Length == 0 && s.KeepWhenEmpty) ? Visibility.Visible : Visibility.Collapsed;
            // while searching every section is open, so a match is never hidden in a folded one
            s.Body.Visibility = q.Length > 0 || !Collapsed.Contains(s.Key) ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var el in _searchHidden) el.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Search_Key(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) // Enter opens the first match
        {
            var first = _items.FirstOrDefault(t => t.El.Visibility == Visibility.Visible);
            first.Open?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { Close(animate: true); e.Handled = true; }
        else if (e.Key == Key.Back && _search.Text.Length == 0 && _peekPath != null) { PeekBack(); e.Handled = true; }
    }

    void UpdateIconsToggle()
    {
        _iconsToggle.Content = Cfg.DrawerHideDesktopIcons ? "Show desktop icons too" : "Hide desktop icons (keep them here)";
    }

    void SetCount(string text) { _countNormal = text; _countText.Text = text; }
    void ShowHint(string text) => _countText.Text = text;
    void RestoreHint() => _countText.Text = _countNormal;

    void OnClosing()
    {
        _renameDone?.Invoke(true);
        SaveNotes();
        _peekPath = null;
        _peekBack.Clear();
        _peekIcons.Clear();
        RestoreHint();
    }

    // ───────────────────────────── favorites ─────────────────────────────

    static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    bool IsFavorite(string p) => Cfg.DrawerFavorites.Any(f => SamePath(f, p));
    bool OnDesktop(string p) => _desktop.Any(i => SamePath(i.Path, p));

    /// <summary>
    /// Moves the item to the Recycle Bin with Windows' own engine, like pressing Delete in File Explorer: restore it
    /// from the Recycle Bin or with Ctrl+Z in File Explorer. Windows warns first if it's too big for the Recycle Bin,
    /// and asks for permission for icons shared by all users (Public Desktop).
    /// </summary>
    void Delete(string path)
    {
        if (IsFavorite(path))
        {
            Cfg.DrawerFavorites.RemoveAll(f => SamePath(f, path));
            _main.SaveConfig();
        }
        RunFileOp(FO_DELETE, path + "\0", null, FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING, RefreshAfterDrop);
    }

    void ToggleFavorite(string p)
    {
        if (IsFavorite(p)) Cfg.DrawerFavorites.RemoveAll(f => SamePath(f, p));
        else Cfg.DrawerFavorites.Add(p);
        _main.SaveConfig();
        RebuildSoon();
    }

    List<(string name, string path)> Favorites()
    {
        var list = new List<(string, string)>();
        bool pruned = false;
        foreach (var p in Cfg.DrawerFavorites.ToList())
        {
            var icon = _desktop.FirstOrDefault(i => SamePath(i.Path, p));
            if (icon != null) { list.Add((icon.Name, p)); continue; }
            if (p.StartsWith("::", StringComparison.Ordinal)) continue;
            if (File.Exists(p) || Directory.Exists(p)) { list.Add((DisplayName(p), p)); continue; }
            // gone for good (its folder is still there) → forget it; a missing drive just hides it for now
            string? dir = IOPath.GetDirectoryName(p);
            if (dir != null && Directory.Exists(dir)) { Cfg.DrawerFavorites.Remove(p); pruned = true; }
        }
        if (pruned) _main.SaveConfig();
        return list;
    }

    // ───────────────────────────── your own groups ─────────────────────────────

    List<string> AllGroups() =>
        Cfg.DrawerCustomGroups.Concat(DesktopOrganizer.Order.Where(o => !Cfg.DrawerCustomGroups.Contains(o))).ToList();

    string Display(string g) => Cfg.DrawerRenames.TryGetValue(g, out var n) && n.Length > 0 ? n : g;

    string? OverrideOf(string path)
    {
        if (Cfg.DrawerGroupOf.TryGetValue(path, out var g)) return g;
        foreach (var kv in Cfg.DrawerGroupOf) if (SamePath(kv.Key, path)) return kv.Value;
        return null;
    }

    void SetOverride(string path, string? group)
    {
        foreach (var k in Cfg.DrawerGroupOf.Keys.Where(k => SamePath(k, path)).ToList()) Cfg.DrawerGroupOf.Remove(k);
        if (group != null) Cfg.DrawerGroupOf[path] = group;
    }

    string GroupOf(DesktopOrganizer.Icon icon, List<string> groups)
    {
        string? o = OverrideOf(icon.Path);
        return o != null && groups.Contains(o) ? o : icon.Group;
    }

    void MoveToGroup(string path, string group)
    {
        var icon = _desktop.FirstOrDefault(i => SamePath(i.Path, path));
        if (icon == null) return;
        SetOverride(path, icon.Group == group ? null : group); // back in its usual group → no override needed
        _main.SaveConfig();
        RebuildSoon();
    }

    MenuItem GroupSubmenu(string path)
    {
        var sub = new MenuItem { Header = "Move to group" };
        var icon = _desktop.First(i => SamePath(i.Path, path));
        var groups = AllGroups();
        string current = GroupOf(icon, groups);
        foreach (var g in groups)
        {
            string group = g;
            var mi = new MenuItem { Header = Display(g), IsChecked = g == current };
            mi.Click += (_, _) => MoveToGroup(path, group);
            sub.Items.Add(mi);
        }
        sub.Items.Add(new Separator());
        var add = new MenuItem { Header = "New group…" };
        add.Click += (_, _) =>
        {
            string g = NewGroup();
            SetOverride(path, g);
            _main.SaveConfig();
            Dispatcher.BeginInvoke(() => { RebuildKeepScroll(); BeginRename(g); }, DispatcherPriority.Background);
        };
        sub.Items.Add(add);
        if (OverrideOf(path) != null)
        {
            var reset = new MenuItem { Header = $"Back to automatic ({Display(icon.Group)})" };
            reset.Click += (_, _) => { SetOverride(path, null); _main.SaveConfig(); RebuildSoon(); };
            sub.Items.Add(reset);
        }
        return sub;
    }

    void GroupMenu(ContextMenu m, string g)
    {
        bool custom = Cfg.DrawerCustomGroups.Contains(g);
        AddItem(m, "Rename…", () => BeginRename(g));
        if (custom) AddItem(m, "Delete group (its icons go back to their usual group)", () => DeleteGroup(g));
        else if (Cfg.DrawerRenames.ContainsKey(g))
            AddItem(m, $"Reset name to “{g}”", () => { Cfg.DrawerRenames.Remove(g); _main.SaveConfig(); RebuildSoon(); });
        m.Items.Add(new Separator());
        AddItem(m, "New group…", () =>
        {
            string n = NewGroup();
            Dispatcher.BeginInvoke(() => { RebuildKeepScroll(); BeginRename(n); }, DispatcherPriority.Background);
        });
    }

    bool NameTaken(string name, string? except) =>
        AllGroups().Any(g => g != except && (string.Equals(g, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Display(g), name, StringComparison.OrdinalIgnoreCase)));

    string NewGroup()
    {
        string n = "New group";
        for (int i = 2; NameTaken(n, null); i++) n = $"New group {i}";
        Cfg.DrawerCustomGroups.Add(n);
        _main.SaveConfig();
        return n;
    }

    void DeleteGroup(string g)
    {
        Cfg.DrawerCustomGroups.Remove(g);
        foreach (var k in Cfg.DrawerGroupOf.Where(kv => kv.Value == g).Select(kv => kv.Key).ToList()) Cfg.DrawerGroupOf.Remove(k);
        Collapsed.Remove(g);
        Cfg.DrawerCollapsed = Collapsed.ToList();
        _main.SaveConfig();
        RebuildSoon();
    }

    void RenameGroup(string g, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name.StartsWith('\u0001')) return;
        if (Cfg.DrawerCustomGroups.Contains(g))
        {
            if (name == g || NameTaken(name, g)) return;
            Cfg.DrawerCustomGroups[Cfg.DrawerCustomGroups.IndexOf(g)] = name;
            foreach (var k in Cfg.DrawerGroupOf.Where(kv => kv.Value == g).Select(kv => kv.Key).ToList()) Cfg.DrawerGroupOf[k] = name;
            if (Collapsed.Remove(g)) Collapsed.Add(name);
            Cfg.DrawerCollapsed = Collapsed.ToList();
        }
        else if (name == g) Cfg.DrawerRenames.Remove(g);
        else if (!NameTaken(name, g)) Cfg.DrawerRenames[g] = name;
        else return;
        _main.SaveConfig();
    }

    TextBox? _renameBox;
    Action<bool>? _renameDone;

    /// <summary>Clicking anywhere else in the drawer while renaming saves the new name.</summary>
    void Panel_PreviewMouseDown(object s, MouseButtonEventArgs e)
    {
        if (_renameBox == null || _renameDone == null) return;
        if (e.OriginalSource is DependencyObject d && FindParent<TextBox>(d) == _renameBox) return;
        _renameDone(true);
    }

    /// <summary>Turns a group's title into a text box: Enter (or clicking elsewhere, or closing the drawer) saves, Esc cancels.</summary>
    void BeginRename(string g)
    {
        _renameDone?.Invoke(true);
        if (!_titles.TryGetValue(g, out var t)) return;
        var box = new TextBox
        {
            Text = Display(g), FontSize = 12, FontWeight = FontWeights.SemiBold, MinWidth = 150, Foreground = TextBrush, CaretBrush = TextBrush,
            Background = FieldBrush, BorderThickness = new Thickness(0), Padding = new Thickness(5, 2, 5, 2), VerticalContentAlignment = VerticalAlignment.Center,
        };
        int at = t.row.Children.IndexOf(t.title);
        if (at < 0) return;
        t.row.Children.RemoveAt(at);
        t.row.Children.Insert(at, box);
        bool done = false;
        void Commit(bool save)
        {
            if (done) return;
            done = true;
            _renameBox = null;
            _renameDone = null;
            if (save) RenameGroup(g, box.Text);
            RebuildSoon();
        }
        _renameBox = box;
        _renameDone = Commit;
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Commit(false); e.Handled = true; }
        };
        t.row.BringIntoView();
        void FocusBox() { if (done) return; box.Focus(); Keyboard.Focus(box); box.SelectAll(); }
        FocusBox();
        // a menu that started this hands focus back as it finishes closing: take it again after that
        var later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        later.Tick += (_, _) => { later.Stop(); if (!box.IsKeyboardFocused) FocusBox(); };
        later.Start();
    }

    // ───────────────────────────── folder peek ─────────────────────────────

    string? _peekPath;
    readonly Stack<string> _peekBack = new();

    void Peek(string folder)
    {
        if (_peekPath != null) _peekBack.Push(_peekPath);
        _peekPath = folder;
        ShowTop();
    }

    void PeekBack()
    {
        _peekPath = _peekBack.Count > 0 ? _peekBack.Pop() : null;
        if (_peekPath == null) _peekIcons.Clear();
        ShowTop();
    }

    void ShowTop()
    {
        _search.Text = "";
        BuildContent();
        Scroll?.ScrollToTop();
        KickIcons();
    }

    static string FolderTitle(string folder) => LeafName(folder);

    void BuildPeek(string folder)
    {
        var back = ToolButton(Glyph(""), _peekBack.Count > 0 ? "Back  (Backspace)" : "Back to the desktop  (Backspace)", PeekBack);
        var explorer = ToolButton(Glyph(""), "Open in File Explorer", () => Launch(folder));
        var name = new TextBlock
        {
            Text = FolderTitle(folder), FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = TextBrush, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 6, 0), ToolTip = folder,
        };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        back.Margin = new Thickness(0);
        DockPanel.SetDock(back, Dock.Left);
        DockPanel.SetDock(explorer, Dock.Right);
        bar.Children.Add(back);
        bar.Children.Add(explorer);
        bar.Children.Add(name);
        _groups.Children.Add(bar);

        List<FileSystemInfo> entries;
        try
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            var all = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", opts).ToList();
            entries = all.OfType<DirectoryInfo>().OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Cast<FileSystemInfo>()
                .Concat(all.OfType<FileInfo>().OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
        }
        catch (Exception ex)
        {
            SetCount("");
            _groups.Children.Add(Hint("Can't open this folder: " + ex.Message));
            return;
        }
        SetCount(entries.Count == 1 ? "1 item" : $"{entries.Count} items");
        if (entries.Count == 0) { _groups.Children.Add(Hint("This folder is empty. Drop files here to copy them in.")); return; }

        var wrap = Wrap();
        foreach (var e in entries.Take(PeekLimit)) AddTile(wrap, DisplayName(e.FullName), e.FullName, Kind.Peek, "", _peekIcons);
        _groups.Children.Add(wrap);
        if (entries.Count > PeekLimit)
        {
            var more = new Button
            {
                Content = $"+{entries.Count - PeekLimit} more · open in File Explorer", Background = FieldBrush, Foreground = TextBrush, BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 5, 10, 5), FontSize = 12, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left, Template = PillTemplate(), Margin = new Thickness(4, 4, 0, 8),
            };
            more.Click += (_, _) => Launch(folder);
            _groups.Children.Add(more);
            _searchHidden.Add(more);
        }
    }

    // ───────────────────────────── recent downloads ─────────────────────────────

    static string? _downloadsDir;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);

    static string DownloadsDir()
    {
        if (_downloadsDir != null) return _downloadsDir;
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var p) == 0 && Directory.Exists(p))
                return _downloadsDir = p;
        }
        catch { }
        return _downloadsDir = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    async void AddDownloads()
    {
        string dir = DownloadsDir();
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var open = ToolButton(Glyph(""), "Open the Downloads folder", () => Launch(dir));
        open.Width = open.Height = 24;
        ((TextBlock)open.Content).FontSize = 11;
        AddSection(DlKey, "Recent downloads", 0, list, menu: m => AddItem(m, "Open the Downloads folder", () => Launch(dir)),
            keepWhenEmpty: true, action: open, glyph: "");

        int gen = _gen;
        List<(string Path, DateTime Time, long Size, bool Dir)> files;
        try { files = await Task.Run(() => RecentDownloads(dir, DownloadCount)); }
        catch { return; }
        if (gen != _gen || !_open) return; // the drawer moved on meanwhile

        var keep = files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _dlIcons.Keys.Where(k => !keep.Contains(k)).ToList()) _dlIcons.Remove(gone);
        if (files.Count == 0) list.Children.Add(Hint("Nothing downloaded yet."));
        foreach (var f in files)
        {
            string name = DisplayName(f.Path), path = f.Path;
            var row = DownloadRow(name, path, f.Time, f.Size, f.Dir);
            list.Children.Add(row);
            _items.Add(new DItem(row, name, DlKey, () => OpenItem(path)));
        }
        Filter();
        KickIcons();
    }

    static readonly HashSet<string> PartialExt = new(StringComparer.OrdinalIgnoreCase)
        { ".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload", ".!ut" };

    static List<(string Path, DateTime Time, long Size, bool Dir)> RecentDownloads(string dir, int n)
    {
        try
        {
            var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            return new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts)
                .Where(f => f is DirectoryInfo || (!PartialExt.Contains(f.Extension) && !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                .Select(f => (f, t: f.CreationTimeUtc > f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc)) // when it landed here
                .OrderByDescending(x => x.t)
                .Take(n)
                .Select(x => (x.f.FullName, x.t.ToLocalTime(), x.f is FileInfo fi ? fi.Length : 0L, x.f is DirectoryInfo))
                .ToList();
        }
        catch { return new(); }
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "Just now";
        if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalHours < 24 && t.Date == DateTime.Today) return $"{(int)d.TotalHours} h ago";
        if (t.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        if (d.TotalDays < 7) return $"{(int)Math.Ceiling(d.TotalDays)} days ago";
        return t.ToString(t.Year == DateTime.Now.Year ? "MMM d" : "MMM d, yyyy");
    }

    static string Size(long b) => b switch
    {
        < 1024 => $"{b} B",
        < 1024 * 1024 => $"{b / 1024.0:0} KB",
        < 1024L * 1024 * 1024 => $"{b / (1024.0 * 1024):0.#} MB",
        _ => $"{b / (1024.0 * 1024 * 1024):0.##} GB",
    };

    // ───────────────────────────── quick notes ─────────────────────────────

    static string NotesFile => IOPath.Combine(Config.Dir, "notes.txt");
    TextBox? _notes;
    bool _notesDirty;
    DispatcherTimer? _notesTimer;

    FrameworkElement BuildNotes()
    {
        bool open = Cfg.DrawerNotesOpen;
        var chevron = new TextBlock { Text = open ? "" : "", FontFamily = Icons, FontSize = 9, Foreground = DimBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(chevron);
        row.Children.Add(new TextBlock { Text = "", FontFamily = Icons, FontSize = 10, Foreground = DimBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(new TextBlock { Text = "QUICK NOTES", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = DimBrush });
        var header = new Border { Background = Brushes.Transparent, Padding = new Thickness(4, 2, 4, 6), Cursor = Cursors.Hand, Child = row };

        _notes = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 60, MaxHeight = 150, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = TextBrush, CaretBrush = TextBrush, FontSize = 12.5, Padding = new Thickness(0),
        };
        try { if (File.Exists(NotesFile)) _notes.Text = File.ReadAllText(NotesFile); } catch { }
        var hint = new TextBlock { Text = "Jot something down… (saved automatically)", Foreground = DimBrush, FontSize = 12.5, IsHitTestVisible = false, Visibility = _notes.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed };
        _notesTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _notesTimer.Tick += (_, _) => SaveNotes();
        _notes.TextChanged += (_, _) =>
        {
            hint.Visibility = _notes.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _notesDirty = true;
            _notesTimer.Stop();
            _notesTimer.Start();
        };
        var grid = new Grid();
        grid.Children.Add(hint);
        grid.Children.Add(_notes);
        var box = new Border { Background = FieldBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 8, 10, 8), Child = grid, Margin = new Thickness(0, 0, 0, 10), Visibility = open ? Visibility.Visible : Visibility.Collapsed, Cursor = Cursors.IBeam };
        box.MouseLeftButtonDown += (_, _) => { _notes.Focus(); Keyboard.Focus(_notes); };

        header.MouseLeftButtonUp += (_, _) =>
        {
            Cfg.DrawerNotesOpen = !Cfg.DrawerNotesOpen;
            box.Visibility = Cfg.DrawerNotesOpen ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = Cfg.DrawerNotesOpen ? "" : "";
            _main.SaveConfig();
            if (Cfg.DrawerNotesOpen) { _notes.Focus(); Keyboard.Focus(_notes); }
        };
        Closed += (_, _) => SaveNotes();

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(box);
        return stack;
    }

    void SaveNotes()
    {
        _notesTimer?.Stop();
        if (!_notesDirty || _notes == null) return;
        _notesDirty = false;
        try
        {
            Directory.CreateDirectory(Config.Dir);
            File.WriteAllText(NotesFile, _notes.Text);
        }
        catch (Exception ex) { App.Log("notes save: " + ex.Message); }
    }

    // ───────────────────────────── drop files in ─────────────────────────────

    static string DesktopDir => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    static string PublicDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    static bool SameDir(string? a, string b) =>
        a != null && b.Length > 0 && string.Equals(IOPath.TrimEndingDirectorySeparator(a), IOPath.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Apps and folders go on the desktop as shortcuts (moving them would break them); other files are copied.</summary>
    static bool MakesShortcut(string f) => Directory.Exists(f) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    static string[] DroppedFiles(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] f ? f : Array.Empty<string>();

    /// <summary>What a drop does: Shift moves; otherwise copy (or link, when every item becomes a shortcut).</summary>
    static DragDropEffects DropEffect(DragEventArgs e, bool toDesktop)
    {
        bool shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
        var files = DroppedFiles(e);
        DragDropEffects want = shift ? DragDropEffects.Move
            : toDesktop && files.Length > 0 && files.All(MakesShortcut) ? DragDropEffects.Link
            : DragDropEffects.Copy;
        if ((e.AllowedEffects & want) != 0) return want;
        if ((e.AllowedEffects & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        return e.AllowedEffects & DragDropEffects.Link;
    }

    void OpenForDrop()
    {
        if (!_open) Dispatcher.BeginInvoke(Open); // not inside the tab's drag event: opening hides the tab
    }

    static bool StillInside(FrameworkElement el, DragEventArgs e)
    {
        var p = e.GetPosition(el);
        return p.X >= 0 && p.Y >= 0 && p.X < el.ActualWidth && p.Y < el.ActualHeight;
    }

    void Panel_DragOver(object s, DragEventArgs e)
    {
        e.Handled = true;
        Highlight(null);
        var files = DroppedFiles(e);
        if (e.Data.GetDataPresent(InternalFormat) || files.Length == 0) { e.Effects = DragDropEffects.None; RestoreHint(); return; }
        if (_peekPath != null)
        {
            if (files.All(f => SameDir(IOPath.GetDirectoryName(f), _peekPath))) { e.Effects = DragDropEffects.None; RestoreHint(); return; }
            e.Effects = DropEffect(e, toDesktop: false);
            ShowHint((e.Effects == DragDropEffects.Move ? "Move into " : "Copy into ") + FolderTitle(_peekPath));
        }
        else
        {
            e.Effects = DropEffect(e, toDesktop: true);
            ShowHint(e.Effects == DragDropEffects.Move ? "Drop to move it to your desktop" : "Drop to put it on your desktop");
        }
    }

    void Panel_DragLeave(object s, DragEventArgs e)
    {
        if (!StillInside(_panel, e)) { Highlight(null); RestoreHint(); }
    }

    void Panel_Drop(object s, DragEventArgs e)
    {
        e.Handled = true;
        Highlight(null);
        RestoreHint();
        var files = DroppedFiles(e);
        if (e.Data.GetDataPresent(InternalFormat) || files.Length == 0) return;
        var effect = DropEffect(e, toDesktop: _peekPath == null);
        e.Effects = effect;
        bool move = effect == DragDropEffects.Move;
        if (_peekPath != null) DropInto(_peekPath, files, move);
        else DropOnDesktop(files, move, group: null);
    }

    /// <summary>Scrolls the list while dragging near its top or bottom edge.</summary>
    void Panel_PreviewDragOver(object s, DragEventArgs e)
    {
        if (Scroll is not { } sv) return;
        double y = e.GetPosition(sv).Y;
        if (y >= 0 && y < 36) sv.ScrollToVerticalOffset(sv.VerticalOffset - 14);
        else if (y <= sv.ActualHeight && y > sv.ActualHeight - 36) sv.ScrollToVerticalOffset(sv.VerticalOffset + 14);
    }

    Border? _highlighted;

    /// <summary>Lights up the one section a drag is over.</summary>
    void Highlight(Border? root)
    {
        if (_highlighted == root) return;
        if (_highlighted != null) _highlighted.Background = Brushes.Transparent;
        _highlighted = root;
        if (root != null) root.Background = DropBrush;
    }

    void SectionDragOver(Border root, DragEventArgs e, string? group)
    {
        e.Handled = true;
        if (e.Data.GetDataPresent(InternalFormat))
        {
            // a tile from the drawer: regroup it, or make it a favorite
            string path = e.Data.GetData(InternalFormat) as string ?? "";
            bool ok = group != null
                ? OnDesktop(path) && GroupOf(_desktop.First(i => SamePath(i.Path, path)), AllGroups()) != group
                : !IsFavorite(path);
            e.Effects = ok ? e.AllowedEffects & DragDropEffects.Copy : DragDropEffects.None;
            Highlight(ok ? root : null);
            if (ok) ShowHint(group != null ? $"Move to {Display(group)}" : "Add to favorites"); else RestoreHint();
            return;
        }
        if (DroppedFiles(e).Length == 0) { e.Effects = DragDropEffects.None; Highlight(null); return; }
        if (group != null && !Cfg.DrawerCustomGroups.Contains(group)) { Panel_DragOver(this, e); return; } // sorts itself into the right group
        Highlight(root);
        if (group == null) { e.Effects = e.AllowedEffects & (DragDropEffects.Link | DragDropEffects.Copy); ShowHint("Add to favorites"); }
        else { e.Effects = DropEffect(e, toDesktop: true); ShowHint($"Put on your desktop in {Display(group)}"); }
    }

    void SectionDrop(Border root, DragEventArgs e, string? group)
    {
        e.Handled = true;
        Highlight(null);
        RestoreHint();
        if (e.Data.GetDataPresent(InternalFormat))
        {
            string path = e.Data.GetData(InternalFormat) as string ?? "";
            if (path.Length == 0) return;
            // the dragged tile is still mid-drag: change things once the drag has finished
            if (group != null) Dispatcher.BeginInvoke(() => MoveToGroup(path, group), DispatcherPriority.Background);
            else if (!IsFavorite(path)) Dispatcher.BeginInvoke(() => ToggleFavorite(path), DispatcherPriority.Background);
            return;
        }
        var files = DroppedFiles(e);
        if (files.Length == 0) return;
        if (group != null && !Cfg.DrawerCustomGroups.Contains(group)) { Panel_Drop(this, e); return; }
        if (group == null)
        {
            // favorites can point anywhere: pin the items where they are, no copy needed
            foreach (var f in files) if (!IsFavorite(f)) Cfg.DrawerFavorites.Add(f);
            _main.SaveConfig();
            e.Effects = DragDropEffects.Link;
            RebuildSoon();
            return;
        }
        var effect = DropEffect(e, toDesktop: true);
        e.Effects = effect;
        DropOnDesktop(files, effect == DragDropEffects.Move, group);
    }

    static string UniquePath(string dir, string fileName)
    {
        string p = IOPath.Combine(dir, fileName);
        if (!File.Exists(p) && !Directory.Exists(p)) return p;
        string stem = IOPath.GetFileNameWithoutExtension(fileName), ext = IOPath.GetExtension(fileName);
        if (Directory.Exists(p)) { stem = fileName; ext = ""; } // folder names keep their dots
        for (int i = 2; ; i++)
        {
            p = IOPath.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    /// <summary>Puts dropped items on the desktop (into a group, if dropped on one).</summary>
    void DropOnDesktop(string[] files, bool move, string? group)
    {
        string desk = DesktopDir, pub = PublicDesktop;
        var ops = new List<(string from, string to)>();
        var placed = new List<string>();
        foreach (var f in files)
        {
            string full;
            try { full = IOPath.GetFullPath(f); } catch { continue; }
            string? dir = IOPath.GetDirectoryName(full);
            if (SameDir(dir, desk) || SameDir(dir, pub)) { placed.Add(full); continue; } // already there: just (re)group it
            if (!move && MakesShortcut(full))
            {
                string name = Directory.Exists(full) ? LeafName(full) : IOPath.GetFileNameWithoutExtension(full);
                string lnk = UniquePath(desk, name + ".lnk");
                if (DesktopOrganizer.CreateShortcut(lnk, full)) placed.Add(lnk);
            }
            else
            {
                string to = UniquePath(desk, LeafName(full));
                ops.Add((full, to));
                placed.Add(to);
            }
        }
        if (group != null)
        {
            foreach (var p in placed) SetOverride(p, group);
            _main.SaveConfig();
        }
        FileOp(move, ops, RefreshAfterDrop);
    }

    void DropInto(string folder, string[] files, bool move)
    {
        var ops = new List<(string from, string to)>();
        foreach (var f in files)
        {
            string full;
            try { full = IOPath.GetFullPath(f); } catch { continue; }
            if (SameDir(IOPath.GetDirectoryName(full), folder)) continue;
            ops.Add((full, UniquePath(folder, LeafName(full))));
        }
        FileOp(move, ops, RefreshAfterDrop);
    }

    void RefreshAfterDrop()
    {
        RebuildKeepScroll();
        // Explorer's view of the desktop catches up a moment later
        foreach (int ms in new[] { 600, 1800 })
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (_, _) => { t.Stop(); RebuildKeepScroll(); };
            t.Start();
        }
    }

    /// <summary>Copies/moves with Windows' own file engine: its progress window, Ctrl+Z undo in Explorer, error prompts.</summary>
    void FileOp(bool move, List<(string from, string to)> ops, Action done)
    {
        if (ops.Count == 0) { done(); return; }
        RunFileOp(move ? FO_MOVE : FO_COPY,
            string.Join("\0", ops.Select(o => o.from)) + "\0",
            string.Join("\0", ops.Select(o => o.to)) + "\0",
            FOF_MULTIDESTFILES | FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR, done);
    }

    /// <summary>One SHFileOperation on its own STA thread; <paramref name="from"/>/<paramref name="to"/> are double-null-terminated lists.</summary>
    void RunFileOp(uint func, string from, string? to, ushort flags, Action done)
    {
        IntPtr owner = _hwnd;
        _fileOps++;
        Action finish = () =>
        {
            _fileOps--;
            if (_open && !IsActive) WatchOutsideClick(); // focus went elsewhere meanwhile: close on the next outside click
            done();
        };
        var thread = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    hwnd = owner, wFunc = func, pFrom = from, pTo = to, fFlags = flags,
                };
                int r = SHFileOperation(ref op);
                if (r != 0 && !op.fAnyOperationsAborted) App.Log($"drawer: file operation {func} failed ({r:X})");
            }
            catch (Exception ex) { App.Log("drawer: file operation: " + ex.Message); }
            Dispatcher.BeginInvoke(finish);
        }) { IsBackground = true, Name = "NovaBar file operation" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    int _fileOps;

    /// <summary>Losing focus closes the drawer, except while pinned, dragging, or copying (Windows' progress window takes focus).</summary>
    bool CloseOnDeactivate => _open && !_pinned && _fileOps == 0;

    const uint FO_MOVE = 1, FO_COPY = 2, FO_DELETE = 3;
    const ushort FOF_MULTIDESTFILES = 0x1, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMMKDIR = 0x200,
        FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    // ───────────────────────────── close on an outside click (when we couldn't take focus) ─────────────────────────────

    DispatcherTimer? _outside;
    bool _wasDown;

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>
    /// Opened by dragging a file onto the tab, the drawer can't take focus from the app you're dragging from, so
    /// "click elsewhere to close" can't rely on losing focus. Until it gets focus, watch for a click outside instead.
    /// </summary>
    void WatchOutsideClick()
    {
        _wasDown = true; // a button already held (a drag in progress) isn't a click
        if (_outside == null)
        {
            _outside = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
            _outside.Tick += OutsideTick;
        }
        _outside.Start();
    }

    void StopOutsideClick() => _outside?.Stop();

    void OutsideTick(object? s, EventArgs e)
    {
        if (!_open || IsActive) { StopOutsideClick(); return; } // focused: losing focus closes it as usual
        bool down = (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;
        bool press = down && !_wasDown;
        _wasDown = down;
        if (!press || _pinned) return;
        GetCursorPos(out var p);
        GetWindowThreadProcessId(WindowFromPoint(p), out uint pid);
        if (pid == (uint)Environment.ProcessId) return; // on the drawer or one of its menus
        StopOutsideClick();
        Close(animate: true);
    }
}
