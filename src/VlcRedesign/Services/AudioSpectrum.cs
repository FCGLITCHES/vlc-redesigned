using System.Collections.Concurrent;
using System.IO;
using Sdcb.FFmpeg.Raw;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Services;

/// <summary>
/// The spectrum of a local file for the audio visualizer, computed on a background thread with FFmpeg (never
/// through libVLC's audio output, so it works with any output, volume or mute). Works ahead of the playhead the
/// visualizer reports through <see cref="Want"/>, and seeks itself when the playhead moves somewhere not yet analysed.
/// </summary>
public sealed unsafe class AudioSpectrum : IDisposable
{
    public const int Bands = 48;
    public const int FramesPerSecond = 50;
    private const int SampleRate = 22050, Hop = SampleRate / FramesPerSecond, FftSize = 1024;
    private const int ChunkFrames = FramesPerSecond * 10, Stride = Bands + 1; // byte 0 of a frame: 1 once analysed
    private const int AheadFrames = FramesPerSecond * 20;
    private const double MinHz = 55, MaxHz = 10000;
    private const int AVSEEK_FLAG_BACKWARD = 1;

    private readonly string _path;
    private readonly ConcurrentDictionary<int, byte[]> _chunks = new();
    private long _wantFrame;
    private volatile bool _disposed;

    public string Path => _path;
    public int CachedChunks => _chunks.Count;
    public long CachedBytes => (long)_chunks.Count * ChunkFrames * Stride;
    /// <summary>False when the file has no audio FFmpeg can decode; the visualizer then idles.</summary>
    public bool Failed { get; private set; }

