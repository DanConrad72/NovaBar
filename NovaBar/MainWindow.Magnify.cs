using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NovaBar;

/// <summary>
/// Dock magnification: the app icon under the mouse grows smoothly (its neighbours a little less) and the dock
/// widens with it, like a Mac dock. Icons grow upward out of the dock into a strip of transparent room above it,
/// so the dock's height (and the screen space it reserves) never changes. Only the app icons react: the widgets
/// keep their size. Runs a per-frame animation only while icons are changing size.
///
/// Smoothness: each icon follows its target size on a critically damped spring (it starts and stops gently and
/// glides as the cursor moves, with no jumps); the window is always as wide as the dock at its widest, so only the
/// dock inside it changes; and the cursor is mapped onto the apps at rest, so the icons can't chase themselves.
/// </summary>
public partial class MainWindow
{
    const double SlotW = 59;          // an app tile (54) plus its margins (2.5 each side), unscaled
    const double TileH = 54;
    const double MagnifyReach = 2;    // the swell fades out this many icons away from the cursor

    const double SpringRate = 20;     // how stiff the spring is: bigger = snappier (about 0.25 s to settle at 20)

    readonly Dictionary<FrameworkElement, double> _magScale = new(); // item container → its current size
    readonly Dictionary<FrameworkElement, double> _magVel = new();   // item container → how fast its size is changing
    double _magX = double.NaN;        // the cursor along the apps at rest size (NaN: not over them)
    bool _magRunning, _magWasHeld;
    TimeSpan _magLastFrame;
    Native.POINT _magCursor;          // where the real cursor was at the last mouse move we acted on
    double _headroom;                 // transparent room above the dock for grown icons (DIPs)
    int _frostL = int.MinValue, _frostR; // the frosted glass's last left/right edge while icons resize

    /// <summary>
    /// Makes room above the dock for grown icons: an empty top row inside the dock's (scaled) root, so the icons
    /// aren't clipped by its size transform. <see cref="_headroom"/> is that room in window DIPs.
    /// </summary>
    void ApplyHeadroom()
    {
        double room = _cfg.MagnifyApps ? Math.Ceiling(TileH * (_cfg.MagnifySize - 1)) : 0;
        HeadroomRow.Height = new GridLength(room);
        _headroom = room * _cfg.Scale;
    }

    void HookMagnify()
    {
        Bar.MouseMove += (_, e) => TrackMagnify(e);
        Bar.MouseLeave += (_, _) => { if (!_magHeld) SetMagnifyX(double.NaN); };
        Root.SizeChanged += (_, _) => FitDockWidth();
    }

    /// <summary>
    /// With magnification on, the window is always as wide as the dock at its widest (the dock centred inside it,
    /// the extra room transparent and click-through), so growing icons never resize or move the window itself:
    /// resizing and re-centring a window every frame is what makes a dock judder.
    /// </summary>
    void FitDockWidth()
    {
        if (!_cfg.MagnifyApps)
        {
            if (SizeToContent != SizeToContent.WidthAndHeight) { SizeToContent = SizeToContent.WidthAndHeight; ClearValue(WidthProperty); }
            return;
        }
        if (_magScale.Count > 0) return; // measured at rest only
        double w = Math.Ceiling(Root.DesiredSize.Width + MagnifyExtraWidth());
        if (Root.DesiredSize.Width <= 0 || SizeToContent == SizeToContent.Height && Math.Abs(Width - w) < 0.5) return;
        SizeToContent = SizeToContent.Height;
        Width = w;
    }

    /// <summary>The most the grown icons can add to the dock's width, in window DIPs.</summary>
    double MagnifyExtraWidth() =>
        Math.Min(AppsList.Items.Count + 1, 2 * MagnifyReach) * (_cfg.MagnifySize - 1) * SlotW * _cfg.Scale + 4;

    // pressing an app holds the icons still until the button is released (or a drag starts): if they kept
    // resizing, the app under the cursor would slide away and the press would turn into a drag
    bool _magHeld => _dragEl != null && !_dragging && Mouse.LeftButton == MouseButtonState.Pressed;

    void TrackMagnify(MouseEventArgs e)
    {
        if (!_cfg.MagnifyApps || _dragging) { SetMagnifyX(double.NaN); return; }
        if (_magHeld) return;
        // WPF also reports a "move" when the dock shifts under a cursor that stayed put: the icons growing would
        // then steer themselves. Only a real move of the mouse counts.
        Native.GetCursorPos(out var cur);
        if (cur.X == _magCursor.X && cur.Y == _magCursor.Y && !double.IsNaN(_magX)) return;
        _magCursor = cur;
        SetMagnifyX(MagnifyXAt(e.GetPosition(AppsList)));
    }

