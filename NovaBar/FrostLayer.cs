using System.Runtime.InteropServices;

namespace NovaBar;

/// <summary>
/// Windows' frosted-glass blur on its own invisible, click-through window, placed just inside a shape that another
/// window draws (the dock).
/// Why: on current Windows builds the blur fills a window's whole rectangle and ignores window regions; only
/// Windows 11's own 8 px corner rounding clips it. A shape with rounder corners can't carry its own blur without grey
/// square corners showing. So this layer, inset until its 8 px corners fit inside the bigger curve, does the blurring,
/// and the shape's window sits on top. That window is "owned" by this one, and Windows always keeps an owned window
/// above its owner, so the blur can never end up over the dock's contents.
/// A plain Win32 window: no WPF, almost no memory.
/// </summary>
internal sealed class FrostLayer
{
    readonly IntPtr _hwnd;
    bool _shown;

    public FrostLayer(IntPtr shapeWindow)
    {
        IntPtr hInst = GetModuleHandle(null);
        if (s_atom == 0)
        {
            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_proc),
                hInstance = hInst,
                hbrBackground = GetStockObject(4 /* BLACK_BRUSH: GDI black = fully see-through, shows only the blur */),
                lpszClassName = ClassName,
            };
            s_atom = RegisterClassEx(ref wc);
        }
        _hwnd = CreateWindowEx(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            ClassName, "NovaBar frost", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) return;
        SetLayeredWindowAttributes(_hwnd, 0, 255, 2 /* LWA_ALPHA */);
        int round = 2; // DWMWCP_ROUND
        Native.DwmSetWindowAttribute(_hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        int none = unchecked((int)0xFFFFFFFE); // no Windows border
        Native.DwmSetWindowAttribute(_hwnd, 34 /* DWMWA_BORDER_COLOR */, ref none, sizeof(int));
        Native.SetBlur(_hwnd, true);
        Native.SetWindowLongPtr(shapeWindow, -8 /* GWLP_HWNDPARENT: owner */, _hwnd);
    }

    /// <summary>Windows 11's corner radius in pixels at this DPI scale.</summary>
    public static double WindowsCornerPx(double dpi) => 8 * dpi;

    /// <summary>
    /// How far inside a shape with corner radius <paramref name="radiusPx"/> the blur must sit so that its own
    /// (8 px) rounded corners stay within the shape's curve.
    /// </summary>
    public static int InsetFor(double radiusPx, double dpi)
    {
        double r = WindowsCornerPx(dpi);
        return radiusPx <= r ? 0 : (int)Math.Ceiling((radiusPx - r) * (1 - 1 / Math.Sqrt(2)));
    }

    /// <summary>Places the blur (screen pixels) and shows it; or hides it.</summary>
    public void Update(bool show, int x, int y, int w, int h)
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!show || w <= 0 || h <= 0)
        {
            if (_shown) { ShowWindow(_hwnd, 0 /* SW_HIDE */); _shown = false; }
            return;
        }
        SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, 0x0010 /* SWP_NOACTIVATE */ | 0x0004 /* SWP_NOZORDER */);
        if (!_shown) { ShowWindow(_hwnd, 4 /* SW_SHOWNOACTIVATE */); _shown = true; }
    }

    /// <summary>On exit. Releases the shape window first (destroying an owner destroys what it owns).</summary>
    public void Destroy(IntPtr shapeWindow)
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.SetWindowLongPtr(shapeWindow, -8, IntPtr.Zero);
        DestroyWindow(_hwnd);
    }

    // ── Win32 ──
    const string ClassName = "NovaBarFrost";
    const int WS_POPUP = unchecked((int)0x80000000);
    const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;

    delegate IntPtr WndProcFn(IntPtr h, uint msg, IntPtr w, IntPtr l);
    static readonly WndProcFn s_proc = (h, msg, w, l) => msg == 0x0084 /* WM_NCHITTEST */ ? (IntPtr)(-1) /* HTTRANSPARENT */ : DefWindowProc(h, msg, w, l);
    static ushort s_atom;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int ex, string cls, string title, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int i);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
