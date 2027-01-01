using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Sdcb.FFmpeg.Raw;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Services;

/// <summary>
/// Records screens to a file: Windows.Graphics.Capture frames composed on the GPU (<see cref="ScreenCompositor"/>),
/// encoded to H.264 at a fixed frame rate on a background thread (hardware encoders first), with the system's sound
/// from WASAPI loopback as AAC, muxed by libavformat. Video and audio are both timed by the wall clock from the
/// moment recording starts, so they stay in step however rarely the screen changes or sound plays.
/// </summary>
public sealed unsafe class ScreenRecorder : IAsyncDisposable
{
    /// <param name="Format">"MP4", "MKV" or "MPEG-TS".</param>
    /// <param name="Encoder">"x264" forces libx264; anything else tries the hardware encoders first.</param>
    public sealed record Options(IReadOnlyList<ScreenInfo> Screens, string File, string Format, int Fps, bool Audio, bool Cursor, string Encoder)
    {
        /// <summary>Also the default microphone, mixed with the system sound.</summary>
        public bool Microphone { get; init; }
        /// <summary>Only this rectangle of the screens (physical pixels on the virtual desktop).</summary>
        public System.Windows.Int32Rect? Area { get; init; }
        /// <summary>One window instead of screens.</summary>
        public IntPtr Window { get; init; }
    }

    private const int EAGAIN = -11, AVIO_FLAG_WRITE = 2, AVFMT_NOFILE = 0x1, AVFMT_GLOBALHEADER = 0x40;
    private const int AV_CODEC_FLAG_GLOBAL_HEADER = 1 << 22, SWS_BILINEAR = 2, SWS_CS_ITU709 = 1;
    private const int AudioRate = 48000, AudioBitrate = 192_000;
    private static readonly string[] HardwareFirst = ["h264_nvenc", "h264_amf", "h264_qsv", "h264_mf", "libx264"];

    private readonly Options _o;
    private readonly int _fps;
    private readonly object _muxLock = new();
    private readonly ManualResetEvent _stopEvent = new(false), _goEvent = new(false), _running = new(true);
    private readonly object _pauseLock = new();
    private volatile bool _paused;
    private long _pauseStart;
    private readonly ManualResetEventSlim _opened = new();
    private readonly object _stopLock = new();
    private Task<bool>? _stopTask;

    private ScreenCompositor? _capture;
    private Thread? _videoThread;
    private string? _openError;
    private volatile string? _failure;

    // Muxer (guarded by _muxLock once the header is written).
    private AVFormatContext* _fmt;
    private AVStream* _vStream, _aStream;
    private bool _headerWritten;
    private long _videoPackets;

    // Video, owned by the video thread.
    private AVCodecContext* _venc;
    private AVFrame* _vframe;
    private AVPacket* _vpkt;
    private SwsContext* _sws;
    private bool _bgra;
    private ScreenCompositor.PixelSink? _convert;
    private bool _fileOpened;
    private readonly byte*[] _swsSrc = new byte*[4], _swsDst = new byte*[4];
    private readonly int[] _swsSrcStride = new int[4], _swsDstStride = new int[4];

    // Audio: one input per sound source (system sound, microphone), each with its own resampler and queue, mixed into
    // AAC frames. Everything below is guarded by _mixLock once the sources run.
    private sealed class Input
    {
        public required string Name;
        public LoopbackAudio? Device;
        public SwrContext* Swr;
        public AVAudioFifo* Fifo;
        public byte** Buf;
        public int Capacity;
    }

    private readonly object _mixLock = new();
    private readonly List<Input> _inputs = [];
    private AVCodecContext* _aenc;
    private AVFrame* _aframe;
    private AVPacket* _apkt;
    private byte** _mixBuf;
    private long _audioPts;
    private volatile bool _audioDead;

    private long _t0, _t1;

