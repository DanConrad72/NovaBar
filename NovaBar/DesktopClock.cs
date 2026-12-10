using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// A big clock (time, and the date underneath) drawn on the desktop: over the wallpaper, under every window,
/// and click-through, so it never gets in the way of the desktop itself.
///
/// Cheap: it redraws once a minute (once a second only if you turn seconds on), sleeps while the screen is
/// off, and keeps its place in the window stack with a couple of cheap calls when the active window changes.
/// </summary>
internal sealed class DesktopClock : Window
{
    readonly MainWindow _main;
    readonly StackPanel _panel = new() { Margin = new Thickness(40, 20, 40, 30) };
    // "big time" style
    readonly TextBlock _time = new() { Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _date = new() { Foreground = Brushes.White, Opacity = 0.92, HorizontalAlignment = HorizontalAlignment.Center };
    // "weekday" style: SATURDAY / 28 MARCH, 2020. / - 10:23 PM -, each line in widely spaced capitals
    readonly StackPanel _dayRow = Spaced(), _dateRow = Spaced(), _timeRow = Spaced();
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    IntPtr _hwnd;
    string _shown = "";
    bool _paused;

    Config C => _main.Cfg;
    bool WeekdayStyle => C.DesktopClockStyle != "time";

    static StackPanel Spaced() => new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };

    public DesktopClock(MainWindow main)
    {
        _main = main;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "NovaBar desktop clock";

        // every digit the same width, so the clock doesn't shuffle sideways as the minutes change
        System.Windows.Documents.Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        // a soft shadow keeps white text readable on bright or busy wallpapers (drawn only when the text changes)
        _panel.Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 2, Direction = 270, Opacity = 0.45, Color = Colors.Black };
        Content = _panel;

