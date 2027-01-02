using Avalonia;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.VisualTree;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AvContext = Avalonia.Media.DrawingContext;

namespace System.Windows.Media
{
    public static class ColorConverter
    {
        public static object? ConvertFromString(string s) => Color.TryParse(s, out var c) ? c : throw new FormatException("Not a colour: " + s);
    }

    public enum TextFormattingMode { Ideal, Display }
    public enum BitmapScalingMode { Unspecified, LowQuality, HighQuality, Linear = LowQuality, Fant = HighQuality, NearestNeighbor }

    public static class TextOptions
    {
        public static void SetTextFormattingMode(AvaloniaObject o, TextFormattingMode m) { }
    }

    public static class RenderOptions
    {
        public static void SetBitmapScalingMode(AvaloniaObject o, BitmapScalingMode m)
        {
            if (o is Avalonia.Visual v)
                Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(v, m switch
                {
                    BitmapScalingMode.HighQuality => BitmapInterpolationMode.HighQuality,
                    BitmapScalingMode.NearestNeighbor => BitmapInterpolationMode.None,
                    _ => BitmapInterpolationMode.LowQuality,
                });
        }
    }

    public readonly record struct DpiScale(double DpiScaleX, double DpiScaleY) { public double PixelsPerDip => DpiScaleY; }

    public static class VisualTreeHelper
    {
        public static AvaloniaObject? GetParent(AvaloniaObject d) => (d as Avalonia.Visual)?.GetVisualParent();
        public static int GetChildrenCount(AvaloniaObject d) => d is Avalonia.Visual v ? v.GetVisualChildren().Count() : 0;
        public static AvaloniaObject GetChild(AvaloniaObject d, int i) => ((Avalonia.Visual)d).GetVisualChildren().ElementAt(i);
        public static DpiScale GetDpi(Avalonia.Visual v) { double s = TopLevel.GetTopLevel(v)?.RenderScaling ?? 1; return new(s, s); }
        public static HitTestResult? HitTest(Avalonia.Visual v, Point p) => v.GetVisualAt(p) is { } hit ? new PointHitTestResult(hit, p) : null;
    }

    public abstract class HitTestResult(Avalonia.Visual hit) { public Avalonia.Visual VisualHit { get; } = hit; }
    public sealed class PointHitTestResult(Avalonia.Visual hit, Point at) : HitTestResult(hit) { public Point PointHit { get; } = at; }
    public sealed class PointHitTestParameters(Point at) { public Point HitPoint { get; } = at; }

    /// <summary>WPF's constructor; the scale it asks for is the renderer's business here.</summary>
    public class FormattedText(string text, CultureInfo culture, FlowDirection flow, Typeface face, double size, IBrush brush)
        : Avalonia.Media.FormattedText(text, culture, flow, face, size, brush)
    {
        public FormattedText(string text, CultureInfo culture, FlowDirection flow, Typeface face, double size, IBrush brush, double pixelsPerDip) : this(text, culture, flow, face, size, brush) { }
    }

    public sealed class StreamGeometry : Avalonia.Media.StreamGeometry
    {
        public new StreamGeometryContext Open() => new(base.Open());
    }

    public sealed class StreamGeometryContext(Avalonia.Media.StreamGeometryContext inner) : IDisposable
    {
        private bool _open, _closed;
        public void BeginFigure(Point start, bool isFilled, bool isClosed)
        {
            End();
            inner.BeginFigure(start, isFilled);
            (_open, _closed) = (true, isClosed);
        }
        public void LineTo(Point p, bool stroked, bool smooth) => inner.LineTo(p, stroked);
        public void PolyLineTo(IList<Point> points, bool stroked, bool smooth) { foreach (var p in points) inner.LineTo(p, stroked); }
        public void BezierTo(Point a, Point b, Point end, bool stroked, bool smooth) => inner.CubicBezierTo(a, b, end, stroked);
        public void QuadraticBezierTo(Point a, Point end, bool stroked, bool smooth) => inner.QuadraticBezierTo(a, end, stroked);
        public void ArcTo(Point p, Size size, double angle, bool large, SweepDirection sweep, bool stroked, bool smooth) => inner.ArcTo(p, size, angle, large, sweep, stroked);
        private void End() { if (_open) inner.EndFigure(_closed); _open = false; }
        public void Dispose() { End(); inner.Dispose(); }
    }

