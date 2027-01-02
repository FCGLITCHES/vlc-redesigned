using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace VlcRedesign.Controls;

/// <summary>
/// The converter's fast path on processors without AVX2: every Mac with Apple silicon, Linux on ARM, and older PCs.
/// The same integer steps as the AVX2 and scalar code, on 128-bit vectors, which all of them have. Without it these
/// computers took the scalar path, 20 to 30 ms for one 1080p picture, and a 60 fps film couldn't keep up.
/// </summary>
internal sealed unsafe partial class FrameConverter
{
    /// <summary>128-bit vectors for a picture that isn't done with AVX2.</summary>
    private bool _narrow;

    // ---- conversion ----

    // 2:1 downscale (4K to 1080p), 8 output pixels per step.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ConvertRowTwoToOne128(byte* y0, byte* y1, byte* uv, byte* o, int dw, int* table,
        int chromaA, int chromaB, bool adjust, in MatrixVectors128 k)
    {
        var low = Vector128.Create((ushort)0xFF);
        var two = Vector128.Create((ushort)2);
        var offset = Vector128.Create((short)128);
        int x = 0;
        for (; x + 8 <= dw; x += 8)
        {
            var a = Vector128.Load(y0 + 2 * x).AsUInt16();
            var b = Vector128.Load(y1 + 2 * x).AsUInt16();
            var luma = (((a & low) + (a >>> 8) + (b & low) + (b >>> 8) + two) >>> 2).AsInt16();
            var chroma = Vector128.Load(uv + 2 * x).AsUInt16();
            var u = (chroma & low).AsInt16() - offset;
            var v = (chroma >>> 8).AsInt16() - offset;
            var (lumaLo, lumaHi) = Vector128.Widen(luma);
            var (uLo, uHi) = Vector128.Widen(u);
            var (vLo, vHi) = Vector128.Widen(v);
            if (adjust)
            {
                lumaLo = Pick(table, lumaLo);
                lumaHi = Pick(table, lumaHi);
            }
            YuvToBgra(lumaLo, uLo, vLo, chromaA, chromaB, adjust, in k).Store((int*)(o + 4 * x));
            YuvToBgra(lumaHi, uHi, vHi, chromaA, chromaB, adjust, in k).Store((int*)(o + 4 * x + 16));
        }
        return x;
    }

    // Full size (1:1), 8 output pixels per step, the colour samples interpolated across and down (see ConvertRowExact).
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ConvertRowExact128(byte* y0, byte* uvA, byte* uvB, byte* o, int dw, int* table,
        int chromaA, int chromaB, bool adjust, in MatrixVectors128 k)
    {
        var three = Vector128.Create((short)3);
        var two = Vector128.Create((short)2);
        var four = Vector128.Create((short)4);
        var low = Vector128.Create(0xFFFF);
        var offset = Vector128.Create(128);
        int x = 0;
        for (; x + 10 <= dw; x += 8)
        {
            var here = Wide(uvA + x) * three + Wide(uvB + x);
            var next = Wide(uvA + x + 2) * three + Wide(uvB + x + 2);
            var even = ((here + two) >> 2).AsInt32();
            var odd = ((here + next + four) >> 3).AsInt32();
            var first = ZipLow(even, odd);
            var second = ZipHigh(even, odd);
            var (lumaA, lumaB) = Vector128.Widen(Wide(y0 + x));
            if (adjust)
            {
                lumaA = Pick(table, lumaA);
                lumaB = Pick(table, lumaB);
            }
            YuvToBgra(lumaA, (first & low) - offset, (first >>> 16) - offset, chromaA, chromaB, adjust, in k).Store((int*)(o + 4 * x));
            YuvToBgra(lumaB, (second & low) - offset, (second >>> 16) - offset, chromaA, chromaB, adjust, in k).Store((int*)(o + 4 * x + 16));
        }
        return x;
    }

    // Any other scale: 4 output pixels per step, the source samples read one column at a time.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ConvertRowGather128(byte* y0, byte* y1, byte* uv, byte* o, int* columns, int dw,
        int* table, int chromaA, int chromaB, bool adjust, in MatrixVectors128 k)
    {
        var mask = Vector128.Create(0xFF);
        var offset = Vector128.Create(128);
        var two = Vector128.Create(2);
        int x = 0;
        for (; x + 4 <= dw; x += 4)
        {
            int c0 = columns[x], c1 = columns[x + 1], c2 = columns[x + 2], c3 = columns[x + 3];
            var a = Pairs(y0, c0, c1, c2, c3);
            var b = Pairs(y1, c0, c1, c2, c3);
            var c = Pairs(uv, c0, c1, c2, c3);
            var luma = ((a & mask) + (a >>> 8) + (b & mask) + (b >>> 8) + two) >> 2;
            if (adjust) luma = Pick(table, luma);
            YuvToBgra(luma, (c & mask) - offset, (c >>> 8) - offset, chromaA, chromaB, adjust, in k).Store((int*)(o + 4 * x));
        }
        return x;

        static Vector128<int> Pairs(byte* p, int c0, int c1, int c2, int c3) => Vector128.Create(
            *(ushort*)(p + c0), *(ushort*)(p + c1), *(ushort*)(p + c2), (int)*(ushort*)(p + c3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> YuvToBgra(Vector128<int> luma, Vector128<int> u, Vector128<int> v, int chromaA, int chromaB,
        bool adjust, in MatrixVectors128 k)
    {
        if (adjust)
        {
            var a = Vector128.Create(chromaA);
            var b = Vector128.Create(chromaB);
            var nu = (a * u - b * v) >> 8;
            var nv = (b * u + a * v) >> 8;
            u = Vector128.Min(Vector128.Max(nu, Vector128.Create(-128)), Vector128.Create(127));
            v = Vector128.Min(Vector128.Max(nv, Vector128.Create(-128)), Vector128.Create(127));
        }
        var c = (luma - k.Black) * k.Gain + Vector128.Create(128);
        var blue = Clamp255((c + u * k.UB) >> 8);
        var green = Clamp255((c - u * k.UG - v * k.VG) >> 8);
        var red = Clamp255((c + v * k.VR) >> 8);
        return blue | (green << 8) | (red << 16) | Vector128.Create(unchecked((int)0xFF000000));
    }

    private readonly struct MatrixVectors128(YuvMatrix m)
    {
        public readonly Vector128<int> Black = Vector128.Create(m.Black), Gain = Vector128.Create(m.Gain),
            UB = Vector128.Create(m.UB), UG = Vector128.Create(m.UG), VG = Vector128.Create(m.VG), VR = Vector128.Create(m.VR);
    }

    // ---- effects ----

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int GrainRow128(byte* o, sbyte* grainRow, int width, int grain, int gx)
    {
        var g = Vector128.Create(grain);
        int x = 0;
        for (; x + 4 <= width; x += 4)
        {
            var delta = (g * Signed4(grainRow + ((x + gx) & NoiseMask))) >> 8;
            AddClamp(Vector128.Load((int*)(o + 4 * x)), delta).Store((int*)(o + 4 * x));
        }
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int LumaRow128(byte* row, byte* lr, int width)
    {
        int x = 0;
        for (; x + 16 <= width; x += 16)
        {
            var a = Vector128.Narrow(Luma4(row + 4 * x), Luma4(row + 4 * x + 16));
            var b = Vector128.Narrow(Luma4(row + 4 * x + 32), Luma4(row + 4 * x + 48));
            Vector128.Narrow(a, b).Store(lr + x);
        }
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> Luma4(byte* p)
    {
        var v = Vector128.Load((uint*)p);
        var m = Vector128.Create(0xFFu);
        return ((v & m) * Vector128.Create(29u) + ((v >>> 8) & m) * Vector128.Create(150u) + ((v >>> 16) & m) * Vector128.Create(77u)) >>> 8;
    }

    // Four pixels at a time over [x, end); the same as EffectsVector.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int EffectsVector128(byte* row, byte* o, byte* lu, byte* lc, byte* ld, sbyte* grainRow, sbyte* distRow,
        int x, int end, int y)
    {
        int width = _l.Width, height = _l.Height, pitch = _l.Pitch, radius = _radius, sharpen = _sharpen, grain = _grain, gx = _gx;
        byte* src = _scratch;
        var sharpenV = Vector128.Create(sharpen);
        var grainV = Vector128.Create(grain);
        int* s0 = stackalloc int[16], s1 = s0 + 4, s2 = s0 + 8, s3 = s0 + 12;
        for (; x + 4 <= end; x += 4)
        {
            var p = Vector128.Load((int*)(row + 4 * x));
            var q = p;
            if (radius > 0)
            {
                for (int i = 0; i < 4; i++)
                {
                    int d = DebandDistance(distRow, x + i, radius);
                    int left = Math.Max(0, x + i - d), right = Math.Min(width - 1, x + i + d);
                    int* above = (int*)(src + (nint)Math.Max(0, y - d) * pitch), below = (int*)(src + (nint)Math.Min(height - 1, y + d) * pitch);
                    s0[i] = above[left];
                    s1[i] = above[right];
                    s2[i] = below[left];
                    s3[i] = below[right];
                }
                Vector128<byte> v0 = Vector128.Load(s0).AsByte(), v1 = Vector128.Load(s1).AsByte(),
                    v2 = Vector128.Load(s2).AsByte(), v3 = Vector128.Load(s3).AsByte(), pb = p.AsByte();
                var far = Vector128.Max(Vector128.Max(Apart(pb, v0), Apart(pb, v1)), Vector128.Max(Apart(pb, v2), Apart(pb, v3)));
                var near = Vector128.Equals(Vector128.GreaterThan(far, Vector128.Create((byte)3)).AsInt32() & Vector128.Create(0x00FFFFFF),
                    Vector128<int>.Zero);
                var two = Vector128.Create((ushort)2);
                var lo = (Vector128.WidenLower(v0) + Vector128.WidenLower(v1) + Vector128.WidenLower(v2) + Vector128.WidenLower(v3) + two) >>> 2;
                var hi = (Vector128.WidenUpper(v0) + Vector128.WidenUpper(v1) + Vector128.WidenUpper(v2) + Vector128.WidenUpper(v3) + two) >>> 2;
                q = Vector128.ConditionalSelect(near, Vector128.Narrow(lo, hi).AsInt32(), p);
            }
            var delta = Vector128<int>.Zero;
            if (sharpen > 0)
            {
                var around = Bytes4(lu + x - 1) + Bytes4(lu + x) + Bytes4(lu + x + 1) + Bytes4(lc + x - 1) + Bytes4(lc + x + 1)
                    + Bytes4(ld + x - 1) + Bytes4(ld + x) + Bytes4(ld + x + 1);
                delta = sharpenV * ((Bytes4(lc + x) << 3) - around);
            }
            if (grain > 0) delta += grainV * Signed4(grainRow + ((x + gx) & NoiseMask));
            AddClamp(q, delta >> 8).Store((int*)(o + 4 * x));
        }
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Apart(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a, b) - Vector128.Min(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> AddClamp(Vector128<int> p, Vector128<int> delta)
    {
        var m = Vector128.Create(0xFF);
        var b = Clamp255((p & m) + delta);
        var g = Clamp255(((p >> 8) & m) + delta);
        var r = Clamp255(((p >> 16) & m) + delta);
        return b | (g << 8) | (r << 16) | Vector128.Create(unchecked((int)0xFF000000));
    }

    // ---- Dolby Vision ----

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int SampleHalf128(ushort* y0, ushort* y1, uint* uv, int* s0, int* s1, int* s2, int dw)
    {
        var low = Vector128.Create(0x3FFu);
        var half = Vector128.Create(0xFFFFu);
        int x = 0;
        for (; x + 4 <= dw; x += 4)
        {
            var a = ((Vector128.Load(y0 + 2 * x) >>> 6) + (Vector128.Load(y1 + 2 * x) >>> 6)).AsUInt32();
            ((a & half) + (a >>> 16)).AsInt32().Store(s0 + x);
            var pair = Vector128.Load(uv + x);
            (((pair >>> 6) & low) << 2).AsInt32().Store(s1 + x);
            (pair >>> 22 << 2).AsInt32().Store(s2 + x);
        }
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int SampleFull128(ushort* y0, uint* uvA, uint* uvB, int* s0, int* s1, int* s2, int dw)
    {
        var low = Vector128.Create(0x3FFu);
        var three = Vector128.Create(3);
        var one = Vector128.Create(1);
        int x = 0;
        for (; x + 10 <= dw; x += 4)
        {
            (Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(y0 + x)).AsUInt16()) >>> 6 << 2).AsInt32().Store(s0 + x);
            var a = Vector128.Load(uvA + x / 2);
            var b = Vector128.Load(uvB + x / 2);
            var u = ((a >>> 6) & low).AsInt32() * three + ((b >>> 6) & low).AsInt32();
            var v = (a >>> 22).AsInt32() * three + (b >>> 22).AsInt32();
            Mean(u).Store(s1 + x);
            Mean(v).Store(s2 + x);
        }
        return x;

        Vector128<int> Mean(Vector128<int> p) =>
            (Vector128.Shuffle(p, Vector128.Create(0, 0, 1, 1)) + Vector128.Shuffle(p, Vector128.Create(0, 1, 1, 2)) + one) >> 1;
    }

    private static int ReshapePoly128(float q0, float q1, float q2, int* own, float* o, int dw)
    {
        int x = 0;
        for (; x + 4 <= dw; x += 4)
        {
            var s = Vector128.ConvertToSingle(Vector128.Load(own + x));
            Clip((Vector128.Create(q2) * s + Vector128.Create(q1)) * s + Vector128.Create(q0), 0, 1).Store(o + x);
        }
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ReshapeMmr128(float* k, int terms, float* low, float* high, float scale, int* s0, int* s1, int* s2, float* o, int dw)
    {
        var unit = Vector128.Create(scale);
        int x = 0;
        for (; x + 4 <= dw; x += 4)
        {
            var a = Clip(Vector128.ConvertToSingle(Vector128.Load(s0 + x)) * unit, low[0], high[0]);
            var b = Clip(Vector128.ConvertToSingle(Vector128.Load(s1 + x)) * unit, low[1], high[1]);
            var e = Clip(Vector128.ConvertToSingle(Vector128.Load(s2 + x)) * unit, low[2], high[2]);
            Vector128<float> ab = a * b, ae = a * e, be = b * e, abe = ab * e;
            Vector128<float> pa = a, pb = b, pe = e, pab = ab, pae = ae, pbe = be, pabe = abe;
            var r = Vector128.Create(k[0]);
            for (int t = 1; t < terms; t += 7)
            {
                r += pa * Vector128.Create(k[t]);
                r += pb * Vector128.Create(k[t + 1]);
                r += pe * Vector128.Create(k[t + 2]);
                r += pab * Vector128.Create(k[t + 3]);
                r += pae * Vector128.Create(k[t + 4]);
                r += pbe * Vector128.Create(k[t + 5]);
                r += pabe * Vector128.Create(k[t + 6]);
                pa *= a; pb *= b; pe *= e; pab *= ab; pae *= ae; pbe *= be; pabe *= abe;
            }
            Clip(r, 0, 1).Store(o + x);
        }
        return x;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int ColourVector128(DoviTables d, float* v0, float* v1, float* v2, int* o, int dw, int y)
    {
        float* dither = DoviTables.Dither + (y & 7) * 8;
        var alpha = Vector128.Create(unchecked((int)0xFF000000));
        var eotf = Vector128.Create(DoviTables.EotfSize - 1f);
        var tone = Vector128.Create(DoviTables.ToneSize - 1f);
        var level = Vector128.Create(DoviTables.OutSize - 1f);
        var half = Vector128.Create(0.5f);
        var top = Vector128.Create(255);
        Vector128<float> offsetI = Vector128.Create(d.OffsetI), offsetT = Vector128.Create(d.OffsetT), offsetP = Vector128.Create(d.OffsetP);
        Vector128<float> turnA = Vector128.Create(d.TurnA), turnB = Vector128.Create(d.TurnB);
        int x = 0;
        fixed (float* cone = d.ToCone, wide = d.ToWide, narrow = DoviTables.ToNarrow)
            for (; x + 4 <= dw; x += 4)
            {
                var add = Vector128.Load(dither + (x & 7));
                var i = Vector128.Load(v0 + x) - offsetI;
                var t = Vector128.Load(v1 + x) - offsetT;
                var p = Vector128.Load(v2 + x) - offsetP;
                var turned = turnA * t - turnB * p;
                p = turnB * t + turnA * p;
                t = turned;
                var c0 = Lookup(DoviTables.EotfTable, Clip(Row(cone, i, t, p), 0, 1) * eotf + half);
                var c1 = Lookup(DoviTables.EotfTable, Clip(Row(cone + 3, i, t, p), 0, 1) * eotf + half);
                var c2 = Lookup(DoviTables.EotfTable, Clip(Row(cone + 6, i, t, p), 0, 1) * eotf + half);
                var r = Row(wide, c0, c1, c2);
                var g = Row(wide + 3, c0, c1, c2);
                var b = Row(wide + 6, c0, c1, c2);
                var peak = Clip(Vector128.Max(Vector128.Max(r, g), b), 0, 1);
                var gain = Lookup(d.Tone, Vector128.Sqrt(Vector128.Sqrt(peak)) * tone + half);
                r *= gain;
                g *= gain;
                b *= gain;
                var red = Level(Row(narrow, r, g, b), add);
                var green = Level(Row(narrow + 3, r, g, b), add);
                var blue = Level(Row(narrow + 6, r, g, b), add);
                (blue | green << 8 | red << 16 | alpha).Store(o + x);
            }
        return x;

        Vector128<int> Level(Vector128<float> light, Vector128<float> add) => Vector128.Min(Vector128.ConvertToInt32(
            Lookup(d.Out, Vector128.Sqrt(Clip(light, 0, 1)) * level + half) + add), top);
    }

    // ---- pieces ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Wide(byte* p) =>
        Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(p)).AsByte()).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Bytes4(byte* p) =>
        Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<uint>(p)).AsByte())).AsInt32();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Signed4(sbyte* p) =>
        Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<uint>(p)).AsSByte()));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> ZipLow(Vector128<int> a, Vector128<int> b) =>
        AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipLow(a, b)
        : Sse2.IsSupported ? Sse2.UnpackLow(a, b)
        : Vector128.Create(a[0], b[0], a[1], b[1]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> ZipHigh(Vector128<int> a, Vector128<int> b) =>
        AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipHigh(a, b)
        : Sse2.IsSupported ? Sse2.UnpackHigh(a, b)
        : Vector128.Create(a[2], b[2], a[3], b[3]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Pick(int* table, Vector128<int> i) =>
        Vector128.Create(table[i[0]], table[i[1]], table[i[2]], table[i[3]]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Pick(float* table, Vector128<int> i) =>
        Vector128.Create(table[i[0]], table[i[1]], table[i[2]], table[i[3]]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Lookup(float* table, Vector128<float> index) => Pick(table, Vector128.ConvertToInt32(index));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Row(float* m, Vector128<float> a, Vector128<float> b, Vector128<float> c) =>
        Vector128.Create(m[0]) * a + Vector128.Create(m[1]) * b + Vector128.Create(m[2]) * c;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Clip(Vector128<float> v, float low, float high) =>
        Vector128.Min(Vector128.Max(v, Vector128.Create(low)), Vector128.Create(high));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Clamp255(Vector128<int> x) =>
        Vector128.Min(Vector128.Max(x, Vector128<int>.Zero), Vector128.Create(255));
}
