using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace NovaBar;

/// <summary>
/// Screen mirroring: watch this PC's screen on a phone by scanning a QR code. A tiny web server on the local
/// network sends the screen to the phone's browser, frame by frame. It's built to be safe:
/// <list type="bullet">
/// <item>Off until you press Start, and nothing runs (no server, no capture) while it's off.</item>
/// <item>Only on a network Windows treats as private (or a work domain), never on public Wi-Fi; it listens only
///   on that network's address, and only answers devices on the same local subnet.</item>
/// <item>The QR code holds a random 128-bit code that works once and is replaced every 3 minutes; it's
///   only valid while the Customize window shows it.</item>
/// <item>Nothing is shown until you click Allow on the PC. The PC and the phone both show a 4-digit code,
///   so you can tell it's your phone. Unanswered = not allowed.</item>
/// <item>One phone at a time. The phone gets its own random 256-bit key, tied to its address.</item>
/// <item>View only: the phone can't send clicks or keys. There is no code for that at all.</item>
/// <item>You stop it in the Customize window (there's no on-screen badge). As safety nets it also ends at the
///   time limit, when the PC is locked or the screen turns off, when the phone leaves, or when NovaBar exits.</item>
/// <item>Wrong codes or keys are counted. After 10 it all shuts down.</item>
/// <item>The page is locked down with a strict Content-Security-Policy, and requests must name this PC's
///   address as their Host (no DNS-rebinding tricks from websites).</item>
/// </list>
/// The connection is plain HTTP inside your own network (phone browsers won't trust a home-made certificate),
/// which is one more reason it refuses to run on public networks.
/// </summary>
internal sealed class ScreenMirror
{
    public enum Phase { Off, Waiting, Asking, Live }

    const int CodeSeconds = 180;      // a QR code is replaced after 3 minutes
    const int WaitingMinutes = 10;    // no phone paired in 10 minutes: stop listening
    const int PromptSeconds = 60;     // Allow / Don't allow unanswered: not allowed
    const int IdleSeconds = 30;       // the phone stopped asking for frames: end
    const int MaxBadAttempts = 10;    // wrong codes or keys: shut down
    const int MaxConnections = 8;
    const int MaxHeaderBytes = 8192;

    readonly MainWindow _main;
    readonly Dispatcher _ui;
    readonly object _lock = new();
    readonly DispatcherTimer _timer;

    public Phase State { get; private set; }
    /// <summary>What the QR code holds while waiting for a phone.</summary>
    public string? Url { get; private set; }
    public DateTime CodeExpiresAt { get; private set; }
    public string NetworkName { get; private set; } = "";
    public string NetworkKind { get; private set; } = "";
    public string ViewerName { get; private set; } = "";
    public string ViewerIp { get; private set; } = "";
    public DateTime EndsAt { get; private set; }
    /// <summary>Why it stopped or couldn't start; shown in Customize.</summary>
    public string? Note { get; private set; }
    /// <summary>Raised on the UI thread when anything above changes, and once a second while it runs.</summary>
    public event Action? Changed;

    TcpListener? _listener;
    CancellationTokenSource? _cts;
    IPAddress _ip = IPAddress.None, _mask = IPAddress.None;
    string _host = "";
    int _port;
    DateTime _waitingSince;
    string? _pairCode;                              // in the QR code: single use
    string? _pendingId, _pendingResult, _pendingCode, _pendingDevice;
    IPAddress? _pendingIp;
    DateTime _pendingAt;
    string? _session;                               // the paired phone's key
    IPAddress? _sessionIp;
    long _lastFrameAt;
    int _badAttempts, _connections, _liveMinutes;
    MirrorCapture? _capture;
    MirrorPrompt? _prompt;

