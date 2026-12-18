using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace NovaBar;

/// <summary>
/// Live download / upload speed, for the dock's Network widget and the Performance window's Network tab.
/// Once a second it reads the byte counters of the PC's real network adapters (Wi-Fi, Ethernet) from one native
/// call (GetIfTable2), so it costs next to nothing and allocates nothing. Virtual adapters (VPNs, Hyper-V, WSL) are
/// left out: their traffic also goes through a real adapter and would be counted twice.
/// </summary>
internal static unsafe class NetSpeed
{
    [StructLayout(LayoutKind.Sequential)]
    struct MIB_IF_ROW2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        public fixed char Alias[257];
        public fixed char Description[257];
        public uint PhysicalAddressLength;
        public fixed byte PhysicalAddress[32];
        public fixed byte PermanentPhysicalAddress[32];
        public uint Mtu, Type, TunnelType, MediaType, PhysicalMediumType, AccessType, DirectionType;
        public byte InterfaceAndOperStatusFlags;   // bit 0: a hardware adapter
        public uint OperStatus, AdminStatus, MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed, ReceiveLinkSpeed;
        public ulong InOctets, InUcastPkts, InNUcastPkts, InDiscards, InErrors, InUnknownProtos, InUcastOctets, InMulticastOctets, InBroadcastOctets;
        public ulong OutOctets, OutUcastPkts, OutNUcastPkts, OutDiscards, OutErrors, OutUcastOctets, OutMulticastOctets, OutBroadcastOctets, OutQLen;
    }

    [DllImport("iphlpapi.dll")] static extern int GetIfTable2(out IntPtr table);
    [DllImport("iphlpapi.dll")] static extern void FreeMibTable(IntPtr table);

    /// <summary>Bytes per second, newest last: the last 90 seconds, one reading a second.</summary>
    public static readonly Queue<(double Down, double Up)> History = new();
    public static double Down { get; private set; }
    public static double Up { get; private set; }
    /// <summary>The fastest link among the connected adapters (bits per second), e.g. Wi-Fi's 866 Mbps.</summary>
    public static ulong LinkSpeed { get; private set; }

    static ulong _in, _out;
    static readonly Stopwatch _clock = new();
    static double _lastAt;

    /// <summary>Takes a reading. Returns false the first time (there's nothing to compare with yet).</summary>
    public static bool Sample()
    {
        if (GetIfTable2(out var table) != 0 || table == IntPtr.Zero) return false;
        ulong inSum = 0, outSum = 0, link = 0;
        try
        {
            int n = Marshal.ReadInt32(table);
            var rows = (MIB_IF_ROW2*)(table + 8);
            for (int i = 0; i < n; i++)
            {
                ref var r = ref rows[i];
                if ((r.InterfaceAndOperStatusFlags & 1) == 0 || r.OperStatus != 1 /* up */ || r.Type == 24 /* loopback */ || r.MediaConnectState != 1) continue;
                inSum += r.InOctets;
                outSum += r.OutOctets;
                link = Math.Max(link, Math.Max(r.ReceiveLinkSpeed, r.TransmitLinkSpeed));
            }
        }
        finally { FreeMibTable(table); }
        LinkSpeed = link;

        double now = _clock.IsRunning ? _clock.Elapsed.TotalSeconds : 0;
        bool first = !_clock.IsRunning || now - _lastAt > 5; // a long gap (dock hidden, screen off): start over
        if (!_clock.IsRunning) _clock.Start();
        double dt = now - _lastAt;
        if (!first && dt > 0.2)
        {
            // counters can go backwards when an adapter disconnects: count that as nothing, not a huge negative
            Down = inSum >= _in ? (inSum - _in) / dt : 0;
            Up = outSum >= _out ? (outSum - _out) / dt : 0;
            History.Enqueue((Down, Up));
            while (History.Count > 90) History.Dequeue();
        }
        else if (first) History.Clear();
        _in = inSum;
        _out = outSum;
        _lastAt = now;
        return !first;
    }

    /// <summary>Not needed for a while (widget hidden, window closed): the next reading starts fresh.</summary>
    public static void Pause()
    {
        _clock.Reset();
        Down = Up = 0;
    }

    /// <summary>"0 KB/s", "340 KB/s", "1.2 MB/s", "12 MB/s": the way browsers show download speed.</summary>
    public static string Format(double bytesPerSecond)
    {
        double kb = bytesPerSecond / 1024;
        if (kb < 1000) return $"{kb:0} KB/s";
        double mb = kb / 1024;
        return mb < 10 ? $"{mb:0.0} MB/s" : $"{mb:0} MB/s";
    }

    /// <summary>The same speed in megabits, the unit internet plans use: "≈ 96 Mbps".</summary>
    public static string Mbps(double bytesPerSecond)
    {
        double mbit = bytesPerSecond * 8 / 1_000_000;
        return mbit < 10 ? $"{mbit:0.#} Mbps" : $"{mbit:0} Mbps";
    }
}