    /// <summary>
    /// WPF's push and pop over Avalonia's drawing context. Without a context it keeps what is drawn, to be played back:
    /// Avalonia's own recorder can't hold pictures.
    /// </summary>
    public sealed class DrawingContext : IDisposable
    {
        private readonly Stack<IDisposable> _pushed = new();
        private readonly AvContext _to = null!;
        private readonly List<Action<DrawingContext>>? _tape;
        private readonly Action? _closed;

        public DrawingContext(AvContext to) => _to = to;
        internal DrawingContext(List<Action<DrawingContext>> tape, Action closed) => (_tape, _closed) = (tape, closed);

        private bool Kept(Action<DrawingContext> call)
        {
            _tape?.Add(call);
            return _tape != null;
        }

        public void DrawRectangle(IBrush? fill, IPen? pen, Rect r)
        {
            if (r.Width >= 0 && r.Height >= 0 && !Kept(d => d.DrawRectangle(fill, pen, r))) _to.DrawRectangle(fill, pen, r);
        }

        public void DrawRoundedRectangle(IBrush? fill, IPen? pen, Rect r, double rx, double ry)
        {
            if (r.Width <= 0 || r.Height <= 0 || Kept(d => d.DrawRoundedRectangle(fill, pen, r, rx, ry))) return;
            // WPF never lets a corner take more than half a side.
            rx = Math.Max(0, Math.Min(rx, r.Width / 2));
            ry = Math.Max(0, Math.Min(ry, r.Height / 2));
            if (Picture(fill, () => new RectangleGeometry(r, rx, ry))) fill = null;
            _to.DrawRectangle(fill, pen, r, rx, ry);
        }

        public void DrawEllipse(IBrush? fill, IPen? pen, Point c, double rx, double ry)
        {
            if (Kept(d => d.DrawEllipse(fill, pen, c, rx, ry))) return;
            if (Picture(fill, () => new EllipseGeometry(new Rect(c.X - rx, c.Y - ry, rx * 2, ry * 2)))) fill = null;
            _to.DrawEllipse(fill, pen, c, rx, ry);
        }

