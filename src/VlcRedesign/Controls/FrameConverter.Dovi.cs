using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

/// <summary>Everything one Dolby Vision mapping and one look need per pixel, as tables and matrices.</summary>
internal sealed unsafe class DoviTables
{
    public const int Steps = 4093;              // stored samples at four times ten bits: 0 to 4092
    public const int EotfSize = 16384, ToneSize = 4096, OutSize = 4096;
    /// <summary>The brightness, in nits, an ordinary picture's white stands for (ITU-R BT.2408).</summary>
    private const double White = 203;

    private const double M1 = 2610 / 16384.0, M2 = 2523 / 32.0, C1 = 3424 / 4096.0, C2 = 2413 / 128.0, C3 = 2392 / 128.0;

    /// <summary>PQ signal (0 to 1) to light (1 is 10000 nits).</summary>
    private static readonly float[] EotfData = Pinned(EotfSize, i => Eotf(i / (EotfSize - 1.0)));
    public static readonly float* EotfTable = Pointer(EotfData);

    private static readonly float[] DitherData = Pinned(64, i => (Bayer(i & 7, i >> 3) + 0.5) / 64);
    /// <summary>An 8 x 8 ordered pattern that hides the steps between the output's 256 levels.</summary>
    public static readonly float* Dither = Pointer(DitherData);

    private readonly DoviMapping _map;
    private readonly ColorTransform _color;
    private readonly float[]?[] _curves = new float[3][];
    private readonly float[] _tone, _out;

    public readonly float*[] Curve = new float*[3];     // per component, by stored sample; null: an MMR, see Mmr
    public readonly float[]?[] Mmr = new float[3][];    // constant, then seven per order; null with Curve null: piecewise, slow
    public readonly float[]?[] Poly = new float[3][];   // a curve of one piece over the whole range: computed, no table
    public readonly float[] Low = new float[3], High = new float[3];
    public readonly float* Tone, Out;
    public readonly float OffsetI, OffsetT, OffsetP, TurnA, TurnB;
    public readonly float[] ToCone = new float[9], ToWide = new float[9];

    /// <summary>BT.2020 to BT.709 primaries.</summary>
    public static readonly float[] ToNarrow = [1.660491f, -0.587641f, -0.072850f, -0.124550f, 1.132900f, -0.008349f, -0.018151f, -0.100579f, 1.118730f];

    /// <summary>The tables for a mapping and look, kept while neither changes.</summary>
    public static DoviTables For(DoviMapping map, ColorTransform color, DoviTables? last) =>
        last != null && ReferenceEquals(last._map, map) && ReferenceEquals(last._color, color) ? last : new DoviTables(map, color, last);

    private DoviTables(DoviMapping map, ColorTransform color, DoviTables? last)
    {
        _map = map;
        _color = color;
        for (int c = 0; c < 3; c++)
        {
            (Low[c], High[c]) = ((float)map.Pivots[c][0], (float)map.Pivots[c][^1]);
            if (map.Pieces[c] is [{ Mmr: false } single] && Low[c] <= 0 && High[c] >= 1)
                Poly[c] = [(float)single.Poly[0], (float)(single.Poly[1] / 4092), (float)(single.Poly[2] / 4092 / 4092)];
            else if (Array.TrueForAll(map.Pieces[c], p => !p.Mmr))
            {
                int k = c;
                // A curve of the component's own value: the same pieces as last time keep their table.
                _curves[c] = last != null && ReferenceEquals(last._map.Pieces[c], map.Pieces[c]) && last._curves[c] is { } kept ? kept
                    : Pinned(Steps + 3, i => map.Reshape(k, i / 4092.0, i / 4092.0, i / 4092.0));
                Curve[c] = Pointer(_curves[c]!);
            }
            else if (map.Pieces[c].Length == 1)
            {
                var p = map.Pieces[c][0];
                Mmr[c] = [(float)p.Constant, .. p.Coefficients.Select(v => (float)v)];
            }
        }
        (OffsetI, OffsetT, OffsetP) = ((float)map.Offset[0], (float)map.Offset[1], (float)map.Offset[2]);
        (TurnA, TurnB) = (color.ChromaA / 256f, color.ChromaB / 256f);
        for (int i = 0; i < 9; i++) ToCone[i] = (float)map.YccToRgb[i];

        // Cone responses to BT.2020 light: the file's matrix first, then the inverse of the Hunt-Pointer-Estevez one.
        double[] hpe =
        [
            3.06439676785562, -2.16596122671115, 0.101557414886904,
            -0.656131305402616, 1.78556941298341, -0.12943951030147,
            0.0173606335005385, -0.0472445315645399, 1.02988946997577,
        ];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                ToWide[r * 3 + c] = (float)(hpe[r * 3] * map.RgbToLms[c] + hpe[r * 3 + 1] * map.RgbToLms[3 + c] + hpe[r * 3 + 2] * map.RgbToLms[6 + c]);

        bool sameTone = last != null && last._map.MaxPq == map.MaxPq, sameLook = last != null && ReferenceEquals(last._color, color);
        _tone = sameTone ? last!._tone : ToneCurve(map.MaxPq);
        _out = sameLook ? last!._out : Pinned(OutSize, i =>
        {
            double v = i / (OutSize - 1.0);
            v *= v;
            double e = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            e = Math.Clamp((e * color.Brightness - 0.5) * color.Contrast + 0.5, 0, 1);
            return 255 * Math.Pow(e, 1 / color.Gamma);
        });
        Tone = Pointer(_tone);
        Out = Pointer(_out);
    }

