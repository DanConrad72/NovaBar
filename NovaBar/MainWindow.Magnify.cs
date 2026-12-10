using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NovaBar;

/// <summary>
/// Dock magnification: the app icon under the mouse grows smoothly (its neighbours a little less) and the dock
/// widens with it, like a Mac dock. Icons grow upward out of the dock into a strip of transparent room above it,
/// so the dock's height (and the screen space it reserves) never changes. Only the app icons react: the widgets
/// keep their size. Runs a per-frame animation only while icons are changing size.
/// </summary>
public partial class MainWindow
{
    const double SlotW = 59;          // an app tile (54) plus its margins (2.5 each side), unscaled
    const double TileH = 54;
    const double MagnifyReach = 2;    // the swell fades out this many icons away from the cursor

    readonly Dictionary<FrameworkElement, double> _magScale = new(); // item container → its current size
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
        if (_magRunning) { CompositionTarget.Rendering -= MagnifyFrame; _magRunning = false; }
        if (TipPopup.IsOpen) NudgeTip();
    }

    void MagnifyFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _magLastFrame) return; // Rendering can fire more than once per frame
        double dt = _magLastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _magLastFrame).TotalSeconds, 0.001, 0.05);
        _magLastFrame = now;
        double ease = 1 - Math.Exp(-dt * 16); // eases in about 0.15 s
        bool settling = false;

        for (int i = 0; i < AppsList.Items.Count; i++)
        {
            if (AppsList.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement c) continue;
            double target = MagnifyTarget(i);
            double cur = _magScale.TryGetValue(c, out var v) ? v : 1;
            double next = cur + (target - cur) * ease;
            if (Math.Abs(target - next) < 0.003) next = target;
            else settling = true;
            if (next != cur) SetTileScale(c, next);
        }
        if (TipPopup.IsOpen) NudgeTip(); // keep the app's name above it as it grows

        if (settling) return;
        CompositionTarget.Rendering -= MagnifyFrame;
        _magRunning = false;
        if (double.IsNaN(_magX)) _magScale.Clear(); // all back to rest; forget containers that may since be gone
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
