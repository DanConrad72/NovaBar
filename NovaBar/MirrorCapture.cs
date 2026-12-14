using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaBar;

/// <summary>One picture of the screen, as JPEG. Seq goes up by one each time the screen changes.</summary>
internal sealed record MirrorFrame(byte[] Jpeg, long Seq);

/// <summary>
/// Grabs the main screen (with the mouse pointer) for screen mirroring, on its own thread, and only when the
/// phone asks for the next frame, so the phone's own pace limits the work. An unchanged screen is detected
/// with a cheap hash and isn't encoded again; the checks then slow down until something moves.
/// Everything is freed when it's disposed.
/// </summary>
internal sealed unsafe class MirrorCapture : IDisposable
{
    readonly BlockingCollection<TaskCompletionSource<MirrorFrame?>> _jobs = new(boundedCapacity: 2);
    volatile int _maxWidth, _quality, _intervalMs;

    // only touched on the capture thread
    IntPtr _memDc, _dib, _oldBmp, _bits;
    int _w, _h;
    MirrorFrame? _last;
    ulong _lastHash;
    long _seq, _lastGrabAt;
    int _idleMs;

    public MirrorCapture(string quality)
    {
        SetQuality(quality);
        new Thread(Run) { IsBackground = true, Name = "NovaBar screen mirror" }.Start();
    }

    /// <summary>"smooth" (smaller picture, more frames), "balanced" or "sharp" (full size, fewer frames).</summary>
    public void SetQuality(string quality)
    {
        (int width, int jpeg, int fps) = quality switch
        {
            "smooth" => (960, 60, 12),
            "sharp" => (1920, 82, 5),
            _ => (1280, 70, 8),
        };
        _maxWidth = width;
        _quality = jpeg;
        _intervalMs = 1000 / fps;
    }

    /// <summary>The next frame: the same one again (same Seq) if the screen hasn't changed.
    /// Null if capturing failed or mirroring is stopping.</summary>
    public Task<MirrorFrame?> NextAsync()
    {
        var done = new TaskCompletionSource<MirrorFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { if (!_jobs.TryAdd(done)) done.TrySetResult(null); }
        catch (InvalidOperationException) { done.TrySetResult(null); } // disposed
        return done.Task;
    }

    public void Dispose()
    {
        try { _jobs.CompleteAdding(); } catch (ObjectDisposedException) { }
    }

    void Run()
    {
        // Physical pixels, whatever the DPI of the screen.
        SetThreadDpiAwarenessContext(-4 /* DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 */);
        try
        {
            foreach (var done in _jobs.GetConsumingEnumerable())
            {
                try { done.TrySetResult(Grab()); }
                catch (Exception ex) { App.Log("mirror capture: " + ex.Message); done.TrySetResult(null); }
            }
        }
        finally
        {
            FreeBuffers();
            _last = null;
            _jobs.Dispose();
            // WPF's JPEG encoder gave this thread a Dispatcher: let it go with the thread.
            System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
        }
    }

    MirrorFrame? Grab()
    {
        // Pace: at most the chosen frame rate, and slower while nothing on the screen changes.
        int wait = (int)(_lastGrabAt + _intervalMs + _idleMs - Environment.TickCount64);
        if (wait > 0) Thread.Sleep(wait);
        _lastGrabAt = Environment.TickCount64;

        var mi = new MONITORINFO { cbSize = sizeof(MONITORINFO) };
        if (!GetMonitorInfo(MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */), ref mi)) return null;
        int left = mi.rcMonitor.Left, top = mi.rcMonitor.Top;
        int sw = mi.rcMonitor.Right - left, sh = mi.rcMonitor.Bottom - top;
        if (sw <= 0 || sh <= 0) return null;
        int w = Math.Min(_maxWidth, sw);
        int h = Math.Max(1, (int)Math.Round((double)sh * w / sw));
        if (!EnsureBuffers(w, h)) return null;

        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            const uint SRCCOPY = 0x00CC0020;
            if (w == sw) BitBlt(_memDc, 0, 0, w, h, screen, left, top, SRCCOPY);
            else
            {
                SetStretchBltMode(_memDc, 4 /* HALFTONE: smooth, readable text */);
                SetBrushOrgEx(_memDc, 0, 0, IntPtr.Zero);
                StretchBlt(_memDc, 0, 0, w, h, screen, left, top, sw, sh, SRCCOPY);
            }
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
        DrawCursor(left, top, (double)w / sw);
        GdiFlush();

