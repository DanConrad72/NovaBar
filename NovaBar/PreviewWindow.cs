using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// Live window previews above an app on the dock, like the Windows taskbar's hover thumbnails.
/// The pictures are DWM thumbnails: Windows composes them straight from each window's own surface,
/// so they're live (video keeps playing) and cost NovaBar no image memory at all.
/// One instance is created on first use and reused; it never takes focus from your apps.
/// </summary>
internal sealed class PreviewWindow : Window
{
    [StructLayout(LayoutKind.Sequential)]
    struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public Native.RECT rcDestination, rcSource;
        public byte opacity;
        public int fVisible, fSourceClientAreaOnly;
    }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

    [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);

    const int TNP_RECTDESTINATION = 1, TNP_OPACITY = 4, TNP_VISIBLE = 8, TNP_SOURCECLIENTAREAONLY = 0x10;
    const double MaxThumbW = 230, MaxThumbH = 140, MinCardW = 150;

    static readonly Brush CardHover = Frozen(0x16, 0xFF, 0xFF, 0xFF), CardActive = Frozen(0x0E, 0xFF, 0xFF, 0xFF),
        SlotBg = Frozen(0x0C, 0xFF, 0xFF, 0xFF), CloseHover = Frozen(0xFF, 0xC4, 0x2B, 0x1C), TitleBrush = Frozen(0xFF, 0xE8, 0xE9, 0xEB);

    sealed class Item
    {
        public IntPtr Window, Thumb;
        public Border Slot = null!, Card = null!;
        public TextBlock Title = null!;
        public double SrcW, SrcH;
    }

    readonly List<Item> _items = new();
    readonly DispatcherTimer _hideTimer, _liveTimer;
    readonly StackPanel _row;
    IntPtr _hwnd;
    double _dpi = 1;

    /// <summary>The dock tile the preview belongs to.</summary>
    public AppTile? Tile { get; private set; }
    public Action<IntPtr>? ActivateWindow;
    public Func<IntPtr>? FrontWindow;

    public PreviewWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1F, 0x23));
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;
        Title = "NovaBar preview";

        _row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6) };
        Content = _row;

        _hideTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(320) };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); HidePreview(); };
        // titles change (browser tabs, documents) and windows close: keep the cards honest while open
        _liveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _liveTimer.Tick += (_, _) => Revalidate();

        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => ScheduleHide();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return (IntPtr)Native.MA_NOACTIVATE; }
                return IntPtr.Zero;
            });
            int on = 1, round = 2 /* DWMWCP_ROUND */, border = 0x00403C3A; // COLORREF (BGR)
            Native.DwmSetWindowAttribute(_hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
            Native.DwmSetWindowAttribute(_hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
            Native.DwmSetWindowAttribute(_hwnd, 34 /* DWMWA_BORDER_COLOR */, ref border, sizeof(int));
        };
        new WindowInteropHelper(this).EnsureHandle();
    }

    public bool IsShowing => IsVisible;

    public void ScheduleHide() { _hideTimer.Stop(); _hideTimer.Start(); }
    public void CancelHide() => _hideTimer.Stop();

    /// <summary>Shows live previews of the tile's windows, centered above the tile.</summary>
    public void ShowFor(AppTile tile, IReadOnlyList<IntPtr> windows, FrameworkElement anchor)
    {
        _hideTimer.Stop();
        Clear();
        Tile = tile;
        _dpi = VisualTreeHelper.GetDpi(anchor).DpiScaleX;
        // centered above the tile
        var p = anchor.PointToScreen(new Point(anchor.ActualWidth / 2, 0));
        Build(windows, p.X / _dpi, p.Y / _dpi - 14);
        if (!IsVisible) Show();
        UpdateLayout();
        PlaceThumbnails();
        _liveTimer.Start();
    }

    /// <summary>Creates the cards and sizes/positions the window: centered on anchorX, bottom edge at bottom.</summary>
    void Build(IReadOnlyList<IntPtr> windows, double anchorX, double bottom)
    {
        // Register first: the source size decides each card's shape.
        foreach (var h in windows)
        {
            var it = new Item { Window = h };
            if (DwmRegisterThumbnail(_hwnd, h, out it.Thumb) == 0 && DwmQueryThumbnailSourceSize(it.Thumb, out var sz) == 0)
            {
                it.SrcW = sz.cx / _dpi;
                it.SrcH = sz.cy / _dpi;
            }
            _items.Add(it);
        }

        // Fit everything on the screen: shrink the cards when an app has lots of windows.
        double screenW = SystemParameters.PrimaryScreenWidth;
        double maxW = Math.Min(MaxThumbW, (screenW - 40) / Math.Max(1, _items.Count) - 16);
        double maxH = MaxThumbH * maxW / MaxThumbW;
        // one shared slot height, like the taskbar: every card lines up, thumbnails centered inside
        double slotH = _items.Max(it => FitSize(it, maxW, maxH).h);
        foreach (var it in _items) _row.Children.Add(BuildCard(Tile!, it, maxW, maxH, slotH));

        _row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = _row.DesiredSize.Width + 12;
        Height = _row.DesiredSize.Height + 12;
        Left = Math.Round(Math.Clamp(anchorX - Width / 2, 8, screenW - Width - 8));
        Top = Math.Round(bottom - Height);
    }

    /// <summary>The window's picture scaled to fit maxW × maxH, keeping its shape and never enlarged.</summary>
    static (double w, double h) FitSize(Item it, double maxW, double maxH)
    {
        if (it.SrcW <= 1 || it.SrcH <= 1) return (maxW * 0.62, maxH * 0.62); // Windows has no picture (some minimized apps)
        double s = Math.Min(1, Math.Min(maxW / it.SrcW, maxH / it.SrcH));
        return (it.SrcW * s, it.SrcH * s);
    }

    Border BuildCard(AppTile tile, Item it, double maxW, double maxH, double slotH)
    {
        var (w, _) = FitSize(it, maxW, maxH);
        double cardW = Math.Max(w, Math.Min(MinCardW, maxW));

        var icon = IconCache.ForWindow(it.Window) ?? tile.Icon;
        it.Title = new TextBlock
        {
            Text = TitleOf(tile, it.Window),
            Foreground = TitleBrush,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var closeGlyph = new TextBlock
        {
            Text = "",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 9,
            Foreground = TitleBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(5),
            Background = Brushes.Transparent, Child = closeGlyph, Opacity = 0,
            ToolTip = null,
        };
        DockPanel.SetDock(close, Dock.Right);
        close.MouseEnter += (_, _) => close.Background = CloseHover;
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseWindow(it); };

        var header = new DockPanel { Height = 22, LastChildFill = true };
        header.Children.Add(close);
        if (icon != null)
        {
            var img = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(2, 0, 7, 0) };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            header.Children.Add(img);
        }
        header.Children.Add(it.Title);

        it.Slot = new Border
        {
            Width = cardW, Height = slotH, Margin = new Thickness(0, 7, 0, 0),
            CornerRadius = new CornerRadius(6), Background = SlotBg,
        };
        if (it.SrcW <= 1 && icon != null) // no live picture: show the app icon instead
            it.Slot.Child = new Image { Source = icon, Width = 40, Height = 40, Opacity = 0.85 };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(it.Slot);

        bool front = FrontWindow?.Invoke() == it.Window && !Native.IsIconic(it.Window);
        var card = new Border
        {
            Width = cardW + 16, Padding = new Thickness(8, 6, 8, 8), Margin = new Thickness(2, 0, 2, 0),
            CornerRadius = new CornerRadius(9), Background = front ? CardActive : Brushes.Transparent,
            Child = stack, Cursor = Cursors.Hand,
        };
        it.Card = card;
        card.MouseEnter += (_, _) => { card.Background = CardHover; close.Opacity = 1; };
        card.MouseLeave += (_, _) =>
        {
            bool fr = FrontWindow?.Invoke() == it.Window && !Native.IsIconic(it.Window);
            card.Background = fr ? CardActive : Brushes.Transparent;
            close.Opacity = 0;
        };
        card.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) { CloseWindow(it); return; } // like the taskbar
            if (e.ChangedButton != MouseButton.Left) return;
            HidePreview();
            ActivateWindow?.Invoke(it.Window);
        };
        return card;
    }

    static string TitleOf(AppTile tile, IntPtr h)
    {
        string t = WindowTracker.Title(h);
        return t.Length > 0 ? t : tile.Name;
    }

    /// <summary>Points each DWM thumbnail at its slot (device pixels, relative to this window).</summary>
    void PlaceThumbnails()
    {
        foreach (var it in _items)
        {
            if (it.Thumb == IntPtr.Zero || it.SrcW <= 1) continue;
            var slotPos = it.Slot.TransformToAncestor(this).Transform(new Point(0, 0));
            // keep the window's aspect ratio inside the slot (the slot can be wider than a narrow window)
            double s = Math.Min(it.Slot.Width / it.SrcW, it.Slot.Height / it.SrcH);
            double w = it.SrcW * s, h = it.SrcH * s;
            double x = slotPos.X + (it.Slot.Width - w) / 2, y = slotPos.Y + (it.Slot.Height - h) / 2;
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = TNP_RECTDESTINATION | TNP_OPACITY | TNP_VISIBLE | TNP_SOURCECLIENTAREAONLY,
                rcDestination = new Native.RECT
                {
                    Left = (int)Math.Round(x * _dpi), Top = (int)Math.Round(y * _dpi),
                    Right = (int)Math.Round((x + w) * _dpi), Bottom = (int)Math.Round((y + h) * _dpi),
                },
                opacity = 255,
                fVisible = 1,
                fSourceClientAreaOnly = 0,
            };
            DwmUpdateThumbnailProperties(it.Thumb, ref props);
        }
    }

    void CloseWindow(Item it)
    {
        Native.PostMessage(it.Window, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        // give the app a moment (it may ask "save changes?"), then drop the card if the window is gone
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        t.Tick += (_, _) => { t.Stop(); Revalidate(); };
        t.Start();
    }

    /// <summary>Drops cards of closed windows and refreshes titles.</summary>
    void Revalidate()
    {
        if (!IsVisible) { _liveTimer.Stop(); return; }
        var gone = _items.Where(i => !Native.IsWindow(i.Window) || !Native.IsWindowVisible(i.Window)).ToList();
        foreach (var it in _items)
            if (Tile != null && !gone.Contains(it))
            {
                string title = TitleOf(Tile, it.Window);
                if (it.Title.Text != title) it.Title.Text = title;
            }
        if (gone.Count == 0) return;
        if (gone.Count == _items.Count || Tile == null) { HidePreview(); return; }
        // rebuild with the remaining windows, keeping the same position anchor
        var keep = _items.Except(gone).Select(i => i.Window).ToList();
        double anchorX = Left + Width / 2, bottom = Top + Height;
        var tile = Tile;
        Clear();
        Tile = tile;
        Build(keep, anchorX, bottom);
        UpdateLayout();
        PlaceThumbnails();
    }

    public void HidePreview()
    {
        _hideTimer.Stop();
        _liveTimer.Stop();
        Clear();
        Tile = null;
        if (IsVisible) Hide();
    }

    void Clear()
    {
        foreach (var it in _items)
            if (it.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(it.Thumb);
        _items.Clear();
        _row.Children.Clear();
    }

    static Brush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
