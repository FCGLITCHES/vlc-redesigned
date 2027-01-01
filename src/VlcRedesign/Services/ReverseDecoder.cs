using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Sdcb.FFmpeg.Raw;
using VlcRedesign.Controls;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Services;

/// <summary>One picture for reverse playback: NV12 in a pooled buffer laid out as <see cref="ReverseDecoder.Layout"/>.</summary>
internal sealed class ReverseFrame
{
    public IntPtr Data;
    public long Pts;        // stream time base
    public double Ms;       // media time, as libVLC counts it
    public byte[] Sig = []; // PictureSignature of the picture
}

/// <summary>
/// A coarse fingerprint of a picture (mean luma of a 32x18 grid) to tell which frame libVLC is showing: its own time
/// is only approximate when paused, so reverse starts and ends by comparing pictures. Sizes needn't match.
/// </summary>
internal static class PictureSignature
{
    private const int Columns = 32, Rows = 18, Samples = 4;

    public static unsafe byte[] Of(IntPtr luma, int pitch, int width, int height)
    {
        // Each sample averages a small box on pictures above 1080p, so a full-size picture and its 1080p scaling agree.
        int box = Math.Clamp(Math.Max(width / 1920, height / 1080), 1, 8);
        var sig = new byte[Columns * Rows];
        byte* p = (byte*)luma;
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Columns; c++)
            {
                int sum = 0;
                for (int sy = 0; sy < Samples; sy++)
                {
                    int y = Math.Min(((r * Samples + sy) * 2 + 1) * height / (Rows * Samples * 2), height - box);
                    for (int sx = 0; sx < Samples; sx++)
                    {
                        int x = Math.Min(((c * Samples + sx) * 2 + 1) * width / (Columns * Samples * 2), width - box), v = 0;
                        for (int by = 0; by < box; by++)
                        {
                            byte* row = p + (nint)(y + by) * pitch + x;
                            for (int bx = 0; bx < box; bx++) v += row[bx];
                        }
                        sum += v / (box * box);
                    }
                }
                sig[r * Columns + c] = (byte)(sum / (Samples * Samples));
            }
        return sig;
    }

    /// <summary>Mean absolute difference per cell after removing each picture's average brightness (0 = same).</summary>
    public static double Distance(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return double.MaxValue;
        long sa = 0, sb = 0;
        for (int i = 0; i < a.Length; i++) { sa += a[i]; sb += b[i]; }
        double shift = (double)(sa - sb) / a.Length, total = 0;
        for (int i = 0; i < a.Length; i++) total += Math.Abs(a[i] - b[i] - shift);
        return total / a.Length;
    }
}

/// <summary>
/// Decodes a local file backwards for reverse playback, beside libVLC (which only plays forwards). Video can only be
/// decoded forwards from a keyframe, so each chunk seeks to a keyframe before the part wanted, decodes forwards up to
/// where the previous chunk began and keeps the last frames before it; the chunk is handed over newest first, and the
/// next one ends where it starts. Every frame between two chunks is kept exactly once, whatever the GOP length,
/// B-frame order or frame timing, because chunks are cut on presentation timestamps, never on frame counts.
/// Memory is bounded: the decoded frames live in a pool of at most <see cref="CacheBudget"/> bytes (one chunk on
/// screen, one ready, one decoding). Pictures above 1080p are scaled to fit 1920x1080 (a labelled preview) so a chunk
/// still holds about a second.
/// </summary>
internal sealed unsafe class ReverseDecoder : IDisposable
{
    public const long CacheBudget = 256L << 20;
    private const int MaxWidth = 1920, MaxHeight = 1080;
    private const int AVSEEK_FLAG_BACKWARD = 1, SWS_BILINEAR = 2;
    // FFmpeg passes on the system's own number for "nothing yet, try again".
    private static readonly int EAGAIN = OperatingSystem.IsMacOS() ? -35 : -11;

