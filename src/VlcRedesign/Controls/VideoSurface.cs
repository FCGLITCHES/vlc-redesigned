using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VlcRedesign.Services;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace VlcRedesign.Controls;

/// <summary>
/// Draws libVLC's decoded frames inside WPF (instead of a native child window) so the video can be clipped
/// to the design's rounded frame and have WPF content layered over it.
/// libVLC hands over NV12 at the source size, the format hardware decoding produces most cheaply. Each frame is
/// converted to BGRA, scaled down to 1080p when bigger, with the colour adjustment in the same pass.
/// The decoder writes each frame into one of a few slots, which the converter thread reads in place, so the display
/// callback never copies or converts. Finished frames go to the UI through three output buffers. The lock only swaps
/// indices, so a copy on the UI thread never holds up the decoder (which would stall audio as well).
/// </summary>
public sealed partial class VideoSurface : DrawnElement
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(double), typeof(VideoSurface),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
        nameof(Background), typeof(Brush), typeof(VideoSurface),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    // Guards slot states and buffer indices. Held only for bookkeeping, never while a frame is copied or converted.
    private readonly object _sync = new();

    // Held while the UI copies a frame and while buffers are reallocated, so a buffer is never freed under a copy.
    private readonly object _copyLock = new();

    // Keep delegates alive for as long as libVLC may call them.
    private readonly MediaPlayer.LibVLCVideoFormatCb _formatCb;
    private readonly MediaPlayer.LibVLCVideoCleanupCb _cleanupCb;
    private readonly MediaPlayer.LibVLCVideoLockCb _lockCb;
    private readonly MediaPlayer.LibVLCVideoUnlockCb _unlockCb;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _displayCb;

    // Output frames the UI copies from (BGRA, at most 1080p). Finished frames wait in a short first-in-first-out queue
    // and each render tick shows the oldest one. WPF's ticks are irregular (measured 7–45 ms apart at 144 Hz while
    // video arrives every 16.7 ms), so a single "latest frame" slot would overwrite frames whenever two land between
    // ticks; the queue lets the following ticks catch up instead. It is bounded: past MaxPresentQueue frames behind,
    // the oldest is dropped and counted, so the picture never lags the audio by more than a few frames.
#if DESKTOP_PORT
    private const int MaxPresentQueue = 12;   // rides out a fifth of a second in which nothing can be drawn (a window changing size)
#else
    private const int MaxPresentQueue = 3;
