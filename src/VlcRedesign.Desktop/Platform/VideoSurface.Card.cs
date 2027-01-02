using Avalonia.OpenGL;
using Avalonia.Skia;
using SkiaSharp;
using System.Windows;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

// The graphics card makes the colours: a picture goes to it as the film has it (luma, and colour pairs at half the size),
// and a small program turns it into red, green and blue while it is drawn. The processor is left with a copy. Anything the
// program doesn't do (sharpening, banding, grain, Dolby Vision) still goes through the converter.
public sealed partial class VideoSurface
{
    /// <summary>A picture that still has the film's own form: how it lies in its buffer, and its colours.</summary>
    private sealed record Raw(FrameLayout Layout, ColorTransform Color);

    private readonly Raw?[] _bufferRaw = new Raw?[BufferCount];
    private Raw? _raw;                 // converter thread: the last one, the same for a whole film
    private FrameLayout? _rawOf;
    private Raw? _filmRaw;             // with _film: null when it holds finished pixels
    private FrameConverter? _pictures; // for the rare picture that is needed as pixels after all

    /// <summary>Converter thread: how this picture is handed to the card, or null when it is to be converted here.</summary>
    private Raw? RawFor(FrameLayout l, ColorTransform color, FrameEffects effects)
    {
        if (!CardColours.On || !effects.IsNone || _converter.Dovi != null) return null;
        if (_raw == null || !ReferenceEquals(_rawOf, l) || !ReferenceEquals(_raw.Color, color))
        {
            _raw = new Raw(l.Packed(), color);
            _rawOf = l;
        }
        // Far larger than what is shown, it would be more to hand over than the finished picture.
        return _raw.Layout.DecodeSize <= _bufferSize ? _raw : null;
    }

    /// <summary>The picture on screen as pixels. Caller holds _copyLock or is the drawing thread.</summary>
    private unsafe byte[] Unpack(Raw raw)
    {
        var l = raw.Layout;
        var pixels = GC.AllocateUninitializedArray<byte>(l.Pitch * l.OutputRows);
        var converter = LazyInitializer.EnsureInitialized(ref _pictures, () => new FrameConverter());
        fixed (byte* to = pixels)
            lock (converter) converter.Run(l, _film, (IntPtr)to, IntPtr.Zero, IntPtr.Zero, raw.Color, FrameEffects.None, 0);
        return pixels;
    }

    private static class CardColours
    {
        private const string Program = """
            uniform shader luma;
            uniform shader tint;
            uniform float4 place;
            uniform float4 range;
            uniform float4 tones;
            uniform float3 light;
            uniform float2 turn;
            half4 main(float2 at) {
                float2 s = (at - place.xy) * place.zw;
                float y = clamp((float(luma.eval(s).r) - range.x) * range.y, 0.0, 1.0);
                y = clamp((y * light.x - 0.5) * light.y + 0.5, 0.0, 1.0);
                if (light.z != 1.0) y = pow(y, light.z);
                y *= range.z;
                float2 c = float2(tint.eval(float2(s.x * 0.5 + 0.25, s.y * 0.5)).rg) - 128.0 / 255.0;
                c = clamp(float2(c.x * turn.x - c.y * turn.y, c.x * turn.y + c.y * turn.x), -128.0 / 255.0, 127.0 / 255.0);
                return half4(half3(clamp(float3(y + tones.w * c.y, y - tones.y * c.x - tones.z * c.y, y + tones.x * c.x), 0.0, 1.0)), 1.0);
            }
            """;

        private static readonly string? Forced = Environment.GetEnvironmentVariable("VLC_REDESIGN_CARD_COLOURS");   // for tests: 0 or 1
        private static SKRuntimeEffect? _program;
        private static bool _looked;
        // Until the first picture has been drawn: every Mac has a card for it. Elsewhere that has to be seen first.
        private static volatile bool _expected = Forced == "1" || (Forced != "0" && OperatingSystem.IsMacOS());

        /// <summary>Set once the layer has drawn with a graphics card that takes the program.</summary>
        public static volatile bool On;
        /// <summary>A fast film is shown in as much detail as the screen has. Only on a Mac: a card for Linux may be any.</summary>
        public static bool FullDetail => OperatingSystem.IsMacOS() && (On || _expected);

        /// <summary>Drawing thread, each time it draws.</summary>
        public static void Look(ISkiaSharpApiLease lease)
        {
            var card = lease.GrContext;
            if (card == null) On = _expected = false;
            if (_looked || card == null) return;
            _looked = true;
            _expected = false;
            if (Forced == "0") return;
            // OpenGL without a graphics card is the processor again, and it does this better by itself.
            string name = card.Backend.ToString();
            if (card.Backend == GRBackend.OpenGL)
            {
                using var api = lease.TryLeasePlatformGraphicsApi();
                name = (api?.Context as IGlContext)?.GlInterface.Renderer ?? "";
                string[] software = ["llvmpipe", "softpipe", "swrast", "software"];
                if (Forced != "1" && (name == "" || software.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase))))
                {
                    Diagnostics.Note($"colours: by the processor ({name})");
                    return;
                }
            }
            _program = SKRuntimeEffect.CreateShader(Program, out string? errors);
            On = _program != null;
            Diagnostics.Note(On ? $"colours: by the graphics card ({name})" : "colours: by the processor, " + errors);
        }

        /// <summary>The two planes on the card, or null when it did not take them.</summary>
        public static (SKImage Luma, SKImage Tint)? Upload(GRContext card, IntPtr film, FrameLayout l)
        {
            using var luma = SKImage.FromPixels(new SKImageInfo(l.SourceWidth, l.SourceHeight, SKColorType.Gray8, SKAlphaType.Opaque), film, l.DecodePitch);
            using var tint = SKImage.FromPixels(new SKImageInfo(l.SourceWidth / 2, l.SourceHeight / 2, SKColorType.Rg88, SKAlphaType.Opaque), film + l.UvOffset, l.DecodePitch);
            var a = luma?.ToTextureImage(card);
            var b = tint?.ToTextureImage(card);
            if (_program != null && a != null && b != null) return (a, b);
            a?.Dispose();
            b?.Dispose();
            On = false;
            Diagnostics.Note("colours: the graphics card did not take the picture, back to the processor");
            return null;
        }

        public static void Draw(SKCanvas canvas, SKImage luma, SKImage tint, ColorTransform color, SKRect picture, SKPaint paint)
        {
            var m = color.Matrix;
            float span = (m.FullRange ? 255 : 219) / 255f;
            var smooth = new SKSamplingOptions(SKFilterMode.Linear);
            using var y = luma.ToRawShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, smooth);
            using var c = tint.ToRawShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, smooth);
            var uniforms = new SKRuntimeEffectUniforms(_program!)
            {
                ["place"] = new[] { picture.Left, picture.Top, luma.Width / picture.Width, luma.Height / picture.Height },
                ["range"] = new[] { m.Black / 255f, 1 / span, m.Gain / 256f * span, 0f },
                ["tones"] = new[] { m.UB / 256f, m.UG / 256f, m.VG / 256f, m.VR / 256f },
                ["light"] = new[] { (float)color.Brightness, (float)color.Contrast, (float)(1 / color.Gamma) },
                ["turn"] = new[] { color.ChromaA / 256f, color.ChromaB / 256f },
            };
            var children = new SKRuntimeEffectChildren(_program!) { ["luma"] = y, ["tint"] = c };
            using var shader = _program!.ToShader(uniforms, children);
            paint.Shader = shader;
            canvas.DrawRect(picture, paint);
            paint.Shader = null;
        }
    }
}