    public ScreenMirror(MainWindow main)
    {
        _main = main;
        _ui = main.Dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, _ui) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => OnTimer();
    }

    // ───────────────────────────── start / stop (UI thread) ─────────────────────────────

    public void Start()
    {
        if (State != Phase.Off) return;
        Note = null;
        var lan = LocalNetwork.Find();
        if (lan == null)
        {
            Stopped("No Wi-Fi or wired home network found. Connect the PC to the same Wi-Fi as your phone, then try again.");
            return;
        }
        var (ip, mask, adapter, kind) = lan.Value;
        var profile = NetworkProfile.ForAdapter(adapter);
        if (profile == null)
        {
            Stopped("NovaBar couldn't check that this network is private, so mirroring stays off to be safe.");
            return;
        }
        if (profile.Value.Category == 0)
        {
            Stopped($"Windows treats “{profile.Value.Name}” as a public network, so mirroring stays off. If it's your home network, " +
                    $"set it to Private (Settings → Network & internet → {kind} → the network → Network profile type), then try again.");
            return;
        }
        Listen(ip, mask, profile.Value.Name, kind);
    }

    /// <summary>Starts the server on the given address, once Start has checked the network is safe.</summary>
    void Listen(IPAddress ip, IPAddress mask, string networkName, string kind)
    {
        try
        {
            var listener = new TcpListener(ip, 0) { ExclusiveAddressUse = true };
            listener.Start(4);
            _listener = listener;
        }
        catch (Exception ex)
        {
            App.Log("mirror listen: " + ex.Message);
            Stopped("Mirroring couldn't start: " + ex.Message);
            return;
        }
        _ip = ip;
        _mask = mask;
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _host = $"{_ip}:{_port}";
        NetworkName = networkName;
        NetworkKind = kind;
        _badAttempts = 0;
        _cts = new CancellationTokenSource();
        lock (_lock)
        {
            State = Phase.Waiting;
            _waitingSince = DateTime.Now;
            NewCodeLocked();
        }
        _ = AcceptLoop(_listener, _cts.Token);
        _timer.Start();
        Changed?.Invoke();
    }

    /// <summary>Show a fresh QR code; the old one stops working.</summary>
    public void NewCode()
    {
        lock (_lock)
        {
            if (State != Phase.Waiting) return;
            NewCodeLocked();
        }
        Changed?.Invoke();
    }

    void NewCodeLocked()
    {
        _pairCode = Token(16);
        Url = $"http://{_host}/p/{_pairCode}";
        CodeExpiresAt = DateTime.Now.AddSeconds(CodeSeconds);
    }

    /// <summary>The Customize window (which shows the code) closed: stop waiting for a phone. A phone that's
    /// already watching keeps watching.</summary>
    public void SettingsClosed()
    {
        if (State == Phase.Waiting) Stop(null);
    }

    public void SetQuality(string quality) => _capture?.SetQuality(quality);

    /// <summary>Ends mirroring and frees everything. <paramref name="note"/> says why (null = you stopped it).</summary>
    public void Stop(string? note, bool toast = false)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => Stop(note, toast)); return; }
        MirrorCapture? capture;
        bool wasLive;
        lock (_lock)
        {
            if (State == Phase.Off) return;
            wasLive = State == Phase.Live;
            State = Phase.Off;
            Url = null;
            _pairCode = _pendingId = _pendingResult = _session = null;
            _pendingIp = _sessionIp = null;
            capture = _capture;
            _capture = null;
        }
        _cts?.Cancel(); // also closes every open connection
        _cts = null;
        try { _listener?.Stop(); } catch { }
        _listener = null;
        capture?.Dispose();
        _timer.Stop();
        var prompt = _prompt;
        _prompt = null;
        prompt?.Close();
        Stopped(note);
        if (wasLive && toast && note != null) _main.ShowMirrorToast("Screen mirroring ended", note);
        _ui.BeginInvoke(Native.TrimMemory, DispatcherPriority.ApplicationIdle);
    }

    void Stopped(string? note)
    {
        Note = note;
        Changed?.Invoke();
    }

    void OnTimer()
    {
        var now = DateTime.Now;
        switch (State)
        {
            case Phase.Waiting:
                if (now - _waitingSince > TimeSpan.FromMinutes(WaitingMinutes))
                {
                    Stop($"No phone connected within {WaitingMinutes} minutes, so NovaBar stopped waiting.");
                    return;
                }
                if (now >= CodeExpiresAt) NewCode();
                break;
            case Phase.Asking:
                if (now - _pendingAt > TimeSpan.FromSeconds(PromptSeconds + 5)) Decide(false); // backup for the prompt's own countdown
                break;
            case Phase.Live:
                if (now >= EndsAt)
                {
                    Stop($"The {MinutesText(_liveMinutes)} time limit was reached.", toast: true);
                    return;
                }
                if (Environment.TickCount64 - Interlocked.Read(ref _lastFrameAt) > IdleSeconds * 1000L)
                {
                    Stop("The phone stopped watching.", toast: true);
                    return;
                }
                break;
        }
        Changed?.Invoke();
    }

    /// <summary>"30 minutes", "1 hour", "2 hours".</summary>
    public static string DurationText(int minutes) => minutes == 60 ? "1 hour" : minutes % 60 == 0 ? $"{minutes / 60} hours" : $"{minutes} minutes";

    public static string MinutesText(int minutes) => minutes % 60 == 0 ? (minutes == 60 ? "1-hour" : $"{minutes / 60}-hour") : $"{minutes}-minute";

    // ───────────────────────────── asking for permission (UI thread) ─────────────────────────────

    void ShowPrompt()
    {
        string device, code, ip;
        lock (_lock)
        {
            if (State != Phase.Asking) return;
            device = _pendingDevice ?? "A device";
            code = _pendingCode ?? "";
            ip = _pendingIp?.ToString() ?? "";
        }
        _prompt = new MirrorPrompt(device, ip, code, NetworkName, _main.Cfg.MirrorMinutes, PromptSeconds, Decide);
        _prompt.Show();
        Changed?.Invoke();
    }

    void Decide(bool allow)
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(() => Decide(allow)); return; }
        string device;
        lock (_lock)
        {
            if (State != Phase.Asking) return;
            device = _pendingDevice ?? "A device";
            if (allow)
            {
                _session = Token(32);
                _sessionIp = _pendingIp;
                ViewerName = ShortName(device);
                ViewerIp = _pendingIp?.ToString() ?? "";
                _liveMinutes = _main.Cfg.MirrorMinutes; // a later change applies to the next session
                EndsAt = DateTime.Now.AddMinutes(_liveMinutes);
                Interlocked.Exchange(ref _lastFrameAt, Environment.TickCount64); // grace period to load the first frame
                _capture = new MirrorCapture(_main.Cfg.MirrorQuality);
                _pendingResult = "ok";
                State = Phase.Live;
                Note = null;
            }
            else
            {
                _pendingResult = "denied";
                State = Phase.Waiting;
                _waitingSince = DateTime.Now;
                NewCodeLocked();
                Note = $"You didn't allow {char.ToLowerInvariant(device[0])}{device[1..]} at {_pendingIp}. To try again, scan the new code.";
            }
        }
        if (!allow && !_main.SettingsOpen)
        {
            // Nobody can see a new code with Customize closed: stop listening instead of waiting.
            Stop(Note);
            return;
        }
        var prompt = _prompt;
        _prompt = null;
        prompt?.Close();
        Changed?.Invoke();
    }

    /// <summary>A plain description from the browser's user-agent. Only these fixed words are ever shown, never
    /// the raw text, so a device can't put its own message into the Allow prompt.</summary>
    static string DeviceName(string? ua)
    {
        ua ??= "";
        string device = ua.Contains("iPhone") ? "An iPhone"
            : ua.Contains("iPad") ? "An iPad"
            : ua.Contains("Android") ? (ua.Contains("Mobile") ? "An Android phone" : "An Android tablet")
            : ua.Contains("Macintosh") ? "A Mac or iPad"
            : ua.Contains("Windows") ? "A Windows PC"
            : "A device";
        string browser = ua.Contains("EdgA") || ua.Contains("EdgiOS") || ua.Contains("Edg/") ? "Edge"
            : ua.Contains("SamsungBrowser") ? "Samsung Internet"
            : ua.Contains("FxiOS") || ua.Contains("Firefox") ? "Firefox"
            : ua.Contains("CriOS") || ua.Contains("Chrome") ? "Chrome"
            : ua.Contains("Safari") ? "Safari"
            : "";
        return browser.Length > 0 ? $"{device} ({browser})" : device;
    }

    static string ShortName(string device)
    {
        int paren = device.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) device = device[..paren];
        return device.StartsWith("An ") ? device[3..] : device.StartsWith("A ") ? device[2..] : device;
    }

    // ───────────────────────────── the web server (background threads) ─────────────────────────────

    async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket socket;
            try { socket = await listener.AcceptSocketAsync(ct); }
            catch { break; }
            var remote = (socket.RemoteEndPoint as IPEndPoint)?.Address;
            if (remote == null || !OnThisNetwork(remote) || Interlocked.Increment(ref _connections) > MaxConnections)
            {
                if (remote != null && OnThisNetwork(remote)) Interlocked.Decrement(ref _connections);
                try { socket.Close(0); } catch { }
                continue;
            }
            _ = Task.Run(() => Serve(socket, remote, ct));
        }
    }

    /// <summary>Only devices on this PC's own local subnet (e.g. 192.168.1.x).</summary>
    bool OnThisNetwork(IPAddress remote)
    {
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (remote.AddressFamily != AddressFamily.InterNetwork) return false;
        uint r = ToUInt(remote), me = ToUInt(_ip), mask = ToUInt(_mask);
        return (r & mask) == (me & mask);
    }

    static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    sealed class Request
    {
        public string Method = "", Path = "";
        public readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
        public string? this[string name] => Headers.TryGetValue(name, out var v) ? v : null;
    }

    async Task Serve(Socket socket, IPAddress remote, CancellationToken ct)
    {
        try
        {
            socket.NoDelay = true;
            using var stream = new NetworkStream(socket, ownsSocket: true);
            var buf = new byte[MaxHeaderBytes];
            int have = 0;
            for (int n = 0; n < 100_000 && !ct.IsCancellationRequested; n++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(n == 0 ? 10_000 : 30_000);
                // read one request's headers (requests here never have a body)
                int end;
                while ((end = buf.AsSpan(0, have).IndexOf("\r\n\r\n"u8)) < 0)
                {
                    if (have == buf.Length) return; // headers too big
                    int got = await stream.ReadAsync(buf.AsMemory(have), timeout.Token);
                    if (got == 0) return;
                    have += got;
                }
                var req = Parse(Encoding.Latin1.GetString(buf, 0, end));
                have -= end + 4;
                Array.Copy(buf, end + 4, buf, 0, have);
                if (req == null) { await Send(stream, 400, "text/plain", "Bad request"u8.ToArray(), false, ct); return; }
                if (!await Handle(req, stream, remote, ct)) return;
            }
        }
        catch { } // timeouts, phone went away, mirroring stopped
        finally { Interlocked.Decrement(ref _connections); }
    }

    static Request? Parse(string head)
    {
        var lines = head.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || lines.Length > 64) return null;
        var r = new Request { Method = first[0], Path = first[1] };
        int q = r.Path.IndexOf('?');
        if (q >= 0) r.Path = r.Path[..q];
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) return null;
            string name = lines[i][..colon].Trim(), value = lines[i][(colon + 1)..].Trim();
            if (!r.Headers.TryAdd(name, value) && name.Equals("Host", StringComparison.OrdinalIgnoreCase)) return null; // two Hosts: refuse
        }
        return r;
    }

    /// <summary>Answers one request. Returns false to close the connection.</summary>
    async Task<bool> Handle(Request r, NetworkStream s, IPAddress remote, CancellationToken ct)
    {
        // A website can't point its own name at this address (DNS rebinding): the Host must be this PC's address.
        if (!string.Equals(r["Host"], _host, StringComparison.Ordinal))
        {
            await Send(s, 421, "text/plain", "Wrong address"u8.ToArray(), false, ct);
            return false;
        }
        if (r["Transfer-Encoding"] != null || (r["Content-Length"] is { } len && len != "0"))
        {
            await Send(s, 413, "text/plain", "No bodies here"u8.ToArray(), false, ct);
            return false;
        }

        switch (r.Method, r.Path)
        {
            case ("GET", "/"):
            case ("GET", _) when IsPagePath(r.Path):
                // The page itself holds no secret; the code is checked when the page asks to pair.
                await Send(s, 200, "text/html; charset=utf-8", MirrorPage.Html, true, ct, MirrorPage.CspHeader);
                return true;
            case ("POST", "/api/pair"):
            {
                var (code, json) = BeginPair(r, remote);
                await SendJson(s, code, json, ct);
                if (code == 200) _ = _ui.BeginInvoke(ShowPrompt);
                return true;
            }
            case ("GET", "/api/pair"):
            {
                var (code, json) = PairStatus(r, remote);
                await SendJson(s, code, json, ct);
                return true;
            }
            case ("GET", "/api/frame"):
                return await SendFrame(r, s, remote, ct);
            case ("POST", "/api/bye"):
                bool ok;
                lock (_lock) ok = State == Phase.Live && IsSession(r, remote);
                if (ok) Stop("The phone stopped watching.", toast: true);
                await Send(s, 204, "text/plain", Array.Empty<byte>(), false, ct);
                return false;
            default:
                await Send(s, 404, "text/plain", "Not found"u8.ToArray(), true, ct);
                return true;
        }
    }

    static bool IsPagePath(string path) =>
        path.StartsWith("/p/", StringComparison.Ordinal) && path.Length <= 3 + 64 &&
        path.AsSpan(3).IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_") < 0;

    (int, string) BeginPair(Request r, IPAddress remote)
    {
        lock (_lock)
        {
            if (State is Phase.Asking or Phase.Live) return (409, "{\"error\":\"busy\"}");
            if (State != Phase.Waiting || _pairCode == null) return (410, "{\"error\":\"expired\"}");
            if (!Same(r["X-Pair"], _pairCode))
            {
                BadAttempt(remote);
                return (403, "{\"error\":\"expired\"}");
            }
            _pairCode = null; // used up
            Url = null;
            _pendingId = Token(16);
            _pendingCode = RandomNumberGenerator.GetInt32(0, 10000).ToString("0000");
            _pendingIp = remote;
            _pendingDevice = DeviceName(r["User-Agent"]);
            _pendingResult = null;
            _pendingAt = DateTime.Now;
            State = Phase.Asking;
            return (200, $"{{\"id\":\"{_pendingId}\",\"code\":\"{_pendingCode}\"}}");
        }
    }

    (int, string) PairStatus(Request r, IPAddress remote)
    {
        lock (_lock)
        {
            if (_pendingId == null || !Same(r["X-Pending"], _pendingId) || !remote.Equals(_pendingIp))
            {
                BadAttempt(remote);
                return (403, "{\"state\":\"unknown\"}");
            }
            if (_pendingResult == null) return (200, "{\"state\":\"waiting\"}");
            _pendingId = null; // the answer is given once
            return _pendingResult == "ok" && State == Phase.Live && _session != null
                ? (200, $"{{\"state\":\"ok\",\"session\":\"{_session}\"}}")
                : (200, "{\"state\":\"denied\"}");
        }
    }

    async Task<bool> SendFrame(Request r, NetworkStream s, IPAddress remote, CancellationToken ct)
    {
        MirrorCapture? capture;
        lock (_lock)
        {
            if (State != Phase.Live || _capture == null) capture = null;
            else if (!IsSession(r, remote))
            {
                BadAttempt(remote);
                capture = null;
            }
            else capture = _capture;
        }
        if (capture == null)
        {
            await SendJson(s, 410, "{\"state\":\"ended\"}", ct);
            return false;
        }
        Interlocked.Exchange(ref _lastFrameAt, Environment.TickCount64);

        MirrorFrame? frame;
        try { frame = await capture.NextAsync().WaitAsync(TimeSpan.FromSeconds(10), ct); }
        catch (TimeoutException) { frame = null; }
        if (frame == null || State != Phase.Live)
        {
            await SendJson(s, State == Phase.Live ? 503 : 410, "{\"state\":\"busy\"}", ct);
            return State == Phase.Live;
        }
        string seq = $"X-Seq: {frame.Seq}\r\n";
        if (long.TryParse(r["X-Seq"], out long have) && have == frame.Seq)
            await Send(s, 204, "text/plain", Array.Empty<byte>(), true, ct, seq);
        else
            await Send(s, 200, "image/jpeg", frame.Jpeg, true, ct, seq);
        return true;
    }

    bool IsSession(Request r, IPAddress remote)
    {
        var auth = r["Authorization"];
        return _session != null && auth != null && auth.StartsWith("Bearer ", StringComparison.Ordinal)
               && Same(auth[7..], _session) && remote.Equals(_sessionIp);
    }

    /// <summary>Called with the lock held.</summary>
    void BadAttempt(IPAddress remote)
    {
        if (++_badAttempts == MaxBadAttempts)
            _ui.BeginInvoke(() => Stop($"Stopped for safety: a device at {remote} kept trying wrong codes.", toast: true));
    }

    /// <summary>Compares in constant time, so the code can't be guessed a character at a time from timings.</summary>
    static bool Same(string? given, string expected) =>
        given != null && given.Length == expected.Length &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given), Encoding.ASCII.GetBytes(expected));

    static string Token(int bytes) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    const string CommonHeaders =
        "Cache-Control: no-store\r\nPragma: no-cache\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n" +
        "X-Frame-Options: DENY\r\nCross-Origin-Resource-Policy: same-origin\r\nCross-Origin-Opener-Policy: same-origin\r\n";

    static Task SendJson(NetworkStream s, int code, string json, CancellationToken ct) =>
        Send(s, code, "application/json", Encoding.UTF8.GetBytes(json), true, ct);

    static async Task Send(NetworkStream s, int code, string type, byte[] body, bool keepAlive, CancellationToken ct, string? extraHeaders = null)
    {
        string reason = code switch
        {
            200 => "OK", 204 => "No Content", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
            409 => "Conflict", 410 => "Gone", 413 => "Content Too Large", 421 => "Misdirected Request", _ => "Service Unavailable",
        };
        var head = new StringBuilder()
            .Append("HTTP/1.1 ").Append(code).Append(' ').Append(reason).Append("\r\n")
            .Append("Content-Type: ").Append(type).Append("\r\nContent-Length: ").Append(body.Length).Append("\r\n")
            .Append(CommonHeaders).Append(extraHeaders)
            .Append(keepAlive ? "Connection: keep-alive\r\n" : "Connection: close\r\n").Append("\r\n").ToString();
        await s.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        if (body.Length > 0) await s.WriteAsync(body, ct);
    }
}