    /// <summary>The H.264 encoder in use, e.g. "h264_nvenc".</summary>
    public string EncoderName { get; private set; } = "";
    /// <summary>Recorded time so far, pauses left out (frozen while paused and once stopped).</summary>
    public TimeSpan Elapsed
    {
        get
        {
            long t0 = Interlocked.Read(ref _t0);
            if (t0 == 0) return TimeSpan.Zero;
            long t1 = Interlocked.Read(ref _t1);
            return Stopwatch.GetElapsedTime(t0, t1 != 0 ? t1 : _paused ? Interlocked.Read(ref _pauseStart) : Stopwatch.GetTimestamp());
        }
    }
    /// <summary>The recording died (encoder or disk failure); raised on a worker thread after the file was finalised.</summary>
    public event Action<string>? Failed;
    /// <summary>The recorded window closed (or a recorded screen went away); raised on a capture thread. Recording goes on until stopped.</summary>
    public event Action? SourceClosed;
    /// <summary>Video ticks that came too late and were skipped (an overloaded machine).</summary>
    public long DroppedFrames { get; private set; }
    /// <summary>Whether any sound is being recorded (false when no source was available).</summary>
    public bool HasAudio => _aStream != null;
    /// <summary>The sound sources being recorded, e.g. "system sound+microphone"; empty for none.</summary>
    public string AudioSources { get; private set; } = "";
    /// <summary>The picture's size in pixels.</summary>
    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool Paused => _paused;

    private ScreenRecorder(Options o)
    {
        _o = o;
        _fps = Math.Clamp(o.Fps, 1, 120);
    }

    /// <summary>
    /// Starts recording; returns once capture and encoders run. Blocks for the encoder start-up (typically a few hundred
    /// milliseconds), so call it off the UI thread. Throws <see cref="InvalidOperationException"/> with a readable
    /// message when it can't start.
    /// </summary>
    public static ScreenRecorder Start(Options o)
    {
        var r = Prepare(o);
        r.Go();
        return r;
    }

    /// <summary>
    /// Opens capture, encoders and the file, ready for <see cref="Go"/> (or <see cref="DiscardAsync"/>); nothing is
    /// recorded yet. Blocking and throwing as <see cref="Start"/>.
    /// </summary>
    public static ScreenRecorder Prepare(Options o)
    {
        if (o.Screens.Count == 0 && o.Window == 0) throw new InvalidOperationException("Choose a screen to record.");
        if (!ScreenCapture.IsSupported) throw new InvalidOperationException("Screen recording needs Windows 10 version 1903 or later.");
        var r = new ScreenRecorder(o);
        try
        {
            r.Open();
            return r;
        }
        catch (Exception e)
        {
            r.Close(writeTrailer: false);
            throw e is InvalidOperationException ? e : new InvalidOperationException("Screen recording couldn't start: " + e.Message, e);
        }
    }

