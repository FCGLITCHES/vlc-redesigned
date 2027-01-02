using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using SkiaSharp;
using System.Windows;
using System.Windows.Media;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

/// <summary>
/// How a film reaches the screen here. WPF redraws a bitmap by itself when its pixels change. Avalonia would need the
/// interface thread to copy every picture, ask for a redraw and wait its turn: two trips between threads per picture,
/// which a 60 fps film outruns. So the film is a layer of its own that the drawing thread feeds: on each of its ticks it
/// takes the next finished picture straight from the converter's buffers. The interface thread only says where the
/// picture goes, and can be busy without the film stopping.
/// The bitmap the shared code works with (snapshots, the held picture, reverse playback) is filled when it is needed.
/// </summary>
public sealed partial class VideoSurface
{
    /// <summary>Where and how the picture is drawn, worked out on the interface thread.</summary>
    private sealed record Look(int Generation, double Width, double Height, double Corner, double Rotation, bool FlipH, bool FlipV,
        SKRect Cut, SKRect Picture);

    private CompositionCustomVisual? _layer;   // interface thread
    private volatile Look? _look;
    private volatile int _readyFor = -1;       // the generation the interface has made room for; no other is taken
    private bool _askedRoom;                   // _sync

    // The picture on screen: written by the drawing thread under both locks. Its buffer stays reserved (_shown) until the
    // next is taken; when the buffers go (another format) it is the layer's own and is freed with the next picture.
    private IntPtr _film;
    private int _filmWidth, _filmHeight, _filmPitch, _filmGeneration = -1;
    private long _filmStamp, _filmNumber, _bitmapNumber = -1;
    private bool _filmOwned;
    private long _behind;                      // since when pictures have been waiting; 0 when the film is in step

    /// <summary>Set while the window is drawn into a picture: that goes without the drawing thread's layers.</summary>
    public static int Picturing;

    private void StartFilm()
    {
        if (ElementComposition.GetElementVisual(this) is not { } own) return;
        _layer = own.Compositor.CreateCustomVisual(new Film(this));
        _layer.Visible = false;
        ElementComposition.SetElementChildVisual(this, _layer);
        InvalidateVisual();
        Volatile.Write(ref _renderArmed, 1);
        _layer.SendHandlerMessage(Film.Wake);
    }

    private void StopFilm()
    {
        _layer?.SendHandlerMessage(Film.Sleep);
        ElementComposition.SetElementChildVisual(this, null);
        _layer = null;
        Volatile.Write(ref _renderArmed, 0);
    }

    private void HookRendering()
    {
        if (_layer == null) Volatile.Write(ref _renderArmed, 0);
        else _layer.SendHandlerMessage(Film.Wake);
    }

    /// <summary>Part of OnRender: places the layer, or hides it. True when the layer shows the picture.</summary>
    private bool PlaceFilm(Rect bounds)
    {
        if (Picturing > 0)
        {
            FillBitmap();
            return false;
        }
        if (_layer == null) return false;
        bool on = _bitmap != null && _bitmapGeneration >= 0 && !_holding;
        if (on)
        {
            var visible = Visible;
            double padX = _pictureSize.Width / visible.Width, padY = _pictureSize.Height / visible.Height;
            var (w, h, fw, fh, _) = PictureSize(bounds);
            _look = new Look(_bitmapGeneration, bounds.Width, bounds.Height, CornerRadius, Rotation, FlipHorizontal, FlipVertical,
                new SKRect((float)(-w / 2), (float)(-h / 2), (float)(w / 2), (float)(h / 2)),
                new SKRect((float)(-fw / 2), (float)(-fh / 2), (float)(-fw / 2 + fw * padX), (float)(-fh / 2 + fh * padY)));
            _readyFor = _bitmapGeneration;
        }
        else _readyFor = -1;
        _layer.Size = new Vector(bounds.Width, bounds.Height);
        _layer.Visible = on;
        return on;
    }