    /// <summary>
    /// What to multiply a pixel's light by, from its strongest primary (fourth root, so the table is fine in the dark):
    /// unchanged up to a knee, then rolled off so the mastering display's peak lands on white (ITU-R BT.2390).
    /// </summary>
    private static float[] ToneCurve(double sourceMax)
    {
        double peak = Math.Max(Inverse(White / 10000), 0.01), source = Math.Max(sourceMax, peak);
        double max = peak / source, knee = 1.5 * max - 0.5;
        return Pinned(ToneSize, i =>
        {
            double light = Math.Pow(i / (ToneSize - 1.0), 4);
            if (light < 1e-9) return 10000 / White;
            double e = Math.Min(Inverse(light) / source, 1);
            if (e > knee && knee < 1)
            {
                double t = (e - knee) / (1 - knee), t2 = t * t, t3 = t2 * t;
                e = (2 * t3 - 3 * t2 + 1) * knee + (t3 - 2 * t2 + t) * (1 - knee) + (-2 * t3 + 3 * t2) * max;
            }
            return Eotf(e * source) * 10000 / White / light;
        });
    }

    private static double Eotf(double signal)
    {
        double p = Math.Pow(Math.Clamp(signal, 0, 1), 1 / M2);
        return Math.Pow(Math.Max(p - C1, 0) / (C2 - C3 * p), 1 / M1);
    }

    private static double Inverse(double light)
    {
        double p = Math.Pow(Math.Max(light, 0), M1);
        return Math.Pow((C1 + C2 * p) / (1 + C3 * p), M2);
    }

    private static int Bayer(int x, int y)
    {
        int v = 0;
        for (int bit = 0; bit < 3; bit++) v = v << 2 | ((x ^ y) >> bit & 1) << 1 | (y >> bit & 1);
        return v;
    }

    private static float[] Pinned(int size, Func<int, double> value)
    {
        var a = GC.AllocateUninitializedArray<float>(size, pinned: true);
        for (int i = 0; i < size; i++) a[i] = (float)value(i);
        return a;
    }

    private static float* Pointer(float[] pinned) => (float*)Unsafe.AsPointer(ref pinned[0]);

    /// <summary>A component in pieces of which some are MMRs (not seen in profile 5 files so far): one pixel at a time.</summary>
    public float Slow(int c, int x, int y, int z) => (float)_map.Reshape(c, x / 4092.0, y / 4092.0, z / 4092.0);
}

// Dolby Vision profile 5: the picture is stored as IPT (a lightness and two colour differences) in PQ steps, per-scene
// curves applied, and none of it is YUV. Each pixel goes through the file's curves and matrices to light, is rolled off
// to an ordinary screen's brightness, and leaves as sRGB. The vector and scalar paths do the same operations in the same
// order, so they agree bit for bit (VLC_REDESIGN_VERIFY).
internal sealed unsafe partial class FrameConverter
{
    /// <summary>The mapping of the next frame when it is Dolby Vision profile 5; null for ordinary video.</summary>
    public DoviMapping? Dovi { get; set; }

