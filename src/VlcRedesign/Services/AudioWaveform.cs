using System.IO;
using Sdcb.FFmpeg.Raw;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Services;

/// <summary>
/// The loudness outline of a whole local audio file for the music seek bar (Figma 009): the file is decoded once with
/// FFmpeg on a background thread at a low rate, and the RMS of each of <see cref="Buckets"/> equal slices of it is
/// reported as a level (0..1, relative to the loudest slice). Partial outlines are reported as decoding goes.
/// </summary>
public sealed unsafe class AudioWaveform
{
    public const int Buckets = 1000;
    private const int SampleRate = 8000;
    private const double FloorDb = 36; // the widest span of levels below the loudest slice
    private const double MinSpanDb = 12; // the narrowest
    private const long MaxDurationMs = 4 * 3_600_000L;

    private static readonly Dictionary<string, float[]> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> CacheOrder = new();

    private readonly string _path;
    private readonly Action<float[], bool> _report;
    private volatile bool _cancelled;

    private AudioWaveform(string path, Action<float[], bool> report)
    {
        _path = path;
        _report = report;
    }

    /// <summary>
    /// Starts outlining a local file. <paramref name="report"/> runs on a background thread with the levels so far and
    /// whether they are final. Returns null when there's nothing to do (a stream, missing file) or the outline was cached
    /// (then reported at once).
    /// </summary>
    public static AudioWaveform? Start(string? path, Action<float[], bool> report)
    {
        if (!SystemFeatures.FFmpeg || string.IsNullOrEmpty(path) || !System.IO.Path.IsPathRooted(path) || !File.Exists(path)) return null;
        string key = CacheKey(path);
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit)) { report(hit, true); return null; }
        var w = new AudioWaveform(path, report);
        new Thread(w.Run) { IsBackground = true, Name = "AudioWaveform", Priority = ThreadPriority.BelowNormal }.Start();
        return w;
    }

    public void Cancel() => _cancelled = true;

    private static string CacheKey(string path)
    {
        try { return path + "|" + File.GetLastWriteTimeUtc(path).Ticks; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return path; }
    }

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
            if (avformat_open_input(&fmt, _path, null, null) < 0 || avformat_find_stream_info(fmt, null) < 0) return;
            AVCodec* decoder = null;
            int stream = av_find_best_stream(fmt, AVMediaType.Audio, -1, -1, &decoder, 0);
            if (stream < 0 || decoder == null) return;
            var st = fmt->streams[stream];
            long durationMs = st->duration > 0 && st->duration != long.MinValue
                ? st->duration * 1000 * st->time_base.Num / st->time_base.Den
                : fmt->duration > 0 ? fmt->duration / 1000 : 0;
            if (durationMs <= 0 || durationMs > MaxDurationMs) return;
            codec = avcodec_alloc_context3(decoder);
            avcodec_parameters_to_context(codec, st->codecpar);
            codec->pkt_timebase = st->time_base;
            if (avcodec_open2(codec, decoder, null) < 0) return;
            AVChannelLayout mono;
            av_channel_layout_default(&mono, 1);
            var inLayout = codec->ch_layout;
            if (swr_alloc_set_opts2(&swr, &mono, AVSampleFormat.Flt, SampleRate, &inLayout, codec->sample_fmt, codec->sample_rate, 0, null) < 0
                || swr_init(swr) < 0) return;
            packet = av_packet_alloc();
            frame = av_frame_alloc();

            double perBucket = durationMs / 1000.0 * SampleRate / Buckets;
            var sums = new double[Buckets];
            var counts = new int[Buckets];
            var outBuf = new float[SampleRate];
            long sample = 0;
            var lastReport = Environment.TickCount64;

            while (!_cancelled && av_read_frame(fmt, packet) >= 0)
            {
                if (packet->stream_index != stream) { av_packet_unref(packet); continue; }
                avcodec_send_packet(codec, packet);
                av_packet_unref(packet);
                while (!_cancelled && avcodec_receive_frame(codec, frame) >= 0)
                {
                    int max = swr_get_out_samples(swr, frame->nb_samples);
                    if (outBuf.Length < max) outBuf = new float[max];
                    int got;
                    fixed (float* o = outBuf)
                    {
                        byte* op = (byte*)o;
                        got = swr_convert(swr, &op, max, frame->extended_data, frame->nb_samples);
                    }
                    for (int i = 0; i < got; i++, sample++)
                    {
                        int b = Math.Min(Buckets - 1, (int)(sample / perBucket));
                        sums[b] += outBuf[i] * outBuf[i];
                        counts[b]++;
                    }
                }
                if (Environment.TickCount64 - lastReport > 250)
                {
                    lastReport = Environment.TickCount64;
                    _report(Levels(sums, counts), false);
                }
            }
            if (_cancelled) return;
            var levels = Levels(sums, counts);
            lock (Cache)
            {
                Cache[CacheKey(_path)] = levels;
                CacheOrder.Enqueue(CacheKey(_path));
                while (CacheOrder.Count > 32) Cache.Remove(CacheOrder.Dequeue());
            }
            _report(levels, true);
        }
        catch (Exception e)
        {
            Diagnostics.Note("waveform failed: " + e.Message);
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

    /// <summary>
    /// Each slice's RMS in dB, spread between the track's own quiet floor (its 5th-percentile slice) and its loudest
    /// slice, so the outline uses the full bar height for any master: the floor maps to 0, the peak to 1. The span is
    /// kept between <see cref="MinSpanDb"/> and <see cref="FloorDb"/> so a flat tone doesn't turn noise into contour.
    /// </summary>
    private static float[] Levels(double[] sums, int[] counts)
    {
        var db = new double[Buckets];
        var known = new List<double>(Buckets);
        for (int i = 0; i < Buckets; i++)
        {
            db[i] = counts[i] > 0 ? 10 * Math.Log10(sums[i] / counts[i] + 1e-12) : double.NaN;
            if (!double.IsNaN(db[i])) known.Add(db[i]);
        }
        var levels = new float[Buckets];
        if (known.Count == 0) { Array.Fill(levels, -1f); return levels; }
        known.Sort();
        double top = known[^1];
        double span = Math.Clamp(top - known[known.Count / 20], MinSpanDb, FloorDb);
        for (int i = 0; i < Buckets; i++)
            levels[i] = double.IsNaN(db[i]) ? -1 : (float)Math.Clamp((db[i] - (top - span)) / span, 0, 1);
        return levels;
    }
}
