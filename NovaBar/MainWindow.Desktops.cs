using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// The Desktops widget: one numbered button per virtual desktop (the one on screen lit in the accent colour) and a
/// + for a new one. Click a number to go there, roll the mouse wheel over it to step left or right, right-click for
/// Task View, closing a desktop and the multitasking settings. Windows hides the windows of other desktops, and the
/// dock already leaves hidden windows out, so the apps on the dock are always the ones on the desktop you're on.
/// </summary>
public partial class MainWindow
{
    VirtualDesktops? _desktops;
    int _pillCount = -1;

    static readonly Brush PillBg = Frozen(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)), PillHover = Frozen(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF)),
        PillLine = Frozen(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), PillText = Frozen(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF)),
        PillTextOnAccent = Frozen(Color.FromRgb(0x10, 0x12, 0x18));

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Follows the desktops only while the widget is shown.</summary>
    void ApplyDesktops()
    {
        bool on = _cfg.IsVisible("desktops");
        if (on && _desktops == null)
        {
            _desktops = new VirtualDesktops();
            _desktops.Changed += BuildDesktopPills;
            BuildDesktopPills();
        }
        else if (!on && _desktops != null)
        {
            _desktops.Dispose();
            _desktops = null;
            _pillCount = -1;
        }
        else if (on) BuildDesktopPills(); // the accent colour may have changed
    }

    void BuildDesktopPills()
    {
        if (_desktops is not { } d) return;
        DesktopPills.Children.Clear();
        int n = d.All.Count;
        if (n <= 6)
            for (int i = 0; i < n; i++) DesktopPills.Children.Add(DesktopPill(d, i));
        else
        {
            // lots of desktops: ‹ 3 / 8 › instead of a long row
            DesktopPills.Children.Add(DesktopGlyph("", "Previous desktop", d.Previous, d.Current > 0));
            DesktopPills.Children.Add(DesktopPill(d, d.Current, $"{d.Current + 1} / {n}"));
            DesktopPills.Children.Add(DesktopGlyph("", "Next desktop", d.Next, d.Current < n - 1));
        }
        DesktopPills.Children.Add(DesktopGlyph("", "New desktop  ·  Win+Ctrl+D", d.Add, true));
        if (n != _pillCount)
        {
            _pillCount = n;
            Dispatcher.BeginInvoke(() => { FitDockWidth(); Reposition(); UpdateRegion(); }, DispatcherPriority.Loaded);
        }
    }

    Border DesktopPill(VirtualDesktops d, int i, string? text = null)
    {
        bool here = i == d.Current;
        var pill = new Border
        {
            MinWidth = 30, Height = 30, CornerRadius = new CornerRadius(9), Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(6, 0, 6, 0),
            Background = here ? AppTile.RunningBrush : PillBg, BorderBrush = here ? Brushes.Transparent : PillLine, BorderThickness = new Thickness(1),
            Cursor = here ? null : Cursors.Hand,
            Child = new TextBlock
            {
                Text = text ?? (i + 1).ToString(), FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = here ? PillTextOnAccent : PillText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        pill.MouseEnter += (_, _) =>
        {
            ShowTip(pill, here ? $"{d.NameOf(i)}  ·  you're here" : $"Go to {d.NameOf(i)}");
            if (!here) pill.Background = PillHover;
        };
        pill.MouseLeave += (_, _) => { TipPopup.IsOpen = false; if (!here) pill.Background = PillBg; };
        pill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            TipPopup.IsOpen = false;
            if (!here) _desktops?.SwitchTo(i);
        };
        return pill;
    }

    Border DesktopGlyph(string glyph, string tip, Action click, bool enabled)
    {
        var b = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(9), Margin = new Thickness(2, 0, 2, 0), Background = Brushes.Transparent,
            Cursor = enabled ? Cursors.Hand : null, Opacity = enabled ? 1 : 0.35,
            Child = new TextBlock
            {
                Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 13, Foreground = PillText,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        b.MouseEnter += (_, _) => { ShowTip(b, tip); if (enabled) b.Background = PillHover; };
        b.MouseLeave += (_, _) => { TipPopup.IsOpen = false; b.Background = Brushes.Transparent; };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; TipPopup.IsOpen = false; if (enabled) click(); };
        return b;
    }

    void Desktops_Wheel(object s, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (e.Delta < 0) _desktops?.Next();
        else _desktops?.Previous();
    }

    void Desktops_RightClick(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TipPopup.IsOpen = false;
        if (_desktops is not { } d) return;
        var m = new ContextMenu();
        AddItem(m, "Task View (all desktops)  ·  Win+Tab", VirtualDesktops.TaskView);
        AddItem(m, "New desktop  ·  Win+Ctrl+D", d.Add);
        if (d.All.Count > 1)
            AddItem(m, $"Close {d.NameOf(d.Current)} (its windows move over)", d.CloseCurrent);
        AddItem(m, "Multitasking settings…", () => Shell("ms-settings:multitasking"));
        OpenMenu(m, (FrameworkElement)s);
    }
}