    private AVFormatContext* _fmt;
    private AVCodecContext* _codec;
    private AVFrame* _frame;
    private AVPacket* _packet;
    private SwsContext* _sws;
    private int _swsW, _swsH, _swsFmt = -1;
    private readonly int _stream;
    private readonly AVRational _timeBase;
    private readonly long _originPts, _startPts, _frameTicks;

    // The pool: every buffer ever allocated (freed on dispose) and the ones not holding a frame.
    private readonly object _poolLock = new();
    private readonly List<IntPtr> _allocated = [];
    private readonly Stack<IntPtr> _free = new();

    public FrameLayout Layout { get; }
    public int SourceWidth { get; }
    public int SourceHeight { get; }
    /// <summary>The picture is scaled down to 1080p for reverse (sources above 1080p).</summary>
    public bool Preview => Layout.Width < SourceWidth || Layout.Height < SourceHeight;
    public double FrameMs => _frameTicks * 1000.0 * _timeBase.Num / _timeBase.Den;
    /// <summary>Frames the pool can hold, and frames per chunk (a third of it).</summary>
    public int PoolFrames { get; }
    public int ChunkFrames => Math.Max(2, PoolFrames / 3);
    public long CacheBytes { get { lock (_poolLock) return (long)_allocated.Count * Layout.DecodeSize; } }
    public long PeakCacheBytes => CacheBytes;   // the pool only grows until disposed
    /// <summary>Frames decoded and thrown away (outside the chunk, or before a keyframe), for statistics.</summary>
    public long Decoded, Kept, Corrupt, Seeks;

    private ReverseDecoder(AVFormatContext* fmt, AVCodecContext* codec, int stream)
    {
        _fmt = fmt;
        _codec = codec;
        _stream = stream;
        var st = fmt->streams[stream];
        _timeBase = st->time_base;
        _startPts = st->start_time != AV_NOPTS_VALUE ? st->start_time : 0;
        // libVLC counts mp4 / mkv time from zero, and streams such as MPEG-TS (which start well past zero) from their
        // first timestamp.
        long startMs = _startPts * 1000L * _timeBase.Num / Math.Max(1, _timeBase.Den);
        _originPts = startMs > 1000 ? _startPts : 0;
        var rate = st->avg_frame_rate.Num > 0 && st->avg_frame_rate.Den > 0 ? st->avg_frame_rate : st->r_frame_rate;
        _frameTicks = rate.Num > 0 && rate.Den > 0
            ? Math.Max(1, av_rescale_q(1, new AVRational { Num = rate.Den, Den = rate.Num }, _timeBase))
            : Math.Max(1, av_rescale_q(1, new AVRational { Num = 1, Den = 30 }, _timeBase));
        SourceWidth = codec->width;
        SourceHeight = codec->height;
        double scale = Math.Min(1, Math.Min((double)MaxWidth / SourceWidth, (double)MaxHeight / SourceHeight));
        int w = Math.Max(2, (int)(SourceWidth * scale) & ~1), h = Math.Max(2, (int)(SourceHeight * scale) & ~1);
        Layout = FrameLayout.For(w, h, MaxWidth, MaxHeight);
        PoolFrames = (int)Math.Clamp(CacheBudget / Layout.DecodeSize, 6, 4096);
        _frame = av_frame_alloc();
        _packet = av_packet_alloc();
    }

