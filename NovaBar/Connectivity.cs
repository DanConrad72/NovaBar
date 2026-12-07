using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NovaBar;

internal enum NetKind { None, Wifi, Ethernet }

/// <summary>WifiRadio: null = no Wi-Fi adapter, true = radio on, false = Wi-Fi switched off.</summary>
internal readonly record struct NetStatus(NetKind Kind, string Name, int Signal, bool? WifiRadio = null);

/// <summary>Wi-Fi / Ethernet / Bluetooth / volume status using cheap native calls (no WinRT, no WMI).</summary>
internal static class Connectivity
{
    // ───────── Wi-Fi (wlanapi) ─────────
    [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint ver, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr h, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr type);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

    static IntPtr _wlan;
    static bool _wlanFailed;
    static readonly HashSet<Guid> _wlanIds = new();
    static readonly HashSet<string> _wlanAdapters = new(StringComparer.OrdinalIgnoreCase);

    // Adapters that are "Ethernet" to Windows but are not a cable in the wall.
    static readonly string[] NotACable =
        ["Virtual", "Hyper-V", "VMware", "VPN", "TAP-", "Tunnel", "Loopback", "Bluetooth", "Miniport", "Npcap",
         "Kernel Debug", "Wi-Fi", "Wireless", "WLAN", "802.11", "Tailscale", "ZeroTier", "WireGuard", "Radmin", "Hamachi"];