    /// <summary>
    /// Where a point over the apps (in the apps' own coordinates, as laid out now) falls along the apps at rest
    /// size; NaN when it isn't over them. The dock grows evenly about its centre, so the apps at rest start half
    /// of everything the grown icons add to the right of where they start now: this mapping doesn't depend on how
    /// far the icons have grown, so they can't chase themselves.
    /// </summary>
    double MagnifyXAt(Point p)
    {
        // grown icons stick up out of the dock, so "over the apps" includes the room above them
        if (p.Y < -TileH * (_cfg.MagnifySize - 1) - 2 || p.Y > AppsList.ActualHeight + 6) return double.NaN;
        if (p.X < 0 || p.X > AppsList.ActualWidth) return double.NaN;
        double extra = 0;
        int n = 0;
        for (int i = 0; i < AppsList.Items.Count; i++)
            if (AppsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c && c.ActualWidth > 0) { extra += c.ActualWidth - SlotW; n++; }
        if (n == 0) return double.NaN;
        return Math.Clamp(p.X - extra / 2, 0, SlotW * n - 0.01);
    }

    void SetMagnifyX(double x)
    {
        if (double.IsNaN(x) && double.IsNaN(_magX)) return;
        // pixel rounding as the dock reflows moves the mapped spot by about a pixel either way: ignore that much
        if (!double.IsNaN(x) && Math.Abs(x - _magX) < 2) return;
        _magX = x;
        if (double.IsNaN(x)) _magCursor = default;
        if (_magRunning) return;
        _magRunning = true;
        _magLastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += MagnifyFrame;
    }

    /// <summary>Turns magnification off at once (settings changed, a drag started, the dock was hidden).</summary>
    void ResetMagnify()
    {
        _magX = double.NaN;
        _magCursor = default;
        foreach (var c in _magScale.Keys.ToList()) SetTileScale(c, 1);
        _magScale.Clear();
        _magVel.Clear();
        if (_magRunning) StopMagnifyFrames();
        if (TipPopup.IsOpen) NudgeTip();
    }

