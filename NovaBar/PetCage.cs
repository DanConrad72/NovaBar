using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NovaBar;

internal sealed partial class DockPet
{
    // ── the cage ── a little brass birdcage, 30×46 cells (60×92 art pixels), in the bottom-left corner of the screen.
    // One cage for all the pets, one at a time. Drag a pet onto it (or throw it in) and it's locked inside; drag it
    // out, double-click the cage,
    // or right-click → "Let him out" to free him. While he's inside, this window draws and animates him
    // between the cage's back and its front bars, so he really is behind bars.
    const int CageW = 30, CageH = 46;
    const double CageLeft = 4, CageTop = OwlH * Px + 2;              // where the cage sits in its window
    const double CageWinW = CageW * Px + 8, CageWinH = CageTop + CageH * Px + 4;
    const int FloorRow = 40;                                           // the wizard's boots rest on this row

    // Drawn at the wizard's detail (Res art pixels per cell): 60×92 art pixels, one per DIP.
    const int CageArtW = CageW * Res, CageArtH = CageH * Res, CageFloor = FloorRow * Res;
    // round brass bars, 2 art pixels wide, spaced so his eyes (art columns 20-25 and 34-39 when he stands in the
    // middle) show between them; the door is the middle part, between bars 18 and 40
    static readonly int[] CageBars = { 2, 10, 18, 26, 32, 40, 48, 56 };
    const int DoorTop = 44, DoorLeft = 18, DoorRight = 41;