    private DoviTables? _dovi;
    [ThreadStatic] private static float[]? _rowBuffer;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void ConvertRowsDovi(DoviTables d, int first, int last)
    {
        var l = _l;
        int dw = l.Width, room = (dw + 15) & ~7;
        if (_rowBuffer == null || _rowBuffer.Length < room * 6) _rowBuffer = GC.AllocateUninitializedArray<float>(room * 6, pinned: true);
        float* buffer = (float*)Unsafe.AsPointer(ref _rowBuffer[0]);
        int* s0 = (int*)buffer, s1 = s0 + room, s2 = s1 + room;
        float* v0 = buffer + 3 * room, v1 = v0 + room, v2 = v1 + room;
        for (int y = first; y < last; y++)
        {
            if (l.Deep) Sample(new Sampler16(), y, s0, s1, s2);
            else Sample(new Sampler8(), y, s0, s1, s2);
            Reshape(d, 0, s0, s1, s2, v0, dw);
            Reshape(d, 1, s0, s1, s2, v1, dw);
            Reshape(d, 2, s0, s1, s2, v2, dw);
            byte* o = _target + (nint)y * l.Pitch;
            int x = _vector ? ColourVector(d, v0, v1, v2, (int*)o, dw, y)
                : _narrow ? ColourVector128(d, v0, v1, v2, (int*)o, dw, y) : 0;
            ColourScalar(d, v0, v1, v2, (int*)o, x, dw, y);
            if (_fusedGrain) GrainRow(o, y);
            if (_fusedLuma) LumaRow(o, y);
        }
    }

    // ---- stored samples, at four times the ten-bit scale ----

