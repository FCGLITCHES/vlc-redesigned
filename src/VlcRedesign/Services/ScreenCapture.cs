using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using global::Windows.Graphics;
using global::Windows.Graphics.Capture;
using global::Windows.Graphics.DirectX;
using global::Windows.Graphics.DirectX.Direct3D11;

namespace VlcRedesign.Services;

/// <summary>A monitor: <paramref name="Number"/> is n of \\.\DISPLAYn; <paramref name="Bounds"/> in physical pixels on the virtual desktop.</summary>
public sealed record ScreenInfo(int Number, string DeviceName, IntPtr Monitor, Int32Rect Bounds, bool Primary);

/// <summary>
/// Screenshots of whole screens through Windows.Graphics.Capture, which reads the composed desktop on the GPU and so
/// includes hardware-overlay video (MPO) that GDI's BitBlt shows black. Several screens come out as one picture laid
/// out as on the desktop; the gaps of their bounding box are black.
/// </summary>
public static unsafe partial class ScreenCapture
{
    private static readonly Lazy<bool> Supported = new(() =>
    {
        try { return GraphicsCaptureSession.IsSupported(); }
        catch { return false; }
    });

    /// <summary>Windows.Graphics.Capture is available (Windows 10 1903 and later).</summary>
    public static bool IsSupported => Supported.Value;

    /// <summary>The monitors, by display number.</summary>
    public static IReadOnlyList<ScreenInfo> Screens()
    {
        var list = new List<ScreenInfo>();
        var handle = GCHandle.Alloc(list);
        // Per-monitor aware for the call, so the rectangles are physical pixels whatever the process's DPI mode.
        var old = SetThreadDpiAwarenessContext(-4); // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2
        try { EnumDisplayMonitors(0, null, &OnMonitor, GCHandle.ToIntPtr(handle)); }
        finally
        {
            if (old != 0) SetThreadDpiAwarenessContext(old);
            handle.Free();
        }
        list.Sort((a, b) => a.Number.CompareTo(b.Number));
        return list;
    }