        int stride = w * 4;
        ulong hash = Hash((ulong*)_bits, stride * h / 8);
        if (_last != null && hash == _lastHash)
        {
            _idleMs = Math.Min(_idleMs + 50, 400); // nothing moved: check a little less often
            return _last;
        }
        _idleMs = 0;

        var src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, _bits, stride * h, stride);
        var enc = new JpegBitmapEncoder { QualityLevel = _quality };
        enc.Frames.Add(BitmapFrame.Create(src));
        using var ms = new MemoryStream(256 * 1024);
        enc.Save(ms);
        _lastHash = hash;
        return _last = new MirrorFrame(ms.ToArray(), ++_seq);
    }

    /// <summary>The mouse pointer isn't part of the screen picture: draw it in, scaled with the picture.</summary>
    void DrawCursor(int left, int top, double scale)
    {
        var ci = new CURSORINFO { cbSize = sizeof(CURSORINFO) };
        if (!GetCursorInfo(ref ci) || (ci.flags & 1 /* CURSOR_SHOWING */) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (!GetIconInfo(ci.hCursor, out var ii)) return;
        try
        {
            BITMAP bm;
            if (GetObject(ii.hbmMask, sizeof(BITMAP), &bm) == 0) return;
            int cw = bm.bmWidth, ch = ii.hbmColor == IntPtr.Zero ? bm.bmHeight / 2 : bm.bmHeight;
            double f = Math.Max(scale, 0.8); // keep the pointer easy to see on a small phone screen
            int x = (int)Math.Round((ci.x - left) * scale - ii.xHotspot * f);
            int y = (int)Math.Round((ci.y - top) * scale - ii.yHotspot * f);
            DrawIconEx(_memDc, x, y, ci.hCursor, Math.Max(1, (int)Math.Round(cw * f)), Math.Max(1, (int)Math.Round(ch * f)), 0, IntPtr.Zero, 3 /* DI_NORMAL */);
        }
        finally
        {
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
    }

    static ulong Hash(ulong* p, int count)
    {
        ulong h = 14695981039346656037UL;
        for (int i = 0; i < count; i++) h = (h ^ p[i]) * 1099511628211UL;
        return h;
    }

    bool EnsureBuffers(int w, int h)
    {
        if (_dib != IntPtr.Zero && w == _w && h == _h) return true;
        FreeBuffers();
        _memDc = CreateCompatibleDC(IntPtr.Zero);
        var bi = new BITMAPINFOHEADER { biSize = sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h /* top-down */, biPlanes = 1, biBitCount = 32 };
        _dib = CreateDIBSection(_memDc, ref bi, 0, out _bits, IntPtr.Zero, 0);
        if (_memDc == IntPtr.Zero || _dib == IntPtr.Zero) { FreeBuffers(); return false; }
        _oldBmp = SelectObject(_memDc, _dib);
        _w = w;
        _h = h;
        _last = null;
        return true;
    }

    void FreeBuffers()
    {
        if (_memDc != IntPtr.Zero && _oldBmp != IntPtr.Zero) SelectObject(_memDc, _oldBmp);
        if (_dib != IntPtr.Zero) DeleteObject(_dib);
        if (_memDc != IntPtr.Zero) DeleteDC(_memDc);
        _memDc = _dib = _oldBmp = _bits = IntPtr.Zero;
        _w = _h = 0;
    }

    // ── Win32 ──
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public int x, y; }
    [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public int fIcon, xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(long pt, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr icon, out ICONINFO info);
    [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int cx, int cy, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr obj, int size, void* buffer);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr prev);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
}
