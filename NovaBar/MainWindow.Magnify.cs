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
/// glides as the cursor moves, with no jumps), and while the mouse is over the dock the window is held at its widest
/// so only the dock inside it changes: resizing and re-centring a window every frame is what makes a dock judder.
/// </summary>
public partial class MainWindow
{
    const double SlotW = 59;          // an app tile (54) plus its margins (2.5 each side), unscaled
    const double TileH = 54;
    const double MagnifyReach = 2;    // the swell fades out this many icons away from the cursor

    const double SpringRate = 20;     // how stiff the spring is: bigger = snappier (about 0.25 s to settle at 20)

    readonly Dictionary<FrameworkElement, double> _magScale = new(); // item container → its current size
    readonly Dictionary<FrameworkElement, double> _magVel = new();   // item container → how fast its size is changing
    bool _magPinned;                  // the window is held at full width while icons are grown
    double _magX = double.NaN;        // the cursor along the apps at rest size (NaN: not over them)
    bool _magRunning;
    TimeSpan _magLastFrame;
    double _headroom;                 // transparent room above the dock for grown icons (DIPs)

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
        Bar.MouseLeave += (_, _) => SetMagnifyX(double.NaN);
    }

    void TrackMagnify(MouseEventArgs e)
    {
        if (!_cfg.MagnifyApps || _dragging || _dragEl != null && e.LeftButton == MouseButtonState.Pressed) { SetMagnifyX(double.NaN); return; }
        var p = e.GetPosition(AppsList);
        double rest = double.NaN;
        // grown icons stick up out of the dock, so "over the apps" includes the room above them
        if (p.Y >= -TileH && p.Y <= AppsList.ActualHeight + 6)
        {
            // which icon the cursor is on and where in it, mapped onto the icons at rest size: the swell then
            // depends only on that, not on how far the dock has already widened (no wobble)
            double left = 0;
            for (int i = 0; i < AppsList.Items.Count; i++)
            {
                if (AppsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
                double w = c.ActualWidth;
                if (w <= 0) continue;
                if (p.X >= left && p.X < left + w) { rest = SlotW * (i + (p.X - left) / w); break; }
                left += w;
            }
        }
        SetMagnifyX(rest);
    }

    void SetMagnifyX(double x)
    {
        if (double.IsNaN(x) && double.IsNaN(_magX)) return;
        _magX = x;
        if (_magRunning) return;
        if (!double.IsNaN(x)) PinDockWidth();
        _magRunning = true;
        _magLastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += MagnifyFrame;
    }

    /// <summary>Turns magnification off at once (settings changed, a drag started, the dock was hidden).</summary>
    void ResetMagnify()
    {
        _magX = double.NaN;
        foreach (var c in _magScale.Keys.ToList()) SetTileScale(c, 1);
        _magScale.Clear();
        _magVel.Clear();
        if (_magRunning) { CompositionTarget.Rendering -= MagnifyFrame; _magRunning = false; }
        UnpinDockWidth();
        if (TipPopup.IsOpen) NudgeTip();
    }

    void MagnifyFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _magLastFrame) return; // Rendering can fire more than once per frame
        double dt = _magLastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _magLastFrame).TotalSeconds, 0.001, 0.05);
        _magLastFrame = now;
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

        if (_magPinned)
        {
            UpdateLayout();
            // an app opened while the icons were grown: make sure the held width still fits the dock
            double need = Root.ActualWidth * _cfg.Scale + Root.Margin.Left + Root.Margin.Right;
            if (need > ActualWidth) Width = Math.Ceiling(need + MagnifyExtraWidth());
            UpdateFrost(); // the frosted glass under the dock follows its width
        }
        if (TipPopup.IsOpen) NudgeTip(); // keep the app's name above it as it grows

        if (settling) return;
        CompositionTarget.Rendering -= MagnifyFrame;
        _magRunning = false;
        if (double.IsNaN(_magX))
        {
            _magScale.Clear(); // all back to rest; forget containers that may since be gone
            _magVel.Clear();
            UnpinDockWidth();
        }
    }

    /// <summary>The most the grown icons can add to the dock's width, in window DIPs.</summary>
    double MagnifyExtraWidth() =>
        Math.Min(AppsList.Items.Count, 2 * MagnifyReach) * (_cfg.MagnifySize - 1) * SlotW * _cfg.Scale + 2;

    /// <summary>
    /// Holds the window at the dock's widest (it stays centred, the dock centred inside it), so while icons grow
    /// and shrink the window itself never resizes or moves: the extra room is transparent and clicks pass through it.
    /// </summary>
    void PinDockWidth()
    {
        if (_magPinned || ActualWidth <= 0) return;
        _magPinned = true;
        double w = Math.Ceiling(ActualWidth + MagnifyExtraWidth());
        SizeToContent = SizeToContent.Height;
        Width = w;
    }

    /// <summary>Back to fitting the dock exactly, once every icon is at rest.</summary>
    void UnpinDockWidth()
    {
        if (!_magPinned) return;
        _magPinned = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ClearValue(WidthProperty);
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
    /// Dev aid (--snapshot): plays the mouse sweeping across the apps and then leaving the dock, through the real
    /// animation, and writes the frame timing and how often the window had to resize to <paramref name="path"/>.
    /// </summary>
    void BenchMagnify(string path, Action done)
    {
        var frames = new List<double>();
        int resizes = 0, pinnedFrames = 0;
        TimeSpan start = TimeSpan.Zero, last = TimeSpan.Zero;
        var sw = new System.Diagnostics.Stopwatch();
        SizeChangedEventHandler onSize = (_, _) => resizes++;
        SizeChanged += onSize;
        double span = SlotW * AppsList.Items.Count;
        EventHandler? tick = null;
        tick = (_, e) =>
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (t == last) return;
            if (start == TimeSpan.Zero) start = t; else frames.Add((t - last).TotalMilliseconds);
            last = t;
            if (_magPinned) pinnedFrames++;
            double sec = (t - start).TotalSeconds;
            if (sec < 1.5) SetMagnifyX(span * sec / 1.5);
            else if (sec < 1.6) SetMagnifyX(double.NaN);
            else if (!_magRunning || sec > 5)
            {
                CompositionTarget.Rendering -= tick;
                SizeChanged -= onSize;
                frames.Sort();
                File.WriteAllText(path,
                    $"frames {frames.Count}  avg {frames.Average():0.0} ms  median {frames[frames.Count / 2]:0.0}  " +
                    $"p95 {frames[(int)(frames.Count * 0.95)]:0.0}  max {frames[^1]:0.0}  over 25ms {frames.Count(f => f > 25)}\n" +
                    $"window resizes {resizes}  pinned frames {pinnedFrames}  settled {(!_magRunning)}  pinned at end {_magPinned}\n");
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
