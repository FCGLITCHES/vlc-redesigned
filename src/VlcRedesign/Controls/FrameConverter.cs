using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

/// <summary>Geometry of one video format: the NV12 decode layout and how it maps to the BGRA output.</summary>
internal sealed class FrameLayout
{
    public int SourceWidth, SourceHeight;   // visible part of the decoded picture (the part converted)
    public int DecodePitch, UvOffset;       // NV12: Y plane, then interleaved UV at half height
    public int Width, Height, Pitch;        // BGRA output
    public bool Exact;                      // output is the source size
    public int[] Columns = [], Rows = [];   // source column / row per output column / row
    public int DecodeRows, DecodeSize;      // NV12 rows allocated for the Y plane; bytes per decode buffer
    public int OutputRows;                  // BGRA rows allocated
    public bool Deep;                       // P010: two bytes a sample, the value in the upper ten bits
    public bool Planar;                     // with Deep, I420_10L: U, then V, each at half width, and the value in the lower ten bits
    public int VOffset => UvOffset + DecodePitch / 2 * (DecodeRows / 2);
    public bool TwoToOne => !Exact && SourceWidth == 2 * Width && SourceHeight == 2 * Height;

    /// <summary>
    /// The layout for a decoded size, scaled down (never up) to fit within maxWidth x maxHeight. Only the top-left
    /// visibleWidth x visibleHeight is converted (0 = all of it): decoders pad frames to their block size.
    /// </summary>
    public static FrameLayout For(int codedW, int codedH, int maxWidth, int maxHeight, int visibleWidth = 0, int visibleHeight = 0, bool deep = false,
        bool planar = false)
    {
        // Decoder layout: a full-size Y plane, then interleaved UV at half height.
        int decodePitch = Align(codedW, 32) * (deep ? 2 : 1), decodeRows = Align(codedH, 32);
        int srcW = visibleWidth is > 1 && visibleWidth <= codedW ? visibleWidth & ~1 : codedW;
        int srcH = visibleHeight is > 1 && visibleHeight <= codedH ? visibleHeight & ~1 : codedH;

        // Output: the source size, scaled down to fit the display.
        var (dw, dh) = OutputSize(srcW, srcH, maxWidth, maxHeight);
        bool exact = dw == srcW && dh == srcH;

        // Source column and row for each output column and row. A scaled pixel averages a 2x2 block, so the source
        // position is even and its neighbour is kept inside the picture.
        var columns = GC.AllocateArray<int>(dw, pinned: true);
        for (int x = 0; x < dw; x++)
            columns[x] = exact ? x & ~1 : Math.Min((int)((long)x * srcW / dw) & ~1, srcW - 2);
        var rows = new int[dh];
        for (int y = 0; y < dh; y++)
            rows[y] = exact ? y : Math.Min((int)((long)y * srcH / dh) & ~1, srcH - 2);

        return new FrameLayout
        {
            SourceWidth = srcW, SourceHeight = srcH, DecodePitch = decodePitch, DecodeRows = decodeRows,
            UvOffset = decodePitch * decodeRows,
            // Slack past the end: the vector converter reads a 32-bit word at the last sampled column.
            DecodeSize = decodePitch * decodeRows * 3 / 2 + 64,
            Width = dw, Height = dh, Pitch = Align(dw * 4, 32), OutputRows = Align(dh, 32), Exact = exact, Deep = deep, Planar = planar,
            Columns = columns, Rows = rows,
        };
    }

    /// <summary>The output size for a source: its own size, or scaled down (never up) to fit the limit, even numbers.</summary>
    public static (int Width, int Height) OutputSize(int srcW, int srcH, int maxWidth, int maxHeight)
    {
        double scale = Math.Min(1, Math.Min((double)maxWidth / srcW, (double)maxHeight / srcH));
        return (Math.Max(2, (int)(srcW * scale) & ~1), Math.Max(2, (int)(srcH * scale) & ~1));
    }

    private static int Align(int v, int a) => (v + a - 1) / a * a;

    /// <summary>The same picture with only its visible part in the buffer, eight bits a sample (see FrameConverter.Pack).</summary>
    public FrameLayout Packed()
    {
        int pitch = Align(SourceWidth, 64);
        return new FrameLayout
        {
            SourceWidth = SourceWidth, SourceHeight = SourceHeight, DecodePitch = pitch, DecodeRows = SourceHeight, UvOffset = pitch * SourceHeight,
            DecodeSize = pitch * SourceHeight * 3 / 2 + 64,
            Width = Width, Height = Height, Pitch = Pitch, OutputRows = OutputRows, Exact = Exact, Columns = Columns, Rows = Rows,
        };
    }
}

/// <summary>
/// NV12 to BGRA with the colour adjustment and the frame effects, on a small pool of worker threads (1, 2 or 4 by
/// frame size). Every vector path has a scalar twin with the same integer arithmetic; <see cref="RunReference"/>
/// runs the scalar code alone so VLC_REDESIGN_VERIFY can compare the two on sampled frames.
/// </summary>
internal sealed unsafe partial class FrameConverter : IDisposable
{
    public const int MaxWorkers = 6;
    private enum Phase { Convert, Luma, Effects, Pack }

    private readonly Thread[] _helpers;
    private readonly SemaphoreSlim _go = new(0);
    private readonly CountdownEvent _done = new(1);
    private volatile bool _stop;
    private int _nextBand, _bandCount;
    private Exception? _error;

    // The job in progress, written by the converter thread before the helpers are released.
    private Phase _phase;
    private FrameLayout _l = new();
    private byte* _decode, _target, _scratch, _luma;
    private ColorTransform _color = ColorTransform.Neutral;
    private bool _vector, _fusedGrain, _fusedLuma;
    private int _sharpen, _radius, _grain, _gx, _gy, _dx, _dy;

