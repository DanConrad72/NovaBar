using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NovaBar;

/// <summary>
/// The Performance window's Network tab: your connection (name, signal, link speed, addresses), live download and
/// upload with a minute of history, ping to the router and to the internet, and the devices on your network.
/// </summary>
internal sealed partial class PerfWindow
{
    static readonly Brush Violet = Fz(0xFF, 0xB4, 0x8C, 0xFF);
    static readonly FontFamily Glyphs = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly NetworkPanel _net = new();
    ScrollViewer _netScroll = null!;
    int _netTick;
    bool _netBusy, _scanning;
    NetDetails.Connection? _conn;

    /// <summary>Opens on the Network tab (the dock's Network widget was clicked).</summary>
    public void ShowNetwork() => SelectTab(Tab.Network);

    /// <summary>Connection, ping and devices: on a background thread, every few seconds while the tab is open.</summary>
    async void RefreshNetwork()
    {
        if (_netBusy) return;
        _netBusy = true;
        _netTick = 3;
        try
        {
            var status = Connectivity.Network(); // the live Wi-Fi signal; on the UI thread (see NetDetails.Read), a few ms
            var conn = await Task.Run(() => NetDetails.Read(status));
            if (!IsLoaded) return;
            _conn = conn;
            var pings = conn == null ? (null, null)
                : (await NetDetails.PingAsync(conn.Gateway), await NetDetails.PingAsync(NetDetails.Internet));
            var devices = conn is { Private: true } ? await Task.Run(() => NetDetails.Devices(conn)) : null;
            if (!IsLoaded) return;
            _net.Set(conn, pings.Item1, pings.Item2, devices, _scanning, Scan);
            if (_tab == Tab.Network) Render();
        }
        catch (Exception ex) { App.Log("perf network: " + ex.Message); }
        finally { _netBusy = false; }
    }

    /// <summary>"Scan": pings the network's other addresses once, then lists whoever answered.</summary>
    async void Scan()
    {
        if (_scanning || _conn is not { Private: true } conn) return;
        _scanning = true;
        _net.SetScanning(true);
        try { await NetDetails.ScanAsync(conn, CancellationToken.None); }
        catch (Exception ex) { App.Log("network scan: " + ex.Message); }
        finally
        {
            _scanning = false;
            if (IsLoaded) { _net.SetScanning(false); RefreshNetwork(); }
        }
    }

    // ───────────────────────────── the tab's content ─────────────────────────────

    sealed class NetworkPanel
    {
        public readonly StackPanel Root = new();
        public string Summary { get; private set; } = "Checking your connection…";
        public Brush Tone { get; private set; } = Dim;

        // the connection
        readonly TextBlock _connGlyph = new() { FontFamily = Glyphs, FontSize = 18, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _connName = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock _connLine = new() { FontSize = 11, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        readonly StackPanel _bars = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 3) };
        // Windows shares the Wi-Fi name and signal only with apps allowed to use location
        readonly TextBlock _connHint = new()
        {
            Text = "Windows hides the network's name and signal unless desktop apps may use your location. Change that ›",
            FontSize = 10.5, Foreground = Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
        };
        // speed
        readonly SpeedGraph _down = new("Download", "", Accent), _up = new("Upload", "", Violet);
        // ping
        readonly TextBlock _pingRouter = new() { FontSize = 18, FontWeight = FontWeights.SemiBold }, _pingNet = new() { FontSize = 18, FontWeight = FontWeights.SemiBold };
        readonly TextBlock _pingRouterSub = new() { FontSize = 10.5, Foreground = Dim }, _pingNetSub = new() { FontSize = 10.5, Foreground = Dim };
        // devices
        readonly TextBlock _devTitle = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel _devRows = new() { Margin = new Thickness(-6, 4, -6, 0) };
        readonly TextBlock _devNote = new() { FontSize = 10.5, Foreground = Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        readonly Border _scanBtn;
        readonly TextBlock _scanText = new() { Text = "Scan", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Text };
        Action? _scan;
        readonly Dictionary<string, DeviceRow> _rowsByIp = new();

        public NetworkPanel()
        {
            // connection card
            var conn = new Grid();
            conn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            conn.ColumnDefinitions.Add(new ColumnDefinition());
            conn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            conn.Children.Add(new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Background = Tint(Accent, 0x22), Child = _connGlyph });
            var texts = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(_connName);
            texts.Children.Add(_connLine);
            texts.Children.Add(_connHint);
            _connHint.MouseEnter += (_, _) => _connHint.Foreground = Dim;
            _connHint.MouseLeave += (_, _) => _connHint.Foreground = Faint;
            _connHint.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-location") { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) { App.Log("location settings: " + ex.Message); }
            };
            Grid.SetColumn(texts, 1);
            conn.Children.Add(texts);
            Grid.SetColumn(_bars, 2);
            conn.Children.Add(_bars);
            Root.Children.Add(CardOf(conn));