    /// <summary>Interface thread: the first picture of a format is waiting. Its size is settled before it is shown.</summary>
    private void MakeRoom()
    {
        int generation;
        FrameLayout l;
        lock (_sync)
        {
            _askedRoom = false;
            if (_closing || _external || !_acceptFrames || _readyQueue.Count == 0) return;
            (generation, l) = (_generation, _layout);
        }
        if (Holding) Diagnostics.Note("picture hold ends: first converted frame");
        _still = null;
        _holding = false;
        _bitmap = new System.Windows.Media.Imaging.WriteableBitmap(l.Width, l.Height, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null);
        _bitmapNumber = -1;
        _pictureSize = new Size(l.SourceWidth, l.SourceHeight);
        _bitmapGeneration = generation;
        InvalidateVisual();
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () => VideoSizeChanged?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Interface thread: the picture on screen, into the bitmap the shared code reads.</summary>
    private void FillBitmap()
    {
        lock (_copyLock)
        {
            if (_bitmap == null || _bitmapGeneration < 0 || _film == IntPtr.Zero || _filmGeneration != _bitmapGeneration || _filmNumber == _bitmapNumber) return;
            if (_filmRaw is { } raw) _bitmap.WritePixels(new Int32Rect(0, 0, _filmWidth, _filmHeight), Unpack(raw), _filmPitch, 0);
            else _bitmap.WritePixels(new Int32Rect(0, 0, _filmWidth, _filmHeight), _film, _filmPitch * _filmHeight, _filmPitch);
            _bitmapNumber = _filmNumber;
        }
    }

    /// <summary>The buffers are about to be freed; the picture on screen stays. Caller holds all three locks.</summary>
    private void KeepFilm()
    {
        if (_shown < 0) return;
        _buffers[_shown] = IntPtr.Zero;
        _shown = -1;
        _filmOwned = true;
    }

    private int Waiting { get { lock (_sync) return _readyQueue.Count; } }

    /// <summary>Drawing thread: takes the oldest finished picture. Waiting tells how many more there are.</summary>
    private bool NextPicture(out int waiting, out bool idle)
    {
        bool ask = false, taken = false;
        lock (_copyLock)
        lock (_sync)
        {
            idle = _readyQueue.Count == 0;
            waiting = 0;
            if (idle) { }
            else if (_external || !_acceptFrames) _readyQueue.Clear();   // reverse playback owns the picture, or nothing is to be shown
            else if (_readyFor != _generation)
            {
                ask = !_askedRoom;
                _askedRoom = true;
            }
            else
            {
                if (_staleVout) Diagnostics.Count(Counter.StalePresented);
                if (_filmOwned) Free(ref _film);
                _filmOwned = false;
                // Pictures that wait are caught up with by drawing faster. A screen no faster than the film can't do that, and the
                // picture would stay behind the sound: it then jumps ahead, once, and every picture after that is shown. On Linux, where the
                // ticks can be made faster (Pace), a busy computer takes three seconds or so to catch up, and loses nothing.
                if (_readyQueue.Count < 4 || _player?.Rate > 1.001f) _behind = 0;
                else if (_behind == 0) _behind = Stopwatch.GetTimestamp();
                else if (Stopwatch.GetElapsedTime(_behind).TotalSeconds > (OperatingSystem.IsLinux() ? 5 : 1))
                {
                    _behind = 0;
                    while (_readyQueue.Count > 2)
                    {
                        _readyQueue.Dequeue();
                        Interlocked.Increment(ref _uiReplaced);
                        Diagnostics.Count(Counter.UiReplaced);
                    }
                }
                _shown = _readyQueue.Dequeue();
                waiting = _readyQueue.Count;
                _film = _buffers[_shown];
                _filmRaw = _bufferRaw[_shown];
                (_filmWidth, _filmHeight, _filmPitch, _filmGeneration) = (_layout.Width, _layout.Height, _layout.Pitch, _generation);
                _filmStamp = _bufferStamp[_shown];
                _filmNumber++;
                taken = true;
            }
        }
        if (ask) Dispatcher.BeginInvoke(DispatcherPriority.Render, MakeRoom);
        return taken;
    }

    /// <summary>The layer, on the drawing thread.</summary>
    private sealed class Film(VideoSurface surface) : CompositionCustomVisualHandler
    {
        public static readonly object Wake = new(), Sleep = new();
        private const int IdleTicks = 60;

        // Pictures of layers that are gone: a texture is only freed while the graphics card is ours to talk to.
        private static readonly ConcurrentQueue<SKImage> Old = new();

        private SKImage? _image, _tint;   // the picture; or its luma, with the colour pairs beside it
        private ColorTransform? _color;
        private GRContext? _imageOn;
        private long _number = -1, _lastDrawn, _taken;
        private bool _undrawn, _unseen, _asleep;
        private int _idle;
        private Look? _drawn;

        public override void OnMessage(object message)
        {
            if (message == Sleep)
            {
                _asleep = true;
                DropImage();
                return;
            }
            _idle = 0;
            OnAnimationFrameUpdate();
        }

        public override void OnAnimationFrameUpdate()
        {
            if (_asleep) return;
            Diagnostics.Count(Counter.RenderTicks);
            // Right behind a late tick, the picture just drawn would be covered before anyone saw it: the next one waits a little.
            int line = surface.Waiting;
            if (line > 0 && Pace.Early(_taken, line) is > 0 and var early)
            {
                if (line < Pace.Many || (line < MaxPresentQueue - 1 && early <= 0.004)) Thread.Sleep((int)Math.Ceiling(early * 1000));
                else if (line < MaxPresentQueue - 1)
                {
                    RegisterForNextAnimationFrameUpdate();
                    return;
                }
            }
            // The screen was not ready and the toolkit left the drawing out: the picture taken for it still has to be shown.
            // A window nobody sees is not drawn at all; there the pictures go by.
            if (_undrawn && !_unseen)
            {
                if (Stopwatch.GetElapsedTime(_taken).TotalSeconds < 0.25)
                {
                    Invalidate();
                    RegisterForNextAnimationFrameUpdate();
                    return;
                }
                _unseen = true;
            }
            if (surface.NextPicture(out int waiting, out bool idle))
            {
                _undrawn = true;
                _taken = Stopwatch.GetTimestamp();
                Invalidate();
                Pace.Tick(waiting);
            }
            if (!idle) _idle = 0;
            else if (++_idle >= IdleTicks)
            {
                // A picture that came between the look and the disarming took the ticks for running and asked for none.
                Volatile.Write(ref surface._renderArmed, 0);
                Pace.Rest();
                bool late;
                lock (surface._sync) late = surface._readyQueue.Count > 0;
                if (!late || Interlocked.CompareExchange(ref surface._renderArmed, 1, 0) != 0) return;
                _idle = 0;
            }
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnRender(ImmediateDrawingContext context)
        {
            if (surface._film == IntPtr.Zero || _asleep) return;
            // A picture of a new format waits for its own look; until then the last one stays as it was.
            if (surface._look is { } now && now.Generation == surface._filmGeneration) _drawn = now;
            if (_drawn is not { } look || look.Generation != surface._filmGeneration) return;
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } skia) return;
            long t0 = Stopwatch.GetTimestamp();
            using var lease = skia.Lease();
            while (Old.TryDequeue(out var old)) old.Dispose();
            CardColours.Look(lease);
            if (Image(lease.GrContext) is not { } image) return;

            var canvas = lease.SkCanvas;
            canvas.Save();
            if (look.Corner > 0)
            {
                using var frame = new SKRoundRect(new SKRect(0, 0, (float)look.Width, (float)look.Height), (float)look.Corner);
                canvas.ClipRoundRect(frame, SKClipOperation.Intersect, true);
            }
            canvas.Translate((float)(look.Width / 2), (float)(look.Height / 2));
            if (look.Rotation != 0) canvas.RotateDegrees((float)look.Rotation);
            if (look.FlipH || look.FlipV) canvas.Scale(look.FlipH ? -1 : 1, look.FlipV ? -1 : 1);
            if (look.Cut != look.Picture) canvas.ClipRect(look.Cut, SKClipOperation.Intersect, true);
            using (var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Clamp(lease.CurrentOpacity * 255, 0, 255)) })
                if (_tint != null) CardColours.Draw(canvas, image, _tint, _color!, look.Picture, paint);
                else canvas.DrawImage(image, look.Picture, new SKSamplingOptions(SKFilterMode.Linear), paint);
            canvas.Restore();