    public FrameConverter()
    {
        _helpers = new Thread[MaxWorkers - 1];
        for (int i = 0; i < _helpers.Length; i++)
        {
            _helpers[i] = new Thread(HelperLoop) { IsBackground = true, Name = $"Video convert {i + 1}", Priority = WorkerPriority };
            _helpers[i].Start();
        }
    }

    /// <summary>Fixed worker count for measurements (tools/convbench, VLC_REDESIGN_WORKERS); 0 picks by frame size.</summary>
    public int Workers { get; set; } =
        int.TryParse(Environment.GetEnvironmentVariable("VLC_REDESIGN_WORKERS"), out int w) && w is >= 1 and <= MaxWorkers ? w : 0;

    /// <summary>
    /// Workers for a frame: one for small pictures, two for SD/HD, four from about 1.5 MP and six there with effects
    /// (4K60 at 2x, maximum effects: p99 5.4 ms with six, 5.9 with five, 6.6-7.1 with four; tmp/validation/
    /// workers-04-app). Never more than half the logical processors (rounded up), which leaves the decoder, audio and WPF room.
    /// </summary>
    public static int WorkersFor(FrameLayout l, bool effects)
    {
        long pixels = (long)l.Width * l.Height;
        int wanted = pixels >= 1_500_000 ? (effects ? 6 : 4) : pixels >= 400_000 || effects ? 2 : 1;
        return Math.Clamp((Environment.ProcessorCount + 1) / 2, 1, wanted);
    }

    /// <summary>The fast path: AVX2 where available, 128-bit vectors elsewhere, grain folded into the conversion when it is the only effect.</summary>
    public void Run(FrameLayout l, IntPtr decode, IntPtr output, IntPtr scratch, IntPtr luma, ColorTransform color,
        FrameEffects fx, uint seed)
    {
        Prepare(l, decode, color, fx, seed, Avx2.IsSupported, !Avx2.IsSupported && Vector128.IsHardwareAccelerated);
        int workers = Workers > 0 ? Workers : WorkersFor(l, !fx.IsNone || _dovi != null);
        // Deband and sharpen read neighbouring pixels, so they need the whole converted frame first.
        bool neighbours = _sharpen > 0 || _radius > 0;
        _fusedGrain = !neighbours && _grain > 0;
        // Sharpen's luma is taken from each row as it is converted, while the row is still in cache.
        _fusedLuma = _sharpen > 0;
        _luma = (byte*)luma;
        long t0 = Stopwatch.GetTimestamp();
        _target = (byte*)(neighbours ? scratch : output);
        Dispatch(Phase.Convert, workers);
        _fusedLuma = false;
        long t1 = Stopwatch.GetTimestamp();
        Diagnostics.Time(Stage.Convert, t1 - t0);
        if (!neighbours) return;
        _scratch = (byte*)scratch;
        _target = (byte*)output;
        Dispatch(Phase.Effects, workers);
        Diagnostics.Time(Stage.Effects, Stopwatch.GetTimestamp() - t1);
    }

    /// <summary>The scalar reference: one thread, no vectors, effects as a separate pass.</summary>
    public void RunReference(FrameLayout l, IntPtr decode, IntPtr output, IntPtr scratch, IntPtr luma, ColorTransform color,
        FrameEffects fx, uint seed)
    {
        Prepare(l, decode, color, fx, seed, vector: false, narrow: false);
        _fusedGrain = _fusedLuma = false;
        _target = (byte*)(fx.IsNone ? output : scratch);
        Dispatch(Phase.Convert, 1);
        if (fx.IsNone) return;
        _scratch = (byte*)scratch;
        _luma = (byte*)luma;
        _target = (byte*)output;
        if (_sharpen > 0) Dispatch(Phase.Luma, 1);
        Dispatch(Phase.Effects, 1);
    }

    private void Prepare(FrameLayout l, IntPtr decode, ColorTransform color, FrameEffects fx, uint seed, bool vector, bool narrow)
    {
        _l = l;
        _decode = (byte*)decode;
        _color = color;
        _dovi = Dovi == null ? null : DoviTables.For(Dovi, color, _dovi);
        _vector = vector;
        _narrow = narrow;
        _sharpen = (int)Math.Round(fx.Sharpen * 256);
        // Banding radius is in source pixels; the effect runs at output size.
        _radius = fx.BandingRadius >= 1 ? Math.Max(1, (int)Math.Round(fx.BandingRadius * l.Width / Math.Max(1, l.SourceWidth))) : 0;
        _grain = (int)Math.Round(6 * Math.Sqrt(fx.Grain) * 2);   // noise amplitude in 1/128 units of the table
        // The noise table moves by a random offset every frame, so the grain is never the same twice.
        uint s = Hash(seed * 2654435761u);
        _gx = (int)(s & NoiseMask);
        _gy = (int)((s >> 9) & NoiseMask);
        _dx = (int)((s >> 18) & NoiseMask);
        _dy = _gy ^ 0x155;
    }

    // ---- worker pool ----

    /// <summary>
    /// Priority of the converter thread and its helpers. Above normal, so a frame's bands aren't held up behind other
    /// normal-priority work (4K60 at 2x, maximum effects: p99 6.5-6.7 ms and worst 8-13 ms, against 6.7-8.1 and 10-25
    /// at normal; tmp/validation/prio-04). Audio keeps its own higher priority. VLC_REDESIGN_CONVERT_PRIORITY overrides
    /// it for measurements.
    /// </summary>
    internal static readonly ThreadPriority WorkerPriority =
        Enum.TryParse(Environment.GetEnvironmentVariable("VLC_REDESIGN_CONVERT_PRIORITY"), true, out ThreadPriority p) ? p : ThreadPriority.AboveNormal;

