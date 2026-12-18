using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace NovaBar;

/// <summary>
/// "Customize dock" window: a sidebar of pages (each with its own colour and icon) and, on the right, the chosen
/// page as rows in the style of Windows Settings: an icon, a title, a line saying what it does, and its control.
/// A search box finds any setting by name. Every change applies to the dock instantly.
/// </summary>
public partial class SettingsWindow : Window
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    readonly MainWindow _main;
    Config C => _main.Cfg;

    readonly StackPanel _layoutList = new(), _pinnedList = new(), _eventsList = new(), _accentRow = new() { Orientation = Orientation.Horizontal };
    readonly StackPanel _usagePanel = new();

    sealed class Page
    {
        public string Id = "", Title = "", Glyph = "", Subtitle = "";
        public Color Hue;
        public readonly StackPanel Body = new();
        public RadioButton Nav = null!;
    }

    readonly List<Page> _pages = new();
    Page _cur = null!;                                     // the page being built
    readonly List<(Page page, FrameworkElement row, string title, string text)> _index = new(); // for search
    static string s_lastPage = "appearance";               // reopen where you left off

    // each page's colour: its sidebar icon and its rows' icon tiles
    static readonly Color Violet = Rgb(0xB4, 0x8C, 0xFF), Blue = Rgb(0x7F, 0xB2, 0xFF), Orange = Rgb(0xFF, 0xA9, 0x4D),
        Green = Rgb(0x5B, 0xE4, 0x9B), Pink = Rgb(0xFF, 0x7A, 0xB6), Yellow = Rgb(0xFF, 0xD1, 0x66), Terracotta = Rgb(0xE8, 0x87, 0x5F),
        Cyan = Rgb(0x4F, 0xD1, 0xE8), Lime = Rgb(0xA3, 0xE6, 0x35), Grey = Rgb(0xA6, 0xAC, 0xB8);

    public SettingsWindow(MainWindow main)
    {
        _main = main;
        InitializeComponent();
        SourceInitialized += (_, _) => Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
        Build();
        SearchBox.TextChanged += (_, _) => Search(SearchBox.Text);
        SearchBox.KeyDown += (_, e) => { if (e.Key == Key.Escape) SearchBox.Text = ""; };
        (_pages.FirstOrDefault(p => p.Id == s_lastPage) ?? _pages[0]).Nav.IsChecked = true;
    }

    // ───────────────────────────── pages ─────────────────────────────

    void Build()
    {
        // Appearance
        NewPage("appearance", "Appearance", "", Violet, "How the dock looks: its glass, size, shape and color.");
        Section("Glass");
        SliderRow("", "Background opacity", "How solid the dock's background is.", 15, 100, C.BackgroundOpacity * 100, "{0:0}%",
            v => { C.BackgroundOpacity = v / 100; Appearance(); });
        ToggleRow("", "Frosted glass", "Blur whatever is behind the dock.", C.Blur, v => { C.Blur = v; Appearance(); });
        Section("Size and shape");
        SliderRow("", "Dock size", "Makes the whole dock bigger or smaller.", 75, 140, C.Scale * 100, "{0:0}%", v => { C.Scale = v / 100; Appearance(); });
        SliderRow("", "Corner roundness", "From nearly square to pill-shaped.", 6, 30, C.CornerRadius, "{0:0} px", v => { C.CornerRadius = v; Appearance(); });
        Section("Magnification");
        ToggleRow("", "Grow icons under the mouse", "App icons get bigger as you point at them, and the dock widens with them.", C.MagnifyApps,
            v => { C.MagnifyApps = v; Appearance(); });
        SliderRow("", "Hover size", "How big they grow.", 110, 180, C.MagnifySize * 100, "{0:0}%", v => { C.MagnifySize = v / 100; Appearance(); });
        Section("Color");
        ControlRow("", "Accent color", "Highlights on the dock: meters, the active app, the running dots.", _accentRow);
        BuildAccent();

        // Dock layout
        NewPage("layout", "Dock layout", "", Blue, "Which widgets the dock shows, and in what order (left to right).");
        Section("Widgets", "Switch a widget off to hide it. The arrows move it left or right. You can also drag widgets on the dock.");
        _cur.Body.Children.Add(_layoutList);
        BuildLayout();

        // Pinned apps
        NewPage("pinned", "Pinned apps", "", Orange, "The apps that always sit on the dock, running or not.");
        Section("Pinned", "Tip: right-click any app on the dock to pin or unpin it.");
        _cur.Body.Children.Add(_pinnedList);
        var add = new Button { Content = Labelled("", "Add an app…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Background = Accent };
        add.Click += (_, _) => AddApp();
        _cur.Body.Children.Add(add);
        BuildPinned();

        // Desktop
        NewPage("desktop", "Desktop", "", Green, "The desktop drawer, the big desktop clock and tidying your icons.");
        Section("Desktop drawer", "A frosted-glass tray on the edge of your screen with all your desktop icons, grouped. Click its arrow tab to slide it out; drag the tab to move it.");
        ToggleRow("", "Show the desktop drawer", null, C.DrawerEnabled, v => { C.DrawerEnabled = v; _main.SaveConfig(); _main.ApplyDrawer(); });
        ToggleRow("", "On the right side of the screen", "Otherwise it sits on the left.", C.DrawerRightSide, v => { C.DrawerRightSide = v; _main.SaveConfig(); _main.ApplyDrawer(); });
        ToggleRow("", "Hide the normal desktop icons", "While the drawer holds them. They come back when NovaBar exits.", C.DrawerHideDesktopIcons,
            v => { C.DrawerHideDesktopIcons = v; _main.SaveConfig(); _main.ApplyDrawer(); });

        Section("Desktop clock", "A big clock with the date, over your wallpaper and under your windows. Clicks go straight through it.");
        ToggleRow("", "Show the big clock on the desktop", null, C.DesktopClock, v => { C.DesktopClock = v; _main.SaveConfig(); _main.ApplyDesktopClock(); });
        ControlRow("", "Style", null, Choice(C.DesktopClockStyle, [("weekday", "Weekday"), ("time", "Big time")],
            v => { C.DesktopClockStyle = v; _main.SaveConfig(); _main.ApplyDesktopClock(); }));
        ControlRow("", "Font", "Empty = Bahnschrift Light (comes with Windows). Type any font you've installed, e.g. Anurati.", ClockFontBox());
        ControlRow("", "Position", null, Choice(C.DesktopClockPosition,
            [("top", "Top"), ("center", "Center"), ("topleft", "Top left"), ("topright", "Top right")],
            v => { C.DesktopClockPosition = v; _main.SaveConfig(); _main.ApplyDesktopClock(); }));
        SliderRow("", "Size", null, 80, 400, C.DesktopClockSize, "{0:0} px", v => { C.DesktopClockSize = Math.Round(v); _main.SettingsChanged(); _main.ApplyDesktopClock(); });
        ToggleRow("", "Show seconds", null, C.DesktopClockSeconds, v => { C.DesktopClockSeconds = v; _main.SaveConfig(); _main.ApplyDesktopClock(); });

        Section("Tidy desktop icons", "Lines your icons up in neat columns, one group per column. Nothing is moved into folders, renamed or deleted, and Undo puts every icon back.");
        var tidyBox = new StackPanel();
        tidyBox.Children.Add(_desktopGroups);
        var tidy = new Button { Content = Labelled("", "Tidy desktop now"), Background = Accent };
        var undo = new Button { Content = Labelled("", "Undo"), Margin = new Thickness(8, 0, 0, 0), IsEnabled = DesktopOrganizer.CanUndo };
        tidy.Click += (_, _) => { _desktopStatus.Text = DesktopOrganizer.Tidy(C.DesktopRightSide); undo.IsEnabled = DesktopOrganizer.CanUndo; };
        undo.Click += (_, _) => { _desktopStatus.Text = DesktopOrganizer.Undo(); undo.IsEnabled = DesktopOrganizer.CanUndo; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(tidy);
        buttons.Children.Add(undo);
        tidyBox.Children.Add(buttons);
        tidyBox.Children.Add(_desktopStatus);
        PanelRow("", "Groups on your desktop", null, tidyBox);
        ToggleRow("", "Line the groups up on the right", "Otherwise they start on the left of the screen.", C.DesktopRightSide, v => { C.DesktopRightSide = v; _main.SettingsChanged(); });
        ToggleRow("", "Keep it tidy", "Re-tidy whenever icons are added or removed.", C.DesktopAutoTidy,
            v => { C.DesktopAutoTidy = v; _main.SettingsChanged(); _main.ApplyDesktopAutoTidy(); });
        BuildDesktopGroups();

        // Pets
        NewPage("pets", "Pets", "", Pink, "Little pixel friends that live on top of the dock.");
        Section("On the dock", "Click a pet to make it hop, drag it anywhere or throw it. Right-click it for its menu.");
        _petToggle = ToggleRow(PetTile("wizard"), "The little wizard", "With his owl and his sparkly wand.", C.PetEnabled, _main.SetPetEnabled);
        _girlToggle = ToggleRow(PetTile("girl"), "The sister", "Auburn ponytail, mustard sweater. Throws confetti.", C.PetGirl, on => _main.SetPetOn("girl", on));
        _boyToggle = ToggleRow(PetTile("boy"), "The brother", "Green cap, orange vest. Looks through his spyglass.", C.PetBoy, on => _main.SetPetOn("boy", on));
        _claudeToggle = ToggleRow(PetTile("claude"), "Claude", "Scuttles about on four legs. Double-click it to open the Claude app.", C.PetClaude, on => _main.SetPetOn("claude", on));
        Section("Cage");
        _cageToggle = ToggleRow(ImageTile(DockPet.CageIcon, Pink, pixel: false), "Pet cage",
            "In the bottom-left corner, as tall as the dock. Drag or throw a pet in to lock it up; double-click the cage to let it out.", C.PetCage, _main.SetCageOn);

        // Schedule
        NewPage("schedule", "Schedule", "", Yellow, "Events for the schedule widget. You get a heads-up 10 minutes before each one.");
        Section("Your events");
        _cur.Body.Children.Add(_eventsList);
        Section("Add an event");
        _cur.Body.Children.Add(Card(AddEventRow()));
        BuildEvents();

        // Claude usage
        NewPage("usage", "Claude usage", "", Terracotta, "Your 5-hour session and weekly limits, read using your Claude Code login on this PC.");
        Section("Right now");
        _cur.Body.Children.Add(Card(_usagePanel));
        Section("Updates");
        SliderRow("", "Refresh every", "How often the dock checks your usage.", 1, 30, C.AiRefreshMinutes, "{0:0} min",
            v => { C.AiRefreshMinutes = (int)Math.Round(v); _main.SettingsChanged(); });
        var refresh = new Button { Content = Labelled("", "Refresh now") };
        refresh.Click += async (_, _) => { ShowUsageMessage("Refreshing…"); await _main.RefreshAiAsync(userAsked: true); };
        ControlRow("", "Check now", null, refresh);
        OnUsageUpdated();

        // Screen mirroring
        NewPage("mirror", "Screen mirroring", "", Cyan, "Show this PC's screen on your phone, or your Android phone's screen on this PC. It stays on your own network: nothing goes through the internet.");
        Section("Mirror");
        ControlRow("", "Direction", null, Choice(C.MirrorDirection, [("toPhone", "This PC → phone"), ("toPc", "Android phone → this PC")],
            v => { C.MirrorDirection = v; _main.SettingsChanged(); BuildMirror(); }), below: true);
        _cur.Body.Children.Add(Card(_mirrorPanel));
        Section("Safety");
        ControlRow("", "Stop by itself after", "A safety net in case you forget.", Choice(C.MirrorMinutes.ToString(Inv),
            [("15", "15 min"), ("30", "30 min"), ("60", "1 hour"), ("120", "2 hours")],
            v => { C.MirrorMinutes = int.Parse(v, Inv); _main.SettingsChanged(); }));
        _main.Mirror.Changed += OnMirrorChanged;
        _main.Receiver.Changed += OnMirrorChanged;
        Activated += (_, _) => OnMirrorChanged(); // back from Windows Settings: the Wireless Display feature may be installed now
        Closed += (_, _) =>
        {
            _main.Mirror.Changed -= OnMirrorChanged;
            _main.Receiver.Changed -= OnMirrorChanged;
            _main.Mirror.SettingsClosed(); // the code is only good while it's on screen here
        };
        BuildMirror();

        // File converter
        NewPage("converter", "File converter", "", Lime, "Double-click a file with the mouse wheel and pick a new type from the wheel that pops up.");
        Section("Converter", "Works in File Explorer, on the desktop and in the drawer. The new file takes the original's exact place; the original goes to the Recycle Bin, so you can always get it back. Everything stays on this PC.");
        ToggleRow("", "Double-click the mouse wheel on a file to convert it", "PDF ↔ Word, Excel → CSV, PNG ↔ JPEG, MP4 → MP3 and more.", C.FileConverter,
            v => { C.FileConverter = v; _main.SettingsChanged(); _main.ApplyFileConverter(); });
        Section("What this PC can convert");
        var abilities = new StackPanel();
        foreach (var (what, ok, how) in FileConverter.Abilities())
        {
            var line = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            var mark = new TextBlock
            {
                Text = ok ? "" : "", FontFamily = Icons, FontSize = 12, Margin = new Thickness(0, 2, 10, 0),
                Foreground = new SolidColorBrush(ok ? Green : Rgb(0xF5, 0xB0, 0x41)),
            };
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            text.Inlines.Add(new System.Windows.Documents.Run(what) { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.Run("  " + how) { Foreground = ok ? Dim : new SolidColorBrush(Rgb(0xFF, 0xD2, 0x8A)) });
            Grid.SetColumn(text, 1);
            line.Children.Add(mark);
            line.Children.Add(text);
            abilities.Children.Add(line);
        }
        _cur.Body.Children.Add(Card(abilities));

        // General
        NewPage("general", "General", "", Grey, "How NovaBar fits in with Windows.");
        Section("Windows");
        ToggleRow("", "Hide the Windows taskbar", "The dock takes its place.", C.HideWindowsTaskbar, v => { C.HideWindowsTaskbar = v; _main.SettingsChanged(shell: true); });
        ToggleRow("", "Reserve screen space", "Maximized windows stop above the dock instead of going under it.", C.ReserveScreenSpace,
            v => { C.ReserveScreenSpace = v; _main.SettingsChanged(shell: true); });
        ToggleRow("", "Start NovaBar with Windows", null, Autostart.IsEnabled, Autostart.Set);
        ToggleRow("", "Efficiency mode", "Runs at low priority, so it never slows down games or apps.", C.EfficiencyMode,
            v => { C.EfficiencyMode = v; Native.SetEfficiencyMode(v); _main.SettingsChanged(); });
        Section("Notifications and time");
        ToggleRow("", "Smart alerts", "Usage limits, RAM, CPU, battery and upcoming events.", C.SmartAlerts, v => { C.SmartAlerts = v; _main.SettingsChanged(); });
        ToggleRow("", "24-hour clock", null, C.Use24HourClock, v => { C.Use24HourClock = v; _main.ApplyAll(); });
        Section("Weather in the clock", "Enter your city's latitude and longitude (from Google Maps). Leave them empty to hide the weather.");
        ControlRow("", "Location", null, WeatherBox(), below: true);
        ToggleRow("", "Use Fahrenheit", null, C.TemperatureUnit.StartsWith("f", StringComparison.OrdinalIgnoreCase),
            v => { C.TemperatureUnit = v ? "fahrenheit" : "celsius"; _main.ApplyAll(); });

        Section("NovaBar");
        var cfg = new Button { Content = Labelled("", "Open") };
        cfg.Click += (_, _) => { _main.SaveConfig(); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{Config.FilePath}\"") { UseShellExecute = true })?.Dispose(); };
        ControlRow("", "Config file", "Every setting, in a text file.", cfg);
        if (Installer.IsInstalledCopy)
        {
            var uninstall = new Button { Content = Labelled("", "Uninstall…") };
            uninstall.Click += (_, _) =>
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Installer.InstalledExe, "--uninstall") { UseShellExecute = true })?.Dispose();
            ControlRow("", "Uninstall NovaBar", "Removes it and its shortcuts. Your Windows taskbar comes back.", uninstall);
        }
        else
        {
            var install = new Button { Content = Labelled("", "Install"), Background = Accent };
            install.Click += (_, _) =>
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--install") { UseShellExecute = true })?.Dispose();
            ControlRow("", "Install NovaBar", "Adds a Desktop and Start menu icon.", install);
        }
        var exit = new Button { Content = Labelled("", "Exit"), Background = new SolidColorBrush(Color.FromArgb(0x60, 0xE5, 0x48, 0x4D)) };
        exit.Click += (_, _) => ((App)Application.Current).Quit();
        ControlRow("", "Exit NovaBar", "Closes the dock until you start it again.", exit);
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

    // ───────────────────────────── navigation and search ─────────────────────────────

    void NewPage(string id, string title, string glyph, Color hue, string subtitle)
    {
        var page = new Page { Id = id, Title = title, Glyph = glyph, Hue = hue, Subtitle = subtitle };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 15, Foreground = new SolidColorBrush(hue), VerticalAlignment = VerticalAlignment.Center, Width = 18 });
        content.Children.Add(new TextBlock { Text = title, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        page.Nav = new RadioButton { Content = content, GroupName = "pages", Style = (Style)FindResource("Nav") };
        page.Nav.Checked += (_, _) => { if (!_searching) ShowPage(page); };
        page.Nav.Click += (_, _) => { if (_searching) SearchBox.Text = ""; }; // leaves the search for that page
        Nav.Children.Add(page.Nav);
        _pages.Add(page);
        _cur = page;
    }

    void ShowPage(Page page, FrameworkElement? focus = null)
    {
        s_lastPage = page.Id;
        PageHost.Children.Clear();
        PageHost.Children.Add(PageHeader(page.Glyph, page.Hue, page.Title, page.Subtitle));
        PageHost.Children.Add(page.Body);
        PageScroll.ScrollToTop();
        if (focus == null) return;
        // a search result: scroll to that setting and make it glow for a moment
        Dispatcher.BeginInvoke(() =>
        {
            focus.BringIntoView(new Rect(0, -40, focus.ActualWidth, focus.ActualHeight + 80));
            if (focus is Border b)
            {
                var brush = new SolidColorBrush(Color.FromArgb(0xFF, 0x3B, 0x82, 0xF6));
                b.BorderBrush = brush;
                brush.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(Color.FromArgb(0x10, 255, 255, 255), TimeSpan.FromMilliseconds(1600)) { BeginTime = TimeSpan.FromMilliseconds(500) });
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    static FrameworkElement PageHeader(string glyph, Color hue, string title, string? subtitle)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var tile = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush(Color.FromArgb(0x48, hue.R, hue.G, hue.B), Color.FromArgb(0x18, hue.R, hue.G, hue.B), 45),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, hue.R, hue.G, hue.B)), BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 22, Foreground = new SolidColorBrush(hue), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var texts = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 24, FontWeight = FontWeights.SemiBold });
        if (subtitle != null)
            texts.Children.Add(new TextBlock { Text = subtitle, Foreground = Dim, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(texts, 1);
        g.Children.Add(tile);
        g.Children.Add(texts);
        return g;
    }

    bool _searching;

    /// <summary>Lists every setting whose name or description matches; click one to jump to it.</summary>
    void Search(string text)
    {
        string q = text.Trim();
        if (q.Length == 0)
        {
            _searching = false;
            var back = _pages.FirstOrDefault(p => p.Nav.IsChecked == true) ?? _pages[0];
            ShowPage(back);
            return;
        }
        _searching = true;
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hits = _index.Where(e => words.All(w => e.text.Contains(w, StringComparison.CurrentCultureIgnoreCase) || e.page.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            .Take(40).ToList();
        PageHost.Children.Clear();
        PageHost.Children.Add(PageHeader("", Blue, "Search", hits.Count == 0 ? $"Nothing matches “{q}”." : $"{hits.Count} setting{(hits.Count == 1 ? "" : "s")} match “{q}”."));
        foreach (var (page, row, title, _) in hits)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var texts = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock { Text = title, FontSize = 14 });
            texts.Children.Add(new TextBlock { Text = page.Title, Foreground = Dim, FontSize = 12 });
            var chevron = new TextBlock { Text = "", FontFamily = Icons, FontSize = 11, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(texts, 1);
            Grid.SetColumn(chevron, 2);
            g.Children.Add(GlyphTile(page.Glyph, page.Hue));
            g.Children.Add(texts);
            g.Children.Add(chevron);
            var card = Card(g, hover: true);
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonUp += (_, _) =>
            {
                SearchBox.Text = "";
                page.Nav.IsChecked = true;
                ShowPage(page, row);
            };
            PageHost.Children.Add(card);
        }
        PageScroll.ScrollToTop();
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
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(color), Cursor = Cursors.Hand, ToolTip = hex,
                BorderBrush = selected ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)),
                BorderThickness = new Thickness(selected ? 2.5 : 1),
                Child = selected ? new TextBlock
                {
                    Text = "", FontFamily = Icons, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = color.R * 0.3 + color.G * 0.59 + color.B * 0.11 > 170 ? new SolidColorBrush(Rgb(0x1A, 0x1B, 0x1F)) : Brushes.White,
                } : null,
            };
            dot.MouseLeftButtonUp += (_, _) => { C.AccentColor = hex; Appearance(); BuildAccent(); };
            _accentRow.Children.Add(dot);
        }
    }

    static string WidgetGlyph(string id) => id switch
    {
        "launcher" => "", "desktops" => "", "ai" => "", "system" => "", "network" => "", "apps" => "",
        "media" => "", "schedule" => "", "battery" => "", "quick" => "", "tray" => "", "clock" => "",
        _ => "",
    };

    void BuildLayout()
    {
        _layoutList.Children.Clear();
        for (int i = 0; i < C.Widgets.Count; i++)
        {
            var w = C.Widgets[i];
            int index = i;
            string label = Config.AllWidgets.First(x => x.Id == w.Id).Label;
            var toggle = new CheckBox { IsChecked = w.Visible, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), ToolTip = "Show on the dock" };
            toggle.Click += (_, _) => { w.Visible = toggle.IsChecked == true; LayoutChanged(); };
            var name = new TextBlock { Text = label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            var row = ListRow(GlyphTile(WidgetGlyph(w.Id), Blue), name,
                IconButton("", "Move left", index > 0, () => Move(C.Widgets, index, -1, BuildLayout, LayoutChanged)),
                IconButton("", "Move right", index < C.Widgets.Count - 1, () => Move(C.Widgets, index, +1, BuildLayout, LayoutChanged)),
                toggle);
            _layoutList.Children.Add(row);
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
            _pinnedList.Children.Add(Card(new TextBlock { Text = "No pinned apps yet.", Foreground = Dim }));
        for (int i = 0; i < C.Pinned.Count; i++)
        {
            var p = C.Pinned[i];
            int index = i;
            string path = MainWindow.NormalizePath(p.Path);
            var icon = IconCache.ForExe(path);
            FrameworkElement lead = icon != null
                ? new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)), Child = new Image { Source = icon, Width = 22, Height = 22 } }
                : GlyphTile("", Orange);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string name = p.Name ?? IconCache.NameFor(path, System.IO.Path.GetFileNameWithoutExtension(path));
            texts.Children.Add(new TextBlock { Text = name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            texts.Children.Add(new TextBlock { Text = path, Foreground = Dim, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path });
            var row = ListRow(lead, texts,
                IconButton("", "Move left", index > 0, () => Move(C.Pinned, index, -1, BuildPinned, PinnedChanged)),
                IconButton("", "Move right", index < C.Pinned.Count - 1, () => Move(C.Pinned, index, +1, BuildPinned, PinnedChanged)),
                IconButton("", "Unpin", true, () => { C.Pinned.RemoveAt(index); BuildPinned(); PinnedChanged(); }));
            _pinnedList.Children.Add(row);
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
            _eventsList.Children.Add(Card(new TextBlock { Text = "No events yet. Add one below.", Foreground = Dim }));
        for (int i = 0; i < C.Events.Count; i++)
        {
            var ev = C.Events[i];
            int index = i;
            string when = !string.IsNullOrWhiteSpace(ev.Date) ? ev.Date!
                : ev.Days is { Count: > 0 } ? string.Join(", ", ev.Days) : "Every day";
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock { Text = ev.Title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            content.Children.Add(new TextBlock { Text = $"{ev.Time}  ·  {when}", Foreground = Dim, FontSize = 12 });
            _eventsList.Children.Add(ListRow(GlyphTile("", Yellow), content,
                IconButton("", "Remove", true, () => { C.Events.RemoveAt(index); BuildEvents(); _main.ApplyAll(); })));
        }
    }

    UIElement AddEventRow()
    {
        var title = new TextBox { Tag = "Title, e.g. Calculus lecture" };
        var time = new TextBox { Tag = "3:10 PM", Width = 100, Margin = new Thickness(8, 0, 0, 0) };
        var days = new TextBox { Tag = "Mon, Wed  or  2026-12-24  (blank = every day)", Margin = new Thickness(0, 8, 0, 0) };
        var error = new TextBlock { Foreground = new SolidColorBrush(Rgb(0xFF, 0x7A, 0x7A)), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        var add = new Button { Content = Labelled("", "Add event"), Margin = new Thickness(8, 8, 0, 0), Background = Accent };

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

        var line1 = new Grid();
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

    UIElement WeatherBox()
    {
        var lat = new TextBox { Tag = "Latitude, e.g. 21.03", Text = C.Latitude?.ToString(Inv) ?? "" };
        var lon = new TextBox { Tag = "Longitude, e.g. 105.85", Text = C.Longitude?.ToString(Inv) ?? "", Margin = new Thickness(8, 0, 0, 0) };
        var save = new Button { Content = "Save", Margin = new Thickness(8, 0, 0, 0), Background = Accent };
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
        return g;
    }

    readonly StackPanel _desktopGroups = new();
    readonly TextBlock _desktopStatus = new() { Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };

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
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = g.Key, FontWeight = FontWeights.SemiBold });
            head.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x26, Green.R, Green.G, Green.B)), CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 0, 6, 1),
                Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = g.Count().ToString(Inv), FontSize = 11, Foreground = new SolidColorBrush(Green) },
            });
            row.Children.Add(head);
            var names = new TextBlock
            {
                Text = string.Join(",  ", g.Select(i => i.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)),
                Foreground = Dim, TextWrapping = TextWrapping.Wrap, FontSize = 12.5,
            };
            Grid.SetColumn(names, 1);
            row.Children.Add(names);
            _desktopGroups.Children.Add(row);
        }
    }

    // ── screen mirroring ──

    readonly StackPanel _mirrorPanel = new();
    TextBlock? _mirrorTime;
    string _mirrorKey = "";

    static readonly string[] MirrorSafety =
    {
        "Only on networks Windows treats as private, like your home Wi-Fi. Never on public Wi-Fi.",
        "Each code works once. Nothing is shown until you click Allow on this PC, after checking the 4-digit code matches the phone's.",
        "View only: the phone can't click, type or open anything. One phone at a time.",
        "You stop it here, in Customize. As safety nets it also stops by itself at the time limit, when you lock the PC, or when the phone closes the page.",
    };

    string MirrorKey()
    {
        var m = _main.Mirror;
        var r = _main.Receiver;
        return $"{C.MirrorDirection}|{m.State}|{m.Url}|{m.Note}|{m.ViewerName}|{r.Running}|{r.Note}|{r.Installed}";
    }

    void OnMirrorChanged()
    {
        if (MirrorKey() != _mirrorKey) BuildMirror();
        else UpdateMirrorTime();
    }

    /// <summary>The phone→PC side is shown while it's receiving, or when it's chosen and this PC isn't mirroring to a phone.</summary>
    bool ShowingReceiver => _main.Receiver.Running || (_main.Mirror.State == ScreenMirror.Phase.Off && C.MirrorDirection == "toPc");

    void AddNote(string text) => _mirrorPanel.Children.Add(new Border
    {
        Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xB0, 0x20)), CornerRadius = new CornerRadius(9),
        Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 10),
        Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Rgb(0xFF, 0xD2, 0x8A)) },
    });

    void AddLines(IEnumerable<string> lines, string glyph = "")
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 6) };
        foreach (var line in lines)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var mark = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 11, Foreground = new SolidColorBrush(Cyan), Margin = new Thickness(0, 3, 10, 0) };
            var text = new TextBlock { Text = line, Foreground = Dim, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(text, 1);
            g.Children.Add(mark);
            g.Children.Add(text);
            panel.Children.Add(g);
        }
        _mirrorPanel.Children.Add(panel);
    }

    static void OpenSettingsPage(string uri)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { App.Log(ex.Message); }
    }

    /// <summary>Android phone → this PC, through Windows' Wireless Display app.</summary>
    void BuildReceiver()
    {
        var r = _main.Receiver;
        string pc = PhoneReceiver.PcName;
        if (r.Note != null) AddNote(r.Note);
        if (r.Running)
        {
            _mirrorPanel.Children.Add(LiveTitle($"Receiving: your phone can now cast to “{pc}”"));
            _mirrorTime = new TextBlock { Foreground = Dim, Margin = new Thickness(0, 4, 0, 0) };
            _mirrorPanel.Children.Add(_mirrorTime);
            AddLines(new[]
            {
                $"On your Android phone, swipe down from the top and tap Smart View, Screen cast, Cast or Wireless projection (the name depends on the phone), then choose “{pc}”.",
                "Windows asks whether to allow the phone. Allow it only if it's your own phone, and type the PIN if one is shown.",
            });
            var stop = new Button
            {
                Content = Labelled("", "Stop receiving"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8),
                Background = new SolidColorBrush(Color.FromArgb(0xC0, 0xE5, 0x48, 0x4D)),
            };
            stop.Click += (_, _) => r.Stop(null);
            _mirrorPanel.Children.Add(stop);
            return;
        }
        if (!r.Installed)
        {
            _mirrorPanel.Children.Add(new TextBlock { Text = "One-time setup: add Windows' free Wireless Display feature", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            _mirrorPanel.Children.Add(new TextBlock
            {
                Text = "Windows shows a phone's screen with its own Wireless Display app. In Optional features, choose View features (or Add a feature), " +
                       "search for “Wireless Display” and install it. It takes a minute or two; then come back here.",
                Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
            var open = new Button { Content = "Open Optional features", Background = Accent };
            open.Click += (_, _) => OpenSettingsPage("ms-settings:optionalfeatures");
            var again = new Button { Content = Labelled("", "Check again"), Margin = new Thickness(8, 0, 0, 0) };
            again.Click += (_, _) => BuildMirror();
            buttons.Children.Add(open);
            buttons.Children.Add(again);
            _mirrorPanel.Children.Add(buttons);
            return;
        }
        var start = new Button { Content = Labelled("", "Start receiving"), HorizontalAlignment = HorizontalAlignment.Left, Background = Accent };
        start.Click += (_, _) => r.Start();
        _mirrorPanel.Children.Add(start);
        AddLines(new[]
        {
            "Press Start receiving. Windows' Wireless Display window opens and waits for your phone.",
            $"On your Android phone, swipe down from the top and tap Smart View, Screen cast, Cast or Wireless projection (the name depends on the phone). Choose “{pc}”.",
            "Windows asks whether to allow the phone. Allow it only if it's your own phone, and type the PIN if one is shown.",
        });
        AddLines(new[]
        {
            "Your PC can only be found for casting while the Wireless Display window is open. NovaBar closes it when you press Stop here and, as safety nets, at the time limit, when you lock the PC, and when NovaBar exits.",
            "Safest: in Windows' projection settings, choose to be asked every time and to always require a PIN.",
            "Works with most Samsung, Xiaomi, OnePlus, Oppo, Motorola and Huawei phones. Google Pixel phones and iPhones can't cast to Windows. The PC's Wi-Fi must support Miracast; the Wireless Display window tells you if it doesn't.",
        }, "");
        var settings = new Button { Content = "Open projection settings", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        settings.Click += (_, _) => OpenSettingsPage("ms-settings:project");
        _mirrorPanel.Children.Add(settings);
    }

    static FrameworkElement LiveTitle(string text)
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Rgb(0xFF, 0x5A, 0x5A)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        return title;
    }

    void BuildMirror()
    {
        var m = _main.Mirror;
        _mirrorKey = MirrorKey();
        _mirrorPanel.Children.Clear();
        _mirrorTime = null;
        if (ShowingReceiver)
        {
            BuildReceiver();
            UpdateMirrorTime();
            return;
        }
        if (m.Note != null) AddNote(m.Note);

        switch (m.State)
        {
            case ScreenMirror.Phase.Off:
            {
                var start = new Button { Content = Labelled("", "Start mirroring"), HorizontalAlignment = HorizontalAlignment.Left, Background = Accent };
                start.Click += (_, _) => m.Start();
                _mirrorPanel.Children.Add(start);
                AddLines(MirrorSafety, "");
                break;
            }
            case ScreenMirror.Phase.Waiting:
            {
                var bmp = QrCode.ToBitmap(QrCode.Encode(m.Url!));
                int side = bmp.PixelWidth * Math.Max(4, 200 / bmp.PixelWidth); // whole pixels per module: crisp
                var img = new Image { Source = bmp, Width = side, Height = side, Stretch = Stretch.Uniform, ToolTip = "Scan with your phone's camera" };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                var qr = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(10), Child = img, VerticalAlignment = VerticalAlignment.Top };

                var info = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };
                info.Children.Add(new TextBlock { Text = "Scan this with your phone's camera", FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                info.Children.Add(new TextBlock { Text = $"Your phone must be on the same {m.NetworkKind}: “{m.NetworkName}”. Then click Allow when this PC asks.", Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                _mirrorTime = new TextBlock { Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
                info.Children.Add(_mirrorTime);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                var fresh = new Button { Content = Labelled("", "New code") };
                fresh.Click += (_, _) => m.NewCode();
                var cancel = new Button { Content = "Cancel", Margin = new Thickness(8, 0, 0, 0) };
                cancel.Click += (_, _) => m.Stop(null);
                buttons.Children.Add(fresh);
                buttons.Children.Add(cancel);
                info.Children.Add(buttons);
                info.Children.Add(new TextBlock { Text = "Or type this address in the phone's browser:", Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 12, 0, 4) });
                info.Children.Add(new TextBox { Text = m.Url, IsReadOnly = true, FontSize = 12 });
                info.Children.Add(new TextBlock
                {
                    Text = "Page won't open on the phone? If Windows asks about its firewall, allow NovaBar on Private networks only.",
                    Foreground = Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
                });

                var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(info, 1);
                g.Children.Add(qr);
                g.Children.Add(info);
                _mirrorPanel.Children.Add(g);
                break;
            }
            case ScreenMirror.Phase.Asking:
            {
                _mirrorPanel.Children.Add(new TextBlock { Text = "Waiting for your answer…", FontWeight = FontWeights.SemiBold });
                _mirrorPanel.Children.Add(new TextBlock
                {
                    Text = "A window on this PC asks whether to let the phone watch. Allow it only if its 4-digit code matches the one on your phone.",
                    Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                });
                var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 8) };
                cancel.Click += (_, _) => m.Stop(null);
                _mirrorPanel.Children.Add(cancel);
                break;
            }
            case ScreenMirror.Phase.Live:
            {
                _mirrorPanel.Children.Add(LiveTitle($"Mirroring to {m.ViewerName} ({m.ViewerIp})"));
                _mirrorTime = new TextBlock { Foreground = Dim, Margin = new Thickness(0, 4, 0, 0) };
                _mirrorPanel.Children.Add(_mirrorTime);
                var stop = new Button
                {
                    Content = Labelled("", "Stop mirroring"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 8),
                    Background = new SolidColorBrush(Color.FromArgb(0xC0, 0xE5, 0x48, 0x4D)),
                };
                stop.Click += (_, _) => m.Stop(null);
                _mirrorPanel.Children.Add(stop);
                break;
            }
        }
        _mirrorPanel.Children.Add(InlineRow("Picture", Choice(C.MirrorQuality, [("smooth", "Smooth"), ("balanced", "Balanced"), ("sharp", "Sharp")],
            v => { C.MirrorQuality = v; _main.SettingsChanged(); _main.Mirror.SetQuality(v); })));
        UpdateMirrorTime();
    }

    void UpdateMirrorTime()
    {
        if (_mirrorTime == null) return;
        var m = _main.Mirror;
        var now = DateTime.Now;
        if (ShowingReceiver)
        {
            var r = _main.Receiver;
            int left = (int)Math.Ceiling(Math.Max(0, (r.EndsAt - now).TotalMinutes));
            _mirrorTime.Text = $"Stops by itself at {r.EndsAt.ToString(C.Use24HourClock ? "HH:mm" : "h:mm tt", Inv)} ({left} min left).";
        }
        else if (m.State == ScreenMirror.Phase.Waiting)
        {
            var left = m.CodeExpiresAt > now ? m.CodeExpiresAt - now : TimeSpan.Zero;
            _mirrorTime.Text = $"For your safety the code changes in {(int)left.TotalMinutes}:{left.Seconds:00}.";
        }
        else if (m.State == ScreenMirror.Phase.Live)
        {
            int min = (int)Math.Ceiling(Math.Max(0, (m.EndsAt - now).TotalMinutes));
            _mirrorTime.Text = $"Stops by itself at {m.EndsAt.ToString(C.Use24HourClock ? "HH:mm" : "h:mm tt", Inv)} ({min} min left). View only.";
        }
    }

    // ── Claude usage ──

    void ShowUsageMessage(string text, bool warning = false)
    {
        _usagePanel.Children.Clear();
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var mark = new TextBlock
        {
            Text = warning ? "" : "", FontFamily = Icons, FontSize = 14, Margin = new Thickness(0, 1, 12, 0),
            Foreground = new SolidColorBrush(warning ? Rgb(0xF5, 0xB0, 0x41) : Terracotta),
        };
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        Grid.SetColumn(t, 1);
        g.Children.Add(mark);
        g.Children.Add(t);
        _usagePanel.Children.Add(g);
    }

    /// <summary>Called by the dock whenever a Claude usage refresh finishes.</summary>
    public void OnUsageUpdated()
    {
        var u = _main.LastUsage;
        string credPath = ClaudeUsage.CredentialsPath(C.ClaudeConfigDir);
        if (u == null)
        {
            ShowUsageMessage(C.IsVisible("ai") ? "Loading…" : "The Claude usage widget is hidden. Turn it on in Dock layout.");
            return;
        }
        if (u.Error != null && u.Session == null && u.Weekly == null)
        {
            ShowUsageMessage(u.NeedsSignIn
                ? "Your Claude login has ended and couldn't be renewed.\nClick the usage meter on the dock to sign in again (it opens your browser), then the numbers come back by themselves."
                : u.Expired
                ? $"{u.Error}\nNovaBar renews the login Claude Code saved at:\n{credPath}\nby asking Claude Code to do it (no usage is spent). Press Refresh now to try again."
                : $"{u.Error}\nNovaBar reads the login Claude Code saved at:\n{credPath}\nOpen Claude Code and sign in with your Claude account, then press Refresh now.", warning: true);
            return;
        }
        var now = DateTime.Now;
        _usagePanel.Children.Clear();
        void Meter(string label, UsageWindow? w, bool countdown)
        {
            var head = new Grid { Margin = new Thickness(0, _usagePanel.Children.Count == 0 ? 0 : 14, 0, 6) };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock { Text = label, FontSize = 14 });
            double pct = w == null ? 0 : Math.Clamp(w.Percent, 0, 100);
            var value = new TextBlock { Text = w == null ? "n/a" : $"{w.Percent:0}% used", FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(value, 1);
            head.Children.Add(value);
            _usagePanel.Children.Add(head);

            // the bar: green while there's plenty left, amber when it's getting close, red near the limit
            var fill = pct >= 90 ? Rgb(0xFF, 0x5A, 0x5A) : pct >= 70 ? Rgb(0xF5, 0xB0, 0x41) : Terracotta;
            var bar = new Grid { Height = 8 };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(pct, 0.001), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(100 - pct, 0.001), GridUnitType.Star) });
            var track = new Border { CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)) };
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            if (pct > 0) bar.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(fill) });
            _usagePanel.Children.Add(bar);

            if (w?.ResetsAt is { } r)
                _usagePanel.Children.Add(new TextBlock
                {
                    Text = countdown ? $"Resets in {(int)(r - now).TotalHours}h {(r - now).Minutes:00}m" : $"Resets {r.ToString("ddd d MMM, h:mm tt", Inv)}",
                    Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 6, 0, 0),
                });
        }
        Meter("Session (5-hour)", u.Session, true);
        Meter("Weekly", u.Weekly, false);
        _usagePanel.Children.Add(new TextBlock { Text = $"Updated {u.FetchedAt.ToString("h:mm tt", Inv)}", Foreground = Dim, FontSize = 11.5, Margin = new Thickness(0, 14, 0, 0) });
    }

    // ───────────────────────────── building blocks ─────────────────────────────

    static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    static Brush Dim => new SolidColorBrush(Rgb(0x8D, 0x91, 0x98));
    static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    Brush Accent => (Brush)FindResource("AccentBrush");

    /// <summary>A heading over a group of rows, with an optional line of explanation.</summary>
    void Section(string title, string? note = null)
    {
        var p = _cur.Body;
        var head = new TextBlock
        {
            Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Rgb(0xC9, 0xCC, 0xD2)),
            Margin = new Thickness(2, p.Children.Count == 0 ? 14 : 24, 0, note == null ? 8 : 2),
        };
        p.Children.Add(head);
        Index(head, title, note); // sections are searchable too ("widgets", "cage"…)
        if (note != null)
            p.Children.Add(new TextBlock { Text = note, Foreground = Dim, FontSize = 12, Margin = new Thickness(2, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
    }

    static Border Card(UIElement child, bool hover = false)
    {
        var normal = Rgb(0x1B, 0x1C, 0x21);
        var card = new Border
        {
            Background = new SolidColorBrush(normal),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x10, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 4),
            Child = child,
        };
        if (hover)
        {
            card.MouseEnter += (_, _) => card.Background = new SolidColorBrush(Rgb(0x22, 0x23, 0x29));
            card.MouseLeave += (_, _) => card.Background = new SolidColorBrush(normal);
        }
        return card;
    }

    static Border GlyphTile(string glyph, Color hue, double size = 34) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromArgb(0x24, hue.R, hue.G, hue.B)),
        Child = new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 16, Foreground = new SolidColorBrush(hue), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    static Border ImageTile(ImageSource src, Color hue, bool pixel)
    {
        var img = new Image { Source = src, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(4) };
        RenderOptions.SetBitmapScalingMode(img, pixel ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        return new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(11), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x1C, hue.R, hue.G, hue.B)), Child = img,
        };
    }

    /// <summary>A pet's standing pose, trimmed to its pixels, as a row icon.</summary>
    static Border PetTile(string id)
    {
        var frame = DockPet.DebugFrames(id)[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        var px = new byte[w * h * 4];
        frame.CopyPixels(px, w * 4, 0);
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[(y * w + x) * 4 + 3] != 0) { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); }
        BitmapSource src = x1 < 0 ? frame : new CroppedBitmap(frame, new Int32Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1));
        // the pets are 40×56 or smaller: shown at half size they'd lose their faces, so the tile shows them at
        // their own size when they fit, and shrinks only the tall ones (smoothly)
        var tile = ImageTile(src, Pink, pixel: src.PixelHeight <= 38);
        return tile;
    }

    static StackPanel Labelled(string glyph, string text)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(new TextBlock { Text = glyph, FontFamily = Icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    static StackPanel Texts(string title, string? desc)
    {
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 16, 0) };
        t.Children.Add(new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (desc != null)
            t.Children.Add(new TextBlock { Text = desc, Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        return t;
    }

    void Index(FrameworkElement row, string title, string? desc) => _index.Add((_cur, row, title, title + " " + desc));

    /// <summary>An on/off row: clicking anywhere on it flips the switch.</summary>
    CheckBox ToggleRow(string glyph, string title, string? desc, bool value, Action<bool> onChange) =>
        ToggleRow(GlyphTile(glyph, _cur.Hue), title, desc, value, onChange);

    CheckBox ToggleRow(FrameworkElement lead, string title, string? desc, bool value, Action<bool> onChange)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var texts = Texts(title, desc);
        Grid.SetColumn(texts, 1);
        g.Children.Add(lead);
        g.Children.Add(texts);
        var cb = new CheckBox { Content = g, IsChecked = value };
        cb.Click += (_, _) => onChange(cb.IsChecked == true);
        var card = Card(cb, hover: true);
        _cur.Body.Children.Add(card);
        Index(card, title, desc);
        return cb;
    }

    /// <summary>A row with any control on the right (or, for wide ones, under the text).</summary>
    void ControlRow(string glyph, string title, string? desc, UIElement control, bool below = false)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var tile = GlyphTile(glyph, _cur.Hue);
        var texts = Texts(title, desc);
        Grid.SetColumn(texts, 1);
        g.Children.Add(tile);
        g.Children.Add(texts);
        if (control is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        if (below)
        {
            Grid.SetRow(control, 1);
            Grid.SetColumn(control, 1);
            Grid.SetColumnSpan(control, 2);
            if (control is FrameworkElement f) f.Margin = new Thickness(14, 10, 0, 2);
        }
        else Grid.SetColumn(control, 2);
        g.Children.Add(control);
        var card = Card(g);
        _cur.Body.Children.Add(card);
        Index(card, title, desc);
    }

    /// <summary>A row whose content (a list, buttons…) sits under its title.</summary>
    void PanelRow(string glyph, string title, string? desc, UIElement content) => ControlRow(glyph, title, desc, content, below: true);

    void SliderRow(string glyph, string title, string? desc, double min, double max, double value, string fmt, Action<double> onChange)
    {
        var valueText = new TextBlock
        {
            Text = string.Format(Inv, fmt, value), Width = 56, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = FontWeights.SemiBold, Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        var slider = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = 210, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => { valueText.Text = string.Format(Inv, fmt, e.NewValue); onChange(e.NewValue); };
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        p.Children.Add(slider);
        p.Children.Add(valueText);
        ControlRow(glyph, title, desc, p);
    }

    /// <summary>A small label + control line inside a card (used in the mirroring panel).</summary>
    static FrameworkElement InlineRow(string label, UIElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 10, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    /// <summary>The desktop clock's font: the name of any font installed on this PC (empty = the built-in thin font).</summary>
    FrameworkElement ClockFontBox()
    {
        var box = new TextBox { Text = C.DesktopClockFont, Width = 200, Tag = "Bahnschrift Light", VerticalContentAlignment = VerticalAlignment.Center };
        void Apply()
        {
            if (box.Text.Trim() == C.DesktopClockFont) return;
            C.DesktopClockFont = box.Text.Trim();
            _main.SaveConfig();
            _main.ApplyDesktopClock();
        }
        box.LostFocus += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Apply(); };
        return box;
    }

    /// <summary>A segmented control, one option per segment; the chosen one is filled with the accent colour.</summary>
    FrameworkElement Choice(string current, (string value, string label)[] options, Action<string> onChange)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        var buttons = new List<(Button b, string v)>();
        void Paint(string chosen)
        {
            foreach (var (b, v) in buttons)
            {
                bool on = v == chosen;
                b.Background = on ? Accent : Brushes.Transparent;
                b.Foreground = on ? Brushes.White : new SolidColorBrush(Rgb(0xC4, 0xC7, 0xCE));
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        foreach (var (value, label) in options)
        {
            var b = new Button { Content = label, Style = (Style)FindResource("Seg") };
            b.Click += (_, _) => { Paint(value); onChange(value); };
            buttons.Add((b, value));
            panel.Children.Add(b);
        }
        Paint(options.Any(o => o.value == current) ? current : options[0].value);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x12, 255, 255, 255)), CornerRadius = new CornerRadius(9), Padding = new Thickness(3),
            HorizontalAlignment = HorizontalAlignment.Left, Child = panel,
        };
    }

    CheckBox? _petToggle, _girlToggle, _boyToggle, _claudeToggle, _cageToggle;

    /// <summary>A pet or the cage was switched from its own menu or the dock's: keep the switches in step.</summary>
    public void RefreshPetToggle()
    {
        if (_petToggle != null) _petToggle.IsChecked = C.PetEnabled;
        if (_girlToggle != null) _girlToggle.IsChecked = C.PetGirl;
        if (_boyToggle != null) _boyToggle.IsChecked = C.PetBoy;
        if (_claudeToggle != null) _claudeToggle.IsChecked = C.PetClaude;
        if (_cageToggle != null) _cageToggle.IsChecked = C.PetCage;
    }

    /// <summary>A list item: an icon, its content, then buttons on the right.</summary>
    static FrameworkElement ListRow(FrameworkElement lead, UIElement content, params UIElement[] buttons)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (content is FrameworkElement fe) fe.Margin = new Thickness(14, 0, 12, 0);
        Grid.SetColumn((UIElement)content, 1);
        var bp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons) bp.Children.Add(b);
        Grid.SetColumn(bp, 2);
        g.Children.Add(lead);
        g.Children.Add(content);
        g.Children.Add(bp);
        var card = Card(g, hover: true);
        card.Padding = new Thickness(12, 8, 12, 8);
        return card;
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

    // ───────────────────────────── snapshots (layout checks) ─────────────────────────────

    /// <summary>Renders every page, whole (not just what fits the window), to png files: path, then path.&lt;page&gt;.png.</summary>
    public async Task SaveSnapshotsAsync(string path)
    {
        string stem = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? "", System.IO.Path.GetFileNameWithoutExtension(path));
        var sidebar = (FrameworkElement)Root.Children[0];
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Nav.IsChecked = true;
            // let the window lay out and draw the page normally first
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            // then the page column alone, at its full height (the scroll area would cut it off)
            double viewW = PageScroll.ViewportWidth > 0 ? PageScroll.ViewportWidth : PageScroll.ActualWidth;
            PageHost.Measure(new Size(viewW, double.PositiveInfinity));
            PageHost.Arrange(new Rect(0, 0, viewW, PageHost.DesiredSize.Height));
            double pageW = PageHost.ActualWidth, pageH = PageHost.ActualHeight;
            double left = sidebar.ActualWidth + (viewW - pageW - PageHost.Margin.Left - PageHost.Margin.Right) / 2 + PageHost.Margin.Left;
            double height = Math.Max(sidebar.ActualHeight, pageH + PageHost.Margin.Top + PageHost.Margin.Bottom);
            double width = Root.ActualWidth;

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Rgb(0x11, 0x12, 0x15)), null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new SolidColorBrush(Rgb(0x17, 0x18, 0x1C)), null, new Rect(0, 0, sidebar.ActualWidth, height));
                dc.DrawRectangle(new VisualBrush(sidebar) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, sidebar.ActualWidth, sidebar.ActualHeight) },
                    null, new Rect(0, 0, sidebar.ActualWidth, sidebar.ActualHeight));
                dc.DrawRectangle(new VisualBrush(PageHost) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, pageW, pageH) },
                    null, new Rect(left, PageHost.Margin.Top, pageW, pageH));
            }
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(i == 0 ? path : $"{stem}.{_pages[i].Id}.png")) enc.Save(fs);
            PageHost.InvalidateMeasure(); // back to the window's own layout
        }
    }
}