/// <summary>Which local network to mirror over: the PC's Wi-Fi or Ethernet connection to a home router.</summary>
internal static class LocalNetwork
{
    public static (IPAddress Ip, IPAddress Mask, Guid Adapter, string Kind)? Find()
    {
        (IPAddress, IPAddress, Guid, string)? best = null;
        int bestScore = -1;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                // A real network has a router; virtual switches (Hyper-V, WSL, VirtualBox) usually don't.
                if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))) continue;
                if (!Guid.TryParse(ni.Id, out var adapter)) continue;
                bool wifi = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                bool wired = ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT;
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || !IsPrivate(ua.Address) || ua.IPv4Mask == null) continue;
                    int score = wifi || wired ? 2 : 1; // prefer real Wi-Fi / Ethernet over VPNs and others
                    if (score > bestScore) { bestScore = score; best = (ua.Address, ua.IPv4Mask, adapter, wifi ? "Wi-Fi" : "Ethernet"); }
                }
            }
        }
        catch (Exception ex) { App.Log("mirror network: " + ex.Message); }
        return best;
    }

    /// <summary>Home/office address ranges (10.x, 172.16–31.x, 192.168.x), never internet addresses.</summary>
    static bool IsPrivate(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }
}

/// <summary>
/// Whether Windows treats a network as public or private, from its Network List Manager (the same setting as
/// Settings → Network &amp; internet → Network profile type). Talks to it over COM directly (vtable slots from netlistmgr.h).
/// </summary>
internal static unsafe class NetworkProfile
{
    static readonly Guid CLSID_NetworkListManager = new("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
    static readonly Guid IID_INetworkListManager = new("DCB00000-570F-4A9B-8D69-199FDBA5723B");
    // slots 0–6: IUnknown + IDispatch
    const int Mgr_GetNetworkConnections = 9, Enum_Next = 8, Conn_GetNetwork = 7, Conn_GetAdapterId = 12, Net_GetName = 7, Net_GetCategory = 18;

    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr obj);