    // Bands handed out per worker. More, smaller bands let the others take over the rest of a frame when one worker is
    // preempted (the decoder runs alongside). VLC_REDESIGN_BANDS overrides it for measurements.
    private static readonly int BandsPerWorker =
        int.TryParse(Environment.GetEnvironmentVariable("VLC_REDESIGN_BANDS"), out int bands) && bands is >= 1 and <= 64 ? bands : 3;

    private void Dispatch(Phase phase, int workers)
    {
        _phase = phase;
        workers = Math.Clamp(workers, 1, _helpers.Length + 1);
        // A few bands per worker, so one slow band doesn't hold the frame up.
        _bandCount = Math.Max(1, Math.Min(_l.Height, workers * BandsPerWorker));
        _nextBand = 0;
        _error = null;
        int helpers = Math.Min(workers - 1, _bandCount - 1);
        if (helpers > 0)
        {
            _done.Reset(helpers);
            _go.Release(helpers);
        }
        Work();
        if (helpers > 0) _done.Wait();
        if (_error is { } error) throw new InvalidOperationException("Frame conversion failed", error);
    }

    private void Work()
    {
        try
        {
            int band, height = _phase == Phase.Pack ? _l.SourceHeight : _l.Height;
            while ((band = Interlocked.Increment(ref _nextBand) - 1) < _bandCount)
            {
                int first = (int)((long)height * band / _bandCount), last = (int)((long)height * (band + 1) / _bandCount);
                switch (_phase)
                {
                    case Phase.Convert: ConvertRows(first, last); break;
                    case Phase.Luma: LumaRows(first, last); break;
                    case Phase.Pack: PackRows(first, last); break;
                    default: EffectRows(first, last); break;
                }
            }
        }
        catch (Exception ex)
        {
            _error = ex;
        }
    }

