using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// The desktop drawer: a frosted-glass tray on the left or right edge of the screen holding your desktop icons,
/// grouped (Games, Creative, Office…). Closed, only a slim arrow tab shows at the screen edge; click it and the
/// drawer slides out, click it again (or anywhere else) and it slides back in. Drag the tab up/down to move it,
/// or across the screen to switch sides. Its contents are only built while it's open, so a closed drawer is
/// just the tab: almost no memory.
/// </summary>
internal sealed partial class DrawerWindow : Window
{
    /// <summary>The panel, and the arrow tab sticking out of its outer edge (one shape: see UpdateShape).</summary>
    const double PanelW = 320, TabW = 26, TabH = 104, Edge = 10, VMargin = 14, TileW = 72, Radius = 8, TabRadius = 8;
    const string ArrowLeft = "", ArrowRight = ""; // the heavier (Med) chevrons
    static readonly Brush TabHoverBrush = Frozen(0x18, 0xFF, 0xFF, 0xFF);
    static readonly Brush TextBrush = Frozen(0xFF, 0xEC, 0xED, 0xEF), DimBrush = Frozen(0xFF, 0x8D, 0x91, 0x98),
        HoverBrush = Frozen(0x1E, 0xFF, 0xFF, 0xFF), FieldBrush = Frozen(0x16, 0xFF, 0xFF, 0xFF), LineBrush = Frozen(0x26, 0xFF, 0xFF, 0xFF);
    static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly MainWindow _main;
    Config Cfg => _main.Cfg;

    readonly Border _panel, _tab;
    /// <summary>The arrow tab lives in its own little window, so each window is exactly the shape you see (see Shape()).</summary>
    readonly Window _tabWin;
    IntPtr _tabHwnd;
    /// <summary>How far the panel is from its open position (0 = open, ClosedOffset = tucked away).</summary>
    double _slideX;
    readonly TextBlock _tabGlyph, _countText, _pinGlyph;
    readonly Border _tabHover, _tabFlash;
    readonly ScaleTransform _tabGlyphScale = new();
    readonly Grid _shell = new();
    /// <summary>The panel's outline, drawn by hand so it can open up where the tab joins (no seam between them).</summary>
    readonly System.Windows.Shapes.Path _outline = new() { Stroke = LineBrush, StrokeThickness = 1, IsHitTestVisible = false };
    Color _bgTop, _bgBottom;
    readonly StackPanel _groups = new();
    readonly TextBox _search;
    readonly TextBlock _searchHint;
    readonly Button _iconsToggle;

    IntPtr _hwnd;
    double _dpi = 1;
    bool _open, _pinned, _fsHidden;
    Rect _work;

    public DrawerWindow(MainWindow main)
    {
        _main = main;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        UseLayoutRounding = true;
        Title = "NovaBar drawer";
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Content = null; // set to the panel below

        // ── the arrow tab ──
        _tabGlyph = new TextBlock { FontFamily = Icons, FontSize = 16, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _tabHover = new Border { Background = TabHoverBrush, Visibility = Visibility.Hidden };
        _tabFlash = new Border { Opacity = 0, IsHitTestVisible = false };
        _tabGlyph.RenderTransformOrigin = new Point(0.5, 0.5);
        _tabGlyph.RenderTransform = _tabGlyphScale;
        var tabContent = new Grid();
        tabContent.Children.Add(_tabHover);
        tabContent.Children.Add(_tabFlash);
        tabContent.Children.Add(_tabGlyph);
        _tab = new Border
        {
            Width = TabW, Height = TabH, Child = tabContent, Cursor = Cursors.Hand, BorderBrush = LineBrush,
            ToolTip = "Desktop drawer  ·  drag to move",
        };
        _tab.MouseEnter += (_, _) => _tabHover.Visibility = Visibility.Visible;
        _tab.MouseLeave += (_, _) => _tabHover.Visibility = Visibility.Hidden;
        _tab.MouseLeftButtonDown += Tab_Down;
        _tab.MouseMove += Tab_Move;
        _tab.MouseLeftButtonUp += Tab_Up;
        _tab.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowTabMenu(_tab); };

        // ── the drawer panel ──
        var title = new TextBlock { Text = "Desktop", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = TextBrush };
        _countText = new TextBlock { Foreground = DimBrush, FontSize = 12, Margin = new Thickness(0, 1, 0, 0) };
        var titles = new StackPanel();
        titles.Children.Add(title);
        titles.Children.Add(_countText);

        _pinGlyph = new TextBlock { Text = "", FontFamily = Icons, FontSize = 13 };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        tools.Children.Add(ToolButton(_pinGlyph, "Keep the drawer open", TogglePin));
        tools.Children.Add(ToolButton(Glyph(""), "Move to the other side", SwitchSide));
        tools.Children.Add(ToolButton(Glyph(""), "Open the Desktop folder", () => { Run("explorer.exe", Q(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory))); Close(animate: true); }));
        tools.Children.Add(ToolButton(Glyph(""), "Drawer settings", () => { Close(animate: true); _main.OpenSettings(); }));
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(tools, Dock.Right);
        header.Children.Add(tools);
        header.Children.Add(titles);