#endif
    private const int FastPresentQueue = MaxPresentQueue < 6 ? MaxPresentQueue : 6;
    private const int BufferCount = MaxPresentQueue + 3;   // the queue, the one being copied, the one being converted, one spare
    private readonly IntPtr[] _buffers = new IntPtr[BufferCount];
    private readonly long[] _bufferStamp = new long[BufferCount];   // when libVLC displayed the frame in each buffer
    private readonly Queue<int> _readyQueue = new(MaxPresentQueue + 1);   // finished frames waiting for the UI, oldest first
    private int _shown = -1;  // the frame the UI is copying right now
    private int _bufferSize;

    // NV12 frames from the decoder, one per slot, read in place by the converter. A slot is reused only when both
    // sides are done with it: libVLC no longer needs it, and the converter has finished with it. _slotTicket tells
    // which picture a slot holds. Nothing live is ever reclaimed: when every slot is busy the pool grows (to a memory
    // budget), then the lock waits a bounded time, and only then does the picture go to a separate discard buffer,
    // which is counted as a loss.
    //
    // libVLC's side (VlcState). Measured on libVLC 3.0.24: when the vout copies frames in (hardware decoding, or a
    // converted chroma), one vout thread runs lock, copy, unlock, waits for the frame's time, then display, one
    // picture after another. Unlock therefore comes before display, and the picture is libVLC's until display. With
    // direct rendering the picture is released (unlocked) after display instead. So a slot is libVLC's from lock until
    // it has been both unlocked and displayed. A picture unlocked but never displayed was dropped or flushed (seek,
    // stop); libVLC does not say so, but the same vout thread locking its next picture proves it, so that lock
    // reclaims it (counted as VlcDropped).
    private enum SlotStage { Free, Queued, Converting, Held }
    private enum VlcState { None, Locked, AwaitDisplay }
    private const int InitialSlots = 6, MaxSlots = 16;
    private const long SlotBudget = 512L << 20;
    private const long DiscardFlag = 1L << 62;
    private readonly IntPtr[] _decodes = new IntPtr[MaxSlots];
    private readonly VlcState[] _vlc = new VlcState[MaxSlots];
    private readonly int[] _lockThread = new int[MaxSlots];       // the thread that locked the current picture
    private readonly bool[] _displayed = new bool[MaxSlots];      // display came for the current picture
    private readonly SlotStage[] _stages = new SlotStage[MaxSlots];
    private readonly long[] _slotTicket = new long[MaxSlots];
    private readonly long[] _slotStamp = new long[MaxSlots];
    private int _slotCount, _slotLimit, _decodeSize;
    private IntPtr _discard;
    private long _ticket;
    private bool _closing;          // cleanup started: waiting locks give up at once
    private readonly BlockingCollection<(int Index, long Ticket, int Generation, bool Refresh)> _queue = new();
    private readonly object _convertLock = new();
    private readonly Thread _convertThread;
    private readonly FrameConverter _converter = new();

    // Converting more than this many frames behind means falling further behind; the oldest is skipped (counted).
    private const int SupersedeBacklog = 3;

    // The output size limit a layout was made with, to tell when it no longer matches the displays or the effects.
    private (int Width, int Height) _outputLimit;

    // Output pixels a second the converter and WPF were measured to carry without replacing a frame: 3840x2160 at
    // 30 frames a second showed all 411 of 411 frames, at 60 it showed 623 of 821 (2026-12-07, 12 threads).
    private const double PixelRateBudget = 3840.0 * 2160 * 31;

    /// <summary>
    /// The largest output for a picture: the largest attached display in physical pixels (never less than 1920x1080),
    /// so a picture is converted at its own size whenever the screen can show it. A picture above the 1080p class
    /// is held to 1920x1080 (the long side to 1920) when that size would not keep up: with sharpen, banding or
    /// grain on (they touch every output pixel several times), at a frame rate over the budget, or at an unknown one.
    /// </summary>
    private (int Width, int Height) OutputLimit(int width, int height, bool effects, double rate)
    {
        // Without a graphics card WPF stretches every picture on the processor, which cost more than the effects themselves
        // (1080p60 sharpened showed 24 of 60 pictures a second, 2027-01-01): the converter aims at the size it is shown at.
        if (_shownSize is { } shown) return shown;
        var display = DisplayLimit();
#if DESKTOP_PORT
        if (!effects && CardColours.FullDetail) return display; // the processor only copies
#endif
        var (ow, oh) = FrameLayout.OutputSize(width, height, display.Width, display.Height);
        if (VideoRoute.AboveFullHd(ow, oh) && (effects || rate <= 0 || (double)ow * oh * rate > PixelRateBudget))
            return width >= height ? (1920, 1080) : (1080, 1920);
        return display;
    }

    // In screen pixels, as the film lies before it is turned; null with a graphics card, which stretches for nothing, and while zoomed.
    private (int Width, int Height)? _shownSize;

    private void NoteShownSize()
    {
#if !DESKTOP_PORT
        if (SystemFeatures.GraphicsCard) return;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int w = (int)Math.Round(ActualWidth * dpi), h = (int)Math.Round(ActualHeight * dpi);
        _shownSize = Zoom > 0 || w < 64 || h < 64 ? null : Rotation % 180 == 0 ? (w, h) : (h, w);
#endif
    }

    private static (int Width, int Height) DisplayLimit()
    {
        int w = 1920, h = 1080;
        try
        {
            foreach (var screen in ScreenCapture.Screens())
            {
                // Either way up: the picture may be turned, and so may the display.
                int longSide = Math.Max(screen.Bounds.Width, screen.Bounds.Height);
                w = Math.Max(w, longSide);
                h = Math.Max(h, longSide);
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Note($"display size unavailable: {ex.Message}");
        }
        return (w, h);
    }

    /// <summary>
    /// The picture being shown was laid out for other displays or other effects than the present ones, so playing it
    /// again would give a different output size. UI thread.
    /// </summary>
    public bool OutputOutdated
    {
        get
        {
            var l = _layout;
            if (_nativeSize.Width > 0 || l.SourceWidth <= 0 || _bitmap == null) return false;
            var limit = OutputLimit(l.SourceWidth, l.SourceHeight, !_effects.IsNone, _expectedRate);
            return limit != _outputLimit && FrameLayout.OutputSize(l.SourceWidth, l.SourceHeight, limit.Width, limit.Height) != (l.Width, l.Height);
        }
    }

    private FrameLayout _layout = new();
    private volatile ColorTransform _color = ColorTransform.Neutral;
    private volatile FrameEffects _effects = FrameEffects.None;
    private IntPtr _scratch;            // the converted frame before effects, which read neighbouring pixels
    private IntPtr _lumaPlane;          // sharpen's luma, one byte per output pixel
    private IntPtr _verifyOut, _verifyScratch;
    private int _lastIndex = -1;        // the slot last converted, re-converted when the look changes while paused
    private long _lastTicket;
    private long _serial;               // frames converted, also the grain seed
    private int _generation;
    // Set by Clear (a new item is opening): the running vout is still the previous item's until the transport stops it
    // and the next format starts the new one. Its frames are not shown, whatever AcceptFrames says (a late ESAdded of
    // the previous item can arrive stamped with the new item's generation).
    private bool _staleVout;

    // Frame flow, always counted (the statistics overlay reads them); mirrored into the trace when it is on.
    private long _converted, _presented, _vlcDropped, _discarded, _superseded, _uiReplaced, _uiSampled, _missed, _delivered;

    // UI thread only.
    private WriteableBitmap? _bitmap;
    private Size _pictureSize;
    private int _bitmapGeneration = -1;
    private volatile bool _acceptFrames;
    private double _pixelAspect = 1;
    private long _lastPresent;
    private MediaPlayer? _player;

    public VideoSurface()
    {
        _formatCb = OnFormat;
        _cleanupCb = OnCleanup;
        _lockCb = OnLock;
        _unlockCb = OnUnlock;
        _displayCb = OnDisplay;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        _convertThread = new Thread(ConvertLoop) { IsBackground = true, Name = "Video convert", Priority = FrameConverter.WorkerPriority };
        _convertThread.Start();
#if DESKTOP_PORT
        Loaded += (_, _) => StartFilm();
        Unloaded += (_, _) => StopFilm();
#else
        Loaded += (_, _) => { Volatile.Write(ref _renderArmed, 1); HookRendering(); };
        Unloaded += (_, _) => { UnhookRendering(); Volatile.Write(ref _renderArmed, 0); };
#endif
    }

    // The per-frame hook runs only while frames arrive: a permanent one makes WPF compose every vsync, even when
    // nothing plays or the picture comes from the native window.
    private const int IdleTicksBeforeUnhook = 30;
    private int _renderArmed;   // 1 while the hook is on or on its way (any thread); 0 lets the next frame turn it on
    private bool _renderHooked; // UI thread
    private int _idleRenderTicks;

    /// <summary>Any thread: a frame is waiting, so make sure the per-frame hook is (or is about to be) on.</summary>
    private void RequestRender()
    {
        if (Interlocked.CompareExchange(ref _renderArmed, 1, 0) == 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Render, HookRendering);
    }

#if !DESKTOP_PORT   // Platform/VideoSurface.Film.cs
    private void HookRendering()
    {
        _idleRenderTicks = 0;
        if (_renderHooked) return;
        if (!IsLoaded) { Volatile.Write(ref _renderArmed, 0); return; }
        CompositionTarget.Rendering += OnRendering;
        _renderHooked = true;
    }

    private void UnhookRendering()
    {
        if (!_renderHooked) return;
        CompositionTarget.Rendering -= OnRendering;
        _renderHooked = false;
    }

    /// <summary>A tick with nothing to show; after a run of them the hook goes, until the next frame asks again.</summary>
    private void RenderTickIdle()
    {
        if (++_idleRenderTicks < IdleTicksBeforeUnhook) return;
        UnhookRendering();
        Volatile.Write(ref _renderArmed, 0);
        // A frame queued between the last check and the disarm saw the hook as on and asked for nothing.
        bool waiting;
        lock (_sync) waiting = _readyQueue.Count > 0;
        if (waiting) RequestRender();
    }
#endif

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Brush Background
    {
        get => (Brush)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    private bool _flipH, _flipV;
    private int _rotation;
    private double? _aspectRatio, _cropRatio;
    private double _zoom;

    public bool FlipHorizontal { get => _flipH; set { _flipH = value; InvalidateVisual(); } }
    public bool FlipVertical { get => _flipV; set { _flipV = value; InvalidateVisual(); } }

    /// <summary>Clockwise rotation in degrees (multiples of 90).</summary>
    public int Rotation { get => _rotation; set { _rotation = ((value % 360) + 360) % 360; InvalidateVisual(); } }

    /// <summary>Forced display aspect ratio (width / height); null = the stream's own.</summary>
    public double? AspectRatio { get => _aspectRatio; set { _aspectRatio = value; InvalidateVisual(); } }

    /// <summary>Crop the picture to this ratio (width / height); null = no crop.</summary>
    public double? CropRatio { get => _cropRatio; set { _cropRatio = value; InvalidateVisual(); } }

    /// <summary>0 = fit the frame; otherwise the scale relative to the video's own pixel size.</summary>
    public double Zoom { get => _zoom; set { _zoom = Math.Max(0, value); InvalidateVisual(); } }

    /// <summary>True once a frame has been shown for the current media.</summary>
    private Size _nativeSize;
    public bool HasVideo => _bitmap != null || _nativeSize.Width > 0;

    /// <summary>Raised on the UI thread when the video size changes (or video goes away).</summary>
    public event EventHandler? VideoSizeChanged;

    public Size VideoSize => _nativeSize.Width > 0 ? _nativeSize : _bitmap == null ? Size.Empty : new Size(Visible.Width * _pixelAspect, Visible.Height);

    /// <summary>Decoded picture size and output size (statistics).</summary>
    public (int SourceWidth, int SourceHeight, int OutputWidth, int OutputHeight) Geometry
    {
        get { if (_nativeSize.Width > 0) return ((int)_nativeSize.Width, (int)_nativeSize.Height, (int)ActualWidth, (int)ActualHeight); var l = _layout; return (l.SourceWidth, l.SourceHeight, l.Width, l.Height); }
    }

    /// <summary>Running frame-flow totals since start: what was converted, put on screen, and lost where.</summary>
    public FrameCounts Counts => new(Interlocked.Read(ref _converted), Interlocked.Read(ref _presented),
        Interlocked.Read(ref _vlcDropped), Interlocked.Read(ref _discarded), Interlocked.Read(ref _superseded),
        Interlocked.Read(ref _missed), Interlocked.Read(ref _uiReplaced), Interlocked.Read(ref _uiSampled), Interlocked.Read(ref _delivered));

    // The stream's picture size. Hardware decoders hand over frames padded to their block size (3840x2176 for
    // 2160p); the padding rows are never written, so only this part of the frame is shown.
    private int _visibleWidth, _visibleHeight;
    // The same as libVLC's own output format names it (0: unknown). Transport streams only ever report the padded
    // size on their track, so their padding rows showed as a green line.
    private volatile int _formatWidth, _formatHeight;

    private Size Visible => new(Unpadded(_formatWidth > 0 ? _formatWidth : _visibleWidth, _pictureSize.Width), Unpadded(_formatHeight > 0 ? _formatHeight : _visibleHeight, _pictureSize.Height));

    // Padding is under one decoder block; anything else (a rotated stream, stale size) leaves the frame whole.
    private static double Unpadded(int visible, double frame) => visible > 0 && visible <= frame && frame - visible < 64 ? visible : frame;

    // The part of a decoded frame to convert. On a first open the format arrives before the track's size is known, so
    // the usual padded heights are recognised too. Cropping keeps 2160p on the 2:1 conversion path.
    private (int Width, int Height) VisibleFor(int width, int height)
    {
        int w = (int)Unpadded(_formatWidth > 0 ? _formatWidth : _visibleWidth, width), h = (int)Unpadded(_formatHeight > 0 ? _formatHeight : _visibleHeight, height);
        if (h == height) h = height switch { 1088 => 1080, 2176 => 2160, 4352 => 4320, _ => height };
        return (w, h);
    }

    // The picture size the item about to play was found to have (0 when it could not be read beforehand).
    private volatile int _expectedWidth, _expectedHeight;
    private volatile float _expectedRate;   // frames a second, 0 when unknown

    /// <summary>
    /// Tells the surface the picture size and frame rate of the item about to play, before its first frame format
    /// arrives.
    /// </summary>
    public void ExpectPicture(int width, int height, double rate = 0)
    {
        _expectedWidth = width;
        _expectedHeight = height;
        _expectedRate = (float)rate;
    }

    // A picture size a padded frame of this size can hold: even, and under one decoder block smaller.
    private static bool FitsFrame(int picture, int frame) => picture > 1 && (picture & 1) == 0 && picture <= frame && frame - picture < 64;

    public void SetVisibleSize(int width, int height)
    {
        if (width == _visibleWidth && height == _visibleHeight) return;
        _visibleWidth = width;
        _visibleHeight = height;
        InvalidateVisual();
        VideoSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Hue (degrees), brightness / contrast / saturation (1 = neutral) and gamma (1 = neutral, kept above 0), applied
    /// to every frame from the next one on.
    /// </summary>
    public void SetColorAdjust(float hue, float brightness, float contrast, float saturation, float gamma)
    {
        lock (_colorLock)
        {
            _adjust = (hue, brightness, contrast, saturation, gamma);
            _color = new ColorTransform(hue, brightness, contrast, saturation, gamma, _matrix);
        }
        Refresh();
    }

    // The look the user set and the stream's own colour matrix; _color is made from the two.
    private readonly object _colorLock = new();
    private (float Hue, float Brightness, float Contrast, float Saturation, float Gamma) _adjust = (0, 1, 1, 1, 1);
    private YuvMatrix _matrix = YuvMatrix.Bt709;
    private volatile Task<VideoColorInfo?>? _colorRead;

    /// <summary>
    /// Where the colour description (BT.601 or BT.709, limited or full range) of the item about to play will come
    /// from; null when there is none to read (a stream), and the picture's size decides.
    /// </summary>
    internal void ExpectColor(Task<VideoColorInfo?>? read, string? path)
    {
        _colorRead = read;
        _colorPath = path;
    }

    private volatile string? _colorPath;
    // The colours of the Dolby Vision file playing, when it is profile 5; null for everything else.
    private volatile DoviTrack? _dovi;

    /// <summary>Media time of the picture on screen, as well as libVLC knows it. Picks the metadata for a picture.</summary>
    internal Func<double>? Clock { get; set; }

    /// <summary>Whether the picture is Dolby Vision profile 5, converted here to ordinary colours.</summary>
    public bool DolbyVision => _dovi != null;

    private bool ResolveDovi()
    {
        bool wanted = _colorRead is { IsCompletedSuccessfully: true, Result: { Dovi5: true } };
        var path = _colorPath;
        if (wanted && path != null && _dovi?.Path == path) return true;
        _dovi?.Dispose();
        _dovi = wanted && path != null ? new DoviTrack(path) : null;
        return _dovi != null;
    }

    // Decoder thread, as a picture format arrives. The read started when the item was opened and is over long before
    // the decoder has a frame; a slow disk gets a short wait, and after that the answer is applied when it comes.
    private void ResolveMatrix(int width, int height)
    {
        var read = _colorRead;
        VideoColorInfo? info = null;
        if (read != null)
        {
            try { if (read.Wait(120)) info = read.Result; }
            catch (Exception ex) { Diagnostics.Note("video colour: " + ex.GetBaseException().Message); }
            if (!read.IsCompleted)
                read.ContinueWith(done =>
                {
                    if (!ReferenceEquals(_colorRead, read) || !done.IsCompletedSuccessfully) return;
                    if (UseMatrix(YuvMatrix.For(done.Result, width, height))) Dispatcher.BeginInvoke(Refresh);
                }, TaskScheduler.Default);
        }
        UseMatrix(YuvMatrix.For(info, width, height));
    }

    private bool UseMatrix(YuvMatrix matrix)
    {
        lock (_colorLock)
        {
            if (ReferenceEquals(matrix, _matrix)) return false;
            _matrix = matrix;
            var a = _adjust;
            _color = new ColorTransform(a.Hue, a.Brightness, a.Contrast, a.Saturation, a.Gamma, matrix);
        }
        Diagnostics.Note($"video matrix: gain {matrix.Gain} black {matrix.Black} red {matrix.VR} blue {matrix.UB}");
        return true;
    }

    /// <summary>
    /// Sharpen (VLC's sharpen sigma, 0..1), banding removal radius in source pixels (0 = off, up to 28) and film grain
    /// variance (0..10). Done here rather than with libVLC's filters, which need a reload and reject hardware frames.
    /// </summary>
    public void SetEffects(double sharpen, double bandingRadius, double grain)
    {
        _effects = new FrameEffects(sharpen, bandingRadius, grain);
        Refresh();
    }

    /// <summary>Frames converted so far.</summary>
    public long FramesShown => Interlocked.Read(ref _converted);

    /// <summary>Frames the UI has put on screen so far.</summary>
    public long FramesPresented => Interlocked.Read(ref _presented);

    // While paused no new frame comes, so the last one is converted again with the new look, if its slot still holds it.
    // Never while playing: the next frame (at most one frame time away) already gets the new look, and a refresh would
    // take the converter's time and replace the frames waiting to be shown with an old one.
    private void Refresh()
    {
        if (_external)
        {
            if (_externalLast is { } last) PresentExternal(last.Data, last.Layout, last.SourceWidth, last.SourceHeight);
            return;
        }
        if (_player is { IsPlaying: true }) return;
        lock (_sync)
        {
            int i = _lastIndex;
            if (i < 0 || _closing || _decodes[i] == IntPtr.Zero || _stages[i] != SlotStage.Held || _slotTicket[i] != _lastTicket) return;
            for (int k = 0; k < _slotCount; k++)
                if (_stages[k] is SlotStage.Queued or SlotStage.Converting) return; // a newer frame is on its way anyway
            _stages[i] = SlotStage.Queued;
            _queue.Add((i, _lastTicket, _generation, true));
        }
    }

    public void Attach(MediaPlayer player)
    {
        _player = player;
        player.SetVideoFormatCallbacks(_formatCb, _cleanupCb);
        player.SetVideoCallbacks(_lockCb, _unlockCb, _displayCb);
    }

    /// <summary>Only after Stop has drained every callback.</summary>
    public void Detach(MediaPlayer player)
    {
        // LibVLCSharp rejects null lock delegates; clearing the native callbacks disables vmem output.
        libvlc_video_set_callbacks(player.NativeReference, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        libvlc_video_set_format_callbacks(player.NativeReference, IntPtr.Zero, IntPtr.Zero);
        _player = null;
    }

    [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
    private static extern void libvlc_video_set_callbacks(IntPtr player, IntPtr lockCb, IntPtr unlockCb, IntPtr displayCb, IntPtr opaque);
    [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
    private static extern void libvlc_video_set_format_callbacks(IntPtr player, IntPtr setup, IntPtr cleanup);

    public void SetNativeSize(int width, int height)
    {
        _nativeSize = new Size(Math.Max(0, width), Math.Max(0, height));
        InvalidateVisual();
        VideoSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sample aspect ratio of the current video track (anamorphic content).</summary>
    public void SetPixelAspect(double aspect)
    {
        aspect = aspect is > 0.1 and < 10 ? aspect : 1;
        if (Math.Abs(aspect - _pixelAspect) < 0.0001) return;
        _pixelAspect = aspect;
        InvalidateVisual();
        VideoSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Whether decoded frames are shown. Off after <see cref="Clear"/> until the new media reports a video
    /// track, so a vout left over from the previous video can't flash a stale (green) frame for audio-only media.
    /// </summary>
    public bool AcceptFrames
    {
        get => _acceptFrames;
        set => _acceptFrames = value;
    }

    /// <summary>Drops the last frame (e.g. after Stop) so the frame goes back to the background.</summary>
    public void Clear()
    {
#if DESKTOP_PORT
        if (_holdNextClear) FillBitmap();
#endif
        bool hold = _holdNextClear;
        _holdNextClear = false;
        if (!hold) _still = null;
        _nativeSize = new Size();
        _acceptFrames = false;
        lock (_sync)
        {
            _readyQueue.Clear();
            _staleVout = true;
        }
        // Held: the converter's last frame stays on screen (nothing writes to it again: the next frame gets a new
        // bitmap) until the picture is back, on either route.
        _holding = hold && _still == null && _bitmap != null;
        if (!_holding)
        {
            _bitmap = null;
            _pixelAspect = 1;
        }
        _bitmapGeneration = -1;
        InvalidateVisual();
        VideoSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- the picture held while it moves between the GPU route and the converter (UI thread) ----

    private ImageSource? _still;   // what the GPU route showed, as captured from its window
    private bool _holding;         // the converter's last frame, kept through the reload
    private bool _holdNextClear;

    /// <summary>Whether a held picture is on screen.</summary>
    public bool Holding => _still != null || _holding;

    /// <summary>
    /// Keeps the picture on screen through the reload that moves it to the other route: the converter's last frame, or
    /// <paramref name="capture"/> (the GPU route's window as it looked) drawn over the whole surface. It goes when the
    /// first frame of the new route arrives, or with <see cref="ReleaseHold"/>.
    /// </summary>
    public void HoldPicture(ImageSource? capture)
    {
        _still = capture;
        _holdNextClear = capture != null || _bitmap != null;
        InvalidateVisual();
    }

    public void ReleaseHold()
    {
        _holdNextClear = false;
        if (!Holding) return;
        _still = null;
        if (_holding)
        {
            _holding = false;
            _bitmap = null;
            _pixelAspect = 1;
            VideoSizeChanged?.Invoke(this, EventArgs.Empty);
        }
        InvalidateVisual();
    }

    /// <summary>
    /// Ends the converter for good (application exit, after the player is gone): no more work is accepted, the
    /// converter thread is joined, then the buffers are freed.
    /// </summary>
    public void Shutdown()
    {
        lock (_sync)
        {
            _closing = true;
            Monitor.PulseAll(_sync);
        }
        _queue.CompleteAdding();
        _convertThread.Join(2000);
        _converter.Dispose();
#if DESKTOP_PORT
        _pictures?.Dispose();
#endif
        lock (_convertLock)
        lock (_copyLock)
        lock (_sync) FreeBuffers();
    }

    /// <summary>Copies the current frame for snapshots / thumbnails.</summary>
    public BitmapSource? CaptureFrame()
    {
#if DESKTOP_PORT
        FillBitmap();
#endif
        if (_bitmap == null) return null;
        var visible = Visible;
        if (visible == _pictureSize) return _bitmap.Clone();
        // Same crop as on screen, in the (possibly downscaled) bitmap's pixels.
        int w = Math.Max(1, (int)Math.Round(_bitmap.PixelWidth * visible.Width / _pictureSize.Width));
        int h = Math.Max(1, (int)Math.Round(_bitmap.PixelHeight * visible.Height / _pictureSize.Height));
        var crop = new CroppedBitmap(_bitmap.Clone(), new Int32Rect(0, 0, w, h));
        crop.Freeze();
        return crop;
    }

    /// <summary>Where the picture sits inside this element (after aspect, crop, zoom and rotation), for overlays.</summary>
    public Rect PictureBounds
    {
        get
        {
            var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
            if (_nativeSize.Width > 0)
            {
                var film = Rotation % 180 == 0 ? _nativeSize : new Size(_nativeSize.Height, _nativeSize.Width);
                double scale = Math.Min(bounds.Width / film.Width, bounds.Height / film.Height);
                double width = film.Width * scale, height = film.Height * scale;
                return new Rect((bounds.Width - width) / 2, (bounds.Height - height) / 2, width, height);
            }
            if (_bitmap == null || bounds.Width <= 0 || bounds.Height <= 0) return bounds;
            var (w, h, _, _, _) = PictureSize(bounds);
            bool sideways = Rotation % 180 != 0;
            double bw = sideways ? h : w, bh = sideways ? w : h;
            return new Rect((bounds.Width - bw) / 2, (bounds.Height - bh) / 2, bw, bh);
        }
    }

    // The picture's shown width and height (after crop) and its full drawn size, in device-independent pixels.
    private (double W, double H, double FullW, double FullH, double Scale) PictureSize(Rect bounds)
    {
        var visible = Visible;
        double fw = visible.Width * _pixelAspect, fh = visible.Height;
        if (AspectRatio is double ar and > 0) fw = fh * ar;
        double w = fw, h = fh;
        if (CropRatio is double cr and > 0)
        {
            if (fw / fh > cr) w = fh * cr;
            else h = fw / cr;
        }
        bool sideways = Rotation % 180 != 0;
        double bw = sideways ? h : w, bh = sideways ? w : h;
        double scale = Zoom > 0 ? Zoom : Math.Min(bounds.Width / bw, bounds.Height / bh);
        return (w * scale, h * scale, fw * scale, fh * scale, scale);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        NoteShownSize();

        double r = CornerRadius;
        if (r > 0) dc.PushClip(new RectangleGeometry(bounds, r, r));
        dc.DrawRectangle(Background, null, bounds);

#if DESKTOP_PORT
        if (PlaceFilm(bounds)) { }
        else
#endif
        if (_bitmap != null)
        {
            var visible = Visible;
            // The whole bitmap, including any padding past the visible picture (clipped below).
            double padX = _pictureSize.Width / visible.Width, padY = _pictureSize.Height / visible.Height;
            var (w, h, fw, fh, _) = PictureSize(bounds);
            double left = bounds.Width / 2, top = bounds.Height / 2;
            if (_shownSize != null)
            {
                // Made for this size: pixel on pixel, which WPF copies instead of stretching.
                double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                bool fits = Math.Abs(fw * padX * dpi - _bitmap.PixelWidth) < 2.5 && Math.Abs(fh * padY * dpi - _bitmap.PixelHeight) < 2.5;
                RenderOptions.SetBitmapScalingMode(this, fits ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear);
                if (fits)
                {
                    w *= _bitmap.PixelWidth / dpi / (fw * padX); h *= _bitmap.PixelHeight / dpi / (fh * padY);
                    fw = _bitmap.PixelWidth / dpi; fh = _bitmap.PixelHeight / dpi;
                    padX = padY = 1;
                    left = Math.Floor((left - fw / 2) * dpi) / dpi + fw / 2;
                    top = Math.Floor((top - fh / 2) * dpi) / dpi + fh / 2;
                }
            }

            dc.PushTransform(new TranslateTransform(left, top));
            dc.PushTransform(new RotateTransform(Rotation));
            dc.PushTransform(new ScaleTransform(FlipHorizontal ? -1 : 1, FlipVertical ? -1 : 1));
            dc.PushClip(new RectangleGeometry(new Rect(-w / 2, -h / 2, w, h)));
            dc.DrawImage(_bitmap, new Rect(-fw / 2, -fh / 2, fw * padX, fh * padY));
            dc.Pop();
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
        else if (_still != null) dc.DrawImage(_still, bounds);

        if (r > 0) dc.Pop();
    }

#if !DESKTOP_PORT
    private void OnRendering(object? sender, EventArgs e)
    {
        Diagnostics.Count(Counter.RenderTicks);
        if (_external)
        {
            // Reverse playback owns the picture; anything libVLC still delivers (it is paused) is not shown.
            bool dropped;
            lock (_sync) { dropped = _readyQueue.Count > 0; _readyQueue.Clear(); }
            if (dropped) _idleRenderTicks = 0; else RenderTickIdle();
            // libVLC keeps redisplaying its paused picture; if WPF is handed nothing to compose
            // for those, its dispatcher stalls for seconds (measured: 100 ms timers firing 2.4 s
            // late). Touching one pixel of the hidden bitmap keeps the compositor ticking.
            if (dropped && _bitmap != null)
            {
                _bitmap.Lock();
                _bitmap.AddDirtyRect(new Int32Rect(0, 0, 1, 1));
                _bitmap.Unlock();
            }
            return;
        }
        lock (_copyLock)
        {
            int index;
            lock (_sync)
            {
                if (!_readyQueue.TryDequeue(out index)) index = -1;
                else _shown = index;
            }
            if (index < 0)
            {
                // Below the screen's rate (24, 25, 30 fps) most ticks have no frame. WPF then composes nothing and times
                // its next tick with a coarse timer instead of the screen's refresh (measured: about 40 ticks a second on
                // a 60 Hz screen), so a waiting frame reaches the screen one or two refreshes late and the gaps between
                // frames come out uneven. Marking one pixel changed keeps every tick on the refresh.
                if (_bitmap != null && _bitmapGeneration == _generation && _acceptFrames)
                {
                    _bitmap.Lock();
                    _bitmap.AddDirtyRect(new Int32Rect(0, 0, 1, 1));
                    _bitmap.Unlock();
                }
                RenderTickIdle();
                return;
            }
            lock (_sync)
            {
                _idleRenderTicks = 0;
                // Checked where frames reach the screen, independently of the guards that keep them out of the queue.
                if (_staleVout && _acceptFrames) Diagnostics.Count(Counter.StalePresented);
            }

            if (_acceptFrames)
            {
                long t0 = Stopwatch.GetTimestamp();
                var l = _layout;
                if (_bitmapGeneration != _generation)
                {
                    if (Holding) Diagnostics.Note("picture hold ends: first converted frame");
                    _still = null;
                    _holding = false;
                    _bitmap = new WriteableBitmap(l.Width, l.Height, 96, 96, PixelFormats.Bgr32, null);
                    _pictureSize = new Size(l.SourceWidth, l.SourceHeight);
                    _bitmapGeneration = _generation;
                    InvalidateVisual();
                    Dispatcher.BeginInvoke(DispatcherPriority.Render, () => VideoSizeChanged?.Invoke(this, EventArgs.Empty));
                }

                _bitmap!.WritePixels(new Int32Rect(0, 0, l.Width, l.Height), _buffers[index], _bufferSize, l.Pitch);
                long t1 = Stopwatch.GetTimestamp();
                Interlocked.Increment(ref _presented);
                if (Diagnostics.Trace != null)
                {
                    if (_lastPresent == 0) Diagnostics.Mark("first picture handed to WPF");
                    Diagnostics.Count(Counter.Presented);
                    Diagnostics.Time(Stage.UiCopy, t1 - t0);
                    if (_bufferStamp[index] != 0) Diagnostics.Time(Stage.DisplayToPresent, t1 - _bufferStamp[index]);
                    if (_lastPresent != 0) Diagnostics.Time(Stage.PresentInterval, t1 - _lastPresent);
                }
                _lastPresent = t1;
            }

            lock (_sync) _shown = -1;
        }
    }
#endif

    // ---- frames from elsewhere: reverse playback (UI thread) ----

    private bool _external;
    private FrameConverter? _externalConverter;
    private IntPtr _externalOut, _externalScratch, _externalLuma;
    private int _externalSize;
    private (IntPtr Data, FrameLayout Layout, int SourceWidth, int SourceHeight)? _externalLast;
    private long _externalPresented;

    /// <summary>True while frames come from <see cref="PresentExternal"/> rather than libVLC.</summary>
    public bool External => _external;

    /// <summary>Frames put on screen through <see cref="PresentExternal"/>.</summary>
    public long ExternalPresented => _externalPresented;

    /// <summary>From now on the picture comes from <see cref="PresentExternal"/>; libVLC's frames are ignored.</summary>
    public void BeginExternal() => _external = true;

    /// <summary>
    /// Shows one NV12 frame converted like libVLC's (colour, effects; then crop, rotation and zoom when drawn). The
    /// caller keeps the buffer unchanged until the next frame or <see cref="EndExternal"/>: a look change re-converts it.
    /// </summary>
    internal unsafe void PresentExternal(IntPtr nv12, FrameLayout l, int sourceWidth, int sourceHeight)
    {
        if (!_external || nv12 == IntPtr.Zero) return;
        _externalLast = (nv12, l, sourceWidth, sourceHeight);
        int size = l.Pitch * l.OutputRows;
        if (_externalSize != size)
        {
            FreeExternal();
            _externalOut = (IntPtr)NativeMemory.AlignedAlloc((nuint)size, 64);
            _externalScratch = (IntPtr)NativeMemory.AlignedAlloc((nuint)size, 64);
            _externalLuma = (IntPtr)NativeMemory.AlignedAlloc((nuint)(l.Width * l.Height), 64);
            _externalSize = size;
        }
        _externalConverter ??= new FrameConverter();
        _externalConverter.Dovi = _dovi?.At(Clock?.Invoke() ?? 0);
        _externalConverter.Run(l, nv12, _externalOut, _externalScratch, _externalLuma, _color, _effects, (uint)Interlocked.Increment(ref _serial));
        var picture = new Size(sourceWidth, sourceHeight);
        if (_bitmap == null || _bitmapGeneration != -2 || _bitmap.PixelWidth != l.Width || _bitmap.PixelHeight != l.Height || _pictureSize != picture)
        {
            _bitmap = new WriteableBitmap(l.Width, l.Height, 96, 96, PixelFormats.Bgr32, null);
            _pictureSize = picture;
            _bitmapGeneration = -2; // not libVLC's: its next frame makes a bitmap of its own
            InvalidateVisual();
            VideoSizeChanged?.Invoke(this, EventArgs.Empty);
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, l.Width, l.Height), _externalOut, size, l.Pitch);
#if DESKTOP_PORT
        InvalidateVisual();
#endif
        _externalPresented++;
    }

    /// <summary>
    /// Back to libVLC's frames. While paused its last frame is shown again at once; otherwise the external picture
    /// stays until libVLC's next one replaces it.
    /// </summary>
    /// <summary>Diagnostic: disposes the external converter only (recreated by the next external frame).</summary>
    internal void DropExternalConverter()
    {
        _externalConverter?.Dispose();
        _externalConverter = null;
    }

    public void EndExternal()
    {
        _external = false;
        _externalLast = null;
        FreeExternal();
        _externalConverter?.Dispose();
        _externalConverter = null;
        Refresh();
    }

    /// <summary>
    /// A <see cref="Services.PictureSignature"/> of libVLC's latest frame (also while external pictures are shown), or
    /// null when there is none. <see cref="FramesShown"/> tells when a new one has arrived.
    /// </summary>
    internal byte[]? LibVlcSignature() =>
        ReadLibVlcFrame((p, l) => Services.PictureSignature.Of(p, l.DecodePitch, l.SourceWidth, l.SourceHeight));

    /// <summary>Reads libVLC's latest frame (NV12 in its layout) while it can't be reused; null when there is none.</summary>
    internal unsafe T? ReadLibVlcFrame<T>(Func<IntPtr, FrameLayout, T> read) where T : class
    {
        lock (_sync)
        {
            int i = _lastIndex;
            if (i < 0 || _closing || _staleVout || _decodes[i] == IntPtr.Zero || _stages[i] != SlotStage.Held || _slotTicket[i] != _lastTicket) return null;
            if (!_layout.Deep) return read(_decodes[i], _layout);
            // Ten-bit frames are handed over as the eight-bit ones readers know: the upper byte of every sample.
            var l = FrameLayout.For(_layout.DecodePitch / 2, _layout.DecodeRows, _layout.Width, _layout.Height, _layout.SourceWidth, _layout.SourceHeight);
            var copy = (byte*)NativeMemory.Alloc((nuint)l.DecodeSize);
            try
            {
                byte* from = (byte*)_decodes[i];
                int samples = l.DecodePitch * l.DecodeRows;
                if (_layout.Planar)
                {
                    ushort* y = (ushort*)from, u = (ushort*)(from + _layout.UvOffset), v = (ushort*)(from + _layout.VOffset);
                    for (int n = 0; n < samples; n++) copy[n] = (byte)(y[n] >> 2);
                    for (int n = 0; n < samples / 4; n++) (copy[samples + 2 * n], copy[samples + 2 * n + 1]) = ((byte)(u[n] >> 2), (byte)(v[n] >> 2));
                }
                else for (int n = 0, size = samples * 3 / 2; n < size; n++) copy[n] = from[2 * n + 1];
                return read((IntPtr)copy, l);
            }
            finally { NativeMemory.Free(copy); }
        }
    }

    private void FreeExternal()
    {
        Free(ref _externalOut);
        Free(ref _externalScratch);
        Free(ref _externalLuma);
        _externalSize = 0;
    }

    // ---- libVLC callbacks (decoder / vout threads) ----

    /// <summary>
    /// libVLC 3 hands over pointers into its video_format_t, where x/y offset and the visible width/height follow
    /// i_width and i_height (vmem.c, vlc_es.h). (0, 0) unless the layout and the values look exactly like that.
    /// </summary>
    private static unsafe (int Width, int Height) PictureIn(ref uint width, ref uint height)
    {
        fixed (uint* w = &width)
        fixed (uint* h = &height)
        {
            if (h != w + 1 || w[2] != 0 || w[3] != 0) return (0, 0);
            uint vw = w[4], vh = w[5];
            bool fits = vw > 1 && vh > 1 && (vw & 1) == 0 && (vh & 1) == 0 && vw <= *w && vh <= *h && *w - vw < 64 && *h - vh < 64;
            return fits ? ((int)vw, (int)vh) : (0, 0);
        }
    }

    private unsafe uint OnFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        int srcW = (int)width, srcH = (int)height;
        (_formatWidth, _formatHeight) = PictureIn(ref width, ref height);
        byte* c = (byte*)chroma;
        string offered = new(new[] { (char)c[0], (char)c[1], (char)c[2], (char)c[3] });
        // Hardware decoders offer an opaque surface (DX11, DX10, DXA9, DXA0; VAOP, VAO0, VDV0 on Linux); anything else was
        // decoded in software.
        bool softwareFrames = offered[..2] is not ("DX" or "VA" or "VD");

        // A software decoder reports its padded frame (1920x1090 for 1080p H.264) and libVLC then stretches the picture
        // to fill it: a bicubic pass over every frame, a whole core at 2160p60 (2026-12-07), and a second resampling
        // here to undo it. Asking for the picture's own size leaves libVLC a plain copy. Hardware surfaces are copied
        // as they are, padding included, so their size is never changed.
        int expectedW = _expectedWidth, expectedH = _expectedHeight;
        bool ownSize = softwareFrames && FitsFrame(expectedW, srcW) && FitsFrame(expectedH, srcH) && (expectedW != srcW || expectedH != srcH);
        if (ownSize)
        {
            width = (uint)(srcW = expectedW);
            height = (uint)(srcH = expectedH);
        }

        var (visibleW, visibleH) = ownSize ? (srcW, srcH) : VisibleFor(srcW, srcH);
        ResolveMatrix(visibleW > 0 ? visibleW : srcW, visibleH > 0 ? visibleH : srcH);
        // Dolby Vision keeps its ten bits up to the conversion: its steps are far coarser than ordinary video's at eight.
        // Other ten-bit pictures are taken as they are too, where libVLC would need a resampling pass to make them eight.
        // That goes for the graphics card's as well (DX10, DXA0): 4K60 came at 41 to 48 a second as NV12 and at 60 as P010.
        // VA-API's come in planes: libVLC 3.0.24 writes past its memory when it fetches them as P010, and crashes. A software
        // decoder's planes are taken as P010 all the same: as they are, libVLC would resample them to cut off the padding.
        bool planar = offered is "VAO0";
        bool deep = ResolveDovi() || planar || offered is "I0AL" or "P010" or "CVPP" or "DX10" or "DXA0";
        if (planar) "I0AL"u8.CopyTo(new Span<byte>(c, 4));
        else if (deep) "P010"u8.CopyTo(new Span<byte>(c, 4));
        else "NV12"u8.CopyTo(new Span<byte>(c, 4));
        var outputLimit = OutputLimit(visibleW > 0 ? visibleW : srcW, visibleH > 0 ? visibleH : srcH, !_effects.IsNone, _expectedRate);
        var layout = FrameLayout.For(srcW, srcH, outputLimit.Width, outputLimit.Height, visibleW, visibleH, deep, planar);
        pitches = (uint)layout.DecodePitch;
        lines = (uint)layout.DecodeRows;
        for (int plane = 1; plane <= (planar ? 2 : 1); plane++)
        {
            System.Runtime.CompilerServices.Unsafe.Add(ref pitches, plane) = (uint)(planar ? layout.DecodePitch / 2 : layout.DecodePitch);
            System.Runtime.CompilerServices.Unsafe.Add(ref lines, plane) = (uint)(layout.DecodeRows / 2);
        }
        int decodeSize = layout.DecodeSize;
        int dw = layout.Width, dh = layout.Height, outPitch = layout.Pitch, outRows = layout.OutputRows;
        bool exact = layout.Exact;
        int limit = (int)Math.Clamp(SlotBudget / decodeSize, InitialSlots, MaxSlots);
        if (Diagnostics.Faults.MaxSlots > 0) limit = Math.Clamp(Diagnostics.Faults.MaxSlots, 1, MaxSlots);

        lock (_convertLock)
        lock (_copyLock)
        lock (_sync)
        {
            FreeBuffers();
            _scratch = (IntPtr)NativeMemory.AlignedAlloc((nuint)(outPitch * outRows), 64);
            _lumaPlane = (IntPtr)NativeMemory.AlignedAlloc((nuint)(dw * dh), 64);
            if (Diagnostics.Verify)
            {
                _verifyOut = (IntPtr)NativeMemory.AlignedAlloc((nuint)(outPitch * outRows), 64);
                _verifyScratch = (IntPtr)NativeMemory.AlignedAlloc((nuint)(outPitch * outRows), 64);
            }
            _decodeSize = decodeSize;
            _slotLimit = limit;
            _slotCount = Math.Min(InitialSlots, limit);
            for (int i = 0; i < _slotCount; i++) _decodes[i] = (IntPtr)NativeMemory.AlignedAlloc((nuint)decodeSize, 64);
            _discard = (IntPtr)NativeMemory.AlignedAlloc((nuint)decodeSize, 64);
            _layout = layout;
            _outputLimit = outputLimit;
            _bufferSize = outPitch * outRows;
            _closing = false;
            _staleVout = false;
            _generation++;
        }
        Diagnostics.Count(Counter.FormatChanges);
        Diagnostics.Note($"format {srcW}x{srcH} visible {layout.SourceWidth}x{layout.SourceHeight} -> {dw}x{dh} exact={exact} twoToOne={layout.TwoToOne} slots={_slotCount}/{limit} workers={FrameConverter.WorkersFor(layout, false)}/{FrameConverter.WorkersFor(layout, true)} (effects off/on) offered={offered} ownSize={ownSize}");
        return 1;
    }

    private void OnCleanup(ref IntPtr opaque)
    {
        // Stop accepting work and wake any waiting lock first, then wait for the converter, then free.
        lock (_sync)
        {
            _closing = true;
            _generation++;
            Monitor.PulseAll(_sync);
        }
        lock (_convertLock)
        lock (_copyLock)
        lock (_sync) FreeBuffers();
        Diagnostics.Count(Counter.Cleanups);
    }

    // The picture identifier is the lock's ticket, so display and unlock can be matched to the slot they belong to.
    private unsafe IntPtr OnLock(IntPtr opaque, IntPtr planes)
    {
        IntPtr buffer;
        long ticket;
        int uvOffset, vOffset;
        lock (_sync)
        {
            int thread = Environment.CurrentManagedThreadId;
            for (int i = 0; i < _slotCount; i++)
            {
                if (_vlc[i] != VlcState.AwaitDisplay || _lockThread[i] != thread) continue;
                // This thread locked that picture, unlocked it, and has moved on without displaying it: dropped.
                _vlc[i] = VlcState.None;
                Interlocked.Increment(ref _vlcDropped);
                Diagnostics.Count(Counter.VlcDropped);
            }
            int index = TakeSlot();
            ticket = ++_ticket;
            if (index < 0)
            {
                // Nothing free in time: the picture is decoded into the discard buffer and never shown.
                ticket |= DiscardFlag;
                buffer = _discard;
                Interlocked.Increment(ref _discarded);
                Diagnostics.Count(Counter.Discarded);
            }
            else
            {
                _vlc[index] = VlcState.Locked;
                _lockThread[index] = thread;
                _displayed[index] = false;
                _stages[index] = SlotStage.Free;
                _slotTicket[index] = ticket;
                buffer = _decodes[index];
            }
            uvOffset = _layout.UvOffset;
            vOffset = _layout.Planar ? _layout.VOffset : 0;
        }
        Diagnostics.Count(Counter.Locks);
        ((IntPtr*)planes)[0] = buffer;
        ((IntPtr*)planes)[1] = buffer + uvOffset;
        if (vOffset > 0) ((IntPtr*)planes)[2] = buffer + vOffset;
        return (IntPtr)ticket;
    }

    private void OnUnlock(IntPtr opaque, IntPtr picture, IntPtr planes)
    {
        long ticket = picture.ToInt64();
        if ((ticket & DiscardFlag) != 0) return;
        if (Diagnostics.Faults.DelayUnlockMs > 0)
        {
            Diagnostics.Count(Counter.FaultDelayedUnlocks);
            Thread.Sleep(Diagnostics.Faults.DelayUnlockMs);
        }
        lock (_sync)
        {
            int index = Find(ticket);
            if (index < 0 || _vlc[index] != VlcState.Locked) return;
            // Displayed already (direct rendering): libVLC is done with it. Otherwise display is still to come.
            _vlc[index] = _displayed[index] ? VlcState.None : VlcState.AwaitDisplay;
            if (_vlc[index] == VlcState.None) Monitor.PulseAll(_sync);
        }
    }

    private long _displayCount;

    private void OnDisplay(IntPtr opaque, IntPtr picture)
    {
        // Hand the slot to the converter thread. The slot is still the one the decoder wrote, so nothing is copied here.
        long ticket = picture.ToInt64();
        Diagnostics.Count(Counter.Displays);
        if ((ticket & DiscardFlag) != 0) return;
        if (Diagnostics.Faults.OmitDisplayEvery > 0 && ++_displayCount % Diagnostics.Faults.OmitDisplayEvery == 0)
        {
            Diagnostics.Count(Counter.FaultOmittedDisplays);
            return;
        }
        lock (_sync)
        {
            int index = Find(ticket);
            if (index < 0)
            {
                // The slot was reclaimed or freed before its display: the picture is lost.
                if (!_closing)
                {
                    Interlocked.Increment(ref _missed);
                    Diagnostics.Count(Counter.DisplayMissed);
                }
                return;
            }
            // A second display of the same picture (a redraw) finds the slot already on its way.
            if (_displayed[index] || _closing) return;
            _displayed[index] = true;
            Interlocked.Increment(ref _delivered);
            if (_vlc[index] == VlcState.AwaitDisplay) _vlc[index] = VlcState.None;
            _stages[index] = SlotStage.Queued;
            _slotStamp[index] = Stopwatch.GetTimestamp();
            _queue.Add((index, ticket, _generation, false));
        }
    }

    // Caller holds _sync.
    private int Find(long ticket)
    {
        for (int i = 0; i < _slotCount; i++)
            if (_slotTicket[i] == ticket && _decodes[i] != IntPtr.Zero) return i;
        return -1;
    }

    // Caller holds _sync. A slot neither libVLC nor the converter is using (the held last frame counts as unused once
    // playback moves on); otherwise a new slot within the budget; otherwise a bounded wait; -1 when none came.
    private int TakeSlot()
    {
        // LockWait is the whole time one lock spent blocked (all wake-ups), recorded only for locks that had to wait.
        long waitStart = 0;
        int slot = TakeSlot(ref waitStart);
        if (waitStart != 0) Diagnostics.Time(Stage.LockWait, Stopwatch.GetTimestamp() - waitStart);
        return slot;
    }

    private int TakeSlot(ref long waitStart)
    {
        long deadline = 0;
        while (true)
        {
            int held = -1;
            for (int i = 0; i < _slotCount; i++)
            {
                if (_vlc[i] != VlcState.None || _decodes[i] == IntPtr.Zero) continue;
                if (_stages[i] == SlotStage.Free) return i;
                if (_stages[i] == SlotStage.Held) held = i;
            }
            if (held >= 0)
            {
                if (_lastIndex == held) _lastIndex = -1;
                return held;
            }
            if (_slotCount < _slotLimit && _decodeSize > 0)
            {
                int i = _slotCount++;
                unsafe { _decodes[i] = (IntPtr)NativeMemory.AlignedAlloc((nuint)_decodeSize, 64); }
                _vlc[i] = VlcState.None;
                _stages[i] = SlotStage.Free;
                _slotTicket[i] = 0;
                Diagnostics.Count(Counter.SlotsGrown);
                Diagnostics.Note($"slots grown to {_slotCount}/{_slotLimit}");
                return i;
            }
            if (_closing || _decodeSize == 0) return -1;
            long now = Stopwatch.GetTimestamp();
            if (deadline == 0)
            {
                deadline = now + Diagnostics.Faults.LockWaitMs * Stopwatch.Frequency / 1000;
                waitStart = now;
                Diagnostics.Count(Counter.LockWaits);
            }
            if (now >= deadline)
            {
                Diagnostics.Count(Counter.LockTimeouts);
                return -1;
            }
            Monitor.Wait(_sync, TimeSpan.FromTicks(Math.Max(1, (deadline - now) * TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
        }
    }

    // Converts the queued frames in order, each into an output buffer the UI isn't using. Runs for the life of the surface.
    private (ColorTransform Color, FrameEffects Effects) _convertedLook;

    // Under _sync: the queued picture is byte for byte the one last converted, with the same look, and that is still held.
    private unsafe bool IsRedisplay(int index)
    {
        int last = _lastIndex;
        if (last < 0 || last == index || _stages[last] != SlotStage.Held || _decodes[last] == IntPtr.Zero || _slotTicket[last] != _lastTicket) return false;
        if (!ReferenceEquals(_convertedLook.Color, _color) || !ReferenceEquals(_convertedLook.Effects, _effects)) return false;
        return new ReadOnlySpan<byte>((void*)_decodes[index], _decodeSize).SequenceEqual(new ReadOnlySpan<byte>((void*)_decodes[last], _decodeSize));
    }

    private void ConvertLoop()
    {
        foreach (var (index, ticket, generation, refresh) in _queue.GetConsumingEnumerable())
        {
            lock (_convertLock)
            {
                int target;
                FrameLayout layout;
                bool paused = !refresh && _player is { IsPlaying: false };
                lock (_sync)
                {
                    // A frame queued before a format change or cleanup has no buffers any more: drop it.
                    if (generation != _generation || _closing || _decodes[index] == IntPtr.Zero
                        || _slotTicket[index] != ticket || _stages[index] != SlotStage.Queued)
                        continue;
                    if (_staleVout)
                    {
                        // The previous item's picture: not converted. Counted when it would have been shown.
                        if (_acceptFrames) Diagnostics.Count(Counter.StaleBlocked);
                        _stages[index] = refresh ? SlotStage.Held : SlotStage.Free;
                        Monitor.PulseAll(_sync);
                        continue;
                    }
                    if (!refresh && _queue.Count >= SupersedeBacklog)
                    {
                        // Falling behind: skip this frame for the newer ones queued after it.
                        _stages[index] = SlotStage.Free;
                        Interlocked.Increment(ref _superseded);
                        Diagnostics.Count(Counter.Superseded);
                        Monitor.PulseAll(_sync);
                        continue;
                    }
                    if (!refresh && paused && IsRedisplay(index))
                    {
                        // libVLC redraws its paused picture ~12 times a second; a copy of what is on screen is not converted
                        // again. A paused seek, frame step or subtitle change differs and goes through.
                        _stages[index] = SlotStage.Free;
                        Diagnostics.Count(Counter.Redisplays);
                        Monitor.PulseAll(_sync);
                        continue;
                    }
                    _stages[index] = SlotStage.Converting;
                    target = FreeIndex();
                    layout = _layout;
                }

                if (Diagnostics.Faults.HoldConvertMs > 0)
                {
                    Diagnostics.Count(Counter.FaultHolds);
                    Thread.Sleep(Diagnostics.Faults.HoldConvertMs);
                }
                long t0 = Stopwatch.GetTimestamp();
                var color = _color;
                var effects = _effects;
                _convertedLook = (color, effects);
                uint seed = (uint)Interlocked.Read(ref _serial);
                bool ok = true, queued = false, verify = Diagnostics.Verify;
#if DESKTOP_PORT
                Raw? raw = null;
#endif
                try
                {
                    _converter.Dovi = layout.Deep && !layout.Planar && _dovi is { } track ? track.At(Clock?.Invoke() ?? 0) ?? DoviMapping.Default : null;
#if DESKTOP_PORT
                    raw = RawFor(layout, color, effects);
                    verify &= raw == null;
                    if (raw != null) _converter.Pack(layout, raw.Layout, _decodes[index], _buffers[target]);
                    else
#endif
                    _converter.Run(layout, _decodes[index], _buffers[target], _scratch, _lumaPlane, color, effects, seed);
                }
                catch (InvalidOperationException ex)
                {
                    ok = false;
                    Diagnostics.Note("convert failed: " + ex.InnerException?.Message);
                }
                Diagnostics.Time(Stage.ConvertTotal, Stopwatch.GetTimestamp() - t0);
                if (ok && verify && _verifyOut != IntPtr.Zero && seed % 30 == 0)
                    VerifyFrame(layout, index, target, color, effects, seed);

                lock (_sync)
                {
                    if (_lastIndex >= 0 && _lastIndex != index && _stages[_lastIndex] == SlotStage.Held) _stages[_lastIndex] = SlotStage.Free;
                    _stages[index] = SlotStage.Held;
                    _lastIndex = index;
                    _lastTicket = ticket;
                    if (ok && _staleVout)
                    {
                        // Converting when the next item started opening (Clear): the previous item's picture.
                        if (_acceptFrames) Diagnostics.Count(Counter.StaleBlocked);
                        ok = false;
                    }
                    if (ok)
                    {
                        // A refresh (look changed while paused) replaces what is waiting. Nothing should be waiting while
                        // paused, but anything that was is a frame never shown, so it is counted.
                        if (refresh)
                        {
                            for (int n = _readyQueue.Count; n > 0; n--)
                            {
                                Interlocked.Increment(ref _uiReplaced);
                                Diagnostics.Count(Counter.UiReplaced);
                            }
                            _readyQueue.Clear();
                        }
                        // Above 1× the line is always full, so a long one would only hold the picture back.
                        if (_readyQueue.Count >= MaxPresentQueue || (_readyQueue.Count >= FastPresentQueue && _player?.Rate > 1.001f))
                        {
                            // The UI fell MaxPresentQueue frames behind: the oldest waiting frame is never shown.
                            _readyQueue.Dequeue();
                            // Above 1× more frames arrive than the screen can show: that is sampling, not a loss.
                            if (_player?.Rate > 1.001f)
                            {
                                Interlocked.Increment(ref _uiSampled);
                                Diagnostics.Count(Counter.UiSampled);
                            }
                            else
                            {
                                Interlocked.Increment(ref _uiReplaced);
                                Diagnostics.Count(Counter.UiReplaced);
                            }
                        }
                        _readyQueue.Enqueue(target);
                        _bufferStamp[target] = _slotStamp[index];
#if DESKTOP_PORT
                        _bufferRaw[target] = raw;
#endif
                        queued = true;
                        Interlocked.Increment(ref _serial);
                        if (refresh) Diagnostics.Count(Counter.Refreshes);
                        else
                        {
                            Interlocked.Increment(ref _converted);
                            Diagnostics.Count(Counter.Converted);
                        }
                    }
                    Monitor.PulseAll(_sync);
                }
                if (queued) RequestRender();
            }
        }
    }

    // VLC_REDESIGN_VERIFY: the same frame again through the scalar reference, compared byte for byte.
    private unsafe void VerifyFrame(FrameLayout l, int index, int target, ColorTransform color, FrameEffects fx, uint seed)
    {
        _converter.RunReference(l, _decodes[index], _verifyOut, _verifyScratch, _lumaPlane, color, fx, seed);
        Diagnostics.Count(Counter.VerifyFrames);
        byte* a = (byte*)_buffers[target], b = (byte*)_verifyOut;
        for (int y = 0; y < l.Height; y++)
        {
            var fast = new ReadOnlySpan<byte>(a + (nint)y * l.Pitch, l.Width * 4);
            var reference = new ReadOnlySpan<byte>(b + (nint)y * l.Pitch, l.Width * 4);
            int at = fast.CommonPrefixLength(reference);
            if (at < fast.Length)
            {
                Diagnostics.Count(Counter.VerifyMismatches);
                Diagnostics.Note($"verify mismatch frame {seed} at x={at / 4} y={y} ch={at % 4}: fast={fast[at]} ref={reference[at]} fx=({fx.Sharpen},{fx.BandingRadius},{fx.Grain})");
                return;
            }
        }
    }

    // A buffer nobody is using: not waiting in the queue and not being copied. There is always one, because the queue
    // holds at most MaxPresentQueue (and drops its oldest before taking more). Caller holds _sync.
    // Made when first needed: a player that keeps up only ever uses two or three of them.
    private unsafe int FreeIndex()
    {
        for (int i = 0; i < BufferCount; i++)
            if (i != _shown && !_readyQueue.Contains(i))
            {
                if (_buffers[i] == IntPtr.Zero) _buffers[i] = (IntPtr)NativeMemory.AlignedAlloc((nuint)_bufferSize, 64);
                return i;
            }
        throw new InvalidOperationException("no free output buffer");
    }

    private static unsafe void Free(ref IntPtr p)
    {
        if (p != IntPtr.Zero) NativeMemory.AlignedFree((void*)p);
        p = IntPtr.Zero;
    }

    // Caller holds all three locks.
    private void FreeBuffers()
    {
#if DESKTOP_PORT
        KeepFilm();
#endif
        for (int i = 0; i < BufferCount; i++)
        {
            Free(ref _buffers[i]);
            _bufferStamp[i] = 0;
        }
        Free(ref _scratch);
        Free(ref _lumaPlane);
        Free(ref _verifyOut);
        Free(ref _verifyScratch);
        Free(ref _discard);
        _lastIndex = -1;
        for (int i = 0; i < MaxSlots; i++)
        {
            Free(ref _decodes[i]);
            _vlc[i] = VlcState.None;
            _displayed[i] = false;
            _stages[i] = SlotStage.Free;
            _slotTicket[i] = 0;
        }
        _slotCount = 0;
        _decodeSize = 0;
        while (_queue.TryTake(out _)) { }
        _readyQueue.Clear();
        _shown = -1;
        Monitor.PulseAll(_sync);
    }
}

/// <summary>
/// Frame-flow totals. Lost frames: libVLC filled them but never displayed them (late / flushed), no slot was free in
/// time (discarded), the converter skipped them to catch up (superseded), their display found the slot gone (missed),
/// or the UI fell more than the present queue behind and never showed them (UiReplaced). UiSampled frames were dropped
/// the same way while playing above 1×, where more frames arrive than the screen can show; they are reported
/// separately and are not losses. libVLC's own drops before a frame reaches the surface are not seen here (its
/// statistics and log report them).
/// </summary>
/// <summary>Pipeline totals. Delivered: pictures libVLC handed over for display (first display call per picture).</summary>
public readonly record struct FrameCounts(long Converted, long Presented, long VlcDropped, long Discarded, long Superseded, long Missed, long UiReplaced, long UiSampled, long Delivered)
{
    public long Lost => VlcDropped + Discarded + Superseded + Missed + UiReplaced;
}