    private interface ISampler { static abstract int Size { get; } static abstract int At(byte* p); }
    private readonly struct Sampler16 : ISampler
    {
        public static int Size => 2;
        public static int At(byte* p) => *(ushort*)p >> 6;
    }
    private readonly struct Sampler8 : ISampler
    {
        public static int Size => 1;
        public static int At(byte* p) => *p << 2 | *p >> 6;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Sample<T>(T _, int y, int* s0, int* s1, int* s2) where T : struct, ISampler
    {
        var l = _l;
        int pitch = l.DecodePitch, dw = l.Width, sy = l.Rows[y], n = T.Size;
        byte* y0 = _decode + (nint)sy * pitch, uvPlane = _decode + l.UvOffset, uv = uvPlane + (nint)(sy >> 1) * pitch;
        fixed (int* columns = l.Columns)
            if (!l.Exact)
            {
                // Scaled down: the mean of a 2 x 2 block and the colour sample beside it, as for ordinary video.
                byte* y1 = y0 + pitch;
                int x = !l.Deep || !l.TwoToOne ? 0
                    : _vector ? SampleHalf((ushort*)y0, (ushort*)y1, (uint*)uv, s0, s1, s2, dw)
                    : _narrow ? SampleHalf128((ushort*)y0, (ushort*)y1, (uint*)uv, s0, s1, s2, dw) : 0;
                for (; x < dw; x++)
                {
                    int at = columns[x] * n;
                    s0[x] = T.At(y0 + at) + T.At(y0 + at + n) + T.At(y1 + at) + T.At(y1 + at + n);
                    s1[x] = T.At(uv + at) << 2;
                    s2[x] = T.At(uv + at + n) << 2;
                }
            }
            else
            {
                // Full size: colour interpolated between its samples, a quarter from the next row over.
                int chromaRows = Math.Max(1, l.SourceHeight >> 1), lastPair = Math.Max(0, dw - 2);
                byte* uvB = uvPlane + (nint)((sy & 1) == 0 ? Math.Max((sy >> 1) - 1, 0) : Math.Min((sy >> 1) + 1, chromaRows - 1)) * pitch;
                int x = !l.Deep ? 0
                    : _vector ? SampleFull((ushort*)y0, (uint*)uv, (uint*)uvB, s0, s1, s2, dw)
                    : _narrow ? SampleFull128((ushort*)y0, (uint*)uv, (uint*)uvB, s0, s1, s2, dw) : 0;
                for (; x < dw; x++)
                {
                    int at = (x & ~1) * n;
                    int u = 3 * T.At(uv + at) + T.At(uvB + at), v = 3 * T.At(uv + at + n) + T.At(uvB + at + n);
                    if ((x & 1) != 0)
                    {
                        int nx = Math.Min((x & ~1) + 2, lastPair) * n;
                        u = (u + 3 * T.At(uv + nx) + T.At(uvB + nx) + 1) >> 1;
                        v = (v + 3 * T.At(uv + nx + n) + T.At(uvB + nx + n) + 1) >> 1;
                    }
                    s0[x] = T.At(y0 + x * n) << 2;
                    s1[x] = u;
                    s2[x] = v;
                }
            }
    }

    // 4K to 1080p: the four luma samples of a block added up, its one colour pair as it is.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int SampleHalf(ushort* y0, ushort* y1, uint* uv, int* s0, int* s1, int* s2, int dw)
    {
        var ones = Vector256.Create((short)1);
        var low = Vector256.Create(0x3FFu);
        int x = 0;
        for (; x + 8 <= dw; x += 8)
        {
            var a = (Vector256.Load(y0 + 2 * x) >>> 6).AsInt16() + (Vector256.Load(y1 + 2 * x) >>> 6).AsInt16();
            Avx.Store(s0 + x, Avx2.MultiplyAddAdjacent(a, ones));
            var pair = Vector256.Load(uv + x);
            Avx.Store(s1 + x, (((pair >>> 6) & low) << 2).AsInt32());
            Avx.Store(s2 + x, (pair >>> 22 << 2).AsInt32());
        }
        return x;
    }

    // Full size: colour pairs picked for each pixel and its right-hand neighbour; for an even pixel both are its own.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int SampleFull(ushort* y0, uint* uvA, uint* uvB, int* s0, int* s1, int* s2, int dw)
    {
        var own = Vector256.Create(0, 0, 1, 1, 2, 2, 3, 3);
        var next = Vector256.Create(0, 1, 1, 2, 2, 3, 3, 4);
        var low = Vector256.Create(0x3FFu);
        var three = Vector256.Create(3);
        var one = Vector256.Create(1);
        int x = 0;
        for (; x + 18 <= dw; x += 8)
        {
            Avx.Store(s0 + x, Avx2.ConvertToVector256Int32(y0 + x) >>> 6 << 2);
            var a = Vector256.Load(uvA + x / 2);
            var b = Vector256.Load(uvB + x / 2);
            var u = ((a >>> 6) & low).AsInt32() * three + ((b >>> 6) & low).AsInt32();
            var v = (a >>> 22).AsInt32() * three + (b >>> 22).AsInt32();
            Avx.Store(s1 + x, (Avx2.PermuteVar8x32(u, own) + Avx2.PermuteVar8x32(u, next) + one) >> 1);
            Avx.Store(s2 + x, (Avx2.PermuteVar8x32(v, own) + Avx2.PermuteVar8x32(v, next) + one) >> 1);
        }
        return x;
    }

    // ---- the file's curves ----

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Reshape(DoviTables d, int c, int* s0, int* s1, int* s2, float* o, int dw)
    {
        int x = 0;
        int* own = c == 0 ? s0 : c == 1 ? s1 : s2;
        if (d.Poly[c] is { } q)
        {
            if (_vector)
                for (; x + 8 <= dw; x += 8)
                {
                    var s = Avx.ConvertToVector256Single(Avx.LoadVector256(own + x));
                    Avx.Store(o + x, Clip((Vector256.Create(q[2]) * s + Vector256.Create(q[1])) * s + Vector256.Create(q[0]), 0, 1));
                }
            else if (_narrow) x = ReshapePoly128(q[0], q[1], q[2], own, o, dw);
            for (; x < dw; x++) o[x] = Clip((q[2] * own[x] + q[1]) * own[x] + q[0], 0, 1);
            return;
        }
        if (d.Curve[c] is var curve && curve != null)
        {
            if (_vector)
                for (; x + 8 <= dw; x += 8) Avx.Store(o + x, Avx2.GatherVector256(curve, Avx.LoadVector256(own + x), 4));
            for (; x < dw; x++) o[x] = curve[own[x]];
            return;
        }
        if (d.Mmr[c] is not { } m)
        {
            for (; x < dw; x++) o[x] = d.Slow(c, s0[x], s1[x], s2[x]);
            return;
        }
        const float scale = 1 / 4092f;
        fixed (float* k = m, low = d.Low, high = d.High)
        {
            int terms = m.Length;
            if (_vector)
                for (; x + 8 <= dw; x += 8)
                {
                    var unit = Vector256.Create(scale);
                    var a = Clip(Avx.ConvertToVector256Single(Avx.LoadVector256(s0 + x)) * unit, low[0], high[0]);
                    var b = Clip(Avx.ConvertToVector256Single(Avx.LoadVector256(s1 + x)) * unit, low[1], high[1]);
                    var e = Clip(Avx.ConvertToVector256Single(Avx.LoadVector256(s2 + x)) * unit, low[2], high[2]);
                    Vector256<float> ab = a * b, ae = a * e, be = b * e, abe = ab * e;
                    Vector256<float> pa = a, pb = b, pe = e, pab = ab, pae = ae, pbe = be, pabe = abe;
                    var r = Vector256.Create(k[0]);
                    for (int t = 1; t < terms; t += 7)
                    {
                        r += pa * Vector256.Create(k[t]);
                        r += pb * Vector256.Create(k[t + 1]);
                        r += pe * Vector256.Create(k[t + 2]);
                        r += pab * Vector256.Create(k[t + 3]);
                        r += pae * Vector256.Create(k[t + 4]);
                        r += pbe * Vector256.Create(k[t + 5]);
                        r += pabe * Vector256.Create(k[t + 6]);
                        pa *= a; pb *= b; pe *= e; pab *= ab; pae *= ae; pbe *= be; pabe *= abe;
                    }
                    Avx.Store(o + x, Clip(r, 0, 1));
                }
            else if (_narrow) x = ReshapeMmr128(k, terms, low, high, scale, s0, s1, s2, o, dw);
            for (; x < dw; x++)
            {
                float a = Clip(s0[x] * scale, low[0], high[0]), b = Clip(s1[x] * scale, low[1], high[1]), e = Clip(s2[x] * scale, low[2], high[2]);
                float ab = a * b, ae = a * e, be = b * e, abe = ab * e;
                float pa = a, pb = b, pe = e, pab = ab, pae = ae, pbe = be, pabe = abe, r = k[0];
                for (int t = 1; t < terms; t += 7)
                {
                    r += pa * k[t];
                    r += pb * k[t + 1];
                    r += pe * k[t + 2];
                    r += pab * k[t + 3];
                    r += pae * k[t + 4];
                    r += pbe * k[t + 5];
                    r += pabe * k[t + 6];
                    pa *= a; pb *= b; pe *= e; pab *= ab; pae *= ae; pbe *= be; pabe *= abe;
                }
                o[x] = Clip(r, 0, 1);
            }
        }
    }

    // ---- IPT to light to sRGB ----

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ColourVector(DoviTables d, float* v0, float* v1, float* v2, int* o, int dw, int y)
    {
        var dither = Avx.LoadVector256(DoviTables.Dither + (y & 7) * 8);
        var alpha = Vector256.Create(unchecked((int)0xFF000000));
        var eotf = Vector256.Create(DoviTables.EotfSize - 1f);
        var tone = Vector256.Create(DoviTables.ToneSize - 1f);
        var level = Vector256.Create(DoviTables.OutSize - 1f);
        var half = Vector256.Create(0.5f);
        var top = Vector256.Create(255);
        Vector256<float> offsetI = Vector256.Create(d.OffsetI), offsetT = Vector256.Create(d.OffsetT), offsetP = Vector256.Create(d.OffsetP);
        Vector256<float> turnA = Vector256.Create(d.TurnA), turnB = Vector256.Create(d.TurnB);
        int x = 0;
        fixed (float* cone = d.ToCone, wide = d.ToWide, narrow = DoviTables.ToNarrow)
            for (; x + 8 <= dw; x += 8)
            {
                var i = Avx.LoadVector256(v0 + x) - offsetI;
                var t = Avx.LoadVector256(v1 + x) - offsetT;
                var p = Avx.LoadVector256(v2 + x) - offsetP;
                var turned = turnA * t - turnB * p;
                p = turnB * t + turnA * p;
                t = turned;
                // The matrix result is a PQ signal per cone; the table turns it into light.
                var c0 = Lookup(DoviTables.EotfTable, Clip(Row(cone, i, t, p), 0, 1) * eotf + half);
                var c1 = Lookup(DoviTables.EotfTable, Clip(Row(cone + 3, i, t, p), 0, 1) * eotf + half);
                var c2 = Lookup(DoviTables.EotfTable, Clip(Row(cone + 6, i, t, p), 0, 1) * eotf + half);
                var r = Row(wide, c0, c1, c2);
                var g = Row(wide + 3, c0, c1, c2);
                var b = Row(wide + 6, c0, c1, c2);
                var peak = Clip(Avx.Max(Avx.Max(r, g), b), 0, 1);
                var gain = Lookup(d.Tone, Avx.Sqrt(Avx.Sqrt(peak)) * tone + half);
                r *= gain;
                g *= gain;
                b *= gain;
                var red = Level(Row(narrow, r, g, b));
                var green = Level(Row(narrow + 3, r, g, b));
                var blue = Level(Row(narrow + 6, r, g, b));
                Avx.Store(o + x, blue | green << 8 | red << 16 | alpha);
            }
        return x;

        Vector256<int> Level(Vector256<float> light) => Avx2.Min(Avx.ConvertToVector256Int32WithTruncation(
            Lookup(d.Out, Avx.Sqrt(Clip(light, 0, 1)) * level + half) + dither), top);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ColourScalar(DoviTables d, float* v0, float* v1, float* v2, int* o, int x, int dw, int y)
    {
        float* dither = DoviTables.Dither + (y & 7) * 8, eotf = DoviTables.EotfTable;
        const float last = DoviTables.EotfSize - 1f;
        fixed (float* cone = d.ToCone, wide = d.ToWide, narrow = DoviTables.ToNarrow)
            for (; x < dw; x++)
            {
                float i = v0[x] - d.OffsetI, t = v1[x] - d.OffsetT, p = v2[x] - d.OffsetP;
                float turned = d.TurnA * t - d.TurnB * p;
                p = d.TurnB * t + d.TurnA * p;
                t = turned;
                float c0 = eotf[(int)(Clip(Row(cone, i, t, p), 0, 1) * last + 0.5f)];
                float c1 = eotf[(int)(Clip(Row(cone + 3, i, t, p), 0, 1) * last + 0.5f)];
                float c2 = eotf[(int)(Clip(Row(cone + 6, i, t, p), 0, 1) * last + 0.5f)];
                float r = Row(wide, c0, c1, c2), g = Row(wide + 3, c0, c1, c2), b = Row(wide + 6, c0, c1, c2);
                float peak = Clip(MathF.Max(MathF.Max(r, g), b), 0, 1);
                float gain = d.Tone[(int)(MathF.Sqrt(MathF.Sqrt(peak)) * (DoviTables.ToneSize - 1f) + 0.5f)];
                r *= gain;
                g *= gain;
                b *= gain;
                float add = dither[x & 7];
                o[x] = Level(Row(narrow + 6, r, g, b), add) | Level(Row(narrow + 3, r, g, b), add) << 8
                    | Level(Row(narrow, r, g, b), add) << 16 | unchecked((int)0xFF000000);
            }

        int Level(float light, float add) =>
            Math.Min((int)(d.Out[(int)(MathF.Sqrt(Clip(light, 0, 1)) * (DoviTables.OutSize - 1f) + 0.5f)] + add), 255);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Row(float* m, Vector256<float> a, Vector256<float> b, Vector256<float> c) =>
        Vector256.Create(m[0]) * a + Vector256.Create(m[1]) * b + Vector256.Create(m[2]) * c;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Row(float* m, float a, float b, float c) => m[0] * a + m[1] * b + m[2] * c;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Clip(Vector256<float> v, float low, float high) =>
        Avx.Min(Avx.Max(v, Vector256.Create(low)), Vector256.Create(high));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Clip(float v, float low, float high) => MathF.Min(MathF.Max(v, low), high);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Lookup(float* table, Vector256<float> index) =>
        Avx2.GatherVector256(table, Avx.ConvertToVector256Int32WithTruncation(index), 4);
}