        _search = new TextBox
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = TextBrush, CaretBrush = TextBrush,
            FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0),
        };
        _searchHint = new TextBlock { Text = "Search desktop", Foreground = DimBrush, FontSize = 13, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        _search.TextChanged += (_, _) => Filter();
        _search.PreviewKeyDown += Search_Key;
        var searchGrid = new Grid();
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var lens = Glyph("");
        lens.Foreground = DimBrush;
        lens.Margin = new Thickness(0, 0, 9, 0);
        lens.VerticalAlignment = VerticalAlignment.Center;
        searchGrid.Children.Add(lens);
        Grid.SetColumn(_searchHint, 1);
        Grid.SetColumn(_search, 1);
        searchGrid.Children.Add(_searchHint);
        searchGrid.Children.Add(_search);
        var searchBox = new Border { Background = FieldBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(11, 7, 11, 7), Child = searchGrid, Margin = new Thickness(0, 0, 0, 10) };

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = _groups, Margin = new Thickness(-4, 0, -4, 0) };

        _iconsToggle = new Button { Padding = new Thickness(10, 5, 10, 5), Background = FieldBrush, Foreground = TextBrush, BorderThickness = new Thickness(0), FontSize = 12, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left };
        _iconsToggle.Template = PillTemplate();
        _iconsToggle.Click += (_, _) =>
        {
            Cfg.DrawerHideDesktopIcons = !Cfg.DrawerHideDesktopIcons;
            _main.SaveConfig();
            _main.ApplyDrawer();
            UpdateIconsToggle();
        };
        var footerStack = new StackPanel();
        footerStack.Children.Add(BuildNotes());
        footerStack.Children.Add(_iconsToggle);
        var footer = new Border { BorderBrush = LineBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0), Margin = new Thickness(0, 8, 0, 0), Child = footerStack };

        var layout = new DockPanel { Margin = new Thickness(16, 16, 16, 14) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(searchBox, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(header);
        layout.Children.Add(searchBox);
        layout.Children.Add(footer);
        layout.Children.Add(scroll);

        _panel = new Border
        {
            CornerRadius = new CornerRadius(Radius), Child = _shell, // Radius = Windows 11's own corner radius, which clips the frosted glass
        };
        _shell.Children.Add(layout);
        _shell.Children.Add(_outline);        // drop files from anywhere onto the drawer (or onto the closed tab, which opens it)
        _panel.AllowDrop = true;
        _panel.DragOver += Panel_DragOver;
        _panel.Drop += Panel_Drop;
        _panel.DragLeave += Panel_DragLeave;
        _panel.PreviewMouseDown += Panel_PreviewMouseDown;
        _panel.PreviewDragOver += Panel_PreviewDragOver;
        _panel.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.XButton1 && _peekPath != null) { e.Handled = true; PeekBack(); } }; // mouse back button
        _tab.AllowDrop = true;
        _tab.DragEnter += (_, _) => OpenForDrop();
        Content = _panel;
        Width = PanelW;

        _tabWin = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, UseLayoutRounding = true, Title = "NovaBar drawer tab",
            Width = TabW, Height = TabH, Content = _tab, FontFamily = FontFamily,
        };
        _tabWin.SourceInitialized += (_, _) =>
        {
            _tabHwnd = new WindowInteropHelper(_tabWin).Handle;
            long ex = Native.GetWindowLongPtr(_tabHwnd, Native.GWL_EXSTYLE).ToInt64();
            // never takes focus: clicking the tab mustn't count as "clicking away" from the open drawer
            Native.SetWindowLongPtr(_tabHwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | 0x08000000 /* WS_EX_NOACTIVATE */));
            Shape(_tabHwnd, round: false); // square inner side, so it meets the panel with no notch
            // and answer "no" when Windows asks whether a click should activate it (WPF would say yes)
            HwndSource.FromHwnd(_tabHwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg != 0x0021 /* WM_MOUSEACTIVATE */) return IntPtr.Zero;
                handled = true;
                return (IntPtr)3; // MA_NOACTIVATE
            });
        };
        Closed += (_, _) => { WatchNewItems(false); _card?.Close(); _tabWin.Close(); };

        Deactivated += (_, _) => { if (CloseOnDeactivate) Close(animate: true); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(animate: true); };
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));
            _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            Shape(_hwnd, round: true);
        };
        ApplyAppearance();
        Prewarm();
    }

    /// <summary>Shows the drawer (just the tab, until it's opened).</summary>
    public void Start()
    {
        new WindowInteropHelper(this).EnsureHandle(); // the panel window exists (for its blur) but stays hidden while closed
        Compact();
    }

    // ───────────────────────────── geometry ─────────────────────────────

    bool Right => Cfg.DrawerRightSide;
    double PanelH => Math.Max(200, _work.Height - 2 * VMargin);
    /// <summary>Kept clear of the panel's rounded corners.</summary>
    double TabTop => Math.Round(Radius + 4 + Math.Clamp(Cfg.DrawerTabY, 0, 1) * Math.Max(0, PanelH - TabH - 2 * (Radius + 4)));
    double ClosedOffset => Right ? Edge + PanelW + TabW + 2 : -(Edge + PanelW + TabW + 2);
    double OpenLeft => Right ? _work.Right - Edge - PanelW : _work.Left + Edge;

    /// <summary>
    /// Frosted glass that fits. Windows blurs the whole window rectangle (it ignores window regions on current
    /// builds), so each window is exactly its visible shape. The panel gets Windows 11's rounded corners (they clip
    /// the blur); the tab keeps square corners so its inner side meets the panel flush.
    /// </summary>
    void Shape(IntPtr hwnd, bool round)
    {
        int pref = round ? 2 /* DWMWCP_ROUND */ : 1 /* DWMWCP_DONOTROUND */;
        Native.DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref pref, sizeof(int));
        int none = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE: no Windows accent border, we draw our own
        Native.DwmSetWindowAttribute(hwnd, 34 /* DWMWA_BORDER_COLOR */, ref none, sizeof(int));
        Native.SetBlur(hwnd, Cfg.Blur);
    }

    /// <summary>Closed: only the tab shows, at the screen edge.</summary>
    void Compact()
    {
        _work = SystemParameters.WorkArea;
        StopSlide();
        _slideX = ClosedOffset;
        if (IsVisible) Hide();
        _tabGlyph.Text = Right ? ArrowLeft : ArrowRight; // the way it pulls out
        UpdateShape();
        PlaceTab();
        if (!_fsHidden && !_tabWin.IsVisible) _tabWin.Show();
    }

    /// <summary>Open (or sliding): the panel window at slideX from its open spot, the tab sticking out of its edge.</summary>
    void Full(double slideX)
    {
        _work = SystemParameters.WorkArea;
        Width = PanelW;
        Height = PanelH;
        Top = _work.Top + VMargin;
        UpdateShape();
        PlacePanel(slideX);
        if (!IsVisible) Show();
    }

    void PlacePanel(double slideX)
    {
        _slideX = slideX;
        Left = OpenLeft + slideX;
        PlaceTab();
    }

    /// <summary>The tab rides on the panel's outer edge, and stops at the screen edge when the panel is tucked away.</summary>
    void PlaceTab()
    {
        // line up on whole pixels so tab and panel touch exactly
        double px(double dip) => Math.Round(dip * _dpi) / _dpi;
        double panelLeft = px(OpenLeft + _slideX);
        _tabWin.Left = Right ? Math.Min(px(_work.Right - TabW), panelLeft - px(TabW)) : Math.Max(px(_work.Left), panelLeft + px(PanelW));
        _tabWin.Top = px(_work.Top + VMargin) + TabTop;
    }

    /// <summary>
    /// Makes panel + tab read as one piece: the panel's outline opens where the tab joins, the tab draws only its
    /// three outer sides with rounded outer corners, and its fill is the panel's gradient at exactly that height.
    /// </summary>
    void UpdateShape()
    {
        bool r = Right;
        double w = PanelW, h = PanelH, k = Radius, o = 0.5; // o: centre the 1px line on the pixel
        double g0 = TabTop + 1, g1 = TabTop + TabH - 1;  // the opening, meeting the tab's top and bottom lines
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var arc = new Size(k - o, k - o);
            if (!r) // tab on the right edge: start below the opening, go round, end above it
            {
                ctx.BeginFigure(new Point(w - o, g1), false, false);
                ctx.LineTo(new Point(w - o, h - k), true, false);
                ctx.ArcTo(new Point(w - k, h - o), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(k, h - o), true, false);
                ctx.ArcTo(new Point(o, h - k), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(o, k), true, false);
                ctx.ArcTo(new Point(k, o), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(w - k, o), true, false);
                ctx.ArcTo(new Point(w - o, k), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(w - o, g0), true, false);
            }
            else // tab on the left edge
            {
                ctx.BeginFigure(new Point(o, g0), false, false);
                ctx.LineTo(new Point(o, k), true, false);
                ctx.ArcTo(new Point(k, o), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(w - k, o), true, false);
                ctx.ArcTo(new Point(w - o, k), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(w - o, h - k), true, false);
                ctx.ArcTo(new Point(w - k, h - o), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(k, h - o), true, false);
                ctx.ArcTo(new Point(o, h - k), arc, 0, false, SweepDirection.Clockwise, true, false);
                ctx.LineTo(new Point(o, g1), true, false);
            }
        }
        geo.Freeze();
        _outline.Data = geo;

        var corners = r ? new CornerRadius(TabRadius, 0, 0, TabRadius) : new CornerRadius(0, TabRadius, TabRadius, 0);
        _tab.CornerRadius = corners;
        _tab.BorderThickness = r ? new Thickness(1, 1, 0, 1) : new Thickness(0, 1, 1, 1);
        _tabHover.CornerRadius = corners;

        // the panel's vertical gradient, cut to the tab's slice of it
        Color At(double y)
        {
            double t = Math.Clamp(y / Math.Max(1, h), 0, 1);
            byte L(byte a, byte b) => (byte)Math.Round(a + (b - a) * t);
            return Color.FromArgb(L(_bgTop.A, _bgBottom.A), L(_bgTop.R, _bgBottom.R), L(_bgTop.G, _bgBottom.G), L(_bgTop.B, _bgBottom.B));
        }
        var tabBg = new LinearGradientBrush(At(TabTop), At(TabTop + TabH), 90);
        tabBg.Freeze();
        _tab.Background = tabBg;
    }
    public void ApplyAppearance()
    {
        double a = Cfg.BackgroundOpacity;
        _bgTop = Color.FromArgb((byte)(a * 255), 0x1C, 0x1D, 0x21);
        _bgBottom = Color.FromArgb((byte)(Math.Min(1, a + 0.05) * 255), 0x0C, 0x0D, 0x10);
        var bg = new LinearGradientBrush(_bgTop, _bgBottom, 90);
        bg.Freeze();
        _panel.Background = bg;
        if (_work.Height > 0) UpdateShape();
        if (_hwnd != IntPtr.Zero) Native.SetBlur(_hwnd, Cfg.Blur);
        if (_tabHwnd != IntPtr.Zero) Native.SetBlur(_tabHwnd, Cfg.Blur);
    }

    /// <summary>Screen size / dock / side changed.</summary>
    public void Relayout()
    {
        if (_open) Full(0); else Compact();
    }

    public void SetFullscreenHidden(bool hidden)
    {
        if (_fsHidden == hidden) return;
        _fsHidden = hidden;
        if (hidden) { Close(animate: false); _tabWin.Hide(); }
        else Compact();
    }

    // ───────────────────────────── open / close ─────────────────────────────

    public bool IsOpen => _open;

    public void Toggle() { if (_open) Close(animate: true); else Open(); }

    public void Open()
    {
        if (_open || _fsHidden) return;
        _open = true;
        BuildContent();
        _tabGlyph.Text = Right ? ArrowRight : ArrowLeft; // now it pushes back in
        Full(ClosedOffset);
        UpdateLayout();
        Activate(); // so you can type to search straight away
        Slide(0, () => { _search.Focus(); Keyboard.Focus(_search); });
        WatchOutsideClick(); // in case it couldn't take focus (e.g. opened by dragging a file onto the tab)
        KickIcons();
    }

    public void Close(bool animate)
    {
        if (!_open) return;
        StopOutsideClick();
        _open = false;
        _search.Text = "";
        OnClosing();
        if (!animate || !IsVisible) { Compact(); ClearContent(); TrimSoon(); return; }
        _tabGlyph.Text = Right ? ArrowLeft : ArrowRight;
        Slide(ClosedOffset, () => { if (!_open) { Compact(); ClearContent(); TrimSoon(); } });
    }

    DispatcherTimer? _trimTimer;

    /// <summary>A few seconds after the drawer closes, hand the memory its tiles used back to Windows (skipped if it reopens).</summary>
    void TrimSoon()
    {
        _trimTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.ApplicationIdle,
            (_, _) => { _trimTimer!.Stop(); if (!_open) Native.TrimMemory(); }, Dispatcher);
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    EventHandler? _frame;

    /// <summary>Slides the panel window (and the tab with it), easing out, over 260 ms.</summary>
    void Slide(double to, Action done)
    {
        StopSlide();
        double from = _slideX;
        Stopwatch? clock = null;
        _frame = (_, _) =>
        {
            clock ??= Stopwatch.StartNew(); // from the first drawn frame, so a slow first frame doesn't skip the start
            double t = Math.Min(1, clock.Elapsed.TotalMilliseconds / 260);
            double eased = 1 - Math.Pow(1 - t, 3); // cubic ease-out
            PlacePanel(from + (to - from) * eased);
            if (t < 1) return;
            StopSlide();
            done();
        };
        CompositionTarget.Rendering += _frame;
    }

    void StopSlide()
    {
        if (_frame == null) return;
        CompositionTarget.Rendering -= _frame;
        _frame = null;
    }
    void TogglePin()
    {
        _pinned = !_pinned;
        _pinGlyph.Text = _pinned ? "" : "";
    }

    void SwitchSide()
    {
        Cfg.DrawerRightSide = !Cfg.DrawerRightSide;
        _main.SaveConfig();
        bool wasOpen = _open;
        Close(animate: false);
        Compact();
        if (wasOpen) Open();
    }

    // ───────────────────────────── tab: click to toggle, drag to move ─────────────────────────────

    Point _downPx;
    bool _dragging, _down;

    [DllImport("user32.dll")] static extern bool GetCursorPos(out Native.POINT p);

    static Point CursorPx() { GetCursorPos(out var p); return new Point(p.X, p.Y); }

    void Tab_Down(object s, MouseButtonEventArgs e)
    {
        _down = true;
        _dragging = false;
        _downPx = CursorPx();
        _tab.CaptureMouse();
        e.Handled = true;
    }

    void Tab_Move(object s, MouseEventArgs e)
    {
        if (!_down || e.LeftButton != MouseButtonState.Pressed) return;
        var p = CursorPx();
        if (!_dragging && Math.Abs(p.Y - _downPx.Y) < 6 && Math.Abs(p.X - _downPx.X) < 6) return;
        if (!_dragging)
        {
            _dragging = true;
            if (_open) Close(animate: false);
        }
        // up/down along the edge…
        double y = p.Y / _dpi - _work.Top - VMargin - TabH / 2;
        Cfg.DrawerTabY = Math.Clamp(y / Math.Max(1, PanelH - TabH), 0, 1);
        // …or across the middle of the screen to switch sides
        double screenMid = (_work.Left + _work.Width / 2) * _dpi;
        if (Right != p.X > screenMid) Cfg.DrawerRightSide = p.X > screenMid;
        Compact();
    }

    void Tab_Up(object s, MouseButtonEventArgs e)
    {
        if (!_down) return;
        _down = false;
        _tab.ReleaseMouseCapture();
        e.Handled = true;
        if (_dragging) { _dragging = false; _main.SaveConfig(); return; }
        Toggle();
    }

    void ShowTabMenu(UIElement target)
    {
        var m = new ContextMenu();
        AddItem(m, _open ? "Close drawer" : "Open drawer", Toggle);
        AddItem(m, Right ? "Move to the left side" : "Move to the right side", SwitchSide);
        AddItem(m, Cfg.DrawerHideDesktopIcons ? "Show the normal desktop icons" : "Hide the normal desktop icons", () =>
        {
            Cfg.DrawerHideDesktopIcons = !Cfg.DrawerHideDesktopIcons;
            _main.SaveConfig();
            _main.ApplyDrawer();
        });
        AddItem(m, "Drawer settings…", _main.OpenSettings);
        m.Items.Add(new Separator());
        AddItem(m, "Turn off the drawer", () => { Cfg.DrawerEnabled = false; _main.SaveConfig(); _main.ApplyDrawer(); });
        m.PlacementTarget = target;
        m.Placement = Right ? System.Windows.Controls.Primitives.PlacementMode.Left : System.Windows.Controls.Primitives.PlacementMode.Right;
        m.IsOpen = true;
    }

    static void AddItem(ContextMenu m, string header, Action a)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => a();
        m.Items.Add(mi);
    }

    // ───────────────────────────── building blocks ─────────────────────────────

    static TextBlock Glyph(string g) => new() { Text = g, FontFamily = Icons, FontSize = 13 };

    Button ToolButton(TextBlock glyph, string tip, Action click)
    {
        glyph.Foreground = TextBrush;
        var b = new Button
        {
            Content = glyph, ToolTip = tip, Width = 30, Height = 30, Margin = new Thickness(2, 0, 0, 0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Template = PillTemplate(),
        };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A flat rounded button that lights up on hover.</summary>
    static ControlTemplate PillTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "bd");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        t.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, HoverBrush, "bd"));
        t.Triggers.Add(hover);
        return t;
    }

    static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}