        /// <summary>A picture filling a shape is drawn as a picture cut to it: a picture brush lands beside shapes left of or above the origin on scaled screens.</summary>
        private bool Picture(IBrush? fill, Func<Geometry> outline)
        {
            if (fill is not ImageBrush { Source: IImage image, Stretch: Stretch.UniformToFill }) return false;
            var shape = outline();
            var to = shape.Bounds;
            double k = Math.Min(image.Size.Width / to.Width, image.Size.Height / to.Height);
            var part = new Size(to.Width * k, to.Height * k);
            using (_to.PushRenderOptions(new Avalonia.Media.RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            using (_to.PushGeometryClip(shape))
                _to.DrawImage(image, new Rect(new Point((image.Size.Width - part.Width) / 2, (image.Size.Height - part.Height) / 2), part), to);
            return true;
        }

        public void DrawLine(IPen pen, Point a, Point b) { if (!Kept(d => d.DrawLine(pen, a, b))) _to.DrawLine(pen, a, b); }
        public void DrawGeometry(IBrush? fill, IPen? pen, Geometry g) { if (!Kept(d => d.DrawGeometry(fill, pen, g))) _to.DrawGeometry(Picture(fill, () => g) ? null : fill, pen, g); }
        public void DrawImage(IImage image, Rect r) { if (r.Width > 0 && r.Height > 0 && !Kept(d => d.DrawImage(image, r))) _to.DrawImage(image, new Rect(image.Size), r); }
        public void DrawText(Avalonia.Media.FormattedText t, Point at) { if (!Kept(d => d.DrawText(t, at))) _to.DrawText(t, at); }
        public void DrawDrawing(Avalonia.Media.Drawing drawing) { if (!Kept(d => d.DrawDrawing(drawing))) drawing.Draw(_to); }

        public void PushClip(Geometry g)
        {
            if (Kept(d => d.PushClip(g))) return;
            if (g is RectangleGeometry { Transform: null } r)
                _pushed.Push(r.RadiusX > 0 ? _to.PushClip(new RoundedRect(r.Rect, r.RadiusX, r.RadiusY)) : _to.PushClip(r.Rect));
            else _pushed.Push(_to.PushGeometryClip(g));
        }
        public void PushTransform(ITransform t) { var m = t.Value; if (!Kept(d => d.Push(m))) Push(m); }
        private void Push(Avalonia.Matrix m) => _pushed.Push(_to.PushTransform(m));
        public void PushOpacity(double o) { if (!Kept(d => d.PushOpacity(o))) _pushed.Push(_to.PushOpacity(o)); }
        public void Pop() { if (!Kept(d => d.Pop())) _pushed.Pop().Dispose(); }

        public void Dispose()
        {
            while (_pushed.Count > 0) _pushed.Pop().Dispose();
            _closed?.Invoke();
        }
    }
    public sealed class BitmapCache(double scale = 1)
    {
        public double RenderAtScale { get; set; } = scale;
        public bool SnapsToDevicePixels { get; set; }
        public bool EnableClearType { get; set; }
    }

    /// <summary>A layer drawn once and then only moved: what it drew is kept and played back.</summary>
    public sealed class DrawingVisual : Avalonia.Controls.Control
    {
        private List<Action<DrawingContext>>? _drawn;
        public DrawingVisual() { RenderTransformOrigin = RelativePoint.TopLeft; IsHitTestVisible = false; }
        public new BitmapCache? CacheMode { get; set; }
        public Avalonia.Media.Transform? Transform { get => RenderTransform as Avalonia.Media.Transform; set => RenderTransform = value; }
        public DrawingContext RenderOpen()
        {
            var tape = new List<Action<DrawingContext>>();
            return new DrawingContext(tape, () => { _drawn = tape; InvalidateVisual(); });
        }
        public override void Render(AvContext context)
        {
            if (_drawn == null) return;
            using var dc = new DrawingContext(context);
            foreach (var call in _drawn) call(dc);
        }
    }

    public sealed class RenderingEventArgs(TimeSpan at) : EventArgs { public TimeSpan RenderingTime { get; } = at; }

    /// <summary>A tick per drawn frame, only while something listens.</summary>
    public static class CompositionTarget
    {
        private static EventHandler? _rendering;
        private static bool _asked;
        private static readonly Diagnostics.Stopwatch Clock = Diagnostics.Stopwatch.StartNew();

        public static event EventHandler? Rendering
        {
            add { _rendering += value; Ask(); }
            remove { _rendering -= value; }
        }

        private static void Ask()
        {
            if (_asked || _rendering == null) return;
            _asked = true;
            if (VlcRedesign.Platform.Lifetime.Main is { IsVisible: true, WindowState: not Avalonia.Controls.WindowState.Minimized } top) top.RequestAnimationFrame(Tick);
            // No window on screen: nothing draws, but what waits for a tick (an animation's end) still gets one.
            else Avalonia.Threading.DispatcherTimer.RunOnce(() => Tick(Clock.Elapsed), TimeSpan.FromMilliseconds(33));
        }

        private static void Tick(TimeSpan _)
        {
            _asked = false;
            _rendering?.Invoke(null, new RenderingEventArgs(Clock.Elapsed));
            Ask();
        }
    }

    public readonly record struct PixelFormat(Avalonia.Platform.PixelFormat Format, AlphaFormat Alpha)
    {
        public static bool operator ==(Avalonia.Platform.PixelFormat? a, PixelFormat b) => a == b.Format;
        public static bool operator !=(Avalonia.Platform.PixelFormat? a, PixelFormat b) => a != b.Format;
    }

    public static class PixelFormats
    {
        public static PixelFormat Bgr32 { get; } = new(Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Opaque);
        public static PixelFormat Bgra32 { get; } = new(Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        public static PixelFormat Pbgra32 { get; } = new(Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Premul);
    }
}

namespace System.Windows.Media.Imaging
{
    public class WriteableBitmap : Avalonia.Media.Imaging.WriteableBitmap
    {
        private ILockedFramebuffer? _held;
        public WriteableBitmap(int width, int height, double dpiX, double dpiY, PixelFormat format, object? palette = null)
            : base(new PixelSize(Math.Max(1, width), Math.Max(1, height)), new Avalonia.Vector(96, 96), format.Format, format.Alpha) { }

        public new void Lock() => _held ??= base.Lock();
        public void Unlock() { _held?.Dispose(); _held = null; }
        public IntPtr BackBuffer => _held!.Address;
        public int BackBufferStride => _held!.RowBytes;
        public void AddDirtyRect(Int32Rect r) { }

        public unsafe void WritePixels(Int32Rect r, IntPtr buffer, int size, int stride)
        {
            using var l = base.Lock();
            long row = r.Width * 4L;
            for (int y = 0; y < r.Height; y++)
                Buffer.MemoryCopy((byte*)buffer + (long)y * stride, (byte*)l.Address + (long)(r.Y + y) * l.RowBytes + r.X * 4L, row, row);
        }

        public void WritePixels(Int32Rect r, Array pixels, int stride, int offset)
        {
            var h = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try { WritePixels(r, h.AddrOfPinnedObject() + offset, 0, stride); } finally { h.Free(); }
        }
    }

    public sealed class CroppedBitmap : Bitmap
    {
        public CroppedBitmap(Bitmap source, Int32Rect r) : this(r, Cut(source, r)) { }
        private CroppedBitmap(Int32Rect r, IntPtr pixels)
            : base(Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque, pixels, new PixelSize(r.Width, r.Height), new Avalonia.Vector(96, 96), r.Width * 4) => Marshal.FreeHGlobal(pixels);

        private static IntPtr Cut(Bitmap source, Int32Rect r)
        {
            int size = r.Width * r.Height * 4;
            var p = Marshal.AllocHGlobal(size);
            VlcRedesign.DrawingExtensions.CopyBgra(source, new PixelRect(r.X, r.Y, r.Width, r.Height), p, size, r.Width * 4);
            return p;
        }
    }

    /// <summary>A copy in BGRA, whatever the decoder gave.</summary>
    public sealed class FormatConvertedBitmap : Avalonia.Media.Imaging.WriteableBitmap
    {
        public FormatConvertedBitmap(Bitmap source, PixelFormat format, object? palette, double threshold) : base(source.PixelSize, new Avalonia.Vector(96, 96), format.Format, format.Alpha)
        {
            using var l = Lock();
            VlcRedesign.DrawingExtensions.CopyBgra(source, new PixelRect(source.PixelSize), l.Address, l.RowBytes * PixelSize.Height, l.RowBytes);
        }
    }

    /// <summary>Elements drawn into a picture, one over the other.</summary>
    public sealed class RenderTargetBitmap(int width, int height, double dpiX, double dpiY, PixelFormat format)
        : Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(Math.Max(1, width), Math.Max(1, height)), new Avalonia.Vector(dpiX, dpiY))
    {
        public double Width => Size.Width;
        public double Height => Size.Height;
        public new void Render(Avalonia.Visual v)
        {
            using var dc = CreateDrawingContext(false);
            if (v is DrawingVisual drawn) { drawn.Render(dc); return; }
            using var one = new Avalonia.Media.Imaging.RenderTargetBitmap(PixelSize, Dpi);
            VlcRedesign.Controls.VideoSurface.Picturing++;
            try { one.Render(v); } finally { VlcRedesign.Controls.VideoSurface.Picturing--; }
            dc.DrawImage(one, new Rect(one.Size));
        }
    }

    public enum BitmapCacheOption { Default, OnDemand = 0, OnLoad, None = 4 }
    public enum BitmapCreateOptions { None, IgnoreImageCache = 8 }

    /// <summary>A picture read from a file or stream, scaled down while it is decoded when a size is asked for.</summary>
    public sealed class BitmapImage : IImage
    {
        private Bitmap? _bitmap;
        public BitmapImage() { }
        public BitmapImage(Uri source) { UriSource = source; EndInit(); }
        public Uri? UriSource { get; set; }
        public Stream? StreamSource { get; set; }
        public int DecodePixelHeight { get; set; }
        public int DecodePixelWidth { get; set; }
        public BitmapCacheOption CacheOption { get; set; }
        public BitmapCreateOptions CreateOptions { get; set; }
        public event EventHandler? DownloadFailed;
        public event EventHandler? DecodeFailed;
        public void BeginInit() { }

        private static readonly Lazy<System.Net.Http.HttpClient> Web = new(() => new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 << 20 });

        /// <summary>A picture from the web arrives later; what shows it is drawn again then.</summary>
        private async void Download(Uri uri)
        {
            byte[] bytes;
            try { bytes = await Web.Value.GetByteArrayAsync(uri); }
            catch (Exception) { DownloadFailed?.Invoke(this, EventArgs.Empty); return; }
            try { _bitmap = await Task.Run(() => { using var s = new MemoryStream(bytes); return Decode(s); }); }
            catch (Exception) { DecodeFailed?.Invoke(this, EventArgs.Empty); return; }
            if (VlcRedesign.Platform.Lifetime.Main is not { } main) return;
            foreach (var shown in main.GetVisualDescendants().OfType<Avalonia.Controls.Image>().Where(i => ReferenceEquals(i.Source, this))) { shown.InvalidateMeasure(); shown.InvalidateVisual(); }
        }

        private Bitmap Decode(Stream s) => DecodePixelHeight > 0 ? Bitmap.DecodeToHeight(s, DecodePixelHeight) : DecodePixelWidth > 0 ? Bitmap.DecodeToWidth(s, DecodePixelWidth) : new Bitmap(s);

        public void EndInit()
        {
            if (StreamSource == null && UriSource is { Scheme: "http" or "https" } web) { Download(web); return; }
            try
            {
                using var file = StreamSource != null ? null : UriSource!.Scheme == "avares" ? AssetLoader.Open(UriSource) : File.OpenRead(UriSource.LocalPath);
                _bitmap = Decode(StreamSource ?? file!);
            }
            catch (Exception ex) when (ex is not IOException and not UnauthorizedAccessException) { throw new NotSupportedException(ex.Message, ex); }
        }
        public Bitmap? Bitmap => _bitmap;
        public int PixelWidth => _bitmap?.PixelSize.Width ?? 0;
        public int PixelHeight => _bitmap?.PixelSize.Height ?? 0;
        public Size Size => _bitmap?.Size ?? default;
        public void Draw(AvContext context, Rect source, Rect dest) { if (_bitmap != null) ((IImage)_bitmap).Draw(context, source, dest); }
    }