    public static NetStatus Network()
    {
        var wifi = WifiStatus();
        if (wifi.Kind == NetKind.Wifi) return wifi;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT))
                    continue;
                // Some USB Wi-Fi drivers report themselves as Ethernet: match them to the Wi-Fi service's adapters.
                if (Guid.TryParse(ni.Id, out var id) && _wlanIds.Contains(id)) continue;
                if (_wlanAdapters.Contains(ni.Description)) continue;
                string d = ni.Description + " " + ni.Name;
                if (NotACable.Any(x => d.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;
                // A real wired connection has a router: an unplugged / unconfigured port has no default gateway.
                if (!HasGateway(ni)) continue;
                return new NetStatus(NetKind.Ethernet, ni.Name, 100, wifi.WifiRadio);
            }
        }
        catch { }
        return new NetStatus(NetKind.None, "", 0, wifi.WifiRadio);
    }

    static bool HasGateway(NetworkInterface ni)
    {
        foreach (var g in ni.GetIPProperties().GatewayAddresses)
        {
            var a = g.Address;
            if (a == null || a.Equals(System.Net.IPAddress.Any) || a.Equals(System.Net.IPAddress.IPv6Any)) continue;
            return true;
        }
        return false;
    }

    static NetStatus WifiStatus()
    {
        if (_wlanFailed) return default;
        if (_wlan == IntPtr.Zero && WlanOpenHandle(2, IntPtr.Zero, out _, out _wlan) != 0) { _wlanFailed = true; return default; }
        if (WlanEnumInterfaces(_wlan, IntPtr.Zero, out var list) != 0) return default;
        bool? radio = null;
        try
        {
            int count = Marshal.ReadInt32(list);
            for (int i = 0; i < count; i++)
            {
                IntPtr item = list + 8 + i * 532;               // WLAN_INTERFACE_INFO: GUID + WCHAR[256] + state
                var guid = Marshal.PtrToStructure<Guid>(item);
                _wlanIds.Add(guid);
                string desc = Marshal.PtrToStringUni(item + 16) ?? "";
                if (desc.Length > 0) _wlanAdapters.Add(desc);
                int state = Marshal.ReadInt32(item + 16 + 512);
                if (state != 1)                                 // not wlan_interface_state_connected
                {
                    if (radio != true) radio = RadioOn(guid);
                    continue;
                }
                // Windows 11 hides the network name unless the app has Location permission:
                // in that case we still know Wi-Fi is connected, just not its name/signal.
                if (WlanQueryInterface(_wlan, ref guid, 7 /* current_connection */, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0)
                    return new NetStatus(NetKind.Wifi, "", -1, true);
                try
                {
                    // WLAN_CONNECTION_ATTRIBUTES: state, mode, WCHAR profile[256], then association attributes
                    string profile = Marshal.PtrToStringUni(data + 8) ?? "";
                    int ssidLen = Marshal.ReadInt32(data + 520);
                    string ssid = ssidLen is > 0 and <= 32 ? System.Text.Encoding.UTF8.GetString(ReadBytes(data + 524, ssidLen)) : profile;
                    int signal = Marshal.ReadInt32(data + 576);
                    return new NetStatus(NetKind.Wifi, ssid.Length > 0 ? ssid : profile, Math.Clamp(signal, 0, 100), true);
                }
                finally { WlanFreeMemory(data); }
            }
        }
        finally { WlanFreeMemory(list); }
        return new NetStatus(NetKind.None, "", 0, radio);
    }

    /// <summary>Wi-Fi switched on in Quick Settings (software) and not disabled by a hardware switch.</summary>
    static bool RadioOn(Guid guid)
    {
        if (WlanQueryInterface(_wlan, ref guid, 4 /* radio_state */, IntPtr.Zero, out int size, out var data, IntPtr.Zero) != 0)
            return true; // unknown: assume on
        try
        {
            // WLAN_RADIO_STATE: count, then { phyIndex, softwareState, hardwareState } per radio; 1 = on, 2 = off
            int n = Math.Min(Marshal.ReadInt32(data), 64);
            for (int p = 0; p < n && 4 + p * 12 + 12 <= size; p++)
                if (Marshal.ReadInt32(data + 4 + p * 12 + 4) == 1 && Marshal.ReadInt32(data + 4 + p * 12 + 8) == 1) return true;
            return n == 0;
        }
        finally { WlanFreeMemory(data); }
    }

    static byte[] ReadBytes(IntPtr p, int n)
    {
        var b = new byte[n];
        Marshal.Copy(p, b, 0, n);
        return b;
    }

    // ───────── Bluetooth (bthprops) ─────────
    [StructLayout(LayoutKind.Sequential)] struct BLUETOOTH_FIND_RADIO_PARAMS { public uint dwSize; }
    [DllImport("bthprops.cpl", SetLastError = true)] static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr radio);
    [DllImport("bthprops.cpl")] static extern bool BluetoothFindRadioClose(IntPtr find);
    [DllImport("bthprops.cpl")] static extern bool BluetoothIsConnectable(IntPtr radio);

    [StructLayout(LayoutKind.Sequential)] struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
    [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiGetClassDevs(ref Guid cls, IntPtr enumerator, IntPtr hwnd, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    /// <summary>null = no Bluetooth adapter, true = on, false = off.</summary>
    public static bool? Bluetooth()
    {
        try
        {
            var p = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = 4 };
            IntPtr find = BluetoothFindFirstRadio(ref p, out var radio);
            if (find != IntPtr.Zero)
            {
                bool on = BluetoothIsConnectable(radio);
                Native.CloseHandle(radio);
                BluetoothFindRadioClose(find);
                return on;
            }
            // When Bluetooth is switched off the radio disappears, but the adapter device is still plugged in.
            return BluetoothAdapterPresent() ? false : null;
        }
        catch { return null; }
    }

    static bool BluetoothAdapterPresent()
    {
        var cls = new Guid("e0cbf06c-cd8b-4647-bb8a-263b43f0f974"); // GUID_DEVCLASS_BLUETOOTH
        IntPtr set = SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, 0x2 /* DIGCF_PRESENT */);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
        try
        {
            var d = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            return SetupDiEnumDeviceInfo(set, 0, ref d);
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    // ───────── Volume (Core Audio) ─────────
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int mask, out IntPtr devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr p);
        int UnregisterControlChangeNotify(IntPtr p);
        int GetChannelCount(out uint c);
        int SetMasterVolumeLevel(float l, ref Guid ctx);
        int SetMasterVolumeLevelScalar(float l, ref Guid ctx);
        int GetMasterVolumeLevel(out float l);
        int GetMasterVolumeLevelScalar(out float l);
        int SetChannelVolumeLevel(uint ch, float l, ref Guid ctx);
        int SetChannelVolumeLevelScalar(uint ch, float l, ref Guid ctx);
        int GetChannelVolumeLevel(uint ch, out float l);
        int GetChannelVolumeLevelScalar(uint ch, out float l);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, ref Guid ctx);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
    }

    static IAudioEndpointVolume? _vol;
    static int _volAge;

    public static void SetVolume(int pct)
    {
        if (_vol == null) Volume();
        if (_vol == null) return;
        var ctx = Guid.Empty;
        try
        {
            _vol.SetMasterVolumeLevelScalar(Math.Clamp(pct, 0, 100) / 100f, ref ctx);
            if (pct > 0) _vol.SetMute(false, ref ctx);
        }
        catch { _vol = null; }
    }

    public static void ToggleMute()
    {
        if (_vol == null) Volume();
        if (_vol == null) return;
        var ctx = Guid.Empty;
        try { _vol.GetMute(out bool m); _vol.SetMute(!m, ref ctx); }
        catch { _vol = null; }
    }

    /// <summary>Returns (percent, muted), or null if there is no output device.</summary>
    public static (int pct, bool muted)? Volume()
    {
        try
        {
            // re-acquire periodically so switching to headphones is picked up
            if (_vol == null || ++_volAge > 15)
            {
                _volAge = 0;
                if (_vol != null) Marshal.ReleaseComObject(_vol);
                _vol = null;
                var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var dev) == 0 && dev != null)
                {
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) == 0) _vol = (IAudioEndpointVolume)o;
                    Marshal.ReleaseComObject(dev);
                }
                Marshal.ReleaseComObject(en);
            }
            if (_vol == null) return null;
            _vol.GetMasterVolumeLevelScalar(out float level);
            _vol.GetMute(out bool muted);
            return ((int)Math.Round(level * 100), muted);
        }
        catch
        {
            _vol = null;
            return null;
        }
    }
}
