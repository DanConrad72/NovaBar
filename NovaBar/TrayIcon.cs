using System.Runtime.InteropServices;

namespace NovaBar;

/// <summary>
/// NovaBar's icon in the notification area (the hidden-icons tray that the dock's ⌃ button opens).
/// Left-click opens Customize, right-click shows the NovaBar menu. Messages arrive on the dock window.
/// </summary>
internal sealed class TrayIcon
{
    public const int CallbackMessage = 0x8000 + 0x4E; // WM_APP + 78
    const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
    const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    const int NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4;
    const string Tip = "NovaBar · click to customize";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    readonly IntPtr _hwnd;
    IntPtr _icon;
    readonly Action _onClick, _onRightClick;

    public TrayIcon(IntPtr hwnd, Action onClick, Action onRightClick)
    {
        _hwnd = hwnd;
        _onClick = onClick;
        _onRightClick = onRightClick;
        var small = new IntPtr[1];
        if (Environment.ProcessPath is { } exe && ExtractIconEx(exe, 0, null, small, 1) > 0) _icon = small[0];
        Add();
    }

    NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Tip,
        szInfo = "",
        szInfoTitle = "",
    };

    /// <summary>Adds the icon (again): at startup, and after Explorer restarts, which forgets every tray icon.</summary>
    public void Add()
    {
        var d = Data();
        if (!Shell_NotifyIcon(NIM_ADD, ref d)) Shell_NotifyIcon(NIM_MODIFY, ref d); // already there
    }

    /// <summary>Handles the tray's callback message; returns true if it was ours.</summary>
    public bool Handle(int msg, IntPtr l)
    {
        if (msg != CallbackMessage) return false;
        int mouse = (int)(l.ToInt64() & 0xFFFF);
        if (mouse == WM_LBUTTONUP) _onClick();
        else if (mouse == WM_RBUTTONUP) _onRightClick();
        return true;
    }

    public void Remove()
    {
        var d = Data();
        Shell_NotifyIcon(NIM_DELETE, ref d);
        if (_icon != IntPtr.Zero) { DestroyIcon(_icon); _icon = IntPtr.Zero; }
    }
}