    private AudioSpectrum(string path)
    {
        _path = path;
        new Thread(Run) { IsBackground = true, Name = "AudioSpectrum", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>An analyser for a local file, or null for streams and missing files.</summary>
    public static AudioSpectrum? Open(string? path) =>
        SystemFeatures.FFmpeg && !string.IsNullOrEmpty(path) && System.IO.Path.IsPathRooted(path) && File.Exists(path) ? new AudioSpectrum(path) : null;

    /// <summary>Where playback is, so the analysis stays ahead of it.</summary>
    public void Want(double ms) => Interlocked.Exchange(ref _wantFrame, Math.Max(0, (long)(ms * FramesPerSecond / 1000)));

    /// <summary>Band levels (0..1, lows first) at a media time; false where the analysis hasn't reached yet.</summary>
    public bool Get(double ms, Span<float> bands)
    {
        double p = Math.Max(0, ms * FramesPerSecond / 1000);
        long f0 = (long)p;
        float t = (float)(p - f0);
        var a = Frame(f0);
        if (a == null) return false;
        int ia = Offset(f0) + 1, ib = Offset(f0 + 1) + 1;
        var b = Frame(f0 + 1);
        if (b == null) { b = a; ib = ia; }
        for (int i = 0; i < Bands; i++) bands[i] = (a[ia + i] * (1 - t) + b[ib + i] * t) / 255f;
        return true;
    }

    public void Dispose() => _disposed = true;

    private static int Offset(long frame) => (int)(frame % ChunkFrames) * Stride;

    /// <summary>The chunk holding an analysed frame, or null.</summary>
    private byte[]? Frame(long frame) =>
        _chunks.TryGetValue((int)(frame / ChunkFrames), out var chunk) && Volatile.Read(ref chunk[Offset(frame)]) != 0 ? chunk : null;

    private bool Filled(long frame) => Frame(frame) != null;

    private void Store(long frame, ReadOnlySpan<byte> levels)
    {
        var chunk = _chunks.GetOrAdd((int)(frame / ChunkFrames), _ => new byte[ChunkFrames * Stride]);
        int o = Offset(frame);
        levels.CopyTo(chunk.AsSpan(o + 1, Bands));
        Volatile.Write(ref chunk[o], 1);
    }

    // ---- decoding -------------------------------------------------------------------------------------------

    private void Run()
    {
        AVFormatContext* fmt = null;
        AVCodecContext* codec = null;
        SwrContext* swr = null;
        AVPacket* packet = null;
        AVFrame* frame = null;
        try
        {
            av_log_set_level(-8);
            if (avformat_open_input(&fmt, _path, null, null) < 0 || avformat_find_stream_info(fmt, null) < 0) { Failed = true; return; }
            AVCodec* decoder = null;
            int stream = av_find_best_stream(fmt, AVMediaType.Audio, -1, -1, &decoder, 0);
            if (stream < 0 || decoder == null) { Failed = true; return; }
            var st = fmt->streams[stream];
            codec = avcodec_alloc_context3(decoder);
            avcodec_parameters_to_context(codec, st->codecpar);
            codec->pkt_timebase = st->time_base;
            if (avcodec_open2(codec, decoder, null) < 0) { Failed = true; return; }
            AVChannelLayout mono;
            av_channel_layout_default(&mono, 1);
            var inLayout = codec->ch_layout;
            if (swr_alloc_set_opts2(&swr, &mono, AVSampleFormat.Flt, SampleRate, &inLayout, codec->sample_fmt, codec->sample_rate, 0, null) < 0
                || swr_init(swr) < 0) { Failed = true; return; }
            packet = av_packet_alloc();
            frame = av_frame_alloc();
            var tb = st->time_base;
            long startPts = st->start_time == long.MinValue ? 0 : st->start_time;
            bool seekable = fmt->pb == null || fmt->pb->seekable != 0;

            var fft = new Fft(FftSize);
            var levels = new byte[Bands];
            var samples = new float[SampleRate * 4];
            int count = 0;           // samples held
            long first = 0;          // sample index (from the start of the file) of samples[0]
            long next = 0;           // next frame to analyse
            long analysedFrom = 0;
            bool positioned = false, eof = false;
            var outBuf = new float[SampleRate];

            long lastChunk = -1;
            while (!_disposed)
            {
                long want = Interlocked.Read(ref _wantFrame);
                long wantedChunk = want / ChunkFrames;
                if (wantedChunk != lastChunk)
                {
                    // Retain recent analysis and the look-ahead, not every position visited in a long file.
                    foreach (var key in _chunks.Keys)
                        if (key < wantedChunk - 1 || key > wantedChunk + 2) _chunks.TryRemove(key, out _);
                    lastChunk = wantedChunk;
                }
                // The first frame at or after the playhead that still needs analysing, within the look-ahead.
                long target = want >= analysedFrom && want < next && Filled(want)
                    ? Math.Min(next, want + AheadFrames) : want;
                while (target < want + AheadFrames && Filled(target)) target++;
                if (target >= want + AheadFrames) { Thread.Sleep(60); continue; }

                if (!positioned || target < next || target > next + FramesPerSecond * 2)
                {
                    if (positioned && !seekable && target < next) { Thread.Sleep(60); continue; }
                    double sec = Math.Max(0, target / (double)FramesPerSecond - 0.3);
                    long ts = startPts + (long)(sec * tb.Den / tb.Num);
                    if (!positioned && sec == 0 || av_seek_frame(fmt, stream, ts, AVSEEK_FLAG_BACKWARD) >= 0)
                    {
                        avcodec_flush_buffers(codec);
                        swr_free(&swr);
                        swr_alloc_set_opts2(&swr, &mono, AVSampleFormat.Flt, SampleRate, &inLayout, codec->sample_fmt, codec->sample_rate, 0, null);
                        swr_init(swr);
                    }
                    positioned = true;
                    eof = false;
                    count = 0;
                    first = -1;      // set from the first decoded frame's time
                    next = target;
                    analysedFrom = target;
                }
                if (eof) { Thread.Sleep(60); continue; }

                int r = av_read_frame(fmt, packet);
                if (r < 0)
                {
                    eof = true;
                    // Pad the tail with silence so the last frames are analysed.
                    if (first >= 0) Analyse(Math.Min(samples.Length - count, FftSize));
                    continue;
                }
                if (packet->stream_index != stream) { av_packet_unref(packet); continue; }
                avcodec_send_packet(codec, packet);
                av_packet_unref(packet);
                while (!_disposed && avcodec_receive_frame(codec, frame) >= 0)
                {
                    if (first < 0)
                    {
                        long pts = frame->best_effort_timestamp == long.MinValue ? frame->pts : frame->best_effort_timestamp;
                        double s = pts == long.MinValue ? next / (double)FramesPerSecond : (pts - startPts) * (double)tb.Num / tb.Den;
                        first = Math.Max(0, (long)Math.Round(s * SampleRate));
                    }
                    int max = swr_get_out_samples(swr, frame->nb_samples);
                    if (outBuf.Length < max) outBuf = new float[max];
                    int got;
                    fixed (float* o = outBuf)
                    {
                        byte* op = (byte*)o;
                        got = swr_convert(swr, &op, max, frame->extended_data, frame->nb_samples);
                    }
                    if (got <= 0) continue;
                    if (count + got > samples.Length) Array.Resize(ref samples, Math.Max(samples.Length * 2, count + got));
                    Array.Copy(outBuf, 0, samples, count, got);
                    count += got;
                    Analyse(0);
                }
            }

            // Analyses every frame whose window the held samples cover (plus `pad` samples of trailing silence),
            // then drops the samples no later frame needs.
            void Analyse(int pad)
            {
                if (pad > 0) { Array.Clear(samples, count, pad); count += pad; }
                const int Half = FftSize / 2;
                long end = first + count;
                while (true)
                {
                    long centre = next * Hop;
                    long lo = centre - Half;
                    if (lo + FftSize > end) break;
                    // A window reaching before the first sample held (the file's start, or a seek that landed late)
                    // counts the missing samples as silence.
                    fft.Load(samples, (int)(lo - first), count);
                    fft.Reduce(levels, SampleRate);
                    if (!Filled(next)) Store(next, levels);
                    next++;
                }
                long keep = Math.Min(next * Hop - Half - first, count);
                if (keep > 0)
                {
                    Array.Copy(samples, (int)keep, samples, 0, count - (int)keep);
                    count -= (int)keep;
                    first += keep;
                }
            }
        }
        catch (Exception e)
        {
            Failed = true;
            Diagnostics.Note("spectrum failed: " + e.Message);
        }
        finally
        {
            if (frame != null) av_frame_free(&frame);
            if (packet != null) av_packet_free(&packet);
            if (swr != null) swr_free(&swr);
            if (codec != null) avcodec_free_context(&codec);
            if (fmt != null) avformat_close_input(&fmt);
        }
    }

    /// <summary>A Hann-windowed radix-2 FFT reduced to log-spaced bands in decibels.</summary>
    private sealed class Fft
    {
        private readonly int _n;
        private readonly float[] _re, _im, _window, _cos, _sin;
        private readonly int[] _rev;
        private int[]? _edges;

        public Fft(int n)
        {
            _n = n;
            _re = new float[n];
            _im = new float[n];
            _window = new float[n];
            _cos = new float[n / 2];
            _sin = new float[n / 2];
            _rev = new int[n];
            int bits = (int)Math.Log2(n);
            for (int i = 0; i < n; i++)
            {
                _window[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));
                int r = 0;
                for (int b = 0; b < bits; b++) r |= ((i >> b) & 1) << (bits - 1 - b);
                _rev[i] = r;
            }
            for (int i = 0; i < n / 2; i++)
            {
                _cos[i] = (float)Math.Cos(2 * Math.PI * i / n);
                _sin[i] = (float)-Math.Sin(2 * Math.PI * i / n);
            }
        }

        public void Load(float[] samples, int offset, int count)
        {
            for (int i = 0; i < _n; i++)
            {
                int k = offset + i;
                float v = k >= 0 && k < count ? samples[k] : 0;
                _re[_rev[i]] = v * _window[i];
                _im[_rev[i]] = 0;
            }
            for (int size = 2; size <= _n; size <<= 1)
            {
                int half = size >> 1, step = _n / size;
                for (int start = 0; start < _n; start += size)
                    for (int j = 0; j < half; j++)
                    {
                        int a = start + j, b = a + half;
                        float wr = _cos[j * step], wi = _sin[j * step];
                        float tr = _re[b] * wr - _im[b] * wi, ti = _re[b] * wi + _im[b] * wr;
                        _re[b] = _re[a] - tr; _im[b] = _im[a] - ti;
                        _re[a] += tr; _im[a] += ti;
                    }
            }
        }

        public void Reduce(byte[] levels, int rate)
        {
            if (_edges == null)
            {
                _edges = new int[Bands + 1];
                for (int i = 0; i <= Bands; i++)
                {
                    double hz = MinHz * Math.Pow(MaxHz / MinHz, i / (double)Bands);
                    _edges[i] = Math.Clamp((int)Math.Round(hz * _n / rate), 1, _n / 2 - 1);
                }
            }
            double norm = _n / 4.0; // a full-scale sine through a Hann window peaks near n/4
            for (int i = 0; i < Bands; i++)
            {
                int lo = _edges[i], hi = Math.Max(_edges[i + 1], lo + 1);
                float peak = 0;
                for (int k = lo; k < hi; k++) peak = Math.Max(peak, _re[k] * _re[k] + _im[k] * _im[k]);
                double db = 10 * Math.Log10(peak / (norm * norm) + 1e-12);
                double hz = MinHz * Math.Pow(MaxHz / MinHz, (i + 0.5) / Bands);
                // Tilt: music falls off about 3 dB an octave, so the highs are lifted to still move; the lows are
                // only eased down half as much, or the bass (the centre of every style) barely stirs.
                double octaves = Math.Log2(hz / 1000);
                db += octaves > 0 ? 3 * octaves : 1.5 * octaves;
                levels[i] = (byte)Math.Clamp((db + 66) / 60 * 255, 0, 255);
            }
        }
    }
}
