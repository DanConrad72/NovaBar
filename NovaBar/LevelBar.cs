using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NovaBar;

/// <summary>
/// A thick, rounded level bar for brightness and volume (the kind phones and Windows 11 use): the filled part is
/// the level. Press anywhere on it to jump there and drag to adjust, or roll the mouse wheel over it for small steps.
/// A muted volume shows grey. Raises <see cref="UserChanged"/> only for changes made with the mouse.
/// </summary>
internal sealed class LevelBar : Grid
{
    static readonly Brush TrackBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)));
    static readonly Brush TrackHover = Frozen(new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)));
    static readonly Brush FillBrush = Frozen(new LinearGradientBrush(Color.FromRgb(0x5A, 0xA6, 0xFF), Color.FromRgb(0x2F, 0x6F, 0xEA), 0));
    static readonly Brush MutedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5B, 0x5F, 0x67)));
    static readonly Brush KnobBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)));

    static Brush Frozen(Brush b) { b.Freeze(); return b; }

    readonly Border _track = new() { Background = TrackBrush };
    readonly Border _fill = new() { Background = FillBrush };
    readonly Border _knob = new()
    {
        Width = 4, Height = 14, CornerRadius = new CornerRadius(2), Background = KnobBrush,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
    };
    // the fill is the first of two proportional columns (level : rest), so it's right without any measuring
    readonly ColumnDefinition _on = new(), _off = new();
    int _value;

    /// <summary>The level changed by dragging, clicking or the mouse wheel (0–100).</summary>
    public event Action<int>? UserChanged;

    /// <summary>How much one notch of the mouse wheel moves the level.</summary>
    public int WheelStep { get; set; } = 2;

    public LevelBar()
    {
        Height = 32;
        Cursor = Cursors.Hand;
        Background = Brushes.Transparent;
        Focusable = false;
        ColumnDefinitions.Add(_on);
        ColumnDefinitions.Add(_off);
        _track.CornerRadius = _fill.CornerRadius = new CornerRadius(10);
        _fill.Child = _knob;
        SetColumnSpan(_track, 2);
        Children.Add(_track);
        Children.Add(_fill);
        Layout();
        MouseEnter += (_, _) => _track.Background = TrackHover;
        MouseLeave += (_, _) => _track.Background = TrackBrush;
    }

    public int Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0, 100); Layout(); }
    }

    public bool Muted
    {
        set => _fill.Background = value ? MutedBrush : FillBrush;
    }

    void Layout()
    {
        _on.Width = new GridLength(Math.Max(0.0001, _value), GridUnitType.Star);
        _off.Width = new GridLength(Math.Max(0.0001, 100 - _value), GridUnitType.Star);
        _fill.Visibility = _value <= 0 ? Visibility.Collapsed : Visibility.Visible;
        _knob.Visibility = _value >= 9 ? Visibility.Visible : Visibility.Collapsed; // room for it
    }

    void SetFrom(double x)
    {
        int v = (int)Math.Round(Math.Clamp(x / Math.Max(1, ActualWidth), 0, 1) * 100);
        if (v == _value) return;
        Value = v;
        UserChanged?.Invoke(v);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        CaptureMouse();
        SetFrom(e.GetPosition(this).X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) SetFrom(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        e.Handled = true;
        int v = Math.Clamp(_value + (e.Delta > 0 ? WheelStep : -WheelStep), 0, 100);
        if (v == _value) return;
        Value = v;
        UserChanged?.Invoke(v);
    }
}
