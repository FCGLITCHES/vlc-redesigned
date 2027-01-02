using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace VlcRedesign.Controls;

// Ten-bit pictures (P010 or I420_10L) as the eight-bit rows the converter works on, a row at a time while it is in the cache. libVLC
// would do it with a resampling pass on one thread, which held 4K60 at about 30 pictures a second. The two bits that go
// are spread by an ordered pattern, so a smooth sky stays smooth.
internal sealed unsafe partial class FrameConverter
{
    private static readonly ushort* Pattern = MakePattern();

    // 8 rows of 32 offsets, 2..254 in steps of 4; one for the luma (each column its own) and one for the colours (a U,V pair
    // shares its offset).
    private static ushort* MakePattern()
    {
        ReadOnlySpan<byte> bayer =
        [
            0, 32, 8, 40, 2, 34, 10, 42, 48, 16, 56, 24, 50, 18, 58, 26, 12, 44, 4, 36, 14, 46, 6, 38, 60, 28, 52, 20, 62, 30, 54, 22,
            3, 35, 11, 43, 1, 33, 9, 41, 51, 19, 59, 27, 49, 17, 57, 25, 15, 47, 7, 39, 13, 45, 5, 37, 63, 31, 55, 23, 61, 29, 53, 21,
        ];
        var p = (ushort*)NativeMemory.AlignedAlloc(2 * 8 * 32 * sizeof(ushort), 64);
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 32; x++)
            {
                p[y * 32 + x] = (ushort)(bayer[y * 8 + x % 8] * 4 + 2);
                p[(8 + y) * 32 + x] = (ushort)(bayer[y * 8 + x / 2 % 8] * 4 + 2);
            }
        return p;
    }

    /// <summary>The rows of one band: two of luma, and three of colour that are kept while neighbouring rows need them.</summary>
    private struct DeepRows
    {
        private readonly byte* _plane, _uvPlane, _vPlane, _rows;
        private readonly int _pitch, _count, _stride, _shift;
        private readonly bool _vector;
        private int _a, _b, _c;

        public DeepRows(FrameLayout l, byte* decode, byte* rows, int stride, bool vector)
        {
            _plane = decode;
            _uvPlane = decode + l.UvOffset;
            _vPlane = l.Planar ? decode + l.VOffset : null;
            _shift = l.Planar ? 6 : 0;
            _rows = rows;
            (_pitch, _count, _stride, _vector) = (l.DecodePitch, l.SourceWidth, stride, vector);
            _a = _b = _c = -1;
        }

        public readonly byte* Luma(int row, int place)
        {
            byte* to = _rows + place * (nint)_stride;
            Narrow((ushort*)(_plane + (nint)row * _pitch), to, _count, _shift, Pattern + row % 8 * 32, _vector);
            return to;
        }

        public byte* Chroma(int row)
        {
            int place = row % 3;
            ref int holds = ref (place == 0 ? ref _a : ref place == 1 ? ref _b : ref _c);
            byte* to = _rows + (2 + place) * (nint)_stride;
            if (holds == row) return to;
            holds = row;
            if (_vPlane != null)
                NarrowPair((ushort*)(_uvPlane + (nint)row * (_pitch / 2)), (ushort*)(_vPlane + (nint)row * (_pitch / 2)), to, _count / 2, Pattern + row % 8 * 32, _vector);
            else Narrow((ushort*)(_uvPlane + (nint)row * _pitch), to, _count, 0, Pattern + (8 + row % 8) * 32, _vector);
            return to;
        }
    }

    [ThreadStatic] private static byte[]? _deepRows;

    private static byte[] DeepBuffer(int stride) =>
        _deepRows is { } rows && rows.Length >= stride * 5 ? rows : _deepRows = GC.AllocateUninitializedArray<byte>(stride * 5, pinned: true);

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Narrow(ushort* from, byte* to, int count, int shift, ushort* pattern, bool vector)
    {
        int x = 0;
        if (vector && Avx2.IsSupported)
        {
            // Capped first, so adding the offset can't run past sixteen bits.
            var top = Vector256.Create((ushort)0xFF00);
            var p0 = Vector256.Load(pattern);
            var p1 = Vector256.Load(pattern + 16);
            for (; x + 32 <= count; x += 32)
            {
                var a = Avx2.ShiftRightLogical(Avx2.Min(Vector256.Load(from + x) << shift, top) + p0, 8).AsInt16();
                var b = Avx2.ShiftRightLogical(Avx2.Min(Vector256.Load(from + x + 16) << shift, top) + p1, 8).AsInt16();
                Avx2.Permute4x64(Avx2.PackUnsignedSaturate(a, b).AsUInt64(), 0b11_01_10_00).AsByte().Store(to + x);
            }
        }
        else if (vector)
        {
            var top = Vector128.Create((ushort)0xFF00);
            var p0 = Vector128.Load(pattern);
            var p1 = Vector128.Load(pattern + 8);
            for (; x + 16 <= count; x += 16)
            {
                var a = (Vector128.Min(Vector128.Load(from + x) << shift, top) + p0) >>> 8;
                var b = (Vector128.Min(Vector128.Load(from + x + 8) << shift, top) + p1) >>> 8;
                Vector128.Narrow(a, b).Store(to + x);
            }
        }
        for (; x < count; x++) to[x] = Eight(from[x], shift, pattern[x & 31]);
    }

    private static byte Eight(ushort value, int shift, ushort offset) => (byte)((Math.Min((ushort)(value << shift), (ushort)0xFF00) + offset) >> 8);

    // The two colour planes of I420_10L as U,V pairs.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void NarrowPair(ushort* u, ushort* v, byte* to, int pairs, ushort* pattern, bool vector)
    {
        int x = 0;
        if (vector && Avx2.IsSupported)
        {
            var top = Vector256.Create((ushort)0xFF00);
            var p = Vector256.Load(pattern);
            for (; x + 16 <= pairs; x += 16)
            {
                var a = (Avx2.Min(Vector256.Load(u + x) << 6, top) + p) >>> 8;
                var b = (Avx2.Min(Vector256.Load(v + x) << 6, top) + p) & top;
                (a | b).AsByte().Store(to + 2 * x);
            }
        }
        else if (vector)
        {
            var top = Vector128.Create((ushort)0xFF00);
            var p = Vector128.Load(pattern);
            for (; x + 8 <= pairs; x += 8)
            {
                var a = (Vector128.Min(Vector128.Load(u + x) << 6, top) + p) >>> 8;
                var b = (Vector128.Min(Vector128.Load(v + x) << 6, top) + p) & top;
                (a | b).AsByte().Store(to + 2 * x);
            }
        }
        for (; x < pairs; x++)
        {
            to[2 * x] = Eight(u[x], 6, pattern[x & 31]);
            to[2 * x + 1] = Eight(v[x], 6, pattern[x & 31]);
        }
    }
}
