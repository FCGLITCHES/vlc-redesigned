// Random pictures through the fast path and the plain one (RunReference): eight and ten bits must match byte for byte, Dolby
// Vision within one step. Then the time for one picture with the workers the player would use. Exit code 1 on a difference.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using VlcRedesign.Controls;
using VlcRedesign.Services;

Console.WriteLine($"{RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} processors, AVX2 {Avx2.IsSupported}");
bool failed = false;
var effects = new (string Name, FrameEffects Fx)[]
{
    ("plain", FrameEffects.None), ("grain", new(0, 0, 4)), ("sharpen", new(0.5, 0, 0)), ("everything", new(0.5, 16, 4)),
};
var colours = new (string Name, ColorTransform Color)[] { ("", ColorTransform.Neutral), (" adjusted", new(20, 1.1, 1.2, 1.3, 0.9)) };
// Full size, 4K halved, an odd scale, and a width that leaves pixels over.
foreach (var (w, h, padded) in new[] { (1920, 1080, 1088), (3840, 2160, 2176), (2560, 1440, 1440), (1278, 718, 736) })
    foreach (var kind in new[] { "", "ten bits ", "ten bits in planes ", "Dolby Vision " })
        foreach (var (effect, fx) in effects)
            foreach (var (colour, color) in colours)
                failed |= !Check(w, h, padded, kind != "", kind.Contains("planes"), kind.StartsWith('D'), fx, color, $"{w}x{h} {kind}{effect}{colour}");
return failed ? 1 : 0;

static unsafe bool Check(int w, int h, int padded, bool deep, bool planar, bool dolby, FrameEffects fx, ColorTransform color, string name)
{
    var l = FrameLayout.For(w, padded, 1920, 1080, w, h, deep, planar);
    nuint size = (nuint)(l.Pitch * l.OutputRows);
    byte* decode = (byte*)NativeMemory.AlignedAlloc((nuint)l.DecodeSize, 64), fast = (byte*)NativeMemory.AlignedAlloc(size, 64),
        plain = (byte*)NativeMemory.AlignedAlloc(size, 64), scratch = (byte*)NativeMemory.AlignedAlloc(size, 64),
        luma = (byte*)NativeMemory.AlignedAlloc((nuint)(l.Width * l.OutputRows + 64), 64);
    // Half noise, for every value at every place; half smooth, for the banding filter.
    var random = new Random(7);
    random.NextBytes(new Span<byte>(decode, l.DecodeSize));
    for (int y = 0; y < padded / 2; y++)
        for (int x = 0; x < l.DecodePitch; x++)
            if (x / 64 % 2 == 0) decode[(long)y * l.DecodePitch + x] = (byte)(40 + y / 16 + (x & 1));
    if (planar) for (int n = 0; n < l.DecodeSize / 2; n++) ((ushort*)decode)[n] &= 0x3FF;
    using var converter = new FrameConverter();
    if (dolby) converter.Dovi = DoviMapping.Default;

    converter.Run(l, (IntPtr)decode, (IntPtr)fast, (IntPtr)scratch, (IntPtr)luma, color, fx, 5);
    converter.RunReference(l, (IntPtr)decode, (IntPtr)plain, (IntPtr)scratch, (IntPtr)luma, color, fx, 5);
    int worst = 0;
    long differ = 0;
    for (int y = 0; y < l.Height; y++)
        for (int x = 0; x < l.Width * 4; x++)
        {
            int d = Math.Abs(fast[(long)y * l.Pitch + x] - plain[(long)y * l.Pitch + x]);
            if (d != 0) differ++;
            worst = Math.Max(worst, d);
        }

    var times = new List<double>();
    for (var all = Stopwatch.StartNew(); times.Count < 12 || (all.ElapsedMilliseconds < 120 && times.Count < 60);)
    {
        long t = Stopwatch.GetTimestamp();
        converter.Run(l, (IntPtr)decode, (IntPtr)fast, (IntPtr)scratch, (IntPtr)luma, color, fx, 5);
        times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
    }
    times.Sort();
    bool right = worst <= (dolby ? 1 : 0);
    int workers = FrameConverter.WorkersFor(l, !fx.IsNone || dolby);
    Console.WriteLine($"{(right ? "ok   " : "WRONG")} {name,-44} {times[times.Count / 2],6:0.0} ms  ({workers} workers; {differ} bytes differ, by {worst} at most)");
    foreach (var p in new[] { decode, fast, plain, scratch, luma }) NativeMemory.AlignedFree(p);
    return right;
}

namespace VlcRedesign.Services
{
    public enum Stage { Convert, Effects }
    internal enum YuvStandard { Unknown, Bt601, Bt709, Bt2020 }
    internal readonly record struct VideoColorInfo(YuvStandard Standard, bool FullRange);
    internal static class VideoPrefs { public const double MinGamma = 0.01, MaxGamma = 10; }
    public static class Diagnostics
    {
        public static void Time(Stage stage, long ticks) { }
        public static void Note(string text) { }
    }
}