    static IntPtr Fn(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

    /// <summary>Category: 0 public, 1 private, 2 work domain. Null if it can't be told.</summary>
    public static (int Category, string Name)? ForAdapter(Guid adapter)
    {
        IntPtr mgr = IntPtr.Zero, list = IntPtr.Zero;
        try
        {
            if (CoCreateInstance(CLSID_NetworkListManager, IntPtr.Zero, 0x17 /* CLSCTX_ALL */, IID_INetworkListManager, out mgr) < 0) return null;
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(mgr, Mgr_GetNetworkConnections))(mgr, &list) < 0 || list == IntPtr.Zero) return null;
            while (true)
            {
                IntPtr conn = IntPtr.Zero;
                uint got = 0;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, uint*, int>)Fn(list, Enum_Next))(list, 1, &conn, &got) != 0 || got == 0) return null;
                try
                {
                    Guid id;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)Fn(conn, Conn_GetAdapterId))(conn, &id) < 0 || id != adapter) continue;
                    IntPtr net = IntPtr.Zero;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(conn, Conn_GetNetwork))(conn, &net) < 0 || net == IntPtr.Zero) return null;
                    try
                    {
                        int category;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Fn(net, Net_GetCategory))(net, &category) < 0) return null;
                        string name = "this network";
                        IntPtr bstr = IntPtr.Zero;
                        if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(net, Net_GetName))(net, &bstr) >= 0 && bstr != IntPtr.Zero)
                        {
                            name = Marshal.PtrToStringBSTR(bstr);
                            Marshal.FreeBSTR(bstr);
                        }
                        return (category, name);
                    }
                    finally { Marshal.Release(net); }
                }
                finally { Marshal.Release(conn); }
            }
        }
        catch (Exception ex)
        {
            App.Log("mirror network profile: " + ex.Message);
            return null;
        }
        finally
        {
            if (list != IntPtr.Zero) Marshal.Release(list);
            if (mgr != IntPtr.Zero) Marshal.Release(mgr);
        }
    }
}
