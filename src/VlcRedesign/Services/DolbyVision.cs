using System.IO;
using Sdcb.FFmpeg.Raw;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Services;

/// <summary>
/// How one Dolby Vision picture's stored samples become colours, from its RPU (the metadata unit every picture
/// carries): a curve per component ("reshaping") and the matrices from the stored IPT signal to cone responses.
/// </summary>
internal sealed class DoviMapping
{
    /// <summary>One stretch of a component's curve: a polynomial of its own value, or an MMR of all three values.</summary>
    public sealed class Piece
    {
        public bool Mmr;
        public double[] Poly = [0, 1, 0];       // constant, linear, square
        public int Order;                       // MMR: 1 to 3
        public double Constant;
        public double[] Coefficients = [];      // MMR: seven per order (x y z xy xz yz xyz)
    }

    public double[][] Pivots = [[0, 1], [0, 1], [0, 1]];
    public Piece[][] Pieces = [[new()], [new()], [new()]];

    // Profile 5's values, used until the first RPU is read and kept when a picture carries none of its own.
    public double[] YccToRgb = [1, 799 / 8192.0, 1681 / 8192.0, 1, -933 / 8192.0, 1091 / 8192.0, 1, 267 / 8192.0, -5545 / 8192.0];
    public double[] Offset = [0, 0.5, 0.5];
    public double[] RgbToLms = [17081 / 16384.0, -349 / 16384.0, -349 / 16384.0, -349 / 16384.0, 17081 / 16384.0, -349 / 16384.0, -349 / 16384.0, -349 / 16384.0, 17081 / 16384.0];
    /// <summary>The brightest the mastering display went, as a PQ value (0.7518 is 1000 nits).</summary>
    public double MaxPq = 3079 / 4095.0;

    public static readonly DoviMapping Default = new();

    /// <summary>The curve of component c at the stored values (x, y, z), each 0 to 1.</summary>
    public double Reshape(int c, double x, double y, double z)
    {
        x = Math.Clamp(x, Pivots[0][0], Pivots[0][^1]);
        y = Math.Clamp(y, Pivots[1][0], Pivots[1][^1]);
        z = Math.Clamp(z, Pivots[2][0], Pivots[2][^1]);
        double s = c == 0 ? x : c == 1 ? y : z;
        var pivots = Pivots[c];
        int i = 0;
        while (i < pivots.Length - 2 && s >= pivots[i + 1]) i++;
        var p = Pieces[c][i];
        double r;
        if (!p.Mmr) r = (p.Poly[2] * s + p.Poly[1]) * s + p.Poly[0];
        else
        {
            double xy = x * y, xz = x * z, yz = y * z, xyz = xy * z;
            r = p.Constant;
            double px = x, py = y, pz = z, pxy = xy, pxz = xz, pyz = yz, pxyz = xyz;
            for (int o = 0; o < p.Order; o++)
            {
                int k = o * 7;
                var m = p.Coefficients;
                r += m[k] * px + m[k + 1] * py + m[k + 2] * pz + m[k + 3] * pxy + m[k + 4] * pxz + m[k + 5] * pyz + m[k + 6] * pxyz;
                px *= x; py *= y; pz *= z; pxy *= xy; pxz *= xz; pyz *= yz; pxyz *= xyz;
            }
        }
        return Math.Clamp(r, 0, 1);
    }
}

/// <summary>Reads Dolby Vision RPU units (HEVC NAL type 62). A picture may refer back to an earlier one's curves, so one reader follows a stream.</summary>
internal sealed class DoviRpuReader
{
    private readonly DoviMapping?[] _byId = new DoviMapping?[16];

    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _d = data;
        private int _at;
        public bool Over => _at > _d.Length * 8;

        public uint U(int n)
        {
            uint v = 0;
            for (; n > 0; n--, _at++) v = (v << 1) | (_at >> 3 < _d.Length ? (uint)(_d[_at >> 3] >> (7 - (_at & 7))) & 1 : 0);
            return v;
        }