            // download / upload, side by side
            var speeds = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            speeds.ColumnDefinitions.Add(new ColumnDefinition());
            speeds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            speeds.ColumnDefinitions.Add(new ColumnDefinition());
            speeds.Children.Add(_down.Root);
            Grid.SetColumn(_up.Root, 2);
            speeds.Children.Add(_up.Root);
            Root.Children.Add(speeds);

            // ping
            var ping = new Grid();
            ping.ColumnDefinitions.Add(new ColumnDefinition());
            ping.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            ping.ColumnDefinitions.Add(new ColumnDefinition());
            FrameworkElement Stat(string glyph, string title, TextBlock value, TextBlock sub)
            {
                var p = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = glyph, FontFamily = Glyphs, FontSize = 12, Foreground = Dim, Margin = new Thickness(0, 1, 6, 0) });
                head.Children.Add(new TextBlock { Text = title, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Dim });
                p.Children.Add(head);
                p.Children.Add(value);
                p.Children.Add(sub);
                return p;
            }
            ping.Children.Add(Stat("", "Ping to your router", _pingRouter, _pingRouterSub));
            ping.Children.Add(new Border { Background = CardLine, Margin = new Thickness(0, 4, 0, 4) }.Also(b => Grid.SetColumn(b, 1)));
            var net = Stat("", "Ping to the internet", _pingNet, _pingNetSub);
            net.ToolTip = "How quickly the internet answers you. NovaBar pings 1.1.1.1, a free public server run by Cloudflare that's\n" +
                          "always on and answers from a location near you, so it's a fair yardstick. Only a tiny ping is sent: nothing about you.";
            net.Margin = new Thickness(14, 0, 4, 0);
            Grid.SetColumn(net, 2);
            ping.Children.Add(net);
            Root.Children.Add(CardOf(ping, top: 8));

            // devices
            var dev = new StackPanel();
            var devHead = new Grid();
            devHead.ColumnDefinitions.Add(new ColumnDefinition());
            devHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            devHead.Children.Add(_devTitle);
            _scanBtn = PerfWindow.Button("", () => _scan?.Invoke(), small: true);
            _scanBtn.Child = _scanText;
            _scanBtn.ToolTip = "Pings each address on your network once, so devices that haven't talked to this PC yet show up";
            Grid.SetColumn(_scanBtn, 1);
            devHead.Children.Add(_scanBtn);
            dev.Children.Add(devHead);
            dev.Children.Add(_devRows);
            dev.Children.Add(_devNote);
            Root.Children.Add(CardOf(dev, top: 8));
            _devTitle.Text = "Devices on your network";
        }

        static Border CardOf(UIElement child, double top = 0) => new()
        {
            Background = Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), BorderBrush = CardLine,
            BorderThickness = new Thickness(1), Margin = new Thickness(0, top, 0, 0), Child = child,
        };

        /// <summary>The live speed (from the dock's once-a-second readings): every refresh of the window.</summary>
        public void UpdateSpeed()
        {
            var hist = NetSpeed.History.ToList();
            double peakDown = hist.Count > 0 ? hist.Max(h => h.Down) : 0, peakUp = hist.Count > 0 ? hist.Max(h => h.Up) : 0;
            _down.Set(NetSpeed.Down, peakDown, hist.Select(h => h.Down).ToList());
            _up.Set(NetSpeed.Up, peakUp, hist.Select(h => h.Up).ToList());
        }

        public void SetScanning(bool on)
        {
            _scanText.Text = on ? "Scanning…" : "Scan";
            _scanBtn.Opacity = on ? 0.6 : 1;
        }

        public void Set(NetDetails.Connection? c, long? router, long? internet, List<NetDetails.Device>? devices, bool scanning, Action scan)
        {
            _scan = scan;
            UpdateSpeed();
            if (c == null)
            {
                _connGlyph.Text = "";
                _connName.Text = "Not connected";
                _connLine.Text = "No Wi-Fi or wired network. Check Wi-Fi in the dock's flyout.";
                _bars.Children.Clear();
                _connHint.Visibility = Visibility.Collapsed;
                SetPing(_pingRouter, _pingRouterSub, null, 10, 50, "");
                SetPing(_pingNet, _pingNetSub, null, 50, 120, "");
                _devRows.Children.Clear();
                _rowsByIp.Clear();
                _devNote.Text = "";
                _scanBtn.Visibility = Visibility.Collapsed;
                (Summary, Tone) = ("This PC isn't connected to a network.", Bad);
                return;
            }

            bool wifi = c.Kind == NetKind.Wifi;
            _connGlyph.Text = wifi ? "" : "";
            _connName.Text = wifi ? c.Name.Length > 0 ? c.Name : "Wi-Fi" : $"Ethernet · {c.Name}";
            var parts = new List<string>();
            if (c.LinkBits > 0) parts.Add($"{LinkText(c.LinkBits)} link");
            if (c.Ip != null) parts.Add(c.Ip.ToString());
            parts.Add(c.Private == true ? "Private network" : c.Private == false ? "Public network" : "");
            _connLine.Text = string.Join("  ·  ", parts.Where(p => p.Length > 0));
            _connLine.ToolTip = c.Adapter;
            DrawBars(wifi ? c.Signal : -1);
            _connHint.Visibility = wifi && c.Signal < 0 ? Visibility.Visible : Visibility.Collapsed;

            // many routers answer pings to themselves last (while forwarding your traffic quickly), so their own
            // ping is often higher than the internet's: that's no fault, and it's said so rather than shown in red
            bool lazyRouter = router is { } rt && internet is { } it && rt > it;
            SetPing(_pingRouter, _pingRouterSub, router, 20, 150, (c.Gateway?.ToString() ?? "") + (lazyRouter ? "  ·  routers answer pings last" : ""));
            if (lazyRouter) _pingRouter.Foreground = Text;
            SetPing(_pingNet, _pingNetSub, internet, 60, 150, "Test server 1.1.1.1 (Cloudflare)");

            // devices: only on a private network
            if (devices == null)
            {
                _devRows.Children.Clear();
                _rowsByIp.Clear();
                _scanBtn.Visibility = Visibility.Collapsed;
                _devTitle.Text = "Devices on your network";
                _devNote.Text = c.Private == false
                    ? $"Windows treats “{c.NetworkName}” as a public network, so NovaBar doesn't list or look for other devices on it. " +
                      "On your own network, set it to Private (Settings → Network & internet → the network → Network profile type)."
                    : "NovaBar couldn't check that this network is private, so it doesn't list other devices on it.";
            }
            else
            {
                _scanBtn.Visibility = Visibility.Visible;
                SetScanning(scanning);
                _devTitle.Text = $"Devices on your network ({devices.Count})";
                _devNote.Text = "Devices this PC has recently talked to. Scan to find the rest: it pings each address on your network once. " +
                                "Click your router to open its settings page.";
                var wanted = devices.Select(d => d.Ip.ToString()).ToList();
                if (!wanted.SequenceEqual(_rowsByIp.Keys))
                {
                    _devRows.Children.Clear();
                    var old = new Dictionary<string, DeviceRow>(_rowsByIp);
                    _rowsByIp.Clear();
                    foreach (var key in wanted)
                    {
                        var row = old.TryGetValue(key, out var r) ? r : new DeviceRow();
                        _rowsByIp[key] = row;
                        _devRows.Children.Add(row.Root);
                    }
                }
                foreach (var d in devices) _rowsByIp[d.Ip.ToString()].Update(d);
            }

            // the one-line verdict at the top of the tab
            bool weak = wifi && c.Signal is >= 0 and < 40;
            if (internet == null && router == null) (Summary, Tone) = ($"Connected to “{c.Name}”, but the router isn't answering. Restarting the router often helps.", Bad);
            else if (internet == null) (Summary, Tone) = ("Your router answers, but the internet doesn't. The problem is past your router: check with your internet provider.", Bad);
            else if (weak) (Summary, Tone) = ($"Weak Wi-Fi signal ({c.Signal}%). Moving closer to the router should make it faster and steadier.", Warn);
            else if (internet >= 150) (Summary, Tone) = ($"Online, but slow to respond ({internet} ms to the internet). Video calls and games may lag.", Warn);
            else (Summary, Tone) = ($"Online and responsive: {internet} ms to the internet{(wifi && c.Signal >= 0 ? $", {c.Signal}% Wi-Fi signal" : "")}.", Good);
        }

        static string LinkText(ulong bits) => bits >= 1_000_000_000 ? $"{bits / 1e9:0.#} Gbps" : $"{bits / 1e6:0} Mbps";

        static void SetPing(TextBlock value, TextBlock sub, long? ms, long good, long ok, string target)
        {
            value.Text = ms is { } v ? $"{v} ms" : "No answer";
            value.Foreground = ms is not { } m ? Bad : m <= good ? Good : m <= ok ? Warn : Bad;
            sub.Text = target;
        }

        /// <summary>Four signal bars, lit by strength (hidden on a wired connection).</summary>
        void DrawBars(int signal)
        {
            _bars.Children.Clear();
            if (signal < 0) return;
            int lit = signal >= 75 ? 4 : signal >= 50 ? 3 : signal >= 25 ? 2 : 1;
            var tone = lit >= 3 ? Good : lit == 2 ? Warn : Bad;
            for (int i = 0; i < 4; i++)
                _bars.Children.Add(new Border
                {
                    Width = 4, Height = 6 + i * 4, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(1.5, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Bottom, Background = i < lit ? tone : Track,
                });
            _bars.ToolTip = $"Wi-Fi signal {signal}%";
        }

        /// <summary>One device: what it is, its name, its addresses.</summary>
        sealed class DeviceRow
        {
            public readonly Border Root = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 5, 6, 5), Background = Brushes.Transparent };
            readonly TextBlock _glyph = new() { FontFamily = Glyphs, FontSize = 15, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Width = 18 };
            readonly TextBlock _name = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            readonly TextBlock _tag = new() { FontSize = 10.5, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            readonly TextBlock _sub = new() { FontSize = 10.5, Foreground = Faint, TextTrimming = TextTrimming.CharacterEllipsis };
            readonly TextBlock _ip = new() { FontSize = 11, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            NetDetails.Device? _d;
            string _named = "";

            public DeviceRow()
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(_glyph);
                var mid = new StackPanel();
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(_name);
                line.Children.Add(_tag);
                mid.Children.Add(line);
                mid.Children.Add(_sub);
                Grid.SetColumn(mid, 1);
                g.Children.Add(mid);
                Grid.SetColumn(_ip, 2);
                g.Children.Add(_ip);
                Grid.SetColumn(_dot, 3);
                g.Children.Add(_dot);
                Root.Child = g;
                Root.MouseEnter += (_, _) => { if (_d?.Router == true) Root.Background = RowHover; };
                Root.MouseLeave += (_, _) => Root.Background = Brushes.Transparent;
                Root.MouseLeftButtonUp += (_, e) =>
                {
                    if (_d?.Router != true) return;
                    e.Handled = true;
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"http://{_d.Ip}/") { UseShellExecute = true })?.Dispose(); }
                    catch (Exception ex) { App.Log("router page: " + ex.Message); }
                };
            }

            public async void Update(NetDetails.Device d)
            {
                _d = d;
                Root.Cursor = d.Router ? Cursors.Hand : null;
                _glyph.Text = d.Router ? "" : d.Self ? "" : d.RandomMac ? "" : "";
                _glyph.Foreground = d.Router || d.Self ? Accent : Dim;
                _tag.Text = d.Router ? "Router" : d.Self ? "This PC" : "";
                _tag.Foreground = Accent;
                _ip.Text = d.Ip.ToString();
                _dot.Fill = d.Online ? Good : Faint;
                _dot.ToolTip = d.Online ? "Active just now" : "Seen recently";
                _sub.Text = d.Self ? "You're here" : d.RandomMac ? $"{d.Mac}  ·  private address (usually a phone, tablet or laptop)" : d.Mac;
                Root.ToolTip = d.Router ? $"Your router. Click to open its settings page (http://{d.Ip})." : null;
                if (_named.Length == 0) _name.Text = d.Self ? d.Name : d.Router ? "Router" : "Device";
                if (d.Self) return;
                string name = await NetDetails.NameAsync(d.Ip);
                if (_d != d || name.Length == 0) return;
                _named = name;
                _name.Text = name;
            }
        }
    }

    /// <summary>Download or upload: the speed now, the peak, and a minute of history scaled to fit.</summary>
    sealed class SpeedGraph
    {
        public readonly Border Root = new() { Background = Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10, 12, 10), BorderBrush = CardLine, BorderThickness = new Thickness(1) };
        readonly TextBlock _value = new() { FontSize = 20, FontWeight = FontWeights.SemiBold };
        readonly TextBlock _caption = new() { FontSize = 10.5, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 7, 0, 0) };
        readonly Polyline _line = new() { StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
        readonly Polygon _area = new();
        readonly Canvas _chart = new() { Height = 38, ClipToBounds = true };
        readonly Brush _tone;
        List<double>? _last;
        double _scale = 1;

        public SpeedGraph(string title, string glyph, Brush tone)
        {
            _tone = tone;
            var p = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = glyph, FontFamily = Glyphs, FontSize = 12, Foreground = tone, Margin = new Thickness(0, 1, 6, 0) });
            head.Children.Add(new TextBlock { Text = title, FontSize = 11.5, Foreground = Dim, FontWeight = FontWeights.SemiBold });
            p.Children.Add(head);
            _value.Foreground = Text;
            p.Children.Add(_value);
            _chart.Children.Add(_area);
            _chart.Children.Add(_line);
            p.Children.Add(new Border { Background = Fz(0x0C, 0xFF, 0xFF, 0xFF), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 4, 0, 0), Child = _chart, ClipToBounds = true });
            p.Children.Add(_caption);
            Root.Child = p;
            _chart.SizeChanged += (_, _) => { if (_last != null) Draw(_last); };
        }

        public void Set(double now, double peak, List<double> history)
        {
            _value.Text = NetSpeed.Format(now);
            _caption.Text = peak > 0 ? $"≈ {NetSpeed.Mbps(now)}  ·  peak {NetSpeed.Format(peak)}" : $"≈ {NetSpeed.Mbps(now)}";
            // the graph's top is the minute's peak (at least 64 KB/s, so a quiet line stays near the bottom)
            _scale = Math.Max(64 * 1024, peak) * 1.15;
            Draw(_last = history);
        }

        void Draw(List<double> data)
        {
            double w = Math.Max(1, _chart.ActualWidth), h = _chart.Height;
            int n = Math.Max(2, 60);
            var pts = new PointCollection();
            var recent = data.Skip(Math.Max(0, data.Count - n)).ToList();
            for (int i = 0; i < recent.Count; i++)
                pts.Add(new Point(w - (recent.Count - 1 - i) * (w / (n - 1)), h - 1 - Math.Clamp(recent[i] / _scale, 0, 1) * (h - 2)));
            _line.Points = pts;
            _line.Stroke = _tone;
            var area = new PointCollection(pts);
            if (pts.Count > 0) { area.Add(new Point(pts[^1].X, h)); area.Add(new Point(pts[0].X, h)); }
            _area.Points = area;
            _area.Fill = Tint(_tone, 0x26);
        }
    }
}

internal static class FrameworkElementExtensions
{
    /// <summary>Runs a setup step on a freshly made element and returns it (handy inside collection building).</summary>
    public static T Also<T>(this T e, Action<T> setup) where T : FrameworkElement { setup(e); return e; }
}
