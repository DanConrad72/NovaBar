using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NovaBar;

/// <summary>
/// "Now playing" from Windows' system media controls — the same source as the volume
/// flyout's media card. Works with Spotify, browsers (YouTube etc.), most players.
/// Event-driven: no polling. Created only when the widget is shown.
/// Talks to Windows.Media.Control directly over COM instead of through the 24 MB Windows SDK
/// projection, so NovaBar stays a small exe and doesn't load that assembly into memory.
/// Interface IDs and method slots come from Windows.Media.winmd.
/// </summary>
internal sealed class MediaWatcher
{
    const string ManagerClass = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
    static readonly Guid IID_ManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    // TypedEventHandler<Sender, Args> instantiations (WinRT parameterized-interface IIDs).
    static readonly Guid IID_CurrentSessionChanged = new("228bd0ed-1fa2-5e9b-a6ec-42566173103b");
    static readonly Guid IID_SessionsChanged = new("2e2a8630-dc8c-530a-9746-bc984d4b029e");
    static readonly Guid IID_TimelineChanged = new("e8bf62af-fac1-5fff-9053-0bf191ae777e");
    static readonly Guid IID_PlaybackInfoChanged = new("2bdf1426-d41f-5896-897f-efc0b0fa7392");
    static readonly Guid IID_MediaPropertiesChanged = new("0f2ce2b7-afa7-5ed0-8cb6-8c40cf9b3a5f");

    // vtable slots (0–5 are IUnknown + IInspectable)
    const int Statics_RequestAsync = 6;
    const int Mgr_GetCurrentSession = 6, Mgr_AddCurrentSessionChanged = 8, Mgr_AddSessionsChanged = 10;
    const int Ses_AppId = 6, Ses_TryGetMediaPropertiesAsync = 7, Ses_GetTimelineProperties = 8, Ses_GetPlaybackInfo = 9,
        Ses_TrySkipNext = 16, Ses_TrySkipPrevious = 17, Ses_TryTogglePlayPause = 20,
        Ses_AddTimeline = 25, Ses_RemoveTimeline = 26, Ses_AddPlayback = 27, Ses_RemovePlayback = 28,
        Ses_AddMedia = 29, Ses_RemoveMedia = 30;
    const int Props_Title = 6, Props_AlbumArtist = 8, Props_Artist = 9, Props_Thumbnail = 15;
    const int Info_Controls = 6, Info_PlaybackStatus = 7, StatusPlaying = 4;
    const int Ctl_IsNextEnabled = 12, Ctl_IsPreviousEnabled = 13;
    const int Time_Start = 6, Time_End = 7, Time_Position = 10, Time_LastUpdated = 11;
    const int StreamRef_OpenReadAsync = 6;

    IntPtr _mgr, _session;
    long _tokMedia, _tokPlayback, _tokTimeline;
    readonly IntPtr _onMedia, _onPlayback, _onTimeline, _onCurrent, _onSessions;
    readonly object _lock = new();
    int _version;

    public bool HasSession { get; private set; }
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string AppId { get; private set; } = "";
    public ImageSource? Art { get; private set; }
    public bool Playing { get; private set; }
    public bool CanPrevious { get; private set; }
    public bool CanNext { get; private set; }
    TimeSpan _position, _duration;
    DateTimeOffset _positionAt;

    /// <summary>Raised (on a background thread) whenever anything shown changes.</summary>
    public event Action? Changed;

    public MediaWatcher()
    {
        // Handlers live as long as the watcher (which lives as long as the dock).
        _onMedia = ComHandler.Create(IID_MediaPropertiesChanged, () => Task.Run(RefreshMedia));
        _onPlayback = ComHandler.Create(IID_PlaybackInfoChanged, () => { WithSession(RefreshPlayback); Changed?.Invoke(); });
        _onTimeline = ComHandler.Create(IID_TimelineChanged, () => { WithSession(RefreshTimeline); Changed?.Invoke(); });
        _onCurrent = ComHandler.Create(IID_CurrentSessionChanged, Attach);
        _onSessions = ComHandler.Create(IID_SessionsChanged, Attach);
    }

