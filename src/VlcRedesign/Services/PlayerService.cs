using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using VlcRedesign.Controls;

namespace VlcRedesign.Services;

public enum PlaybackState { Idle, Opening, Playing, Paused, Ended, Error }

/// <summary>Why the current item started: a new item (opened or advanced to), a repeat, or a reload of the same item.</summary>
public enum PlayReason { Open, Advance, Repeat, Reload }

/// <summary>
/// libVLC playback plus the current play queue. All events are raised on the UI thread.
/// libVLC calls that can block (play/stop/pause/media changes) run in order on one transport thread, so they never
/// deadlock against the video callbacks and a later command can never overtake an earlier one.
/// </summary>
public sealed partial class PlayerService : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly LibVLC _libVlc;

    /// <summary>The shared libVLC instance (for helpers such as the seek-bar preview).</summary>
    public LibVLC LibVlc => _libVlc;
    private readonly MediaPlayer _player;
    private readonly List<string> _queue = [];
    private readonly Dictionary<string, long> _durations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _externalSubtitles = [];
    private Media? _media;
    // Items reopened with software decoding so their subtitles show (libVLC can't blend subtitles into D3D11 frames).
    private readonly HashSet<string> _softwareItems = new(StringComparer.OrdinalIgnoreCase);
    private bool _hardwareActive;
    private int _pendingSpu = int.MinValue;
    private int _pendingAudio = int.MinValue;
    private readonly HashSet<string> _nativeFailures = new(StringComparer.OrdinalIgnoreCase);
    // The item kept on the callback route for something only that route does (reverse play, a step back), until it
    // plays forwards again or another item opens.
    private string? _callbackHold;
    private bool _reloadPlaying; // the reload under way resumes play, whatever the state it starts from

    /// <summary>Whether the look the user chose needs the app's own converter: rotation, flip, sharpen, deband, grain.</summary>
    public Func<bool>? CallbackRequired { get; set; }

    // UI thread. The GPU-direct route for every picture, unless something needs the converter.
    private bool WantNative(string path, int width, int height) =>
        Renderer == null && VideoRoute.Native(width, height, VideoColor.Known(path) is { NeedsGpu: true }) && VideoColor.Known(path) is not { Dovi5: true } && !_nativeFailures.Contains(path)
        && !string.Equals(_callbackHold, path, StringComparison.OrdinalIgnoreCase) && !(CallbackRequired?.Invoke() ?? false);

    /// <summary>
    /// Called on the UI thread just before the current item reloads to move to the other route (true: to the GPU route)
    /// or to a new converter size, while the old route still shows its picture.
    /// </summary>
    public Action<bool>? RouteChanging { get; set; }

    /// <summary>Whether the item opened last has put a picture on screen through the GPU route.</summary>
    public bool NativePictureShown => NativeOutput && State is PlaybackState.Playing or PlaybackState.Paused
        && (_media?.Statistics.DisplayedPictures ?? 0) > 0;

    /// <summary>Moves the current item to the other video route when what it needs has changed; false while it is opening.</summary>
    public bool RefreshRoute()
    {
        if (Current is not { } path || State is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error) return true;
        if (State == PlaybackState.Opening) return false;
        if (_videoDimensions.TryGetValue(path, out var size) && WantNative(path, size.Width, size.Height) != NativeOutput)
        {
            Diagnostics.Note($"video route change: {(NativeOutput ? "native -> callback" : "callback -> native")}");
            RouteChanging?.Invoke(!NativeOutput);
            Reload();
        }
        else if (!NativeOutput && Surface.OutputOutdated)
        {
            // Another display, or an effect switched on or off, changes the size the converter should work at.
            Diagnostics.Note("video output size change: reloading");
            RouteChanging?.Invoke(false);
            Reload();
        }
        else if (NativeOutput && (AdjustOffCard ? OnCard : _offCard))
        {
            Diagnostics.Note($"picture settings {(AdjustOffCard ? "on: the processor decodes" : "off: back to the graphics card")}");
            RouteChanging?.Invoke(true);
            Reload();
        }
        return true;
    }

    /// <summary>Keeps the current item on the callback route until it plays forwards again; true when that took a reload.</summary>
    public bool HoldCallbackRoute()
    {
        if (Current is not { } path) return false;
        _callbackHold = path;
        if (!NativeOutput) return false;
        Diagnostics.Note("video route change: native -> callback (held)");
        RouteChanging?.Invoke(false);
        Reload();
        return true;
    }

    // Play, from a pause on the held callback route: the item goes back to the GPU route and plays from there. Through
    // the converter a 4K60 picture has 1080p detail and an HDR or 10-bit one is cut to 8 bits, which is fine for
    // stepping through frames and not for watching the rest of the film.
    private bool ResumeOnNative()
    {
        if (_callbackHold == null || Current is not { } path) return false;
        _callbackHold = null;
        if (NativeOutput || !_videoDimensions.TryGetValue(path, out var size) || !WantNative(path, size.Width, size.Height)) return false;
        Diagnostics.Note("video route change: callback -> native (resuming)");
        RouteChanging?.Invoke(true);
        _reloadPlaying = true;
        try { Reload(); }
        finally { _reloadPlaying = false; }
        return true;
    }

    /// <summary>Saves the picture the native output shows, at the video's own size; libVLC writes the PNG.</summary>
    public void TakeNativeSnapshot(string file, Action<bool> done) => Send(() =>
    {
        bool ok = false;
        try
        {
            ok = _player.TakeSnapshot(0, file, 0, 0);
            // The output thread writes the file; it is there within a frame or two.
            for (int i = 0; ok && i < 40 && !(File.Exists(file) && new FileInfo(file).Length > 0); i++) Thread.Sleep(25);
            ok = ok && File.Exists(file) && new FileInfo(file).Length > 0;
        }
        catch (Exception ex) { Diagnostics.Note("native snapshot: " + ex.Message); }
        Post(() => done(ok));
    });

    private sealed record NativeView(double? Aspect, double? Crop, double Scale)
    {
        public static readonly NativeView Default = new(null, null, 0);
    }

    private volatile NativeView _nativeView = NativeView.Default;
    private bool _nativeViewSet; // transport thread: libVLC's aspect / crop / scale are off their defaults

    /// <summary>
    /// Forced aspect ratio, crop ratio (width / height, null = the picture's own) and scale in screen pixels per video
    /// pixel (0 = fit) for the native route, where libVLC places the picture; the callback route's surface does its own.
    /// </summary>
    public void SetNativeView(double? aspect, double? crop, double scale)
    {
        var view = new NativeView(aspect, crop, Math.Max(0, scale));
        if (view == _nativeView) return;
        _nativeView = view;
        if (NativeOutput) Send(() => ApplyNativeView(true));
    }

    // Transport thread. Before Play too: the output about to start inherits these from the player.
    private void ApplyNativeView(bool native)
    {
        var v = native ? _nativeView : NativeView.Default;
        if (v == NativeView.Default && !_nativeViewSet) return;
        _nativeViewSet = v != NativeView.Default;
        static string? Ratio(double? r) => r is > 0 ? $"{(int)Math.Round(r.Value * 1000)}:1000" : null;
        _player.AspectRatio = Ratio(v.Aspect);
        _player.CropGeometry = Ratio(v.Crop);
        _player.Scale = (float)v.Scale;
        Diagnostics.Note($"native view aspect={Ratio(v.Aspect) ?? "own"} crop={Ratio(v.Crop) ?? "none"} scale={v.Scale:0.###}");
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Width, int Height)> _videoDimensions = new(StringComparer.OrdinalIgnoreCase);
    // Once set, nothing may ask libVLC about the player: it is gone, and asking ends the app with a crash (on a Mac, closing
    // while a song played did that one time in eight). The window lives a moment longer and still reads the time and the tracks.
    private volatile bool _disposed;
    private readonly DispatcherTimer _nativeStartup = new() { Interval = TimeSpan.FromSeconds(8) };
    public bool NativeOutput { get; private set; }
    public Func<bool, int, int, IntPtr>? ConfigureVideoOutput { get; set; }
    /// <summary>The window libVLC draws into on the native route, made on first use; zero when there cannot be one.</summary>
    public Func<IntPtr>? NativeVideoWindow { get; set; }
    private long _reloadAt; // where a reload starts (ms)
    // An open that ends paused on its picture: a reload while paused, or a new item with autoplay off. libVLC's own
    // :start-paused decodes nothing, so the frame stayed black, and a seek after it left the output dead until the item
    // was opened again (2026-12-07). Instead the item plays, silent, until its first picture is out, is paused there
    // and put back on the exact position.
    private bool _settling;       // playing silently towards the pause
    private bool _settlePaused;   // the pause has been sent
    private long _settleAt;       // where it ends up (ms)
    private long _settleFrames;   // the surface's frame count when the open began
    private long _settleStarted;  // Environment.TickCount64 at the open
    private long _settlePlaying;  // ... when it was first seen playing
    private readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(30) };

    /// <summary>Whether the current item is still on its way to a paused picture (opened or reopened paused).</summary>
    public bool Settling => _settling;
    private int _volume = 100;
    private volatile int _generation;
    private bool _muted;
    // The output's mute as libVLC reports it, which follows the Windows audio session: another app (a dictation tool
    // "pausing" what it can't pause, the volume mixer) can mute it, and a new stream inherits that mute.
    private bool _outputMuted;
    private readonly DispatcherTimer _muteCheck = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _muteChecks;
    private bool _newItem;
    // Decoder watch (statistics): libVLC's own report of what decodes the video, read from its log for the first seconds
    // of each item, because the requested :avcodec-hw option proves nothing about what was used.
    private volatile string? _hardwareDecoder;
    private bool _decoderWatch;
    private readonly DispatcherTimer _decoderWatchEnd = new() { Interval = TimeSpan.FromSeconds(15) };

    /// <summary>Whether the next start makes libVLC open every plugin to list what they do (the first one, or after a rescan).</summary>
    internal static bool PluginCacheMissing
    {
        get
        {
            var plugins = Path.Combine(AppContext.BaseDirectory, "libvlc", Environment.Is64BitProcess ? "win-x64" : "win-x86", "plugins");
            return Directory.Exists(plugins) && !File.Exists(Path.Combine(plugins, "plugins.dat"));
        }
    }

    /// <summary>The libVLC instance the player uses; safe to create on any thread (see <see cref="Warmup"/>).</summary>
    internal static LibVLC CreateLibVlc()
    {
        // VLC_REDESIGN_LOG=<file> writes libVLC's verbose log there (diagnostics only).
        var logFile = Diagnostics.Log == null ? null : Environment.GetEnvironmentVariable("VLC_REDESIGN_LOG");
        var options = new List<string> { "--no-osd", "--audio-visual=none", "--no-video-title-show", "--no-snapshot-preview",
            logFile == null ? "--quiet" : "--verbose=2" };
        // Without plugins.dat libVLC opens all of its ~300 plugin DLLs on every start to read what they do. The first
        // run writes the cache (libVLC refreshes entries for plugins that change), which makes later starts faster.
        if (PluginCacheMissing) options.Add("--reset-plugins-cache");
        // VLC_REDESIGN_LIBVLCOPTS="--opt1 --opt2" adds libVLC options for tests, e.g. "--aout=afile --audiofile-wav
        // --audiofile-file=out.wav" records the exact audio output instead of playing it (diagnostics only).
        if (Environment.GetEnvironmentVariable("VLC_REDESIGN_LIBVLCOPTS") is { Length: > 0 } extra)
            options.AddRange(extra.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return new LibVLC(options.ToArray());
    }

    /// <summary>
    /// Reads a local file's video size from its container (no decoder is started): (0, 0) for media without video,
    /// null when the container could not be read within the time startup allows.
    /// </summary>
    // Frames a second of each file's video, as its container gives it; absent until the file has been read once.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> FrameRates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records a video track's frame rate; true when it was not known before.</summary>
    private static bool NoteFrameRate(string path, LibVLCSharp.Shared.MediaTrack track)
    {
        if (track.TrackType != TrackType.Video || track.Data.Video.FrameRateDen == 0 || track.Data.Video.FrameRateNum == 0) return false;
        double rate = track.Data.Video.FrameRateNum / (double)track.Data.Video.FrameRateDen;
        bool added = !FrameRates.ContainsKey(path);
        FrameRates[path] = rate;
        return added;
    }

    internal static (int Width, int Height)? ProbeVideoSize(LibVLC lib, string path)
    {
        using var media = new Media(lib, path, FromType.FromPath);
        if (media.Parse(MediaParseOptions.ParseLocal, 1500).GetAwaiter().GetResult() != MediaParsedStatus.Done) return null;
        var tracks = media.Tracks;
        if (tracks.Length == 0) return null;
        int v = Array.FindIndex(tracks, t => t.TrackType == TrackType.Video);
        if (v < 0) return (0, 0);
        int width = (int)tracks[v].Data.Video.Width, height = (int)tracks[v].Data.Video.Height;
        NoteFrameRate(path, tracks[v]);
        return width > 0 && height > 0 ? (width, height) : null;
    }

    public PlayerService(Dispatcher ui, VideoSurface surface)
    {
        _ui = ui;
        Diagnostics.Mark("LibVLC taking");
        _libVlc = Warmup.TakeLibVlc();
        Diagnostics.Mark("LibVLC taken");
        // Buffered and bounded: a synchronous file write per line stalled the decoder threads under verbose logging.
        if (Diagnostics.Log is { } log)
            _libVlc.Log += (_, e) => log.Write($"{DateTime.Now:HH:mm:ss.fff} [{e.Module}] {e.Message}");
        _player = new MediaPlayer(_libVlc);
        _decoderWatchEnd.Tick += (_, _) => WatchDecoder(false);
        _judge.Tick += (_, _) => OnJudge();
        _oneThreadCheck.Tick += (_, _) => OnOneThreadCheck();
        _keepUp.Tick += (_, _) => OnKeepUp();
        _gapWatch.Tick += (_, _) => OnGapWatch();
        _stereoHold.Tick += (_, _) => OnStereoHoldTick();
        _undecodedCheck.Tick += (_, _) => OnUndecodedCheck();
        _muteCheck.Tick += (_, _) => OnMuteCheck();
        _settle.Tick += (_, _) => OnSettleTick();
        _resumeWait.Tick += (_, _) => OnResumeWait();
        _rateStep.Tick += (_, _) => { _rateStep.Stop(); StepRate(); };
        surface.Clock = PictureTime;
        _nativeStartup.Tick += (_, _) =>
        {
            _nativeStartup.Stop();
            if (NativeOutput && State is PlaybackState.Playing or PlaybackState.Paused && Statistics is { DisplayedPictures: 0 }
                && Current is { } path && _nativeFailures.Add(path))
            {
                Diagnostics.Note("native output produced no pictures; one callback fallback: " + DisplayName(path));
                Reload();
            }
        };
        _transport = new Thread(RunTransport) { IsBackground = true, Name = "Transport" };
        _transport.Start();
        surface.Attach(_player);
        Surface = surface;

        _player.TimeChanged += (_, e) => NotePictureTime(e.Time);
        _player.TimeChanged += (_, e) => Post(() =>
        {
            // After some paused seeks libVLC reports 0 until it plays again (seen with HEVC in mkv): the time sought stands.
            if (_pinnedTime is { } pinned)
            {
                TimeChanged?.Invoke(this, pinned);
                return;
            }
            if (e.Time <= 0 && _soughtTime is { } sought)
            {
                TimeChanged?.Invoke(this, sought);
                return;
            }
            _soughtTime = null;
            TimeChanged?.Invoke(this, e.Time);
        });
        _player.LengthChanged += (_, e) => Post(() =>
        {
            if (Current != null && e.Length > 0) lock (_durations) _durations[Current] = e.Length;
            LengthChanged?.Invoke(this, e.Length);
            ChaptersChanged?.Invoke(this, EventArgs.Empty);
        });
        _player.ChapterChanged += (_, _) => Post(() => ChaptersChanged?.Invoke(this, EventArgs.Empty));
        _player.Opening += (_, _) => Post(() => SetState(PlaybackState.Opening));
        _player.Vout += (_, e) => Diagnostics.Mark("libVLC vout " + e.Count);
        _player.Playing += (_, _) => Diagnostics.Mark("libVLC playing");
        _player.Playing += (_, _) => Post(() =>
        {
            SetState(PlaybackState.Playing);
            ApplyAudio();
            if (_newItem)
            {
                // The new stream picks up the session's mute after this point, so the app's own mute is checked
                // for its first seconds (ApplyAudio here alone left a stale mute on for the whole item).
                _newItem = false;
                _muteChecks = 12;
                _muteCheck.Start();
            }
            HoldStereoMode();
            WatchUndecodedSound();
            if (_pendingSpu != int.MinValue)
            {
                int spu = _pendingSpu;
                _pendingSpu = int.MinValue;
                Send(() => _player.SetSpu(spu));
            }
            if (_pendingAudio != int.MinValue)
            {
                int audio = _pendingAudio;
                _pendingAudio = int.MinValue;
                Send(() => _player.SetAudioTrack(audio));
            }
            UpdatePixelAspect();
        });
        _player.Paused += (_, _) => Post(() => SetState(PlaybackState.Paused));
        // A new video output: re-attach (or drop) the native colour filter, which libVLC keeps per output.
        _player.Vout += (_, e) => { if (e.Count > 0) Post(() => ApplyNativeAdjust(true)); };
        WatchCardAdjust();
        _player.Muted += (_, _) => Post(() => OnOutputMute(true));
        _player.Unmuted += (_, _) => Post(() => OnOutputMute(false));
        _player.Stopped += (_, _) => Post(() =>
        {
            if (State != PlaybackState.Ended && State != PlaybackState.Opening) SetState(PlaybackState.Idle);
        });
        _player.EndReached += (_, _) => Post(OnEndReached);
        _player.EncounteredError += (_, _) => Post(() =>
        {
            if (NativeOutput && Current is { } path && _nativeFailures.Add(path))
            {
                Diagnostics.Note("native output failed; one callback fallback: " + DisplayName(path));
                Reload();
            }
            else SetState(PlaybackState.Error);
        });
        _player.ESAdded += (_, e) =>
        {
            // Stamp the event with the item it belongs to; late events from the previous item are ignored.
            int generation = _generation;
            var type = e.Type;
            Post(() =>
            {
                if (type == TrackType.Video && generation == _generation) Surface.AcceptFrames = true;
                if (type == TrackType.Audio) HoldStereoMode();
                TracksChanged?.Invoke(this, EventArgs.Empty);
            });
        };
        _player.ESDeleted += (_, _) => Post(() => TracksChanged?.Invoke(this, EventArgs.Empty));
        _player.ESSelected += (_, e) =>
        {
            int generation = _generation;
            var type = e.Type;
            int id = e.Id;
            Post(() =>
            {
                // A subtitle came on while the video is hardware-decoded: libVLC can only draw it on software-decoded
                // frames, so reopen the item at the same spot with software decoding and the same subtitle.
                if (type == TrackType.Text && id >= 0 && _hardwareActive && !NativeOutput && generation == _generation && Current is { } path)
                {
                    _softwareItems.Add(path);
                    Reload(id);
                    return;
                }
                if (type == TrackType.Audio)
                {
                    HoldStereoMode();
                    WatchUndecodedSound();
                }
                UpdatePixelAspect();
                TracksChanged?.Invoke(this, EventArgs.Empty);
            });
        };
    }

    public VideoSurface Surface { get; }
    public string LibVlcVersion => _libVlc.Version;

    /// <summary>"D3D11VA (adapter, vendor …)" once libVLC reports hardware decoding for the current item; else null.</summary>
    public string? ObservedHardwareDecoder => _hardwareDecoder;
    /// <summary>Hardware decoding was asked for: the options only, not proof that it happened.</summary>
    public bool HardwareRequested => _hardwareActive;
    /// <summary>Environment.TickCount64 when the current item was opened, and of the last seek (0 = none).</summary>
    public long ItemOpenedTick { get; private set; }
    public long LastSeekTick { get; private set; }
    /// <summary>The selected video and audio tracks as the demuxer describes them; null until known.</summary>
    public VideoTrackInfo? VideoTrackInfo { get; private set; }
    public AudioTrackInfo? AudioTrackInfo { get; private set; }
    public PlaybackState State { get; private set; } = PlaybackState.Idle;
    public IReadOnlyList<string> Queue => _queue;
    public int Index { get; private set; } = -1;
    public string? Current => Index >= 0 && Index < _queue.Count ? _queue[Index] : null;
    public long Length => _disposed ? 0 : _player.Length;
    public long Time => ReverseTime ?? _pinnedTime ?? (EngineTime is var t && t <= 0 && _soughtTime is { } sought ? sought : t);
    private long? _soughtTime; // the last seek's target, until libVLC reports a time of its own
    // The paused picture's exact time (reverse playback handing back), until playback moves: libVLC's own time can lag
    // a paused picture by many frames.
    private long? _pinnedTime;

    /// <summary>Reports <paramref name="ms"/> as the time until the next seek, step, resume or open.</summary>
    public void PinTime(long ms)
    {
        _pinnedTime = ms;
        NotePictureTime(ms);
        TimeChanged?.Invoke(this, ms);
    }
    private long _pictureTime, _pictureStamp;
    private volatile float _pictureRate = 1;

    /// <summary>
    /// The time of the picture being shown, run on between libVLC's own reports (a few a second). Called on the
    /// converter thread, which libVLC waits for when it stops: nothing here may call into libVLC.
    /// </summary>
    private double PictureTime()
    {
        if (ReverseTime is { } reverse) return reverse;
        double since = State == PlaybackState.Playing
            ? System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _pictureStamp)).TotalMilliseconds : 0;
        return Interlocked.Read(ref _pictureTime) + Math.Min(since, 500) * _pictureRate;
    }

    private void NotePictureTime(long ms)
    {
        Interlocked.Exchange(ref _pictureTime, Math.Max(0, ms));
        Interlocked.Exchange(ref _pictureStamp, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    /// <summary>libVLC's own time, also while reverse playback shows another.</summary>
    public long EngineTime => _disposed ? 0 : _player.Time;

    /// <summary>The picture's time while reverse playback shows it (libVLC is paused meanwhile); null otherwise.</summary>
    public long? ReverseTime { get; set; }

    /// <summary>
    /// Reverse playback sees transport commands first ("play", "frame", "seek" with the target, "stop", "open") and
    /// returns true for the ones it handled itself.
    /// </summary>
    public Func<string, long, bool>? Intercept { get; set; }

    /// <summary>Tells the time listeners about a time libVLC isn't playing (reverse playback).</summary>
    public void AnnounceTime(long ms) => TimeChanged?.Invoke(this, ms);
    public float Position => _disposed ? 0 : _player.Position;
    public bool IsSeekable => !_disposed && _player.IsSeekable;
    public bool Loop { get; set; }
    public bool RepeatOne { get; set; }

    public event EventHandler<PlaybackState>? StateChanged;
    public event EventHandler<long>? TimeChanged;
    public event EventHandler<long>? LengthChanged;
    public event EventHandler<string?>? CurrentChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<int>? VolumeChanged;
    public event EventHandler? QueueChanged;
    public event EventHandler? ChaptersChanged;

    /// <summary>Extra libVLC media options (":video-filter=…", ":preferred-resolution=…") applied whenever an item starts.</summary>
    public List<string> MediaOptions { get; } = [];

    /// <summary>Extra options for one queue item (capture device settings, stream output…), keyed by its MRL.</summary>
    public Dictionary<string, List<string>> ItemOptions { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names to show for MRLs that have no useful file name (capture devices, desktop).</summary>
    public static Dictionary<string, string> ItemTitles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sleep timer "End of Media": don't advance when the current item ends.</summary>
    public bool StopAfterCurrent { get; set; }

    /// <summary>Settings › Audio "Maximum volume" (100–300%).</summary>
    public int MaxVolume { get; set; } = 200;

    /// <summary>Settings → Playback: open items paused, stop after every item, and what follows the last one.</summary>
    public bool StartPaused { get; set; }
    public bool StopAfterEach { get; set; }
    public event EventHandler? QueueFinished;

    /// <summary>Settings → Library: whether folders expand recursively and include hidden files.</summary>
    public static bool RecurseFolders { get; set; } = true;
    public static bool IncludeHidden { get; set; }

    private LogSink? _userLog;
    private LogLevel _userLogLevel = LogLevel.Error;
    private bool _userLogHtml;

    /// <summary>
    /// Settings → General → "Save a log": libVLC's messages at <paramref name="level"/> and above, appended to
    /// <paramref name="path"/> as plain text or HTML (null stops logging). Read through the Log event like the
    /// decoder and audio watchers: libVLC's own log file would replace their callback.
    /// </summary>
    public void SetLogFile(string? path, LogLevel level = LogLevel.Error, bool html = false)
    {
        var old = _userLog;
        _userLog = null;
        if (old != null) { _libVlc.Log -= OnUserLog; old.Dispose(); }
        if (path == null) return;
        try
        {
            bool fresh = !File.Exists(path) || new FileInfo(path).Length == 0;
            var sink = new LogSink(path);
            if (html && fresh)
                sink.Write("<!DOCTYPE html><meta charset=\"utf-8\"><title>VLC log</title><style>body{background:#111;color:#ccc;" +
                    "font:13px Consolas,monospace}.error{color:#f66}.warning{color:#fc6}.notice{color:#9cf}.debug{color:#777}</style>");
            (_userLogLevel, _userLogHtml) = (level, html);
            sink.Write(Line(LogLevel.Notice, "app", $"log started (VLC media player, libVLC {LibVlcVersion})"));
            _userLog = sink;
            _libVlc.Log += OnUserLog;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    // libVLC thread.
    private void OnUserLog(object? sender, LogEventArgs e)
    {
        if (e.Level >= _userLogLevel) _userLog?.Write(Line(e.Level, e.Module ?? "", e.Message));
    }

    private string Line(LogLevel level, string module, string message)
    {
        var name = level.ToString().ToLowerInvariant();
        var time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);
        if (!_userLogHtml) return $"{time} [{module}] {name}: {message}";
        return $"<div class=\"{name}\">{time} [{System.Net.WebUtility.HtmlEncode(module)}] {name}: {System.Net.WebUtility.HtmlEncode(message)}</div>";
    }

    public int Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(value, 0, MaxVolume);
            _volume = value;
            if (_muted && value > 0) _muted = false;
            _outputMuted = WantMuted;
            ApplyAudio();
            VolumeChanged?.Invoke(this, value);
        }
    }

    /// <summary>Muted in the app, or muted from outside it (see <see cref="ExternallyMuted"/>); unmuting clears both.</summary>
    public bool Muted
    {
        get => _muted || ExternallyMuted;
        set
        {
            _muted = value;
            _outputMuted = WantMuted;
            ApplyAudio();
            VolumeChanged?.Invoke(this, _volume);
        }
    }

    /// <summary>The app's own mute, the one saved with the settings.</summary>
    public bool UserMuted => _muted;

    /// <summary>The Windows audio session is muted though the app is not: another app or the volume mixer did it.</summary>
    public bool ExternallyMuted => _outputMuted && !WantMuted;

    /// <summary>The output went silent (true) or came back (false) because of a mute from outside the app.</summary>
    public event EventHandler<bool>? ExternalMuteChanged;

    private bool WantMuted => _muted || _volume == 0 || _settling;

    private void OnOutputMute(bool muted)
    {
        if (muted == _outputMuted) return;
        bool wasExternal = ExternallyMuted;
        _outputMuted = muted;
        Diagnostics.Note($"output {(muted ? "muted" : "unmuted")} app={WantMuted}");
        // A new item starts with the app's own mute, whatever an earlier stream left on the session.
        if (muted && !WantMuted && _muteChecks > 0) { _outputMuted = false; ApplyAudio(); return; }
        if (ExternallyMuted != wasExternal) ExternalMuteChanged?.Invoke(this, ExternallyMuted);
        VolumeChanged?.Invoke(this, _volume);
    }

    private void OnMuteCheck()
    {
        if (--_muteChecks <= 0) _muteCheck.Stop();
        if (_player.Mute != WantMuted)
        {
            Diagnostics.Note($"output mute {_player.Mute} reset to app's {WantMuted}");
            _outputMuted = WantMuted;
            ApplyAudio();
        }
    }

    /// <summary>libVLC's own mute state of the output (diagnostics): follows the Windows audio session, so it shows
    /// a mute the app did not ask for.</summary>
    public bool OutputMuted => !_disposed && _player.Mute;

    public float Rate
    {
        // While it is stepping down the speed asked for is the answer, so the controls don't show the steps.
        get => _rateTarget ?? (_disposed ? 1 : _player.Rate);
        set
        {
            _rateTarget = Math.Clamp(value, 0.25f, 4f);
            StepRate();
            RateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // Slowing down stretches the time of the pictures libVLC has ready, and the picture stands still for that long. From
    // normal to quarter speed in one go that is over a second, which is as long as its hardware decoder waits for a free
    // surface: it then loses a picture, and everything up to the next keyframe is broken blocks (4K60, 2027-01-01).
    // So a big slow-down goes in steps (normal speed to half is one), each over before the next. Seeking
    // to restart the decoder instead also kept the picture whole, but it stood still for 3.5 seconds.
    private const float StretchStep = 0.75f;
    private float? _rateTarget;
    private readonly DispatcherTimer _rateStep = new() { Interval = TimeSpan.FromMilliseconds(900) };

    private void StepRate()
    {
        if (_rateTarget is not { } target) { _rateStep.Stop(); return; }
        float now = _pictureRate, next = target;
        if (State == PlaybackState.Playing && HardwareRequested && now > 0 && 1 / target - 1 / now > StretchStep + 0.26f)
            next = 1 / (1 / now + StretchStep);
        // A step is still settling: the next one waits for the timer. Any other change is made at once.
        if (next != target && _rateStep.IsEnabled) return;
        _player.SetRate(next);
        _pictureRate = next;
        WatchUndecodedSound();
        _rateStep.Stop();
        if (next == target) _rateTarget = null;
        else _rateStep.Start();
    }

    public event EventHandler? RateChanged;

    /// <summary>Opens files, folders or URLs. A single local file queues its whole folder, like VLC's "auto playlist".</summary>
    /// <returns>False when there was nothing to play in it, such as a folder without films or music.</returns>
    public bool Open(IEnumerable<string> inputs)
    {
        var items = new List<string>();
        string? start = null;
        var list = inputs.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();

        // Dropping a subtitle file onto a playing video attaches it.
        if (list.Count > 0 && list.All(MediaFormats.IsSubtitle) && Current != null)
        {
            foreach (var s in list) AddSubtitle(s);
            return true;
        }

        foreach (var input in list)
        {
            if (Directory.Exists(input))
            {
                items.AddRange(MediaInFolder(input, RecurseFolders));
            }
            else if (list.Count == 1 && File.Exists(input) && MediaFormats.IsMedia(input))
            {
                var folder = Path.GetDirectoryName(Path.GetFullPath(input));
                var siblings = folder == null ? [] : MediaInFolder(folder).ToList();
                if (siblings.Count == 0) siblings.Add(input);
                items.AddRange(siblings);
                start = siblings.FirstOrDefault(p => string.Equals(p, Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase)) ?? input;
            }
            else
            {
                items.Add(File.Exists(input) ? Path.GetFullPath(input) : input);
            }
        }

        if (items.Count == 0) return false;
        _queue.Clear();
        _queue.AddRange(items);
        int at = start == null ? ShuffleMode ? Random.Shared.Next(_queue.Count) : 0 : Math.Max(0, _queue.IndexOf(start));
        if (ShuffleMode) at = ShuffleAround(at);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        PlayAt(at);
        return true;
    }

    /// <summary>Settings → Playback → Shuffle: every queue that is opened is put in random order (the chosen item first).</summary>
    public bool ShuffleMode { get; set; }

    private int ShuffleAround(int keep)
    {
        if (_queue.Count < 2) return keep;
        var first = _queue[keep];
        var rest = _queue.Where((_, i) => i != keep).OrderBy(_ => Random.Shared.Next()).ToList();
        _queue.Clear();
        _queue.Add(first);
        _queue.AddRange(rest);
        return 0;
    }

    /// <summary>Replaces the queue with <paramref name="items"/> and plays the one at <paramref name="start"/> (library lists).</summary>
    public void OpenAt(IReadOnlyList<string> items, int start)
    {
        if (items.Count == 0) return;
        _queue.Clear();
        _queue.AddRange(items);
        int at = Math.Clamp(start, 0, _queue.Count - 1);
        if (ShuffleMode) at = ShuffleAround(at);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        PlayAt(at);
    }

    /// <summary>Extra subtitle / audio files attached to a media file in the library (added as slaves when it plays).</summary>
    public Func<string, IEnumerable<(bool Audio, string Path)>>? Attachments { get; set; }

    /// <summary>Appends to the queue without interrupting playback (starts playing if idle).</summary>
    public void Enqueue(IEnumerable<string> inputs)
    {
        var items = new List<string>();
        foreach (var input in inputs.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            if (Directory.Exists(input)) items.AddRange(MediaInFolder(input));
            else items.Add(File.Exists(input) ? Path.GetFullPath(input) : input);
        }
        if (items.Count == 0) return;
        bool idle = Current == null;
        _queue.AddRange(items);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        if (idle) PlayAt(_queue.Count - items.Count);
    }

    /// <summary>Inserts files/folders at a queue position (drops from the library); starts playing if idle.</summary>
    public void Insert(int index, IEnumerable<string> inputs)
    {
        var items = new List<string>();
        foreach (var input in inputs.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            if (Directory.Exists(input)) items.AddRange(MediaInFolder(input));
            else items.Add(File.Exists(input) ? Path.GetFullPath(input) : input);
        }
        if (items.Count == 0) return;
        index = Math.Clamp(index, 0, _queue.Count);
        bool idle = Current == null;
        _queue.InsertRange(index, items);
        if (!idle && index <= Index) Index += items.Count;
        QueueChanged?.Invoke(this, EventArgs.Empty);
        if (idle) PlayAt(index);
    }

    /// <summary>Queues items right after the current one ("Play Next").</summary>
    public void PlayNext(IEnumerable<string> inputs) => Insert(Index < 0 ? _queue.Count : Index + 1, inputs);

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _queue.Count) return;
        _queue.RemoveAt(index);
        if (index < Index)
        {
            Index--;
        }
        else if (index == Index)
        {
            if (_queue.Count == 0)
            {
                Index = -1;
                Stop();
                CurrentChanged?.Invoke(this, null);
            }
            else
            {
                PlayAt(Math.Min(index, _queue.Count - 1));
            }
        }
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Move(int from, int to)
    {
        if (from < 0 || from >= _queue.Count || to < 0 || to >= _queue.Count || from == to) return;
        var item = _queue[from];
        _queue.RemoveAt(from);
        _queue.Insert(to, item);
        if (Index == from) Index = to;
        else if (from < Index && to >= Index) Index--;
        else if (from > Index && to <= Index) Index++;
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Shuffle()
    {
        if (_queue.Count < 2) return;
        var current = Current;
        var rest = _queue.Where((_, i) => i != Index).OrderBy(_ => Random.Shared.Next()).ToList();
        _queue.Clear();
        if (current != null) _queue.Add(current);
        _queue.AddRange(rest);
        Index = current != null ? 0 : -1;
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Sort(bool descending)
    {
        var current = Current;
        var sorted = descending
            ? _queue.OrderByDescending(DisplayName, NaturalComparer.Instance).ToList()
            : _queue.OrderBy(DisplayName, NaturalComparer.Instance).ToList();
        _queue.Clear();
        _queue.AddRange(sorted);
        if (current != null) Index = _queue.IndexOf(current);
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The one name an item goes by everywhere (title bar, queue, library, mini player): its own title, the link, or
    /// the file name without extension and with underscores as spaces ("Test_Clip_01.mp4" -> "Test Clip 01").
    /// </summary>
    public static string DisplayName(string path) =>
        ItemTitles.TryGetValue(path, out var title) ? title
        : Uri.TryCreate(path, UriKind.Absolute, out var u) && !u.IsFile ? path
        : Path.GetFileNameWithoutExtension(path).Replace('_', ' ') is { Length: > 0 } stem ? stem : Path.GetFileName(path);

    /// <summary>Known duration of a queue item (ms); local files are parsed in the background on first ask.</summary>
    public long? DurationOf(string path)
    {
        if (string.Equals(path, Current, StringComparison.OrdinalIgnoreCase) && Length > 0) return Length;
        lock (_durations)
        {
            if (_durations.TryGetValue(path, out var d)) return d >= 0 ? d : null;
            _durations[path] = -1;
        }
        if (!File.Exists(path)) return null;
        // Windows' own property handlers read the duration; parsing with libVLC in the background and disposing the
        // Media afterwards crashes inside libvlc (access violation), so it is kept out of this path.
        _durationRequests.Add(path);
        if (Interlocked.Exchange(ref _durationWorker, 1) == 0)
        {
            var thread = new Thread(ReadDurations) { IsBackground = true, Name = "Durations" };
            thread.TrySetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        return null;
    }

    private readonly System.Collections.Concurrent.BlockingCollection<string> _durationRequests = new();
    private int _durationWorker, _durationNotice;

    private void ReadDurations()
    {
        if (FileProperties.Open() is not { } shell) return;
        foreach (var path in _durationRequests.GetConsumingEnumerable())
        {
            try
            {
                object? value = shell.Of(path)?.Invoke("System.Media.Duration");
                if (value != null && Convert.ToUInt64(value) is ulong ticks && ticks > 0)
                {
                    lock (_durations) _durations[path] = (long)(ticks / 10_000);
                    // One notice for every quarter second of arrivals, not one per file: each rebuilds the queue list.
                    if (Interlocked.Exchange(ref _durationNotice, 1) == 0)
                        _ = Task.Delay(250).ContinueWith(_ =>
                        {
                            Volatile.Write(ref _durationNotice, 0);
                            Post(() => QueueChanged?.Invoke(this, EventArgs.Empty));
                        }, TaskScheduler.Default);
                }
            }
            catch (Exception)
            {
                // Files without a duration property just show none.
            }
        }
    }

    // Transport commands, run in order. An open is skipped when a newer open was queued after it (rapid next/seek
    // through a folder): only the latest item needs to start.
    private readonly System.Collections.Concurrent.BlockingCollection<(int Generation, bool Supersedable, Action Work)> _commands = new();
    private readonly Thread _transport;
    private readonly Queue<Media> _retired = new();

    private void Send(Action work, bool supersedable = false)
    {
        try { _commands.Add((_generation, supersedable, work)); }
        catch (InvalidOperationException) { } // disposed
    }

    private void RunTransport()
    {
        foreach (var (generation, supersedable, work) in _commands.GetConsumingEnumerable())
        {
            Diagnostics.Count(Counter.Commands);
            if (supersedable && generation != _generation)
            {
                Diagnostics.Count(Counter.CommandsSkipped);
                continue;
            }
            try { work(); }
            catch (Exception ex) { Diagnostics.Note("transport: " + ex.Message); }
        }
    }

    /// <summary>Why the current item last (re)started; MainWindow resets per-item settings only for new items.</summary>
    public PlayReason LastReason { get; private set; } = PlayReason.Open;

    public void PlayAt(int index) => PlayAt(index, null, PlayReason.Open);

    private void PlayAt(int index, IReadOnlyList<string>? keepSubtitles, PlayReason reason)
    {
        if (index < 0 || index >= _queue.Count) return;
        bool pausedReload = reason == PlayReason.Reload && !_reloadPlaying && (State == PlaybackState.Paused || _settling);
        Intercept?.Invoke("open", 0);
        Index = index;
        _soughtTime = null;
        _pinnedTime = null;
        NotePictureTime(reason == PlayReason.Reload ? _reloadAt : 0);
        _generation++;
        LastReason = reason;
        if (reason != PlayReason.Reload) { _pendingAudio = int.MinValue; _pendingSpu = int.MinValue; _reloadAt = 0; _callbackHold = null; }
        _newItem = true;
        _nativeStartup.Stop();
        _resumeWait.Stop();
        _seekPictureMark = -1;
        var path = _queue[index];
        Diagnostics.Mark("PlayAt");
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        CurrentChanged?.Invoke(this, path);
        if (Diagnostics.Trace != null) Diagnostics.Note($"current changed handlers {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
        Surface.Clear();
        int staleRace = Diagnostics.Faults.StaleRaceMs;
        if (staleRace > 0) Surface.AcceptFrames = true;
        SetState(PlaybackState.Opening);

        var media = Uri.TryCreate(path, UriKind.Absolute, out var uri) && !uri.IsFile
            ? new Media(_libVlc, uri)
            : new Media(_libVlc, path, FromType.FromPath);
        foreach (var option in MediaOptions) media.AddOption(option);
        // VLC_REDESIGN_VLCOPTS=":opt1 :opt2" adds media options for experiments (diagnostics only, recorded by bench.ps1).
        string[] experiments = Environment.GetEnvironmentVariable("VLC_REDESIGN_VLCOPTS")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        // Hardware decoding unless the user turned it off or this item shows subtitles (see _softwareItems).
        // The last :avcodec-hw option wins; the preferences may already have added one.
        bool software = _softwareItems.Contains(path) || keepSubtitles is { Count: > 0 } || (SubtitlesExpected?.Invoke(path) ?? false);
        string? chosen = MediaOptions.LastOrDefault(o => o.StartsWith(":avcodec-hw=", StringComparison.Ordinal));
        // Left open until the size is known, where the app chooses by it (see ChooseDecoder).
        bool choose = !software && chosen == null && SystemFeatures.CopyBackDecoder != null && !ChoosesDecoder(experiments)
            && !(ItemOptions.TryGetValue(path, out var own) && ChoosesDecoder(own));
        if (software) media.AddOption(":avcodec-hw=none");
        else if (chosen == null && !choose) media.AddOption(":avcodec-hw=" + SystemFeatures.HardwareDecoder);
        bool card = SystemFeatures.GraphicsCard;
        if (!card) media.AddOption(chosen = ":avcodec-hw=none");
        _judged = null;
        _hardwareActive = !software && !choose && (chosen ?? SystemFeatures.HardwareDecoder) is not (":avcodec-hw=none" or "none");
        if (!_hardwareActive && SystemFeatures.SoftwareDecoding is { } plain) media.AddOption(plain);
        // libVLC's hurry-up (skip pictures once the decoder runs late) stays on. Without it every jump, and every film opened
        // in the middle, leaves the decoder skipping the pictures nothing else is made from, as only hurry-up takes that back:
        // 29 to 43 of 60 a second. It was off for the graphics card, as 4K60 once never recovered from a 600 ms stall; now it
        // did after all of 18 stalls of 200 to 1500 ms (2027-01-02). Linux and Mac switch it off for a film that is far too
        // much for the computer (see OnJudge).
        if (reason != PlayReason.Reload) _overloaded = null;
        _choosing = choose;
        if (_overloaded == path) media.AddOption(":no-avcodec-hurry-up");
        LightenDecoding(media, path);
        if (SystemFeatures.WatchesPace && !choose && _overloaded != path) { (_judged, _judgeTick, _farBehind) = (path, 0, 0); _judge.Start(); }
        _hardwareDecoder = null;
        _offCard = false;
        VideoTrackInfo = null;
        AudioTrackInfo = null;
        ItemOpenedTick = Environment.TickCount64;
        LastSeekTick = 0;
        WatchDecoder(_hardwareActive);
        _oneThreadCheck.Stop();
        BeginSettle(reason == PlayReason.Reload ? pausedReload : StartPaused, _reloadAt);
        foreach (var option in experiments) media.AddOption(option);
        if (ItemOptions.TryGetValue(path, out var itemOptions))
            foreach (var option in itemOptions) media.AddOption(option);
        // A reload starts where the item was: opening at the start and seeking afterwards showed (and sounded) a moment
        // of the beginning first.
        if (reason == PlayReason.Reload && _reloadAt > 0)
            media.AddOption(FormattableString.Invariant($":start-time={_reloadAt / 1000.0:0.###}"));
        if (Attachments?.Invoke(path) is { } extra)
            foreach (var (audio, file) in extra.Where(a => File.Exists(a.Path)))
                media.AddSlave(audio ? MediaSlaveType.Audio : MediaSlaveType.Subtitle, 4, new Uri(file).AbsoluteUri);
        _externalSubtitles.Clear();
        if (keepSubtitles != null)
            foreach (var sub in keepSubtitles.Where(File.Exists))
            {
                media.AddSlave(MediaSlaveType.Subtitle, 4, new Uri(sub).AbsoluteUri);
                _externalSubtitles.Add(sub);
            }
        if (_media != null) lock (_retired) _retired.Enqueue(_media);
        _media = media;
        var tags = path.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? FlacReplayGain.Read(path) : null;
        if (tags != _itemReplayGain)
        {
            _itemReplayGain = tags;
            ApplyAudioChain();
        }
        int openingGeneration = _generation;
        string hdrMode = HdrMode;
        // With a colour filter on, a kept output showed the next video without it when the processor decoded (2027-01-02).
        bool reuse = ReuseOutput && !Adjusted;
        // The size read while the app was starting (the file it was launched with).
        if (!_videoDimensions.ContainsKey(path) && Warmup.VideoSize(path, wait: false) is { } warm) _videoDimensions[path] = warm;
        // What this item's frames should measure, for the surface's format callback; unknown until read below.
        _videoDimensions.TryGetValue(path, out var expectedSize);
        Surface.ExpectPicture(expectedSize.Width, expectedSize.Height, FrameRates.GetValueOrDefault(path));
        // The stream's colour description, read beside the open; the converter waits for it at its first frame.
        var colour = VideoColor.Read(path);
        Surface.ExpectColor(colour, path);
        if (colour is { IsCompleted: false })
            colour.ContinueWith(_ => Post(() =>
            {
                // An HDR picture that began on the converter moves to the GPU output (while opening, the track
                // information that follows does it).
                if (!_disposed && openingGeneration == _generation && State != PlaybackState.Opening) RefreshRoute();
            }), TaskScheduler.Default);
        if (ConfigureVideoOutput != null && staleRace == 0 && _videoDimensions.TryGetValue(path, out var known))
        {
            // The size is known, so there is nothing to read from the file: stop, swap and play in one transport command,
            // without the two trips through the UI thread (138 ms of waiting behind the first layout on the callback
            // route, 310 ms on the native one, 2026-12-07). The window takes its arrangement for the route after the
            // command is on its way, so libVLC starts its output while the interface moves.
            bool requestNative = WantNative(path, known.Width, known.Height);
            IntPtr target = requestNative ? NativeVideoWindow?.Invoke() ?? IntPtr.Zero : IntPtr.Zero;
            bool native = target != IntPtr.Zero;
            if (requestNative && !native) _nativeFailures.Add(path);
            if (native)
            {
                DecodeForNative(media, chosen);
                SetOutputHdrMode(hdrMode);
                UseOneThread(media, path);
                _nativeStartup.Start();
            }
            NativeOutput = native;
            Send(() =>
            {
                Diagnostics.Mark("transport: open begins (direct)");
                // From one GPU-drawn video to the next, libVLC keeps its output (window, device, swap chain) and the
                // next video draws into it, as in VLC's own playlist: taking it down and making it again was about
                // 200 ms of every switch (2026-12-07). Any other change tears the old output down first (see below).
                if (native && _liveNativeOutput == target && reuse && _liveHdrMode == hdrMode) Diagnostics.Mark("transport: output kept");
                else
                {
                    _player.Stop();
                    Diagnostics.Mark("transport: stopped");
                }
                _liveNativeOutput = native ? target : IntPtr.Zero;
                _liveHdrMode = hdrMode;
                Surface.Detach(_player);
                _player.Hwnd = target;
                if (native && !card) DrawOnProcessor();
                if (!native) Surface.Attach(_player);
                _player.EnableMouseInput = false;
                _player.EnableKeyInput = false;
                ApplyNativeView(native);
                libvlc_media_player_set_media(_player.NativeReference, media.NativeReference);
                Diagnostics.Mark("transport: play");
                _player.Play();
                Diagnostics.Mark("transport: play returned");
                DisposeRetired(media);
            }, supersedable: true);
            if (ConfigureVideoOutput(native, known.Width, known.Height) == IntPtr.Zero && native)
                Diagnostics.Note("native window refused after the open began");
            return;
        }
        Send(() =>
        {
            // Tear the old vout down first: when libVLC reuses a running hardware-decoded vout for the
            // next item, the callbacks receive zeroed (green) frames.
            if (staleRace > 0) Thread.Sleep(staleRace);
            Diagnostics.Mark("transport: open begins");
            (int Width, int Height) size = default;
            Task<MediaParsedStatus>? parsing = null;
            if ((ConfigureVideoOutput != null || choose) && !_videoDimensions.TryGetValue(path, out size) && File.Exists(path)
                && Environment.GetEnvironmentVariable("VLC_REDESIGN_SKIP_VIDEO_PROBE") != "1")
            {
                if (Warmup.VideoSize(path, wait: true) is { } started)
                {
                    // Still being read by the start-up thread when the open began: its answer, not a second read.
                    size = started;
                    _videoDimensions[path] = size;
                }
                else
                {
                    // Parsing reads the container; it does not start a second decoder. Keep startup bounded. It runs
                    // while the previous item stops (one after the other they took 54 ms and 23-44 ms, 2026-12-07),
                    // or while it plays on when its GPU output is being kept for the next video.
                    try { parsing = media.Parse(MediaParseOptions.ParseLocal, 1500); }
                    catch (Exception ex) { Diagnostics.Note("video route probe: " + ex.Message); }
                }
            }
            // A GPU output that is drawing stays until the route for this item is known: the next video draws into
            // it (see the direct path above), and it is taken down below when the item needs something else.
            bool kept = reuse && _liveNativeOutput != IntPtr.Zero && _liveHdrMode == hdrMode;
            if (!kept)
            {
                _player.Stop();
                Diagnostics.Mark("transport: stopped");
            }
            if (parsing != null)
            {
                try
                {
                    parsing.GetAwaiter().GetResult();
                    var track = media.Tracks.FirstOrDefault(t => t.TrackType == TrackType.Video);
                    size = ((int)track.Data.Video.Width, (int)track.Data.Video.Height);
                    if (size.Width > 0 && size.Height > 0) _videoDimensions[path] = size;
                    NoteFrameRate(path, track);
                }
                catch (Exception ex) { Diagnostics.Note("video route probe: " + ex.Message); }
            }
            if (size.Width > 0 && size.Height > 0) Surface.ExpectPicture(size.Width, size.Height, FrameRates.GetValueOrDefault(path));
            // Which route depends on the colours too (Dolby Vision profile 5). Nearly always read by now; when it isn't,
            // the picture moves once it is.
            try { colour?.Wait(250); } catch (AggregateException) { }
            Diagnostics.Mark("transport: probed");
            Post(() =>
            {
                if (_disposed || openingGeneration != _generation) return;
                Diagnostics.Mark("ui: configuring output");
                // Dolby Vision's own colours need the picture in a form that libVLC can't fetch from the card (see VideoSurface.OnFormat).
                if (SystemFeatures.CopyBackDecoder != null && VideoColor.Known(path) is { Dovi5: true })
                {
                    media.AddOption(":avcodec-hw=none");
                    _hardwareActive = false;
                }
                else if (choose) ChooseDecoder(media, path, size.Width, size.Height);
                if (SystemFeatures.CopyBackDecoder != null) CardInUse(choose && _hardwareActive); // the previous item has stopped by now
                bool requestNative = WantNative(path, size.Width, size.Height);
                IntPtr target = ConfigureVideoOutput?.Invoke(requestNative, size.Width, size.Height) ?? IntPtr.Zero;
                bool native = NativeOutput = target != IntPtr.Zero;
                if (requestNative && !NativeOutput) _nativeFailures.Add(path);
                if (NativeOutput)
                {
                    DecodeForNative(media, chosen);
                    SetOutputHdrMode(hdrMode);
                    UseOneThread(media, path);
                    _nativeStartup.Start();
                }
                Send(() =>
                {
                    if (kept && native && _liveNativeOutput == target) Diagnostics.Mark("transport: output kept");
                    else if (kept)
                    {
                        _player.Stop();
                        Diagnostics.Mark("transport: stopped");
                    }
                    _liveNativeOutput = native ? target : IntPtr.Zero;
                    _liveHdrMode = hdrMode;
                    Surface.Detach(_player);
                    _player.Hwnd = target;
                    if (native && !card) DrawOnProcessor();
                    if (!native) Surface.Attach(_player);
                    _player.EnableMouseInput = false;
                    _player.EnableKeyInput = false;
                    ApplyNativeView(native);
                    // Play(media) appends its own decoder choice, so set the media directly.
                    libvlc_media_player_set_media(_player.NativeReference, media.NativeReference);
                    Diagnostics.Mark("transport: play");
                    _player.Play();
                    Diagnostics.Mark("transport: play returned");
                    DisposeRetired(media);
                }, supersedable: true);
            });
        }, supersedable: true);
    }

    // Media objects replaced by later opens, freed once the player has moved off them (skipped opens included).
    private void DisposeRetired(Media? keep)
    {
        while (true)
        {
            Media? m;
            lock (_retired) if (!_retired.TryDequeue(out m)) return;
            if (m != keep) m.Dispose();
        }
    }

    // ---- play after a paused seek ----
    // Paused, a seek decodes from the keyframe before it up to the new spot. Play pressed before that picture is up
    // starts the clock while the decoder is still behind, and libVLC drops every frame that comes late: 42 in a row
    // once (2026-12-07). Play waits for the sought picture instead, for a second at most.
    private readonly DispatcherTimer _resumeWait = new() { Interval = TimeSpan.FromMilliseconds(15) };
    private long _seekPictureMark = -1, _resumeAsked;

    private long PicturesShown => NativeOutput ? (_media?.Statistics.DisplayedPictures ?? 0) : Surface.FramesShown;

    private void MarkPausedSeek() => _seekPictureMark = PicturesShown;

    private void Resume()
    {
        _pinnedTime = null;
        if (_seekPictureMark >= 0 && Environment.TickCount64 - LastSeekTick < 3000 && PicturesShown <= _seekPictureMark)
        {
            _resumeAsked = Environment.TickCount64;
            _resumeWait.Start();
            return;
        }
        _seekPictureMark = -1;
        Send(() => _player.SetPause(false));
    }

    private void OnResumeWait()
    {
        if (State != PlaybackState.Paused) { _resumeWait.Stop(); return; }
        long waited = Environment.TickCount64 - _resumeAsked;
        if (PicturesShown <= _seekPictureMark && waited < 1000) return;
        _resumeWait.Stop();
        Diagnostics.Note($"play: waited {waited} ms for the sought picture{(PicturesShown <= _seekPictureMark ? " (gave up)" : "")}");
        _seekPictureMark = -1;
        Send(() => _player.SetPause(false));
    }

    public void TogglePlay()
    {
        if (Intercept?.Invoke("play", 0) == true) return;
        if (_settling)
        {
            // Play pressed while an open is still on its way to its paused picture: it plays on instead.
            bool pauseSent = _settlePaused || State == PlaybackState.Paused;
            EndSettle();
            if (pauseSent) Send(() => _player.SetPause(false));
            return;
        }
        switch (State)
        {
            case PlaybackState.Playing:
                Send(() => _player.SetPause(true));
                break;
            case PlaybackState.Paused:
                // Pressed again while play waits for the sought picture: it stays paused.
                if (_resumeWait.IsEnabled) { _resumeWait.Stop(); Diagnostics.Note("play: wait cancelled"); break; }
                if (ResumeOnNative()) break;
                Resume();
                break;
            case PlaybackState.Opening:
                break;
            default:
                if (Index >= 0) PlayAt(Index);
                break;
        }
    }

    // Transport thread. The window libVLC's GPU output is drawing into, zero when the player has no native output.
    private IntPtr _liveNativeOutput;
    private string _liveHdrMode = "auto";

    /// <summary>
    /// What the GPU output does with HDR, as libVLC names it: auto (HDR on an HDR display), never (always shown as SDR),
    /// or always. (Its "generate", NVIDIA's SDR-to-HDR, crashes 3.0.24 when that output closes.) Applies from the next
    /// (re)open; an output made for another mode is not kept.
    /// </summary>
    public string HdrMode { get; set; } = "auto";

    /// <summary>
    /// Gives libVLC's Direct3D 11 output its HDR mode. The output belongs to the player, not to the file: it never reads
    /// options added to a media (its log showed "auto" whatever the file asked for), and libVLC 3 has no call for this one.
    /// A media player is a libVLC object, so the value goes on it as libVLC's own code does for "vout" or "hwnd".
    /// </summary>
    private void SetOutputHdrMode(string mode)
    {
        IntPtr value = Marshal.StringToCoTaskMemUTF8(mode);
        try
        {
            const int text = 0x0040;   // VLC_VAR_STRING
            _ = VarCreate(_player.NativeReference, "d3d11-hdr-mode", text);   // again on the same object: only counted
            int error = VarSetChecked(_player.NativeReference, "d3d11-hdr-mode", text, value);   // copies the text
            if (error != 0) Diagnostics.Note($"HDR mode {mode} refused: {error}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Diagnostics.Note("HDR mode: " + ex.Message); }
        finally { Marshal.FreeCoTaskMem(value); }
    }

    /// <summary>Our own output for the processor, libVLC's choice if it can't start. Setting the window resets this, so it comes after.</summary>
    private void DrawOnProcessor()
    {
        IntPtr name = Marshal.StringToCoTaskMemUTF8("cpudraw,any");
        try
        {
            int error = VarSetChecked(_player.NativeReference, "vout", 0x0040, name);
            if (error != 0) Diagnostics.Note("processor output refused: " + error);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Diagnostics.Note("processor output: " + ex.Message); }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    /// <summary>Turns and mirrors the native picture; only the output for the processor can (it looks at this before every picture).</summary>
    public void SetNativeTurn(int degrees, bool mirrored, bool upsideDown)
    {
        if (SystemFeatures.GraphicsCard) return;
        try
        {
            const int number = 0x0030;   // VLC_VAR_INTEGER
            _ = VarCreate(_player.NativeReference, "cpudraw-turn", number);
            _ = VarSetChecked(_player.NativeReference, "cpudraw-turn", number, (degrees / 90 & 3) | (mirrored ? 4 : 0) | (upsideDown ? 8 : 0));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { Diagnostics.Note("turn: " + ex.Message); }
    }

    [DllImport("libvlccore", EntryPoint = "var_Create", CallingConvention = CallingConvention.Cdecl)]
    private static extern int VarCreate(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type);

    [DllImport("libvlccore", EntryPoint = "var_SetChecked", CallingConvention = CallingConvention.Cdecl)]
    private static extern int VarSetChecked(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type, IntPtr value);
    // VLC_REDESIGN_NO_VOUT_REUSE=1 takes the output down between videos, as before (test runs).
    private static readonly bool ReuseOutput = Environment.GetEnvironmentVariable("VLC_REDESIGN_NO_VOUT_REUSE") != "1";

    public void Stop()
    {
        Intercept?.Invoke("stop", 0);
        _resumeWait.Stop();
        SetState(PlaybackState.Idle);
        _soughtTime = null;
        _pinnedTime = null;
        _generation++;
        Send(() =>
        {
            _player.Stop();
            _liveNativeOutput = IntPtr.Zero;
            Post(() => { if (!_disposed && State == PlaybackState.Idle) { ConfigureVideoOutput?.Invoke(false, 0, 0); NativeOutput = false; } });
        });
        Surface.Clear();
    }

    public void Next()
    {
        if (_queue.Count == 0) return;
        if (Index + 1 < _queue.Count) PlayAt(Index + 1);
        else if (Loop) PlayAt(0);
    }

    public void Previous()
    {
        if (_queue.Count == 0) return;
        // VLC behaviour: restart the current item unless we're near its start.
        if (_player.Time > 3000 && IsSeekable) { SeekTo(0L); return; }
        if (Index > 0) PlayAt(Index - 1);
        else if (Loop) PlayAt(_queue.Count - 1);
        else SeekTo(0L);
    }

    public void SeekTo(double position)
    {
        if (!IsSeekable) return;
        if (Intercept?.Invoke("seek", (long)(Math.Clamp(position, 0, 1) * Length)) == true) return;
        LastSeekTick = Environment.TickCount64;
        _pinnedTime = null;
        _soughtTime = (long)(Math.Clamp(position, 0, 1) * Length);
        NotePictureTime(_soughtTime.Value);
        if (_settling) _settleAt = _soughtTime.Value;
        // Paused, libVLC can go on reporting the old time (or another stale one) until playback moves.
        if (State == PlaybackState.Paused) { PinTime(_soughtTime.Value); MarkPausedSeek(); }
        _player.Position = (float)Math.Clamp(position, 0, 1);
    }

    public void SeekTo(long ms)
    {
        if (!IsSeekable) return;
        if (Intercept?.Invoke("seek", Math.Clamp(ms, 0, Math.Max(0, Length))) == true) return;
        LastSeekTick = Environment.TickCount64;
        _pinnedTime = null;
        _soughtTime = Math.Clamp(ms, 0, Math.Max(0, Length));
        NotePictureTime(_soughtTime.Value);
        if (_settling) _settleAt = _soughtTime.Value;
        if (State == PlaybackState.Paused) { PinTime(_soughtTime.Value); MarkPausedSeek(); }
        _player.Time = _soughtTime.Value;
    }

    public void SeekBy(long deltaMs) => SeekTo(Time + deltaMs);

    public void NextFrame()
    {
        if (Intercept?.Invoke("frame", 0) == true) return;
        _pinnedTime = null;
        Send(() => _player.NextFrame());
    }

    /// <summary>One frame forwards without the reverse hook (reverse playback handing the picture back to libVLC).</summary>
    public void NextFrameDirect()
    {
        _pinnedTime = null;
        Send(() => _player.NextFrame());
    }

    /// <summary>Moves to a time without the reverse hook (reverse playback handing the position back to libVLC).</summary>
    public void SeekDirect(long ms)
    {
        LastSeekTick = Environment.TickCount64;
        if (State == PlaybackState.Paused) MarkPausedSeek();
        _pinnedTime = null;
        _soughtTime = Math.Clamp(ms, 0, Math.Max(0, Length));
        NotePictureTime(_soughtTime.Value);
        _player.Time = _soughtTime.Value;
    }

    /// <summary>Pauses or resumes explicitly (tests and the sleep timer), in order with other transport commands.</summary>
    public void SetPause(bool pause)
    {
        if (!pause && State == PlaybackState.Paused && !_settling && ResumeOnNative()) return;
        if (!pause && State == PlaybackState.Paused && !_settling) { Resume(); return; }
        _resumeWait.Stop();
        if (!pause) _pinnedTime = null;
        Send(() => _player.SetPause(pause));
    }

    public void AddSubtitle(string path)
    {
        var full = Path.GetFullPath(path);
        if (!_externalSubtitles.Contains(full, StringComparer.OrdinalIgnoreCase)) _externalSubtitles.Add(full);
        _player.AddSlave(MediaSlaveType.Subtitle, new Uri(full).AbsoluteUri, true);
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Subtitle files attached to the current item (the panel's "External Tracks").</summary>
    public IReadOnlyList<string> ExternalSubtitles => _externalSubtitles;

    public IReadOnlyList<(int Id, string Name)> VideoTracks =>
        _disposed ? [] : _player.VideoTrackDescription.Select(t => (t.Id, t.Name ?? $"Track {t.Id}")).ToList();

    public int VideoTrack
    {
        get => _disposed ? -1 : _player.VideoTrack;
        set => _player.SetVideoTrack(value);
    }

    /// <summary>Audio delay in milliseconds (positive = audio later).</summary>
    public long AudioDelay
    {
        get => _player.AudioDelay / 1000;
        set => _player.SetAudioDelay(value * 1000);
    }

    /// <summary>Subtitle delay in milliseconds.</summary>
    public long SubtitleDelay
    {
        get => _disposed ? 0 : _player.SpuDelay / 1000;
        set => _player.SetSpuDelay(value * 1000);
    }

    public AudioOutputChannel Channel
    {
        get => _player.Channel;
        set => _player.SetChannel(value);
    }

    public IReadOnlyList<(string Id, string Name)> OutputDevices =>
        _player.AudioOutputDeviceEnum.Select(d => (d.DeviceIdentifier, d.Description)).ToList();

    public string? OutputDevice
    {
        get => _player.OutputDevice;
        // "" is the system default device (mmdevice follows Windows' default when no device is chosen).
        set { if (value != null) _player.SetOutputDevice(value); }
    }

    public IReadOnlyList<(string Name, long Time)> Chapters
    {
        get
        {
            using (var media = CurrentMedia()) if (media == null) return [];
            try
            {
                return _player.FullChapterDescriptions(-1)
                    .Select((c, i) => (string.IsNullOrWhiteSpace(c.Name) ? $"Chapter {i + 1}" : c.Name!, c.TimeOffset))
                    .ToList();
            }
            catch (Exception)
            {
                return [];
            }
        }
    }

    public int Chapter => _disposed ? -1 : _player.Chapter;

    // libVLCSharp exposes the preset/band tables as instance members.
    private static readonly Lazy<Equalizer> Tables = new(() => new Equalizer());

    /// <summary>Presets added after libVLC's own: name, preamp and the ten band gains (dB).</summary>
    private static readonly (string Name, float Preamp, float[] Bands)[] CustomPresets =
    [
        // Dialogue clarity: thin out rumble and music beds, lift the 1–6 kHz speech presence range.
        ("Voice", 8f, [-6f, -4.5f, -1.5f, 1.5f, 3.5f, 4.5f, 3.5f, 1f, -1f, -2.5f]),
    ];

    private static int LibVlcPresetCount => (int)Tables.Value.PresetCount;

    public static IReadOnlyList<string> EqualizerPresets =>
        Enumerable.Range(0, LibVlcPresetCount).Select(i => Tables.Value.PresetName((uint)i))
            .Concat(CustomPresets.Select(c => c.Name)).ToList();

    public static IReadOnlyList<float> EqualizerBands =>
        Enumerable.Range(0, (int)Tables.Value.BandCount).Select(i => Tables.Value.BandFrequency((uint)i)).ToList();

    private static Equalizer CreateEqualizer(int preset)
    {
        if (preset < 0) return new Equalizer();
        if (preset < LibVlcPresetCount) return new Equalizer((uint)preset);
        var (_, preamp, bands) = CustomPresets[Math.Min(preset - LibVlcPresetCount, CustomPresets.Length - 1)];
        var eq = new Equalizer();
        eq.SetPreamp(preamp);
        for (int i = 0; i < bands.Length && i < eq.BandCount; i++) eq.SetAmp(bands[i], (uint)i);
        return eq;
    }

    /// <summary>Applies an equalizer preset (-1 = flat start) with optional preamp / band gains (dB); null bands and -1 = off.</summary>
    public void SetEqualizer(int preset, float? preamp = null, IReadOnlyList<float>? bands = null)
    {
        // Not libvlc_media_player_set_equalizer: it sets the whole "audio-filter" chain to "equalizer", which would drop
        // every other effect. The equalizer is the first filter of the chain this class owns (see SetAudioChain).
        if (preset < 0 && bands == null) _equalizer = null;
        else
        {
            using var eq = CreateEqualizer(preset);
            if (preamp is float p) eq.SetPreamp(p);
            if (bands != null)
                for (int i = 0; i < bands.Count && i < eq.BandCount; i++) eq.SetAmp(bands[i], (uint)i);
            _equalizer = (eq.Preamp, string.Concat(Enumerable.Range(0, (int)eq.BandCount)
                .Select(i => " " + eq.Amp((uint)i).ToString("0.0000000", System.Globalization.CultureInfo.InvariantCulture))));
        }
        ApplyAudioChain();
    }

    // ---- Audio chain ----------------------------------------------------------------------------------------------
    // libVLC 3 creates its audio output once, with the player, and reads the filter chain, the filter parameters,
    // ReplayGain and the stereo mode only from that object: options on the media never reach it, which is why the
    // effects did nothing as :audio-filter options. They are set as variables on the player (a new output inherits
    // them) and on the live output, whose callbacks restart the chain when the filter list changes and update a running
    // filter in place when only a parameter does. libvlccore's variable API is used directly because libVLC 3 exposes
    // none of this beyond the equalizer.

    private (float Preamp, string Bands)? _equalizer;
    // The current item's ReplayGain tags when libVLC cannot read them itself (FLAC; see FlacReplayGain).
    private FlacReplayGain? _itemReplayGain;
    private const float ReplayGainDefault = -7f; // libVLC's audio-replay-gain-default
    private IReadOnlyList<string> _chainFilters = [];
    private IReadOnlyList<(string Name, object Value)> _chainValues = [];
    private readonly HashSet<string> _playerVars = [];
    private int _stereoMode;
    // Re-checks the stereo mode for a few seconds after an item or audio track starts (see HoldStereoMode).
    private readonly DispatcherTimer _stereoHold = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private int _stereoHoldTicks;

    /// <summary>
    /// The effect filters after the equalizer, in order (libVLC module names), and the variables they and the output
    /// read: float, int, bool or string values, set in list order (so a ReplayGain preamp can precede its mode).
    /// </summary>
    public void SetAudioChain(IReadOnlyList<string> filters, IReadOnlyList<(string Name, object Value)> values)
    {
        _chainFilters = filters.ToArray();
        _chainValues = values.ToArray();
        ApplyAudioChain();
    }

    /// <summary>The audio filter chain as libVLC reads it: the equalizer first, then the effect filters.</summary>
    public string AudioFilterChain => string.Join(":", (_equalizer != null ? new[] { "equalizer" } : []).Concat(_chainFilters));

    private void ApplyAudioChain()
    {
        var eq = _equalizer;
        // A FLAC item's tagged gain goes into the output's "gain" multiplier, with the untagged default at 0 dB so it
        // is not applied as well. libVLC limits that default path to 0 dB, which would cap a positive tagged gain.
        string mode = _chainValues.FirstOrDefault(v => v.Name == "audio-replay-gain-mode").Value as string ?? "none";
        float preamp = _chainValues.FirstOrDefault(v => v.Name == "audio-replay-gain-preamp").Value is float p ? p : 0;
        float? itemGain = _itemReplayGain?.Multiplier(mode, preamp);
        var values = new List<(string Name, object Value)>();
        foreach (var (name, value) in _chainValues)
        {
            if (name == "audio-replay-gain-mode") values.Add(("audio-replay-gain-default", itemGain != null ? 0f : ReplayGainDefault));
            values.Add(name == "gain" && itemGain is float g && value is float gain ? (name, gain * g) : (name, value));
        }
        if (eq is { } e)
        {
            values.Add(("equalizer-preamp", e.Preamp));
            values.Add(("equalizer-bands", e.Bands));
        }
        values.Add(("audio-filter", AudioFilterChain));
        Send(() =>
        {
            IntPtr player = _player.NativeReference;
            IntPtr aout = HoldAudioOutput();
            try
            {
                foreach (var (name, value) in values)
                {
                    SetVariable(player, name, value, create: _playerVars.Add(name));
                    // Absent on the output until a filter that reads it has run; that filter then inherits the player's.
                    if (aout != IntPtr.Zero) SetVariable(aout, name, value, create: false);
                }
            }
            finally { if (aout != IntPtr.Zero) vlc_object_release(aout); }
        });
    }

    /// <summary>
    /// libVLC's stereo mode (AOUT_VAR_CHAN_*: 0 = the source's own layout, 1 stereo, 2 reverse, 3 left, 4 right,
    /// 5 Dolby Surround, 6 headphones: stereo out, binaural rendering of surround and ambisonic sources, 7 mono).
    /// </summary>
    public int StereoMode
    {
        get => _stereoMode;
        set
        {
            if (value == _stereoMode) return;
            _stereoMode = value;
            Send(() => EnforceStereoMode(userChange: true));
            HoldStereoMode();
        }
    }

    /// <summary>
    /// The output resets the stereo mode to its startup value whenever a stream starts (aout_DecNew), which happens
    /// after the player reports Playing, so a mode set at Playing is lost. Checked every 100 ms for 3 s after a start
    /// and set again if it was reset; setting it restarts the stream once with the new channel mapping.
    /// </summary>
    private void HoldStereoMode()
    {
        if (_stereoMode == 0) { _stereoHold.Stop(); return; }
        _stereoHoldTicks = 30;
        _stereoHold.Start();
    }

    private void OnStereoHoldTick()
    {
        if (--_stereoHoldTicks <= 0 || _stereoMode == 0) _stereoHold.Stop();
        Send(() => EnforceStereoMode(userChange: false));
    }

    private void EnforceStereoMode(bool userChange)
    {
        int wanted = _stereoMode;
        IntPtr aout = HoldAudioOutput();
        if (aout == IntPtr.Zero) return;
        try
        {
            if (var_GetChecked(aout, "stereo-mode", VarInteger, out long current) != 0) return;
            // Back to the source layout: the output picks its own default (stereo, or left for dual mono), so only
            // a mode this player forced needs undoing; never restart the stream for nothing.
            bool set = wanted != 0 ? current != wanted : userChange && current is not (0 or 1);
            if (set) var_SetChecked(aout, "stereo-mode", VarInteger, wanted);
        }
        finally { vlc_object_release(aout); }
    }

    // ---- Undecoded sound (Linux) ----------------------------------------------------------------------------------
    // With PulseAudio and PipeWire libVLC offers Dolby and DTS sound undecoded first, whatever its settings say, and a TV
    // or receiver may take it. Undecoded sound cannot be stretched, so at any speed but the normal one libVLC throws all of
    // it away. Its decoders are picked by the "codec" variable, for pictures and subtitles too: it is set just while the
    // sound track is opened again, which leaves the others alone. The sound then stays decoded until the track or item changes.

    private static readonly TimeSpan UndecodedSoon = TimeSpan.FromMilliseconds(100), UndecodedLater = TimeSpan.FromSeconds(1);
    private readonly DispatcherTimer _undecodedCheck = new() { Interval = UndecodedSoon };
    private int _undecodedTicks;
    // Only the transport thread uses these: checks left until "codec" is taken back (0 = not set), and checks in a row without the filter.
    private int _ownDecoder, _undecodedSeen;

    /// <summary>While the speed isn't the normal one: is the sound decoded? Often just after a change, then once a second.</summary>
    private void WatchUndecodedSound()
    {
        if (!OperatingSystem.IsLinux() || _disposed || _pictureRate == 1) return;
        _undecodedTicks = 30;
        _undecodedCheck.Interval = UndecodedSoon;
        _undecodedCheck.Start();
    }

    private void OnUndecodedCheck()
    {
        if (--_undecodedTicks == 0) _undecodedCheck.Interval = UndecodedLater;
        bool normal = _pictureRate == 1;
        // The last check, 3 seconds after the last change at the earliest, also takes "codec" back. Playing starts them again.
        bool last = _undecodedTicks <= 0 && (normal || State != PlaybackState.Playing);
        if (last) _undecodedCheck.Stop();
        int generation = _generation;
        bool heard = State == PlaybackState.Playing && Statistics is { DecodedAudio: > 0 };
        Send(() =>
        {
            if (_ownDecoder > 0)
            {
                // libVLC opens the decoder a second time when the first sound arrives, so not right after the first.
                _ownDecoder = last ? 0 : _ownDecoder - 1;
                if (_ownDecoder == 0) SetVariable(_player.NativeReference, "codec", "", create: false);
            }
            // The filter that changes the speed is there whenever the sound is decoded, at normal speed as well.
            else if (normal || !heard || generation != _generation || AudioFilterRuns()) _undecodedSeen = 0;
            // Once could be the moment between two sound tracks.
            else if (++_undecodedSeen > 1 && _player.AudioTrack is >= 0 and var track)
            {
                Diagnostics.Note("sound goes out undecoded and would be silent at this speed: decoding it here");
                _undecodedSeen = 0;
                _ownDecoder = 15;
                SetVariable(_player.NativeReference, "codec", "ffmpeg,any", create: _playerVars.Add("codec"));
                _player.SetAudioTrack(-1);
                _player.SetAudioTrack(track);
                Post(WatchUndecodedSound); // often again, so that "codec" is soon taken back
            }
        });
    }

    private bool AudioFilterRuns()
    {
        IntPtr aout = HoldAudioOutput();
        if (aout == IntPtr.Zero) return false;
        IntPtr filter = IntPtr.Zero;
        try { filter = HoldChild(aout, "audio filter"); }
        finally
        {
            if (filter != IntPtr.Zero) vlc_object_release(filter);
            vlc_object_release(aout);
        }
        return filter != IntPtr.Zero;
    }

    /// <summary>The player's audio output object (held; release it), or zero. It is a child object of the player.</summary>
    private IntPtr HoldAudioOutput() => HoldChild(_player.NativeReference, "audio output");

    private static IntPtr HoldChild(IntPtr parent, string type)
    {
        IntPtr list = vlc_list_children(parent);
        if (list == IntPtr.Zero) return IntPtr.Zero;
        try
        {
            // vlc_list_t { int i_type; int i_count; vlc_value_t *p_values; }, each child a held vlc_object_t whose
            // first member is its type name.
            int count = Marshal.ReadInt32(list, 4);
            IntPtr children = Marshal.ReadIntPtr(list, 8);
            for (int i = 0; i < count; i++)
            {
                IntPtr child = Marshal.ReadIntPtr(children, i * 8);
                if (child != IntPtr.Zero && Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(child)) == type)
                    return vlc_object_hold(child);
            }
            return IntPtr.Zero;
        }
        finally { vlc_list_release(list); }
    }

    private static void SetVariable(IntPtr obj, string name, object value, bool create)
    {
        int type = value switch { float => VarFloat, bool => VarBool, int => VarInteger, _ => VarString };
        if (create) var_Create(obj, name, type | VarDoInherit);
        switch (value)
        {
            case float f: var_SetChecked(obj, name, type, BitConverter.SingleToInt32Bits(f) & 0xFFFFFFFFL); break;
            case bool b: var_SetChecked(obj, name, type, b ? 1 : 0); break;
            case int n: var_SetChecked(obj, name, type, n); break;
            default:
                // libVLC copies the string.
                IntPtr text = Marshal.StringToCoTaskMemUTF8(value.ToString() ?? "");
                try { var_SetChecked(obj, name, type, text.ToInt64()); }
                finally { Marshal.FreeCoTaskMem(text); }
                break;
        }
    }

    // VLC_VAR_* types; a vlc_value_t is an 8-byte union passed by value, so it travels as a long.
    private const int VarBool = 0x20, VarInteger = 0x30, VarString = 0x40, VarFloat = 0x50, VarDoInherit = 0x8000;

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int var_Create(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type);

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int var_SetChecked(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type, long value);

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)]
    private static extern int var_GetChecked(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int type, out long value);

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr vlc_list_children(IntPtr obj);

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)]
    private static extern void vlc_list_release(IntPtr list);

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr vlc_object_hold(IntPtr obj);

    [DllImport("libvlccore", CallingConvention = CallingConvention.Cdecl)]
    private static extern void vlc_object_release(IntPtr obj);

    public static (float Preamp, float[] Bands) EqualizerValues(int preset)
    {
        using var eq = CreateEqualizer(preset);
        return (eq.Preamp, Enumerable.Range(0, (int)eq.BandCount).Select(i => eq.Amp((uint)i)).ToArray());
    }

    /// <summary>Hue (deg), brightness / contrast / saturation (1 = neutral), gamma. Applied by the surface, not libVLC.</summary>
    public void SetEffects(double sharpen, double bandingRadius, double grain) => Surface.SetEffects(sharpen, bandingRadius, grain);

    public void SetAdjust(float hue, float brightness, float contrast, float saturation, float gamma)
    {
        _adjust = (hue, brightness, contrast, saturation, gamma);
        Surface.SetColorAdjust(hue, brightness, contrast, saturation, gamma);
        ApplyNativeAdjust();
    }

    private (float Hue, float Brightness, float Contrast, float Saturation, float Gamma) _adjust = (0, 1, 1, 1, 1);
    private bool _nativeAdjustOn;
    private bool _offCard; // the processor decodes the current item because of the picture settings

    private bool Adjusted => _adjust is not (0, 1, 1, 1, 1);

    /// <summary>The colours are changed, and our filter for the graphics card (src/libvlc-cardadjust) can't do that here.</summary>
    private bool AdjustOffCard => Adjusted && !(_d3d11 && !_cardAdjustFailed && PictureAdjust.CardPlugin);

    private bool _d3d11;             // the decoder whose pictures our filter takes; DXVA2 is libVLC's Direct3D 9 side
    private bool _cardAdjustFailed;  // until the app closes
    private bool _cardAdjustWorks;
    private readonly DispatcherTimer _cardAdjustCheck = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private VarCallback? _cardAdjustSaid;

    // Our filter says on this variable of the player whether it works (1) or can't (2). When it can't, it lets the pictures
    // through as they are, so nothing wrong is seen, and the film opens again with the processor decoding.
    private void WatchCardAdjust()
    {
        _cardAdjustCheck.Tick += (_, _) =>
        {
            if (_cardAdjustFailed && !RefreshRoute()) return;   // still opening: once more in a moment
            _cardAdjustCheck.Stop();
            if (!_cardAdjustWorks && OnCard && Adjusted && State is PlaybackState.Playing or PlaybackState.Paused) OnCardAdjust(0);
        };
        try
        {
            _cardAdjustSaid = (_, _, _, now, _) => { Post(() => OnCardAdjust((int)now)); return 0; };
            foreach (var name in CardAdjustNames) _ = VarCreate(_player.NativeReference, name, 0x0050);   // VLC_VAR_FLOAT
            _ = VarCreate(_player.NativeReference, "card-adjust", 0x0030);   // VLC_VAR_INTEGER
            VarAddCallback(_player.NativeReference, "card-adjust", _cardAdjustSaid, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _cardAdjustFailed = true; }
    }

    private static readonly string[] CardAdjustNames = ["card-hue", "card-brightness", "card-contrast", "card-saturation", "card-gamma"];

    private void SetCardAdjust(string name, float value)
    {
        try { _ = VarSetChecked(_player.NativeReference, name, 0x0050, BitConverter.SingleToInt32Bits(value)); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    private void OnCardAdjust(int state)
    {
        if (state == 1) { _cardAdjustWorks = true; return; }
        if (_cardAdjustFailed) return;
        _cardAdjustFailed = true;
        Diagnostics.Note("the graphics card's filter for picture settings " + (state == 0 ? "was not used" : "can't work here"));
        ApplyNativeAdjust();
        if (!RefreshRoute()) _cardAdjustCheck.Start();
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VarCallback(IntPtr obj, IntPtr name, long old, long now, IntPtr data);

    [DllImport("libvlccore", EntryPoint = "var_AddCallback", CallingConvention = CallingConvention.Cdecl)]
    private static extern void VarAddCallback(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, VarCallback callback, IntPtr data);

    /// <summary>The graphics card decodes the current item, by libVLC's own word, so its pictures never leave the card.</summary>
    private bool OnCard => _hardwareActive && _hardwareDecoder != null;

    // UI thread. Which decoder an item gets on the GPU route. Subtitles are drawn by the output there and don't need the processor;
    // changed colours do. Through the converter they would cost less for a 4K60 film, but that holds it to 1080p and doesn't map HDR.
    private void DecodeForNative(Media media, string? chosen)
    {
        const string None = ":avcodec-hw=none";
        _d3d11 = chosen is null or ":avcodec-hw=d3d11va";
        _offCard = AdjustOffCard && chosen != None;
        _hardwareActive = !_offCard && chosen != None;
        media.AddOption(_offCard ? None : chosen ?? ":avcodec-hw=" + SystemFeatures.HardwareDecoder);
        if (_offCard) media.AddOption(":avcodec-hurry-up");
        WatchDecoder(_hardwareActive);
    }

    /// <summary>
    /// The native route draws without the app's converter, so colour filters go to the "adjust" filter instead, live: ours on
    /// the graphics card, libVLC's own where the processor decodes.
    /// libVLC attaches it to the current video output only, so this runs again for each new output (the Vout event).
    /// </summary>
    private void ApplyNativeAdjust(bool newOutput = false)
    {
        var a = _adjust;
        // Not on a card that can't, until the film has been opened again for the processor (see RefreshRoute).
        bool want = NativeOutput && Adjusted && !(OnCard && AdjustOffCard);
        // Which filter libVLC takes depends on who decodes, which it only says later: ours has variables of its own.
        float[] card = [a.Hue, a.Brightness, a.Contrast, a.Saturation, a.Gamma];
        if (want) (a.Hue, a.Brightness, a.Contrast, a.Gamma) = PictureAdjust.ForProcessor(a.Hue, a.Brightness, a.Contrast, a.Gamma, Current is { } path && VideoColor.Known(path) is { FullRange: true });
        if (want && OnCard && !_cardAdjustWorks) _cardAdjustCheck.Start();
        if (!want && !_nativeAdjustOn) return;
        _nativeAdjustOn = want;
        Send(() =>
        {
            if (want)
            {
                for (int i = 0; i < card.Length; i++) SetCardAdjust(CardAdjustNames[i], card[i]);
                _player.SetAdjustFloat(VideoAdjustOption.Hue, a.Hue);
                _player.SetAdjustFloat(VideoAdjustOption.Brightness, a.Brightness);
                _player.SetAdjustFloat(VideoAdjustOption.Contrast, a.Contrast);
                _player.SetAdjustFloat(VideoAdjustOption.Saturation, a.Saturation);
                _player.SetAdjustFloat(VideoAdjustOption.Gamma, a.Gamma);
            }
            // Said before the output was there, libVLC only remembers it and takes the next "on" for no change: a film opened
            // with settings already saved could come up without them.
            if (want && newOutput) _player.SetAdjustInt(VideoAdjustOption.Enable, 0);
            _player.SetAdjustInt(VideoAdjustOption.Enable, want ? 1 : 0);
            Diagnostics.Note($"native adjust {(want ? "on" : "off")} hue={a.Hue} brightness={a.Brightness} contrast={a.Contrast} saturation={a.Saturation} gamma={a.Gamma}");
        });
    }

    public MediaStats? Statistics
    {
        get
        {
            using var media = CurrentMedia();
            return media?.Statistics;
        }
    }

    /// <summary>
    /// The player's current media as a new reference the caller must dispose: LibVLCSharp's MediaPlayer.Media wraps
    /// libvlc_media_player_get_media, which retains, and the wrapper has no finalizer, so every undisposed read keeps
    /// that media (and its native resources) alive for the rest of the session.
    /// </summary>
    private Media? CurrentMedia() => _disposed ? null : _player.Media;

    /// <summary>Restarts the current item at the same position (for options that only apply when opening).</summary>
    public void Reload() => Reload(int.MinValue);

    private void Reload(int subtitleTrack)
    {
        if (Index < 0) return;
        long t = _settling ? _settleAt : Time;
        int spu = subtitleTrack != int.MinValue ? subtitleTrack : _player.Spu;
        int audio = _player.AudioTrack;
        _reloadAt = t;
        PlayAt(Index, _externalSubtitles.ToList(), PlayReason.Reload);
        // Shown as the time until libVLC reports its own.
        if (t > 0) _soughtTime = t;
        // Keep the subtitle track that was showing (ids are stable when the same file reopens).
        _pendingSpu = spu;
        _pendingAudio = audio;
    }

    /// <summary>
    /// Whether an item will probably show subtitles as soon as it opens (a matching subtitle file is autoloaded), so it
    /// can start with software decoding instead of reopening once the subtitle appears.
    /// </summary>
    public Func<string, bool>? SubtitlesExpected { get; set; }

    [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
    private static extern void libvlc_media_player_set_media(IntPtr player, IntPtr media);

    public IReadOnlyList<(int Id, string Name)> AudioTracks =>
        _disposed ? [] : _player.AudioTrackDescription.Select(t => (t.Id, t.Name ?? $"Track {t.Id}")).ToList();

    public int AudioTrack
    {
        get => _disposed ? -1 : _player.AudioTrack;
        set => _player.SetAudioTrack(value);
    }

    public IReadOnlyList<(int Id, string Name)> SubtitleTracks =>
        _disposed ? [] : _player.SpuDescription.Select(t => (t.Id, t.Name ?? $"Track {t.Id}")).ToList();

    public int SubtitleTrack
    {
        get => _disposed ? -1 : _player.Spu;
        set => _player.SetSpu(value);
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var timer in new[] { _nativeStartup, _settle, _muteCheck, _decoderWatchEnd, _rateStep, _resumeWait, _stereoHold, _undecodedCheck }) timer.Stop();
        StopDiscovery();
        var player = _player;
        var media = _media;
        // The final stop goes after any queued commands; the transport thread then ends. Stop must not run on the UI
        // thread while the video callbacks may be waiting on it.
        _generation++;
        Send(() => player.Stop());
        _commands.CompleteAdding();
        if (!_transport.Join(TimeSpan.FromSeconds(3))) Diagnostics.Note("transport did not finish within 3 s");
        Task.Run(() =>
        {
            player.Dispose();
            DisposeRetired(null);
            media?.Dispose();
            _libVlc.Dispose();
        }).Wait(TimeSpan.FromSeconds(3));
    }

    private void OnEndReached()
    {
        SetState(PlaybackState.Ended);
        if (StopAfterCurrent || StopAfterEach)
        {
            StopAfterCurrent = false;
            return;
        }
        if (RepeatOne) { PlayAt(Index, null, PlayReason.Repeat); return; }
        if (Index + 1 < _queue.Count) PlayAt(Index + 1, null, PlayReason.Advance);
        else if (Loop && _queue.Count > 0) PlayAt(0, null, PlayReason.Advance);
        else QueueFinished?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyAudio()
    {
        Send(() =>
        {
            _player.Volume = _volume;
            _player.Mute = WantMuted;
        });
    }

    // UI thread, in PlayAt. The mute goes to the transport thread ahead of the open that follows.
    private void BeginSettle(bool on, long at)
    {
        bool was = _settling;
        _settling = on;
        _settlePaused = false;
        _settleAt = at;
        _settleFrames = Surface.FramesShown;
        _settleStarted = Environment.TickCount64;
        _settlePlaying = 0;
        if (on) _settle.Start();
        else _settle.Stop();
        if (on != was) ApplyAudio();
    }

    private void OnSettleTick()
    {
        if (!_settling) { _settle.Stop(); return; }
        long now = Environment.TickCount64, elapsed = now - _settleStarted;
        if (State is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error) { EndSettle(); return; }
        // Paused: by the pause sent below, or by the user in the meantime.
        if (State == PlaybackState.Paused) { FinishSettle(); return; }
        if (State != PlaybackState.Playing || _settlePaused)
        {
            if (elapsed > 10000) EndSettle();
            return;
        }
        if (_settlePlaying == 0) _settlePlaying = now;
        bool picture = NativeOutput ? (Statistics?.DisplayedPictures ?? 0) > 0 : Surface.FramesShown > _settleFrames;
        // No video track announced a moment into playing: sound only, nothing to wait for.
        bool soundOnly = !Surface.AcceptFrames && now - _settlePlaying > 250;
        if (!picture && !soundOnly && elapsed < 5000) return;
        _settlePaused = true;
        Diagnostics.Note($"settle: pausing after {elapsed} ms picture={picture} native={NativeOutput}");
        Send(() => _player.SetPause(true));
    }

    private void FinishSettle()
    {
        long at = _settleAt;
        EndSettle();
        if (!IsSeekable) return;
        // Back on the exact spot: the picture ran a few frames past it before the pause took hold.
        LastSeekTick = Environment.TickCount64;
        _soughtTime = Math.Clamp(at, 0, Math.Max(0, Length));
        NotePictureTime(_soughtTime.Value);
        PinTime(_soughtTime.Value);
        MarkPausedSeek();
        _player.Time = _soughtTime.Value;
        Diagnostics.Note($"settle: paused at {_soughtTime.Value} ms");
    }

    private void EndSettle()
    {
        _settle.Stop();
        if (!_settling) return;
        _settling = false;
        _settlePaused = false;
        // The output's mute was the app's own doing, not one from outside.
        _outputMuted = WantMuted;
        ApplyAudio();
        _muteChecks = 12;
        _muteCheck.Start();
    }

    private void UpdatePixelAspect()
    {
        MediaTrack[] tracks;
        using (var media = CurrentMedia()) tracks = media?.Tracks ?? [];
        // The selected track of each kind, else the first (MediaTrack is a struct: an index, never a default value).
        int Pick(TrackType type, int selected)
        {
            int i = Array.FindIndex(tracks, t => t.TrackType == type && t.Id == selected);
            return i >= 0 ? i : Array.FindIndex(tracks, t => t.TrackType == type);
        }
        int a = Pick(TrackType.Audio, _player.AudioTrack);
        if (a >= 0)
            AudioTrackInfo = new AudioTrackInfo(MediaCodecs.Name(tracks[a].Codec), (int)tracks[a].Data.Audio.Rate, (int)tracks[a].Data.Audio.Channels);
        int v = Pick(TrackType.Video, _player.VideoTrack);
        if (v < 0) return;
        var t = tracks[v];
        VideoTrackInfo = new VideoTrackInfo(MediaCodecs.Name(t.Codec), (int)t.Data.Video.Width, (int)t.Data.Video.Height,
            t.Data.Video.FrameRateNum, t.Data.Video.FrameRateDen);
        var dimensions = ((int)t.Data.Video.Width, (int)t.Data.Video.Height);
        if (Current is { } current && dimensions.Item1 > 0 && dimensions.Item2 > 0) _videoDimensions[current] = dimensions;
        if (!NativeOutput && Current is { } late && WantNative(late, dimensions.Item1, dimensions.Item2))
        {
            Reload(); // Metadata arrived late: one ordered handover, then the cached dimensions prevent another.
            return;
        }
        if (Current is { } rated && NoteFrameRate(rated, t) && !NativeOutput)
        {
            // The frame rate was not known when the picture was laid out, so a large one was held to 1080p in case
            // it was a fast one. Now it is known: once per file, play it again at the size it can be shown at.
            Surface.ExpectPicture(dimensions.Item1, dimensions.Item2, FrameRates.GetValueOrDefault(rated));
            if (Surface.OutputOutdated)
            {
                Diagnostics.Note("video output size change: frame rate now known");
                Reload();
                return;
            }
        }
        if (NativeOutput) Surface.SetNativeSize(dimensions.Item1, dimensions.Item2);
        if (t.Data.Video.SarNum > 0 && t.Data.Video.SarDen > 0)
            Surface.SetPixelAspect((double)t.Data.Video.SarNum / t.Data.Video.SarDen);
        Surface.SetVisibleSize((int)t.Data.Video.Width, (int)t.Data.Video.Height);
    }

    /// <summary>The kinds of video the graphics card was seen decoding on this computer (<see cref="VideoColorInfo.Kind"/>), kept in the settings.</summary>
    public List<string> HardwareKinds { get; set; } = [];

    private readonly DispatcherTimer _oneThreadCheck = new() { Interval = TimeSpan.FromMilliseconds(400) };

    /// <summary>
    /// libVLC reserves pictures in graphics memory for every decoder thread, also when the graphics card decodes and the
    /// threads have nothing to do. With one thread a 4K HDR film took 519 MB instead of 1829, 1080p 394 instead of 558,
    /// and the first picture came 30 to 65 ms sooner (16 threads, 3 runs each, 2027-01-01). The processor does need its
    /// threads, so this is only for a kind of video the card decoded before.
    /// </summary>
    private void UseOneThread(Media media, string path)
    {
        if (!_hardwareActive || MediaOptions.Any(o => o.StartsWith(":avcodec-threads=", StringComparison.Ordinal))) return;
        if (VideoColor.Known(path) is not { } video || !HardwareKinds.Contains(video.Kind)) return;
        media.AddOption(":avcodec-threads=1");
        _oneThreadCheck.Start();
    }

    // Pictures, but no word of a hardware decoder: another graphics card or driver than before. Opens again with all threads.
    private void OnOneThreadCheck()
    {
        if (_hardwareDecoder != null || _disposed) { _oneThreadCheck.Stop(); return; }
        if (_media is not { } media || media.Statistics.DecodedVideo == 0 || Current is not { } path) return;
        _oneThreadCheck.Stop();
        if (VideoColor.Known(path) is { } video) HardwareKinds.Remove(video.Kind);
        Diagnostics.Note("one decoder thread, but the processor decodes: opening again");
        Reload();
    }

    /// <summary>The kinds of video the graphics card left to the processor although it was asked; kept in the settings.</summary>
    public List<string> ProcessorKinds { get; set; } = [];

    // How much work the processor is spared for a video it can't keep up with, until the app closes: 1 no deblocking of
    // pictures nothing else is made from, 2 none at all. Not kept in the settings: the computer may just have been busy.
    private readonly Dictionary<string, int> _lighter = [];
    private readonly DispatcherTimer _keepUp = new() { Interval = TimeSpan.FromSeconds(1) };
    private (long At, int Shown, int Lost) _keepUpFrom;
    private int _behind;

    private string? Load(string path) => VideoColor.Known(path) is { Kind.Length: > 0 } v ? $"{v.Kind} {Math.Round(FrameRates.GetValueOrDefault(path))}" : null;

    /// <summary>
    /// 4K30 H.264 on two processor threads: 17.6 pictures a second with libVLC's hurry-up switched off, 20.2 with it, 28.2
    /// without deblocking the pictures no other is made from, 29.8 without any (2027-01-01).
    /// </summary>
    private void LightenDecoding(Media media, string path)
    {
        _keepUpFrom = default;
        _behind = 0;
        (_gapTick, _gapFrom, _gapChecks) = (0, default, 0);
        if (SystemFeatures.NativeVideo) { _keepUp.Start(); _gapWatch.Start(); }
        if (Load(path) is { } load && _lighter.TryGetValue(load, out int step) && !MediaOptions.Any(o => o.StartsWith(":avcodec-skiploopfilter=", StringComparison.Ordinal)))
            media.AddOption(":avcodec-skiploopfilter=" + (step == 1 ? 1 : 4));
    }

    // Once a second: does the processor, if it is the one decoding, keep up with the video?
    private void OnKeepUp()
    {
        if (State is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error || _disposed) { _keepUp.Stop(); return; }
        long now = Environment.TickCount64;
        if (_hardwareDecoder != null || Current is not { } path || _media?.Statistics is not { } s) { _keepUp.Stop(); return; }
        var from = _keepUpFrom;
        _keepUpFrom = (now, s.DisplayedPictures, s.LostPictures);
        if (!NativeOutput || State != PlaybackState.Playing || _settling || s.DecodedVideo == 0 || now - ItemOpenedTick < 1500 || now - LastSeekTick < 1500)
        {
            _keepUpFrom = default;
            _behind = 0;
            return;
        }
        if (_hardwareActive && VideoColor.Known(path) is { Kind.Length: > 0 } video && !ProcessorKinds.Contains(video.Kind))
        {
            Diagnostics.Note("the graphics card was asked, the processor decodes: " + video.Kind);
            ProcessorKinds.Add(video.Kind);
            HardwareKinds.Remove(video.Kind);
        }
        double rate = FrameRates.GetValueOrDefault(path);
        if (from.At == 0 || rate <= 0 || _player.Rate > 1.01f) return;
        double due = rate * (now - from.At) / 1000 * _player.Rate;
        int shown = s.DisplayedPictures - from.Shown, lost = s.LostPictures - from.Lost;
        bool behind = shown < due * .9 && lost > due * .02;
        _behind = behind ? _behind + (shown < due * .7 ? 2 : 1) : Math.Max(0, _behind - 1);
        if (_behind < 3 || Load(path) is not { } load) return;
        int step = _lighter.GetValueOrDefault(load);
        if (step >= 2) { _keepUp.Stop(); return; }
        _lighter[load] = step + 1;
        Diagnostics.Note(FormattableString.Invariant($"the processor is behind ({shown} of {due:0} pictures): lighter decoding, step {step + 1}"));
        Reload();
    }

    // ---- after the whole app stood still ----
    private readonly DispatcherTimer _gapWatch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private long _gapTick;
    private int _gapChecks;
    private long _gapReopened = -60_000, _gapPause = 10_000;
    private (long At, long Shown) _gapFrom;

    /// <summary>
    /// When the app stood still for a second or more (the computer slept, the process was suspended), libVLC's decoder
    /// loses pictures in graphics memory for good if the converter takes them: 10-bit HEVC went on at 0 to 18 pictures a
    /// second instead of 30 or 60, and a jump didn't help. Opening again at the same spot did, every time (2027-01-02).
    /// Only looked at after such a gap: a film may well have long still passages with hardly any pictures.
    /// </summary>
    private void OnGapWatch()
    {
        if (State is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error || _disposed) { _gapWatch.Stop(); return; }
        long now = Environment.TickCount64, before = _gapTick;
        _gapTick = now;
        // Only the graphics card's pictures on the converter; libVLC's own output recovers by itself. Another route means
        // opening again, which starts the timer.
        if (NativeOutput && State == PlaybackState.Playing) { _gapWatch.Stop(); return; }
        if (NativeOutput || _hardwareDecoder == null) { _gapChecks = 0; return; }
        if (before != 0 && now - before > 1000) (_gapChecks, _gapFrom) = (5, default);
        if (_gapChecks == 0) return;
        // Two seconds of undisturbed playing at a time, five times, from a second after the gap, a jump or a pause: the pace
        // can also sink bit by bit.
        if (State != PlaybackState.Playing || _settling || Surface.External || now - LastSeekTick < 1000) { _gapFrom = default; return; }
        if (_gapFrom.At == 0) { _gapFrom = (now + 1000, -1); return; }
        if (now < _gapFrom.At) return;
        if (_gapFrom.Shown < 0) { _gapFrom = (now, Surface.FramesShown); return; }
        if (now - _gapFrom.At < 2000) return;
        long shown = Surface.FramesShown - _gapFrom.Shown;
        double rate = Current is { } path && FrameRates.GetValueOrDefault(path) is > 0 and var r ? r : 24;
        double due = rate * Math.Min(1, _player.Rate) * (now - _gapFrom.At) / 1000;
        if (shown >= due * .75)
        {
            _gapChecks--;
            _gapFrom = (now, Surface.FramesShown);
            return;
        }
        _gapChecks = 0;
        // Opening can make a slow computer stand still for a second as well. That gap is not answered with another opening,
        // and the pause doubles when one follows soon after the last all the same.
        long since = now - _gapReopened;
        if (since < _gapPause) return;
        _gapPause = since < 3 * _gapPause ? 2 * _gapPause : 10_000;
        _gapReopened = now;
        Diagnostics.Note(FormattableString.Invariant($"after a standstill only {shown} of {due:0} pictures: opening again"));
        Reload();
    }

    /// <summary>Starts or stops reading libVLC's log for this item's decoder report (UI thread only).</summary>
    private void WatchDecoder(bool on)
    {
        _decoderWatchEnd.Stop();
        if (on) _decoderWatchEnd.Start();
        if (on == _decoderWatch) return;
        _decoderWatch = on;
        if (on) _libVlc.Log += OnDecoderLog;
        else _libVlc.Log -= OnDecoderLog;
    }

    // Audio gaps (statistics): libVLC counts the buffers it drops as late, but not the silence it plays or the buffers it
    // flushes when playback drifts far from the clock ("playback way too early/late"); those are only in its log, so the
    // log is watched while the statistics are shown.
    private long _audioGaps;
    private bool _audioWatch;

    public long AudioGaps => Interlocked.Read(ref _audioGaps);

    public bool WatchAudio
    {
        get => _audioWatch;
        set
        {
            if (value == _audioWatch) return;
            _audioWatch = value;
            if (value) _libVlc.Log += OnAudioLog;
            else _libVlc.Log -= OnAudioLog;
        }
    }

    // libVLC thread.
    private void OnAudioLog(object? sender, LogEventArgs e)
    {
        if (e.Level == LogLevel.Warning && e.Module == "main" && e.Message.StartsWith("playback way too ", StringComparison.Ordinal))
            Interlocked.Increment(ref _audioGaps);
    }

    // libVLC thread. avcodec says "Using D3D11VA (<adapter>, vendor …) for hardware decoding" once the hardware decoder
    // is set up; a software decode says nothing of the kind. Unsubscribing waits for running callbacks, so it is posted.
    private void OnDecoderLog(object? sender, LogEventArgs e)
    {
        if (e.Module != "avcodec") return;
        var m = e.Message;
        if (!m.StartsWith("Using ", StringComparison.Ordinal) || !m.EndsWith(" for hardware decoding", StringComparison.Ordinal)) return;
        _hardwareDecoder = m[6..^22];
        int generation = _generation;
        Post(() =>
        {
            WatchDecoder(false);
            // The details of the file may still be being read.
            if (generation == _generation)
                VideoColor.Read(Current)?.ContinueWith(read =>
                {
                    if (read.Result is { Kind.Length: > 0 } video) Post(() =>
                    {
                        if (!HardwareKinds.Contains(video.Kind)) HardwareKinds.Add(video.Kind);
                        ProcessorKinds.Remove(video.Kind);
                    });
                }, TaskContinuationOptions.OnlyOnRanToCompletion);
        });
    }

    private void SetState(PlaybackState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, state);
    }

    private void Post(Action a) => _ui.BeginInvoke(() => { if (!_disposed) a(); });

    public static IEnumerable<string> MediaInFolder(string folder) => MediaInFolder(folder, false);

    public static IEnumerable<string> MediaInFolder(string folder, bool recurse)
    {
        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = true, RecurseSubdirectories = recurse, MaxRecursionDepth = 4,
                AttributesToSkip = IncludeHidden ? FileAttributes.System : FileAttributes.Hidden | FileAttributes.System,
            };
            return Directory.EnumerateFiles(folder, "*", options)
                .Where(MediaFormats.IsMedia)
                .Select(Path.GetFullPath)
                .OrderBy(p => recurse ? p : Path.GetFileName(p), NaturalComparer.Instance)
                .ToList();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}

/// <summary>A video track as the demuxer describes it (frame rate 0/0 when the container gives none).</summary>
public sealed record VideoTrackInfo(string Codec, int Width, int Height, uint FrameRateNum, uint FrameRateDen)
{
    public double FrameRate => FrameRateDen > 0 ? FrameRateNum / (double)FrameRateDen : 0;
}

public sealed record AudioTrackInfo(string Codec, int Rate, int Channels);

/// <summary>Readable names for libVLC's codec fourccs (statistics).</summary>
public static class MediaCodecs
{
    public static string Name(uint fourcc)
    {
        Span<char> c = stackalloc char[4];
        for (int i = 0; i < 4; i++) c[i] = (char)((fourcc >> (8 * i)) & 0xFF);
        var code = new string(c).Trim('\0', ' ');
        return code.ToLowerInvariant() switch
        {
            "h264" or "avc1" or "x264" => "H.264",
            "hevc" or "hvc1" or "hev1" or "h265" => "HEVC",
            "av01" => "AV1",
            "vp90" or "vp09" => "VP9",
            "vp80" or "vp08" => "VP8",
            "mp4v" => "MPEG-4 Part 2",
            "mpgv" or "mp2v" => "MPEG-2",
            "mp1v" => "MPEG-1",
            "wmv3" => "WMV 9",
            "wvc1" => "VC-1",
            "theo" => "Theora",
            "mjpg" => "Motion JPEG",
            "prores" or "apcn" or "apch" => "ProRes",
            "mp4a" => "AAC",
            "mpga" or "mp3 " => "MP3",
            "a52 " or "a52" or "ac-3" => "AC-3",
            "eac3" => "E-AC-3",
            "dts " or "dts" => "DTS",
            "opus" => "Opus",
            "vorb" => "Vorbis",
            "flac" => "FLAC",
            "alac" => "ALAC",
            "truehd" or "mlp " or "trhd" => "TrueHD",
            "s16l" or "s24l" or "s32l" or "f32l" or "araw" or "u8  " => "PCM",
            _ => code.Length == 0 ? "Unknown" : code.ToUpperInvariant(),
        };
    }
}