/// <summary>
/// The Network tab's details: the connection (name, signal, link speed, addresses), ping to the router and to the
/// internet, and the devices on your network. Everything here runs on a background thread, only while the tab is open.
/// Devices come from the PC's own neighbour table (the devices Windows already talks to, like "arp -a"); "Scan"
/// pings the other addresses on your network once so more of them show up. Devices and scanning are only offered on
/// networks Windows treats as private (home or work), never on public Wi-Fi.
/// </summary>
internal static class NetDetails
{
    internal sealed record Connection(NetKind Kind, string Name, int Signal, string Adapter, IPAddress? Ip, int Prefix,
        IPAddress? Gateway, ulong LinkBits, Guid AdapterId, int IfIndex, bool? Private, string NetworkName);

    internal sealed record Device(IPAddress Ip, string Mac, string Name, bool Router, bool Self, bool RandomMac, bool Online);

    /// <summary>
    /// The network the PC is on right now (the adapter with the default route), or null when offline.
    /// <paramref name="status"/> is the dock's Wi-Fi status: Windows' Wi-Fi service must first be asked from the UI
    /// thread (asked first from a background thread, it can hang), so the caller reads it there and passes it in.
    /// </summary>
    public static Connection? Read(NetStatus status)
    {
        NetworkInterface? best = null;
        IPAddress? ip = null, gw = null;
        int prefix = 24, bestScore = -1;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                var g = props.GatewayAddresses.Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (g == null) continue;
                var ua = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                if (ua == null) continue;
                bool real = ni.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT;
                int score = real ? 2 : 1;
                if (score <= bestScore) continue;
                bestScore = score;
                best = ni;
                ip = ua.Address;
                gw = g;
                prefix = ua.PrefixLength;
            }
        }
        catch (Exception ex) { App.Log("net details: " + ex.Message); }
        if (best == null) return null;

        Guid.TryParse(best.Id, out var adapterId);
        int ifIndex = 0;
        try { ifIndex = best.GetIPProperties().GetIPv4Properties()?.Index ?? 0; } catch { }
        var profile = adapterId != Guid.Empty ? NetworkProfile.ForAdapter(adapterId) : null;
        var kind = best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? NetKind.Wifi : NetKind.Ethernet;
        string name = kind == NetKind.Wifi && status.Kind == NetKind.Wifi && status.Name.Length > 0 ? status.Name
            : profile?.Name ?? best.Name;
        ulong link = best.Speed > 0 ? (ulong)best.Speed : NetSpeed.LinkSpeed;
        return new Connection(kind, name, kind == NetKind.Wifi ? status.Signal : 100, best.Description, ip, prefix, gw, link,
            adapterId, ifIndex, profile == null ? null : profile.Value.Category != 0, profile?.Name ?? name);
    }

    /// <summary>
    /// Round trip in ms: the middle of three pings (one ping is noisy: Wi-Fi power saving alone can make one slow),
    /// or null when none answered within a second.
    /// </summary>
    public static async Task<long?> PingAsync(IPAddress? target)
    {
        if (target == null) return null;
        var times = new List<long>();
        try
        {
            using var p = new Ping();
            for (int i = 0; i < 3; i++)
            {
                var r = await p.SendPingAsync(target, 1000).ConfigureAwait(false);
                if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime);
            }
        }
        catch { }
        if (times.Count == 0) return null;
        times.Sort();
        return times[times.Count / 2];
    }

    /// <summary>A well-known, always-on address to measure the way to the internet (Cloudflare's public DNS).</summary>
    public static readonly IPAddress Internet = IPAddress.Parse("1.1.1.1");

    // ───────── devices ─────────

    [DllImport("iphlpapi.dll")] static extern int GetIpNetTable2(ushort family, out IntPtr table);
    [DllImport("iphlpapi.dll")] static extern void FreeMibTable(IntPtr table);

    static readonly Dictionary<string, (string name, long at)> _names = new();

    /// <summary>The devices Windows knows on this network: its neighbour table for the connection's adapter.</summary>
    public static List<Device> Devices(Connection c)
    {
        var list = new List<Device>();
        if (c.Ip == null) return list;
        uint mask = c.Prefix is > 0 and <= 32 ? uint.MaxValue << (32 - c.Prefix) : 0xFFFFFF00;
        uint net = ToUint(c.Ip) & mask;
        if (GetIpNetTable2(2 /* AF_INET */, out var table) != 0 || table == IntPtr.Zero) return list;
        try
        {
            int n = Marshal.ReadInt32(table);
            for (int i = 0; i < n; i++)
            {
                IntPtr row = table + 8 + i * 88; // MIB_IPNET_ROW2
                if (c.IfIndex != 0 && Marshal.ReadInt32(row + 28) != c.IfIndex) continue;
                int state = Marshal.ReadInt32(row + 76);
                if (state is 0 /* unreachable */ or 1 /* incomplete */) continue;
                int macLen = Marshal.ReadInt32(row + 72);
                if (macLen != 6) continue;
                var mac = new byte[6];
                Marshal.Copy(row + 40, mac, 0, 6);
                if (mac.All(b => b == 0) || mac.All(b => b == 0xFF) || (mac[0] & 1) == 1) continue; // empty, broadcast, multicast
                var addr = new byte[4];
                Marshal.Copy(row + 4, addr, 0, 4);
                var ip = new IPAddress(addr);
                uint u = ToUint(ip);
                if ((u & mask) != net || u == (net | ~mask) || u == net) continue; // not this network, or its broadcast address
                list.Add(new Device(ip, string.Join(":", mac.Select(b => b.ToString("X2"))), "", ip.Equals(c.Gateway), false,
                    (mac[0] & 2) == 2, state is 5 /* reachable */ or 3 /* delay */ or 2 /* probe */ or 6 /* permanent */));
            }
        }
        finally { FreeMibTable(table); }
        // this PC itself isn't in its own table
        list.Add(new Device(c.Ip, "", Environment.MachineName, false, true, false, true));
        return list
            .OrderByDescending(d => d.Router).ThenByDescending(d => d.Self)
            .ThenBy(d => ToUint(d.Ip)).ToList();
    }

    /// <summary>The device's name as your network knows it (most routers name the devices they hand out addresses to). Cached.</summary>
    public static async Task<string> NameAsync(IPAddress ip)
    {
        string key = ip.ToString();
        lock (_names)
            if (_names.TryGetValue(key, out var hit) && Environment.TickCount64 - hit.at < 10 * 60_000) return hit.name;
        string name = "";
        try
        {
            var lookup = Dns.GetHostEntryAsync(ip);
            if (await Task.WhenAny(lookup, Task.Delay(1500)).ConfigureAwait(false) == lookup && lookup.IsCompletedSuccessfully)
            {
                name = lookup.Result.HostName;
                if (name == key) name = "";
                // "phone.lan", "laptop.home": the network's suffix adds nothing
                int dot = name.IndexOf('.');
                if (dot > 0) name = name[..dot];
            }
        }
        catch { }
        lock (_names) _names[key] = (name, Environment.TickCount64);
        return name;
    }

    /// <summary>
    /// Pings every other address on this network once (at most the 254 addresses around this PC, a few dozen at a
    /// time), so devices that haven't talked to this PC yet answer and show up. Only on a private network.
    /// </summary>
    public static async Task ScanAsync(Connection c, CancellationToken ct)
    {
        if (c.Ip == null || c.Private != true) return;
        int prefix = Math.Max(c.Prefix, 24); // a bigger network: only the /24 this PC is in
        uint mask = uint.MaxValue << (32 - prefix), net = ToUint(c.Ip) & mask;
        var targets = new List<IPAddress>();
        for (uint host = 1; host < (~mask); host++)
        {
            var a = FromUint(net | host);
            if (!a.Equals(c.Ip)) targets.Add(a);
        }
        using var gate = new SemaphoreSlim(32);
        await Task.WhenAll(targets.Select(async t =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var p = new Ping();
                await p.SendPingAsync(t, 500).ConfigureAwait(false);
            }
            catch { }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
    }

    static uint ToUint(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    static IPAddress FromUint(uint u) => new(new[] { (byte)(u >> 24), (byte)(u >> 16), (byte)(u >> 8), (byte)u });
}
