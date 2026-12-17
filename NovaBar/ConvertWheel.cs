using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace NovaBar;

/// <summary>
/// The convert wheel: pops up where you double-clicked the mouse wheel on a file, with one slice per type it can
/// become. Point at a slice (or roll the mouse wheel) to see what you'll get, click it to convert. While it works the
/// middle shows progress and Cancel; then a ✓ (or what went wrong) and it fades away by itself.
/// Esc, a right-click or a click anywhere else closes it without changing anything.
/// </summary>
internal sealed class ConvertWheel : Window
{
    const double Box = 300, C = Box / 2, Outer = 138, Inner = 64, Hub = 60;

    static readonly Brush SliceBg = Frozen(Color.FromArgb(0xF2, 0x1E, 0x1E, 0x23)), SliceLine = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
        SliceHot = Frozen(Color.FromRgb(0x3B, 0x82, 0xF6)), HubBg = Frozen(Color.FromArgb(0xFA, 0x15, 0x15, 0x19)),
        Text = Frozen(Colors.White), Dim = Frozen(Color.FromArgb(0xA8, 0xFF, 0xFF, 0xFF)), Faint = Frozen(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)),
        Good = Frozen(Color.FromRgb(0x34, 0xD3, 0x99)), Bad = Frozen(Color.FromRgb(0xF8, 0x71, 0x71)), Track = Frozen(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>The wheel on screen, if any (one at a time).</summary>
    public static ConvertWheel? Current { get; private set; }

    enum State { Picking, Working, Finished }
    State _state = State.Picking;

    readonly string? _path;
    readonly ConvertTarget[] _targets;
    readonly List<Path> _slices = new();
    readonly Canvas _canvas = new() { Width = Box, Height = Box };
    readonly Grid _ring = new() { Width = Box, Height = Box };
    readonly StackPanel _hub = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = Hub * 2 - 16 };
    readonly Border _caption = new()
    {
        Background = SliceBg, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 8, 14, 9), BorderBrush = SliceLine, BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), MaxWidth = 330,
    };
    readonly TextBlock _capTitle = new() { FontSize = 12.5, Foreground = Text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontWeight = FontWeights.SemiBold };
    readonly TextBlock _capSub = new() { FontSize = 11, Foreground = Dim, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock _cancel = new() { FontSize = 11.5, Foreground = SliceHot, Text = "Cancel", Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed, TextDecorations = TextDecorations.Underline };
    readonly Path _progress = new() { Stroke = SliceHot, StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Visibility = Visibility.Collapsed };
    readonly Ellipse _track = new() { Width = (Hub - 3) * 2, Height = (Hub - 3) * 2, /* stroke centred on the arc's radius, Hub - 5 */ Stroke = Track, StrokeThickness = 4, Visibility = Visibility.Collapsed };
    readonly Action? _onClosed;
    int _hot = -1;
    CancellationTokenSource? _cts;
    DispatcherTimer? _closeTimer;

    ConvertWheel(string? path, ConvertTarget[] targets, Action? onClosed)
    {
        _path = path;
        _targets = targets;
        _onClosed = onClosed;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        UseLayoutRounding = true;

        // a fixed width, so the ring doesn't slide sideways when the caption's text changes
        var root = new StackPanel { Width = targets.Length > 0 ? 340 : 270 };
        _ring.Children.Add(_canvas);
        if (targets.Length > 0)
        {
            _ring.Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 3, Opacity = 0.45, Color = Colors.Black, RenderingBias = RenderingBias.Performance };
            BuildSlices();
        }
        // the hub (and, while converting, a progress ring around it)
        var hubDisc = new Ellipse { Width = Hub * 2, Height = Hub * 2, Fill = HubBg, Stroke = SliceLine, StrokeThickness = 1 };
        if (targets.Length == 0) hubDisc.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.45, RenderingBias = RenderingBias.Performance };
        _ring.Children.Add(Center(hubDisc));
        _ring.Children.Add(Center(_track));
        _ring.Children.Add(new Canvas { Width = Box, Height = Box, IsHitTestVisible = false, Children = { _progress } }); // over the hub disc
        _ring.Children.Add(_hub);
        if (targets.Length == 0) { _ring.Width = _ring.Height = Hub * 2 + 40; _canvas.Width = _canvas.Height = 0; }
        root.Children.Add(_ring);

        var cap = new StackPanel();
        cap.Children.Add(_capTitle);
        cap.Children.Add(_capSub);
        cap.Children.Add(_cancel);
        _caption.Child = cap;
        root.Children.Add(_caption);
        Content = root;

        _cancel.MouseLeftButtonUp += (_, e) => { e.Handled = true; _cts?.Cancel(); _cancel.Text = "Stopping…"; };
        PreviewKeyDown += OnKey;
        MouseWheel += (_, e) => { if (_state == State.Picking && _targets.Length > 0) Hot(_hot < 0 ? 0 : (_hot + (e.Delta < 0 ? 1 : -1) + _targets.Length) % _targets.Length); };
        MouseRightButtonUp += (_, e) => { e.Handled = true; if (_state != State.Working) Close(); };
        MouseLeftButtonUp += (_, _) => { if (_state == State.Finished) Close(); };
        Closed += (_, _) =>
        {
            OutsideClick.Stop(_outside);
            _closeTimer?.Stop();
            if (Current == this) Current = null;
            _onClosed?.Invoke();
        };
        _outside = () => { if (_state != State.Working) Close(); else OutsideClick.Watch(_outside!); /* keep watching while it works */ };
    }

    readonly Action _outside;

    static FrameworkElement Center(FrameworkElement e)
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }

    // ───────────────────────────── opening ─────────────────────────────

    /// <summary>Opens the wheel for <paramref name="path"/>, centred on the mouse pointer.</summary>
    public static void Open(string path, Action? onClosed = null)
    {
        if (Current is { _state: State.Working } busy)
        {
            busy.Flash();
            onClosed?.Invoke();
            return;
        }
        Current?.Close();
        var targets = FileConverter.TargetsFor(path, out string why);
        if (targets == null || targets.Length == 0)
        {
            Say(System.IO.Path.GetFileName(path), why.Length > 0 ? why : "There's nothing to convert this into.", onClosed);
            return;
        }
        var w = new ConvertWheel(path, targets, onClosed);
        w.ShowHub(path);
        w.Caption("Pick a type to convert to", "It replaces the file; the original goes to the Recycle Bin.");
        w.ShowAtPointer();
    }

    /// <summary>A small note at the pointer (a file that can't be converted), gone after a moment.</summary>
    static void Say(string title, string text, Action? onClosed)
    {
        Current?.Close();
        var w = new ConvertWheel(null, [], onClosed) { _state = State.Finished };
        w.HubGlyph("", Faint, "");
        w.Caption(title, text);
        w.ShowAtPointer();
        w.CloseAfter(TimeSpan.FromSeconds(3.5));
    }

    void ShowAtPointer()
    {
        Current = this;
        Native.GetCursorPos(out var pt);
        Opacity = 0;
        Left = -10000; Top = -10000;
        Show();
        UpdateLayout();
        double scale = PresentationSource.FromVisual(this)?.CompositionTarget.TransformToDevice.M11 ?? 1;
        // centre the ring (not the whole window) on the pointer, kept inside the screen it's on
        double ringCenterY = _ring.ActualHeight / 2;
        var work = WorkAreaAt(pt.X, pt.Y, scale);
        Left = Math.Clamp(pt.X / scale - ActualWidth / 2, work.Left + 4, Math.Max(work.Left + 4, work.Right - ActualWidth - 4));
        Top = Math.Clamp(pt.Y / scale - ringCenterY, work.Top + 4, Math.Max(work.Top + 4, work.Bottom - ActualHeight - 4));
        var grow = new ScaleTransform(0.86, 0.86, ActualWidth / 2, ringCenterY);
        ((FrameworkElement)Content).RenderTransform = grow;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(150);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.86, 1, d) { EasingFunction = ease });
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.86, 1, d) { EasingFunction = ease });
        Activate();
        Focus();
        OutsideClick.Watch(_outside, h => h == new WindowInteropHelper(this).Handle);
    }

    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public Native.RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Native.POINT pt, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);

    static Rect WorkAreaAt(int x, int y, double scale)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        var mon = MonitorFromPoint(new Native.POINT { X = x, Y = y }, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref info)) return SystemParameters.WorkArea;
        var r = info.rcWork;
        return new Rect(r.Left / scale, r.Top / scale, (r.Right - r.Left) / scale, (r.Bottom - r.Top) / scale);
    }

    // ───────────────────────────── the ring ─────────────────────────────

    void BuildSlices()
    {
        int n = _targets.Length;
        double step = 360.0 / n, gap = 1.4;
        for (int i = 0; i < n; i++)
        {
            double a0 = -90 - step / 2 + i * step + gap / 2, a1 = a0 + step - gap;
            var slice = new Path { Data = Sector(a0, a1), Fill = SliceBg, Stroke = SliceLine, StrokeThickness = 1, Cursor = Cursors.Hand };
            int index = i;
            slice.MouseEnter += (_, _) => { if (_state == State.Picking) Hot(index); };
            slice.MouseLeftButtonUp += (_, e) => { e.Handled = true; Pick(index); };
            slice.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; Pick(index); } };
            _canvas.Children.Add(slice);
            _slices.Add(slice);

            double mid = (a0 + a1) / 2 * Math.PI / 180, rad = (Outer + Inner) / 2;
            var label = new StackPanel { Width = 86, IsHitTestVisible = false };
            label.Children.Add(new TextBlock { Text = _targets[i].Label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Text, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            label.Children.Add(new TextBlock { Text = _targets[i].Sub, FontSize = 10.5, Foreground = Dim, TextAlignment = TextAlignment.Center });
            label.Measure(new Size(86, double.PositiveInfinity));
            Canvas.SetLeft(label, C + rad * Math.Cos(mid) - 43);
            Canvas.SetTop(label, C + rad * Math.Sin(mid) - label.DesiredSize.Height / 2);
            _canvas.Children.Add(label);
        }
    }

    static Geometry Sector(double a0, double a1)
    {
        static Point P(double r, double deg) => new(C + r * Math.Cos(deg * Math.PI / 180), C + r * Math.Sin(deg * Math.PI / 180));
        bool large = a1 - a0 > 180;
        var fig = new PathFigure { StartPoint = P(Outer, a0), IsClosed = true };
        fig.Segments.Add(new ArcSegment(P(Outer, a1), new Size(Outer, Outer), 0, large, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(P(Inner, a1), true));
        fig.Segments.Add(new ArcSegment(P(Inner, a0), new Size(Inner, Inner), 0, large, SweepDirection.Counterclockwise, true));
        var g = new PathGeometry { Figures = { fig } };
        g.Freeze();
        return g;
    }

    void Hot(int i)
    {
        if (_hot == i) return;
        if (_hot >= 0) _slices[_hot].Fill = SliceBg;
        _hot = i;
        _slices[i].Fill = SliceHot;
        if (_path == null) return;
        var t = _targets[i];
        string from = System.IO.Path.GetFileName(_path), to = System.IO.Path.GetFileNameWithoutExtension(_path) + t.Ext;
        Caption($"{from}  →  {to}", FileConverter.NoteFor(_path, t) is { } note ? note + " The original goes to the Recycle Bin." : "The original goes to the Recycle Bin.");
    }

    void OnKey(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_state == State.Working) { _cts?.Cancel(); _cancel.Text = "Stopping…"; }
            else Close();
            return;
        }
        if (_state != State.Picking || _targets.Length == 0) return;
        int n = _targets.Length;
        if (e.Key is Key.Right or Key.Down or Key.Tab) { Hot(_hot < 0 ? 0 : (_hot + 1) % n); e.Handled = true; }
        else if (e.Key is Key.Left or Key.Up) { Hot(_hot < 0 ? n - 1 : (_hot - 1 + n) % n); e.Handled = true; }
        else if (e.Key is Key.Enter or Key.Space && _hot >= 0) { Pick(_hot); e.Handled = true; }
    }

    // ───────────────────────────── converting ─────────────────────────────

    async void Pick(int i)
    {
        if (_state != State.Picking || _path == null) return;
        Hot(i);
        _state = State.Working;
        var target = _targets[i];
        for (int k = 0; k < _slices.Count; k++)
        {
            _slices[k].Cursor = null;
            _slices[k].Opacity = k == i ? 1 : 0.35;
        }
        _cts = new CancellationTokenSource();
        Caption($"Converting to {target.Label}…", System.IO.Path.GetFileName(_path));
        _cancel.Visibility = Visibility.Visible;
        HubText("Converting", "");
        StartSpinner();
        var progress = new Progress<double>(SetProgress);
        var result = await FileConverter.ConvertAsync(_path, target, progress, _cts.Token);
        _cts.Dispose();
        _cts = null;
        if (!IsLoaded) return;
        _state = State.Finished;
        _cancel.Visibility = Visibility.Collapsed;
        StopSpinner();
        _ring.Children.Remove(_canvas); // the slices go; the result stays in the middle
        _ring.Effect = null;
        HubGlyph(result.Ok ? "" : "", result.Ok ? Good : Bad, result.Ok ? "Done" : "Not changed");
        Caption(result.Title, result.Detail);
        _caption.BorderBrush = result.Ok ? SliceLine : Bad;
        CloseAfter(TimeSpan.FromSeconds(result.Ok ? 3 : 7));
    }

    /// <summary>NovaBar is exiting: stop a conversion in progress (Office or ffmpeg is ended) and close.</summary>
    public void Abandon()
    {
        _cts?.Cancel();
        Close();
    }

    /// <summary>Someone tried to open another wheel meanwhile: a little nudge says this one's still busy.</summary>
    void Flash()
    {
        var shake = new TranslateTransform();
        _caption.RenderTransform = shake;
        shake.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(300),
            KeyFrames = { new LinearDoubleKeyFrame(-6, KeyTime.FromPercent(0.2)), new LinearDoubleKeyFrame(6, KeyTime.FromPercent(0.5)), new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)) },
        });
    }

    bool _determinate;
    readonly RotateTransform _spin = new(0, C, C);

    void StartSpinner()
    {
        _track.Visibility = _progress.Visibility = Visibility.Visible;
        _progress.Data = Arc(0, 0.28);
        _progress.RenderTransform = _spin;
        _spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    void StopSpinner()
    {
        _spin.BeginAnimation(RotateTransform.AngleProperty, null);
        _track.Visibility = _progress.Visibility = Visibility.Collapsed;
    }

    void SetProgress(double p)
    {
        if (_state != State.Working) return;
        if (!_determinate)
        {
            _determinate = true;
            _spin.BeginAnimation(RotateTransform.AngleProperty, null);
            _spin.Angle = 0;
        }
        _progress.Data = Arc(0, Math.Max(0.01, p));
        HubText($"{p * 100:0}%", "converting");
    }

    /// <summary>A part of the ring around the hub, from <paramref name="start"/> to <paramref name="end"/> (0–1, from the top).</summary>
    static Geometry Arc(double start, double end)
    {
        double r = Hub - 5;
        static Point P(double r, double f) => new(C + r * Math.Cos((f * 360 - 90) * Math.PI / 180), C + r * Math.Sin((f * 360 - 90) * Math.PI / 180));
        if (end - start >= 0.999) return new EllipseGeometry(new Point(C, C), r, r);
        var fig = new PathFigure { StartPoint = P(r, start) };
        fig.Segments.Add(new ArcSegment(P(r, end), new Size(r, r), 0, end - start > 0.5, SweepDirection.Clockwise, true));
        var g = new PathGeometry { Figures = { fig } };
        g.Freeze();
        return g;
    }

    // ───────────────────────────── the middle and the caption ─────────────────────────────

    void ShowHub(string path)
    {
        _hub.Children.Clear();
        _hub.Children.Add(new TextBlock { Text = "Convert", FontSize = 10.5, Foreground = Faint, HorizontalAlignment = HorizontalAlignment.Center });
        if (ShellIcons.Get(path, 32) is { } icon)
            _hub.Children.Add(new Image { Source = icon, Width = 32, Height = 32, Margin = new Thickness(0, 3, 0, 3) });
        _hub.Children.Add(new TextBlock
        {
            Text = System.IO.Path.GetFileName(path), FontSize = 11, Foreground = Text, TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Hub * 2 - 20, ToolTip = path,
        });
    }

    void HubText(string big, string small)
    {
        _hub.Children.Clear();
        _hub.Children.Add(new TextBlock { Text = big, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center });
        if (small.Length > 0) _hub.Children.Add(new TextBlock { Text = small, FontSize = 10.5, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center });
    }

    void HubGlyph(string glyph, Brush tone, string text)
    {
        _hub.Children.Clear();
        _hub.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 30, Foreground = tone, HorizontalAlignment = HorizontalAlignment.Center });
        if (text.Length > 0) _hub.Children.Add(new TextBlock { Text = text, FontSize = 11, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
    }

    void Caption(string title, string sub)
    {
        _capTitle.Text = title;
        _capSub.Text = sub;
        _capSub.Visibility = sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void CloseAfter(TimeSpan delay)
    {
        _closeTimer?.Stop();
        _closeTimer = new DispatcherTimer { Interval = delay };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (IsMouseOver) { _closeTimer.Interval = TimeSpan.FromSeconds(1); _closeTimer.Start(); return; } // still being read
            var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        };
        _closeTimer.Start();
    }
}