        _timer.Tick += (_, _) => { Update(); ScheduleNext(); };
        SizeChanged += (_, _) => Reposition();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            // tool window (no taskbar / Alt+Tab), never activated, and click-through
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | 0x08000000 /* NOACTIVATE */ | 0x20 /* TRANSPARENT */));
        };
        ApplySettings();
    }

    public void Start()
    {
        Show();
        KeepOnDesktop();
        ScheduleNext();
    }

    /// <summary>The font: yours from Customize if you picked one, else a thin font that ships with Windows.</summary>
    FontFamily Font() => new(string.IsNullOrWhiteSpace(C.DesktopClockFont)
        ? (WeekdayStyle ? "Bahnschrift, Segoe UI Variable Display, Segoe UI" : "Segoe UI Variable Display, Segoe UI")
        : C.DesktopClockFont.Trim() + ", Segoe UI");

    /// <summary>Style, font, size, seconds and 12/24-hour changed in Customize.</summary>
    public void ApplySettings()
    {
        double size = Math.Clamp(C.DesktopClockSize, 60, 400);
        var font = Font();
        _panel.Children.Clear();
        if (WeekdayStyle)
        {
            _panel.Children.Add(_dayRow);
            _panel.Children.Add(_dateRow);
            _panel.Children.Add(_timeRow);
            _dateRow.Margin = new Thickness(0, size * 0.05, 0, 0);
            _timeRow.Margin = new Thickness(0, size * 0.06, 0, 0);
            foreach (var row in new[] { _dayRow, _dateRow, _timeRow }) row.Tag = null; // rebuild with the new font/size
        }
        else
        {
            _time.FontFamily = _date.FontFamily = font;
            _time.FontWeight = FontWeights.Light;   // thin, lock-screen style digits
            _date.FontWeight = FontWeights.Normal;
            _time.FontSize = size;
            _time.Margin = new Thickness(0, 0, 0, -size * 0.12); // pull the date up under the digits
            _date.FontSize = Math.Max(14, size * 0.14);
            _panel.Children.Add(_time);
            _panel.Children.Add(_date);
        }
        _shown = "";
        Update();
        Reposition();
        if (IsVisible) ScheduleNext();
    }

    /// <summary>Screen off / locked: no ticking at all.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused) _timer.Stop();
        else { Update(); ScheduleNext(); }
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }

    void Update()
    {
        var now = DateTime.Now;
        bool secs = C.DesktopClockSeconds;
        if (WeekdayStyle)
        {
            string clock = now.ToString(C.Use24HourClock ? (secs ? "HH:mm:ss" : "HH:mm") : (secs ? "h:mm:ss tt" : "h:mm tt"));
            string day = now.ToString("dddd").ToUpperInvariant(), date = now.ToString("d MMMM, yyyy.").ToUpperInvariant(), time = "- " + clock + " -";
            if (day + date + time == _shown) return; // nothing changed: nothing is redrawn
            _shown = day + date + time;
            double size = Math.Clamp(C.DesktopClockSize, 60, 400);
            var font = Font();
            // the weekday huge and airy; the date and time small, also spaced out
            SetSpaced(_dayRow, day, font, size * 0.40, 0.55, FontWeights.Light, 1);
            SetSpaced(_dateRow, date, font, Math.Max(12, size * 0.075), 0.2, FontWeights.Normal, 0.95);
            SetSpaced(_timeRow, time, font, Math.Max(12, size * 0.07), 0.22, FontWeights.Normal, 0.95);
            return;
        }
        string fmt = C.Use24HourClock ? (secs ? "HH:mm:ss" : "HH:mm") : (secs ? "h:mm:ss" : "h:mm");
        string t = now.ToString(fmt), d = now.ToString("dddd, MMMM d");
        if (t + d == _shown) return;
        _shown = t + d;
        _time.Text = t;
        _date.Text = d;
    }

    /// <summary>
    /// Writes <paramref name="text"/> letter by letter with extra space between the letters (WPF text has no
    /// letter-spacing setting). Only rebuilt when the text actually changes.
    /// </summary>
    static void SetSpaced(StackPanel row, string text, FontFamily font, double fontSize, double spacingEm, FontWeight weight, double opacity)
    {
        if (row.Tag as string == text) return;
        row.Tag = text;
        row.Children.Clear();
        double gap = fontSize * spacingEm;
        for (int i = 0; i < text.Length; i++)
            row.Children.Add(new TextBlock
            {
                Text = text[i].ToString(), FontFamily = font, FontSize = fontSize, FontWeight = weight, Foreground = Brushes.White, Opacity = opacity,
                Margin = new Thickness(0, 0, i == text.Length - 1 ? 0 : gap, 0), // no space after the last letter, so it stays centred
            });
    }

    /// <summary>Wakes up right as the next minute (or second) starts, so the clock flips on time.</summary>
    void ScheduleNext()
    {
        if (_paused) return;
        var now = DateTime.Now;
        double ms = C.DesktopClockSeconds ? 1000 - now.Millisecond : (60 - now.Second) * 1000 - now.Millisecond;
        _timer.Interval = TimeSpan.FromMilliseconds(ms + 15);
        _timer.Start();
    }

    /// <summary>Places the clock on the primary screen: top centre, centre, top-left or top-right.</summary>
    public void Reposition()
    {
        if (ActualWidth <= 0) return;
        double sw = SystemParameters.PrimaryScreenWidth, sh = SystemParameters.PrimaryScreenHeight;
        const double edge = 40;
        (Left, Top) = C.DesktopClockPosition switch
        {
            "center" => ((sw - ActualWidth) / 2, (sh - ActualHeight) / 2 - sh * 0.06),
            "topleft" => (edge, edge),
            "topright" => (sw - ActualWidth - edge - 30, edge), // clear of the drawer tab on the right edge
            _ => ((sw - ActualWidth) / 2, sh * 0.08),
        };
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// Keeps the clock directly above the desktop (the window that holds the icons and wallpaper) and below
    /// every other window. Called when the active window changes, so "Show desktop" and clicking the desktop
    /// can't bury it, and it never ends up floating over your apps.
    /// </summary>
    public void KeepOnDesktop()
    {
        if (_hwnd == IntPtr.Zero) return;
        var desk = DesktopHost();
        if (desk == IntPtr.Zero) return;
        // the window right above the desktop, skipping ourselves
        var above = Native.GetWindow(desk, 3 /* GW_HWNDPREV */);
        while (above == _hwnd) above = Native.GetWindow(above, 3);
        if (Native.GetWindow(_hwnd, 2 /* GW_HWNDNEXT */) == desk) return; // already in place: nothing to do
        SetWindowPos(_hwnd, above == IntPtr.Zero ? IntPtr.Zero /* HWND_TOP */ : above, 0, 0, 0, 0,
            0x0001 /* NOSIZE */ | 0x0002 /* NOMOVE */ | 0x0010 /* NOACTIVATE */);
    }

    /// <summary>The top-level window holding the desktop icons: Progman, or a WorkerW on older Windows 10/11 builds.</summary>
    static IntPtr DesktopHost()
    {
        var progman = Native.FindWindow("Progman", null);
        if (Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return progman;
        IntPtr w = IntPtr.Zero;
        while ((w = Native.FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
            if (Native.FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) return w;
        return progman;
    }
}