    [UnmanagedCallersOnly]
    private static int OnMonitor(IntPtr monitor, IntPtr dc, RECT* clip, IntPtr data)
    {
        var list = (List<ScreenInfo>)GCHandle.FromIntPtr(data).Target!;
        var info = new MONITORINFOEXW { cbSize = sizeof(MONITORINFOEXW) };
        if (GetMonitorInfoW(monitor, &info) == 0) return 1;
        string device = new(info.szDevice);
        var digits = device.AsSpan(device.LastIndexOf("DISPLAY", StringComparison.OrdinalIgnoreCase) is var i and >= 0 ? i + 7 : device.Length);
        int number = int.TryParse(digits, out var n) ? n : list.Count + 1;
        var r = info.rcMonitor;
        list.Add(new ScreenInfo(number, device, monitor, new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), (info.dwFlags & 1) != 0));
        return 1;
    }

    /// <summary>
    /// The windows a person would call windows: visible, titled, not cloaked (other virtual desktops, suspended Store
    /// apps), not tool windows and not minimised; front to back. <paramref name="except"/> is left out.
    /// </summary>
    public static IReadOnlyList<WindowInfo> Windows(IntPtr except = 0)
    {
        var list = new List<WindowInfo>();
        var handle = GCHandle.Alloc(list);
        try { EnumWindows(&OnWindow, GCHandle.ToIntPtr(handle)); }
        finally { handle.Free(); }
        list.RemoveAll(w => w.Handle == except);
        return list;
    }

    [UnmanagedCallersOnly]
    private static int OnWindow(IntPtr hwnd, IntPtr data)
    {
        if (IsWindowVisible(hwnd) == 0 || IsIconic(hwnd) != 0) return 1;
        if ((GetWindowLongPtrW(hwnd, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return 1;
        int cloaked = 0;
        if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, &cloaked, sizeof(int)) >= 0 && cloaked != 0) return 1;
        int length = GetWindowTextLengthW(hwnd);
        if (length == 0) return 1;
        var text = new char[length + 1];
        fixed (char* t = text) GetWindowTextW(hwnd, t, text.Length);
        var title = new string(text, 0, Math.Min(length, text.Length - 1)).Trim();
        if (title.Length == 0 || title == "Program Manager") return 1;
        if (WindowBounds(hwnd) is not { Width: > 16, Height: > 16 } bounds) return 1;
        ((List<WindowInfo>)GCHandle.FromIntPtr(data).Target!).Add(new WindowInfo(hwnd, title, bounds));
        return 1;
    }

    /// <summary>A window's rectangle on screen without its invisible resize borders, in physical pixels; null when it's gone.</summary>
    public static Int32Rect? WindowBounds(IntPtr hwnd)
    {
        RECT r;
        var old = SetThreadDpiAwarenessContext(-4);
        try
        {
            if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, &r, sizeof(RECT)) < 0 && GetWindowRect(hwnd, &r) == 0) return null;
        }
        finally
        {
            if (old != 0) SetThreadDpiAwarenessContext(old);
        }
        return new Int32Rect(r.Left, r.Top, Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top));
    }

    /// <summary>
    /// One picture of <paramref name="screens"/> (Bgr32, frozen), or null when capture fails. Runs on the thread pool;
    /// safe to await from the UI thread.
    /// </summary>
    public static Task<BitmapSource?> CaptureAsync(IReadOnlyList<ScreenInfo> screens, bool cursor, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            if (screens.Count == 0 || !IsSupported) return null;
            try
            {
                using var c = ScreenCompositor.Create(screens, cursor, padEven: false);
                // Each screen delivers its first frame straight after capture starts.
                if (!c.WaitForScreens(TimeSpan.FromSeconds(3), ct) && !c.AnyArrived) return null;
                int w = c.Width, h = c.Height, stride = w * 4;
                var pixels = new byte[stride * h];
                fixed (byte* dst = pixels)
                {
                    byte* d = dst;
                    c.Read((src, pitch) =>
                    {
                        for (int y = 0; y < h; y++) Buffer.MemoryCopy(src + (nint)y * pitch, d + (nint)y * stride, stride, stride);
                    }, force: true);
                }
                var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                bmp.Freeze();
                return (BitmapSource?)bmp;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                Diagnostics.Note("screenshot failed: " + e.Message);
                return null;
            }
        }, ct);

    // ---- Win32 -----------------------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        public fixed char szDevice[32];
    }

    [LibraryImport("user32.dll")]
    private static partial int EnumDisplayMonitors(IntPtr dc, RECT* clip, delegate* unmanaged<IntPtr, IntPtr, RECT*, IntPtr, int> callback, IntPtr data);

    [LibraryImport("user32.dll")]
    private static partial int GetMonitorInfoW(IntPtr monitor, MONITORINFOEXW* info);

    [LibraryImport("user32.dll")]
    private static partial IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [LibraryImport("user32.dll")]
    private static partial int EnumWindows(delegate* unmanaged<IntPtr, IntPtr, int> callback, IntPtr data);

    [LibraryImport("user32.dll")]
    private static partial int IsWindowVisible(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial int IsIconic(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(IntPtr hwnd, int index);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextLengthW(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowTextW(IntPtr hwnd, char* text, int max);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowRect(IntPtr hwnd, RECT* rect);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(IntPtr hwnd, int attribute, void* value, int size);
}

/// <summary>A top-level window that can be recorded; <paramref name="Bounds"/> in physical pixels.</summary>
public sealed record WindowInfo(IntPtr Handle, string Title, Int32Rect Bounds);

/// <summary>
/// Captures several screens (or a rectangle of them, or one window) with Windows.Graphics.Capture and composes their
/// latest frames on the GPU into one BGRA texture the size of their bounding box. Frames arrive on capture worker
/// threads (free-threaded pools); the owner reads the composition back through a staging texture from one thread at a time.
/// </summary>
internal sealed unsafe partial class ScreenCompositor : IDisposable
{
    public delegate void PixelSink(byte* data, int pitch);

    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid IID_IGraphicsCaptureSession3 = new("f2cdd966-22ae-5ea1-9596-3a289344c3be");
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;

    private sealed class Source
    {
        /// <summary>Where the source's top-left lands in the composition; negative when cropped away.</summary>
        public int X, Y;
        public int MaxWidth = int.MaxValue, MaxHeight = int.MaxValue;
        public SizeInt32 LastContent;
        public GraphicsCaptureItem? Item;
        public Direct3D11CaptureFramePool? Pool;
        public GraphicsCaptureSession? Session;
        public SizeInt32 PoolSize;
        public bool Arrived;
    }

    private readonly object _lock = new();
    private readonly List<Source> _sources = [];
    private readonly ManualResetEventSlim _allArrived = new();
    private IntPtr _device, _context, _composite, _staging, _black;
    private IDirect3DDevice? _winrt;
    private long _version, _readVersion = -1;
    private int _waiting;
    private bool _disposed;

    public int Width { get; }
    public int Height { get; }
    public bool AnyArrived { get { lock (_lock) return _sources.Any(s => s.Arrived); } }
    /// <summary>A captured window closed or a screen went away; raised on a capture thread.</summary>
    public event Action? Closed;

    private ScreenCompositor(int width, int height)
    {
        Width = width;
        Height = height;
    }

    /// <summary>
    /// Starts capturing; the composition is <paramref name="screens"/>' bounding box, or just <paramref name="area"/> of
    /// them (physical pixels on the virtual desktop), padded to even sizes if asked.
    /// </summary>
    public static ScreenCompositor Create(IReadOnlyList<ScreenInfo> screens, bool cursor, bool padEven, Int32Rect? area = null)
    {
        if (area is { } a)
            screens = screens.Where(s => s.Bounds.X < a.X + a.Width && a.X < s.Bounds.X + s.Bounds.Width
                && s.Bounds.Y < a.Y + a.Height && a.Y < s.Bounds.Y + s.Bounds.Height).ToList();
        if (screens.Count == 0) throw new ArgumentException("No screen to capture");
        int left = screens.Min(s => s.Bounds.X), top = screens.Min(s => s.Bounds.Y);
        int w = screens.Max(s => s.Bounds.X + s.Bounds.Width) - left, h = screens.Max(s => s.Bounds.Y + s.Bounds.Height) - top;
        if (area is { } r) (left, top, w, h) = (r.X, r.Y, r.Width, r.Height);
        var c = Begin(w, h, padEven, screens.Count);
        try
        {
            foreach (var screen in screens)
                c.Add(new Source
                {
                    X = screen.Bounds.X - left, Y = screen.Bounds.Y - top, MaxWidth = screen.Bounds.Width, MaxHeight = screen.Bounds.Height,
                }, CreateItem(screen.Monitor, window: false), cursor);
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts capturing one window at the size it has now: if it grows later the rest is cut off, if it shrinks the
    /// remainder is black.
    /// </summary>
    public static ScreenCompositor ForWindow(IntPtr window, bool cursor, bool padEven)
    {
        var item = CreateItem(window, window: true);
        var c = Begin(Math.Max(2, item.Size.Width), Math.Max(2, item.Size.Height), padEven, 1);
        try
        {
            c._black = D3D11.CreateTexture(c._device, c.Width, c.Height, staging: false);
            c.Add(new Source(), item, cursor);
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    private static ScreenCompositor Begin(int w, int h, bool padEven, int sources)
    {
        if (padEven) { w += w & 1; h += h & 1; }
        var c = new ScreenCompositor(w, h);
        try
        {
            D3D11.CreateDevice(out c._device, out c._context, out var winrt);
            c._winrt = winrt;
            c._composite = D3D11.CreateTexture(c._device, w, h, staging: false);
            c._staging = D3D11.CreateTexture(c._device, w, h, staging: true);
            c._waiting = sources;
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    private void Add(Source s, GraphicsCaptureItem item, bool cursor)
    {
        lock (_lock) _sources.Add(s);
        s.Item = item;
        s.PoolSize = item.Size;
        s.Pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrt, Format, 2, s.PoolSize);
        s.Session = s.Pool.CreateCaptureSession(item);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) s.Session.IsCursorCaptureEnabled = cursor;
        HideBorder(s.Session);
        s.Pool.FrameArrived += (pool, _) => OnFrame(s);
        item.Closed += (_, _) =>
        {
            lock (_lock) if (_disposed) return;
            Closed?.Invoke();
        };
        s.Session.StartCapture();
    }

    /// <summary>Waits until every screen has delivered a frame; false on timeout.</summary>
    public bool WaitForScreens(TimeSpan timeout, CancellationToken ct = default) => _allArrived.Wait(timeout, ct);

    /// <summary>
    /// Copies the composition to the staging texture and hands its pixels to <paramref name="sink"/> while mapped.
    /// Skipped (false) when nothing changed since the last read, unless forced. One reader thread at a time.
    /// </summary>
    public bool Read(PixelSink sink, bool force = false)
    {
        D3D11.Mapped m;
        lock (_lock)
        {
            if (_disposed || (!force && _version == _readVersion)) return false;
            _readVersion = _version;
            D3D11.CopyResource(_context, _staging, _composite);
            m = D3D11.Map(_context, _staging);
        }
        // The staging texture is only touched by the reader, so frames keep landing while the pixels are used.
        try { sink(m.Data, (int)m.RowPitch); }
        finally
        {
            lock (_lock) D3D11.Unmap(_context, _staging);
        }
        return true;
    }

    private void OnFrame(Source s)
    {
        try
        {
            SizeInt32 size;
            using (var frame = s.Pool?.TryGetNextFrame())
            {
                if (frame == null) return;
                size = frame.ContentSize;
                lock (_lock)
                {
                    if (_disposed) return;
                    using var surface = frame.Surface;
                    var tex = D3D11.TextureOf(surface);
                    try
                    {
                        var d = D3D11.Describe(tex);
                        // A window that shrank leaves no stale picture behind.
                        if (_black != 0 && s.Arrived && (size.Width != s.LastContent.Width || size.Height != s.LastContent.Height))
                            D3D11.CopyResource(_context, _composite, _black);
                        s.LastContent = size;
                        // A screen whose content outgrew its rectangle (a mode change mid-capture) is clipped to it, and
                        // whatever lies outside a recorded area is cropped away.
                        int sx = Math.Max(0, -s.X), sy = Math.Max(0, -s.Y), dx = Math.Max(0, s.X), dy = Math.Max(0, s.Y);
                        int w = Math.Min(Math.Min(Math.Min(size.Width, (int)d.Width), s.MaxWidth) - sx, Width - dx);
                        int h = Math.Min(Math.Min(Math.Min(size.Height, (int)d.Height), s.MaxHeight) - sy, Height - dy);
                        if (w > 0 && h > 0)
                            D3D11.CopyRegion(_context, _composite, dx, dy, tex,
                                new D3D11.Box { Left = (uint)sx, Top = (uint)sy, Right = (uint)(sx + w), Bottom = (uint)(sy + h), Back = 1 });
                    }
                    finally { Com.Release(tex); }
                    _version++;
                    if (!s.Arrived)
                    {
                        s.Arrived = true;
                        if (--_waiting == 0) _allArrived.Set();
                    }
                }
            }
            // The monitor changed resolution: frames keep the pool's size until it is recreated.
            if (size.Width > 0 && size.Height > 0 && (size.Width != s.PoolSize.Width || size.Height != s.PoolSize.Height))
                lock (_lock)
                {
                    if (_disposed || s.Pool == null) return;
                    s.PoolSize = size;
                    s.Pool.Recreate(_winrt!, Format, 2, size);
                }
        }
        catch (Exception e)
        {
            // Capture is closing, or the device was lost; the last composed frame stays. Never thrown into WGC's thread.
            if (e is not ObjectDisposedException) Diagnostics.Note("screen capture frame: " + e.Message);
        }
    }

    private static GraphicsCaptureItem CreateItem(IntPtr handle, bool window)
    {
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        IntPtr hs = 0, factory = 0, item = 0;
        try
        {
            Com.Check(WindowsCreateString(cls, (uint)cls.Length, &hs), "WindowsCreateString");
            var iid = IID_IGraphicsCaptureItemInterop;
            Com.Check(RoGetActivationFactory(hs, &iid, &factory), "RoGetActivationFactory");
            var itemIid = IID_IGraphicsCaptureItem;
            // IGraphicsCaptureItemInterop::CreateForWindow / CreateForMonitor
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Com.Slot(factory, window ? 3 : 4))(factory, handle, &itemIid, &item),
                window ? "CreateForWindow" : "CreateForMonitor");
            return GraphicsCaptureItem.FromAbi(item);
        }
        finally
        {
            Com.Release(item);
            Com.Release(factory);
            if (hs != 0) WindowsDeleteString(hs);
        }
    }

    // Windows 11 can drop the yellow "being captured" frame (IGraphicsCaptureSession3.IsBorderRequired); older
    // systems don't have the interface and keep it.
    private static void HideBorder(GraphicsCaptureSession session)
    {
        try
        {
            var abi = ((WinRT.IWinRTObject)session).NativeObject.ThisPtr;
            if (!Com.TryQuery(abi, IID_IGraphicsCaptureSession3, out var s3)) return;
            ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Com.Slot(s3, 7))(s3, 0); // put_IsBorderRequired(false)
            Com.Release(s3);
        }
        catch { }
    }

    public void Dispose()
    {
        List<Source> sources;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            sources = [.. _sources];
            _sources.Clear();
        }
        foreach (var s in sources)
        {
            try { s.Session?.Dispose(); } catch { }
            try { s.Pool?.Dispose(); } catch { }
            s.Session = null;
            s.Pool = null;
            s.Item = null;
        }
        lock (_lock)
        {
            Com.Release(_staging);
            Com.Release(_black);
            Com.Release(_composite);
            Com.Release(_context);
            Com.Release(_device);
            _staging = _black = _composite = _context = _device = 0;
        }
        try { _winrt?.Dispose(); } catch { }
        _winrt = null;
        _allArrived.Dispose();
    }

    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string source, uint length, IntPtr* hstring);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(IntPtr hstring);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(IntPtr classId, Guid* iid, IntPtr* factory);
}