            if (!_undrawn) return;
            _undrawn = _unseen = false;
            Interlocked.Increment(ref surface._presented);
            if (Diagnostics.Trace == null) return;
            long t1 = Stopwatch.GetTimestamp();
            if (_lastDrawn == 0) Diagnostics.Mark("first picture drawn");
            else Diagnostics.Time(Stage.PresentInterval, t1 - _lastDrawn);
            Diagnostics.Count(Counter.Presented);
            Diagnostics.Time(Stage.UiCopy, t1 - t0);
            if (surface._filmStamp != 0) Diagnostics.Time(Stage.DisplayToPresent, t1 - surface._filmStamp);
            _lastDrawn = t1;
        }

        // On the graphics card when there is one, so drawing the same picture again (a menu moving over it) costs nothing.
        private SKImage? Image(GRContext? card)
        {
            if (_image != null && _number == surface._filmNumber && ReferenceEquals(_imageOn, card)) return _image;
            _image?.Dispose();
            _tint?.Dispose();
            _image = _tint = null;
            var info = new SKImageInfo(surface._filmWidth, surface._filmHeight, SKColorType.Bgra8888, SKAlphaType.Opaque);
            SKImage? image;
            if (surface._filmRaw is { } raw)
            {
                if (card != null && CardColours.Upload(card, surface._film, raw.Layout) is var (luma, tint))
                {
                    (_image, _tint, _color, _imageOn, _number) = (luma, tint, raw.Color, card, surface._filmNumber);
                    return _image;
                }
                image = SKImage.FromPixelCopy(info, surface.Unpack(raw), surface._filmPitch);
            }
            else image = SKImage.FromPixels(info, surface._film, surface._filmPitch);
            if (image != null && card != null && image.ToTextureImage(card) is { } texture)
            {
                image.Dispose();
                image = texture;
            }
            (_image, _imageOn, _number) = (image, card, surface._filmNumber);
            return _image;
        }

        private void DropImage()
        {
            if (_image != null) Old.Enqueue(_image);
            if (_tint != null) Old.Enqueue(_tint);
            _image = _tint = null;
        }
    }

    /// <summary>
    /// Keeps the ticks on Linux from falling behind the film. They come from a timer of the toolkit that sleeps until the next one
    /// is due, a little too long each time: at 60 a second that loses a picture now and then. When pictures pile up the timer is set
    /// somewhat faster until they are gone. macOS ticks with the screen itself and needs none of this.
    /// </summary>
    private static class Pace
    {
        /// <summary>So many pictures waiting means a computer that is behind.</summary>
        public const int Many = 4;

        private static object? _timer;
        private static PropertyInfo? _rate, _tick;
        private static Action<TimeSpan>? _toolkits;
        private static readonly Action<TimeSpan> Timed = Time;
        private static long _started, _ended;   // the last picture: taken, and on the screen
        private static double _takes;           // seconds from one to the other, as a rule
        private static bool _looked;
        private static int _usual, _set;

        public static void Tick(int waiting)
        {
            if (!OperatingSystem.IsLinux()) return;
            if (!_looked) Look();
            if (_rate == null) return;
            int now = (int)_rate.GetValue(_timer)!;
            if (now != _set) _usual = now;   // the toolkit's own: another screen
            int want = waiting >= Many ? _usual * 3 / 2 : waiting >= 2 ? _usual * 6 / 5 : waiting == 1 && now != _usual ? now : _usual;
            if (want != now) _rate.SetValue(_timer, want);
            _set = want;
            _started = Stopwatch.GetTimestamp();
            // Put back by the toolkit whenever its timer starts again.
            if (_tick?.GetValue(_timer) is Action<TimeSpan> tick && tick != Timed)
            {
                _toolkits = tick;
                _tick.SetValue(_timer, Timed);
            }
        }

        // Around the toolkit's own work: once it returns, the picture is with the screen.
        private static void Time(TimeSpan at)
        {
            long before = _started;
            _toolkits?.Invoke(at);
            if (_started == before) return;
            _ended = Stopwatch.GetTimestamp();
            double took = Stopwatch.GetElapsedTime(_started, _ended).TotalSeconds;
            _takes = _takes == 0 ? took : _takes * 0.9 + took * 0.1;
        }

        /// <summary>
        /// How many seconds a picture drawn now comes too early. The last one is to be visible for nearly a whole tick when nothing
        /// else waits, and for three quarters of one with three in line, which catches up: two pictures within one refresh of the
        /// screen are one picture lost. It gets there a few milliseconds after it was handed over, now sooner, now later. With many
        /// waiting the computer is busy and catching up goes first: then half a tick from start to start will do, as long as the last one
        /// stays for nearly as long. One that took long to draw was covered at once (picture 625 on openSUSE, 2027-01-02).
        /// </summary>
        public static double Early(long taken, int line)
        {
            if (_rate == null || _usual <= 0) return 0;
            double started = Stopwatch.GetElapsedTime(taken).TotalSeconds, seen = _ended > taken ? Stopwatch.GetElapsedTime(_ended).TotalSeconds + _takes : started;
            if (line >= Many) return Math.Max(0.5 / _usual - started, 0.45 / _usual - seen);
            double visible = line <= 1 ? 0.95 : line == 2 ? 0.85 : 0.75;
            return visible / _usual - seen;
        }

        public static void Rest()
        {
            if (_rate != null && _set != _usual && _usual > 0) _rate.SetValue(_timer, _set = _usual);
        }

        // Not part of what the toolkit offers; without it the film plays at the timer's own pace.
        private static void Look()
        {
            _looked = true;
            try
            {
                var toolkit = typeof(AvaloniaObject).Assembly;
                var services = toolkit.GetType("Avalonia.AvaloniaLocator")?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                var loop = services?.GetType().GetMethod("GetService", [typeof(Type)])?.Invoke(services, [toolkit.GetType("Avalonia.Rendering.IRenderLoop")]);
                _timer = loop?.GetType().GetField("_timer", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(loop);
                _rate = _timer?.GetType().GetProperty("DesiredFps");
                if (_rate != null) _usual = _set = (int)_rate.GetValue(_timer)!;
                _tick = _timer?.GetType().GetProperty("Tick");
                if (_tick?.PropertyType != typeof(Action<TimeSpan>) || !_tick.CanWrite) _tick = null;
            }
            catch (Exception ex) when (ex is TargetInvocationException or AmbiguousMatchException or InvalidCastException or ArgumentException) { _rate = null; }
            Diagnostics.Note(_rate == null ? "film pace: the toolkit's timer was not found" : $"film pace: {_usual} ticks a second");
        }
    }
}