    /// <summary>Recording starts now: the clock, the frames and the sound.</summary>
    public void Go()
    {
        long t0 = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _t0, t0);
        foreach (var i in _inputs) i.Device?.Begin(t0);
        _goEvent.Set();
    }

    /// <summary>Stops recording until <see cref="Resume"/>; the paused time is left out of the video.</summary>
    public void Pause()
    {
        lock (_pauseLock)
        {
            if (_paused || Interlocked.Read(ref _t0) == 0 || Interlocked.Read(ref _t1) != 0) return;
            Interlocked.Exchange(ref _pauseStart, Stopwatch.GetTimestamp());
            _running.Reset();
            _paused = true;
            foreach (var i in _inputs) i.Device?.Pause();
        }
    }

    public void Resume()
    {
        lock (_pauseLock)
        {
            if (!_paused || Interlocked.Read(ref _t1) != 0) return;
            // The clock skips the pause: the video and the sound carry on from where they were.
            long paused = Stopwatch.GetTimestamp() - Interlocked.Read(ref _pauseStart);
            Interlocked.Add(ref _t0, paused);
            foreach (var i in _inputs) i.Device?.Resume(paused);
            _paused = false;
            _running.Set();
        }
    }

    private void Open()
    {
        av_log_set_level(-8); // AV_LOG_QUIET
        string? dir = Path.GetDirectoryName(Path.GetFullPath(_o.File));
        if (dir != null) Directory.CreateDirectory(dir);

        string muxer = _o.Format.ToUpperInvariant() switch { "MKV" => "matroska", "MPEG-TS" or "TS" => "mpegts", _ => "mp4" };
        AVFormatContext* fmt = null;
        Check(avformat_alloc_output_context2(&fmt, null, muxer, _o.File), "Can't create the " + _o.Format + " file");
        _fmt = fmt;
        bool globalHeader = (fmt->oformat->flags & AVFMT_GLOBALHEADER) != 0;

        _capture = _o.Window != 0
            ? ScreenCompositor.ForWindow(_o.Window, _o.Cursor, padEven: true)
            : ScreenCompositor.Create(_o.Screens, _o.Cursor, padEven: true, _o.Area);
        _capture.Closed += () => SourceClosed?.Invoke();
        Width = _capture.Width;
        Height = _capture.Height;

        // The encoder opens on its own thread (Media Foundation and friends want a COM apartment of their own) and
        // then waits for the go.
        _videoThread = new Thread(() => VideoThread(globalHeader)) { IsBackground = true, Name = "ScreenRecorder video", Priority = ThreadPriority.AboveNormal };
        _videoThread.Start();
        _opened.Wait();
        if (_venc == null) throw new InvalidOperationException("No H.264 encoder could start" + (_openError != null ? ": " + _openError : "."));

        if (_o.Audio || _o.Microphone) OpenAudio(globalHeader);

        // Streams and header.
        _vStream = avformat_new_stream(fmt, null);
        Check(avcodec_parameters_from_context(_vStream->codecpar, _venc), "Video stream");
        _vStream->time_base = _venc->time_base;
        _vStream->avg_frame_rate = new AVRational { Num = _fps, Den = 1 };
        if (_aenc != null)
        {
            _aStream = avformat_new_stream(fmt, null);
            Check(avcodec_parameters_from_context(_aStream->codecpar, _aenc), "Audio stream");
            _aStream->time_base = _aenc->time_base;
            AudioSources = string.Join("+", _inputs.Select(i => i.Name));
        }
        if ((fmt->oformat->flags & AVFMT_NOFILE) == 0)
        {
            Check(avio_open(&fmt->pb, _o.File, AVIO_FLAG_WRITE), "Can't write " + _o.File);
            _fileOpened = true;
        }
        Check(avformat_write_header(fmt, null), "Can't write the " + _o.Format + " header");
        _headerWritten = true;

        // Let the first frames land so the recording doesn't open on black.
        _capture.WaitForScreens(TimeSpan.FromSeconds(1));
    }

    // ---- video ----------------------------------------------------------------------------------------------

    private void VideoThread(bool globalHeader)
    {
        bool com = CoInitializeEx(0, 0) >= 0;
        try
        {
            try { OpenVideo(globalHeader); }
            catch (Exception e) { _openError = e.Message; }
            finally { _opened.Set(); }
            if (_venc == null) return;
            if (WaitHandle.WaitAny([_goEvent, _stopEvent]) != 0) return;
            try
            {
                Record();
                Encode(null); // drain
            }
            catch (Exception e) { Fail("Recording stopped: " + e.Message); }
        }
        finally
        {
            FreeVideo();
            if (com) CoUninitialize();
        }
    }

    private void OpenVideo(bool globalHeader)
    {
        int w = _capture!.Width, h = _capture.Height;
        var names = string.Equals(_o.Encoder, "x264", StringComparison.OrdinalIgnoreCase) ? ["libx264"] : HardwareFirst;
        var errors = new List<string>();
        foreach (var name in names)
        {
            var codec = avcodec_find_encoder_by_name(name);
            if (codec == null) continue;
            var ctx = avcodec_alloc_context3(codec);
            AVDictionary* opts = null;
            try
            {
                var pix = PixelFormatFor(name, codec);
                ctx->width = w;
                ctx->height = h;
                ctx->time_base = new AVRational { Num = 1, Den = _fps };
                ctx->framerate = new AVRational { Num = _fps, Den = 1 };
                ctx->gop_size = _fps * 2;
                ctx->pix_fmt = pix;
                ctx->sample_aspect_ratio = new AVRational { Num = 1, Den = 1 };
                // Screen pixels are sRGB (BT.709 primaries). Swscale converts with BT.709; NVENC converts RGB input with
                // BT.601 itself and says so in the stream.
                bool rgb = pix is AVPixelFormat.Bgr0 or AVPixelFormat.Bgra;
                ctx->colorspace = rgb ? AVColorSpace.Bt470bg : AVColorSpace.Bt709;
                ctx->color_primaries = AVColorPrimaries.Bt709;
                ctx->color_trc = AVColorTransferCharacteristic.Bt709;
                ctx->color_range = AVColorRange.Mpeg;
                if (globalHeader) ctx->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
                long bitrate = (long)(12_000_000.0 * w * h / (1920 * 1080) * (_fps >= 60 ? 1.5 : 1));
                switch (name)
                {
                    case "h264_nvenc":
                        av_dict_set(&opts, "preset", "p4", 0);
                        av_dict_set(&opts, "rc", "vbr", 0);
                        av_dict_set(&opts, "cq", "23", 0);
                        ctx->bit_rate = 0;
                        ctx->rc_max_rate = bitrate * 3;
                        ctx->rc_buffer_size = (int)Math.Min(int.MaxValue, bitrate * 3);
                        break;
                    case "libx264":
                        av_dict_set(&opts, "preset", "veryfast", 0);
                        av_dict_set(&opts, "crf", "20", 0);
                        av_dict_set(&opts, "profile", "high", 0);
                        break;
                    default: // amf, qsv, mf
                        ctx->bit_rate = bitrate;
                        ctx->rc_max_rate = bitrate * 3 / 2;
                        ctx->rc_buffer_size = (int)Math.Min(int.MaxValue, bitrate * 2);
                        break;
                }
                int r = avcodec_open2(ctx, codec, &opts);
                if (r < 0)
                {
                    errors.Add(name + ": " + Error(r));
                    continue;
                }
                _venc = ctx;
                ctx = null;
                EncoderName = name;
                _bgra = pix is AVPixelFormat.Bgr0 or AVPixelFormat.Bgra;
                break;
            }
            finally
            {
                av_dict_free(&opts);
                if (ctx != null) avcodec_free_context(&ctx);
            }
        }
        if (_venc == null)
        {
            _openError = errors.Count > 0 ? string.Join("; ", errors) : "FFmpeg has no H.264 encoder";
            return;
        }
        if (errors.Count > 0) Diagnostics.Note("screen recorder: skipped " + string.Join("; ", errors));

        _vpkt = av_packet_alloc();
        _vframe = av_frame_alloc();
        _vframe->format = (int)_venc->pix_fmt;
        _vframe->width = w;
        _vframe->height = h;
        Check(av_frame_get_buffer(_vframe, 64), "Video frame");
        // Black until the first capture arrives.
        if (_bgra)
            for (int y = 0; y < h; y++) new Span<byte>((byte*)_vframe->data[0] + (nint)y * _vframe->linesize[0], w * 4).Clear();
        else
        {
            for (int y = 0; y < h; y++) new Span<byte>((byte*)_vframe->data[0] + (nint)y * _vframe->linesize[0], w).Fill(16);
            bool nv12 = _venc->pix_fmt == AVPixelFormat.Nv12;
            for (int p = 1; p <= (nv12 ? 1 : 2); p++)
                for (int y = 0; y < h / 2; y++) new Span<byte>((byte*)_vframe->data[p] + (nint)y * _vframe->linesize[p], nv12 ? w : w / 2).Fill(128);
            _sws = sws_getContext(w, h, AVPixelFormat.Bgra, w, h, _venc->pix_fmt, SWS_BILINEAR, null, null, null);
            if (_sws == null) throw new InvalidOperationException("No colour converter for " + av_get_pix_fmt_name(_venc->pix_fmt));
            var bt709 = sws_getCoefficients(SWS_CS_ITU709);
            sws_setColorspaceDetails(_sws, bt709, 1, bt709, 0, 0, 1 << 16, 1 << 16); // full-range RGB to limited-range BT.709
        }
    }

    // NVENC converts RGB on the GPU, so it gets the captured BGRA as is; the others get NV12 (hardware) or
    // yuv420p (x264) from swscale.
    private static AVPixelFormat PixelFormatFor(string name, AVCodec* codec)
    {
        var supported = new List<AVPixelFormat>();
        if (codec->pix_fmts != null)
            for (var p = codec->pix_fmts; *p != AVPixelFormat.None; p++) supported.Add(*p);
        if (name == "h264_nvenc" && supported.Contains(AVPixelFormat.Bgr0)) return AVPixelFormat.Bgr0;
        if (name != "libx264" && supported.Contains(AVPixelFormat.Nv12)) return AVPixelFormat.Nv12;
        return AVPixelFormat.Yuv420p;
    }

    // The fixed-rate clock: tick n encodes the latest composition (or repeats the last one) with pts n. Ticks that
    // arrive more than a frame late are skipped rather than queued. A pause holds the ticks; resuming moves the clock's
    // origin on by the pause, so the next tick follows straight on.
    private void Record()
    {
        using var timer = HighResolutionTimer.Create();
        long freq = Stopwatch.Frequency;
        long n = 0;
        WaitHandle[] waits = [_stopEvent, timer], paused = [_stopEvent, _running];
        while (true)
        {
            if (_paused && WaitHandle.WaitAny(paused) == 0) break;
            long t0 = Interlocked.Read(ref _t0);
            long due = t0 + n * freq / _fps, wait = due - Stopwatch.GetTimestamp();
            if (wait > 0)
            {
                timer.Set(wait * 10_000_000 / freq);
                if (WaitHandle.WaitAny(waits) == 0) break;
                if (_paused) continue;
            }
            else if (_stopEvent.WaitOne(0)) break;
            t0 = Interlocked.Read(ref _t0);

            _capture!.Read(_convert ??= Convert);
            _vframe->pts = n;
            Encode(_vframe);

            long now = Stopwatch.GetTimestamp(), behind = (now - t0) * _fps / freq;
            if (behind > n + 1)
            {
                DroppedFrames += behind - n - 1;
                n = behind;
            }
            else n++;
        }
    }

    private void Convert(byte* src, int pitch)
    {
        Check(av_frame_make_writable(_vframe), "Video frame");
        int w = _vframe->width, h = _vframe->height;
        if (_bgra)
        {
            byte* dst = (byte*)_vframe->data[0];
            int stride = _vframe->linesize[0];
            for (int y = 0; y < h; y++) Buffer.MemoryCopy(src + (nint)y * pitch, dst + (nint)y * stride, stride, w * 4);
            return;
        }
        _swsSrc[0] = src;
        _swsSrcStride[0] = pitch;
        for (int i = 0; i < 4; i++)
        {
            _swsDst[i] = (byte*)_vframe->data[i];
            _swsDstStride[i] = _vframe->linesize[i];
        }
        sws_scale(_sws, _swsSrc, _swsSrcStride, 0, h, _swsDst, _swsDstStride);
    }

    private void Encode(AVFrame* frame)
    {
        int r = avcodec_send_frame(_venc, frame);
        if (r < 0 && r != AVERROR_EOF) Check(r, "Video encoder");
        Drain(_venc, _vStream, _vpkt, video: true);
    }

    // ---- audio ----------------------------------------------------------------------------------------------

    private void OpenAudio(bool globalHeader)
    {
        foreach (var (name, mic) in new[] { ("system sound", false), ("microphone", true) })
        {
            if (!(mic ? _o.Microphone : _o.Audio)) continue;
            var input = new Input { Name = name };
            input.Device = LoopbackAudio.Open((data, frames) => OnAudio(input, data, frames), mic, out var error);
            if (input.Device == null) Diagnostics.Note($"screen recorder: no {name} ({error})");
            else _inputs.Add(input);
        }
        if (_inputs.Count == 0) return;
        try
        {
            var codec = avcodec_find_encoder_by_name("aac");
            if (codec == null) throw new InvalidOperationException("no AAC encoder");
            _aenc = avcodec_alloc_context3(codec);
            _aenc->sample_fmt = AVSampleFormat.Fltp;
            _aenc->sample_rate = AudioRate;
            _aenc->bit_rate = AudioBitrate;
            _aenc->time_base = new AVRational { Num = 1, Den = AudioRate };
            AVChannelLayout stereo;
            av_channel_layout_default(&stereo, 2);
            _aenc->ch_layout = stereo;
            if (globalHeader) _aenc->flags |= AV_CODEC_FLAG_GLOBAL_HEADER;
            Check(avcodec_open2(_aenc, codec, null), "AAC encoder");

            foreach (var input in _inputs.ToList())
            {
                var device = input.Device!;
                try
                {
                    AVChannelLayout inLayout;
                    if (device.ChannelMask == 0 || av_channel_layout_from_mask(&inLayout, device.ChannelMask) < 0
                        || inLayout.nb_channels != device.Channels)
                        av_channel_layout_default(&inLayout, device.Channels);
                    SwrContext* swr = null;
                    Check(swr_alloc_set_opts2(&swr, &stereo, AVSampleFormat.Fltp, AudioRate, &inLayout, device.SampleFormat, device.SampleRate, 0, null), "Resampler");
                    input.Swr = swr;
                    av_channel_layout_uninit(&inLayout);
                    Check(swr_init(input.Swr), "Resampler");
                    input.Fifo = av_audio_fifo_alloc(AVSampleFormat.Fltp, 2, AudioRate);
                }
                catch (Exception e)
                {
                    // One source that can't be converted leaves the other.
                    Diagnostics.Note($"screen recorder: no {input.Name} ({e.Message})");
                    device.Dispose();
                    FreeInput(input);
                    _inputs.Remove(input);
                }
            }
            if (_inputs.Count == 0) throw new InvalidOperationException("no sound source could be converted");

            _aframe = av_frame_alloc();
            _aframe->format = (int)AVSampleFormat.Fltp;
            _aframe->sample_rate = AudioRate;
            _aframe->nb_samples = _aenc->frame_size > 0 ? _aenc->frame_size : 1024;
            av_channel_layout_default(&_aframe->ch_layout, 2);
            Check(av_frame_get_buffer(_aframe, 0), "Audio frame");
            _apkt = av_packet_alloc();
            _mixBuf = AllocPlanes(_aframe->nb_samples);
        }
        catch (Exception e)
        {
            Diagnostics.Note("screen recorder: audio off (" + e.Message + ")");
            foreach (var input in _inputs) input.Device?.Dispose();
            FreeAudio();
        }
    }

    private static byte** AllocPlanes(int samples)
    {
        byte** planes = (byte**)av_calloc(2, (ulong)sizeof(byte*));
        Check(av_samples_alloc(planes, null, 2, samples, AVSampleFormat.Fltp, 0), "Audio buffer");
        return planes;
    }

    // A source's capture thread: its format in, 48 kHz stereo into its queue, then whatever can be mixed goes to AAC.
    private void OnAudio(Input input, byte* data, int frames)
    {
        if (_audioDead) return;
        lock (_mixLock)
        {
            if (_aenc == null || input.Swr == null) return;
            try
            {
                int need = swr_get_out_samples(input.Swr, frames);
                if (need > input.Capacity)
                {
                    FreePlanes(ref input.Buf);
                    input.Buf = AllocPlanes(need);
                    input.Capacity = need;
                }
                int got = swr_convert(input.Swr, input.Buf, input.Capacity, &data, frames);
                if (got > 0) av_audio_fifo_write(input.Fifo, (void**)input.Buf, got);
                Mix(final: false);
            }
            catch (Exception e)
            {
                // Audio trouble stops the sound, not the recording.
                _audioDead = true;
                Diagnostics.Note("screen recorder: audio stopped (" + e.Message + ")");
                if (e is IOException) Fail("Recording stopped: " + e.Message);
            }
        }
    }

    // Under _mixLock. A frame goes out once every running source has one, summed. A source that stopped (its device
    // went away) or fell a second behind the others doesn't hold them back, and neither does anything at the end:
    // what it lacks is silence.
    private void Mix(bool final)
    {
        int size = _aframe->nb_samples;
        while (true)
        {
            int least = int.MaxValue, most = 0;
            foreach (var i in _inputs)
            {
                int n = av_audio_fifo_size(i.Fifo);
                most = Math.Max(most, n);
                if (i.Device is { Stopped: false }) least = Math.Min(least, n);
            }
            if (most == 0 || !final && most < size) break;
            if (!final && least < size && most < size + AudioRate) break;

            Check(av_frame_make_writable(_aframe), "Audio frame");
            float* left = (float*)_aframe->data[0], right = (float*)_aframe->data[1];
            new Span<float>(left, size).Clear();
            new Span<float>(right, size).Clear();
            int mixed = 0;
            foreach (var i in _inputs)
            {
                int n = av_audio_fifo_read(i.Fifo, (void**)_mixBuf, size);
                if (n <= 0) continue;
                float* l = (float*)_mixBuf[0], r = (float*)_mixBuf[1];
                for (int k = 0; k < n; k++)
                {
                    left[k] += l[k];
                    right[k] += r[k];
                }
                mixed++;
            }
            if (mixed > 1)
                for (int k = 0; k < size; k++)
                {
                    left[k] = Math.Clamp(left[k], -1f, 1f);
                    right[k] = Math.Clamp(right[k], -1f, 1f);
                }
            _aframe->pts = _audioPts;
            _audioPts += size;
            int ret = avcodec_send_frame(_aenc, _aframe);
            if (ret < 0) Check(ret, "Audio encoder");
            Drain(_aenc, _aStream, _apkt, video: false);
        }
        if (final)
        {
            avcodec_send_frame(_aenc, null);
            Drain(_aenc, _aStream, _apkt, video: false);
        }
    }

    // ---- muxing and lifetime --------------------------------------------------------------------------------

    private void Drain(AVCodecContext* enc, AVStream* st, AVPacket* pkt, bool video)
    {
        while (true)
        {
            int r = avcodec_receive_packet(enc, pkt);
            if (r == EAGAIN || r == AVERROR_EOF) return;
            Check(r, video ? "Video encoder" : "Audio encoder");
            if (pkt->duration == 0) pkt->duration = video ? 1 : enc->frame_size;
            av_packet_rescale_ts(pkt, enc->time_base, st->time_base);
            pkt->stream_index = st->index;
            lock (_muxLock)
            {
                if (!_headerWritten || _fmt == null) { av_packet_unref(pkt); return; }
                r = av_interleaved_write_frame(_fmt, pkt);
            }
            if (r < 0) throw new IOException("can't write the file (" + Error(r) + ")");
            if (video) _videoPackets++;
        }
    }

    // A failure on any thread: stop everything, finalise the file, then tell the owner.
    private void Fail(string message)
    {
        if (_failure != null) return;
        _failure = message;
        Diagnostics.Note("screen recorder: " + message);
        _stopEvent.Set();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { StopAsync().Wait(); } catch { }
            Failed?.Invoke(message);
        });
    }

    /// <summary>Stops, drains the encoders and writes the trailer; true when a playable file was written. Idempotent.</summary>
    public Task<bool> StopAsync()
    {
        lock (_stopLock) return _stopTask ??= Task.Run(() => Close(writeTrailer: true));
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    /// <summary>Gives up before (or instead of) recording: everything stops and the file is deleted.</summary>
    public Task<bool> DiscardAsync()
    {
        lock (_stopLock) return _stopTask ??= Task.Run(() => Close(writeTrailer: false));
    }

    private bool Close(bool writeTrailer)
    {
        // Stopped while paused: the pause isn't part of the recording.
        lock (_pauseLock) Interlocked.CompareExchange(ref _t1, _paused ? Interlocked.Read(ref _pauseStart) : Stopwatch.GetTimestamp(), 0);
        _stopEvent.Set();
        _running.Set();
        if (_videoThread != null && Thread.CurrentThread != _videoThread) _videoThread.Join();
        foreach (var i in _inputs.ToList()) i.Device?.Dispose();
        bool ok = false;
        lock (_mixLock)
            try
            {
                if (_aenc != null && _headerWritten && !_audioDead) Mix(final: true);
            }
            catch (Exception e) { Diagnostics.Note("screen recorder: audio flush failed (" + e.Message + ")"); }
        lock (_muxLock)
        {
            var fmt = _fmt;
            if (fmt != null)
            {
                if (_headerWritten && writeTrailer) ok = av_write_trailer(fmt) >= 0 && _videoPackets > 0;
                if ((fmt->oformat->flags & AVFMT_NOFILE) == 0 && fmt->pb != null) avio_closep(&fmt->pb);
                avformat_free_context(fmt);
                _fmt = null;
            }
            _headerWritten = false;
        }
        lock (_mixLock) FreeAudio();
        _capture?.Dispose();
        _capture = null;
        // Start failed after creating the file: don't leave a headerless stub behind.
        if (!writeTrailer && _fileOpened)
            try { File.Delete(_o.File); } catch { }
        return ok;
    }

    private void FreeVideo()
    {
        if (_sws != null) { sws_freeContext(_sws); _sws = null; }
        var frame = _vframe;
        if (frame != null) { av_frame_free(&frame); _vframe = null; }
        var pkt = _vpkt;
        if (pkt != null) { av_packet_free(&pkt); _vpkt = null; }
        var enc = _venc;
        if (enc != null) { avcodec_free_context(&enc); _venc = null; }
    }

    private static void FreePlanes(ref byte** planes)
    {
        if (planes == null) return;
        av_free(planes[0]);
        av_free(planes);
        planes = null;
    }

    private static void FreeInput(Input input)
    {
        FreePlanes(ref input.Buf);
        input.Capacity = 0;
        if (input.Fifo != null) { av_audio_fifo_free(input.Fifo); input.Fifo = null; }
        var swr = input.Swr;
        if (swr != null) { swr_free(&swr); input.Swr = null; }
    }

    private void FreeAudio()
    {
        foreach (var input in _inputs) FreeInput(input);
        _inputs.Clear();
        FreePlanes(ref _mixBuf);
        var frame = _aframe;
        if (frame != null) { av_frame_free(&frame); _aframe = null; }
        var pkt = _apkt;
        if (pkt != null) { av_packet_free(&pkt); _apkt = null; }
        var enc = _aenc;
        if (enc != null) { avcodec_free_context(&enc); _aenc = null; }
    }

    private static void Check(int r, string what)
    {
        if (r < 0) throw new InvalidOperationException(what + " (" + Error(r) + ")");
    }

    private static string Error(int r)
    {
        byte* buf = stackalloc byte[256];
        av_strerror(r, buf, 256);
        return Marshal.PtrToStringUTF8((IntPtr)buf) ?? r.ToString();
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    /// <summary>A waitable timer with sub-millisecond resolution (Windows 10 1803+; a normal one before).</summary>
    private sealed class HighResolutionTimer : WaitHandle
    {
        private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x2, TIMER_ALL_ACCESS = 0x1F0003;

        public static HighResolutionTimer Create()
        {
            var h = CreateWaitableTimerExW(0, 0, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            if (h == 0) h = CreateWaitableTimerExW(0, 0, 0, TIMER_ALL_ACCESS);
            if (h == 0) throw new InvalidOperationException("No timer");
            return new HighResolutionTimer { SafeWaitHandle = new SafeWaitHandle(h, true) };
        }

        /// <summary>Fires once after <paramref name="hns"/> 100-ns units.</summary>
        public void Set(long hns)
        {
            long due = -Math.Max(1, hns);
            SetWaitableTimer(SafeWaitHandle.DangerousGetHandle(), &due, 0, 0, 0, 0);
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

        [DllImport("kernel32.dll")]
        private static extern int SetWaitableTimer(IntPtr timer, long* due, int period, IntPtr routine, IntPtr arg, int resume);
    }
}
