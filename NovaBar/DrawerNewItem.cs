using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace NovaBar;

/// <summary>
/// Naming new desktop items while the drawer hides the desktop icons. Normally "New → Folder / Text Document…"
/// lets you type the name right on the icon, but with the icons hidden Explorer skips that and the item silently
/// keeps "New folder". NovaBar notices the new item and shows its own card with the item's icon and name instead.
/// When you're done, the icon flies into the drawer.
/// Costs nothing while idle: one folder watcher, and a short check only right after something appears on the desktop.
/// </summary>
internal sealed partial class DrawerWindow
{
    FileSystemWatcher? _newWatcher;
    DispatcherTimer? _renameWait;
    NewItemCard? _card;

    /// <summary>On while the drawer hides the desktop icons (MainWindow.ApplyDrawer).</summary>
    public void WatchNewItems(bool on)
    {
        if (on == (_newWatcher != null)) return;
        if (!on)
        {
            _newWatcher!.Dispose();
            _newWatcher = null;
            return;
        }
        try
        {
            var w = new FileSystemWatcher(DesktopDir) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName, InternalBufferSize = 4096 };
            w.Created += (_, e) => Dispatcher.BeginInvoke(() => OnDesktopItemCreated(e.FullPath));
            w.EnableRaisingEvents = true;
            _newWatcher = w;
        }
        catch (Exception ex) { App.Log("new item watcher: " + ex.Message); }
    }

    void OnDesktopItemCreated(string path)
    {
        if (_card != null || _renameWait != null || _fileOps > 0) return;
        // Only items made with the desktop's own New menu: the desktop is the active window when they appear.
        // Downloads and saves happen while another app is active, so they're left alone.
        if (!IsDesktopWindow(Native.GetForegroundWindow())) return;
        // A short wait lets a paste fill its folder first (a pasted item isn't a new, empty one).
        _renameWait = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) =>
        {
            _renameWait!.Stop();
            _renameWait = null;
            if (!LooksFreshlyMade(path)) return;
            // With the icons hidden Explorer doesn't open its name box; if it ever does, take over what's typed in it.
            string typed = "";
            var box = DesktopIconsSwitch.RenameBox();
            if (box != IntPtr.Zero)
            {
                typed = DesktopIconsSwitch.RenameText(box);
                DesktopIconsSwitch.CancelRename();
            }
            ShowNameCard(path, typed);
        }, Dispatcher);
    }

    static bool IsDesktopWindow(IntPtr h)
    {
        var sb = new System.Text.StringBuilder(32);
        Native.GetClassName(h, sb, sb.Capacity);
        return sb.ToString() is "Progman" or "WorkerW";
    }

    /// <summary>What New makes: an empty folder, or a small (often empty) file from a template.</summary>
    static bool LooksFreshlyMade(string path)
    {
        try
        {
            if (Directory.Exists(path)) return !Directory.EnumerateFileSystemEntries(path).Any();
            return File.Exists(path) && new FileInfo(path).Length <= 64 * 1024;
        }
        catch { return false; }
    }

    void ShowNameCard(string path, string typed)
    {
        bool folder = Directory.Exists(path);
        string name = IOPath.GetFileName(path);
        string ext = folder ? "" : IOPath.GetExtension(name);
        string stem = folder ? name : IOPath.GetFileNameWithoutExtension(name);
        string start = typed.Trim();
        if (ext.Length > 0 && start.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) start = start[..^ext.Length];
        if (start.Length == 0) start = stem;

        _card = new NewItemCard(this, path, folder, stem, ext, start, (int)Math.Round(48 * _dpi));
        _card.Closed += (_, _) => _card = null;
        Native.GetCursorPos(out var cursor);
        _card.ShowNear(new Point(cursor.X / _dpi, cursor.Y / _dpi));
    }

    // ───────────────────────────── the flight into the drawer ─────────────────────────────

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// The icon pops, then arcs into the drawer tab, spinning and shrinking as it's pulled in, and the tab "catches" it.
    /// A single 96×96 window moved for about 0.65 s, so it costs next to nothing.
    /// </summary>
    public void FlyIn(ImageSource? icon, Point from)
    {
        var to = new Point(_tabWin.Left + TabW / 2, _tabWin.Top + TabH / 2);
        if (icon == null || !_tabWin.IsVisible) { PulseTab(); return; }

        const double Box = 96, IconSize = 48, PopMs = 140, FlightMs = 520;
        var scale = new ScaleTransform();
        var spin = new RotateTransform();
        var transforms = new TransformGroup();
        transforms.Children.Add(scale);
        transforms.Children.Add(spin);
        var img = new Image
        {
            Source = icon, Width = IconSize, Height = IconSize, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = transforms,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.Linear); // cheap scaling while it moves
        var fly = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Width = Box, Height = Box, Content = img,
            Left = from.X - Box / 2, Top = from.Y - Box / 2, Title = "NovaBar flying icon",
        };
        IntPtr hwnd = IntPtr.Zero;
        fly.SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(fly).Handle;
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            // click-through, never focused, not in Alt+Tab
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | 0x20 /* WS_EX_TRANSPARENT */ | Native.WS_EX_TOOLWINDOW | 0x08000000 /* WS_EX_NOACTIVATE */));
        };
        fly.Show();

        // a curve that rises above both ends, then dives into the tab
        double dist = (to - from).Length;
        var mid = new Point((from.X + to.X) / 2, Math.Min(from.Y, to.Y) - Math.Clamp(dist * 0.3, 60, 260));
        double dir = to.X >= from.X ? 1 : -1;
        var clock = new Stopwatch();
        EventHandler? frame = null;
        frame = (_, _) =>
        {
            if (!clock.IsRunning) clock.Start(); // first frame = time zero, so it never skips ahead
            double ms = clock.Elapsed.TotalMilliseconds;
            if (ms < PopMs)
            {
                // anticipation: a little pop before it leaves
                scale.ScaleX = scale.ScaleY = 1 + 0.18 * Math.Sin(ms / PopMs * Math.PI / 2);
                return;
            }
            double t = Math.Min(1, (ms - PopMs) / FlightMs);
            double e = t * t; // speeds up as the drawer pulls it in
            double u = 1 - e;
            double x = u * u * from.X + 2 * u * e * mid.X + e * e * to.X;
            double y = u * u * from.Y + 2 * u * e * mid.Y + e * e * to.Y;
            if (hwnd != IntPtr.Zero)
                SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round((x - Box / 2) * _dpi), (int)Math.Round((y - Box / 2) * _dpi), 0, 0,
                    0x0001 /* NOSIZE */ | 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */);
            scale.ScaleX = scale.ScaleY = 1.18 + (0.22 - 1.18) * e;
            spin.Angle = dir * 40 * e;
            img.Opacity = e < 0.8 ? 1 : 1 - (e - 0.8) / 0.2;
            if (t < 1) return;
            CompositionTarget.Rendering -= frame;
            fly.Close();
            PulseTab();
        };
        CompositionTarget.Rendering += frame;
    }

    /// <summary>The tab "catches" the item: an accent-colored flash and a bounce of its arrow.</summary>
    public void PulseTab()
    {
        Color accent;
        try { accent = (Color)ColorConverter.ConvertFromString(Cfg.AccentColor); }
        catch { accent = Color.FromRgb(0x7F, 0xB2, 0xFF); }
        var brush = new SolidColorBrush(accent);
        brush.Freeze();
        _tabFlash.Background = brush;

        static EasingDoubleKeyFrame Key(double value, double ms) =>
            new(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), new QuadraticEase { EasingMode = EasingMode.EaseOut });
        var flash = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        flash.KeyFrames.Add(Key(0.55, 110));
        flash.KeyFrames.Add(Key(0, 560));
        _tabFlash.BeginAnimation(OpacityProperty, flash);
        var bump = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        bump.KeyFrames.Add(Key(1.5, 120));
        bump.KeyFrames.Add(Key(0.9, 280));
        bump.KeyFrames.Add(Key(1, 420));
        _tabGlyphScale.BeginAnimation(ScaleTransform.ScaleXProperty, bump);
        _tabGlyphScale.BeginAnimation(ScaleTransform.ScaleYProperty, bump);
        if (_open) RebuildSoon();
    }

    // ───────────────────────────── the naming card ─────────────────────────────

    /// <summary>The name box: the new item's icon, its name ready to type over, Enter to save, Esc to keep the name.</summary>
    sealed class NewItemCard : Window
    {
        readonly DrawerWindow _drawer;
        readonly string _path, _stem, _ext;
        readonly TextBox _box;
        readonly TextBlock _error;
        readonly Image _icon;
        bool _done;

        public NewItemCard(DrawerWindow drawer, string path, bool folder, string stem, string ext, string start, int iconPx)
        {
            _drawer = drawer;
            _path = path;
            _stem = stem;
            _ext = ext;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            UseLayoutRounding = true;
            SizeToContent = SizeToContent.Height;
            Width = 340;
            Title = "NovaBar: name the new item";
            FontFamily = drawer.FontFamily;

            _icon = new Image { Source = ShellIcons.Get(path, iconPx), Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 14, 0) };
            string kind = folder ? "folder" : ext.Length > 0 ? ext.TrimStart('.').ToUpperInvariant() + " file" : "file";
            var caption = new TextBlock { Text = $"Name your new {kind}", Foreground = TextBrush, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
            _box = new TextBox
            {
                Text = start, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = TextBrush, CaretBrush = TextBrush,
                FontSize = 13.5, Padding = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center,
                SelectionBrush = new SolidColorBrush(Color.FromRgb(0x5E, 0x8E, 0xE6)),
            };
            var field = new Border { Background = FieldBrush, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6, 10, 6), Child = _box };
            if (ext.Length > 0)
            {
                // the extension stays as it is (like Explorer), shown after the box
                var row = new DockPanel();
                var extText = new TextBlock { Text = ext, Foreground = DimBrush, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                DockPanel.SetDock(extText, Dock.Right);
                row.Children.Add(extText);
                row.Children.Add(field);
                field = new Border { Child = row };
            }
            _error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A)), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            var hint = new TextBlock { Text = $"Enter to save  ·  Esc to keep “{stem}”", Foreground = DimBrush, FontSize = 11.5, Margin = new Thickness(0, 7, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };

            var text = new StackPanel();
            text.Children.Add(caption);
            text.Children.Add(field);
            text.Children.Add(_error);
            text.Children.Add(hint);
            var body = new DockPanel();
            DockPanel.SetDock(_icon, Dock.Left);
            body.Children.Add(_icon);
            body.Children.Add(text);
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xF5, 0x17, 0x18, 0x1C)), BorderBrush = LineBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 14, 16, 13), Child = body,
            };

            _box.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; Commit(force: false); }
                else if (e.Key == Key.Escape) { e.Handled = true; Finish(_path); }
            };
            _box.TextChanged += (_, _) => _error.Visibility = Visibility.Collapsed;
            // clicking somewhere else saves what's typed, like Explorer does
            Deactivated += (_, _) => { if (!_done) Commit(force: true); };
            ContentRendered += (_, _) =>
            {
                Native.Activate(new WindowInteropHelper(this).Handle);
                _box.Focus();
                Keyboard.Focus(_box);
                _box.SelectAll();
            };
        }

        /// <summary>Opens centred just above where you clicked "New", kept inside the screen.</summary>
        public void ShowNear(Point cursor)
        {
            var work = SystemParameters.WorkArea;
            const double EstimatedHeight = 130;
            Left = Math.Clamp(cursor.X - Width / 2, work.Left + 12, work.Right - Width - 12);
            Top = Math.Clamp(cursor.Y - EstimatedHeight - 16, work.Top + 12, work.Bottom - EstimatedHeight - 12);
            Opacity = 0;
            Show();
            BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        }

        void Commit(bool force)
        {
            string name = _box.Text.Trim().TrimEnd('.', ' ');
            if (name.Length == 0 || name == _stem) { Finish(_path); return; }
            string? problem = null;
            string target = IOPath.Combine(IOPath.GetDirectoryName(_path)!, name + _ext);
            bool caseOnly = string.Equals(target, _path, StringComparison.OrdinalIgnoreCase);
            if (name.IndexOfAny(IOPath.GetInvalidFileNameChars()) >= 0)
                problem = "A name can't contain any of these:  \\ / : * ? \" < > |";
            else if (!caseOnly && (File.Exists(target) || Directory.Exists(target)))
                problem = $"There's already something called “{name + _ext}” on the desktop.";
            else
            {
                try
                {
                    if (caseOnly)
                    {
                        // Windows won't rename "a" to "A" in one step
                        string temp = _path + ".novabar-rename";
                        Move(_path, temp);
                        Move(temp, target);
                    }
                    else Move(_path, target);
                    Finish(target);
                    return;
                }
                catch (Exception ex) { problem = "Couldn't rename it: " + ex.Message; }
            }
            if (force) { Finish(_path); return; } // clicked away: keep the original name
            _error.Text = problem;
            _error.Visibility = Visibility.Visible;
            _box.Focus();
        }

        static void Move(string from, string to)
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
        }

        /// <summary>Done: the card fades, and its icon flies into the drawer.</summary>
        void Finish(string finalPath)
        {
            if (_done) return;
            _done = true;
            var center = _icon.PointToScreen(new Point(_icon.ActualWidth / 2, _icon.ActualHeight / 2));
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            _drawer.FlyIn(_icon.Source, new Point(center.X / dpi, center.Y / dpi));
            _icon.Visibility = Visibility.Hidden; // the flying copy takes over from here
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(120));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        }
    }
}