    /// <summary>A decoder for this file, or null with the reason reverse can't play it.</summary>
    public static ReverseDecoder? Open(string? path, out string reason)
    {
        reason = "";
        if (!SystemFeatures.FFmpeg) { reason = "Reverse needs FFmpeg 7, which isn't installed"; return null; }
        if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || !File.Exists(path))
        {
            reason = "Reverse needs a local file";
            return null;
        }
        av_log_set_level(-8); // AV_LOG_QUIET: the decoder's own messages would go to the console
        AVFormatContext* fmt = null;
        if (avformat_open_input(&fmt, path, null, null) < 0) { reason = "Reverse can't read this file"; return null; }
        AVCodecContext* codec = null;
        try
        {
            if (avformat_find_stream_info(fmt, null) < 0) { reason = "Reverse can't read this file"; return null; }
            if (fmt->pb != null && fmt->pb->seekable == 0) { reason = "Reverse needs a seekable file"; return null; }
            AVCodec* decoder = null;
            int stream = av_find_best_stream(fmt, AVMediaType.Video, -1, -1, &decoder, 0);
            if (stream < 0 || decoder == null) { reason = stream < 0 ? "Reverse needs a video track" : "Reverse has no decoder for this video"; return null; }
            var st = fmt->streams[stream];
            if ((st->disposition & 0x0400) != 0) { reason = "Reverse needs a video track"; return null; } // AV_DISPOSITION_ATTACHED_PIC: cover art
            codec = avcodec_alloc_context3(decoder);
            avcodec_parameters_to_context(codec, st->codecpar);
            codec->thread_count = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
            codec->thread_type = 3; // FF_THREAD_FRAME | FF_THREAD_SLICE
            codec->pkt_timebase = st->time_base;
            if (avcodec_open2(codec, decoder, null) < 0) { reason = "Reverse has no decoder for this video"; return null; }
            if (codec->width < 2 || codec->height < 2) { reason = "Reverse needs a video track"; return null; }
            var d = new ReverseDecoder(fmt, codec, stream);
            fmt = null;
            codec = null;
            return d;
        }
        finally
        {
            if (codec != null) avcodec_free_context(&codec);
            if (fmt != null) avformat_close_input(&fmt);
        }
    }

    public double MsOf(long pts) => (pts - _originPts) * 1000.0 * _timeBase.Num / _timeBase.Den;
    public long PtsOf(double ms) => _originPts + (long)Math.Round(ms / 1000.0 * _timeBase.Den / _timeBase.Num);
    /// <summary>Half a frame, in the stream's time base: reverse starting at a time skips the frame shown at it.</summary>
    public long HalfFrame => Math.Max(1, _frameTicks / 2);

    /// <summary>
    /// The pictures from <paramref name="lowPts"/> up to <paramref name="beforePts"/> as signatures, oldest first;
    /// null when cancelled. Decodes through a single buffer, so any window fits the pool.
    /// </summary>
    public List<(long Pts, double Ms, byte[] Sig)>? Signatures(long lowPts, long beforePts, CancellationToken ct)
    {
        var seen = new List<(long Pts, double Ms, byte[] Sig)>();
        var ring = new List<ReverseFrame>(1);
        var key = DecodeRange(lowPts, beforePts, 1, ring, ct, seen);
        Release(ring);
        return key == null ? null : seen;
    }

    /// <summary>
    /// The frames before <paramref name="beforePts"/>, newest first, at most <see cref="ChunkFrames"/>; empty at the
    /// start of the file; null when cancelled. Blocks while the pool has no free buffer.
    /// </summary>
    public List<ReverseFrame>? DecodeBefore(long beforePts, CancellationToken ct)
    {
        int capacity = ChunkFrames;
        long span = _frameTicks * capacity;
        long low = beforePts - span;
        for (int attempt = 0; ; attempt++)
        {
            var ring = new List<ReverseFrame>(capacity);
            var result = DecodeRange(low, beforePts, capacity, ring, ct);
            if (result == null) { Release(ring); return null; }
            if (ring.Count > 0)
            {
                ring.Reverse();
                return ring;
            }
            // Nothing in the range: the keyframe found was after it (imprecise index, open GOP), or the range is a
            // gap in variable-rate timing. Look further back, unless this already started at the first frame.
            if (low <= _startPts) return ring;
            low -= span << Math.Min(attempt, 6);
        }
    }

    // Decodes from the keyframe at or before `low` and fills `ring` with the last `capacity` frames in [low, before),
    // oldest first; `seen` gets every one of them. Returns the keyframe's timestamp, or null when cancelled.
    private long? DecodeRange(long low, long before, int capacity, List<ReverseFrame> ring, CancellationToken ct,
        List<(long Pts, double Ms, byte[] Sig)>? seen = null)
    {
        long target = Math.Max(low, _startPts);
        Seeks++;
        if (av_seek_frame(_fmt, _stream, target, AVSEEK_FLAG_BACKWARD) < 0 && av_seek_frame(_fmt, _stream, _startPts, AVSEEK_FLAG_BACKWARD) < 0)
            avformat_seek_file(_fmt, _stream, long.MinValue, _startPts, _startPts, 0);
        avcodec_flush_buffers(_codec);
        long keyPts = AV_NOPTS_VALUE;
        bool draining = false;
        while (true)
        {
            if (ct.IsCancellationRequested) return null;
            int r;
            if (!draining)
            {
                r = av_read_frame(_fmt, _packet);
                if (r < 0)
                {
                    draining = true;
                    avcodec_send_packet(_codec, null);
                }
                else
                {
                    if (_packet->stream_index != _stream) { av_packet_unref(_packet); continue; }
                    long pp = _packet->pts != AV_NOPTS_VALUE ? _packet->pts : _packet->dts;
                    if (keyPts == AV_NOPTS_VALUE) keyPts = pp;
                    // Pictures nothing refers to and that land before the range needn't be decoded at all.
                    _codec->skip_frame = pp != AV_NOPTS_VALUE && pp < low - _frameTicks ? AVDiscard.Nonref : AVDiscard.Default;
                    r = avcodec_send_packet(_codec, _packet);
                    av_packet_unref(_packet);
                    if (r < 0 && r != EAGAIN) continue; // a damaged packet: its frame is lost, decoding goes on
                }
            }
            while (true)
            {
                r = avcodec_receive_frame(_codec, _frame);
                if (r == EAGAIN && !draining) break;
                if (r < 0) return keyPts == AV_NOPTS_VALUE ? _startPts : keyPts; // drained (end of file) or failed
                Decoded++;
                long pts = _frame->best_effort_timestamp != AV_NOPTS_VALUE ? _frame->best_effort_timestamp : _frame->pts;
                bool keep = pts != AV_NOPTS_VALUE && pts >= low
                    // Before the keyframe decoding started from: open-GOP leading pictures, whose references weren't decoded.
                    && (keyPts == AV_NOPTS_VALUE || pts >= keyPts);
                if (pts != AV_NOPTS_VALUE && pts >= before)
                {
                    av_frame_unref(_frame);
                    return keyPts;
                }
                if (keep && (_frame->flags & AV_FRAME_FLAG_CORRUPT) != 0) { Corrupt++; keep = false; }
                if (keep)
                {
                    ReverseFrame slot;
                    if (ring.Count == capacity)
                    {
                        slot = ring[0];
                        ring.RemoveAt(0);
                    }
                    else
                    {
                        var data = Acquire(ct);
                        if (data == IntPtr.Zero) { av_frame_unref(_frame); return null; }
                        slot = new ReverseFrame { Data = data };
                    }
                    Scale(_frame, slot.Data);
                    slot.Sig = PictureSignature.Of(slot.Data, Layout.DecodePitch, Layout.SourceWidth, Layout.SourceHeight);
                    slot.Pts = pts;
                    slot.Ms = MsOf(pts);
                    ring.Add(slot);
                    seen?.Add((pts, slot.Ms, slot.Sig));
                    Kept++;
                }
                av_frame_unref(_frame);
            }
        }
    }

    private void Scale(AVFrame* f, IntPtr target)
    {
        var l = Layout;
        if (_sws == null || _swsW != f->width || _swsH != f->height || _swsFmt != f->format)
        {
            if (_sws != null) sws_freeContext(_sws);
            _sws = sws_getContext(f->width, f->height, (AVPixelFormat)f->format, l.Width, l.Height, AVPixelFormat.Nv12, SWS_BILINEAR, null, null, null);
            // The picture keeps the file's own range: the converter applies the file's matrix and range afterwards, as
            // it does for libVLC's frames. Left alone, swscale turns full-range ("J") formats into limited range here
            // and the picture would then be expanded a second time.
            int full = f->color_range == AVColorRange.Jpeg || f->format is 12 or 13 or 14 or 32 ? 1 : 0;
            int* table = sws_getCoefficients(f->colorspace == AVColorSpace.Bt709 ? 1 : 5);
            if (_sws != null) sws_setColorspaceDetails(_sws, table, full, table, full, 0, 1 << 16, 1 << 16);
            _swsW = f->width;
            _swsH = f->height;
            _swsFmt = f->format;
        }
        var src = new byte*[] { (byte*)f->data[0], (byte*)f->data[1], (byte*)f->data[2], (byte*)f->data[3] };
        var srcStride = new[] { f->linesize[0], f->linesize[1], f->linesize[2], f->linesize[3] };
        var dst = new byte*[] { (byte*)target, (byte*)target + l.UvOffset, null, null };
        var dstStride = new[] { l.DecodePitch, l.DecodePitch, 0, 0 };
        sws_scale(_sws, src, srcStride, 0, f->height, dst, dstStride);
    }

    // A free buffer, allocating while under budget; waits for one to be released otherwise. Zero when cancelled.
    private IntPtr Acquire(CancellationToken ct)
    {
        lock (_poolLock)
        {
            while (true)
            {
                if (_free.Count > 0) return _free.Pop();
                if (_allocated.Count < PoolFrames)
                {
                    var p = (IntPtr)NativeMemory.AlignedAlloc((nuint)Layout.DecodeSize, 64);
                    _allocated.Add(p);
                    return p;
                }
                if (ct.IsCancellationRequested) return IntPtr.Zero;
                Monitor.Wait(_poolLock, 50);
            }
        }
    }

    /// <summary>Gives a frame's buffer back to the pool.</summary>
    public void Release(ReverseFrame? f)
    {
        if (f == null || f.Data == IntPtr.Zero) return;
        lock (_poolLock)
        {
            _free.Push(f.Data);
            f.Data = IntPtr.Zero;
            Monitor.PulseAll(_poolLock);
        }
    }

    public void Release(IEnumerable<ReverseFrame> frames)
    {
        foreach (var f in frames) Release(f);
    }

    /// <summary>The fixtures' frame number: a 16-bit barcode across the top rows, least significant bit on the left.</summary>
    public static int Barcode(IntPtr nv12, FrameLayout l)
    {
        byte* y = (byte*)nv12 + (nint)Math.Min(12, l.Height - 1) * l.DecodePitch;
        int n = 0;
        for (int bit = 0; bit < 16; bit++)
            if (y[(int)((bit + 0.5) * l.Width / 16)] > 128) n |= 1 << bit;
        return n;
    }

    public void Dispose()
    {
        if (_sws != null) { sws_freeContext(_sws); _sws = null; }
        var frame = _frame;
        if (frame != null) { av_frame_free(&frame); _frame = null; }
        var packet = _packet;
        if (packet != null) { av_packet_free(&packet); _packet = null; }
        var codec = _codec;
        if (codec != null) { avcodec_free_context(&codec); _codec = null; }
        var fmt = _fmt;
        if (fmt != null) { avformat_close_input(&fmt); _fmt = null; }
        lock (_poolLock)
        {
            foreach (var p in _allocated) NativeMemory.AlignedFree((void*)p);
            _allocated.Clear();
            _free.Clear();
            Monitor.PulseAll(_poolLock);
        }
    }
}
