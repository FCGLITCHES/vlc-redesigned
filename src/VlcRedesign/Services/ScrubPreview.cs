using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace VlcRedesign.Services;

/// <summary>
/// Seek-bar hover thumbnails (Figma "thumbnail", 252×142): a silent second libVLC player that decodes
/// the current file into a small buffer, parked paused and moved to whatever time the pointer is over.
/// Requests are coalesced so only the latest hovered time is decoded.
/// </summary>
public sealed class ScrubPreview : IDisposable
{
    public const int FrameWidth = 252 * 2, FrameHeight = 142 * 2;
    private const int Pitch = FrameWidth * 4;

    private readonly Dispatcher _ui;
    private readonly LibVLC _libVlc;
    private readonly MediaPlayer.LibVLCVideoLockCb _lockCb;
    private readonly MediaPlayer.LibVLCVideoUnlockCb _unlockCb;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _displayCb;
    private readonly IntPtr _buffer = Marshal.AllocHGlobal(Pitch * FrameHeight);
    private readonly object _gate = new();
    private readonly DispatcherTimer _throttle;
    private MediaPlayer? _player;
    private Media? _media;
    private string? _path;
    private long _wanted = -1, _shown = -1;
    private bool _ready, _framePending, _disposed;
    private WriteableBitmap? _bitmap;

    public ScrubPreview(Dispatcher ui, LibVLC libVlc)
    {
        _ui = ui;
        _libVlc = libVlc;
        _lockCb = (_, planes) => { Monitor.Enter(_gate); Marshal.WriteIntPtr(planes, _buffer); return IntPtr.Zero; };
        _unlockCb = (_, _, _) => Monitor.Exit(_gate);
        _displayCb = (_, _) =>
        {
            if (_framePending) return;
            _framePending = true;
            _ui.BeginInvoke(Publish, DispatcherPriority.Render);
        };
        _throttle = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Input, callback: (_, _) => Pump(), dispatcher: ui) { IsEnabled = false };
    }

    /// <summary>Raised on the UI thread with the frame for the most recently requested time.</summary>
    public event Action<ImageSource, long>? FrameReady;

    /// <summary>Asks for the frame at <paramref name="ms"/> of <paramref name="path"/>; cheap to call on every mouse move.</summary>
    public void Request(string path, long ms)
    {
        if (_disposed) return;
        if (!string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) Open(path);
        _wanted = Math.Max(0, ms);
        if (!_throttle.IsEnabled) { Pump(); _throttle.Start(); }
    }

    /// <summary>Stops decoding (pointer left the bar); the file stays open for the next hover.</summary>
    public void Idle() => _throttle.Stop();

    private void Open(string path)
    {
        Close();
        _path = path;
        _ready = false;
        _shown = -1;
        // No real audio output, and never Mute: every player in the process shares one Windows audio session, so
        // muting this one muted the main player too (its sound stopped until a pause/play re-applied the volume).
        var player = new MediaPlayer(_libVlc) { EnableHardwareDecoding = false };
        player.SetAudioOutput("adummy");
        player.SetVideoFormat("RV32", FrameWidth, FrameHeight, Pitch);
        player.SetVideoCallbacks(_lockCb, _unlockCb, _displayCb);
        player.Playing += (_, _) => _ui.BeginInvoke(() =>
        {
            if (_player != player) return;
            ThreadPool.QueueUserWorkItem(_ => player.SetPause(true));
            _ready = true;
            _shown = -1;
        });
        _player = player;
        _media = new Media(_libVlc, new Uri(path), ":no-audio", ":no-spu", ":no-sub-autodetect-file", ":avcodec-threads=2",
            ":input-fast-seek");
        var media = _media;
        ThreadPool.QueueUserWorkItem(_ => { try { player.Play(media); } catch (Exception) { } });
    }

    private void Pump()
    {
        var player = _player;
        if (player == null || !_ready) return;
        if (_wanted < 0 || _wanted == _shown) { _throttle.Stop(); return; }
        long t = _wanted;
        _shown = t;
        ThreadPool.QueueUserWorkItem(_ => { try { player.Time = t; } catch (Exception) { } });
    }

    private void Publish()
    {
        _framePending = false;
        if (_disposed || _player == null) return;
        _bitmap ??= new WriteableBitmap(FrameWidth, FrameHeight, 96, 96, PixelFormats.Bgr32, null);
        lock (_gate)
            _bitmap.WritePixels(new System.Windows.Int32Rect(0, 0, FrameWidth, FrameHeight), _buffer, Pitch * FrameHeight, Pitch);
        FrameReady?.Invoke(_bitmap, _shown);
    }

    private void Close()
    {
        var player = _player;
        var media = _media;
        _player = null;
        _media = null;
        _path = null;
        if (player == null) return;
        // Stop on the pool: libVLC's stop joins its decoder threads, which may be waiting on our lock callback.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { player.Stop(); } catch (Exception) { }
            player.Dispose();
            media?.Dispose();
        });
    }

    /// <summary>Releases the file (media changed or closed).</summary>
    public void Reset() => Close();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _throttle.Stop();
        var player = _player;
        _player = null;
        if (player != null)
        {
            try { player.Stop(); } catch (Exception) { }
            player.Dispose();
        }
        _media?.Dispose();
        // The frame buffer is left to process exit: a player closed on the pool may still be writing to it.
    }
}