    /// <summary>
    /// Draws the cage procedurally: the back (hanging ring, finial, domed top, back bars, tufted cushion, base with
    /// feet) or the front (bars, the door with its frame and padlock, or the door swung open). Brass is shaded like a
    /// cylinder lit from the upper left; solid parts get a dark outline so it reads on any wallpaper.
    /// </summary>
    static string[] BuildCage(bool front, bool doorShut)
    {
        const int W = CageArtW, H = CageArtH, Floor = CageFloor;
        const double cx = (W - 1) / 2.0, radius = cx - 1;  // leave a column each side for the outline
        var g = new char[H][];
        for (int y = 0; y < H; y++) g[y] = new string('.', W).ToCharArray();
        var solid = new bool[H, W];
        void P(int x, int y, char c, bool isSolid = true)
        {
            if (x < 0 || x >= W || y < 0 || y >= H) return;
            g[y][x] = c;
            solid[y, x] = isSolid;
        }
        // brass across the cage: rim light, highlight, base, shade, deep shade (darker by `shift` steps)
        char Lit(double x, int shift = 0)
        {
            double u = (x - cx) / radius;
            int level = u < -0.86 ? 1 : u < -0.32 ? 0 : u < 0.3 ? 1 : u < 0.74 ? 2 : 3;
            return "1234"[Math.Min(3, level + shift)];
        }
        void Bar(int b, int y, int shift = 0) { P(b, y, Lit(b, shift), false); P(b + 1, y, Lit(b + 1, shift + 1), false); }

        if (!front)
        {
            // hanging ring, lit on its upper left
            for (int y = 0; y <= 8; y++)
                for (int x = (int)cx - 5; x <= (int)cx + 6; x++)
                {
                    double dx = x - cx, dy = y - 4, d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < 2.3 || d > 4.4) continue;
                    P(x, y, dx + dy < -2 ? '9' : dx + dy < 0 ? '1' : dx + dy < 2.5 ? '2' : '3');
                }
            // finial knob between the ring and the dome
            for (int x = 27; x <= 32; x++) { P(x, 9, Lit(x * 4 - 90)); P(x, 10, Lit(x * 4 - 90, 1)); }
            // domed top: a thick rim from the cap down to the full width, the bars curving in under it
            int prevL = (int)cx, prevR = (int)cx + 1;
            for (int y = 11; y <= 21; y++)
            {
                double t = (21 - y) / 10.0, hw = radius * Math.Sqrt(Math.Max(0, 1 - t * t));
                int l = (int)Math.Round(cx - hw), r = (int)Math.Round(cx + hw);
                foreach (int b in CageBars)
                {
                    int x = (int)Math.Round(cx + (b + 0.5 - cx) * hw / radius - 0.5);
                    if (x > l + 1 && x + 1 < r - 1) Bar(x, y, 1);
                }
                for (int x = l; x <= Math.Max(l + 1, prevL); x++) P(x, y, Lit(x, x == l ? 0 : 1));
                for (int x = Math.Min(r - 1, prevR); x <= r; x++) P(x, y, Lit(x, x == r ? 0 : 1));
                prevL = l;
                prevR = r;
            }
            // top band, with a rivet over each bar
            for (int x = 1; x < W - 1; x++) { P(x, 22, x < cx ? '9' : '1'); P(x, 23, Lit(x)); P(x, 24, Lit(x, 1)); }
            foreach (int b in CageBars) { P(b, 23, '9'); P(b + 1, 23, '1'); }
            // back bars, in shadow
            for (int y = 25; y < Floor; y++)
                foreach (int b in CageBars) P(b + 3 < W - 2 ? b + 3 : b - 2, y, '4', false);
            // a plump cushion with tufted buttons
            for (int x = 6; x <= W - 7; x++) P(x, Floor - 6, '8');
            for (int y = Floor - 5; y < Floor; y++)
                for (int x = 3; x <= W - 4; x++)
                {
                    bool tuft = (x - 9) % 10 == 0 && y == Floor - 4;
                    bool crease = (x - 9) % 10 == 0 && y == Floor - 3 || ((x - 9) % 10 is 1 or 9) && y == Floor - 4;
                    P(x, y, tuft ? '6' : crease ? '6' : y == Floor - 5 ? (x < 8 || x > W - 9 ? '5' : '8') : y >= Floor - 2 ? '6' : '5');
                }
            // the base: a lit lip, a groove, a deep tray with rivets, a tapered bottom and two little feet
            for (int x = 1; x < W - 1; x++) { P(x, Floor, x < cx ? '9' : '1'); P(x, Floor + 1, Lit(x)); P(x, Floor + 2, Lit(x, 1)); }
            for (int x = 2; x < W - 2; x++)
            {
                P(x, Floor + 3, '4');
                P(x, Floor + 4, Lit(x));
                P(x, Floor + 5, (x - 5) % 8 == 0 ? '9' : Lit(x));
                P(x, Floor + 6, Lit(x, 1));
                P(x, Floor + 7, Lit(x, 2));
            }
            for (int x = 4; x < W - 4; x++) P(x, Floor + 8, '4');
            foreach (int fx in new[] { 5, W - 11 })
                for (int x = fx; x < fx + 6; x++) { P(x, Floor + 9, Lit(x, 1)); P(x, Floor + 10, '4'); }
        }
        else
        {
            // front bars; the door's two bars only while it's shut
            for (int y = 25; y < Floor; y++)
                foreach (int b in CageBars)
                    if (doorShut || !(b > DoorLeft && b < DoorRight - 1 && y >= DoorTop)) Bar(b, y);
            // the frame across the top of the doorway
            for (int x = DoorLeft; x <= DoorRight; x++) { P(x, DoorTop, x < cx ? '9' : '1'); P(x, DoorTop + 1, Lit(x, 1)); }
            if (doorShut)
            {
                // a little padlock hanging on the door's latch, low enough to keep clear of his face
                const int ly = 64;
                P(39, ly, '2'); P(40, ly, '2'); P(38, ly + 1, '1'); P(41, ly + 1, '3'); P(38, ly + 2, '1'); P(41, ly + 2, '3');   // shackle
                for (int y = ly + 3; y <= ly + 7; y++)
                    for (int x = 36; x <= 43; x++)
                        P(x, y, y == ly + 3 ? (x < 40 ? '9' : '1') : x is 39 or 40 && y == ly + 4 || x == 39 && y == ly + 5 ? '4' : x == 36 ? '1' : x >= 42 ? '3' : '2');
            }
            else
            {
                // door swung open to the left, seen edge-on: a slanted frame hanging off the hinge bar
                for (int y = DoorTop; y < Floor; y++) { int x = DoorLeft - (y - DoorTop) / 5; P(x, y, '2'); P(x + 1, y, '3'); }
                for (int x = DoorLeft - 6; x <= DoorLeft + 1; x++) { P(x, DoorTop, '1'); P(x, DoorTop + 1, '3'); }
            }
        }