    public static class BitmapFrame { public static Bitmap Create(Bitmap b) => b; }

    public sealed class PngBitmapEncoder
    {
        public List<Bitmap> Frames { get; } = [];
        public void Save(Stream s) => Frames[0].Save(s, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}

namespace VlcRedesign
{
    /// <summary>An element the app draws itself, with WPF's overridable drawing and mouse methods.</summary>
    public abstract class DrawnElement : Avalonia.Controls.Control, ICustomHitTest
    {
        public double ActualWidth => Bounds.Width;
        public double ActualHeight => Bounds.Height;
        public Size RenderSize => Bounds.Size;
        public bool IsMouseOver => IsPointerOver;
        public bool IsKeyboardFocused => IsFocused;
        public bool SnapsToDevicePixels { get; set; }
        public static readonly AvaloniaProperty VisibilityProperty = IsVisibleProperty;
        public Style? FocusVisualStyle { get => null; set => ElementExtensions.set_FocusVisualStyle(this, value); }
        public Hook<DependencyPropertyChangedEventHandler> IsVisibleChanged { get => new(this, nameof(IsVisibleChanged)); set { } }
        public Hook<DependencyPropertyChangedEventHandler> IsEnabledChanged { get => new(this, nameof(IsEnabledChanged)); set { } }
        public bool IsMouseCaptured => ReferenceEquals(Mouse.Captured, this);
        public bool CaptureMouse() => Mouse.Capture(this);
        public void ReleaseMouseCapture() { if (IsMouseCaptured) Mouse.Capture(null); }

