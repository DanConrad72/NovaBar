using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace NovaBar;

public sealed class AppTile : INotifyPropertyChanged
{
    static readonly Brush ActiveBrush = Frozen(Color.FromRgb(0xF4, 0xF5, 0xF6));
    /// <summary>Accent color of the "running" dot (customizable).</summary>
    public static Brush RunningBrush { get; set; } = Frozen(Color.FromRgb(0x7F, 0xB2, 0xFF));

    public void RefreshAccent() => Raise(nameof(DotBrush));

    public required string Key { get; init; }
    public required string ExePath { get; init; }
    public string? Args { get; set; }
    public string Name { get; set; } = "";
    public bool IsPinned { get; set; }
    public List<IntPtr> Windows { get; } = new();

    ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; Raise(nameof(Icon)); Raise(nameof(InitialVisibility)); }
    }
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";
    public Visibility InitialVisibility => _icon == null ? Visibility.Visible : Visibility.Collapsed;

    bool _running;
    public bool IsRunning
    {
        get => _running;
        set { if (_running == value) return; _running = value; Raise(nameof(DotVisibility)); }
    }

    bool _active;
    public bool IsActive
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            Raise(nameof(IsActive)); Raise(nameof(DotWidth)); Raise(nameof(DotBrush));
        }
    }

    public Visibility DotVisibility => _running ? Visibility.Visible : Visibility.Collapsed;
    public double DotWidth => _active ? 16 : 5;
    public Brush DotBrush => _active ? ActiveBrush : RunningBrush;

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
}
