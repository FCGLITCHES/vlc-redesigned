using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

// Where the graphics card makes the colours (Linux and macOS), a picture only leaves libVLC's buffer here: its visible part,
// eight bits a sample, luma and then the colour pairs. That is 1.5 bytes a pixel to copy and hand over instead of 4.
internal sealed unsafe partial class FrameConverter
{
    private FrameLayout _packed = new();

    public void Pack(FrameLayout l, FrameLayout packed, IntPtr decode, IntPtr output)
    {
        (_l, _packed) = (l, packed);
        _decode = (byte*)decode;
        _target = (byte*)output;
        _vector = Avx2.IsSupported;
        _narrow = !_vector && Vector128.IsHardwareAccelerated;
        long t0 = Stopwatch.GetTimestamp();
        Dispatch(Phase.Pack, Math.Min((long)l.SourceWidth * l.SourceHeight >= 4_000_000 ? 2 : 1, WorkersFor(l, false)));
        Diagnostics.Time(Stage.Convert, Stopwatch.GetTimestamp() - t0);
    }

    private void PackRows(int first, int last)
    {
        var l = _l;
        var to = _packed;
        int width = l.SourceWidth, stride = (width + 127) & ~63;
        byte* uv = _decode + l.UvOffset, uvTo = _target + to.UvOffset;
        fixed (byte* rowsOfEight = l.Deep ? DeepBuffer(stride) : null)
        {
            var eight = l.Deep ? new DeepRows(l, _decode, rowsOfEight, stride, _vector || _narrow) : default;
            for (int y = first; y < last; y++)
                Buffer.MemoryCopy(l.Deep ? eight.Luma(y, 0) : _decode + (nint)y * l.DecodePitch, _target + (nint)y * to.DecodePitch, width, width);
            for (int y = (first + 1) / 2; y < (last + 1) / 2; y++)
                Buffer.MemoryCopy(l.Deep ? eight.Chroma(y) : uv + (nint)y * l.DecodePitch, uvTo + (nint)y * to.DecodePitch, width, width);
        }
    }
}