        public uint Ue()
        {
            int zeros = 0;
            while (U(1) == 0)
                if (++zeros > 31 || Over) throw new InvalidDataException("RPU: bad code");
            return (uint)((1UL << zeros) - 1 + U(zeros));
        }

        public int Se()
        {
            uint k = Ue();
            return (k & 1) != 0 ? (int)((k + 1) >> 1) : -(int)(k >> 1);
        }
    }

    /// <summary>The mapping of one RPU NAL unit (its two header bytes included); null when it can't be used.</summary>
    public DoviMapping? Read(ReadOnlySpan<byte> nal)
    {
        if (nal.Length < 8 || nal[2] != 0x19) return null;
        // Take out the emulation prevention bytes (00 00 03).
        var clean = new byte[nal.Length];
        int n = 0, zeros = 0;
        foreach (byte b in nal[3..])
        {
            if (zeros >= 2 && b == 3) { zeros = 0; continue; }
            zeros = b == 0 ? zeros + 1 : 0;
            clean[n++] = b;
        }
        try { return Parse(new Bits(clean.AsSpan(0, n))); }
        catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException) { return null; }
    }

    private DoviMapping? Parse(Bits b)
    {
        if (b.U(6) != 2) return null;
        uint format = b.U(11);
        b.U(8);                                     // profile, level
        if (b.U(1) == 0) return null;               // sequence information
        b.U(1);
        bool floating = b.U(2) == 1;
        int denominator = floating ? 32 : (int)b.Ue();
        b.U(3);                                     // normalised idc, full range
        if ((format & 0x700) != 0 || denominator is < 13 or > 32) return null;
        int depth = (int)b.Ue() + 8;
        b.Ue();
        b.Ue();
        b.U(1);
        uint compression = b.U(3);
        b.U(1);
        bool residual = b.U(1) == 0;
        bool metadata = b.U(1) == 1, previous = b.U(1) == 1;
        // A residual means an enhancement layer (profile 7), which has an HDR10 picture to play instead.
        if (residual || depth > 16) return null;

        var map = new DoviMapping();
        if (previous)
        {
            var known = _byId[b.Ue() & 15] ?? _byId[0];
            if (known == null) return null;
            map.Pivots = known.Pivots;
            map.Pieces = known.Pieces;
        }
        else
        {
            int id = (int)b.Ue() & 15;
            b.Ue();
            b.Ue();
            double scale = (1 << depth) - 1;
            map.Pivots = new double[3][];
            map.Pieces = new DoviMapping.Piece[3][];
            for (int c = 0; c < 3; c++)
            {
                int count = (int)b.Ue() + 2;
                if (count > 9) return null;
                map.Pivots[c] = new double[count];
                uint at = 0;
                for (int i = 0; i < count; i++) map.Pivots[c][i] = Math.Min(1, (at += b.U(depth)) / scale);
            }
            b.Ue();
            b.Ue();
            for (int c = 0; c < 3; c++)
            {
                map.Pieces[c] = new DoviMapping.Piece[map.Pivots[c].Length - 1];
                for (int i = 0; i < map.Pieces[c].Length; i++)
                {
                    var p = map.Pieces[c][i] = new DoviMapping.Piece { Mmr = b.Ue() == 1 };
                    if (!p.Mmr)
                    {
                        int order = (int)b.Ue() + 1;
                        if (order > 2 || (order == 1 && b.U(1) == 1)) return null;
                        p.Poly = new double[3];
                        for (int k = 0; k <= order; k++) p.Poly[k] = Coefficient(ref b, floating, denominator);
                    }
                    else
                    {
                        p.Order = (int)b.U(2) + 1;
                        if (p.Order > 3) return null;
                        p.Constant = Coefficient(ref b, floating, denominator);
                        p.Coefficients = new double[p.Order * 7];
                        for (int k = 0; k < p.Coefficients.Length; k++) p.Coefficients[k] = Coefficient(ref b, floating, denominator);
                    }
                }
            }
            if (b.Over) return null;
            _byId[id] = map;
        }

        if (metadata && compression == 0)
        {
            b.Ue();
            b.Ue();
            b.Ue();
            double[] ycc = new double[9], offset = new double[3], lms = new double[9];
            for (int i = 0; i < 9; i++) ycc[i] = (short)b.U(16) / 8192.0;
            for (int i = 0; i < 3; i++) offset[i] = b.U(32) / (double)(1 << 28);
            for (int i = 0; i < 9; i++) lms[i] = (short)b.U(16) / 16384.0;
            b.U(32); b.U(32); b.U(16);              // signal_eotf and its three parameters
            b.U(11);                                // depth, colour space, chroma format, range
            b.U(12);
            double max = b.U(12) / 4095.0;
            if (b.Over) return null;
            map = new DoviMapping { Pivots = map.Pivots, Pieces = map.Pieces, YccToRgb = ycc, Offset = offset, RgbToLms = lms };
            if (max > 0.5) map.MaxPq = max;
        }
        return map;
    }

    private static double Coefficient(ref Bits b, bool floating, int denominator) => floating
        ? BitConverter.UInt32BitsToSingle(b.U(32))
        : b.Se() + b.U(denominator) / (double)(1UL << denominator);
}

