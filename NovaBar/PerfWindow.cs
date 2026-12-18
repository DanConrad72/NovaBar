using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// The Performance window, opened from the CPU / RAM widget: live CPU and memory with a minute of history, how full
/// each drive is, your network (speed, ping and the devices on it), the apps working your PC hardest, the apps running in the background, and smart suggestions of what
/// to close to get speed back (with how much each would free). Windows' own processes and NovaBar are never offered
/// for closing; "Close" asks the app to close (it can save your work), "End" force-quits after a confirming second click.
/// It reads the system every 1.5 s only while it's open, on a background thread, and frees everything when closed.
/// </summary>
internal sealed partial class PerfWindow : Window
{
    enum Tab { Suggestions, Heaviest, Background, Storage, Network }

    sealed class Suggestion
    {
        public PerfSampler.App App = null!;
        public string Reason = "";
        public bool End;            // end the processes (no window to close)
        public double Benefit;
    }

    const double W = 540, ListMax = 320, NetListMax = 600; // the Network tab has the whole window to itself
    const int History = 60;

    static readonly Brush Bg = Fz(0xFF, 0x1B, 0x1C, 0x20), Card = Fz(0xFF, 0x25, 0x27, 0x2C), CardLine = Fz(0x14, 0xFF, 0xFF, 0xFF),
        Text = Fz(0xFF, 0xF4, 0xF5, 0xF6), Dim = Fz(0xFF, 0x8D, 0x91, 0x98), Faint = Fz(0xFF, 0x5E, 0x62, 0x6A),
        RowHover = Fz(0x10, 0xFF, 0xFF, 0xFF), BtnBg = Fz(0x1C, 0xFF, 0xFF, 0xFF), BtnHover = Fz(0x30, 0xFF, 0xFF, 0xFF),
        Good = Fz(0xFF, 0x4C, 0xD0, 0x8A), Warn = Fz(0xFF, 0xF2, 0xB8, 0x4B), Bad = Fz(0xFF, 0xFF, 0x6B, 0x6B),
        Danger = Fz(0xFF, 0xD9, 0x3F, 0x3F), Track = Fz(0x18, 0xFF, 0xFF, 0xFF), Accent = Fz(0xFF, 0x7F, 0xB2, 0xFF);

    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe", "arc.exe", "zen.exe" };
    static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "steamwebhelper.exe", "EpicGamesLauncher.exe", "EpicWebHelper.exe", "Battle.net.exe", "EADesktop.exe",
        "EABackgroundService.exe", "Origin.exe", "upc.exe", "UbisoftConnect.exe", "GalaxyClient.exe", "RiotClientServices.exe",
        "RiotClientUx.exe", "RockstarService.exe", "Launcher.exe",
    };

    // cloud sync: fine to end, but say what that means
    static readonly HashSet<string> Syncers = new(StringComparer.OrdinalIgnoreCase)
    {
        "OneDrive.exe", "OneDrive.Sync.Service.exe", "Dropbox.exe", "GoogleDriveFS.exe", "iCloudDrive.exe", "iCloudServices.exe",
        "MEGAsync.exe", "Box.exe", "pCloud.exe",
    };

    readonly PerfSampler _sampler = new();
    readonly DispatcherTimer _timer;
    readonly Queue<double> _cpuHist = new(), _memHist = new();
    readonly Dictionary<string, BitmapSource?> _icons = new();
    readonly HashSet<string> _ignored = new();
    readonly Dictionary<string, long> _closing = new();   // asked to close at (ms)
    readonly Dictionary<string, Row> _rows = new();
    PerfSampler.Snapshot? _snap;
    bool _busy;
    Tab _tab = Tab.Suggestions;
    long _messageUntil;

    // header
    readonly TextBlock _status = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly Ellipse _statusDot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly Border _statusChip = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
    readonly Ellipse _live = new() { Width = 6, Height = 6, Fill = Good, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _title = new() { Text = "Performance", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) };
    UIElement _metersRow = null!, _tilesRow = null!; // CPU / memory and the three tiles: not on the Network tab
    // the two gauges
    readonly Meter _cpu = new("CPU"), _mem = new("Memory");
    readonly StorageCard _storage = new();
    ScrollViewer _storageScroll = null!;
    int _drivesTick;
    bool _drivesBusy;
    // open / background / processes, as three small tiles
    readonly StatTile _openTile = new("Open apps"), _bgTile = new("In background"), _procTile = new("Processes");
    readonly Grid _listHost = new() { MaxHeight = ListMax, Margin = new Thickness(0, 8, 0, 0) };
    double _anchorBottom = double.NaN;
    // tabs, the smart summary, the list
    readonly Dictionary<Tab, (Border box, TextBlock label)> _tabs = new();
    readonly Border _summary = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _summaryText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Text, VerticalAlignment = VerticalAlignment.Center };
    // "Close all": every suggestion at once (a second click confirms, since apps with no window are ended)
    readonly Border _closeAll = new()
    {
        CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 5, 11, 5), Margin = new Thickness(10, 0, 0, 0), Cursor = Cursors.Hand,
        VerticalAlignment = VerticalAlignment.Center, Background = BtnBg,
    };
    readonly TextBlock _closeAllText = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Text };
    List<Suggestion> _suggested = new();
    long _closeAllConfirmUntil;
    readonly StackPanel _list = new();
    readonly ScrollViewer _scroll;
    readonly TextBlock _empty = new() { FontSize = 12, Foreground = Dim, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(20, 16, 20, 14) };
    readonly TextBlock _message = new() { FontSize = 11, Foreground = Warn, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(2, 8, 2, 0) };

    public Action? OpenTaskManager;

    public PerfWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = Bg;
        Width = W;
        SizeToContent = SizeToContent.Height;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Foreground = Text;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Title = "NovaBar performance";

        var root = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        root.Children.Add(Header());

        var meters = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        meters.ColumnDefinitions.Add(new ColumnDefinition());
        meters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        meters.ColumnDefinitions.Add(new ColumnDefinition());
        meters.Children.Add(_cpu.Root);
        Grid.SetColumn(_mem.Root, 2);
        meters.Children.Add(_mem.Root);
        root.Children.Add(meters);
        _metersRow = meters;
        var tiles = new UniformGridLite { Margin = new Thickness(-4, 10, -4, 0) };
        foreach (var (tile, tip, tab) in new[]
                 {
                     (_openTile, "Apps with a window open. Click to see the heaviest.", Tab.Heaviest),
                     (_bgTile, "Your apps running with no window: tray apps, helpers and updaters. Click to see them.", Tab.Background),
                     (_procTile, "Every process running, Windows' own included.", (Tab?)null),
                 })
        {
            tile.Root.ToolTip = tip;
            if (tab is { } t)
            {
                tile.Root.Cursor = Cursors.Hand;
                tile.Root.MouseLeftButtonUp += (_, e) => { e.Handled = true; SelectTab(t); };
                tile.Root.MouseEnter += (_, _) => tile.Root.Background = BtnBg;
                tile.Root.MouseLeave += (_, _) => tile.Root.Background = Card;
            }
            tiles.Children.Add(tile.Root);
        }
        root.Children.Add(tiles);
        _tilesRow = tiles;

        root.Children.Add(Tabs());
        var summaryRow = new Grid();
        summaryRow.ColumnDefinitions.Add(new ColumnDefinition());
        summaryRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        summaryRow.Children.Add(_summaryText);
        _closeAll.Child = _closeAllText;
        _closeAll.MouseEnter += (_, _) => PaintCloseAll();
        _closeAll.MouseLeave += (_, _) => PaintCloseAll();
        _closeAll.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseAllClicked(); };
        Grid.SetColumn(_closeAll, 1);
        summaryRow.Children.Add(_closeAll);
        _summary.Child = summaryRow;
        root.Children.Add(_summary);

        _scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _scroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), SlimScrollBar());
        _listHost.Children.Add(_scroll);
        _listHost.Children.Add(_empty);
        _storageScroll = new ScrollViewer { Content = _storage.Root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Visibility = Visibility.Collapsed };
        _storageScroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), SlimScrollBar());
        _listHost.Children.Add(_storageScroll);
        _netScroll = new ScrollViewer { Content = _net.Root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Visibility = Visibility.Collapsed };
        _netScroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), SlimScrollBar());
        _listHost.Children.Add(_netScroll);
        root.Children.Add(_listHost);
        root.Children.Add(_message);
        Content = root;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
        _timer.Tick += (_, _) => Refresh();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return (IntPtr)Native.MA_NOACTIVATE; }
                return IntPtr.Zero;
            });
            int on = 1, round = 2 /* DWMWCP_ROUND */, border = 0x00403C3A;
            Native.DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
            Native.DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
            Native.DwmSetWindowAttribute(hwnd, 34 /* DWMWA_BORDER_COLOR */, ref border, sizeof(int));
        };
        Closed += (_, _) => { _timer.Stop(); _sampler.Dispose(); };
        SizeChanged += (_, _) => Reposition();
        SelectTab(Tab.Suggestions);
        _empty.Text = "Measuring…";
    }

    /// <summary>Dev aid (--perf-snapshot): switch tabs.</summary>
    internal void DebugTab(int i) => SelectTab((Tab)i);

    /// <summary>Opens above the widget: <paramref name="anchorX"/> is its centre and <paramref name="bottom"/> the dock's top (DIPs).</summary>
    public void ShowAbove(double anchorX, double bottom)
    {
        _anchorBottom = bottom;
        Show();
        UpdateLayout();
        var work = SystemParameters.WorkArea;
        Left = Math.Clamp(anchorX - ActualWidth / 2, work.Left + 8, SystemParameters.PrimaryScreenWidth - ActualWidth - 8);
        Reposition();
        if (_snap == null && _cpuHist.Count > 0) _cpu.Set(_cpuHist.Last(), "", "Measuring…", _cpuHist);
        if (_snap == null && _memHist.Count > 0) _mem.Set(_memHist.Last(), "", "Measuring…", _memHist);
        Refresh();
        _timer.Start();
    }

    /// <summary>
    /// The dock's own CPU and memory readings from the last minute and a half (one a second), so the graphs are
    /// full the moment the window opens instead of starting empty.
    /// </summary>
    public void Seed(IReadOnlyList<double> cpu, IReadOnlyList<double> mem)
    {
        static IEnumerable<double> Every1_5s(IReadOnlyList<double> s)
        {
            var picked = new List<double>();
            for (int k = 0; picked.Count < History - 1; k++)
            {
                int i = s.Count - 1 - (int)Math.Round(k * 1.5);
                if (i < 0) break;
                picked.Add(s[i]);
            }
            picked.Reverse();
            return picked;
        }
        foreach (var v in Every1_5s(cpu)) Push(_cpuHist, v);
        foreach (var v in Every1_5s(mem)) Push(_memHist, v);
    }

    /// <summary>Keeps the window sitting just above the dock as its height changes, and keeps it on the screen by
    /// making the list shorter when there isn't room.</summary>
    void Reposition()
    {
        if (double.IsNaN(_anchorBottom) || !IsLoaded) return;
        var work = SystemParameters.WorkArea;
        double room = _anchorBottom - 12 - (work.Top + 8);
        if (ActualHeight > room + 0.5 && _listHost.MaxHeight > 120)
        {
            _listHost.MaxHeight = Math.Max(120, _listHost.MaxHeight - (ActualHeight - room)); // the next SizeChanged places it
            return;
        }
        Top = Math.Max(work.Top + 8, _anchorBottom - ActualHeight - 12);
    }

    // ───────────────────────────── building ─────────────────────────────

    UIElement Header()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(_title);
        var chip = new StackPanel { Orientation = Orientation.Horizontal };
        chip.Children.Add(_statusDot);
        chip.Children.Add(_status);
        _statusChip.Child = chip;
        titleRow.Children.Add(_statusChip);
        left.Children.Add(titleRow);
        var liveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(1, 3, 0, 0) };
        liveRow.Children.Add(_live);
        liveRow.Children.Add(new TextBlock { Text = "Live · updates every 1.5 s", FontSize = 11, Foreground = Dim });
        left.Children.Add(liveRow);
        g.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        right.Children.Add(Button("Task Manager", () => { OpenTaskManager?.Invoke(); Close(); }, small: true));
        var x = Button("✕", Close, small: true);
        x.Margin = new Thickness(6, 0, 0, 0);
        right.Children.Add(x);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }

    UIElement Tabs()
    {
        var bar = new Border { Background = Card, CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Margin = new Thickness(0, 14, 0, 0) };
        var g = new UniformGridLite();
        foreach (var t in new[] { Tab.Suggestions, Tab.Heaviest, Tab.Background, Tab.Storage, Tab.Network })
        {
            var label = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var box = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(0, 6, 0, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = label };
            var tab = t;
            box.MouseLeftButtonUp += (_, e) => { e.Handled = true; SelectTab(tab); };
            box.MouseEnter += (_, _) => { if (_tab != tab) box.Background = RowHover; };
            box.MouseLeave += (_, _) => { if (_tab != tab) box.Background = Brushes.Transparent; };
            _tabs[t] = (box, label);
            g.Children.Add(box);
        }
        bar.Child = g;
        return bar;
    }

    void SelectTab(Tab t)
    {
        _tab = t;
        // the Network tab is about the network only: no CPU / memory meters, tiles or "Running smoothly" there
        bool net = t == Tab.Network;
        var perf = net ? Visibility.Collapsed : Visibility.Visible;
        _metersRow.Visibility = _tilesRow.Visibility = _statusChip.Visibility = perf;
        _title.Text = net ? "Network" : "Performance";
        _listHost.MaxHeight = net ? NetListMax : ListMax; // (shortened again to fit the screen if it must)
        PaintTabs();
        _scroll.ScrollToTop();
        _storageScroll.ScrollToTop();
        _netScroll.ScrollToTop();
        if (t == Tab.Network && IsLoaded) { _net.UpdateSpeed(); RefreshNetwork(); }
        Render();
    }

    void PaintTabs()
    {
        foreach (var (tab, (box, label)) in _tabs)
        {
            box.Background = tab == _tab ? BtnHover : Brushes.Transparent;
            // a nearly full drive shows on the Storage tab even while another tab is open
            label.Foreground = tab == _tab ? Text : tab == Tab.Storage && _storage.NearlyFull ? Bad : Dim;
        }
    }

    static Border Button(string text, Action click, bool small = false, Brush? bg = null)
    {
        var b = new Border
        {
            Background = bg ?? BtnBg, CornerRadius = new CornerRadius(7), Cursor = Cursors.Hand,
            Padding = small ? new Thickness(9, 4, 9, 4) : new Thickness(11, 5, 11, 5),
            Child = new TextBlock { Text = text, FontSize = small ? 11 : 11.5, FontWeight = FontWeights.SemiBold, Foreground = Text },
        };
        var normal = b.Background;
        b.MouseEnter += (_, _) => b.Background = b.Tag as Brush ?? BtnHover;
        b.MouseLeave += (_, _) => b.Background = normal;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    // ───────────────────────────── live data ─────────────────────────────

    async void Refresh()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var snap = await Task.Run(_sampler.Sample);
            if (!IsLoaded) return;
            _snap = snap;
            Push(_cpuHist, snap.Cpu);
            Push(_memHist, snap.MemPct);
            UpdateHeader(snap);
            if (_drivesTick-- <= 0) RefreshDrives();
            if (_tab == Tab.Network)
            {
                _net.UpdateSpeed();
                if (_netTick-- <= 0) RefreshNetwork(); // connection, ping and devices every ~4.5 s
            }
            Render();
            // a little pulse on the "live" dot with each reading
            _live.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(900)));
        }
        catch (Exception ex) { App.Log("perf: " + ex.Message); }
        finally { _busy = false; }
    }

    static void Push(Queue<double> q, double v)
    {
        q.Enqueue(v);
        while (q.Count > History) q.Dequeue();
    }

    void UpdateHeader(PerfSampler.Snapshot s)
    {
        double cpu = _cpuHist.Skip(Math.Max(0, _cpuHist.Count - 4)).Average();
        var (label, brush) = cpu >= 90 || s.MemPct >= 90 ? ("Under heavy load", Bad)
            : cpu >= 70 || s.MemPct >= 80 ? ("Working hard", Warn) : ("Running smoothly", Good);
        _status.Text = label;
        _status.Foreground = brush;
        _statusDot.Fill = brush;
        _statusChip.Background = Tint(brush, 0x22);

        var top = s.Apps.Where(a => !a.Self).OrderByDescending(a => a.CpuAvg).FirstOrDefault();
        _cpu.Set(s.Cpu, $"{Environment.ProcessorCount} threads",
            top is { CpuAvg: >= 1 } ? $"Busiest: {top.Name} · {top.CpuAvg:0}%" : "Nothing is busy right now", _cpuHist);
        _mem.Set(s.MemPct, $"{s.MemTotalGb:0.#} GB",
            $"{s.MemUsedGb:0.0} GB used · {Math.Max(0, s.MemTotalGb - s.MemUsedGb):0.0} GB free", _memHist);
        _openTile.Set(s.Apps.Count(a => a.HasWindow));
        _bgTile.Set(s.Apps.Count(a => !a.HasWindow && !a.Self));
        _procTile.Set(s.Processes);
        if (Environment.TickCount64 > _messageUntil) _message.Visibility = Visibility.Collapsed;
    }

    /// <summary>Drive sizes, on a background thread (a sleeping hard drive can take a moment to answer), every ~15 s.</summary>
    async void RefreshDrives()
    {
        if (_drivesBusy) return;
        _drivesBusy = true;
        _drivesTick = 10;
        try
        {
            var drives = await Task.Run(StorageCard.Read);
            if (!IsLoaded) return;
            _storage.Set(drives);
            PaintTabs();
            if (_tab == Tab.Storage) Render();
        }
        catch (Exception ex) { App.Log("perf drives: " + ex.Message); }
        finally { _drivesBusy = false; }
    }

    // ───────────────────────────── smart suggestions ─────────────────────────────

    /// <summary>
    /// What's worth closing right now, best first. Looks at what's actually slowing the PC (CPU or memory, whichever
    /// is under pressure counts double), and only suggests apps you can safely close: never Windows, never NovaBar,
    /// never the app you're using, and only once an app has been seen for a few seconds (no flicker).
    /// </summary>
    List<Suggestion> Suggest(PerfSampler.Snapshot s)
    {
        var list = new List<Suggestion>();
        double total = Math.Max(1, s.MemTotal);
        const double MB = 1024 * 1024;
        double bgMem = Math.Max(300 * MB, total * 0.03), openMem = Math.Max(1024 * MB, total * 0.10);
        double cpuNow = _cpuHist.Count > 0 ? _cpuHist.Skip(Math.Max(0, _cpuHist.Count - 4)).Average() : s.Cpu;
        double cpuWeight = cpuNow >= 70 ? 2 : 1, memWeight = s.MemPct >= 80 ? 2 : 1;
        foreach (var a in s.Apps)
        {
            if (a.System || a.Self || a.Foreground || _ignored.Contains(a.Key) || PerfSampler.Age(a) < 5) continue;
            string mem = Size(a.Mem), cpu = $"{a.CpuAvg:0}% CPU";
            string? reason = null;
            bool end = false;
            if (!a.HasWindow)
            {
                end = true;
                if (Syncers.Contains(a.Exe) && (a.CpuAvg >= 8 || a.Mem >= bgMem))
                    reason = $"Syncing your files in the background ({(a.CpuAvg >= 1 ? cpu + ", " : "")}{mem}). Ending it pauses syncing until you open it again or restart.";
                else if (Launchers.Contains(a.Exe) && a.Mem >= 80 * MB)
                    reason = $"A game launcher idling in the background, using {mem}{(a.CpuAvg >= 2 ? " and " + cpu : "")}. It starts again with your game.";
                else if (a.CpuAvg >= 8)
                    reason = $"Running in the background with no window, using {cpu} and {mem}.";
                else if (a.Mem >= bgMem)
                    reason = $"Running in the background with no window, holding {mem} of memory.";
            }
            else if (a.Mem >= openMem || a.CpuAvg >= 25)
            {
                reason = Browsers.Contains(a.Exe) && a.Count >= 8
                    ? $"{a.Count} processes (tabs and extensions) using {mem}{(a.CpuAvg >= 5 ? " and " + cpu : "")}. Close it, or the tabs you don't need."
                    : $"Open but not the app you're using, and using {(a.CpuAvg >= 25 ? cpu + " and " : "")}{mem}. Close it if you're done with it.";
            }
            if (reason == null) continue;
            list.Add(new Suggestion
            {
                App = a, Reason = reason, End = end,
                Benefit = a.CpuAvg * cpuWeight + 100.0 * a.Mem / total * memWeight,
            });
        }
        return list.OrderByDescending(x => x.Benefit).Take(12).ToList();
    }

    // ───────────────────────────── the list ─────────────────────────────

    void Render()
    {
        if (_snap is not { } s) return;
        var suggestions = Suggest(s);
        var background = s.Apps.Where(a => !a.HasWindow && !a.Self).ToList();
        _tabs[Tab.Suggestions].label.Text = suggestions.Count > 0 ? $"Suggestions ({suggestions.Count})" : "Suggestions";
        _tabs[Tab.Heaviest].label.Text = "Heaviest";
        _tabs[Tab.Background].label.Text = $"Background ({background.Count})";
        _tabs[Tab.Storage].label.Text = _storage.NearlyFull ? $"Storage ({_storage.FullestPct:0%} full)" : "Storage";
        _tabs[Tab.Network].label.Text = "Network";
        bool storage = _tab == Tab.Storage, network = _tab == Tab.Network;
        _scroll.Visibility = storage || network ? Visibility.Collapsed : Visibility.Visible;
        _storageScroll.Visibility = storage ? Visibility.Visible : Visibility.Collapsed;
        _netScroll.Visibility = network ? Visibility.Visible : Visibility.Collapsed;

        var items = new List<(PerfSampler.App app, Suggestion? sug)>();
        switch (_tab)
        {
            case Tab.Suggestions:
                items.AddRange(suggestions.Select(x => (x.App, (Suggestion?)x)));
                _suggested = suggestions;
                double freeMem = suggestions.Sum(x => (double)x.App.Mem), freeCpu = suggestions.Sum(x => x.App.CpuAvg);
                SetSummary(suggestions.Count == 0
                    ? ("Nothing needs closing right now. Your PC has room to spare.", Good)
                    : ($"Closing {(suggestions.Count == 1 ? "this app" : $"these {suggestions.Count} apps")} would free about {Size((long)freeMem)} of memory" +
                       (freeCpu >= 1 ? $" and {freeCpu:0}% of the CPU." : "."), s.MemPct >= 80 || freeCpu >= 20 ? Warn : Good));
                _empty.Text = "No suggestions: nothing in the background is slowing your PC down.";
                break;
            case Tab.Heaviest:
                items.AddRange(s.Apps.Append(s.Windows).OrderByDescending(a => a.Impact).Take(30).Select(a => (a, (Suggestion?)null)));
                var worst = s.Apps.FirstOrDefault(a => !a.Self);
                SetSummary(worst == null ? ("", Good)
                    : ($"Ranked by how hard each app works your PC (CPU and memory). {Short(worst.Name)} is the heaviest right now.", Dim));
                _empty.Text = "Measuring…";
                break;
            case Tab.Background:
                items.AddRange(background.Select(a => (a, (Suggestion?)null)));
                SetSummary(($"Apps with no window open: tray apps, helpers and updaters. Together they use {Size(background.Sum(a => a.Mem))}" +
                    $"{(background.Sum(a => a.CpuAvg) >= 1 ? $" and {background.Sum(a => a.CpuAvg):0}% CPU" : "")}.", Dim));
                _empty.Text = "Nothing of yours is running in the background.";
                break;
            case Tab.Storage:
                SetSummary((_storage.Summary, Dim));
                break;
            case Tab.Network:
                SetSummary((_net.Summary, _net.Tone));
                break;
        }
        _empty.Visibility = items.Count == 0 && !storage && !network ? Visibility.Visible : Visibility.Collapsed;
        if (_tab != Tab.Suggestions) _suggested = new();
        _closeAll.Visibility = _suggested.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PaintCloseAll();

        // reuse the rows (keeps hover and "confirm" state), only re-ordering when the order changed
        double maxImpact = Math.Max(1, s.Apps.Append(s.Windows).Max(a => a.Impact));
        var wanted = new List<Row>(items.Count);
        foreach (var (app, sug) in items)
        {
            string key = (sug != null ? "s:" : "a:") + app.Key;
            if (!_rows.TryGetValue(key, out var row)) _rows[key] = row = new Row(this, key);
            row.Update(app, sug, app.Impact / maxImpact);
            wanted.Add(row);
        }
        bool same = wanted.Count == _list.Children.Count && wanted.Select((r, i) => _list.Children[i] == r.Root).All(x => x);
        if (!same)
        {
            _list.Children.Clear();
            foreach (var r in wanted) _list.Children.Add(r.Root);
        }
        foreach (var k in _rows.Keys.Where(k => !wanted.Any(r => r.Key == k)).ToList()) _rows.Remove(k);
    }

    void SetSummary((string text, Brush tone) s)
    {
        _summary.Visibility = s.text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _summaryText.Text = s.text;
        _summary.Background = Tint(s.tone, 0x18);
        _summaryText.Foreground = s.tone == Dim ? Dim : Text;
    }

    void ShowMessage(string text)
    {
        _message.Text = text;
        _message.Visibility = Visibility.Visible;
        _messageUntil = Environment.TickCount64 + 8000;
    }

    BitmapSource? IconFor(PerfSampler.App a)
    {
        if (a.Path.Length == 0) return null;
        if (!_icons.TryGetValue(a.Path, out var icon)) _icons[a.Path] = icon = ShellIcons.Get(a.Path, 32);
        return icon;
    }

    bool CloseAllConfirming => Environment.TickCount64 < _closeAllConfirmUntil;

    void PaintCloseAll()
    {
        bool confirm = CloseAllConfirming;
        int n = _suggested.Count;
        _closeAllText.Text = confirm ? $"Click again to close {(n == 1 ? "it" : $"all {n}")}" : n == 1 ? "Close it" : $"Close all {n}";
        _closeAll.Background = confirm ? Danger : _closeAll.IsMouseOver ? BtnHover : BtnBg;
    }

    /// <summary>
    /// Closes every suggested app: apps with windows are asked to close (they can still save your work), apps with
    /// no window are ended. The first click arms it for 4 seconds; the second does it.
    /// </summary>
    void CloseAllClicked()
    {
        if (_suggested.Count == 0) return;
        if (!CloseAllConfirming)
        {
            _closeAllConfirmUntil = Environment.TickCount64 + 4000;
            PaintCloseAll();
            return;
        }
        _closeAllConfirmUntil = 0;
        int asked = 0, ended = 0, refused = 0;
        long freed = 0;
        foreach (var sug in _suggested.ToList())
        {
            var a = sug.App;
            if (a.System || a.Self) continue; // (never suggested; belt and braces)
            if (sug.End)
            {
                int r = PerfSampler.End(a);
                refused += r;
                if (r < a.Count) { ended++; freed += a.Mem; }
            }
            else { PerfSampler.Close(a); asked++; freed += a.Mem; }
            _closing[a.Key] = Environment.TickCount64;
        }
        var parts = new List<string>();
        if (ended > 0) parts.Add($"ended {ended} background app{(ended == 1 ? "" : "s")}");
        if (asked > 0) parts.Add($"asked {asked} app{(asked == 1 ? "" : "s")} to close (they may ask you to save first)");
        string msg = parts.Count > 0 ? char.ToUpper(parts[0][0]) + string.Join(" and ", parts)[1..] + $", freeing about {Size(freed)}." : "";
        if (refused > 0) msg += $" Windows wouldn't let NovaBar end {refused} process{(refused == 1 ? "" : "es")}; they may need administrator rights.";
        if (msg.Length > 0) ShowMessage(msg);
        Refresh();
    }

    void DoClose(PerfSampler.App a)
    {
        PerfSampler.Close(a);
        _closing[a.Key] = Environment.TickCount64;
        ShowMessage($"Asked {a.Name} to close. If it has unsaved work it may ask you first.");
        Render();
    }

    void DoEnd(PerfSampler.App a)
    {
        int refused = PerfSampler.End(a);
        if (refused > 0) ShowMessage($"Windows wouldn't let NovaBar end {refused} of {a.Name}'s processes. They may need administrator rights; try Task Manager.");
        else ShowMessage($"Ended {a.Name}.");
        _closing[a.Key] = Environment.TickCount64;
        Refresh();
    }

    // ───────────────────────────── one row ─────────────────────────────

    sealed class Row
    {
        readonly PerfWindow _w;
        public readonly string Key;
        public readonly Border Root = new() { CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 7, 8, 7), Background = Brushes.Transparent };
        readonly Image _icon = new() { Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
        readonly Border _iconFallback = new()
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(7), Background = BtnBg, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0),
            Child = new TextBlock { Text = "\uE770", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13, Foreground = Dim,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        readonly TextBlock _name = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock _sub = new() { FontSize = 11, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
        readonly TextBlock _reason = new() { FontSize = 11.5, Foreground = Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0), Opacity = 0.85 };
        readonly Border _bar = new() { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Track, Margin = new Thickness(0, 5, 0, 0) };
        readonly Border _barFill = new() { Height = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBlock _cpu = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Right };
        readonly TextBlock _mem = new() { FontSize = 11, Foreground = Dim, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 1, 0, 0) };
        readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        readonly Border _hoverAction;
        readonly TextBlock _hoverText = new() { FontSize = 11, FontWeight = FontWeights.SemiBold };
        PerfSampler.App _app = null!;
        Suggestion? _sug;
        bool _confirm;
        long _confirmUntil;
        double _impact;

        public Row(PerfWindow w, string key)
        {
            _w = w;
            Key = key;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            var iconHost = new Grid();
            iconHost.Children.Add(_iconFallback);
            iconHost.Children.Add(_icon);
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
            g.Children.Add(iconHost);
            var mid = new StackPanel();
            mid.Children.Add(_name);
            mid.Children.Add(_sub);
            _bar.Child = _barFill;
            mid.Children.Add(_bar);
            mid.Children.Add(_reason);
            mid.Children.Add(_actions);
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var right = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
            right.Children.Add(_cpu);
            right.Children.Add(_mem);
            _hoverAction = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right, Cursor = Cursors.Hand, Background = BtnBg, Child = _hoverText, Visibility = Visibility.Hidden,
            };
            _hoverAction.MouseEnter += (_, _) => _hoverAction.Background = _confirm ? Danger : BtnHover;
            _hoverAction.MouseLeave += (_, _) => _hoverAction.Background = _confirm ? Danger : BtnBg;
            _hoverAction.MouseLeftButtonUp += (_, e) => { e.Handled = true; Act(); };
            right.Children.Add(_hoverAction);
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            Root.Child = g;
            Root.MouseEnter += (_, _) => { Root.Background = RowHover; ShowHoverAction(); };
            Root.MouseLeave += (_, _) => { Root.Background = Brushes.Transparent; ShowHoverAction(); };
        }

        bool CanAct => !_app.System && !_app.Self;
        bool Closing => _w._closing.TryGetValue(_app.Key, out long at) && Environment.TickCount64 - at < 5000;
        bool EndIt => _sug?.End ?? !_app.HasWindow || (_w._closing.TryGetValue(_app.Key, out long at) && Environment.TickCount64 - at >= 5000);

        public void Update(PerfSampler.App app, Suggestion? sug, double impact)
        {
            _app = app;
            _sug = sug;
            _impact = impact;
            if (_confirm && Environment.TickCount64 > _confirmUntil) _confirm = false;
            var icon = app.System ? null : _w.IconFor(app);
            _icon.Source = icon;
            _iconFallback.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
            _name.Text = app.Self ? "NovaBar (this dock)" : app.Name;
            string kind = app.System ? "Can't be closed · part of Windows" : app.Self ? "This dock" : app.Foreground ? "In use now"
                : app.HasWindow ? (app.Windows.Count > 1 ? $"Open · {app.Windows.Count} windows" : "Open") : "Background";
            _sub.Text = Closing ? "Closing…" : app.Count > 1 ? $"{kind} · {app.Count} processes" : kind;
            _cpu.Text = $"{app.CpuAvg:0.#}%";
            _cpu.Foreground = app.CpuAvg >= 25 ? Bad : app.CpuAvg >= 8 ? Warn : Text;
            _mem.Text = Size(app.Mem);
            _barFill.Width = Math.Max(2, 250 * impact);
            _barFill.Background = impact >= 0.66 ? Bad : impact >= 0.33 ? Warn : Good;
            _reason.Visibility = sug != null ? Visibility.Visible : Visibility.Collapsed;
            _reason.Text = sug?.Reason ?? "";
            BuildActions();
            ShowHoverAction();
        }

        void BuildActions()
        {
            _actions.Children.Clear();
            _actions.Visibility = _sug != null ? Visibility.Visible : Visibility.Collapsed;
            if (_sug == null) return;
            var main = Button(ActionText(), Act, bg: _confirm ? Danger : null);
            main.Tag = _confirm ? Danger : null;
            _actions.Children.Add(main);
            var ignore = Button("Keep it", () => { _w._ignored.Add(_app.Key); _w.Render(); });
            ignore.Margin = new Thickness(6, 0, 0, 0);
            _actions.Children.Add(ignore);
        }

        string ActionText() => _confirm ? "Click again to end it" : Closing ? "Closing…" : EndIt ? "End task" : "Close app";

        void ShowHoverAction()
        {
            bool show = _sug == null && CanAct && (Root.IsMouseOver || _confirm);
            _hoverAction.Visibility = show ? Visibility.Visible : Visibility.Hidden;
            _hoverText.Text = _confirm ? "Confirm" : Closing ? "Closing…" : EndIt ? "End task" : "Close";
            _hoverAction.Background = _confirm ? Danger : _hoverAction.IsMouseOver ? BtnHover : BtnBg;
        }

        void Act()
        {
            if (!CanAct || (Closing && !EndIt)) return;
            if (!EndIt) { _w.DoClose(_app); return; }
            // ending loses unsaved work: a second click confirms
            if (!_confirm)
            {
                _confirm = true;
                _confirmUntil = Environment.TickCount64 + 4000;
                BuildActions();
                ShowHoverAction();
                return;
            }
            _confirm = false;
            _w.DoEnd(_app);
        }
    }

    // ───────────────────────────── a gauge card ─────────────────────────────

    sealed class Meter
    {
        public readonly Border Root = new() { Background = Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), BorderBrush = CardLine, BorderThickness = new Thickness(1) };
        readonly TextBlock _value = new() { FontSize = 24, FontWeight = FontWeights.SemiBold };
        readonly TextBlock _hint = new() { FontSize = 10.5, Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _caption = new() { FontSize = 10.5, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 7, 0, 0) };
        readonly Polyline _line = new() { StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
        readonly Polygon _area = new();
        readonly Canvas _chart = new() { Height = 38, ClipToBounds = true };

        public Meter(string title)
        {
            var p = new StackPanel();
            var head = new Grid();
            head.Children.Add(new TextBlock { Text = title, FontSize = 11.5, Foreground = Dim, FontWeight = FontWeights.SemiBold });
            head.Children.Add(_hint);
            p.Children.Add(head);
            p.Children.Add(_value);
            // a faint midline so the graph reads as 0–100%
            _chart.Children.Add(new Line { X1 = 0, X2 = 2000, Y1 = 19, Y2 = 19, Stroke = Track, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 3 } });
            _chart.Children.Add(_area);
            _chart.Children.Add(_line);
            p.Children.Add(new Border { Background = Fz(0x0C, 0xFF, 0xFF, 0xFF), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 4, 0, 0), Child = _chart, ClipToBounds = true });
            p.Children.Add(_caption);
            Root.Child = p;
            _chart.SizeChanged += (_, _) => { if (_last != null) Draw(_last); };
        }

        List<double>? _last;
        Brush _tone = Good;

        public void Set(double pct, string hint, string caption, IEnumerable<double> history)
        {
            _value.Text = $"{pct:0}%";
            _tone = pct >= 90 ? Bad : pct >= 70 ? Warn : Good;
            _value.Foreground = _tone;
            if (hint.Length > 0) _hint.Text = hint;
            _caption.Text = caption;
            _caption.ToolTip = caption;
            Draw(_last = history.ToList());
        }

        void Draw(List<double> data)
        {
            var tone = _tone;
            double w = Math.Max(1, _chart.ActualWidth), h = _chart.Height;
            var pts = new PointCollection();
            for (int i = 0; i < data.Count; i++)
                pts.Add(new Point(w - (data.Count - 1 - i) * (w / (History - 1)), h - 1 - Math.Clamp(data[i], 0, 100) / 100 * (h - 2)));
            _line.Points = pts;
            _line.Stroke = tone;
            var area = new PointCollection(pts);
            if (pts.Count > 0) { area.Add(new Point(pts[^1].X, h)); area.Add(new Point(pts[0].X, h)); }
            _area.Points = area;
            _area.Fill = Tint(tone, 0x26);
        }
    }

    // ───────────────────────────── storage ─────────────────────────────

    internal sealed record DriveData(string Root, string Label, long Total, long Free, bool Removable, bool System);

    /// <summary>How full each drive is: one row per drive (click to open it), and a tip when one is nearly full.</summary>
    sealed class StorageCard
    {
        public readonly Border Root = new() { Background = Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), BorderBrush = CardLine, BorderThickness = new Thickness(1) };
        readonly StackPanel _rows = new() { Margin = new Thickness(-6, 0, -6, 0) };
        public string Summary { get; private set; } = "Reading your drives…";
        public bool NearlyFull { get; private set; }
        public double FullestPct { get; private set; }
        readonly Border _warn = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 7, 7), Margin = new Thickness(0, 6, 0, 2), Background = Tint(Bad, 0x1C), Visibility = Visibility.Collapsed };
        readonly TextBlock _warnText = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Text, VerticalAlignment = VerticalAlignment.Center };
        readonly Dictionary<string, DriveRow> _byRoot = new();

        public StorageCard()
        {
            var p = new StackPanel();
            p.Children.Add(_rows);
            var warnRow = new Grid();
            warnRow.ColumnDefinitions.Add(new ColumnDefinition());
            warnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            warnRow.Children.Add(_warnText);
            var fix = Button("Free up space", () => Open("ms-settings:storagesense"), small: true);
            fix.Margin = new Thickness(10, 0, 0, 0);
            fix.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(fix, 1);
            warnRow.Children.Add(fix);
            _warn.Child = warnRow;
            p.Children.Add(_warn);
            Root.Child = p;
        }

        /// <summary>The PC's own drives and plugged-in USB drives (not network or empty card-reader drives).</summary>
        public static List<DriveData> Read()
        {
            string sys = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var list = new List<DriveData>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady || d.TotalSize <= 0) continue;
                    list.Add(new DriveData(d.Name, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace, d.DriveType == DriveType.Removable,
                        string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase)));
                }
                catch { } // a drive that went away mid-read
            }
            return list;
        }

        public void Set(List<DriveData> drives)
        {
            long free = drives.Sum(d => d.Free);
            Summary = drives.Count == 0 ? "No drives found."
                : $"{drives.Count} drive{(drives.Count == 1 ? "" : "s")}, {DiskSize(free)} free in total. Click a drive to open it.";
            if (drives.Count != _byRoot.Count || drives.Any(d => !_byRoot.ContainsKey(d.Root)))
            {
                _rows.Children.Clear();
                _byRoot.Clear();
                foreach (var d in drives) { var r = new DriveRow(); _byRoot[d.Root] = r; _rows.Children.Add(r.Root); }
            }
            foreach (var d in drives) _byRoot[d.Root].Update(d);

            // the fullest drive that's nearly full (the Windows drive first: a full one slows the whole PC)
            var full = drives.Where(d => Used(d) >= 0.9).OrderByDescending(d => d.System).ThenByDescending(Used).FirstOrDefault();
            NearlyFull = full != null;
            FullestPct = full != null ? Used(full) : 0;
            _warn.Visibility = full == null ? Visibility.Collapsed : Visibility.Visible;
            if (full != null)
                _warnText.Text = full.System
                    ? $"{Letter(full)} is {Used(full):0%} full. Windows slows down when its drive runs out of room."
                    : $"{Letter(full)} is {Used(full):0%} full, with {DiskSize(full.Free)} left.";
        }

        static double Used(DriveData d) => d.Total <= 0 ? 0 : 1 - (double)d.Free / d.Total;
        static string Letter(DriveData d) => d.Root.TrimEnd('\\');

        sealed class DriveRow
        {
            public readonly Border Root = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 5, 6, 6), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            readonly TextBlock _glyph = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            readonly TextBlock _name = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            readonly TextBlock _tag = new() { FontSize = 10.5, Foreground = Faint, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            readonly TextBlock _free = new() { FontSize = 11, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            readonly ColumnDefinition _usedCol = new(), _freeCol = new();
            readonly Border _fill = new() { CornerRadius = new CornerRadius(2.5) };
            string _root = "";

            public DriveRow()
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(_glyph);
                var right = new StackPanel();
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition());
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = new StackPanel { Orientation = Orientation.Horizontal };
                name.Children.Add(_name);
                name.Children.Add(_tag);
                line.Children.Add(name);
                Grid.SetColumn(_free, 1);
                line.Children.Add(_free);
                right.Children.Add(line);
                // the bar: used and free as two proportional columns, so it needs no measuring
                var bar = new Grid { Height = 5, Margin = new Thickness(0, 5, 0, 0) };
                bar.ColumnDefinitions.Add(_usedCol);
                bar.ColumnDefinitions.Add(_freeCol);
                var track = new Border { CornerRadius = new CornerRadius(2.5), Background = Track };
                Grid.SetColumnSpan(track, 2);
                bar.Children.Add(track);
                bar.Children.Add(_fill);
                right.Children.Add(bar);
                Grid.SetColumn(right, 1);
                g.Children.Add(right);
                Root.Child = g;
                Root.MouseEnter += (_, _) => Root.Background = RowHover;
                Root.MouseLeave += (_, _) => Root.Background = Brushes.Transparent;
                Root.MouseLeftButtonUp += (_, e) => { e.Handled = true; Open(_root); };
            }

            public void Update(DriveData d)
            {
                _root = d.Root;
                double used = Used(d);
                string label = d.Label.Length > 0 ? d.Label : d.Removable ? "USB drive" : "Local Disk";
                _glyph.Text = d.Removable ? "\uE88E" : "\uEDA2";
                _name.Text = $"{label} ({Letter(d)})";
                _tag.Text = d.System ? "Windows" : d.Removable ? "Removable" : "";
                _free.Text = $"{DiskSize(d.Free)} free of {DiskSize(d.Total)}";
                var tone = used >= 0.9 ? Bad : used >= 0.75 ? Warn : Accent;
                _fill.Background = tone;
                _free.Foreground = used >= 0.9 ? Bad : Dim;
                _usedCol.Width = new GridLength(Math.Max(0.005, used), GridUnitType.Star);
                _freeCol.Width = new GridLength(Math.Max(0.005, 1 - used), GridUnitType.Star);
                Root.ToolTip = $"{DiskSize(d.Total - d.Free)} used ({used:0%}). Click to open {Letter(d)}";
            }
        }

        static void Open(string target)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { App.Log("perf open: " + ex.Message); }
        }
    }

    /// <summary>A number with a label under it: open apps, background apps, processes.</summary>
    sealed class StatTile
    {
        public readonly Border Root = new() { Background = Card, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 7, 12, 8), Margin = new Thickness(4, 0, 4, 0), BorderBrush = CardLine, BorderThickness = new Thickness(1) };
        readonly TextBlock _value = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, Text = "–" };

        public StatTile(string label)
        {
            var p = new StackPanel();
            p.Children.Add(_value);
            p.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = Dim });
            Root.Child = p;
        }

        public void Set(int n) => _value.Text = n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Equal-width columns (three tabs).</summary>
    sealed class UniformGridLite : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? 0 : available.Width / Math.Max(1, Children.Count), h = 0;
            foreach (UIElement c in Children) { c.Measure(new Size(w > 0 ? w : double.PositiveInfinity, available.Height)); h = Math.Max(h, c.DesiredSize.Height); }
            return new Size(double.IsInfinity(available.Width) ? Children.Count * 100 : available.Width, h);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double w = final.Width / Math.Max(1, Children.Count);
            for (int i = 0; i < Children.Count; i++) Children[i].Arrange(new Rect(i * w, 0, w, final.Height));
            return final;
        }
    }

    // ───────────────────────────── helpers ─────────────────────────────

    /// <summary>A slim, dark, rounded scrollbar that fits the window (the default one is light grey).</summary>
    static Style SlimScrollBar() => (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style TargetType="ScrollBar" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Setter Property="Width" Value="6"/>
          <Setter Property="MinWidth" Value="6"/>
          <Setter Property="Margin" Value="4,2,0,2"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ScrollBar">
                <Track x:Name="PART_Track" IsDirectionReversed="True">
                  <Track.Thumb>
                    <Thumb>
                      <Thumb.Template>
                        <ControlTemplate TargetType="Thumb">
                          <Border x:Name="b" CornerRadius="3" Background="#38FFFFFF"/>
                          <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="#60FFFFFF"/></Trigger>
                          </ControlTemplate.Triggers>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                </Track>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    static string Size(long bytes)
    {
        double mb = bytes / (1024.0 * 1024);
        return mb >= 1000 ? $"{mb / 1024:0.0} GB" : $"{mb:0} MB";
    }

    /// <summary>Drive sizes the way File Explorer shows them: "182 GB", "1.8 TB".</summary>
    static string DiskSize(long bytes)
    {
        double gb = bytes / (1024.0 * 1024 * 1024);
        return gb >= 1000 ? $"{gb / 1024:0.0} TB" : gb >= 100 ? $"{gb:0} GB" : $"{gb:0.#} GB";
    }

    static string Short(string name) => name.Length > 22 ? name[..21] + "…" : name;

    static Brush Tint(Brush b, byte alpha)
    {
        var c = ((SolidColorBrush)b).Color;
        return Fz(alpha, c.R, c.G, c.B);
    }

    static SolidColorBrush Fz(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