    public Task StartAsync() => Task.Run(() =>
    {
        IntPtr statics = WinRT.Factory(ManagerClass, IID_ManagerStatics);
        try { _mgr = WinRT.Await(WinRT.Obj(statics, Statics_RequestAsync)); }
        finally { Marshal.Release(statics); }
        if (_mgr == IntPtr.Zero) throw new InvalidOperationException("no media session manager");
        WinRT.AddHandler(_mgr, Mgr_AddCurrentSessionChanged, _onCurrent);
        WinRT.AddHandler(_mgr, Mgr_AddSessionsChanged, _onSessions);
        Attach();
    });

    void Attach()
    {
        lock (_lock)
        {
            IntPtr next = IntPtr.Zero;
            try { next = WinRT.Obj(_mgr, Mgr_GetCurrentSession); }
            catch (Exception ex) { App.Log("media session: " + ex.Message); }

            if (_session != IntPtr.Zero)
            {
                try
                {
                    WinRT.RemoveHandler(_session, Ses_RemoveMedia, _tokMedia);
                    WinRT.RemoveHandler(_session, Ses_RemovePlayback, _tokPlayback);
                    WinRT.RemoveHandler(_session, Ses_RemoveTimeline, _tokTimeline);
                }
                catch { }
                Marshal.Release(_session);
            }
            _session = next;
            HasSession = next != IntPtr.Zero;
            if (next == IntPtr.Zero)
            {
                Title = Artist = AppId = "";
                Art = null;
                Playing = false;
                Changed?.Invoke();
                return;
            }
            try { AppId = WinRT.Str(next, Ses_AppId); } catch { AppId = ""; }
            try
            {
                _tokMedia = WinRT.AddHandler(next, Ses_AddMedia, _onMedia);
                _tokPlayback = WinRT.AddHandler(next, Ses_AddPlayback, _onPlayback);
                _tokTimeline = WinRT.AddHandler(next, Ses_AddTimeline, _onTimeline);
            }
            catch (Exception ex) { App.Log("media events: " + ex.Message); }
            RefreshPlayback(next);
            RefreshTimeline(next);
        }
        Task.Run(RefreshMedia);
    }

    /// <summary>Runs <paramref name="action"/> with a reference to the current session that stays valid even if the session changes meanwhile.</summary>
    void WithSession(Action<IntPtr> action)
    {
        IntPtr s;
        lock (_lock)
        {
            s = _session;
            if (s == IntPtr.Zero) return;
            Marshal.AddRef(s);
        }
        try { action(s); }
        finally { Marshal.Release(s); }
    }

    void RefreshMedia() => WithSession(s =>
    {
        int version = Interlocked.Increment(ref _version);
        IntPtr props = IntPtr.Zero;
        try
        {
            props = WinRT.Await(WinRT.Obj(s, Ses_TryGetMediaPropertiesAsync));
            if (version != _version) return; // a newer song arrived meanwhile
            string title = "", artist = "";
            byte[]? art = null;
            if (props != IntPtr.Zero)
            {
                title = WinRT.Str(props, Props_Title);
                artist = WinRT.Str(props, Props_Artist);
                if (artist.Length == 0) artist = WinRT.Str(props, Props_AlbumArtist);
                IntPtr thumb = WinRT.Obj(props, Props_Thumbnail);
                if (thumb != IntPtr.Zero)
                {
                    try { art = ReadArt(thumb); }
                    finally { Marshal.Release(thumb); }
                }
            }
            if (version != _version) return;
            Title = title;
            Artist = artist;
            // Decode on the UI thread: no WPF dispatcher gets created on pool threads.
            Art = art == null ? null : Application.Current?.Dispatcher.Invoke(() => DecodeArt(art));
            if (version != _version) return;
            Changed?.Invoke();
        }
        catch (Exception ex) { App.Log("media: " + ex.Message); }
        finally { if (props != IntPtr.Zero) Marshal.Release(props); }
    });