/// <summary>Explorer's own "Show desktop icons" switch (View menu on the desktop).</summary>
internal static class DesktopIconsSwitch
{
    static IntPtr DefView()
    {
        var progman = Native.FindWindow("Progman", null);
        var dv = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (dv != IntPtr.Zero) return dv;
        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((h, _) =>
        {
            var d = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (d == IntPtr.Zero) return true;
            found = d;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static bool Visible
    {
        get
        {
            var lv = Native.FindWindowEx(DefView(), IntPtr.Zero, "SysListView32", null);
            return lv == IntPtr.Zero || Native.IsWindowVisible(lv);
        }
    }

    public static void Set(bool visible)
    {
        if (Visible == visible) return;
        var dv = DefView();
        if (dv != IntPtr.Zero) Native.SendMessageTimeout(dv, 0x0111 /* WM_COMMAND */, (IntPtr)0x7402 /* toggle desktop icons */, IntPtr.Zero, 2 /* SMTO_ABORTIFHUNG */, 1000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, System.Text.StringBuilder l, uint flags, uint timeout, out IntPtr result);

    static IntPtr ListView => Native.FindWindowEx(DefView(), IntPtr.Zero, "SysListView32", null);

    /// <summary>
    /// The name box Explorer opens on the desktop after "New → Folder" (and the other New items), or zero.
    /// With the icons hidden it's invisible, which is why NovaBar shows its own (see DrawerNewItem.cs).
    /// </summary>
    public static IntPtr RenameBox()
    {
        var lv = ListView;
        if (lv == IntPtr.Zero) return IntPtr.Zero;
        Native.SendMessageTimeout(lv, 0x1018 /* LVM_GETEDITCONTROL */, IntPtr.Zero, IntPtr.Zero, 2 /* SMTO_ABORTIFHUNG */, 300, out var edit);
        return edit;
    }

    /// <summary>What's typed in Explorer's name box so far (anything typed before NovaBar's card appeared).</summary>
    public static string RenameText(IntPtr box)
    {
        var sb = new System.Text.StringBuilder(260);
        SendMessageTimeout(box, 0x000D /* WM_GETTEXT */, (IntPtr)sb.Capacity, sb, 2, 300, out _);
        return sb.ToString();
    }

    /// <summary>Closes Explorer's name box without renaming (NovaBar renames the item itself).</summary>
    public static void CancelRename()
    {
        var lv = ListView;
        if (lv != IntPtr.Zero) Native.SendMessageTimeout(lv, 0x10B3 /* LVM_CANCELEDITLABEL */, IntPtr.Zero, IntPtr.Zero, 2, 300, out _);
    }
}