    private void HelperLoop()
    {
        while (true)
        {
            _go.Wait();
            if (_stop) return;
            Work();
            _done.Signal();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _go.Release(_helpers.Length);
        foreach (var t in _helpers) t.Join(1000);
    }

    // ---- conversion ----

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ConvertRows(int first, int last)
    {
        if (_dovi is { } dovi)
        {
            ConvertRowsDovi(dovi, first, last);
            return;
        }
        var l = _l;
        int pitch = l.DecodePitch, outPitch = l.Pitch, dw = l.Width;
        byte* yPlane = _decode, uvPlane = _decode + l.UvOffset;
        var color = _color;
        bool exact = l.Exact, adjust = !color.IsNeutral, vector = _vector, narrow = _narrow, twoToOne = l.TwoToOne;
        int chromaA = color.ChromaA, chromaB = color.ChromaB;
        var m = color.Matrix;
        int black = m.Black, gain = m.Gain, ub = m.UB, ug = m.UG, vg = m.VG, vr = m.VR;
        var k = new MatrixVectors(m);
        var k128 = new MatrixVectors128(m);
        int* table = color.LumaTable;
        int[] rows = l.Rows;
        int chromaRows = Math.Max(1, l.SourceHeight >> 1), lastPair = Math.Max(0, dw - 2);
        // Slack past the end, as the decode buffers have.
        bool deep = l.Deep;
        int stride = (l.SourceWidth + 127) & ~63;
        fixed (byte* rowsOfEight = deep ? DeepBuffer(stride) : null)
        fixed (int* columns = l.Columns)
        {
            var eight = deep ? new DeepRows(l, _decode, rowsOfEight, stride, vector || narrow) : default;
            for (int y = first; y < last; y++)
            {
                int sy = rows[y];
                byte* y0 = deep ? eight.Luma(sy, 0) : yPlane + (nint)sy * pitch;
                byte* y1 = exact ? y0 : deep ? eight.Luma(sy + 1, 1) : y0 + pitch;
                byte* uv = deep ? eight.Chroma(sy >> 1) : uvPlane + (nint)(sy >> 1) * pitch;
                // Full size: the colour samples (one per 2x2 block) are interpolated rather than repeated. Across,
                // a sample sits on the even column and the odd column takes the mean of its two neighbours; down,
                // it sits between two rows, so each row takes 3/4 of its own sample row and 1/4 of the next one over.
                byte* uvB = uv;
                if (exact)
                {
                    int other = (sy & 1) == 0 ? Math.Max((sy >> 1) - 1, 0) : Math.Min((sy >> 1) + 1, chromaRows - 1);
                    uvB = deep ? eight.Chroma(other) : uvPlane + (nint)other * pitch;
                }
                byte* o = _target + (nint)y * outPitch;
                int x = narrow
                        ? exact ? ConvertRowExact128(y0, uv, uvB, o, dw, table, chromaA, chromaB, adjust, in k128)
                        : twoToOne ? ConvertRowTwoToOne128(y0, y1, uv, o, dw, table, chromaA, chromaB, adjust, in k128)
                        : ConvertRowGather128(y0, y1, uv, o, columns, dw, table, chromaA, chromaB, adjust, in k128)
                    : !vector ? 0
                    : exact ? ConvertRowExact(y0, uv, uvB, o, dw, table, chromaA, chromaB, adjust, in k)
                    : twoToOne ? ConvertRowTwoToOne(y0, y1, uv, o, dw, table, chromaA, chromaB, adjust, in k)
                    : ConvertRowGather(y0, y1, uv, o, columns, dw, table, chromaA, chromaB, adjust, in k);
                for (; x < dw; x++)
                {
                    int sx = columns[x];
                    int luma, u, v;
                    if (exact)
                    {
                        luma = y0[x];
                        // Sums at four times scale, the same steps as the vector row.
                        int u0 = 3 * uv[sx] + uvB[sx], v0 = 3 * uv[sx + 1] + uvB[sx + 1];
                        if ((x & 1) == 0)
                        {
                            u = ((u0 + 2) >> 2) - 128;
                            v = ((v0 + 2) >> 2) - 128;
                        }
                        else
                        {
                            int nx = Math.Min(sx + 2, lastPair);
                            u = ((u0 + 3 * uv[nx] + uvB[nx] + 4) >> 3) - 128;
                            v = ((v0 + 3 * uv[nx + 1] + uvB[nx + 1] + 4) >> 3) - 128;
                        }
                    }
                    else
                    {
                        luma = (y0[sx] + y0[sx + 1] + y1[sx] + y1[sx + 1] + 2) >> 2;
                        u = uv[sx] - 128;
                        v = uv[sx + 1] - 128;
                    }
                    if (adjust)
                    {
                        luma = table[luma];
                        // Hue and saturation: rotate and scale the chroma vector (u, v) in 1/256 units.
                        int nu = (chromaA * u - chromaB * v) >> 8;
                        v = Math.Clamp((chromaB * u + chromaA * v) >> 8, -128, 127);
                        u = Math.Clamp(nu, -128, 127);
                    }
                    int c = gain * (luma - black) + 128;
                    o[x * 4] = Clamp((c + ub * u) >> 8);
                    o[x * 4 + 1] = Clamp((c - ug * u - vg * v) >> 8);
                    o[x * 4 + 2] = Clamp((c + vr * v) >> 8);
                    o[x * 4 + 3] = 255;
                }
                if (_fusedGrain) GrainRow(o, y);
                if (_fusedLuma) LumaRow(o, y);
            }
        }
    }

    // 2:1 downscale (4K to 1080p): 16 output pixels per step from contiguous loads. Each luma sample is the average of
    // a 2x2 block and the chroma pair beside it is taken as is, the same arithmetic as the scalar loop.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ConvertRowTwoToOne(byte* y0, byte* y1, byte* uv, byte* o, int dw, int* table,
        int chromaA, int chromaB, bool adjust, in MatrixVectors k)
    {
        var ones = Vector256.Create((sbyte)1);
        var two = Vector256.Create((short)2);
        var offset = Vector256.Create((short)128);
        int x = 0;
        for (; x + 16 <= dw; x += 16)
        {
            // 32 source bytes per row make 16 pair sums; add the two rows, round and divide by four.
            var luma = (Avx2.MultiplyAddAdjacent(Vector256.Load(y0 + 2 * x), ones)
                + Avx2.MultiplyAddAdjacent(Vector256.Load(y1 + 2 * x), ones) + two) >> 2;
            // One U,V pair per output pixel: U in the even bytes, V in the odd ones.
            var chroma = Vector256.Load(uv + 2 * x).AsUInt16();
            var cu = (chroma & Vector256.Create((ushort)0xFF)).AsInt16() - offset;
            var cv = (chroma >> 8).AsInt16() - offset;

            var (lumaLo, lumaHi) = Vector256.Widen(luma);
            if (adjust)
            {
                lumaLo = Avx2.GatherVector256(table, lumaLo, 4);
                lumaHi = Avx2.GatherVector256(table, lumaHi, 4);
            }
            var (uLo, uHi) = Vector256.Widen(cu);
            var (vLo, vHi) = Vector256.Widen(cv);
            Vector256.Store(YuvToBgra(lumaLo, uLo, vLo, chromaA, chromaB, adjust, in k), (int*)(o + 4 * x));
            Vector256.Store(YuvToBgra(lumaHi, uHi, vHi, chromaA, chromaB, adjust, in k), (int*)(o + 4 * x + 32));
        }
        return x;
    }