    static byte[]? ReadArt(IntPtr streamRef)
    {
        IntPtr ras = IntPtr.Zero, stream = IntPtr.Zero;
        try
        {
            ras = WinRT.Await(WinRT.Obj(streamRef, StreamRef_OpenReadAsync));
            if (ras == IntPtr.Zero) return null;
            stream = WinRT.StreamOver(ras);
            using var ms = new MemoryStream();
            var buf = new byte[32 * 1024];
            int n;
            while (ms.Length < 16 << 20 && (n = WinRT.Read(stream, buf)) > 0) ms.Write(buf, 0, n);
            return ms.Length > 0 ? ms.ToArray() : null;
        }
        catch { return null; }
        finally
        {
            if (stream != IntPtr.Zero) Marshal.Release(stream);
            if (ras != IntPtr.Zero) Marshal.Release(ras);
        }
    }

    static ImageSource? DecodeArt(byte[] data)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 96; // small decode = tiny memory, still sharp at 40px
            bmp.StreamSource = new MemoryStream(data);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    void RefreshPlayback(IntPtr s)
    {
        IntPtr info = IntPtr.Zero, ctl = IntPtr.Zero;
        try
        {
            info = WinRT.Obj(s, Ses_GetPlaybackInfo);
            if (info == IntPtr.Zero) return;
            Playing = WinRT.Int(info, Info_PlaybackStatus) == StatusPlaying;
            ctl = WinRT.Obj(info, Info_Controls);
            CanPrevious = ctl != IntPtr.Zero && WinRT.Bool(ctl, Ctl_IsPreviousEnabled);
            CanNext = ctl != IntPtr.Zero && WinRT.Bool(ctl, Ctl_IsNextEnabled);
        }
        catch { }
        finally
        {
            if (ctl != IntPtr.Zero) Marshal.Release(ctl);
            if (info != IntPtr.Zero) Marshal.Release(info);
        }
    }

    void RefreshTimeline(IntPtr s)
    {
        IntPtr t = IntPtr.Zero;
        try
        {
            t = WinRT.Obj(s, Ses_GetTimelineProperties);
            if (t == IntPtr.Zero) return;
            _position = TimeSpan.FromTicks(WinRT.Long(t, Time_Position));
            _duration = TimeSpan.FromTicks(WinRT.Long(t, Time_End) - WinRT.Long(t, Time_Start));
            long updated = WinRT.Long(t, Time_LastUpdated); // FILETIME ticks (UTC)
            _positionAt = updated > 0 ? DateTimeOffset.FromFileTime(updated) : default;
        }
        catch { }
        finally { if (t != IntPtr.Zero) Marshal.Release(t); }
    }

    /// <summary>0–1, or -1 if the app doesn't report a timeline.</summary>
    public double Progress
    {
        get
        {
            if (_duration <= TimeSpan.Zero) return -1;
            var pos = _position;
            if (Playing && _positionAt != default) pos += DateTimeOffset.Now - _positionAt;
            return Math.Clamp(pos.TotalSeconds / _duration.TotalSeconds, 0, 1);
        }
    }

    public void PlayPause() => Command(Ses_TryTogglePlayPause);
    public void Next() => Command(Ses_TrySkipNext);
    public void Previous() => Command(Ses_TrySkipPrevious);

    void Command(int slot) => Task.Run(() => WithSession(s =>
    {
        try { WinRT.Wait(WinRT.Obj(s, slot), 5000); } catch { }
    }));

    /// <summary>A friendly app name for the tooltip ("Spotify.exe" → "Spotify").</summary>
    public string AppName
    {
        get
        {
            string id = AppId;
            int bang = id.IndexOf('!');
            if (bang >= 0) id = id[(bang + 1)..];
            if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
            return id switch
            {
                "chrome" => "Chrome",
                "MSEdge" => "Edge",
                "308046B0AF4A39CB" => "Firefox",
                _ => id,
            };
        }
    }
}