        // ---- drawing

        public sealed override void Render(AvContext context)
        {
            using var dc = new System.Windows.Media.DrawingContext(context);
            OnRender(dc);
        }

        protected virtual void OnRender(System.Windows.Media.DrawingContext dc) { }

        /// <summary>The whole element takes the mouse, as with a transparent background.</summary>
        protected virtual HitTestResult? HitTestCore(PointHitTestParameters at) => new PointHitTestResult(this, at.HitPoint);
        bool ICustomHitTest.HitTest(Point p) => new Rect(Bounds.Size).Contains(p) && HitTestCore(new PointHitTestParameters(p)) != null;

        // ---- layers of its own

        protected virtual int VisualChildrenCount => 0;
        protected virtual Avalonia.Visual GetVisualChild(int index) => throw new ArgumentOutOfRangeException(nameof(index));
        protected void AddVisualChild(Avalonia.Visual v) => VisualChildren.Add(v);
        protected void RemoveVisualChild(Avalonia.Visual v) => VisualChildren.Remove(v);

        protected override Size ArrangeOverride(Size size)
        {
            foreach (var v in VisualChildren) if (v is DrawingVisual layer) { layer.Measure(size); layer.Arrange(new Rect(size)); }
            return size;
        }

        // ---- mouse and keyboard