    void StopMagnifyFrames()
    {
        CompositionTarget.Rendering -= MagnifyFrame;
        _magRunning = false;
        _frostL = int.MinValue;
        // the frosted glass back to the dock's exact edges once the icons are still
        Dispatcher.BeginInvoke(UpdateFrost, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void MagnifyFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _magLastFrame) return; // Rendering can fire more than once per frame
        double dt = _magLastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _magLastFrame).TotalSeconds, 0.001, 0.05);
        _magLastFrame = now;
        if (_magHeld) { _magWasHeld = true; return; } // frozen while an app is pressed
        if (_magWasHeld)
        {
            _magWasHeld = false;
            if (!Bar.IsMouseOver) _magX = double.NaN; // released off the dock
        }
        bool settling = false;

        for (int i = 0; i < AppsList.Items.Count; i++)
        {
            if (AppsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            double target = MagnifyTarget(i);
            double cur = _magScale.TryGetValue(c, out var v) ? v : 1;
            double vel = _magVel.TryGetValue(c, out var u) ? u : 0;
            if (cur == target && vel == 0) continue;
            // critically damped spring, in small steps so it stays stable when a frame runs long
            double x = cur;
            for (double left = dt; left > 1e-6; left -= 1 / 240.0)
            {
                double h = Math.Min(left, 1 / 240.0);
                vel += (SpringRate * SpringRate * (target - x) - 2 * SpringRate * vel) * h;
                x += vel * h;
            }
            if (Math.Abs(target - x) < 0.002 && Math.Abs(vel) < 0.02) { x = target; vel = 0; }
            else settling = true;
            _magVel[c] = vel;
            if (x != cur) SetTileScale(c, x);
        }

        UpdateLayout();
        // an app opened while the icons were grown: widen the window if the dock is close to filling it
        if (_cfg.MagnifyApps && Root.DesiredSize.Width >= ActualWidth - 1)
        {
            SizeToContent = SizeToContent.Height;
            Width = Math.Ceiling(ActualWidth + 2 * SlotW * _cfg.Scale);
        }
        UpdateFrost(); // the frosted glass under the dock follows its width
        if (TipPopup.IsOpen) NudgeTip(); // keep the app's name above it as it grows

        if (settling) return;
        StopMagnifyFrames();
        if (double.IsNaN(_magX))
        {
            _magScale.Clear(); // all back to rest; forget containers that may since be gone
            _magVel.Clear();
            FitDockWidth();
        }
    }

    /// <summary>
    /// While icons resize, the frosted glass (a separate window) can show a frame before or after the dock does:
    /// keep it to what both frames cover, so it never peeks out past the dock's edge.
    /// </summary>
    (int l, int r) ClipFrost(int l, int r)
    {
        if (!_magRunning) { _frostL = int.MinValue; return (l, r); }
        if (_frostL == int.MinValue) { _frostL = l; _frostR = r; return (l, r); }
        var clipped = (Math.Max(l, _frostL), Math.Min(r, _frostR));
        _frostL = l; _frostR = r;
        return clipped;
    }

    /// <summary>The size app <paramref name="i"/> is heading for: biggest under the cursor, easing off over the next icons.</summary>
    double MagnifyTarget(int i)
    {
        if (double.IsNaN(_magX)) return 1;
        double d = Math.Abs(_magX - SlotW * (i + 0.5)) / SlotW;
        return d < MagnifyReach ? 1 + (_cfg.MagnifySize - 1) * Math.Cos(d / MagnifyReach * Math.PI / 2) : 1;
    }

    /// <summary>Dev aid (--snapshot): the icons at full size for the mouse at <paramref name="x"/>, without animating.</summary>
    void MagnifyNow(double x)
    {
        _magX = x;
        for (int i = 0; i < AppsList.Items.Count; i++)
            if (AppsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c) SetTileScale(c, MagnifyTarget(i));
    }

    /// <summary>
    /// Dev aid (--snapshot): plays the mouse sweeping across the apps, then resting still on one (WPF reports
    /// "moves" as the dock shifts under it: the icons must still come to rest), then leaving the dock, through the
    /// real animation, and writes the frame timing and how often the window resized to <paramref name="path"/>.
    /// </summary>
    void BenchMagnify(string path, Action done)
    {
        var frames = new List<double>();
        int resizes = 0, restFrames = 0;
        double restMin = double.MaxValue, restMax = double.MinValue;
        TimeSpan start = TimeSpan.Zero, last = TimeSpan.Zero;
        SizeChangedEventHandler onSize = (_, _) => resizes++;
        SizeChanged += onSize;
        int n = AppsList.Items.Count;
        // a cursor held still at 70% across the second-to-last app, in screen terms
        Point still = AppsList.PointToScreen(new Point(SlotW * (Math.Max(0, n - 2) + 0.7), AppsList.ActualHeight / 2));
        EventHandler? tick = null;
        tick = (_, e) =>
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (t == last) return;
            if (start == TimeSpan.Zero) start = t; else frames.Add((t - last).TotalMilliseconds);
            last = t;
            double sec = (t - start).TotalSeconds;
            if (sec < 1.5) SetMagnifyX(SlotW * n * sec / 1.5);
            else if (sec < 3)
            {
                // the mapping alone, without the real-cursor check: it must hold steady as the dock moves
                double x = MagnifyXAt(AppsList.PointFromScreen(still));
                SetMagnifyX(x);
                if (sec > 2.2) { restMin = Math.Min(restMin, x); restMax = Math.Max(restMax, x); if (_magRunning) restFrames++; }
            }
            else if (sec < 3.1) SetMagnifyX(double.NaN);
            else if (!_magRunning || sec > 6)
            {
                CompositionTarget.Rendering -= tick;
                SizeChanged -= onSize;
                frames.Sort();
                File.WriteAllText(path,
                    $"frames {frames.Count}  avg {frames.Average():0.0} ms  median {frames[frames.Count / 2]:0.0}  " +
                    $"p95 {frames[(int)(frames.Count * 0.95)]:0.0}  max {frames[^1]:0.0}  over 25ms {frames.Count(f => f > 25)}\n" +
                    $"window resizes {resizes}  settled {(!_magRunning)}\n" +
                    $"cursor held still: mapped x {restMin:0.00}..{restMax:0.00}, frames still animating after 0.7 s {restFrames}\n");
                done();
            }
        };
        CompositionTarget.Rendering += tick;
    }

    /// <summary>Grows one app: its slot widens (the dock widens with it) and the tile scales up from its bottom edge.</summary>
    void SetTileScale(FrameworkElement container, double s)
    {
        _magScale[container] = s;
        container.Width = s == 1 ? double.NaN : SlotW * s;
        if (VisualTreeHelper.GetChildrenCount(container) == 0 || VisualTreeHelper.GetChild(container, 0) is not FrameworkElement tile) return;
        if (tile.RenderTransform is not ScaleTransform st || st.IsFrozen)
        {
            st = new ScaleTransform();
            tile.RenderTransform = st;
            tile.RenderTransformOrigin = new Point(0.5, 1);
        }
        st.ScaleX = st.ScaleY = s;
    }

    // a custom-placed popup recomputes its position when an offset changes
    void NudgeTip() => TipPopup.HorizontalOffset = TipPopup.HorizontalOffset == 0 ? 0.01 : 0;
}