/// <summary>Minimal Windows Runtime calls over raw COM vtables (no projection assembly).</summary>
internal static unsafe class WinRT
{
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr classId, in Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int length, out IntPtr hstring);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] static extern char* WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
    [DllImport("shcore.dll")] static extern int CreateStreamOverRandomAccessStream(IntPtr randomAccessStream, in Guid iid, out IntPtr stream);

    static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");
    static readonly Guid IID_IStream = new("0000000c-0000-0000-C000-000000000046");

    static IntPtr Fn(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

    public static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    public static IntPtr Factory(string runtimeClass, Guid iid)
    {
        Check(WindowsCreateString(runtimeClass, runtimeClass.Length, out var name));
        try
        {
            Check(RoGetActivationFactory(name, iid, out var factory));
            return factory;
        }
        finally { WindowsDeleteString(name); }
    }

    /// <summary>Calls a method that returns an interface pointer (may be zero for null). The caller releases it.</summary>
    public static IntPtr Obj(IntPtr obj, int slot)
    {
        IntPtr result;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(obj, slot))(obj, &result));
        return result;
    }

    public static string Str(IntPtr obj, int slot)
    {
        IntPtr h;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Fn(obj, slot))(obj, &h));
        if (h == IntPtr.Zero) return "";
        try
        {
            char* chars = WindowsGetStringRawBuffer(h, out uint length);
            return chars == null ? "" : new string(chars, 0, (int)length);
        }
        finally { WindowsDeleteString(h); }
    }

    public static bool Bool(IntPtr obj, int slot)
    {
        byte value;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Fn(obj, slot))(obj, &value));
        return value != 0;
    }

    public static int Int(IntPtr obj, int slot)
    {
        int value;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Fn(obj, slot))(obj, &value));
        return value;
    }

    /// <summary>Int64 results: TimeSpan (100 ns ticks), DateTime (FILETIME ticks).</summary>
    public static long Long(IntPtr obj, int slot)
    {
        long value;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Fn(obj, slot))(obj, &value));
        return value;
    }

    public static long AddHandler(IntPtr obj, int slot, IntPtr handler)
    {
        long token;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)Fn(obj, slot))(obj, handler, &token));
        return token;
    }

    public static void RemoveHandler(IntPtr obj, int slot, long token)
    {
        if (token != 0) ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Fn(obj, slot))(obj, token);
    }

    /// <summary>Waits for an IAsyncOperation to finish (releasing it) and returns its AsyncStatus.</summary>
    public static int Wait(IntPtr op, int timeoutMs = 10000)
    {
        if (op == IntPtr.Zero) return 3;
        try { return WaitCore(op, timeoutMs); }
        finally { Marshal.Release(op); }
    }

    /// <summary>Waits for an IAsyncOperation&lt;interface&gt; and returns its result (the caller releases it); releases the operation.</summary>
    public static IntPtr Await(IntPtr op, int timeoutMs = 10000)
    {
        if (op == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            WaitCore(op, timeoutMs);
            return Obj(op, 8); // IAsyncOperation<T>.GetResults
        }
        finally { Marshal.Release(op); }
    }

    // The operations used here finish in a few milliseconds, so a short backing-off poll is simpler
    // (and cheaper) than wiring up a completion delegate per result type.
    static int WaitCore(IntPtr op, int timeoutMs)
    {
        Check(Marshal.QueryInterface(op, in IID_IAsyncInfo, out var info));
        try
        {
            var clock = Stopwatch.StartNew();
            int delay = 1;
            while (true)
            {
                int status = Int(info, 7); // IAsyncInfo.Status
                if (status == 1) return status; // Completed
                if (status == 2) throw new OperationCanceledException();
                if (status == 3) { Check(Int(info, 8)); throw new InvalidOperationException(); } // ErrorCode
                if (clock.ElapsedMilliseconds > timeoutMs)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(info, 9))(info); // Cancel
                    throw new TimeoutException();
                }
                Thread.Sleep(delay);
                delay = Math.Min(delay * 2, 50);
            }
        }
        finally { Marshal.Release(info); }
    }

    /// <summary>A COM IStream over a WinRT IRandomAccessStream. The caller releases it.</summary>
    public static IntPtr StreamOver(IntPtr randomAccessStream)
    {
        Check(CreateStreamOverRandomAccessStream(randomAccessStream, IID_IStream, out var stream));
        return stream;
    }

    /// <summary>ISequentialStream.Read; returns the number of bytes read (0 at the end).</summary>
    public static int Read(IntPtr stream, byte[] buffer)
    {
        uint read = 0;
        fixed (byte* b = buffer)
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint*, int>)Fn(stream, 3))(stream, b, (uint)buffer.Length, &read));
        return (int)read;
    }
}