    // Full size (1:1): 16 output pixels per step from contiguous loads, the colour samples interpolated across and
    // down. uvA is the pixel row's own sample row and uvB the next one over (see ConvertRows). The last columns are
    // left to the scalar loop, which keeps the right-hand neighbour inside the picture.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ConvertRowExact(byte* y0, byte* uvA, byte* uvB, byte* o, int dw, int* table,
        int chromaA, int chromaB, bool adjust, in MatrixVectors k)
    {
        var three = Vector256.Create((short)3);
        var two = Vector256.Create((short)2);
        var four = Vector256.Create((short)4);
        var low = Vector256.Create(0xFFFF);
        var offset = Vector256.Create(128);
        int x = 0;
        for (; x + 18 <= dw; x += 16)
        {
            // Eight U,V pairs as 16-bit lanes, down first: 3 x own row + the other row, at four times scale.
            var here = Avx2.ConvertToVector256Int16(uvA + x) * three + Avx2.ConvertToVector256Int16(uvB + x);
            var next = Avx2.ConvertToVector256Int16(uvA + x + 2) * three + Avx2.ConvertToVector256Int16(uvB + x + 2);
            // Across: even columns take their own pair, odd columns the mean of it and the next pair.
            var even = ((here + two) >> 2).AsInt32();
            var odd = ((here + next + four) >> 3).AsInt32();
            // Interleave the pairs (each a 32-bit lane: U low, V high) into pixel order.
            var lo = Avx2.UnpackLow(even, odd);
            var hi = Avx2.UnpackHigh(even, odd);
            var first = Avx2.Permute2x128(lo, hi, 0x20);
            var second = Avx2.Permute2x128(lo, hi, 0x31);

            var lumaA = Avx2.ConvertToVector256Int32(y0 + x);
            var lumaB = Avx2.ConvertToVector256Int32(y0 + x + 8);
            if (adjust)
            {
                lumaA = Avx2.GatherVector256(table, lumaA, 4);
                lumaB = Avx2.GatherVector256(table, lumaB, 4);
            }
            Avx.Store((int*)(o + 4 * x), YuvToBgra(lumaA, (first & low) - offset, (first >>> 16) - offset, chromaA, chromaB, adjust, in k));
            Avx.Store((int*)(o + 4 * x + 32), YuvToBgra(lumaB, (second & low) - offset, (second >>> 16) - offset, chromaA, chromaB, adjust, in k));
        }
        return x;
    }

    // Scaled down (4:1 for 8K, padded 4K, odd sizes): 8 output pixels per step, the source samples gathered by
    // column. A 32-bit gather at a column picks up its pair (sx, sx + 1); the decode buffers carry slack for the
    // last column's over-read.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ConvertRowGather(byte* y0, byte* y1, byte* uv, byte* o, int* columns, int dw,
        int* table, int chromaA, int chromaB, bool adjust, in MatrixVectors k)
    {
        var mask = Vector256.Create(0xFF);
        var offset = Vector256.Create(128);
        var two = Vector256.Create(2);
        int x = 0;
        for (; x + 8 <= dw; x += 8)
        {
            var index = Avx.LoadVector256(columns + x);
            var a = Avx2.GatherVector256((int*)y0, index, 1);
            var b = Avx2.GatherVector256((int*)y1, index, 1);
            var luma = ((a & mask) + ((a >> 8) & mask) + (b & mask) + ((b >> 8) & mask) + two) >> 2;
            if (adjust) luma = Avx2.GatherVector256(table, luma, 4);
            var c = Avx2.GatherVector256((int*)uv, index, 1);
            var u = (c & mask) - offset;
            var v = ((c >> 8) & mask) - offset;
            Avx.Store((int*)(o + 4 * x), YuvToBgra(luma, u, v, chromaA, chromaB, adjust, in k));
        }
        return x;
    }

    // Eight pixels: the scalar integer steps on 32-bit lanes, packed as BGRA (little-endian int: B, G, R, A).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> YuvToBgra(Vector256<int> luma, Vector256<int> u, Vector256<int> v, int chromaA, int chromaB,
        bool adjust, in MatrixVectors k)
    {
        if (adjust)
        {
            var a = Vector256.Create(chromaA);
            var b = Vector256.Create(chromaB);
            var nu = (a * u - b * v) >> 8;
            var nv = (b * u + a * v) >> 8;
            u = Vector256.Min(Vector256.Max(nu, Vector256.Create(-128)), Vector256.Create(127));
            v = Vector256.Min(Vector256.Max(nv, Vector256.Create(-128)), Vector256.Create(127));
        }
        var c = (luma - k.Black) * k.Gain + Vector256.Create(128);
        var blue = Clamp255((c + u * k.UB) >> 8);
        var green = Clamp255((c - u * k.UG - v * k.VG) >> 8);
        var red = Clamp255((c + v * k.VR) >> 8);
        return blue | (green << 8) | (red << 16) | Vector256.Create(unchecked((int)0xFF000000));
    }

    // A matrix's integers spread over eight lanes, made once per band of rows.
    private readonly struct MatrixVectors(YuvMatrix m)
    {
        public readonly Vector256<int> Black = Vector256.Create(m.Black), Gain = Vector256.Create(m.Gain),
            UB = Vector256.Create(m.UB), UG = Vector256.Create(m.UG), VG = Vector256.Create(m.VG), VR = Vector256.Create(m.VR);
    }

    // ---- effects ----

    // Grain alone, added to a row just converted (still in cache). Same as the separate pass: the converted bytes are
    // already clipped, then the noise is added and clipped again.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void GrainRow(byte* o, int y)
    {
        int width = _l.Width, grain = _grain, gx = _gx;
        sbyte* grainRow = NoiseTable + ((y + _gy) & NoiseMask) * NoiseStride;
        int x = 0;
        if (_vector)
        {
            var g = Vector256.Create(grain);
            for (; x + 8 <= width; x += 8)
            {
                var delta = (g * Avx2.ConvertToVector256Int32(grainRow + ((x + gx) & NoiseMask))) >> 8;
                Avx.Store((int*)(o + 4 * x), AddClamp(Avx.LoadVector256((int*)(o + 4 * x)), delta));
            }
        }
        else if (_narrow) x = GrainRow128(o, grainRow, width, grain, gx);
        for (; x < width; x++)
        {
            int delta = (grain * grainRow[(x + gx) & NoiseMask]) >> 8;
            byte* p = o + x * 4;
            p[0] = Clamp(p[0] + delta);
            p[1] = Clamp(p[1] + delta);
            p[2] = Clamp(p[2] + delta);
            p[3] = 255;
        }
    }

    // Sharpen reads each pixel's luma nine times, so it is worked out once per pixel first.
    private void LumaRows(int first, int last)
    {
        for (int y = first; y < last; y++) LumaRow(_scratch + (nint)y * _l.Pitch, y);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void LumaRow(byte* row, int y)
    {
        int width = _l.Width;
        byte* lr = _luma + (nint)y * width;
        int x = 0;
        if (_vector)
            for (; x + 32 <= width; x += 32)
            {
                var a = Vector256.Narrow(Luma8(row + 4 * x).AsUInt32(), Luma8(row + 4 * x + 32).AsUInt32());
                var b = Vector256.Narrow(Luma8(row + 4 * x + 64).AsUInt32(), Luma8(row + 4 * x + 96).AsUInt32());
                Vector256.Store(Vector256.Narrow(a, b), lr + x);
            }
        else if (_narrow) x = LumaRow128(row, lr, width);
        for (; x < width; x++)
        {
            byte* p = row + x * 4;
            lr[x] = (byte)((p[0] * 29 + p[1] * 150 + p[2] * 77) >> 8);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Luma8(byte* p)
    {
        var v = Avx.LoadVector256((int*)p);
        var m = Vector256.Create(0xFF);
        return ((v & m) * Vector256.Create(29) + ((v >> 8) & m) * Vector256.Create(150) + ((v >> 16) & m) * Vector256.Create(77)) >> 8;
    }

    /// <summary>
    /// The effects pass, from the converted frame into the output, in the order deband, sharpen, grain: banding removal
    /// replaces a pixel in a smooth area with the average of four samples a radius away (the samples straddle the
    /// steps, so the average fills them in); sharpen is VLC's, pixel + sigma times (8 x pixel - the 8 around it), on
    /// luma so colours don't fringe; grain adds fresh noise every frame.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void EffectRows(int first, int last)
    {
        int width = _l.Width, height = _l.Height, pitch = _l.Pitch;
        for (int y = first; y < last; y++)
        {
            byte* row = _scratch + (nint)y * pitch, o = _target + (nint)y * pitch;
            byte* lu = null, lc = null, ld = null;
            if (_sharpen > 0)
            {
                lu = _luma + (nint)Math.Max(0, y - 1) * width;
                lc = _luma + (nint)y * width;
                ld = _luma + (nint)Math.Min(height - 1, y + 1) * width;
            }
            sbyte* grainRow = NoiseTable + ((y + _gy) & NoiseMask) * NoiseStride;
            sbyte* distRow = NoiseTable + ((y + _dy) & NoiseMask) * NoiseStride;
            int x = 0;
            if ((_vector || _narrow) && width >= 24)
            {
                // The first and last pixels (whose sharpen neighbours fall outside the row) are done one at a time.
                EffectPixel(row, o, lu, lc, ld, grainRow, distRow, 0, y);
                x = _narrow ? EffectsVector128(row, o, lu, lc, ld, grainRow, distRow, 1, width - 1, y)
                    : EffectsVector(row, o, lu, lc, ld, grainRow, distRow, 1, width - 1, y);
            }
            for (; x < width; x++) EffectPixel(row, o, lu, lc, ld, grainRow, distRow, x, y);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EffectPixel(byte* row, byte* o, byte* lu, byte* lc, byte* ld, sbyte* grainRow, sbyte* distRow, int x, int y)
    {
        int width = _l.Width, height = _l.Height, pitch = _l.Pitch, radius = _radius;
        byte* p = row + x * 4;
        int b = p[0], g = p[1], r = p[2];
        if (radius > 0)
        {
            int d = DebandDistance(distRow, x, radius);
            int x0 = Math.Max(0, x - d) * 4, x1 = Math.Min(width - 1, x + d) * 4;
            byte* above = _scratch + (nint)Math.Max(0, y - d) * pitch, below = _scratch + (nint)Math.Min(height - 1, y + d) * pitch;
            byte* s0 = above + x0, s1 = above + x1, s2 = below + x0, s3 = below + x1;
            if (Near(p, s0) && Near(p, s1) && Near(p, s2) && Near(p, s3))
            {
                b = (s0[0] + s1[0] + s2[0] + s3[0] + 2) >> 2;
                g = (s0[1] + s1[1] + s2[1] + s3[1] + 2) >> 2;
                r = (s0[2] + s1[2] + s2[2] + s3[2] + 2) >> 2;
            }
        }
        int delta = 0;
        if (_sharpen > 0)
        {
            int xl = x > 0 ? x - 1 : 0, xr = x < width - 1 ? x + 1 : x;
            int around = lu[xl] + lu[x] + lu[xr] + lc[xl] + lc[xr] + ld[xl] + ld[x] + ld[xr];
            delta = _sharpen * (8 * lc[x] - around);
        }
        if (_grain > 0) delta += _grain * grainRow[(x + _gx) & NoiseMask];
        delta >>= 8;
        byte* q = o + x * 4;
        q[0] = Clamp(b + delta);
        q[1] = Clamp(g + delta);
        q[2] = Clamp(r + delta);
        q[3] = 255;
    }

    // Eight pixels at a time over [x, end); the scalar arithmetic on 32-bit lanes (2040 x 256 does not fit 16 bits).
    // Each lane has its own deband distance, so the four samples are gathered. Returns the first pixel not done.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int EffectsVector(byte* row, byte* o, byte* lu, byte* lc, byte* ld, sbyte* grainRow, sbyte* distRow,
        int x, int end, int y)
    {
        int width = _l.Width, height = _l.Height, pitch = _l.Pitch, radius = _radius, sharpen = _sharpen, grain = _grain;
        int gx = _gx, dx = _dx;
        byte* src = _scratch;
        var lanes = Vector256.Create(0, 1, 2, 3, 4, 5, 6, 7);
        var maxX = Vector256.Create(width - 1);
        var maxY = Vector256.Create(height - 1);
        var yv = Vector256.Create(y);
        var pitchV = Vector256.Create(pitch);
        var radiusV = Vector256.Create(radius);
        var sharpenV = Vector256.Create(sharpen);
        var grainV = Vector256.Create(grain);
        for (; x + 8 <= end; x += 8)
        {
            var p = Avx.LoadVector256((int*)(row + 4 * x));
            var q = p;
            if (radius > 0)
            {
                // Same as DebandDistance, lane by lane: 1 + (noise byte x radius) >> 8.
                var dv = Vector256<int>.One + ((Avx2.ConvertToVector256Int32((byte*)distRow + ((x + dx) & NoiseMask)) * radiusV) >> 8);
                var xv = Vector256.Create(x) + lanes;
                var x0 = Vector256.Max(xv - dv, Vector256<int>.Zero) << 2;
                var x1 = Vector256.Min(xv + dv, maxX) << 2;
                var above = Vector256.Max(yv - dv, Vector256<int>.Zero) * pitchV;
                var below = Vector256.Min(yv + dv, maxY) * pitchV;
                var s0 = Avx2.GatherVector256((int*)src, above + x0, 1);
                var s1 = Avx2.GatherVector256((int*)src, above + x1, 1);
                var s2 = Avx2.GatherVector256((int*)src, below + x0, 1);
                var s3 = Avx2.GatherVector256((int*)src, below + x1, 1);
                var near = Near(p, s0) & Near(p, s1) & Near(p, s2) & Near(p, s3);
                q = Avx2.BlendVariable(p.AsByte(), Average4(s0, s1, s2, s3).AsByte(), near.AsByte()).AsInt32();
            }
            var delta = Vector256<int>.Zero;
            if (sharpen > 0)
            {
                var around = L(lu + x - 1) + L(lu + x) + L(lu + x + 1) + L(lc + x - 1) + L(lc + x + 1)
                    + L(ld + x - 1) + L(ld + x) + L(ld + x + 1);
                delta = sharpenV * ((L(lc + x) << 3) - around);
            }
            if (grain > 0) delta += grainV * Avx2.ConvertToVector256Int32(grainRow + ((x + gx) & NoiseMask));
            Avx.Store((int*)(o + 4 * x), AddClamp(q, delta >> 8));
        }
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> L(byte* p) => Avx2.ConvertToVector256Int32(p);

    // Deband sample distance, 1..radius + 1, random for every pixel so the samples don't form a pattern of their own.
    // (One distance per 8-pixel block was faster but drew visible dashes along the steps of a gradient.)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int DebandDistance(sbyte* distRow, int x, int radius) =>
        1 + (((byte)distRow[(x + _dx) & NoiseMask] * radius) >> 8);

    // All lanes set where B, G and R each differ by at most 3.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Near(Vector256<int> a, Vector256<int> b)
    {
        var ab = a.AsByte();
        var bb = b.AsByte();
        var over = Avx2.SubtractSaturate(Avx2.SubtractSaturate(ab, bb) | Avx2.SubtractSaturate(bb, ab), Vector256.Create((byte)3));
        return Vector256.Equals(over.AsInt32() & Vector256.Create(0x00FFFFFF), Vector256<int>.Zero);
    }

    // (s0 + s1 + s2 + s3 + 2) >> 2 per byte, in 16-bit lanes so nothing is lost.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Average4(Vector256<int> s0, Vector256<int> s1, Vector256<int> s2, Vector256<int> s3)
    {
        var z = Vector256<byte>.Zero;
        var two = Vector256.Create((ushort)2);
        var lo = Avx2.UnpackLow(s0.AsByte(), z).AsUInt16() + Avx2.UnpackLow(s1.AsByte(), z).AsUInt16()
            + Avx2.UnpackLow(s2.AsByte(), z).AsUInt16() + Avx2.UnpackLow(s3.AsByte(), z).AsUInt16() + two;
        var hi = Avx2.UnpackHigh(s0.AsByte(), z).AsUInt16() + Avx2.UnpackHigh(s1.AsByte(), z).AsUInt16()
            + Avx2.UnpackHigh(s2.AsByte(), z).AsUInt16() + Avx2.UnpackHigh(s3.AsByte(), z).AsUInt16() + two;
        return Avx2.PackUnsignedSaturate((lo >> 2).AsInt16(), (hi >> 2).AsInt16()).AsInt32();
    }

    // Adds a per-pixel delta to B, G and R with clipping; alpha opaque.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> AddClamp(Vector256<int> p, Vector256<int> delta)
    {
        var m = Vector256.Create(0xFF);
        var b = Clamp255((p & m) + delta);
        var g = Clamp255(((p >> 8) & m) + delta);
        var r = Clamp255(((p >> 16) & m) + delta);
        return b | (g << 8) | (r << 16) | Vector256.Create(unchecked((int)0xFF000000));
    }

    // Within the banding threshold: a step in a gradient, not an edge.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Near(byte* a, byte* b) =>
        Math.Abs(a[0] - b[0]) <= 3 && Math.Abs(a[1] - b[1]) <= 3 && Math.Abs(a[2] - b[2]) <= 3;

    // Triangular noise (the sum of two uniforms, close enough to Gaussian) in -127..127, tiled over the frame. Each
    // row carries a copy of its start past the end, so eight entries from any column can be loaded at once.
    private const int NoiseSize = 512, NoiseMask = NoiseSize - 1, NoiseStride = NoiseSize + 32;
    private static readonly sbyte* NoiseTable = MakeNoise();

    private static sbyte* MakeNoise()
    {
        var table = (sbyte*)NativeMemory.Alloc(NoiseStride * NoiseSize);
        var random = new Random(1);
        for (int y = 0; y < NoiseSize; y++)
        {
            sbyte* row = table + y * NoiseStride;
            for (int x = 0; x < NoiseSize; x++) row[x] = (sbyte)((random.Next(256) + random.Next(256) - 255) / 2);
            for (int x = NoiseSize; x < NoiseStride; x++) row[x] = row[x - NoiseSize];
        }
        return table;
    }

    private static uint Hash(uint x)
    {
        x ^= x >> 16; x *= 0x7FEB352Du;
        x ^= x >> 15; x *= 0x846CA68Bu;
        return x ^ (x >> 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Clamp255(Vector256<int> x) =>
        Vector256.Min(Vector256.Max(x, Vector256<int>.Zero), Vector256.Create(255));

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}

/// <summary>
/// Luma and chroma to RGB in 1/256 units: R = (Gain x (Y - Black) + VR x V + 128) >> 8, G the same less UG x U and
/// VG x V, B with UB x U, where U and V are the chroma samples less 128. Which one a stream needs is in its headers:
/// BT.601 for standard definition, BT.709 for high definition, each with luma on 16..235 or on the full 0..255.
/// </summary>
internal sealed record YuvMatrix(int Black, int Gain, int UB, int UG, int VG, int VR, bool FullRange)
{
    public static readonly YuvMatrix Bt709 = new(16, 298, 541, 55, 136, 459, false);
    public static readonly YuvMatrix Bt601 = new(16, 298, 516, 100, 208, 409, false);
    public static readonly YuvMatrix Bt709Full = new(0, 256, 475, 48, 120, 403, true);
    public static readonly YuvMatrix Bt601Full = new(0, 256, 454, 88, 183, 359, true);
    public static readonly YuvMatrix Bt2020 = new(16, 298, 548, 48, 167, 430, false);
    public static readonly YuvMatrix Bt2020Full = new(0, 256, 482, 42, 146, 377, true);

    /// <summary>
    /// The matrix for a stream. One that does not say is BT.601 at standard definition and BT.709 above it, limited
    /// range: what encoders write when they leave the description out.
    /// </summary>
    public static YuvMatrix For(Services.VideoColorInfo? info, int width, int height)
    {
        var standard = info?.Standard ?? Services.YuvStandard.Unknown;
        if (standard == Services.YuvStandard.Unknown)
            standard = width < 1280 && height <= 576 ? Services.YuvStandard.Bt601 : Services.YuvStandard.Bt709;
        bool full = info?.FullRange ?? false;
        return standard switch
        {
            Services.YuvStandard.Bt601 => full ? Bt601Full : Bt601,
            Services.YuvStandard.Bt2020 => full ? Bt2020Full : Bt2020,
            _ => full ? Bt709Full : Bt709,
        };
    }
}

/// <summary>Sharpen (0..1), banding removal radius in source pixels (0 = off, up to 28) and film grain (0..10).</summary>
internal sealed class FrameEffects(double sharpen, double bandingRadius, double grain)
{
    public static readonly FrameEffects None = new(0, 0, 0);
    // Above 1 the sharpen amplifies grain and compression noise more than detail, so it is capped there.
    public double Sharpen { get; } = sharpen > 0.01 ? Math.Min(sharpen, 1) : 0;
    public double BandingRadius { get; } = bandingRadius >= 1 ? Math.Min(bandingRadius, 28) : 0;
    public double Grain { get; } = grain > 0.01 ? Math.Min(grain, 10) : 0;
    public bool IsNone => Sharpen == 0 && BandingRadius == 0 && Grain == 0;
}

/// <summary>
/// Brightness, contrast and gamma as a luma curve, and hue and saturation as a rotation of the chroma vector.
/// This is the YUV-domain approach libVLC's adjust filter takes, but applied here because that filter rejects
/// hardware-decoded frames. The per-pixel cost is one table lookup and a few integer multiplies.
/// </summary>
internal sealed unsafe class ColorTransform
{
    public static readonly ColorTransform Neutral = new(0, 1, 1, 1, 1);
    public const double MinGamma = VideoPrefs.MinGamma, MaxGamma = VideoPrefs.MaxGamma;

    private readonly int[] _curve = GC.AllocateArray<int>(256, pinned: true);

    public ColorTransform(double hue, double brightness, double contrast, double saturation, double gamma, YuvMatrix? matrix = null)
    {
        Matrix = matrix ??= YuvMatrix.Bt709;
        (Brightness, Contrast, Gamma) = (brightness, contrast, double.IsFinite(gamma) && gamma > 0 ? Math.Clamp(gamma, MinGamma, MaxGamma) : 1);
        // Where the stream's black sits and how far its white is above it.
        double black = matrix.FullRange ? 0 : 16, span = matrix.FullRange ? 255 : 219;
        // Gamma 0 would divide by zero (a black picture); anything not strictly positive is neutral.
        gamma = double.IsFinite(gamma) && gamma > 0 ? Math.Clamp(gamma, MinGamma, MaxGamma) : 1;
        IsNeutral = hue == 0 && brightness == 1 && contrast == 1 && saturation == 1 && gamma == 1;

        double rad = hue * Math.PI / 180;
        ChromaA = (int)Math.Round(256 * saturation * Math.Cos(rad));
        ChromaB = (int)Math.Round(256 * saturation * Math.Sin(rad));

        // Luma (16..235, or 0..255 for a full-range stream) through brightness, contrast and gamma.
        for (int y = 0; y < 256; y++)
        {
            double v = Math.Clamp((y - black) / span, 0, 1);
            v = Math.Clamp((v * brightness - 0.5) * contrast + 0.5, 0, 1);
            _curve[y] = (int)Math.Clamp(Math.Round(black + span * Math.Pow(v, 1 / gamma)), 0, 255);
        }
        LumaTable = (int*)Unsafe.AsPointer(ref _curve[0]);
    }

    public bool IsNeutral { get; }
    public double Brightness { get; }
    public double Contrast { get; }
    public double Gamma { get; }
    /// <summary>The stream's own luma and chroma to RGB matrix.</summary>
    public YuvMatrix Matrix { get; }
    public int ChromaA { get; }
    public int ChromaB { get; }
    /// <summary>The luma curve as 32-bit entries (pinned), so the vector paths can gather from it.</summary>
    public int* LumaTable { get; }
}
