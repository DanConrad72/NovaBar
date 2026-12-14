using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// "Let this device see your screen?" Asked on the PC before anything is shown. Both screens show the same
/// 4-digit code, so you can tell it's your own phone asking. "Don't allow" has the focus, Esc and closing the
/// window mean no, and it says no by itself when the countdown runs out.
/// </summary>
internal sealed class MirrorPrompt : Window
{
    readonly Action<bool> _decide;
    readonly DispatcherTimer _countdown;
    readonly TextBlock _left;
    bool _decided, _closed;
    int _seconds;

    public MirrorPrompt(string device, string ip, string code, string network, int minutes, int seconds, Action<bool> decide)
    {
        _decide = decide;
        _seconds = seconds;
        Title = "NovaBar · Screen mirroring";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromRgb(0x11, 0x12, 0x15));
        Foreground = new SolidColorBrush(Color.FromRgb(0xED, 0xEE, 0xF0));
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/app.ico")); } catch { }
        SourceInitialized += (_, _) => Native.UseDarkTitleBar(new WindowInteropHelper(this).Handle);

        var dim = new SolidColorBrush(Color.FromRgb(0x9A, 0x9E, 0xA5));
        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        body.Children.Add(new TextBlock { Text = "Let this device see your screen?", FontSize = 18, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock
        {
            Text = $"{device} at {ip} on “{network}” is asking to watch this PC's screen.",
            Foreground = dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14),
        });

        var codeBox = new StackPanel();
        codeBox.Children.Add(new TextBlock
        {
            Text = string.Join("  ", code.ToCharArray()), FontSize = 34, FontWeight = FontWeights.SemiBold,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), HorizontalAlignment = HorizontalAlignment.Center,
        });
        codeBox.Children.Add(new TextBlock
        {
            Text = "Allow only if your phone shows this same code.", Foreground = dim, FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
        });
        body.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1B, 0x1F)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 12, 12, 12), Child = codeBox,
        });

        foreach (var line in new[]
                 {
                     "It can only watch: it can't click, type or open anything.",
                     $"It stops after {ScreenMirror.DurationText(minutes)}, when you lock the PC, or when you stop it in NovaBar's Customize window.",
                     "If you didn't just scan the code yourself, don't allow it.",
                 })
            body.Children.Add(new TextBlock { Text = "•  " + line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });

        _left = new TextBlock { Foreground = dim, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
        body.Children.Add(_left);
        var deny = MakeButton("Don't allow", false);
        deny.IsCancel = true;
        deny.Click += (_, _) => Decide(false);
        var allow = MakeButton("Allow", true);
        allow.Margin = new Thickness(8, 0, 0, 0);
        allow.Click += (_, _) => Decide(true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(deny);
        buttons.Children.Add(allow);
        buttons.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(buttons);
        Content = body;

        _countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdown.Tick += (_, _) =>
        {
            if (--_seconds <= 0) Decide(false);
            else ShowLeft();
        };
        ShowLeft();
        Loaded += (_, _) =>
        {
            deny.Focus(); // Enter or Space on a stray keypress never means yes
            Native.Activate(new WindowInteropHelper(this).Handle);
            _countdown.Start();
        };
        Closing += (_, _) => Decide(false);
        Closed += (_, _) => _closed = true;
    }

    void ShowLeft() => _left.Text = $"No answer in {_seconds} s means it's not allowed.";

    void Decide(bool allow)
    {
        if (_decided) return;
        _decided = true;
        _countdown.Stop();
        _decide(allow);
        Dispatcher.BeginInvoke(() => { if (!_closed) Close(); });
    }

    static Button MakeButton(string text, bool accent)
    {
        var b = new Button { Content = text, Style = ButtonStyle, MinWidth = 104 };
        if (accent) b.Background = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        return b;
    }

    static Style? _buttonStyle;
    static Style ButtonStyle => _buttonStyle ??= (Style)XamlReader.Parse("""
        <Style TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <Setter Property="OverridesDefaultStyle" Value="True"/>
            <Setter Property="Foreground" Value="#EDEEF0"/>
            <Setter Property="Background" Value="#22FFFFFF"/>
            <Setter Property="Padding" Value="16,7"/>
            <Setter Property="Cursor" Value="Hand"/>
            <Setter Property="Template">
                <Setter.Value>
                    <ControlTemplate TargetType="Button">
                        <Border x:Name="Bd" Background="{TemplateBinding Background}" CornerRadius="9" Padding="{TemplateBinding Padding}"
                                BorderBrush="#1AFFFFFF" BorderThickness="1">
                            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Opacity" Value="0.85"/></Trigger>
                            <Trigger Property="IsPressed" Value="True"><Setter TargetName="Bd" Property="Opacity" Value="0.65"/></Trigger>
                            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Bd" Property="BorderBrush" Value="#AAFFFFFF"/></Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        """);
}