        protected virtual void OnMouseLeftButtonDown(MouseButtonEventArgs e) { }
        protected virtual void OnMouseLeftButtonUp(MouseButtonEventArgs e) { }
        protected virtual void OnMouseMove(System.Windows.Input.MouseEventArgs e) { }
        protected virtual void OnMouseEnter(System.Windows.Input.MouseEventArgs e) { }
        protected virtual void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { }
        protected virtual void OnMouseWheel(MouseWheelEventArgs e) { }
        protected virtual void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e) { }
        protected virtual void OnIsKeyboardFocusedChanged(AvaloniaPropertyChangedEventArgs e) { }
        protected virtual void OnDpiChanged(DpiScale before, DpiScale after) { }

        protected override void OnPointerPressed(Avalonia.Input.PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (e.Properties.PointerUpdateKind == Avalonia.Input.PointerUpdateKind.LeftButtonPressed) OnMouseLeftButtonDown(new MouseButtonEventArgs(e));
        }
        protected override void OnPointerReleased(Avalonia.Input.PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.Properties.PointerUpdateKind == Avalonia.Input.PointerUpdateKind.LeftButtonReleased) OnMouseLeftButtonUp(new MouseButtonEventArgs(e));
        }
        protected override void OnPointerMoved(Avalonia.Input.PointerEventArgs e) { base.OnPointerMoved(e); OnMouseMove(new System.Windows.Input.MouseEventArgs(e)); }
        protected override void OnPointerEntered(Avalonia.Input.PointerEventArgs e) { base.OnPointerEntered(e); OnMouseEnter(new System.Windows.Input.MouseEventArgs(e)); }
        protected override void OnPointerExited(Avalonia.Input.PointerEventArgs e) { base.OnPointerExited(e); OnMouseLeave(new System.Windows.Input.MouseEventArgs(e)); }
        protected override void OnPointerWheelChanged(Avalonia.Input.PointerWheelEventArgs e) { base.OnPointerWheelChanged(e); if (e.Delta.Y != 0) OnMouseWheel(new MouseWheelEventArgs(e)); }
        protected override void OnPointerCaptureLost(Avalonia.Input.PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); OnLostMouseCapture(null!); }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == IsFocusedProperty) OnIsKeyboardFocusedChanged(e);
        }

        private TopLevel? _root;
        private double _scale;
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _root = TopLevel.GetTopLevel(this);
            _scale = _root?.RenderScaling ?? 1;
            if (_root != null) _root.ScalingChanged += Rescaled;
        }
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_root != null) _root.ScalingChanged -= Rescaled;
            _root = null;
            base.OnDetachedFromVisualTree(e);
        }
        private void Rescaled(object? sender, EventArgs e)
        {
            double now = _root?.RenderScaling ?? 1;
            OnDpiChanged(new(_scale, _scale), new(now, now));
            _scale = now;
            InvalidateVisual();
        }
    }

    public static class DrawingExtensions
    {
        /// <summary>Pixels in BGRA order: pictures the system decoded can come as RGBA.</summary>
        internal static unsafe void CopyBgra(Bitmap b, PixelRect r, IntPtr to, int size, int stride)
        {
            b.CopyPixels(r, to, size, stride);
            if (b.Format != Avalonia.Platform.PixelFormat.Rgba8888) return;
            for (int y = 0; y < r.Height; y++)
            {
                byte* p = (byte*)to + (long)y * stride;
                for (int x = 0; x < r.Width; x++, p += 4) (p[0], p[2]) = (p[2], p[0]);
            }
        }
        extension(ref Avalonia.Matrix m)
        {
            public void Scale(double x, double y) => m = m * Avalonia.Matrix.CreateScale(x, y);
            public void Rotate(double degrees) => m = m * Avalonia.Matrix.CreateRotation(degrees * Math.PI / 180);
            public void Translate(double x, double y) => m = m * Avalonia.Matrix.CreateTranslation(x, y);
        }

        extension(Bitmap b)
        {
            public int PixelWidth => b.PixelSize.Width;
            public int PixelHeight => b.PixelSize.Height;

            /// <summary>A copy that later changes to the original do not reach.</summary>
            public Bitmap Clone() => new System.Windows.Media.Imaging.CroppedBitmap(b, new Int32Rect(0, 0, b.PixelSize.Width, b.PixelSize.Height));

            public void CopyPixels(Array pixels, int stride, int offset) => b.CopyPixels(new Int32Rect(0, 0, b.PixelSize.Width, b.PixelSize.Height), pixels, stride, offset);

            public void CopyPixels(Int32Rect r, Array pixels, int stride, int offset)
            {
                var h = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try { CopyBgra(b, new PixelRect(r.X, r.Y, r.Width, r.Height), h.AddrOfPinnedObject() + offset, stride * r.Height, stride); }
                finally { h.Free(); }
            }
        }

        extension(Bitmap)
        {
            public static Bitmap Create(int w, int h, double dpiX, double dpiY, System.Windows.Media.PixelFormat f, object? palette, Array pixels, int stride)
            {
                var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try { return new Bitmap(f.Format, f.Alpha, pin.AddrOfPinnedObject(), new PixelSize(w, h), new Avalonia.Vector(96, 96), stride); }
                finally { pin.Free(); }
            }
        }
    }
}
