using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace NovaBar;

/// <summary>"Customize dock" window. Every change applies to the dock instantly.</summary>
public partial class SettingsWindow : Window
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    readonly MainWindow _main;
    Config C => _main.Cfg;

    readonly StackPanel _layoutList = new(), _pinnedList = new(), _eventsList = new(), _accentRow = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock _usageStatus = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        SourceInitialized += (_, _) => Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
        Build();
    }

    // ───────────────────────────── page ─────────────────────────────

    void Build()
    {
        Body.Children.Add(new TextBlock { Text = "Customize your dock", FontSize = 22, FontWeight = FontWeights.SemiBold });
        Body.Children.Add(new TextBlock { Text = "Changes apply instantly.", Foreground = Dim, Margin = new Thickness(0, 2, 0, 18) });

        // Appearance
        var ap = Card("Appearance");
        ap.Children.Add(SliderRow("Background opacity", 15, 100, C.BackgroundOpacity * 100, "{0:0}%",
            v => { C.BackgroundOpacity = v / 100; Appearance(); }));
        ap.Children.Add(Toggle("Blur what's behind the dock (frosted glass)", C.Blur, v => { C.Blur = v; Appearance(); }));
        ap.Children.Add(SliderRow("Dock size", 75, 140, C.Scale * 100, "{0:0}%", v => { C.Scale = v / 100; Appearance(); }));
        ap.Children.Add(Toggle("Grow app icons under the mouse (the dock widens with them)", C.MagnifyApps, v => { C.MagnifyApps = v; Appearance(); }));
        ap.Children.Add(SliderRow("Hover size", 110, 180, C.MagnifySize * 100, "{0:0}%", v => { C.MagnifySize = v / 100; Appearance(); }));
        ap.Children.Add(SliderRow("Corner roundness", 6, 30, C.CornerRadius, "{0:0} px", v => { C.CornerRadius = v; Appearance(); }));
        ap.Children.Add(Row("Accent color", _accentRow));
        BuildAccent();

        // Layout
        var lc = Card("Dock layout", "Turn widgets on or off and change their order.");
        lc.Children.Add(_layoutList);
        BuildLayout();

        // Pinned apps
        var pc = Card("Pinned apps", "Tip: right-click any app on the dock to pin or unpin it.");
        pc.Children.Add(_pinnedList);
        var add = new Button { Content = "＋  Add app…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        add.Click += (_, _) => AddApp();
        pc.Children.Add(add);
        BuildPinned();

        // Claude usage
        var cc = Card("Claude usage", "Your 5-hour session and weekly limits, read using your Claude Code login on this PC.");
        var usageBox = new Border { Background = new SolidColorBrush(Color.FromArgb(0x10, 255, 255, 255)), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Child = _usageStatus };
        cc.Children.Add(usageBox);
        cc.Children.Add(SliderRow("Refresh every", 1, 30, C.AiRefreshMinutes, "{0:0} min", v => { C.AiRefreshMinutes = (int)Math.Round(v); _main.SettingsChanged(); }));
        var refresh = new Button { Content = "Refresh now", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        refresh.Click += async (_, _) => { _usageStatus.Text = "Refreshing…"; await _main.RefreshAiAsync(userAsked: true); };
        cc.Children.Add(refresh);
        OnUsageUpdated();

        // Schedule
        var sc = Card("Schedule", "Shown in the schedule widget. You get a heads-up 10 minutes before.");
        sc.Children.Add(_eventsList);
        sc.Children.Add(AddEventRow());
        BuildEvents();

        // Desktop drawer
        var dr = Card("Desktop drawer", "A frosted-glass tray on the edge of your screen with all your desktop icons, grouped. Click the arrow tab to slide it out; drag the tab to move it up, down or to the other side.");
        dr.Children.Add(Toggle("Show the desktop drawer", C.DrawerEnabled, v => { C.DrawerEnabled = v; _main.SaveConfig(); _main.ApplyDrawer(); }));
        dr.Children.Add(Toggle("Put it on the right side of the screen", C.DrawerRightSide, v => { C.DrawerRightSide = v; _main.SaveConfig(); _main.ApplyDrawer(); }));
        dr.Children.Add(Toggle("Hide the normal desktop icons while the drawer holds them (they come back when NovaBar exits)", C.DrawerHideDesktopIcons,
            v => { C.DrawerHideDesktopIcons = v; _main.SaveConfig(); _main.ApplyDrawer(); }));

        // Desktop clock
        var dk = Card("Desktop clock", "A big clock with the date, on your desktop: over the wallpaper and under your windows. Clicks go straight through it to the desktop.");
        dk.Children.Add(Toggle("Show the big clock on the desktop", C.DesktopClock, v => { C.DesktopClock = v; _main.SaveConfig(); _main.ApplyDesktopClock(); }));
        dk.Children.Add(Row("Style", Choice(C.DesktopClockStyle,
            [("weekday", "Weekday"), ("time", "Big time")],
            v => { C.DesktopClockStyle = v; _main.SaveConfig(); _main.ApplyDesktopClock(); })));
        dk.Children.Add(Row("Font", ClockFontBox()));
        dk.Children.Add(Row("Position", Choice(C.DesktopClockPosition,
            [("top", "Top"), ("center", "Center"), ("topleft", "Top left"), ("topright", "Top right")],
            v => { C.DesktopClockPosition = v; _main.SaveConfig(); _main.ApplyDesktopClock(); })));
        dk.Children.Add(SliderRow("Size", 80, 400, C.DesktopClockSize, "{0:0} px", v => { C.DesktopClockSize = Math.Round(v); _main.SettingsChanged(); _main.ApplyDesktopClock(); }));
        dk.Children.Add(Toggle("Show seconds", C.DesktopClockSeconds, v => { C.DesktopClockSeconds = v; _main.SaveConfig(); _main.ApplyDesktopClock(); }));

        // Desktop icons
        var dc = Card("Tidy desktop icons", "Prefer icons on the desktop itself? Tidy lines them up in neat columns, one group per column. Nothing is moved into folders, renamed or deleted, and Undo puts every icon back.");
        dc.Children.Add(_desktopGroups);
        var tidy = new Button { Content = "✨  Tidy desktop now", Background = (Brush)FindResource("AccentBrush") };
        var undo = new Button { Content = "Undo", Margin = new Thickness(8, 0, 0, 0), IsEnabled = DesktopOrganizer.CanUndo };
        tidy.Click += (_, _) => { _desktopStatus.Text = DesktopOrganizer.Tidy(C.DesktopRightSide); undo.IsEnabled = DesktopOrganizer.CanUndo; };
        undo.Click += (_, _) => { _desktopStatus.Text = DesktopOrganizer.Undo(); undo.IsEnabled = DesktopOrganizer.CanUndo; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(tidy);
        buttons.Children.Add(undo);
        dc.Children.Add(buttons);
        dc.Children.Add(_desktopStatus);
        dc.Children.Add(Toggle("Line the groups up on the right side of the screen", C.DesktopRightSide, v => { C.DesktopRightSide = v; _main.SettingsChanged(); }));
        dc.Children.Add(Toggle("Keep it tidy (re-tidy when icons are added or removed)", C.DesktopAutoTidy,
            v => { C.DesktopAutoTidy = v; _main.SettingsChanged(); _main.ApplyDesktopAutoTidy(); }));
        BuildDesktopGroups();

        // Behavior
        var bc = Card("Behavior");
        bc.Children.Add(Toggle("Hide the Windows taskbar", C.HideWindowsTaskbar, v => { C.HideWindowsTaskbar = v; _main.SettingsChanged(shell: true); }));
        bc.Children.Add(Toggle("Reserve screen space (maximized windows stop above the dock)", C.ReserveScreenSpace, v => { C.ReserveScreenSpace = v; _main.SettingsChanged(shell: true); }));
        bc.Children.Add(Toggle("Smart alerts (usage limits, RAM, CPU, battery, events)", C.SmartAlerts, v => { C.SmartAlerts = v; _main.SettingsChanged(); }));
        bc.Children.Add(Toggle("24-hour clock", C.Use24HourClock, v => { C.Use24HourClock = v; _main.ApplyAll(); }));
        bc.Children.Add(Toggle("Start NovaBar with Windows", Autostart.IsEnabled, Autostart.Set));
        bc.Children.Add(Toggle("Efficiency mode (low priority, never slows down games or apps)", C.EfficiencyMode,
            v => { C.EfficiencyMode = v; Native.SetEfficiencyMode(v); _main.SettingsChanged(); }));
        _petToggle = (CheckBox)Toggle("Little pixel wizard walking on the dock (click, drag or throw it)", C.PetEnabled, _main.SetPetEnabled);
        bc.Children.Add(_petToggle);
        _girlToggle = (CheckBox)Toggle("The sister walking on the dock (auburn ponytail, mustard sweater)", C.PetGirl, on => _main.SetPetOn("girl", on));
        bc.Children.Add(_girlToggle);
        _boyToggle = (CheckBox)Toggle("The brother walking on the dock (green cap, orange vest)", C.PetBoy, on => _main.SetPetOn("boy", on));
        bc.Children.Add(_boyToggle);
        bc.Children.Add(WeatherRow());

        // Footer
        var footer = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var cfg = new Button { Content = "Open config file" };
        cfg.Click += (_, _) => { _main.SaveConfig(); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{Config.FilePath}\"") { UseShellExecute = true })?.Dispose(); };
        var exit = new Button { Content = "Exit NovaBar", Margin = new Thickness(8, 0, 0, 0), Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0x4D, 0x4D)) };
        exit.Click += (_, _) => ((App)Application.Current).Quit();
        footer.Children.Add(cfg);
        footer.Children.Add(exit);
        if (Installer.IsInstalledCopy)
        {
            var uninstall = new Button { Content = "Uninstall…", Margin = new Thickness(8, 0, 0, 0) };
            uninstall.Click += (_, _) =>
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Installer.InstalledExe, "--uninstall") { UseShellExecute = true })?.Dispose();
            };
            footer.Children.Add(uninstall);
        }
        else
        {
            var install = new Button { Content = "Install (Desktop + Start menu icon)", Margin = new Thickness(8, 0, 0, 0), Background = (Brush)FindResource("AccentBrush") };
            install.Click += (_, _) =>
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--install") { UseShellExecute = true })?.Dispose();
            };
            footer.Children.Add(install);
        }
        Body.Children.Add(footer);
    }

    /// <summary>Called when the order changes by dragging on the dock.</summary>
    public void ReloadLists()
    {
        BuildLayout();
        BuildPinned();
    }

    void Appearance()
    {
        _main.ApplyAppearance();
        _main.SettingsChanged();
    }

    // ───────────────────────────── sections ─────────────────────────────

    void BuildAccent()
    {
        _accentRow.Children.Clear();
        foreach (var hex in Config.AccentPresets)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            bool selected = string.Equals(hex, C.AccentColor, StringComparison.OrdinalIgnoreCase);
            var dot = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(color), Cursor = Cursors.Hand,
                BorderBrush = selected ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
                BorderThickness = new Thickness(selected ? 2.5 : 1),
            };
            dot.MouseLeftButtonUp += (_, _) => { C.AccentColor = hex; Appearance(); BuildAccent(); };
            _accentRow.Children.Add(dot);
        }
    }

    void BuildLayout()
    {
        _layoutList.Children.Clear();
        for (int i = 0; i < C.Widgets.Count; i++)
        {
            var w = C.Widgets[i];
            int index = i;
            string label = Config.AllWidgets.First(x => x.Id == w.Id).Label;
            var toggle = new CheckBox { Content = label, IsChecked = w.Visible };
            toggle.Click += (_, _) => { w.Visible = toggle.IsChecked == true; LayoutChanged(); };
            _layoutList.Children.Add(ListRow(toggle,
                IconButton("", "Move left", index > 0, () => Move(C.Widgets, index, -1, BuildLayout, LayoutChanged)),
                IconButton("", "Move right", index < C.Widgets.Count - 1, () => Move(C.Widgets, index, +1, BuildLayout, LayoutChanged))));
        }
    }

    void LayoutChanged()
    {
        _main.ApplyLayout();
        _main.SettingsChanged();
    }

    void BuildPinned()
    {
        _pinnedList.Children.Clear();
        if (C.Pinned.Count == 0)
            _pinnedList.Children.Add(new TextBlock { Text = "No pinned apps yet.", Foreground = Dim, Margin = new Thickness(0, 4, 0, 4) });
        for (int i = 0; i < C.Pinned.Count; i++)
        {
            var p = C.Pinned[i];
            int index = i;
            string path = MainWindow.NormalizePath(p.Path);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = IconCache.ForExe(path);
            content.Children.Add(icon != null
                ? new Image { Source = icon, Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) }
                : new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2C, 0x33)), Margin = new Thickness(0, 0, 10, 0) });
            content.Children.Add(new TextBlock
            {
                Text = p.Name ?? IconCache.NameFor(path, System.IO.Path.GetFileNameWithoutExtension(path)),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = path,
            });
            _pinnedList.Children.Add(ListRow(content,
                IconButton("", "Move left", index > 0, () => Move(C.Pinned, index, -1, BuildPinned, PinnedChanged)),
                IconButton("", "Move right", index < C.Pinned.Count - 1, () => Move(C.Pinned, index, +1, BuildPinned, PinnedChanged)),
                IconButton("", "Remove", true, () => { C.Pinned.RemoveAt(index); BuildPinned(); PinnedChanged(); })));
        }
    }

    void PinnedChanged() => _main.ApplyAll();

    void AddApp()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose an app to pin",
            Filter = "Apps and shortcuts|*.exe;*.lnk|All files|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + @"\Programs",
        };
        if (dlg.ShowDialog(this) != true) return;

        string path = dlg.FileName;
        string? args = null;
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            // Pin the real program behind the shortcut so it matches running windows.
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType != null)
                {
                    dynamic shell = Activator.CreateInstance(shellType)!;
                    dynamic lnk = shell.CreateShortcut(path);
                    string target = lnk.TargetPath;
                    if (!string.IsNullOrEmpty(target) && File.Exists(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        args = string.IsNullOrWhiteSpace((string)lnk.Arguments) ? null : (string)lnk.Arguments;
                        path = target;
                    }
                }
            }
            catch (Exception ex) { App.Log("lnk: " + ex.Message); }
        }
        if (C.Pinned.Any(p => string.Equals(MainWindow.NormalizePath(p.Path), path, StringComparison.OrdinalIgnoreCase))) return;
        C.Pinned.Add(new PinnedApp { Path = path, Args = args });
        BuildPinned();
        PinnedChanged();
    }

    void BuildEvents()
    {
        _eventsList.Children.Clear();
        if (C.Events.Count == 0)
            _eventsList.Children.Add(new TextBlock { Text = "No events yet.", Foreground = Dim, Margin = new Thickness(0, 4, 0, 4) });
        for (int i = 0; i < C.Events.Count; i++)
        {
            var ev = C.Events[i];
            int index = i;
            string when = !string.IsNullOrWhiteSpace(ev.Date) ? ev.Date!
                : ev.Days is { Count: > 0 } ? string.Join(", ", ev.Days) : "Every day";
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = ev.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(new TextBlock { Text = $"{ev.Time}  ·  {when}", Foreground = Dim, FontSize = 12 });
            _eventsList.Children.Add(ListRow(content,
                IconButton("", "Remove", true, () => { C.Events.RemoveAt(index); BuildEvents(); _main.ApplyAll(); })));
        }
    }

    UIElement AddEventRow()
    {
        var title = new TextBox { Tag = "Title, e.g. Calculus lecture" };
        var time = new TextBox { Tag = "3:10 PM", Width = 90, Margin = new Thickness(8, 0, 0, 0) };
        var days = new TextBox { Tag = "Mon, Wed  or  2026-12-24  (blank = daily)", Margin = new Thickness(0, 8, 0, 0) };
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x7A)), FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        var add = new Button { Content = "Add event", Margin = new Thickness(8, 8, 0, 0), Background = (Brush)FindResource("AccentBrush") };

        add.Click += (_, _) =>
        {
            string t = title.Text.Trim(), tm = time.Text.Trim(), d = days.Text.Trim();
            if (t.Length == 0 || !DateTime.TryParse(tm, Inv, DateTimeStyles.None, out _))
            {
                error.Text = t.Length == 0 ? "Give the event a title." : "Time should look like 15:10 or 3:10 PM.";
                error.Visibility = Visibility.Visible;
                return;
            }
            var ev = new EventItem { Title = t, Time = tm };
            if (d.Length > 0)
            {
                if (DateTime.TryParseExact(d, "yyyy-MM-dd", Inv, DateTimeStyles.None, out _)) ev.Date = d;
                else ev.Days = d.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            }
            C.Events.Add(ev);
            title.Text = time.Text = days.Text = "";
            error.Visibility = Visibility.Collapsed;
            BuildEvents();
            _main.ApplyAll();
        };

        var line1 = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        line1.ColumnDefinitions.Add(new ColumnDefinition());
        line1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(time, 1);
        line1.Children.Add(title);
        line1.Children.Add(time);

        var line2 = new Grid();
        line2.ColumnDefinitions.Add(new ColumnDefinition());
        line2.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(add, 1);
        line2.Children.Add(days);
        line2.Children.Add(add);

        var panel = new StackPanel();
        panel.Children.Add(line1);
        panel.Children.Add(line2);
        panel.Children.Add(error);
        return panel;
    }

    UIElement WeatherRow()
    {
        var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "Weather in the clock", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Enter your city's latitude and longitude (from Google Maps). Leave empty to hide.", Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 2, 0, 8), TextWrapping = TextWrapping.Wrap });

        var lat = new TextBox { Tag = "Latitude, e.g. 21.03", Text = C.Latitude?.ToString(Inv) ?? "" };
        var lon = new TextBox { Tag = "Longitude, e.g. 105.85", Text = C.Longitude?.ToString(Inv) ?? "", Margin = new Thickness(8, 0, 0, 0) };
        var save = new Button { Content = "Save", Margin = new Thickness(8, 0, 0, 0) };
        save.Click += (_, _) =>
        {
            C.Latitude = double.TryParse(lat.Text.Trim(), NumberStyles.Float, Inv, out var la) ? Math.Clamp(la, -90, 90) : null;
            C.Longitude = double.TryParse(lon.Text.Trim(), NumberStyles.Float, Inv, out var lo) ? Math.Clamp(lo, -180, 180) : null;
            _main.ApplyAll();
        };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(lon, 1);
        Grid.SetColumn(save, 2);
        g.Children.Add(lat);
        g.Children.Add(lon);
        g.Children.Add(save);
        panel.Children.Add(g);
        var f = Toggle("Use Fahrenheit", C.TemperatureUnit.StartsWith("f", StringComparison.OrdinalIgnoreCase),
            v => { C.TemperatureUnit = v ? "fahrenheit" : "celsius"; _main.ApplyAll(); });
        panel.Children.Add(f);
        return panel;
    }

    readonly StackPanel _desktopGroups = new();
    readonly TextBlock _desktopStatus = new() { Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 8, 0, 2), TextWrapping = TextWrapping.Wrap };

    /// <summary>Shows which group each desktop icon will go in, before you tidy.</summary>
    void BuildDesktopGroups()
    {
        _desktopGroups.Children.Clear();
        var icons = DesktopOrganizer.Preview();
        if (icons.Count == 0)
        {
            _desktopGroups.Children.Add(new TextBlock { Text = "No desktop icons found.", Foreground = Dim });
            return;
        }
        foreach (var g in icons.GroupBy(i => i.Group).OrderBy(g => Array.IndexOf(DesktopOrganizer.Order, g.Key)))
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = $"{g.Key}  ({g.Count()})", FontWeight = FontWeights.SemiBold });
            var names = new TextBlock
            {
                Text = string.Join(",  ", g.Select(i => i.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)),
                Foreground = Dim, TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(names, 1);
            row.Children.Add(names);
            _desktopGroups.Children.Add(row);
        }
    }

    /// <summary>Called by the dock whenever a Claude usage refresh finishes.</summary>
    public void OnUsageUpdated()
    {
        var u = _main.LastUsage;
        string credPath = ClaudeUsage.CredentialsPath(C.ClaudeConfigDir);
        if (u == null)
        {
            _usageStatus.Text = C.IsVisible("ai") ? "Loading…" : "The Claude usage widget is hidden. Turn it on in Dock layout.";
            return;
        }
        if (u.Error != null && u.Session == null && u.Weekly == null)
        {
            _usageStatus.Text = u.NeedsSignIn
                ? $"⚠  Your Claude login has ended and couldn't be renewed.\nClick the usage meter on the dock to sign in again (it opens your browser), then the numbers come back by themselves."
                : u.Expired
                ? $"⚠  {u.Error}\nNovaBar renews the login Claude Code saved at:\n{credPath}\nby asking Claude Code to do it (no usage is spent). Press Refresh now to try again."
                : $"⚠  {u.Error}\nNovaBar reads the login Claude Code saved at:\n{credPath}\nOpen Claude Code and sign in with your Claude account, then press Refresh now.";
            return;
        }
        var now = DateTime.Now;
        string Line(string label, UsageWindow? w, bool countdown) => w == null ? $"{label}: n/a"
            : $"{label}: {w.Percent:0}% used" + (w.ResetsAt is { } r
                ? countdown ? $"  ·  resets in {(int)(r - now).TotalHours}h {(r - now).Minutes:00}m" : $"  ·  resets {r.ToString("ddd d MMM, h:mm tt", Inv)}"
                : "");
        _usageStatus.Text = $"{Line("Session (5-hour)", u.Session, true)}\n{Line("Weekly", u.Weekly, false)}\nUpdated {u.FetchedAt.ToString("h:mm tt", Inv)}";
    }

    // ───────────────────────────── building blocks ─────────────────────────────

    static Brush Dim => new SolidColorBrush(Color.FromRgb(0x8D, 0x91, 0x98));

    StackPanel Card(string title, string? subtitle = null)
    {
        var inner = new StackPanel();
        inner.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
        if (subtitle != null)
            inner.Children.Add(new TextBlock { Text = subtitle, Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        inner.Children.Add(new Border { Height = 10 });
        Body.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1B, 0x1F)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 14),
            Child = inner,
        });
        return inner;
    }

    static FrameworkElement Row(string label, UIElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    static FrameworkElement SliderRow(string label, double min, double max, double value, string fmt, Action<double> onChange)
    {
        var valueText = new TextBlock { Text = string.Format(Inv, fmt, value), Width = 58, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Dim };
        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => { valueText.Text = string.Format(Inv, fmt, e.NewValue); onChange(e.NewValue); };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(valueText, 1);
        g.Children.Add(slider);
        g.Children.Add(valueText);
        return Row(label, g);
    }

    /// <summary>The desktop clock's font: the name of any font installed on this PC (empty = the built-in thin font).</summary>
    FrameworkElement ClockFontBox()
    {
        var box = new TextBox { Text = C.DesktopClockFont, MinWidth = 180, VerticalContentAlignment = VerticalAlignment.Center };
        var hint = new TextBlock
        {
            Text = "Empty = Bahnschrift Light (comes with Windows). Type any font you've installed, e.g. Anurati.",
            Foreground = Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        };
        void Apply()
        {
            if (box.Text.Trim() == C.DesktopClockFont) return;
            C.DesktopClockFont = box.Text.Trim();
            _main.SaveConfig();
            _main.ApplyDesktopClock();
        }
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); };
        var panel = new StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(hint);
        return panel;
    }

    /// <summary>A row of buttons, one per option; the chosen one is filled with the accent colour.</summary>
    FrameworkElement Choice(string current, (string value, string label)[] options, Action<string> onChange)
    {
        var panel = new WrapPanel();
        var buttons = new List<(Button b, string v)>();
        void Paint(string chosen)
        {
            foreach (var (b, v) in buttons)
            {
                if (v == chosen) b.Background = (Brush)FindResource("AccentBrush");
                else b.ClearValue(BackgroundProperty);
            }
        }
        foreach (var (value, label) in options)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(12, 5, 12, 5) };
            b.Click += (_, _) => { Paint(value); onChange(value); };
            buttons.Add((b, value));
            panel.Children.Add(b);
        }
        Paint(options.Any(o => o.value == current) ? current : options[0].value);
        return panel;
    }

    CheckBox? _petToggle, _girlToggle, _boyToggle;

    /// <summary>The wizard was turned off from its own menu or the dock's: keep the checkbox in step.</summary>
    public void RefreshPetToggle()
    {
        if (_petToggle != null) _petToggle.IsChecked = C.PetEnabled;
        if (_girlToggle != null) _girlToggle.IsChecked = C.PetGirl;
        if (_boyToggle != null) _boyToggle.IsChecked = C.PetBoy;
    }

    static FrameworkElement Toggle(string label, bool value, Action<bool> onChange)
    {
        var cb = new CheckBox { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, IsChecked = value, Margin = new Thickness(0, 7, 0, 7) };
        cb.Click += (_, _) => onChange(cb.IsChecked == true);
        return cb;
    }

    static FrameworkElement ListRow(UIElement content, params Button[] buttons)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        foreach (var b in buttons) bp.Children.Add(b);
        Grid.SetColumn(bp, 1);
        g.Children.Add(content);
        g.Children.Add(bp);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x0C, 255, 255, 255)),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 7, 8, 7),
            Margin = new Thickness(0, 2, 0, 2),
            Child = g,
        };
    }

    Button IconButton(string glyph, string tip, bool enabled, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = tip, IsEnabled = enabled, Style = (Style)FindResource("IconBtn") };
        b.Click += (_, _) => click();
        return b;
    }

    static void Move<T>(List<T> list, int index, int delta, Action rebuild, Action changed)
    {
        int j = index + delta;
        if (j < 0 || j >= list.Count) return;
        (list[index], list[j]) = (list[j], list[index]);
        rebuild();
        changed();
    }
}