/// <summary>
/// The mappings of a local Dolby Vision file around the place it is playing, read beside libVLC, which drops them. Only
/// the packets are read, nothing is decoded; the reader stays a few seconds ahead of the picture and no further.
/// </summary>
internal sealed unsafe class DoviTrack : IDisposable
{
    private const double AheadMs = 4000, BehindMs = 3000;
    private readonly string _path;
    private readonly object _sync = new();
    private readonly List<(double Ms, DoviMapping Map)> _maps = [];    // where each mapping starts, in order
    private readonly ManualResetEventSlim _wake = new(false);
    private double _wanted, _from = double.MaxValue, _to = double.MinValue;
    private volatile bool _stop, _ended;
    private DoviMapping _last = DoviMapping.Default;

    public DoviTrack(string path)
    {
        _path = path;
        new Thread(ReadLoop) { IsBackground = true, Name = "Dolby Vision metadata", Priority = ThreadPriority.BelowNormal }.Start();
    }

    public string Path => _path;

    /// <summary>The mapping for the picture at a media time; the last one known while that part is being read.</summary>
    public DoviMapping At(double ms)
    {
        lock (_sync)
        {
            _wanted = ms;
            if (ms < _from || ms > _to - AheadMs / 2) _wake.Set();
            if (ms < _from - 50 || _maps.Count == 0) return _last;
            int i = _maps.Count - 1;
            while (i > 0 && _maps[i].Ms > ms) i--;
            return _last = _maps[i].Map;
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
    }

    private void ReadLoop()
    {
        AVFormatContext* fmt = null;
        AVPacket* packet = null;
        try
        {
            if (avformat_open_input(&fmt, _path, null, null) < 0 || avformat_find_stream_info(fmt, null) < 0) return;
            int stream = av_find_best_stream(fmt, AVMediaType.Video, -1, -1, null, 0);
            if (stream < 0) return;
            for (int i = 0; i < (int)fmt->nb_streams; i++)
                if (i != stream) fmt->streams[i]->discard = AVDiscard.All;
            var st = fmt->streams[stream];
            double toMs = 1000.0 * st->time_base.Num / st->time_base.Den;
            long start = fmt->start_time == long.MinValue ? 0 : fmt->start_time / 1000;
            var par = st->codecpar;
            // mp4 and mkv prefix each unit with its length; transport streams separate them with start codes.
            int prefix = par->extradata_size > 22 && par->extradata[0] == 1 ? (par->extradata[21] & 3) + 1 : 0;
            packet = av_packet_alloc();
            var reader = new DoviRpuReader();
            var pending = new SortedList<double, DoviMapping>();    // decode order to display order
            byte[] previous = [];
            DoviMapping? parsed = null;
            while (!_stop)
            {
                double wanted;
                bool seek, rest;
                lock (_sync)
                {
                    wanted = _wanted;
                    bool empty = _to < _from;
                    seek = !empty && (wanted < _from - 50 || wanted > _to + 2000) || empty && wanted > 2000 && !_ended;
                    rest = !seek && (_ended || wanted < _to - AheadMs);
                    if (rest) _wake.Reset();
                }
                if (rest) { _wake.Wait(500); continue; }
                if (seek)
                {
                    long target = (long)((wanted + start) / toMs);
                    av_seek_frame(fmt, stream, target, 1);          // back to the keyframe before it
                    pending.Clear();
                    _ended = false;
                    lock (_sync) { _maps.Clear(); _from = wanted; _to = wanted; }
                }
                if (av_read_frame(fmt, packet) < 0)
                {
                    _ended = true;
                    lock (_sync) { foreach (var (ms, map) in pending) Add(ms, map); pending.Clear(); if (_to < _from) _from = 0; }
                    continue;
                }
                if (packet->stream_index == stream && Unit(packet, prefix) is { } unit)
                {
                    if (!unit.AsSpan().SequenceEqual(previous))
                    {
                        parsed = reader.Read(unit) ?? parsed;
                        previous = unit;
                    }
                    long pts = packet->pts != long.MinValue ? packet->pts : packet->dts;
                    if (parsed != null) pending[pts * toMs - start] = parsed;
                    // Pictures arrive in decode order; sixteen of them are always enough to put them in display order.
                    lock (_sync)
                        while (pending.Count > 16) { Add(pending.Keys[0], pending.Values[0]); pending.RemoveAt(0); }
                }
                av_packet_unref(packet);
            }
        }
        catch (Exception ex) { Diagnostics.Note("dolby vision metadata: " + ex.Message); }
        finally
        {
            if (packet != null) av_packet_free(&packet);
            if (fmt != null) avformat_close_input(&fmt);
        }
    }

    // Caller holds _sync.
    private void Add(double ms, DoviMapping map)
    {
        if (_maps.Count == 0 || !ReferenceEquals(_maps[^1].Map, map)) _maps.Add((ms, map));
        _from = Math.Min(_from, ms);
        _to = Math.Max(_to, ms);
        // Drop what is well behind the picture.
        while (_maps.Count > 1 && _maps[1].Ms < _wanted - BehindMs) { _maps.RemoveAt(0); _from = Math.Max(_from, _maps[0].Ms); }
    }

    /// <summary>The RPU unit of a packet, or null. It is the last unit of its picture.</summary>
    private static byte[]? Unit(AVPacket* packet, int prefix)
    {
        var d = new ReadOnlySpan<byte>(packet->data, packet->size);
        if (prefix > 0)
        {
            for (int at = 0; at + prefix + 2 < d.Length;)
            {
                long size = 0;
                for (int i = 0; i < prefix; i++) size = size << 8 | d[at + i];
                at += prefix;
                if (size < 2 || at + size > d.Length) return null;
                if (((d[at] >> 1) & 63) == 62) return d.Slice(at, (int)size).ToArray();
                at += (int)size;
            }
            return null;
        }
        for (int at = d.LastIndexOf("\0\0\u0001"u8); at >= 0; at = d[..at].LastIndexOf("\0\0\u0001"u8))
            if (at + 5 < d.Length && ((d[at + 3] >> 1) & 63) == 62)
            {
                var unit = d[(at + 3)..];
                int end = unit[2..].IndexOf("\0\0\u0001"u8);
                return (end >= 0 ? unit[..(end + 2)] : unit).ToArray();
            }
        return null;
    }
}