/// <summary>
/// A tiny native COM object that Windows can call back: a WinRT event delegate
/// (TypedEventHandler&lt;S, A&gt;, Invoke in slot 3). Agile and free-threaded, like C++/WinRT delegates.
/// </summary>
internal static unsafe class ComHandler
{
    [StructLayout(LayoutKind.Sequential)]
    struct Obj
    {
        public IntPtr Vtbl;
        public int Refs;
        public IntPtr Target; // GCHandle to the Action
        public Guid Iid;
        public IntPtr Ftm;    // free-threaded marshaler, created on demand
    }

    [DllImport("ole32.dll")] static extern int CoCreateFreeThreadedMarshaler(IntPtr outer, out IntPtr marshaler);

    static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    static readonly Guid IID_IAgileObject = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
    static readonly Guid IID_IMarshal = new("00000003-0000-0000-C000-000000000046");
    const int E_NOINTERFACE = unchecked((int)0x80004002);

    static readonly IntPtr* Vtbl = CreateVtbl();

    static IntPtr* CreateVtbl()
    {
        var v = (IntPtr*)NativeMemory.Alloc((nuint)(4 * sizeof(IntPtr)));
        v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<Obj*, Guid*, IntPtr*, int>)&QueryInterface;
        v[1] = (IntPtr)(delegate* unmanaged[Stdcall]<Obj*, uint>)&AddRef;
        v[2] = (IntPtr)(delegate* unmanaged[Stdcall]<Obj*, uint>)&Release;
        v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<Obj*, IntPtr, IntPtr, int>)&Invoke;
        return v;
    }

    /// <summary>Creates a delegate object implementing <paramref name="iid"/>, holding one reference for the caller.</summary>
    public static IntPtr Create(Guid iid, Action callback)
    {
        var o = (Obj*)NativeMemory.AllocZeroed((nuint)sizeof(Obj));
        o->Vtbl = (IntPtr)Vtbl;
        o->Refs = 1;
        o->Target = GCHandle.ToIntPtr(GCHandle.Alloc(callback));
        o->Iid = iid;
        return (IntPtr)o;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int QueryInterface(Obj* self, Guid* iid, IntPtr* result)
    {
        if (*iid == IID_IUnknown || *iid == self->Iid || *iid == IID_IAgileObject)
        {
            Interlocked.Increment(ref self->Refs);
            *result = (IntPtr)self;
            return 0;
        }
        if (*iid == IID_IMarshal)
        {
            if (self->Ftm == IntPtr.Zero && CoCreateFreeThreadedMarshaler((IntPtr)self, out var ftm) >= 0 &&
                Interlocked.CompareExchange(ref self->Ftm, ftm, IntPtr.Zero) != IntPtr.Zero)
                Marshal.Release(ftm);
            if (self->Ftm != IntPtr.Zero)
            {
                int hr = Marshal.QueryInterface(self->Ftm, in IID_IMarshal, out var marshal);
                *result = marshal;
                return hr;
            }
        }
        *result = IntPtr.Zero;
        return E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint AddRef(Obj* self) => (uint)Interlocked.Increment(ref self->Refs);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static uint Release(Obj* self)
    {
        int n = Interlocked.Decrement(ref self->Refs);
        if (n == 0)
        {
            GCHandle.FromIntPtr(self->Target).Free();
            if (self->Ftm != IntPtr.Zero) Marshal.Release(self->Ftm);
            NativeMemory.Free(self);
        }
        return (uint)n;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Invoke(Obj* self, IntPtr sender, IntPtr args)
    {
        try { ((Action)GCHandle.FromIntPtr(self->Target).Target!)(); }
        catch (Exception ex) { App.Log("media event: " + ex.Message); }
        return 0;
    }
}
