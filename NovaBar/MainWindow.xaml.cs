using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace NovaBar;

public partial class MainWindow : Window
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly Brush Green = Frozen(0x33, 0xD1, 0x7A), Amber = Frozen(0xFF, 0xA9, 0x2E), Red = Frozen(0xFF, 0x4D, 0x4D);
    const double BarWidth = 66;
    /// <summary>Space between the dock and the bottom of the screen (DIPs).</summary>
    const double BottomGap = 8;

    readonly ObservableCollection<AppTile> _tiles = new();
    readonly Dictionary<string, AppTile> _tileByKey = new(StringComparer.OrdinalIgnoreCase);
    readonly WindowTracker _tracker = new();
    readonly SystemStats _stats = new();
    readonly DispatcherTimer _tick, _refresh, _toastTimer, _statsTimer;
    readonly Native.WinEventDelegate _winEventProc;
    readonly List<IntPtr> _hooks = new();
    readonly uint _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");

    Config _cfg;
    DateTime _cfgStamp;
    AppBar? _appBar;
    Weather? _weather;
    IntPtr _hwnd, _lastFg;
    double _dpi = 1, _bottomDip;
    int _reservedH = -1, _tickCount;
    DateTime _lastSetPos;
    string _lastClockKey = "";
    bool _fsHidden;
    Action? _toastAction;

    // smart alerts
    DateTime? _ramHighSince, _cpuHighSince;
    DateTime _ramAlertAt, _cpuAlertAt, _batAlertAt;
    string _eventAlertKey = "";

    // Claude usage
    UsageResult? _usage;
    bool _aiBusy;
    int _aiNextTick = 2;

    bool _batteryPresent;
    SettingsWindow? _settings;
    readonly DispatcherTimer _saveTimer;

    public Config Cfg => _cfg;
    internal UsageResult? LastUsage => _usage;

    public MainWindow()
    {
        InitializeComponent();
        _cfg = Config.Load();
        _cfgStamp = ConfigStamp();
        AppsList.ItemsSource = _tiles;
        HookMagnify();

        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(TickSeconds) };
        _tick.Tick += (_, _) => OnTick();
        // CPU / RAM meters: once a second, so they move in real time (two cheap kernel calls)
        _statsTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _statsTimer.Tick += (_, _) => { if (!_fsHidden) { UpdateStats(); UpdateNet(); } };
        _refresh = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
        _refresh.Tick += (_, _) => { _refresh.Stop(); RefreshWindows(); };
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(14) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastPopup.IsOpen = false; };
        _winEventProc = OnWinEvent;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveConfig(); };

        TipPopup.CustomPopupPlacementCallback = (popup, target, _) =>
            new[] { new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, -popup.Height - 9 * _dpi), PopupPrimaryAxis.None) };
        SliderFlyout.CustomPopupPlacementCallback = (popup, target, _) =>
            new[] { new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, -popup.Height - 12 * _dpi), PopupPrimaryAxis.None) };
        BriBar.WheelStep = 5;
        BriBar.UserChanged += pct => { BriValue.Text = $"{pct}%"; Brightness.Set(pct); UpdateQuick(full: false); };
        VolBar.UserChanged += pct =>
        {
            Connectivity.SetVolume(pct); // also unmutes
            UpdateQuick(full: false);
            SyncSliders();
        };
        ToastPopup.CustomPopupPlacementCallback = (popup, target, _) =>
            new[] { new CustomPopupPlacement(new Point(target.Width - popup.Width, -popup.Height - 10 * _dpi), PopupPrimaryAxis.None) };

        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => { Reposition(); UpdateRegion(); };
    }

    // ───────────────────────────── lifecycle ─────────────────────────────

    void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        if (App.SnapshotPath == null) _frost = new FrostLayer(_hwnd);
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;

        const uint flags = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        _hooks.Add(Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc, 0, 0, flags));
        // show/hide only (not create/destroy): far fewer events, and every real window shows/hides anyway
        _hooks.Add(Native.SetWinEventHook(Native.EVENT_OBJECT_SHOW, Native.EVENT_OBJECT_HIDE, IntPtr.Zero, _winEventProc, 0, 0, flags));
        _hooks.Add(Native.SetWinEventHook(Native.EVENT_OBJECT_CLOAKED, Native.EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, _winEventProc, 0, 0, flags));

        if (App.SnapshotPath == null)
        {
            Native.SetEfficiencyMode(_cfg.EfficiencyMode);
            _tray = new TrayIcon(_hwnd, OpenSettings, () => ShowMainMenu(null)); // in the hidden-icons tray
            Native.WTSRegisterSessionNotification(_hwnd, 0);   // lock / unlock
            var g = Native.GUID_CONSOLE_DISPLAY_STATE;
            _powerNotify = Native.RegisterPowerSettingNotification(_hwnd, ref g, 0); // screen off / on
        }

        _lastFg = Native.GetForegroundWindow();
        ApplyLayout();
        ApplyAppearance();
        RefreshWindows();
        UpdateStats();
        UpdateBattery();
        UpdateQuick(full: true);
        _ = InitBrightnessAsync();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged +=
            (_, _) => Dispatcher.BeginInvoke(() => UpdateQuick(full: true));
        UpdateClock(DateTime.Now);
        ApplyShellMode();
        if (App.SnapshotPath == null) { WatchShellStartup(); ApplyDesktopAutoTidy(); ApplyDrawer(); ApplyDesktopClock(); ApplyFileConverter(); Dispatcher.BeginInvoke(ApplyPet, DispatcherPriority.ApplicationIdle); }
        if (App.SnapshotPath != null)
        {
            // placeholder numbers, only for checking the layout in a rendered image
            var now = DateTime.Now;
            _usage = new UsageResult(new UsageWindow(41, now.AddMinutes(160)), new UsageWindow(64, now.AddDays(4)), null);
            UpdateAiWidget(now);
            Brightness.InitAsync().Wait();
            UpdateQuick(full: false);
            if (_cfg.IsVisible("media"))
            {
                MediaWidget.Visibility = Visibility.Visible;
                MediaTitle.Text = "Song title";
                MediaArtist.Text = "Artist name";
                MediaFill.Width = 60;
                MediaPlayGlyph.Text = "";
            }
            if (App.SnapshotPerf) { Dispatcher.BeginInvoke(SavePerfSnapshot, DispatcherPriority.ApplicationIdle); return; }
            if (App.SnapshotSettings) { OpenSettings(); Dispatcher.BeginInvoke(SaveSettingsSnapshot, DispatcherPriority.ApplicationIdle); }
            else Dispatcher.BeginInvoke(SaveSnapshot, DispatcherPriority.ApplicationIdle);
            return;
        }
        _tick.Start();
        _statsTimer.Start();
    }

    void SaveSnapshot()
    {
        double scale = 1.5;
        void RenderDock(string path)
        {
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)(ActualWidth * scale), (int)(ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5A, 0x62, 0x70)), null, new Rect(0, 0, ActualWidth, ActualHeight));
            rtb.Render(bg);
            rtb.Render(this);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
        }
        RenderDock(App.SnapshotPath!);

        // also render the brightness/volume flyout
        BriRow.Visibility = Brightness.Supported ? Visibility.Visible : Visibility.Collapsed;
        SyncSliders();
        var fly = (FrameworkElement)SliderFlyout.Child;
        fly.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        fly.Arrange(new Rect(fly.DesiredSize));
        var frt = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(fly.DesiredSize.Width * scale), (int)(fly.DesiredSize.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        frt.Render(fly);
        var fenc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        fenc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frt));
        using (var fs = File.Create(System.IO.Path.ChangeExtension(App.SnapshotPath!, ".flyout.png"))) fenc.Save(fs);

        // and the dock with the mouse resting on the third app (icons grown)
        if (_cfg.MagnifyApps && _tiles.Count > 0)
        {
            MagnifyNow(SlotW * (Math.Min(2, _tiles.Count - 1) + 0.5));
            UpdateLayout();
            RenderDock(System.IO.Path.ChangeExtension(App.SnapshotPath!, ".hover.png"));
            ResetMagnify();
            BenchMagnify(System.IO.Path.ChangeExtension(App.SnapshotPath!, ".anim.txt"), ((App)Application.Current).Quit);
            return;
        }
        ((App)Application.Current).Quit();
    }

    async void SaveSettingsSnapshot()
    {
        // every page of Customize, whole (not just the visible part): the path given, then path.<page>.png
        await _settings!.SaveSnapshotsAsync(App.SnapshotPath!);
        ((App)Application.Current).Quit();
    }

    async Task InitBrightnessAsync()
    {
        try { await Brightness.InitAsync(); } catch (Exception ex) { App.Log("brightness: " + ex.Message); }
        UpdateQuick(full: false);
    }

    IntPtr _powerNotify;
    TrayIcon? _tray;
    bool _locked, _screenOff;
    DispatcherTimer? _deviceTimer;

    public void Cleanup()
    {
        _mirror?.Stop(null);
        _receiver?.Stop(null); // don't leave the PC open for casting after NovaBar exits
        _tick.Stop();
        _statsTimer.Stop();
        _preview?.HidePreview();
        RestoreDesktopIcons();
        _frost?.Destroy(_hwnd);
        _frost = null;
        _tray?.Remove();
        _tray = null;
        foreach (var pet in Pets.ToList()) pet.Close();
        _pet = _girl = _boy = null;
        _deskClock?.Close();
        _deskClock = null;
        _wheelWatch?.Dispose();
        _wheelWatch = null;
        _desktops?.Dispose();
        _desktops = null;
        ConvertWheel.Current?.Abandon();
        if (_hwnd != IntPtr.Zero) Native.WTSUnRegisterSessionNotification(_hwnd);
        if (_powerNotify != IntPtr.Zero) Native.UnregisterPowerSettingNotification(_powerNotify);
        foreach (var h in _hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        _hooks.Clear();
        _appBar?.Unregister();
        _appBar = null;
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (_tray != null && _tray.Handle(msg, l)) { handled = true; return IntPtr.Zero; }
        if (msg == 0x0047 /* WM_WINDOWPOSCHANGED */ && _frost != null)
        {
            uint swp = (uint)Marshal.ReadInt32(l, IntPtr.Size * 2 + 16); // WINDOWPOS.flags
            if ((swp & 0x0080 /* SWP_HIDEWINDOW */) != 0) _frost.Update(false, 0, 0, 0, 0); // hidden (full-screen app…): blur goes too
            // shown, moved or resized (anything but "SWP_NOMOVE | SWP_NOSIZE without SWP_SHOWWINDOW"): follow the dock
            else if ((swp & (0x0040 /* SWP_SHOWWINDOW */ | 0x0002 /* SWP_NOMOVE */ | 0x0001 /* SWP_NOSIZE */)) != 0x0003) UpdateFrost();
        }
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            handled = true; // clicking the dock never steals focus from your app
            return (IntPtr)Native.MA_NOACTIVATE;
        }
        if (msg == 0x007E /* WM_DISPLAYCHANGE */) Dispatcher.BeginInvoke(() => { _ = InitBrightnessAsync(); _drawer?.Relayout(); _deskClock?.Reposition(); });
        else if (msg == 0x02B1 /* WM_WTSSESSION_CHANGE */)
        {
            int code = (int)w;
            if (code == 7 /* LOCK */) _locked = true;
            else if (code == 8 /* UNLOCK */) _locked = false;
            Dispatcher.BeginInvoke(() => SetIdle(_locked || _screenOff));
        }
        else if (msg == 0x0218 /* WM_POWERBROADCAST */ && (int)w == 0x8013 /* PBT_POWERSETTINGCHANGE */ && l != IntPtr.Zero)
        {
            var setting = Marshal.PtrToStructure<Guid>(l);
            if (setting == Native.GUID_CONSOLE_DISPLAY_STATE)
            {
                _screenOff = Marshal.ReadByte(l + 20) == 0; // 0 = off, 1 = on, 2 = dimmed
                Dispatcher.BeginInvoke(() => SetIdle(_locked || _screenOff));
            }
        }
        else if (msg == 0x0219 /* WM_DEVICECHANGE */)
        {
            // Bluetooth adapter plugged/unplugged or switched: re-check once things settle, instead of polling.
            Dispatcher.BeginInvoke(() =>
            {
                _deviceTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
                {
                    _deviceTimer!.Stop();
                    UpdateQuick(full: true);
                }, Dispatcher);
                _deviceTimer.Stop();
                _deviceTimer.Start();
            });
        }
        if (_appBar != null && msg == _appBar.CallbackMessage)
        {
            if ((int)w == 1 /* ABN_POSCHANGED */ && (DateTime.Now - _lastSetPos).TotalMilliseconds > 600)
            {
                _reservedH = -1;
                Dispatcher.BeginInvoke(Reposition);
            }
        }
        else if (msg == _taskbarCreatedMsg) // explorer.exe restarted
        {
            Dispatcher.BeginInvoke(() =>
            {
                // Also the first time the taskbar appears after sign-in, if NovaBar started before it.
                if (TaskbarHider.IsHidden) TaskbarHider.ExplorerRestarted();
                else if (_cfg.HideWindowsTaskbar && !App.SafeMode) TaskbarHider.Hide();
                _reservedH = -1;
                Reposition();
                if (_appBar != null) { _appBar.Unregister(); _appBar.Register(); _reservedH = -1; Reposition(); }
                _tray?.Add(); // a new Explorer has an empty tray
                UpdateChevron();
            });
        }
        return IntPtr.Zero;
    }

    void ApplyShellMode()
    {
        bool hide = _cfg.HideWindowsTaskbar && !App.SafeMode;
        bool reserve = _cfg.ReserveScreenSpace && !App.SafeMode;

        if (hide) TaskbarHider.Hide(); else TaskbarHider.Restore();
        if (reserve) { _appBar ??= new AppBar(_hwnd); _appBar.Register(); }
        else { _appBar?.Unregister(); _appBar = null; }

        _reservedH = -1;
        Reposition();
        // Work-area changes settle asynchronously; re-check shortly after.
        var again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        again.Tick += (_, _) => { again.Stop(); _reservedH = -1; Reposition(); };
        again.Start();
        UpdateChevron();
    }

    /// <summary>
    /// Right after sign-in Explorer is still starting: the taskbar may not exist yet, and Explorer shows it
    /// again when it finishes loading. For the first minute, re-apply hide / reserve twice a second.
    /// </summary>
    void WatchShellStartup()
    {
        var started = DateTime.Now;
        var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        t.Tick += (_, _) =>
        {
            if ((DateTime.Now - started).TotalSeconds > 60) { t.Stop(); return; }
            if (App.SafeMode) return;
            if (_cfg.HideWindowsTaskbar && !TaskbarHider.IsHidden) { TaskbarHider.Hide(); UpdateChevron(); _reservedH = -1; Reposition(); }
            if (_cfg.HideWindowsTaskbar) TaskbarHider.EnsureHidden(Native.GetForegroundWindow());
            if (_cfg.ReserveScreenSpace && _appBar is { IsRegistered: false })
            {
                _appBar.Register();
                if (_appBar.IsRegistered) { _reservedH = -1; Reposition(); }
            }
        };
        t.Start();
    }

    FrameworkElement WidgetElement(string id) => id switch
    {
        "launcher" => Launcher,
        "desktops" => DesktopsWidget,
        "ai" => AiWidget,
        "system" => SysWidget,
        "network" => NetWidget,
        "apps" => AppsList,
        "media" => MediaWidget,
        "schedule" => EventWidget,
        "battery" => BatteryTile,
        "quick" => QuickWidget,
        "tray" => Chevron,
        _ => ClockWidget,
    };

    /// <summary>Rebuilds the dock in the user's chosen order with only the chosen widgets.</summary>
    public void ApplyLayout()
    {
        Bar.Children.Clear();
        foreach (var w in _cfg.Widgets)
        {
            var el = WidgetElement(w.Id);
            bool show = w.Visible && (w.Id != "battery" || _batteryPresent) && (w.Id != "media" || _media?.HasSession == true);
            el.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Bar.Children.Add(el);
        }
        ApplyDesktops();
        if (_cfg.Latitude == null || _cfg.Longitude == null) WeatherPanel.Visibility = Visibility.Collapsed;
        _lastClockKey = "";
        UpdateClock(DateTime.Now);
        if (_cfg.IsVisible("ai") && _usage == null && _hwnd != IntPtr.Zero) _ = RefreshAiAsync();
        if (_hwnd != IntPtr.Zero) UpdateQuick(full: true);
        if (_hwnd != IntPtr.Zero && _cfg.IsVisible("media")) _ = StartMediaAsync();
    }

    /// <summary>Translucency, blur, size, corner roundness and accent color.</summary>
    public void ApplyAppearance()
    {
        double a = _cfg.BackgroundOpacity;
        var bg = new LinearGradientBrush(
            Color.FromArgb((byte)(a * 255), 0x1C, 0x1D, 0x21),
            Color.FromArgb((byte)(Math.Min(1, a + 0.05) * 255), 0x0C, 0x0D, 0x10), 90);
        bg.Freeze();
        Dock.Background = bg;

        double r = _cfg.CornerRadius;
        Dock.CornerRadius = new CornerRadius(r);
        Shadow1.CornerRadius = new CornerRadius(r + 6);
        Shadow2.CornerRadius = new CornerRadius(r + 3);
        // With blur on, DWM draws behind the whole window, so the fake shadow is dropped and the window is clipped to the dock.
        var shadow = _cfg.Blur ? Visibility.Collapsed : Visibility.Visible;
        Shadow1.Visibility = Shadow2.Visibility = shadow;
        Root.Margin = _cfg.Blur ? new Thickness(0) : new Thickness(14, 10, 14, 8);
        ResetMagnify();
        ApplyHeadroom(); // room above the dock for app icons growing under the mouse

        double s = _cfg.Scale;
        Root.LayoutTransform = Math.Abs(s - 1) < 0.01 ? Transform.Identity : new ScaleTransform(s, s);

        try
        {
            var c = (Color)ColorConverter.ConvertFromString(_cfg.AccentColor);
            AppTile.RunningBrush = AppTile.Frozen(c);
        }
        catch { }
        foreach (var t in _tiles) t.RefreshAccent();
        if (_desktops != null) BuildDesktopPills(); // the lit desktop uses the accent colour

        if (_hwnd != IntPtr.Zero) Native.SetBlur(_hwnd, false); // the blur lives on the frost layer underneath (see FrostLayer)
        Dispatcher.BeginInvoke(() => { FitDockWidth(); Reposition(); UpdateRegion(); }, DispatcherPriority.Loaded);
    }

    FrostLayer? _frost;

    void UpdateRegion() => UpdateFrost();

    /// <summary>Puts the frosted-glass layer under the dock, inset so its corners hide inside the dock's rounder ones.</summary>
    void UpdateFrost()
    {
        if (_hwnd == IntPtr.Zero || _frost == null) return;
        if (!_cfg.Blur || !Native.IsWindowVisible(_hwnd) || Dock.ActualWidth <= 0) { _frost.Update(false, 0, 0, 0, 0); return; }
        var rect = Dock.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Dock.ActualWidth, Dock.ActualHeight));
        Native.GetWindowRect(_hwnd, out var win);
        double radius = _cfg.CornerRadius * _cfg.Scale * _dpi;
        int inset = FrostLayer.InsetFor(radius, _dpi);
        int l = win.Left + (int)Math.Floor(rect.Left * _dpi) + inset, t = win.Top + (int)Math.Floor(rect.Top * _dpi) + inset;
        int r = win.Left + (int)Math.Ceiling(rect.Right * _dpi) - inset, b = win.Top + (int)Math.Ceiling(rect.Bottom * _dpi) - inset;
        (l, r) = ClipFrost(l, r); // icons resizing: never let the glass peek out past the dock
        _frost.Update(true, l, t, r - l, b - t);
    }
    void Reposition()
    {
        if (_hwnd == IntPtr.Zero || ActualHeight <= 0) return;
        _dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        // A small, constant gap under the dock. Without blur the window's own margin already provides it.
        double gapDip = _cfg.Blur ? BottomGap : 0;
        // the transparent room above the dock (for growing icons) is not part of the reserved space
        int hPx = (int)Math.Ceiling((ActualHeight - _headroom + gapDip) * _dpi);
        // NovaBar hid the Windows taskbar: the dock owns the bottom of the screen, always at the same spot.
        bool ownBottom = TaskbarHider.IsHidden;
        double screenBottomDip = Native.GetSystemMetrics(1 /* SM_CYSCREEN */) / _dpi;
        if (_appBar != null)
        {
            if (hPx != _reservedH)
            {
                _lastSetPos = DateTime.Now;
                var rc = _appBar.SetPos(hPx, hugBottom: ownBottom);
                _reservedH = hPx;
                _bottomDip = rc.Bottom / _dpi;
            }
        }
        else _bottomDip = SystemParameters.WorkArea.Bottom;
        if (ownBottom) _bottomDip = screenBottomDip; // never pushed up by the hidden taskbar's space

        Left = Math.Round((SystemParameters.PrimaryScreenWidth - ActualWidth) / 2);
        Top = Math.Round(_bottomDip - gapDip - ActualHeight);
        if (_drawer is { IsOpen: false }) _drawer.Relayout(); // the work area may have changed
    }

    // ───────────────────────────── timers & events ─────────────────────────────

    // One wake-up every 2 s; everything else is spread over slower schedules or driven by events.
    const int TickSeconds = 2;
    static int Ticks(int seconds) => Math.Max(1, seconds / TickSeconds);
    bool _idle; // screen off or PC locked → completely asleep

    void OnTick()
    {
        _tickCount++;
        CheckFullscreen();
        if (_tickCount % Ticks(4) == 0) TaskbarHider.EnsureHidden(Native.GetForegroundWindow());
        if (_tickCount == Ticks(6) || _tickCount % Ticks(300) == 0) TrimAll();
        if (_tickCount >= _aiNextTick && _cfg.IsVisible("ai")) _ = RefreshAiAsync();

        if (_fsHidden)
        {
            // Game/video fullscreen: the dock is invisible, so skip all UI work. Keep sampling only for alerts.
            if (_tickCount % Ticks(8) == 0 && _cfg.SmartAlerts) UpdateStats(uiVisible: false);
            return;
        }

        UpdateClock(DateTime.Now);
        if (_media?.Playing == true) UpdateMediaProgress();
        if (_tickCount % Ticks(30) == 0) { UpdateBattery(); UpdateQuick(full: true); }
        else if (_tickCount % Ticks(4) == 0) UpdateQuick(full: false);
        if (_tickCount % Ticks(10) == 0) { RefreshWindows(); CheckConfigFile(); }
        if (_tickCount == Ticks(4) || _tickCount % Ticks(1800) == 0) _ = UpdateWeatherAsync();
    }

    /// <summary>Screen off / PC locked: stop every timer. Nothing runs until you're back.</summary>
    void SetIdle(bool idle)
    {
        if (_idle == idle) return;
        _idle = idle;
        if (idle)
        {
            // Never keep showing the screen to a phone while the PC is locked or its screen is off.
            _mirror?.Stop("It stopped because the PC was locked or the screen turned off.", toast: true);
            _receiver?.Stop("It stopped because the PC was locked or the screen turned off.", toast: true);
            HidePreview();
            _tick.Stop();
            _statsTimer.Stop();
            _refresh.Stop();
            foreach (var pet in Pets) pet.SetPaused(true);
            _deskClock?.SetPaused(true);
            TrimAll();
            return;
        }
        foreach (var pet in Pets) pet.SetPaused(false);
        _deskClock?.SetPaused(false);
        _tick.Start();
        _statsTimer.Start();
        _lastClockKey = "";
        UpdateClock(DateTime.Now);
        RefreshWindows();
        UpdateStats();
        UpdateBattery();
        UpdateQuick(full: true);
        UpdateMediaProgress();
    }

    /// <summary>Drops caches for apps no longer on the dock, then hands unused memory back to Windows.</summary>
    void TrimAll()
    {
        IconCache.Prune(_tiles.Select(t => t.ExePath));
        Native.TrimMemory();
    }

    // ───────────────────────────── Claude usage ─────────────────────────────

    // When the saved login has run out, Claude Code is asked to renew it (see ClaudeLogin). On its own that
    // happens at most every 15 minutes, so a login that can't be renewed isn't retried on every refresh;
    // a click on the meter always tries straight away.
    DateTime _lastRenew = DateTime.MinValue;
    bool _signingIn;

    public async Task RefreshAiAsync(bool userAsked = false)
    {
        if (_aiBusy || App.NoNetwork || (_signingIn && !userAsked)) return;
        _aiBusy = true;
        _aiNextTick = _tickCount + Ticks(_cfg.AiRefreshMinutes * 60);
        WatchClaudeActivity();
        try
        {
            var result = await ClaudeUsage.FetchAsync(_cfg.ClaudeConfigDir);
            if (result.Expired) result = await RenewClaudeLoginAsync(result, userAsked);
            bool rateLimited = result.Error?.StartsWith("Rate", StringComparison.Ordinal) == true;
            if (rateLimited) _aiNextTick = _tickCount + Ticks(Math.Max(10, _cfg.AiRefreshMinutes * 2) * 60);
            // A hiccup (offline for a moment, rate limit, slow server) keeps the last good numbers on screen;
            // only login problems replace them.
            bool transient = result.Error is { } err && (rateLimited || err == "Offline" || err.StartsWith("Anthropic", StringComparison.Ordinal) || err.StartsWith("Usage unavailable", StringComparison.Ordinal));
            if (!(transient && _usage is { Error: null })) _usage = result;
            UpdateAiWidget(DateTime.Now);
            CheckAiAlerts();
            _settings?.OnUsageUpdated();
        }
        finally { _aiBusy = false; }
    }

    /// <summary>Has Claude Code renew the expired login, then reads the usage again with the new one.</summary>
    async Task<UsageResult> RenewClaudeLoginAsync(UsageResult expired, bool userAsked)
    {
        if (!userAsked && DateTime.Now - _lastRenew < TimeSpan.FromMinutes(15))
            return _usage is { Expired: true } last ? last : expired; // keep saying why until the next try
        _lastRenew = DateTime.Now;
        // numbers still on screen stay there while this runs (a second or two); a message is replaced
        if (userAsked || AiError.Visibility == Visibility.Visible) ShowAiStatus("Renewing login…");
        var renewal = await ClaudeLogin.RenewAsync(_cfg.ClaudeConfigDir);
        if (renewal == ClaudeLogin.Renewal.Renewed)
        {
            var again = await ClaudeUsage.FetchAsync(_cfg.ClaudeConfigDir);
            if (!again.Expired) return again;
        }
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
            return new UsageResult(null, null, "Offline") { Expired = true };
        return renewal == ClaudeLogin.Renewal.NoClaudeCode
            ? new UsageResult(null, null, "Login expired · Claude Code not found") { Expired = true }
            : new UsageResult(null, null, "Signed out · click to sign in") { Expired = true, NeedsSignIn = true };
    }

    void ShowAiStatus(string text)
    {
        AiRows.Visibility = Visibility.Collapsed;
        AiError.Visibility = Visibility.Visible;
        AiErrorText.Text = text;
    }

    // Claude Code writes its conversation files as you use it: that's the moment usage changes, so refresh then
    // (at most every 30 s) instead of hammering the API on a short timer.
    FileSystemWatcher? _claudeWatcher;
    DispatcherTimer? _claudeDebounce;

    void WatchClaudeActivity()
    {
        if (_claudeWatcher != null || App.NoNetwork) return;
        try
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ClaudeUsage.CredentialsPath(_cfg.ClaudeConfigDir))!, "projects");
            if (!Directory.Exists(dir)) return;
            _claudeDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
            _claudeDebounce.Tick += (_, _) =>
            {
                _claudeDebounce.Stop();
                if (_idle || !_cfg.IsVisible("ai")) return;
                if (_usage == null || (DateTime.Now - _usage.FetchedAt).TotalSeconds >= 30) _ = RefreshAiAsync();
                else _claudeDebounce.Start(); // too soon: check again shortly
            };
            _claudeWatcher = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
                InternalBufferSize = 4096,
            };
            FileSystemEventHandler onChange = (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (!_claudeDebounce.IsEnabled) _claudeDebounce.Start();
            }, DispatcherPriority.Background);
            _claudeWatcher.Changed += onChange;
            _claudeWatcher.Created += onChange;
            _claudeWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { App.Log("claude watcher: " + ex.Message); }
    }

    void UpdateAiWidget(DateTime now)
    {
        var u = _usage;
        if (u == null) return;
        bool error = u.Error != null && u.Session == null && u.Weekly == null;
        AiRows.Visibility = error ? Visibility.Collapsed : Visibility.Visible;
        AiError.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
        if (error)
        {
            AiErrorText.Text = u.Error;
            AiWidget.Tag = u.NeedsSignIn
                ? "Claude usage  ·  your Claude login has ended  ·  click to sign in again (opens your browser)"
                : $"Claude usage  ·  {u.Error}  ·  click to retry";
            return;
        }

        if (u.Session is { } s)
        {
            SetBar(SessionFill, s.Percent);
            SessionPct.Text = $"{s.Percent:0}%";
            SessionSub.Text = s.ResetsAt is { } r ? Countdown(r - now) : "";
        }
        if (u.Weekly is { } w)
        {
            SetBar(WeeklyFill, w.Percent);
            WeeklyPct.Text = $"{w.Percent:0}%";
            WeeklySub.Text = w.ResetsAt is { } r ? r.ToString("ddd d", Inv) : "";
        }
        string sReset = u.Session?.ResetsAt is { } sr ? $"session resets {FormatTime(sr)}" : "";
        string wReset = u.Weekly?.ResetsAt is { } wr ? $"weekly resets {wr.ToString("ddd d", Inv)} {FormatTime(wr)}" : "";
        int ago = (int)(now - u.FetchedAt).TotalMinutes;
        AiWidget.Tag = string.Join("  ·  ", new[] { "Claude usage", sReset, wReset, ago < 1 ? "updated just now" : $"updated {ago}m ago" }
            .Where(x => x.Length > 0)) + "  ·  click to refresh";
    }

    static string Countdown(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "now";
        if (t.TotalHours < 1) return $"{(int)Math.Ceiling(t.TotalMinutes)}m";
        return $"{(int)t.TotalHours}h {t.Minutes:00}m";
    }

    /// <summary>
    /// One alert per limit window: once the session (or weekly) alert has been shown, it doesn't come back until
    /// that limit resets, even after NovaBar restarts. The reset time Anthropic reports can drift a little between
    /// refreshes, so a reset within an hour of the remembered one counts as the same window.
    /// </summary>
    void CheckAiAlerts()
    {
        if (!_cfg.SmartAlerts || _usage == null) return;
        bool changed = false;
        void Check(UsageWindow? w, string label, int threshold)
        {
            if (w == null || w.Percent < threshold) return;
            var window = w.ResetsAt ?? DateTime.MinValue;
            if (_cfg.AiAlerted.TryGetValue(label, out var seen) && Math.Abs((window - seen).TotalHours) < 1) return;
            _cfg.AiAlerted[label] = window;
            changed = true;
            string reset = w.ResetsAt is { } r
                ? (label == "Session" ? $"resets in {Countdown(r - DateTime.Now)} ({FormatTime(r)})" : $"resets {r.ToString("ddd d", Inv)} {FormatTime(r)}")
                : "";
            ShowToast($"Claude {label.ToLowerInvariant()}: {w.Percent:0}% of limit used", reset, "Details", OpenSettings);
        }
        Check(_usage.Session, "Session", 80);
        Check(_usage.Weekly, "Weekly", 75);
        if (changed) SaveConfig();
    }

    async void Ai_Click(object s, MouseButtonEventArgs e)
    {
        if (App.NoNetwork) return;
        if (_usage is { NeedsSignIn: true })
        {
            // Renewing didn't work (signed out elsewhere, or the login was revoked): sign in again.
            if (_signingIn) return;
            _signingIn = true;
            ShowAiStatus("Signing in…");
            try
            {
                if (!await ClaudeLogin.SignInAsync(_cfg.ClaudeConfigDir))
                {
                    _usage = new UsageResult(null, null, "Couldn't start Claude Code") { Expired = true, NeedsSignIn = true };
                    UpdateAiWidget(DateTime.Now);
                    return;
                }
            }
            finally { _signingIn = false; }
            await RefreshAiAsync(userAsked: true);
            return;
        }
        if (AiError.Visibility == Visibility.Visible) AiErrorText.Text = "Refreshing…";
        await RefreshAiAsync(userAsked: true);
    }

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev == Native.EVENT_SYSTEM_FOREGROUND)
        {
            _lastFg = hwnd;
            _deskClock?.KeepOnDesktop(); // "Show desktop" or a click on the desktop can shuffle the window stack
            UpdateActive();
            CheckFullscreen();
            ScheduleRefresh();
            return;
        }
        // Only real top-level windows matter; ignore tooltips, menus, child controls, etc.
        if (idObject != 0 || idChild != 0 || _idle) return;
        if (Native.GetAncestor(hwnd, 1 /* GA_PARENT */) != _desktop) return;
        ScheduleRefresh();
    }

    readonly IntPtr _desktop = Native.GetDesktopWindow();

    void ScheduleRefresh()
    {
        if (!_refresh.IsEnabled) _refresh.Start();
    }

    void CheckFullscreen()
    {
        var fg = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(fg, out uint pid);
        bool fs = pid != Environment.ProcessId && WindowTracker.IsFullscreen(fg);
        if (fs == _fsHidden) return;
        _fsHidden = fs;
        if (fs) { HidePreview(); TipPopup.IsOpen = false; ToastPopup.IsOpen = false; SliderFlyout.IsOpen = false; OutsideClick.CloseCurrent(); }
        Native.ShowWindow(_hwnd, fs ? Native.SW_HIDE : Native.SW_SHOWNA);
        _drawer?.SetFullscreenHidden(fs);
    }

    // ───────────────────────────── apps ─────────────────────────────

    // ───────────────────────────── drag to rearrange ─────────────────────────────
    // Drag an app to reorder it (dropping a running app among pinned apps pins it there).
    // Drag a widget (Claude usage, CPU, clock…) to move it. Order is saved automatically.

    Point _dragStart;                 // where the press was, on screen (the dock can shift under a still cursor)
    FrameworkElement? _dragEl;
    AppTile? _dragTile;
    bool _dragging;
    const double DragThreshold = 6;

    void Bar_PreviewDown(object s, MouseButtonEventArgs e)
    {
        _dragging = false;
        _dragTile = null;
        _dragEl = null;
        _dragStart = CursorOnScreen();
        var src = e.OriginalSource as DependencyObject;
        if (src == null) return;

        if (AppsList.ContainerFromElement(src) is FrameworkElement container &&
            AppsList.ItemContainerGenerator.ItemFromContainer(container) is AppTile tile)
        {
            _dragTile = tile;
            _dragEl = container;
            return;
        }
        // a widget = the direct child of Bar that contains the click
        for (var d = src; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement fe && fe.Parent == Bar)
            {
                if (fe != AppsList) _dragEl = fe;
                return;
            }
        }
    }

    void Bar_PreviewMove(object s, MouseEventArgs e)
    {
        if (_dragEl == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(Bar);
        if (!_dragging)
        {
            // measured on screen: only the mouse itself moving starts a drag, not the dock moving under it
            var sp = CursorOnScreen();
            double th = DragThreshold * _dpi;
            if (Math.Abs(sp.X - _dragStart.X) < th && Math.Abs(sp.Y - _dragStart.Y) < th) return;
            _dragging = true;
            ResetMagnify();
            TipPopup.IsOpen = false;
            HidePreview();
            Bar.CaptureMouse();
            _dragEl.Opacity = 0.55;
        }
        if (_dragTile != null) DragApp(e.GetPosition(AppsList).X);
        else DragWidget(p.X);
    }

    void DragApp(double x)
    {
        int cur = _tiles.IndexOf(_dragTile!);
        for (int i = 0; i < _tiles.Count; i++)
        {
            if (i == cur || AppsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            double left = c.TranslatePoint(new Point(0, 0), AppsList).X, right = left + c.ActualWidth, mid = (left + right) / 2;
            if (x < left || x > right) continue;
            if ((i < cur && x < mid) || (i > cur && x > mid))
            {
                _dragEl!.Opacity = 1;
                _tiles.Move(cur, i);
                _dragEl = AppsList.ItemContainerGenerator.ContainerFromItem(_dragTile) as FrameworkElement ?? _dragEl;
                _dragEl.Opacity = 0.55;
            }
            return;
        }
    }

    void DragWidget(double x)
    {
        int cur = Bar.Children.IndexOf(_dragEl!);
        for (int i = 0; i < Bar.Children.Count; i++)
        {
            if (i == cur || Bar.Children[i] is not FrameworkElement c || c.Visibility != Visibility.Visible) continue;
            double left = c.TranslatePoint(new Point(0, 0), Bar).X - c.Margin.Left, right = left + c.ActualWidth + c.Margin.Left + c.Margin.Right;
            double mid = (left + right) / 2;
            if (x < left || x > right) continue;
            if ((i < cur && x < mid) || (i > cur && x > mid))
            {
                Bar.Children.RemoveAt(cur);
                Bar.Children.Insert(i, _dragEl!);
            }
            return;
        }
    }

    static Point CursorOnScreen() { Native.GetCursorPos(out var c); return new Point(c.X, c.Y); }

    void Bar_PreviewUp(object s, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            e.Handled = true; // a drag is not a click
            EndDrag();
        }
        _dragEl = null;
        _dragTile = null;
    }

    void Bar_LostCapture(object s, MouseEventArgs e)
    {
        if (_dragging) EndDrag();
    }

    void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        if (_dragEl != null) _dragEl.Opacity = 1;
        if (Bar.IsMouseCaptured) Bar.ReleaseMouseCapture();

        if (_dragTile != null) SaveAppOrder(_dragTile);
        else SaveWidgetOrder();
        SaveConfig();
        _settings?.ReloadLists();
        RefreshWindows();
    }

    void SaveAppOrder(AppTile dragged)
    {
        int idx = _tiles.IndexOf(dragged);
        // Dropped in front of a pinned app → it becomes pinned at that spot.
        if (!dragged.IsPinned && !string.IsNullOrEmpty(dragged.ExePath) && _tiles.Skip(idx + 1).Any(t => t.IsPinned))
            dragged.IsPinned = true;

        var old = _cfg.Pinned;
        var pinned = new List<PinnedApp>();
        foreach (var t in _tiles.Where(t => t.IsPinned))
        {
            var existing = old.FirstOrDefault(p => string.Equals(NormalizePath(p.Path), t.Key, StringComparison.OrdinalIgnoreCase));
            pinned.Add(existing ?? new PinnedApp { Path = t.ExePath });
        }
        // keep pinned entries that have no tile right now (shouldn't happen, but never lose a pin)
        foreach (var p in old)
            if (!pinned.Contains(p) && !_tiles.Any(t => string.Equals(NormalizePath(p.Path), t.Key, StringComparison.OrdinalIgnoreCase)))
                pinned.Add(p);
        _cfg.Pinned = pinned;
    }

    void SaveWidgetOrder()
    {
        var byElement = _cfg.Widgets.ToDictionary(w => (UIElement)WidgetElement(w.Id));
        _cfg.Widgets = Bar.Children.Cast<UIElement>().Where(byElement.ContainsKey).Select(el => byElement[el]).ToList();
        _cfg.Normalize();
    }

    void RefreshWindows()
    {
        if (_dragging) return; // never shuffle tiles under the user's cursor
        var wins = _tracker.Enumerate();

        foreach (var t in _tileByKey.Values) { t.Windows.Clear(); t.IsPinned = false; }

        var desired = new List<AppTile>();
        var seen = new HashSet<AppTile>();
        var pinnedDirs = new List<(string dir, string key)>();
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        foreach (var p in _cfg.Pinned)
        {
            string path = NormalizePath(p.Path);
            var t = GetOrCreate(path, path, p.Name, IntPtr.Zero);
            t.IsPinned = true;
            t.Args = p.Args;
            if (seen.Add(t)) desired.Add(t);
            string? dir = File.Exists(path) ? System.IO.Path.GetDirectoryName(path) : null;
            if (dir != null && !dir.StartsWith(winDir, StringComparison.OrdinalIgnoreCase) && dir.Count(c => c == '\\') >= 2)
                pinnedDirs.Add((dir + "\\", path));
        }

        var newRunning = new List<AppTile>();
        foreach (var w in wins)
        {
            string key = w.Exe.Length > 0 ? w.Exe : "pid:" + w.Pid;
            // Group helper processes (e.g. steamwebhelper.exe) with the pinned app they live under.
            if (w.Exe.Length > 0 && !(_tileByKey.TryGetValue(key, out var own) && own.IsPinned))
                foreach (var (dir, pk) in pinnedDirs)
                    if (w.Exe.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) { key = pk; break; }

            bool existed = _tileByKey.ContainsKey(key);
            var t = GetOrCreate(key, w.Exe, null, w.Hwnd);
            t.Windows.Add(w.Hwnd);
            if (!existed) newRunning.Add(t);
        }

        foreach (var t in _tiles) if (!t.IsPinned && t.Windows.Count > 0 && seen.Add(t)) desired.Add(t);
        foreach (var t in newRunning) if (seen.Add(t)) desired.Add(t);

        // minimal in-place sync (no flicker, no re-creating visuals)
        for (int i = 0; i < desired.Count; i++)
        {
            int idx = _tiles.IndexOf(desired[i]);
            if (idx == i) continue;
            if (idx >= 0) _tiles.Move(idx, i); else _tiles.Insert(i, desired[i]);
        }
        while (_tiles.Count > desired.Count) _tiles.RemoveAt(_tiles.Count - 1);

        foreach (var key in _tileByKey.Where(kv => !seen.Contains(kv.Value)).Select(kv => kv.Key).ToList())
            _tileByKey.Remove(key);

        foreach (var t in _tiles) t.IsRunning = t.Windows.Count > 0;
        UpdateActive();
    }

    AppTile GetOrCreate(string key, string exe, string? name, IntPtr hwnd)
    {
        if (_tileByKey.TryGetValue(key, out var t))
        {
            if (t.Icon == null && hwnd != IntPtr.Zero) t.Icon = IconCache.ForWindow(hwnd);
            return t;
        }
        string fallback = hwnd != IntPtr.Zero ? WindowTracker.Title(hwnd) : System.IO.Path.GetFileNameWithoutExtension(exe);
        t = new AppTile
        {
            Key = key,
            ExePath = exe,
            Name = name ?? IconCache.NameFor(exe, fallback),
        };
        t.Icon = IconCache.ForExe(exe) ?? (hwnd != IntPtr.Zero ? IconCache.ForWindow(hwnd) : null);
        _tileByKey[key] = t;
        return t;
    }

    void UpdateActive()
    {
        foreach (var t in _tiles) t.IsActive = _lastFg != IntPtr.Zero && t.Windows.Contains(_lastFg);
    }

    internal static string NormalizePath(string p)
    {
        p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
        if (p.Contains(':') && !System.IO.Path.IsPathRooted(p)) return p; // URI like ms-settings:
        if (!System.IO.Path.IsPathRooted(p))
        {
            foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.SystemDirectory })
            {
                var c = System.IO.Path.Combine(dir, p);
                if (File.Exists(c)) return c;
            }
            return p;
        }
        try { return System.IO.Path.GetFullPath(p); } catch { return p; }
    }

    void App_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not AppTile t) return;
        TipPopup.IsOpen = false;
        e.Handled = true;
        switch (e.ChangedButton)
        {
            case MouseButton.Left: OnAppClick(t, (FrameworkElement)sender); break;
            case MouseButton.Middle: Launch(t); break;
            case MouseButton.Right: ShowAppMenu(t, (FrameworkElement)sender); break;
        }
    }

    void OnAppClick(AppTile t, FrameworkElement target)
    {
        var wins = t.Windows.Where(Native.IsWindow).ToList();
        if (wins.Count == 0) { Launch(t); return; }
        if (wins.Count > 1) { ShowPreview(t, target); return; } // live previews: pick a window
        HidePreview();
        ToggleWindow(wins[0]);
    }

    /// <summary>Focus the window, or minimize it if it's already the one in front.</summary>
    void ToggleWindow(IntPtr h)
    {
        if (h == _lastFg && !Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_MINIMIZE);
        else Native.Activate(h);
        ScheduleRefresh();
    }

    /// <summary>A menu row for one window: icon + title, ✓ on the window that's in front, dimmed when minimized.</summary>
    MenuItem WindowItem(AppTile t, IntPtr h)
    {
        string title = WindowTracker.Title(h);
        if (title.Length > 60) title = title[..58] + "…";
        bool minimized = Native.IsIconic(h);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = IconCache.ForWindow(h) ?? t.Icon;
        if (icon != null) row.Children.Add(new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(new TextBlock
        {
            Text = title.Length > 0 ? title : t.Name,
            Opacity = minimized ? 0.6 : 1,
            FontStyle = minimized ? FontStyles.Italic : FontStyles.Normal,
        });
        var mi = new MenuItem { Header = row, IsChecked = h == _lastFg && !minimized };
        mi.Click += (_, _) => ToggleWindow(h);
        return mi;
    }

    void Launch(AppTile t)
    {
        if (string.IsNullOrEmpty(t.ExePath)) return;
        try
        {
            var psi = new ProcessStartInfo(t.ExePath, t.Args ?? "") { UseShellExecute = true };
            if (File.Exists(t.ExePath)) psi.WorkingDirectory = System.IO.Path.GetDirectoryName(t.ExePath)!;
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) { ShowToast($"Couldn't open {t.Name}", ex.Message, null, null); }
    }

    void ShowAppMenu(AppTile t, FrameworkElement target)
    {
        var m = new ContextMenu();
        var wins = t.Windows.Where(Native.IsWindow).ToList();
        foreach (var h in wins) m.Items.Add(WindowItem(t, h));
        if (wins.Count > 0) m.Items.Add(new Separator());
        if (!string.IsNullOrEmpty(t.ExePath)) AddItem(m, wins.Count > 0 ? "New window" : "Open", () => Launch(t));
        if (!string.IsNullOrEmpty(t.ExePath)) AddItem(m, t.IsPinned ? "Unpin from dock" : "Pin to dock", () => TogglePin(t));
        if (wins.Count > 0)
            AddItem(m, wins.Count > 1 ? $"Close all {wins.Count} windows" : "Close window",
                () => { foreach (var h in wins) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); });
        OpenMenu(m, target);
    }

    void TogglePin(AppTile t)
    {
        if (t.IsPinned)
            _cfg.Pinned.RemoveAll(p => string.Equals(NormalizePath(p.Path), t.Key, StringComparison.OrdinalIgnoreCase));
        else
            _cfg.Pinned.Add(new PinnedApp { Path = t.ExePath });
        SaveConfig();
        RefreshWindows();
    }

    // ───────────────────────────── widgets ─────────────────────────────

    void UpdateClock(DateTime now)
    {
        string key = now.ToString("yyyyMMddHHmm", Inv);
        if (key == _lastClockKey) return;
        _lastClockKey = key;

        ClockDow.Text = now.ToString("dddd", Inv).ToUpperInvariant();
        ClockDate.Text = now.ToString("MMM d", Inv);
        if (_cfg.Use24HourClock)
        {
            ClockTime.Text = now.ToString("HH:mm", Inv);
            ClockAmPm.Visibility = Visibility.Collapsed;
        }
        else
        {
            ClockTime.Text = now.ToString("h:mm", Inv);
            ClockAmPm.Text = now.ToString("tt", Inv);
            ClockAmPm.Visibility = Visibility.Visible;
        }
        CalDow.Text = now.ToString("ddd", Inv).ToUpperInvariant();
        CalDay.Text = now.Day.ToString(Inv);
        if (_cfg.IsVisible("schedule") || _cfg.SmartAlerts) UpdateSchedule(now);
        UpdateAiWidget(now); // keeps the "resets in 2h 40m" countdown ticking
    }

    // The last ~90 s of CPU / RAM readings (one a second), so the Performance window's graphs start full.
    readonly Queue<(double Cpu, double Ram)> _statHist = new();
    long _statHistAt;

    void UpdateStats(bool uiVisible = true)
    {
        if (!uiVisible && !_cfg.SmartAlerts) return;
        if (uiVisible && !_cfg.IsVisible("system") && !_cfg.SmartAlerts) return;
        double cpu = _stats.Cpu();
        var (ram, used, total) = SystemStats.Memory();
        long tick = Environment.TickCount64;
        if (tick - _statHistAt > 3000) _statHist.Clear(); // a gap (the dock was hidden): the graph would lie
        _statHistAt = tick;
        _statHist.Enqueue((cpu, ram));
        while (_statHist.Count > 90) _statHist.Dequeue();
        if (uiVisible && _cfg.IsVisible("system"))
        {
            // Only touch the UI when a shown value really changes: every change redraws the dock.
            SetBar(CpuFill, cpu);
            SetText(CpuPct, $"{cpu:0}%");
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            SetText(CpuSub, up.TotalDays >= 1 ? $"up {(int)up.TotalDays}d {up.Hours}h" : $"up {up.Hours}h {up.Minutes}m");
            SetBar(RamFill, ram);
            SetText(RamPct, $"{ram:0}%");
            SetText(RamSub, $"{used:0.0}/{total:0} GB");
        }
        if (!_cfg.SmartAlerts) return;

        // alert only when it stays high: RAM for 12 s, CPU for 20 s
        var now = DateTime.Now;
        _ramHighSince = ram >= 90 ? _ramHighSince ?? now : null;
        _cpuHighSince = cpu >= 90 ? _cpuHighSince ?? now : null;
        if (now - _ramHighSince >= TimeSpan.FromSeconds(12) && now - _ramAlertAt > TimeSpan.FromMinutes(20))
        {
            _ramAlertAt = now;
            ShowToast($"Memory is {ram:0}% full", $"{used:0.0} of {total:0} GB in use · close something heavy?", "Manage", OpenTaskManager);
        }
        if (now - _cpuHighSince >= TimeSpan.FromSeconds(20) && now - _cpuAlertAt > TimeSpan.FromMinutes(20))
        {
            _cpuAlertAt = now;
            ShowToast($"CPU at {cpu:0}% for 20s", "Something is working hard in the background", "Manage", OpenTaskManager);
        }
    }

    /// <summary>
    /// Download and upload speed, once a second, only while the Network widget is on the dock or the Performance
    /// window is open (its Network tab draws the same readings).
    /// </summary>
    void UpdateNet()
    {
        if (!_cfg.IsVisible("network") && _perf == null) { NetSpeed.Pause(); return; }
        NetSpeed.Sample();
        if (!_cfg.IsVisible("network")) return;
        SetText(NetDown, NetSpeed.Format(NetSpeed.Down));
        SetText(NetUp, NetSpeed.Format(NetSpeed.Up));
    }

    /// <summary>
    /// Moves a meter to pct with a short glide. The glide runs at a capped frame rate and only for visible
    /// changes, because every frame redraws the dock.
    /// </summary>
    static void SetBar(Border fill, double pct)
    {
        double w = Math.Round(BarWidth * Math.Clamp(pct, 0, 100) / 100);
        var b = pct >= 90 ? Red : pct >= 70 ? Amber : Green;
        if (fill.Background != b) fill.Background = b;
        if (fill.Tag is double target && target == w) return;
        fill.Tag = w;

        double from = fill.ActualWidth;
        if (!fill.IsVisible || double.IsNaN(from) || Math.Abs(from - w) < 2)
        {
            fill.BeginAnimation(WidthProperty, null);
            fill.Width = w;
            return;
        }
        var glide = new System.Windows.Media.Animation.DoubleAnimation(from, w, TimeSpan.FromMilliseconds(350))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop,
        };
        System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(glide, 24);
        fill.Width = w; // final value stays after the glide ends
        fill.BeginAnimation(WidthProperty, glide);
    }

    static void SetText(TextBlock tb, string s)
    {
        if (!string.Equals(tb.Text, s, StringComparison.Ordinal)) tb.Text = s;
    }

    void UpdateBattery()
    {
        var (present, pct, charging) = SystemStats.Battery();
        _batteryPresent = present;
        BatteryTile.Visibility = present && _cfg.IsVisible("battery") ? Visibility.Visible : Visibility.Collapsed;
        if (!present) return;
        BatText.Text = pct.ToString(Inv);
        BatGlyph.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
        BatteryTile.Tag = charging ? $"Battery {pct}%  ·  charging" : $"Battery {pct}%";
        if (_cfg.SmartAlerts && !charging && pct <= 20 && DateTime.Now - _batAlertAt > TimeSpan.FromMinutes(30))
        {
            _batAlertAt = DateTime.Now;
            ShowToast($"Battery at {pct}%", "Plug in soon, or turn on battery saver", "Settings", () => Shell("ms-settings:batterysaver"));
        }
    }

    // ───────────────────────────── Now playing ─────────────────────────────

    MediaWatcher? _media;
    bool _mediaStarting;

    /// <summary>Created only when the widget is enabled, so it costs nothing when hidden.</summary>
    async Task StartMediaAsync()
    {
        if (_media != null || _mediaStarting || App.SnapshotPath != null) return;
        _mediaStarting = true;
        try
        {
            var m = new MediaWatcher();
            m.Changed += () => Dispatcher.BeginInvoke(UpdateMedia, DispatcherPriority.Background);
            await m.StartAsync();
            _media = m;
            UpdateMedia();
        }
        catch (Exception ex) { App.Log("media start: " + ex.Message); }
        finally { _mediaStarting = false; }
    }

    void UpdateMedia()
    {
        var m = _media;
        bool show = m != null && m.HasSession && _cfg.IsVisible("media");
        var vis = show ? Visibility.Visible : Visibility.Collapsed;
        if (MediaWidget.Visibility != vis) MediaWidget.Visibility = vis;
        if (!show) return;

        MediaTitle.Text = m!.Title.Length > 0 ? m.Title : m.AppName;
        MediaArtist.Text = m.Artist.Length > 0 ? m.Artist : m.AppName;
        if (m.Art != null)
        {
            var brush = new ImageBrush(m.Art) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            MediaArtBox.Background = brush;
            MediaArtGlyph.Visibility = Visibility.Collapsed;
        }
        else
        {
            MediaArtBox.Background = new SolidColorBrush(Color.FromArgb(0x1E, 255, 255, 255));
            MediaArtGlyph.Visibility = Visibility.Visible;
        }
        MediaPlayGlyph.Text = m.Playing ? "" : ""; // pause : play
        MediaPlay.Tag = m.Playing ? "Pause" : "Play";
        MediaPrev.Opacity = m.CanPrevious ? 1 : 0.35;
        MediaNext.Opacity = m.CanNext ? 1 : 0.35;
        MediaInfo.Tag = $"{m.Title}{(m.Artist.Length > 0 ? " · " + m.Artist : "")}  ·  {m.AppName}  ·  click to open";
        UpdateMediaProgress();
    }

    void UpdateMediaProgress()
    {
        if (_media == null || MediaWidget.Visibility != Visibility.Visible) return;
        double p = _media.Progress;
        var vis = p < 0 ? Visibility.Collapsed : Visibility.Visible;
        if (MediaBar.Visibility != vis) MediaBar.Visibility = vis;
        if (p >= 0)
        {
            double w = Math.Round(150 * p);
            if (MediaFill.Width != w) MediaFill.Width = w; // redraw only when the bar actually moves a pixel
        }
    }

    void MediaPlay_Click(object s, MouseButtonEventArgs e) => _media?.PlayPause();
    void MediaNext_Click(object s, MouseButtonEventArgs e) => _media?.Next();
    void MediaPrev_Click(object s, MouseButtonEventArgs e) => _media?.Previous();

    /// <summary>Brings the app that's playing to the front (e.g. Spotify, or the browser tab's window).</summary>
    void Media_Open(object s, MouseButtonEventArgs e)
    {
        TipPopup.IsOpen = false;
        if (_media == null) return;
        string id = _media.AppId;
        foreach (var t in _tiles)
        {
            if (t.Windows.Count == 0 || string.IsNullOrEmpty(t.ExePath)) continue;
            string exe = System.IO.Path.GetFileNameWithoutExtension(t.ExePath);
            if (id.Contains(exe, StringComparison.OrdinalIgnoreCase) ||
                (exe.Equals("firefox", StringComparison.OrdinalIgnoreCase) && id == "308046B0AF4A39CB"))
            {
                Native.Activate(t.Windows[0]);
                return;
            }
        }
    }

    // ───────────────────────────── Wi-Fi · Bluetooth · Volume ─────────────────────────────

    static readonly Brush DimGlyph = Frozen(0x6A, 0x6E, 0x75), BrightGlyph = Frozen(0xF4, 0xF5, 0xF6);
    string _netTip = "", _btTip = "", _volTip = "";
    NetStatus? _lastNet;
    bool? _lastBt;

    /// <summary>Volume every 2 s; network + Bluetooth every 10 s (and instantly when the network changes).</summary>
    void UpdateQuick(bool full)
    {
        if (!_cfg.IsVisible("quick")) return;
        if (full)
        {
            var net = Connectivity.Network();
            _lastNet = net;
            SetText(NetSpeedGlyph, net.Kind == NetKind.Ethernet ? "\uE839" : net.Kind == NetKind.Wifi ? "\uE701" : "\uEB5E");
            switch (net.Kind)
            {
                case NetKind.Wifi:
                    NetGlyph.Text = net.Signal < 0 || net.Signal >= 75 ? "" : net.Signal >= 50 ? "" : net.Signal >= 25 ? "" : "";
                    NetGlyph.Foreground = BrightGlyph;
                    _netTip = net.Name.Length > 0 ? $"Wi-Fi: {net.Name} ({net.Signal}%)" : "Wi-Fi connected";
                    break;
                case NetKind.Ethernet:
                    NetGlyph.Text = "";
                    NetGlyph.Foreground = BrightGlyph;
                    _netTip = "Ethernet connected";
                    break;
                default:
                    NetGlyph.Text = ""; // Wi-Fi with an ×
                    NetGlyph.Foreground = DimGlyph;
                    _netTip = net.WifiRadio switch
                    {
                        false => "Wi-Fi is off",
                        true => "Wi-Fi on · not connected",
                        _ => "Not connected",
                    };
                    break;
            }

            var bt = Connectivity.Bluetooth();
            _lastBt = bt;
            BtGlyph.Visibility = bt == null ? Visibility.Collapsed : Visibility.Visible;
            BtGlyph.Foreground = bt == true ? BrightGlyph : DimGlyph;
            _btTip = bt == null ? "" : bt == true ? "Bluetooth on" : "Bluetooth off";
        }

        var vol = Connectivity.Volume();
        if (vol is { } v)
        {
            VolGlyph.Visibility = Visibility.Visible;
            VolGlyph.Text = v.muted || v.pct == 0 ? "" : v.pct < 34 ? "" : v.pct < 67 ? "" : "";
            _volTip = v.muted ? "Muted" : $"Volume {v.pct}%";
        }
        else
        {
            VolGlyph.Visibility = Visibility.Collapsed;
            _volTip = "";
        }

        _lastVolume = vol;
        NetHit.Tag = $"{_netTip}  ·  click for Quick Settings";
        BtHit.Tag = _btTip.Length > 0 ? $"{_btTip}  ·  click for Quick Settings" : "Bluetooth";
        VolHit.Tag = _volTip.Length > 0 ? $"{_volTip}  ·  click for sliders, scroll to change" : "Volume";
        BriHit.Visibility = Brightness.Supported ? Visibility.Visible : Visibility.Collapsed;
        BriHit.Tag = Brightness.Current >= 0
            ? $"Brightness {Brightness.Current}%  ·  click for sliders, scroll to change"
            : "Brightness  ·  click for sliders, scroll to change";
    }

    (int pct, bool muted)? _lastVolume;
    DateTime _flyoutClosedAt;

    void Quick_Click(object s, MouseButtonEventArgs e)
    {
        TipPopup.IsOpen = false;
        Native.TapKeys(Native.VK_LWIN, (byte)'A'); // Windows Quick Settings: Wi-Fi, Bluetooth toggles…
    }

    void Quick_Wheel(object s, MouseWheelEventArgs e)
    {
        byte key = e.Delta > 0 ? (byte)0xAF /* VK_VOLUME_UP */ : (byte)0xAE /* VK_VOLUME_DOWN */;
        Native.TapKeys(key);
        e.Handled = true;
        Dispatcher.BeginInvoke(() => UpdateQuick(full: false), DispatcherPriority.Background);
    }

    void Bri_Wheel(object s, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (!Brightness.Supported) return;
        int now = Brightness.Current < 0 ? 50 : Brightness.Current;
        Brightness.Set(now + (e.Delta > 0 ? 5 : -5));
        UpdateQuick(full: false);
        if (SliderFlyout.IsOpen) SyncSliders();
    }

    // ── brightness / volume flyout ──

    async void Sliders_Click(object s, MouseButtonEventArgs e)
    {
        TipPopup.IsOpen = false;
        if (SliderFlyout.IsOpen) { SliderFlyout.IsOpen = false; return; }
        if ((DateTime.Now - _flyoutClosedAt).TotalMilliseconds < 300) return; // this click just closed it
        BriRow.Visibility = Brightness.Supported ? Visibility.Visible : Visibility.Collapsed;
        SyncSliders();
        SliderFlyout.IsOpen = true;
        OutsideClick.Watch(() => SliderFlyout.IsOpen = false, IsInFlyout);
        if (Brightness.Supported)
        {
            await Brightness.ReadAsync(); // pick up changes made with the monitor's own buttons
            SyncSliders();
        }
    }

    bool IsInFlyout(IntPtr root) =>
        SliderFlyout.Child != null && PresentationSource.FromVisual(SliderFlyout.Child) is HwndSource src && src.Handle == root;

    static readonly Brush TileOn = Frozen(0x2F, 0x6F, 0xEA), TileOff = Frozen(0x3A, 0x3C, 0x42);

    /// <summary>Brings the flyout up to date: the two levels, mute, and what the Wi-Fi and Bluetooth tiles say.</summary>
    void SyncSliders()
    {
        if (Brightness.Current >= 0) { BriBar.Value = Brightness.Current; BriValue.Text = $"{Brightness.Current}%"; }
        var v = Connectivity.Volume();
        if (v is { } vol)
        {
            VolBar.Value = vol.pct;
            VolBar.Muted = vol.muted;
            VolValue.Text = vol.muted ? "Muted" : $"{vol.pct}%";
            FlyVolGlyph.Text = VolGlyph.Text;
            MuteButton.ToolTip = vol.muted ? "Unmute" : "Mute";
        }
        else { VolValue.Text = "No speakers"; VolBar.Value = 0; }

        if (_lastNet is { } net)
        {
            bool on = net.Kind != NetKind.None;
            WifiDot.Background = on ? TileOn : TileOff;
            WifiTileGlyph.Text = net.Kind == NetKind.Ethernet ? "\uE839" : on ? "\uE701" : "\uEB5E";
            WifiSub.Text = net.Kind switch
            {
                NetKind.Wifi => net.Name.Length > 0 ? net.Name : "Connected",
                NetKind.Ethernet => "Using a cable",
                _ => net.WifiRadio == false ? "Off" : "Not connected",
            };
        }
        BtDot.Background = _lastBt == true ? TileOn : TileOff;
        BtSub.Text = _lastBt switch { true => "On", false => "Off", _ => "Not available" };
    }

    void Mute_Click(object s, MouseButtonEventArgs e)
    {
        Connectivity.ToggleMute();
        UpdateQuick(full: false);
        SyncSliders();
    }

    void FlyoutLink_Click(object s, MouseButtonEventArgs e)
    {
        SliderFlyout.IsOpen = false;
        if (((FrameworkElement)s).Tag is string target)
        {
            if (target == "quick") Native.TapKeys(Native.VK_LWIN, (byte)'A');
            else if (target == "output") Native.TapKeys(Native.VK_LWIN, 0x11 /* Ctrl */, (byte)'V'); // Windows' sound output picker
            else Shell(target);
        }
    }

    void SliderFlyout_Closed(object? s, EventArgs e)
    {
        _flyoutClosedAt = DateTime.Now;
        OutsideClick.Stop();
    }

    void Quick_RightClick(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TipPopup.IsOpen = false;
        var m = new ContextMenu();
        AddItem(m, "Wi-Fi networks…", () => Shell("ms-availablenetworks:"));
        AddItem(m, "Bluetooth & devices", () => Shell("ms-settings:bluetooth"));
        AddItem(m, "Sound settings", () => Shell("ms-settings:sound"));
        AddItem(m, "Volume mixer", () => Shell("ms-settings:apps-volume"));
        AddItem(m, "Network & internet", () => Shell("ms-settings:network"));
        OpenMenu(m, (FrameworkElement)s);
    }

    void UpdateSchedule(DateTime now)
    {
        var next = NextEvent(now);
        if (next is null)
        {
            EvTitle.Text = "Nothing scheduled";
            EvSub.Text = "Click to add events";
            return;
        }
        var (ev, when) = next.Value;
        var span = when - now;
        string time = FormatTime(when);
        string rel = span.TotalMinutes <= 0 ? "now"
            : span.TotalMinutes < 60 ? $"in {(int)Math.Ceiling(span.TotalMinutes)}m"
            : span.TotalHours < 24 ? $"in {(int)span.TotalHours}h {span.Minutes}m"
            : when.ToString("ddd", Inv);
        EvTitle.Text = ev.Title;
        EvSub.Text = $"{time} · {rel}";

        if (_cfg.SmartAlerts && span.TotalMinutes > 0 && span.TotalMinutes <= 10)
        {
            string key = ev.Title + when.ToString("o", Inv);
            if (key != _eventAlertKey)
            {
                _eventAlertKey = key;
                ShowToast($"{ev.Title} in {(int)Math.Ceiling(span.TotalMinutes)} min", $"Starts at {time}", "Got it", () => { });
            }
        }
    }

    (EventItem ev, DateTime when)? NextEvent(DateTime now)
    {
        (EventItem, DateTime)? best = null;
        var from = now.AddMinutes(-10); // keep showing an event for 10 min after it starts
        foreach (var ev in _cfg.Events)
        {
            if (string.IsNullOrWhiteSpace(ev.Title) || !DateTime.TryParse(ev.Time, Inv, DateTimeStyles.None, out var tparsed)) continue;
            var tod = tparsed.TimeOfDay;
            DateTime? when = null;
            if (!string.IsNullOrWhiteSpace(ev.Date))
            {
                if (DateTime.TryParse(ev.Date, Inv, DateTimeStyles.None, out var d) && d.Date + tod > from) when = d.Date + tod;
            }
            else
            {
                for (int i = 0; i < 8 && when == null; i++)
                {
                    var day = now.Date.AddDays(i);
                    if (day + tod > from && DayMatches(ev.Days, day.DayOfWeek)) when = day + tod;
                }
            }
            if (when is { } w && (best == null || w < best.Value.Item2)) best = (ev, w);
        }
        return best;
    }

    static bool DayMatches(List<string>? days, DayOfWeek dow)
    {
        if (days == null || days.Count == 0) return true;
        string abbr = dow.ToString()[..3];
        bool weekend = dow is DayOfWeek.Saturday or DayOfWeek.Sunday;
        foreach (var d in days)
        {
            var s = d.Trim();
            if (s.Equals("weekdays", StringComparison.OrdinalIgnoreCase) && !weekend) return true;
            if (s.Equals("weekends", StringComparison.OrdinalIgnoreCase) && weekend) return true;
            if (s.Length >= 3 && s[..3].Equals(abbr, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    string FormatTime(DateTime t) => _cfg.Use24HourClock ? t.ToString("HH:mm", Inv) : t.ToString("h:mm tt", Inv);

    async Task UpdateWeatherAsync()
    {
        if (App.NoNetwork) return;
        if (_cfg.Latitude is not double lat || _cfg.Longitude is not double lon)
        {
            WeatherPanel.Visibility = Visibility.Collapsed;
            return;
        }
        _weather ??= new Weather();
        var r = await _weather.FetchAsync(lat, lon, _cfg.TemperatureUnit);
        if (r is { } w)
        {
            WeatherIcon.Text = w.glyph;
            WeatherTemp.Text = w.temp;
            WeatherPanel.Visibility = Visibility.Visible;
        }
    }

    void UpdateChevron()
    {
        if (TaskbarHider.IsHidden)
        {
            ChevronGlyph.Text = TaskbarHider.Peeking ? "" : "";
            Chevron.Tag = TaskbarHider.Peeking ? "Hide tray icons" : "Tray icons (apps running in the background)";
        }
        else
        {
            ChevronGlyph.Text = "";
            Chevron.Tag = "NovaBar menu";
        }
    }

    // ───────────────────────────── clicks ─────────────────────────────

    void Launcher_Click(object s, MouseButtonEventArgs e) { TipPopup.IsOpen = false; Native.TapKeys(Native.VK_LWIN); }
    // ── the Performance window (click the CPU / RAM widget) ──
    PerfWindow? _perf;

    void Sys_Click(object s, MouseButtonEventArgs e) => TogglePerf();
    void Net_Click(object s, MouseButtonEventArgs e) => TogglePerf(network: true);

    void TogglePerf(bool network = false)
    {
        if (_perf != null) { _perf.Close(); return; }
        TipPopup.IsOpen = false;
        HidePreview();
        var perf = _perf = new PerfWindow { OpenTaskManager = OpenTaskManager };
        if (Environment.TickCount64 - _statHistAt <= 3000)
            perf.Seed(_statHist.Select(h => h.Cpu).ToList(), _statHist.Select(h => h.Ram).ToList());
        Action close = () => perf.Close();
        perf.Closed += (_, _) =>
        {
            OutsideClick.Stop(close);
            if (_perf == perf) _perf = null;
            Native.TrimMemory();
        };
        if (network) { perf.ShowNetwork(); UpdateNet(); }
        var from = network ? NetWidget : SysWidget;
        var p = from.PointToScreen(new Point(from.ActualWidth / 2, 0));
        double top = DockRectDip?.Top ?? p.Y / _dpi;
        perf.ShowAbove(p.X / _dpi, top);
        OutsideClick.Watch(close); // a click anywhere else closes it (clicking the widget again toggles it)
    }

    /// <summary>Dev aid (--perf-snapshot): the Performance window after a few live readings, as an image.</summary>
    void SavePerfSnapshot()
    {
        var perf = new PerfWindow();
        perf.ShowAbove(SystemParameters.PrimaryScreenWidth / 2, SystemParameters.WorkArea.Bottom);
        perf.DebugTab(1);
        var shots = 0;
        var speed = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; // the Network tab's graphs
        speed.Tick += (_, _) => NetSpeed.Sample();
        speed.Start();
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        t.Tick += (_, _) =>
        {
            perf.UpdateLayout();
            double scale = 1.25;
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(perf.ActualWidth * scale), (int)(perf.ActualHeight * scale),
                96 * scale, 96 * scale, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen()) dc.DrawRectangle(perf.Background, null, new Rect(0, 0, perf.ActualWidth, perf.ActualHeight));
            rtb.Render(bg);
            rtb.Render(perf);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            // heaviest, background, network, then suggestions (apps need a few seconds of readings before they're suggested)
            string path = shots == 3 ? App.SnapshotPath! : System.IO.Path.ChangeExtension(App.SnapshotPath!, $".{(shots == 0 ? "heaviest" : shots == 1 ? "background" : "network")}.png");
            using (var fs = File.Create(path)) enc.Save(fs);
            shots++;
            if (shots == 1) perf.DebugTab(2);
            else if (shots == 2) perf.DebugTab(4);
            else if (shots == 3) perf.DebugTab(0);
            else { t.Stop(); speed.Stop(); perf.Close(); ((App)Application.Current).Quit(); }
        };
        t.Start();
    }
    void Event_Click(object s, MouseButtonEventArgs e) => OpenSettings();
    void Battery_Click(object s, MouseButtonEventArgs e) => Shell("ms-settings:batterysaver");
    void Clock_Click(object s, MouseButtonEventArgs e) { TipPopup.IsOpen = false; Native.TapKeys(Native.VK_LWIN, (byte)'N'); }

    void Chevron_Click(object s, MouseButtonEventArgs e)
    {
        TipPopup.IsOpen = false;
        if (!TaskbarHider.IsHidden) { ShowMainMenu((FrameworkElement)s); return; }
        if (TaskbarHider.Peeking) EndTrayPeek();
        else
        {
            _peekReturnTo = TaskbarHider.IsShellUi(Native.GetForegroundWindow()) ? IntPtr.Zero : Native.GetForegroundWindow();
            _peekFlyoutSeen = false;
            TaskbarHider.OpenTray();
            _peekStarted = DateTime.Now;
            _peekTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => CheckTrayPeek(), Dispatcher);
            _peekTimer.Start();
        }
        UpdateChevron();
    }

    DispatcherTimer? _peekTimer;
    DateTime _peekStarted;
    IntPtr _peekReturnTo;
    bool _peekFlyoutSeen;

    /// <summary>Hides the taskbar again once the tray flyout / tray menu is closed, or focus moved to another app.</summary>
    void CheckTrayPeek()
    {
        if (!TaskbarHider.Peeking) { _peekTimer?.Stop(); return; }
        if (TaskbarHider.TrayFlyoutOpen()) { _peekFlyoutSeen = true; return; }
        var fg = Native.GetForegroundWindow();
        bool waitedLongEnough = (DateTime.Now - _peekStarted).TotalMilliseconds > 1500;
        if (!TaskbarHider.IsShellUi(fg) && waitedLongEnough) EndTrayPeek();
        // flyout closed (Esc, or an icon was clicked) and only the bare taskbar still has focus
        else if (TaskbarHider.IsTaskbar(fg) && (_peekFlyoutSeen || (DateTime.Now - _peekStarted).TotalSeconds > 8)) EndTrayPeek();
    }

    void EndTrayPeek()
    {
        _peekTimer?.Stop();
        bool shellHadFocus = TaskbarHider.IsShellUi(Native.GetForegroundWindow());
        TaskbarHider.EndPeek();
        if (shellHadFocus && _peekReturnTo != IntPtr.Zero && Native.IsWindow(_peekReturnTo))
        {
            // after the flyout's Esc has been processed, give the keyboard back to the app you were in
            var back = _peekReturnTo;
            Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(120);
                if (TaskbarHider.IsShellUi(Native.GetForegroundWindow()) || TaskbarHider.IsTaskbar(Native.GetForegroundWindow()))
                    Native.Activate(back);
            });
        }
        UpdateChevron();
    }

    void Menu_Click(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowMainMenu((FrameworkElement)s);
    }

    /// <summary>The NovaBar menu, above <paramref name="target"/> on the dock, or at the mouse (tray icon) when null.</summary>
    void ShowMainMenu(FrameworkElement? target)
    {
        TipPopup.IsOpen = false;
        var m = new ContextMenu();
        AddItem(m, "Customize dock…", OpenSettings);
        m.Items.Add(new Separator());
        AddCheck(m, "Hide Windows taskbar", _cfg.HideWindowsTaskbar, v => { _cfg.HideWindowsTaskbar = v; ApplyShellMode(); });
        AddCheck(m, "Blur (translucent)", _cfg.Blur, v => { _cfg.Blur = v; ApplyAppearance(); });
        AddCheck(m, "Start with Windows", Autostart.IsEnabled, Autostart.Set, save: false);
        AddCheck(m, "Little wizard on the dock", _cfg.PetEnabled, SetPetEnabled, save: false);
        AddCheck(m, "The sister on the dock", _cfg.PetGirl, on => SetPetOn(DockPet.Girl.Id, on), save: false);
        AddCheck(m, "The brother on the dock", _cfg.PetBoy, on => SetPetOn(DockPet.Boy.Id, on), save: false);
        AddCheck(m, "Claude on the dock", _cfg.PetClaude, on => SetPetOn(DockPet.Claude.Id, on), save: false);
        AddCheck(m, "Pet cage", _cfg.PetCage, SetCageOn, save: false);
        m.Items.Add(new Separator());
        AddItem(m, "Tidy desktop icons", () => ShowToast(DesktopOrganizer.Tidy(_cfg.DesktopRightSide), "Grouped by kind of app. Undo puts every icon back.", "Undo", () => ShowToast(DesktopOrganizer.Undo(), "", null, null)));
        if (DesktopOrganizer.CanUndo) AddItem(m, "Undo desktop tidy", () => ShowToast(DesktopOrganizer.Undo(), "", null, null));
        AddItem(m, "Task Manager", OpenTaskManager);
        AddItem(m, "Exit NovaBar", () => ((App)Application.Current).Quit());
        OpenMenu(m, target);
    }

    static void AddItem(ContextMenu m, string header, Action a)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => a();
        m.Items.Add(mi);
    }

    void AddCheck(ContextMenu m, string header, bool value, Action<bool> set, bool save = true)
    {
        var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = value };
        mi.Click += (_, _) => { set(mi.IsChecked); if (save) SaveConfig(); };
        m.Items.Add(mi);
    }

    void OpenMenu(ContextMenu m, FrameworkElement? target)
    {
        HidePreview();
        TipPopup.IsOpen = false;
        SliderFlyout.IsOpen = false;
        if (target != null)
        {
            m.PlacementTarget = target;
            m.Placement = PlacementMode.Top;
            m.VerticalOffset = -8;
        }
        else
        {
            // from the tray icon: open at the mouse (WPF keeps it on screen, flipping above if needed)
            Native.GetCursorPos(out var pt);
            m.Placement = PlacementMode.AbsolutePoint;
            m.HorizontalOffset = pt.X / _dpi;
            m.VerticalOffset = pt.Y / _dpi;
        }
        Action close = () => m.IsOpen = false;
        m.Closed += (_, _) => OutsideClick.Stop(close);
        m.IsOpen = true;
        OutsideClick.Watch(close); // close when clicking in any other app
    }

    // ───────────────────────────── tooltip & toast ─────────────────────────────
    // (only app icons show a tooltip on hover; the widgets don't react until clicked)

    // ── live window previews (hover a running app) ──
    PreviewWindow? _preview;
    DispatcherTimer? _previewDelay;
    (AppTile tile, FrameworkElement el)? _hover;

    void App_Enter(object s, MouseEventArgs e)
    {
        if (s is not FrameworkElement fe || fe.DataContext is not AppTile t) return;
        if (_dragging) return;
        bool running = t.Windows.Any(Native.IsWindow);
        if (!running) { ShowTip(fe, t.Name); return; }
        _hover = (t, fe);
        // already showing previews for a neighbour: switch at once, like the taskbar
        if (_preview?.IsShowing == true) { ShowPreview(t, fe); return; }
        ShowTip(fe, t.Windows.Count > 1 ? $"{t.Name}  ·  {t.Windows.Count} windows" : t.Name);
        _previewDelay ??= new DispatcherTimer(TimeSpan.FromMilliseconds(450), DispatcherPriority.Normal, (_, _) =>
        {
            _previewDelay!.Stop();
            if (_hover is { } h && h.el.IsMouseOver && !_dragging) ShowPreview(h.tile, h.el);
        }, Dispatcher);
        _previewDelay.Stop();
        _previewDelay.Start();
    }

    void App_Leave(object s, MouseEventArgs e)
    {
        TipPopup.IsOpen = false;
        _previewDelay?.Stop();
        _hover = null;
        _preview?.ScheduleHide(); // grace period to move the mouse up into the preview
    }

    void ShowPreview(AppTile t, FrameworkElement anchor)
    {
        var wins = t.Windows.Where(h => Native.IsWindow(h) && Native.IsWindowVisible(h)).ToList();
        if (wins.Count == 0) { HidePreview(); return; }
        TipPopup.IsOpen = false;
        SliderFlyout.IsOpen = false;
        _preview ??= new PreviewWindow
        {
            ActivateWindow = h => { Native.Activate(h); ScheduleRefresh(); },
            FrontWindow = () => _lastFg,
        };
        if (_preview.IsShowing && _preview.Tile == t) { _preview.CancelHide(); return; }
        _preview.ShowFor(t, wins, anchor);
    }

    void HidePreview()
    {
        _previewDelay?.Stop();
        _preview?.HidePreview();
    }

    void ShowTip(FrameworkElement target, string text)
    {
        TipText.Text = text;
        TipPopup.PlacementTarget = target;
        TipPopup.IsOpen = false;
        TipPopup.IsOpen = true;
    }

    void ShowToast(string title, string sub, string? actionText, Action? action)
    {
        if (_fsHidden) return;
        ToastTitle.Text = title;
        ToastSub.Text = sub;
        ToastAction.Visibility = actionText == null ? Visibility.Collapsed : Visibility.Visible;
        ToastActionText.Text = actionText ?? "";
        _toastAction = action;
        ToastPopup.IsOpen = false;
        ToastPopup.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    void ToastAction_Click(object s, MouseButtonEventArgs e)
    {
        ToastPopup.IsOpen = false;
        _toastAction?.Invoke();
    }

    void ToastClose_Click(object s, MouseButtonEventArgs e) => ToastPopup.IsOpen = false;

    // ───────────────────────────── helpers ─────────────────────────────

    void OpenTaskManager() => Shell("taskmgr.exe");

    void OpenConfig()
    {
        SaveConfig();
        try { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Config.FilePath}\"") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { App.Log(ex.Message); }
    }

    void ReloadConfig()
    {
        _settings?.Close();
        _cfg = Config.Load();
        _cfgStamp = ConfigStamp();
        ApplyAll();
    }

    // ── API used by the Customize window ──

    ScreenMirror? _mirror;
    /// <summary>Screen mirroring to a phone. Created the first time Customize shows it; idle (no server,
    /// no capture) until you press Start.</summary>
    internal ScreenMirror Mirror => _mirror ??= new ScreenMirror(this);
    internal bool SettingsOpen => _settings != null;
    PhoneReceiver? _receiver;
    /// <summary>Android phone → this PC, through Windows' Wireless Display app. Idle until you press Start.</summary>
    internal PhoneReceiver Receiver => _receiver ??= new PhoneReceiver(this);
    internal void ShowMirrorToast(string title, string sub) => ShowToast(title, sub, null, null);

    public void OpenSettings()
    {
        TipPopup.IsOpen = false;
        if (_settings != null)
        {
            if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
            _settings.Activate();
            return;
        }
        _settings = new SettingsWindow(this);
        _settings.Closed += (_, _) =>
        {
            _settings = null;
            SaveConfig();
            // give back the memory the settings window used
            Dispatcher.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle);
        };
        _settings.Show();
        _settings.Activate();
    }

    /// <summary>Re-applies everything after a settings change and saves (debounced).</summary>
    // ── desktop drawer ──
    DrawerWindow? _drawer;
    // remembered on disk too, so a crash can't leave your desktop icons switched off for good
    static readonly string IconsMarker = System.IO.Path.Combine(Config.Dir, "desktop-icons-hidden.txt");
    bool _iconsHiddenByUs = File.Exists(IconsMarker);

    /// <summary>Shows/hides the side drawer and Explorer's desktop icons to match the settings.</summary>
    public void ApplyDrawer()
    {
        bool on = _cfg.DrawerEnabled && App.SnapshotPath == null;
        if (on)
        {
            if (_drawer == null) { _drawer = new DrawerWindow(this); _drawer.Start(); }
            else { _drawer.ApplyAppearance(); _drawer.Relayout(); }
        }
        else if (_drawer != null) { _drawer.Close(animate: false); _drawer.Close(); _drawer = null; }

        bool hideIcons = on && _cfg.DrawerHideDesktopIcons;
        if (hideIcons && DesktopIconsSwitch.Visible) { DesktopIconsSwitch.Set(false); MarkIconsHidden(true); }
        else if (!hideIcons && _iconsHiddenByUs) { DesktopIconsSwitch.Set(true); MarkIconsHidden(false); }
        _drawer?.WatchNewItems(hideIcons); // name new desktop items (Explorer's own name box is hidden with the icons)
    }

    // ───────────────────────────── the little wizard ─────────────────────────────

    DockPet? _pet, _girl, _boy, _claude; // the wizard, the two kids and Claude

    IEnumerable<DockPet> Pets => new[] { _pet, _girl, _boy, _claude }.OfType<DockPet>();

    /// <summary>The dock's rounded bar on screen, in DIPs; null while the dock is hidden (full-screen app, screen off).</summary>
    public Rect? DockRectDip
    {
        get
        {
            if (_hwnd == IntPtr.Zero || _fsHidden || _idle || !Native.IsWindowVisible(_hwnd) || Dock.ActualWidth <= 0) return null;
            Native.GetWindowRect(_hwnd, out var win);
            var r = Dock.TransformToAncestor(this).TransformBounds(new Rect(0, 0, Dock.ActualWidth, Dock.ActualHeight));
            return new Rect(win.Left / _dpi + r.Left, win.Top / _dpi + r.Top, r.Width, r.Height);
        }
    }

    public void ApplyPet()
    {
        bool can = App.SnapshotPath == null && _hwnd != IntPtr.Zero;
        if (!_cfg.PetKids) { _cfg.PetGirl = _cfg.PetBoy = false; _cfg.PetKids = true; } // the old both-kids switch was off
        bool trim = false;
        // each pet on its own switch; the kids find each other whenever both are out
        void Apply(ref DockPet? pet, bool on, DockPet.Skin look)
        {
            if (on && pet == null)
            {
                pet = new DockPet(this, look);
                var sib = look == DockPet.Girl ? _boy : look == DockPet.Boy ? _girl : null;
                if (sib != null) { pet.Sibling = sib; sib.Sibling = pet; }
                pet.Start();
            }
            else if (!on && pet != null) { pet.Close(); pet = null; trim = true; }
        }
        Apply(ref _pet, can && _cfg.PetEnabled, DockPet.Wizard);
        Apply(ref _girl, can && _cfg.PetGirl, DockPet.Girl);
        Apply(ref _boy, can && _cfg.PetBoy, DockPet.Boy);
        Apply(ref _claude, can && _cfg.PetClaude, DockPet.Claude);
        if (trim) Native.TrimMemory();
    }

    // ───────────────────────────── file converter ─────────────────────────────

    MiddleDoubleClick? _wheelWatch;
    bool _findingFile;

    internal bool FileConverterOn => _cfg.FileConverter;

    /// <summary>Watches for a mouse-wheel double-click on files only while the converter is switched on.</summary>
    public void ApplyFileConverter()
    {
        if (!_convertHooked)
        {
            _convertHooked = true;
            FileConverter.Replaced += (from, to) => Dispatcher.BeginInvoke(() => CarryOverDrawerPlace(from, to));
        }
        bool on = _cfg.FileConverter && App.SnapshotPath == null && _hwnd != IntPtr.Zero;
        if (on && _wheelWatch == null)
            _wheelWatch = new MiddleDoubleClick((x, y) => Dispatcher.BeginInvoke(() => OnWheelDoubleClick(x, y)));
        else if (!on && _wheelWatch != null)
        {
            _wheelWatch.Dispose();
            _wheelWatch = null;
        }
    }

    bool _convertHooked;

    /// <summary>A converted file keeps the drawer group you put the original in, and its place in your favorites.</summary>
    void CarryOverDrawerPlace(string from, string to)
    {
        bool changed = false;
        foreach (var kv in _cfg.DrawerGroupOf.Where(kv => string.Equals(kv.Key, from, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _cfg.DrawerGroupOf[to] = kv.Value; // the original's entry is tidied away once it's gone
            changed = true;
        }
        int fav = _cfg.DrawerFavorites.FindIndex(f => string.Equals(f, from, StringComparison.OrdinalIgnoreCase));
        if (fav >= 0) { _cfg.DrawerFavorites[fav] = to; changed = true; }
        if (changed) SaveConfig();
    }

    async void OnWheelDoubleClick(int x, int y)
    {
        if (_findingFile || !_cfg.FileConverter) return;
        _findingFile = true;
        try
        {
            if (await ShellFileAt.FindAsync(x, y) is { } path && _cfg.FileConverter) ConvertWheel.Open(path);
        }
        finally { _findingFile = false; }
    }

    // ───────────────────────────── desktop clock ─────────────────────────────

    DesktopClock? _deskClock;

    public void ApplyDesktopClock()
    {
        bool on = _cfg.DesktopClock && App.SnapshotPath == null && _hwnd != IntPtr.Zero;
        if (on && _deskClock == null) { _deskClock = new DesktopClock(this); _deskClock.Start(); }
        else if (!on && _deskClock != null) { _deskClock.Close(); _deskClock = null; Native.TrimMemory(); }
        else _deskClock?.ApplySettings();
    }

    public void SetPetEnabled(bool on)
    {
        _cfg.PetEnabled = on;
        ApplyPet();
        SaveConfig();
        _settings?.RefreshPetToggle();
    }

    /// <summary>Turns one pet on or off: "wizard", "girl", "boy" or "claude".</summary>
    public void SetPetOn(string id, bool on)
    {
        if (id == DockPet.Girl.Id) _cfg.PetGirl = on;
        else if (id == DockPet.Boy.Id) _cfg.PetBoy = on;
        else if (id == DockPet.Claude.Id) _cfg.PetClaude = on;
        else _cfg.PetEnabled = on;
        ApplyPet();
        SaveConfig();
        _settings?.RefreshPetToggle();
    }

    /// <summary>The pets' cage on or off (Customize → Behavior, the dock's menu, the cage's own menu).</summary>
    public void SetCageOn(bool on)
    {
        _cfg.PetCage = on;
        if (!on) _cfg.PetCagedWho = ""; // nobody stays locked in a cage that isn't there
        DockPet.SetCage(on);
        SaveConfig();
        _settings?.RefreshPetToggle();
    }

    /// <summary>The cage's "hide": the wizard, the kids, Claude and the cage all go.</summary>
    public void HidePets()
    {
        _cfg.PetEnabled = _cfg.PetGirl = _cfg.PetBoy = _cfg.PetClaude = false;
        ApplyPet();
        SaveConfig();
        _settings?.RefreshPetToggle();
    }

    /// <summary>On exit: put Explorer's desktop icons back if the drawer hid them.</summary>
    void RestoreDesktopIcons()
    {
        if (_iconsHiddenByUs) { DesktopIconsSwitch.Set(true); MarkIconsHidden(false); }
    }

    void MarkIconsHidden(bool hidden)
    {
        _iconsHiddenByUs = hidden;
        try { if (hidden) { Directory.CreateDirectory(Config.Dir); File.WriteAllText(IconsMarker, "1"); } else File.Delete(IconsMarker); } catch { }
    }

    public void ApplyDesktopAutoTidy() =>
        DesktopOrganizer.SetAutoTidy(_cfg.DesktopAutoTidy && App.SnapshotPath == null, () => _cfg.DesktopRightSide);

    public void ApplyAll(bool shell = false)
    {
        ApplyLayout();
        ApplyAppearance();
        if (_hwnd != IntPtr.Zero) { ApplyDrawer(); ApplyPet(); ApplyDesktopClock(); ApplyFileConverter(); }
        if (shell) ApplyShellMode();
        RefreshWindows();
        _lastClockKey = "";
        UpdateClock(DateTime.Now);
        _ = UpdateWeatherAsync();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SettingsChanged(bool shell = false)
    {
        if (shell) ApplyShellMode();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void SaveConfig()
    {
        _cfg.Save();
        _cfgStamp = ConfigStamp();
    }

    void CheckConfigFile()
    {
        if (_settings != null) return;
        var stamp = ConfigStamp();
        if (stamp != _cfgStamp) ReloadConfig(); // edited in Notepad → apply live
    }

    static DateTime ConfigStamp()
    {
        try { return File.GetLastWriteTimeUtc(Config.FilePath); } catch { return default; }
    }

    static void Shell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { App.Log(ex.Message); }
    }

    static Brush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}

/// <summary>
/// Starts NovaBar the moment you sign in, using a per-user Task Scheduler logon task (no admin needed).
/// The usual "Run" registry key is started by Explorer in a queue after every other startup app, which on a PC
/// with Steam / Epic / Teams etc. means the Windows taskbar stays visible for half a minute. The Run key is only
/// used as a fallback if the task can't be created.
/// </summary>
internal static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string TaskName = "NovaBar";
    public const string Arg = "--autostart";
    static bool? _taskExists;

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("NovaBar") != null || TaskExists();
        }
    }

    public static void Set(bool on) => Set(on, null);

    public static void Set(bool on, string? exe)
    {
        exe ??= Environment.ProcessPath!;
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on && CreateTask(exe)) k.DeleteValue("NovaBar", false);
        else if (on) k.SetValue("NovaBar", $"\"{exe}\" {Arg}");
        else
        {
            k.DeleteValue("NovaBar", false);
            if (TaskExists()) Schtasks($"/delete /tn \"{TaskName}\" /f");
            _taskExists = false;
        }
    }

    static bool TaskExists() => _taskExists ??= Schtasks($"/query /tn \"{TaskName}\"") == 0;

    static bool CreateTask(string exe)
    {
        string user = System.Security.SecurityElement.Escape($"{Environment.UserDomainName}\\{Environment.UserName}");
        string cmd = System.Security.SecurityElement.Escape(exe);
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Starts the NovaBar dock when you sign in.</Description></RegistrationInfo>
              <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId></LogonTrigger></Triggers>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{cmd}</Command><Arguments>{Arg}</Arguments></Exec></Actions>
            </Task>
            """;
        string file = Path.Combine(Path.GetTempPath(), "NovaBar-task.xml");
        try
        {
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            bool ok = Schtasks($"/create /tn \"{TaskName}\" /xml \"{file}\" /f") == 0;
            _taskExists = ok ? true : null;
            if (!ok) App.Log("autostart: couldn't create the logon task, using the Run key");
            return ok;
        }
        catch (Exception ex) { App.Log("autostart: " + ex.Message); return false; }
        finally { try { File.Delete(file); } catch { } }
    }

    static int Schtasks(string args)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return -1; }
            return p.ExitCode;
        }
        catch { return -1; }
    }
}