        // outline the solid parts (not the thin bars, which would close the gaps he looks through)
        var outline = new List<(int x, int y)>();
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                if (g[y][x] == '.' && ((x > 0 && solid[y, x - 1]) || (x < W - 1 && solid[y, x + 1]) || (y > 0 && solid[y - 1, x]) || (y < H - 1 && solid[y + 1, x])))
                    outline.Add((x, y));
        foreach (var (x, y) in outline) g[y][x] = 'K';
        return Array.ConvertAll(g, r => new string(r));
    }

    static readonly BitmapSource CageBack = Draw(BuildCage(false, false)),
        CageFrontOpen = Draw(BuildCage(true, false)), CageFrontShut = Draw(BuildCage(true, true));

    /// <summary>The empty cage as one picture (Customize shows it beside the cage switch).</summary>
    internal static ImageSource CageIcon
    {
        get
        {
            var g = new DrawingGroup();
            var r = new Rect(0, 0, CageArtW, CageArtH);
            g.Children.Add(new ImageDrawing(CageBack, r));
            g.Children.Add(new ImageDrawing(CageFrontOpen, r));
            var img = new DrawingImage(g);
            img.Freeze();
            return img;
        }
    }

    /// <summary>
    /// The cage's own window, shared by all the pets, with whichever of them is locked in drawn inside (and the
    /// wizard's owl perched on the ring when it's him).
    /// </summary>
    sealed class Cage : Window
    {
        enum Act { Idle, Pace, Rattle, Nap, Wave }

        /// <summary>A pet that's out and about, for the screen's scale and the cursor (any of them will do).</summary>
        public DockPet Host;
        /// <summary>Who's locked in, if anyone.</summary>
        public DockPet? Who { get; private set; }
        Skin Look => Who?.Look ?? Wizard;
        readonly Canvas _root = new() { Width = CageWinW, Height = CageWinH };
        readonly Canvas _shake = new() { Width = CageWinW, Height = CageWinH };
        readonly TranslateTransform _shakeMove = new();
        readonly Image _back = new() { Width = CageW * Px, Height = CageH * Px, Source = CageBack };
        readonly Image _front = new() { Width = CageW * Px, Height = CageH * Px, Source = CageFrontOpen };
        readonly Image _wiz = new() { Width = SpriteW * Px, Height = SpriteH * Px, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed };
        readonly Image _owl = new() { Width = OwlW * Px, Height = OwlH * Px, Source = OStand, Visibility = Visibility.Collapsed };
        readonly ScaleTransform _face = new(1, 1, SpriteW * Px / 2.0, 0);
        readonly Rectangle _glow = new() { Width = CageWinW, Height = CageWinH, Opacity = 0, IsHitTestVisible = false };
        // the whole cage (and whoever is inside) is drawn smaller or larger so it's exactly as tall as the dock
        readonly ScaleTransform _scale = new(1, 1);
        double _k = 1;
        readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
        readonly Random _rng = new();
        IntPtr _hwnd;
        bool _occupied, _paused, _glowing;
        Act _act;
        long _until, _lastWave, _owlFlapUntil;
        int _frame, _dir = 1;
        double _pace;                    // how far he has paced from the middle (DIPs)
        int _wx = int.MinValue, _wy = int.MinValue;

        // dragging them out (the pet keeps being dragged after it has left the cage, so Who is cleared by then)
        bool _down, _draggingOut;
        DockPet? _dragged;
        Point _downAt;

        static long Now => Environment.TickCount64;

        public Cage(DockPet host)
        {
            Host = host;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = CageWinW;
            Height = CageWinH;
            Title = "NovaBar pet cage";
            new WindowInteropHelper(this).Owner = new WindowInteropHelper(host._main).Handle; // above the dock, like the pets

            _glow.Fill = new RadialGradientBrush(Color.FromArgb(0x90, 0xFF, 0xD8, 0x6A), Color.FromArgb(0, 0xFF, 0xD8, 0x6A))
            { Center = new Point(0.5, 0.62), GradientOrigin = new Point(0.5, 0.62), RadiusX = 0.55, RadiusY = 0.45 };
            RenderOptions.SetBitmapScalingMode(_shake, BitmapScalingMode.NearestNeighbor);
            _shake.RenderTransform = _shakeMove;
            _root.RenderTransform = _scale;
            Place(_back, CageLeft, CageTop);
            Place(_wiz, WizLeft, WizTop);
            Place(_front, CageLeft, CageTop);
            Place(_owl, CageLeft + CageW * Px / 2.0 - OwlW * Px / 2.0, CageTop - OwlH * Px + 2);
            _wiz.RenderTransform = _face;
            _root.Children.Add(_glow);
            _root.Children.Add(_shake);
            Content = _root;

            _wiz.MouseLeftButtonDown += Wiz_Down;
            _wiz.MouseMove += Wiz_Move;
            _wiz.MouseLeftButtonUp += Wiz_Up;
            _wiz.MouseEnter += (_, _) =>
            {
                if (_act is Act.Idle or Act.Pace && !_down && Now - _lastWave > 6000) { _lastWave = Now; FaceCursor(); Do(Act.Wave); }
            };
            _owl.MouseLeftButtonDown += (_, e) => { e.Handled = true; _owlFlapUntil = Now + 700; };
            _back.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { e.Handled = true; Who?.LetOut(); } };
            _front.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) { e.Handled = true; Who?.LetOut(); } };
            MouseRightButtonUp += (_, e) => { e.Handled = true; ShowMenu(); };
            _timer.Tick += (_, _) => Tick();

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | 0x08000000 /* WS_EX_NOACTIVATE */));
                HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg != 0x0021 /* WM_MOUSEACTIVATE */) return IntPtr.Zero;
                    handled = true;
                    return (IntPtr)3; // MA_NOACTIVATE
                });
            };
        }

        void Place(UIElement e, double left, double top)
        {
            Canvas.SetLeft(e, left);
            Canvas.SetTop(e, top);
            _shake.Children.Add(e);
        }

        static double WizLeft => CageLeft + (CageW - SpriteW) * Px / 2.0;
        static double WizTop => CageTop + FloorRow * Px - SpriteH * Px;

        double ScreenLeft, ScreenTop;

        /// <summary>Bottom-left corner of the screen, as tall as the dock: its top level with the dock's top, its base with the dock's bottom.</summary>
        public void PlaceBy(Rect dock)
        {
            double k = Math.Clamp(dock.Height / (CageH * Px), 0.3, 1.5);
            if (Math.Abs(k - _k) > 0.002) Resize(k);
            ScreenLeft = 10;
            ScreenTop = dock.Bottom - (CageTop + CageH * Px) * _k;
            double dpi = Host.Dpi;
            int x = (int)Math.Round(ScreenLeft * dpi), y = (int)Math.Round(ScreenTop * dpi);
            if (_hwnd == IntPtr.Zero) { Left = ScreenLeft; Top = ScreenTop; return; }
            if (x == _wx && y == _wy) return;
            _wx = x;
            _wy = y;
            SetWindowPos(_hwnd, new IntPtr(-1) /* HWND_TOPMOST */, x, y, 0, 0, 0x0001 /* NOSIZE */ | 0x0010 /* NOACTIVATE */);
        }

        void Resize(double k)
        {
            _k = k;
            _scale.ScaleX = _scale.ScaleY = k;
            Width = CageWinW * k;
            Height = CageWinH * k;
            _wx = int.MinValue; // move it again at the new size
            // pixel art stays crisp only at whole-pixel steps; anything in between is smoothed instead of jagged
            double onScreen = k * Host.Dpi;
            RenderOptions.SetBitmapScalingMode(_shake, Math.Abs(onScreen - Math.Round(onScreen)) < 0.02
                ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        }

        /// <summary>The cage body on screen (DIPs), a little generous so drops near it still count.</summary>
        Rect Body => new(ScreenLeft + CageLeft * _k - 14, ScreenTop + CageTop * _k - 14, CageW * Px * _k + 28, CageH * Px * _k + 22);

        /// <summary>A pet let go at <paramref name="p"/> goes in (only while the cage is empty).</summary>
        public bool Catches(Point p) => IsVisible && Who == null && Body.Contains(p);

        /// <summary>Where his boots go inside the cage (screen DIPs).</summary>
        public Point FloorPoint => new(ScreenLeft + (CageLeft + CageW * Px / 2.0) * _k, ScreenTop + (CageTop + FloorRow * Px) * _k);

        /// <summary>"Drop him here": a warm glow while he's carried over the cage.</summary>
        public void SetGlow(bool on)
        {
            if (on == _glowing) return;
            _glowing = on;
            _glow.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(160)));
        }

        public void SetOccupied(DockPet? who, bool slam = false)
        {
            Who = who;
            bool occupied = who != null;
            _occupied = occupied;
            _front.Source = occupied ? CageFrontShut : CageFrontOpen;
            _wiz.Visibility = occupied ? Visibility.Visible : Visibility.Collapsed;
            _owl.Visibility = occupied && who!.OwlOn ? Visibility.Visible : Visibility.Collapsed;
            _pace = 0;
            _dir = 1;
            _face.ScaleX = 1;
            Canvas.SetLeft(_wiz, WizLeft);
            if (!occupied) { _timer.Stop(); _shakeMove.BeginAnimation(TranslateTransform.XProperty, null); return; }
            if (slam)
            {
                // the door clangs shut: the cage jolts, he looks dazed for a moment
                _shakeMove.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimationUsingKeyFrames { KeyFrames = { new DiscreteDoubleKeyFrame(-2, KT(0)), new DiscreteDoubleKeyFrame(2, KT(60)),
                        new DiscreteDoubleKeyFrame(-1, KT(120)), new DiscreteDoubleKeyFrame(1, KT(180)), new DiscreteDoubleKeyFrame(0, KT(240)) } });
                _wiz.Source = Look.Dizzy;
                _act = Act.Idle;
                _until = Now + 1400;
                _timer.Interval = TimeSpan.FromMilliseconds(400);
            }
            else Do(Act.Idle);
            if (!_paused) _timer.Start();
        }

        static KeyTime KT(double ms) => KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms));

        public void SetPaused(bool paused)
        {
            _paused = paused;
            if (paused) _timer.Stop();
            else if (_occupied) _timer.Start();
        }

        protected override void OnClosed(EventArgs e)
        {
            _timer.Stop();
            base.OnClosed(e);
        }

        // ── life in the cage ──

        void Do(Act act)
        {
            _act = act;
            _frame = 0;
            _timer.Interval = TimeSpan.FromMilliseconds(act switch { Act.Pace => 100, Act.Rattle => 110, Act.Nap => 700, Act.Wave => 250, _ => 400 });
            switch (act)
            {
                case Act.Idle: _wiz.Source = Look.Stand; _until = Now + _rng.Next(1500, 4000); break;
                case Act.Pace: _until = Now + _rng.Next(2000, 4500); break;
                case Act.Rattle: _wiz.Source = Look.Cheer; _until = Now + 1200; break; // grabs the bars and shakes them
                case Act.Nap: _wiz.Source = Look.Nap; _until = Now + _rng.Next(6000, 12000); break;
                case Act.Wave: _wiz.Source = Look.Wave1; _until = Now + 1600; break;
            }
            if (act != Act.Rattle) _shakeMove.X = 0;
        }

        void Tick()
        {
            if (!_occupied || _paused || _draggingOut) return;
            _frame++;
            switch (_act)
            {
                case Act.Idle:
                    _wiz.Source = _rng.NextDouble() < 0.12 ? Look.Blink : Look.Stand;
                    if (!FaceCursor(near: true) && _rng.NextDouble() < 0.06) Turn(-_dir);
                    break;
                case Act.Pace:
                    // a few steps back and forth: that's all the room there is
                    _pace += _dir * Px;
                    if (Math.Abs(_pace) >= 6) { _pace = Math.Clamp(_pace, -6, 6); Turn(-_dir); }
                    Canvas.SetLeft(_wiz, WizLeft + _pace);
                    if ((_frame & 1) == 0) _wiz.Source = (_frame / 2 % 4) switch { 0 => Look.Step, 1 => Look.LiftL, 2 => Look.Step, _ => Look.LiftR };
                    break;
                case Act.Rattle:
                    _shakeMove.X = (_frame & 1) == 0 ? 1.5 : -1.5;
                    _wiz.Source = (_frame & 2) == 0 ? Look.Cheer : Look.Held;
                    break;
                case Act.Wave:
                    _wiz.Source = (_frame & 1) == 0 ? Look.Wave1 : Look.Wave2;
                    break;
            }
            // his owl, perched on the ring: blinks, looks around, sleeps when he does, flaps when he rattles
            if (_owl.Visibility == Visibility.Visible)
            {
                if (Now < _owlFlapUntil || _act == Act.Rattle) _owl.Source = (Now / 90 & 1) == 0 ? OFlapUp : OFlapDown;
                else if (_act == Act.Nap) _owl.Source = OBlink;
                else _owl.Source = _rng.NextDouble() < 0.07 ? OBlink : _rng.NextDouble() < 0.05 ? OLook : OStand;
            }
            if (Now > _until)
            {
                double r = _rng.NextDouble();
                Do(_act != Act.Idle ? Act.Idle : r < 0.45 ? Act.Pace : r < 0.7 ? Act.Rattle : r < 0.85 ? Act.Nap : Act.Idle);
            }
        }

        void Turn(int dir)
        {
            _dir = dir;
            _face.ScaleX = dir;
        }

        bool FaceCursor(bool near = false)
        {
            var c = Host.CursorDip();
            double wx = ScreenLeft + (WizLeft + _pace + SpriteW * Px / 2.0) * _k;
            if (near && (Math.Abs(c.X - wx) > 300 || Math.Abs(c.Y - ScreenTop) > 300 || Math.Abs(c.X - wx) < 6)) return false;
            Turn(c.X >= wx ? 1 : -1);
            return true;
        }

        // ── dragging him out (this window keeps the mouse; the wizard's own window follows it) ──

        void Wiz_Down(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (e.ClickCount == 2) { Who?.LetOut(); return; }
            _down = true;
            _draggingOut = false;
            _downAt = Host.CursorDip();
            _wiz.CaptureMouse();
        }

        void Wiz_Move(object s, MouseEventArgs e)
        {
            if (!_down || Who is not { } who) return;
            var c = Host.CursorDip();
            if (!_draggingOut)
            {
                if ((c - _downAt).Length < 5) return;
                _draggingOut = true;
                _dragged = who;
                who.BeginDragFromCage(c);
            }
            _dragged?.DragFromCage(c);
        }

        void Wiz_Up(object s, MouseButtonEventArgs e)
        {
            if (!_down) return;
            _down = false;
            _wiz.ReleaseMouseCapture();
            e.Handled = true;
            if (_draggingOut) { _draggingOut = false; _dragged?.EndDragFromCage(); _dragged = null; return; }
            Do(Act.Rattle); // a click: he rattles the bars at you
        }

        void ShowMenu()
        {
            var m = new ContextMenu { PlacementTarget = _back, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            void Add(string text, Action act)
            {
                var mi = new MenuItem { Header = text };
                mi.Click += (_, _) => act();
                m.Items.Add(mi);
            }
            if (Who is { } who)
            {
                string them = who.Look.Them;
                Add($"Let {them} out", who.LetOut);
                Add("Rattle the bars", () => Do(Act.Rattle));
                Add(_act == Act.Nap ? $"Wake {them} up" : $"Let {them} nap", () => Do(_act == Act.Nap ? Act.Idle : Act.Nap));
                m.Items.Add(new Separator());
            }
            Add(Who != null ? $"Put the cage away (lets {Who.Look.Them} out)" : "Put the cage away", Host.PutCageAway);
            Add("Hide the pets and the cage", Host.HideAllPets);
            Action close = () => m.IsOpen = false;
            m.Closed += (_, _) => OutsideClick.Stop(close);
            m.IsOpen = true;
            OutsideClick.Watch(close);
        }
    }
}
