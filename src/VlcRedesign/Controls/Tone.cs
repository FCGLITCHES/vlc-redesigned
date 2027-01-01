using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

/// <summary>
/// The light theme. Every colour in the code and the icons is the dark design's own; with the light theme on, the greys
/// pass through one curve that turns the surfaces light and the text dark. Chosen once, before the window loads, so a
/// change of theme takes a restart. Pictures, the music stage and black scrims over video are left alone.
/// </summary>
public static class Tone
{
    private static readonly Lazy<bool> IsLight = new(() => Wanted(Warmup.Settings().General.Get("general.theme")));

    // Dark grey to light grey, by how the design uses it. Backgrounds (0E, and 19/1B for bars and dialogs) turn white;
    // what sits in them (09: fields, slider tracks, headers) turns grey; then hover, strokes and text.
    private static readonly (int Dark, int Light)[] Curve =
        [(0x00, 0xFF), (0x08, 0xE6), (0x09, 0xE6), (0x0E, 0xFF), (0x16, 0xFC), (0x19, 0xF0), (0x1B, 0xF2), (0x1F, 0xEA), (0x2A, 0xD8), (0x40, 0xA8), (0x6B, 0x70), (0x8F, 0x50), (0x96, 0x46), (0xC6, 0x26), (0xEA, 0x12), (0xFF, 0x00)];

    public static bool Light => IsLight.Value;

    public static bool Wanted(string theme) => theme switch
    {
        "Light" => true,
        "Same as Windows" => WindowsIsLight(),
        _ => false,
    };

    private static bool WindowsIsLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1; }
        catch (Exception ex) when (ex is System.Security.SecurityException or System.IO.IOException or UnauthorizedAccessException) { return false; }
    }

    public static Color Of(Color c)
    {
        int max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        if (!Light || max == 0) return c;
        // Panels let a little of the picture through; white ones would look grey over a dark film, so they barely do.
        if (max - min <= 10) { return c.A is >= 0xD0 and < 0xFF && max < 0x20 ? Color.FromArgb(0xFC, 0xFF, 0xFF, 0xFF) : Solid(c.A, Grey((max + min) / 2)); }
        // A dark tint (the accent's dim fill, a warm panel) becomes a pale one of the same hue.
        if (max < 0x60) return Color.FromArgb(c.A, Pale(c.R, max), Pale(c.G, max), Pale(c.B, max));
        return c;
    }

    private static Color Solid(byte a, byte v) => Color.FromArgb(a, v, v, v);

    private static byte Pale(int channel, int max) => (byte)Math.Round(255 - (255 - channel * 255.0 / max) * 0.2);

    private static byte Grey(int v)
    {
        for (int i = 1; i < Curve.Length; i++)
        {
            if (v > Curve[i].Dark) continue;
            var (a, b) = (Curve[i - 1], Curve[i]);
            return (byte)Math.Round(a.Light + (b.Light - a.Light) * (double)(v - a.Dark) / (b.Dark - a.Dark));
        }
        return 0;
    }

    public static Color Of(string hex) => Of((Color)ColorConverter.ConvertFromString(hex)!);

    public static Color Of(byte r, byte g, byte b) => Of(Color.FromRgb(r, g, b));

    /// <summary>The same drawing in the light theme's greys (an icon).</summary>
    public static void Apply(Drawing d)
    {
        if (d is DrawingGroup g) foreach (var child in g.Children) Apply(child);
        else if (d is GeometryDrawing gd)
        {
            if (gd.Brush is SolidColorBrush fill && Of(fill.Color) != fill.Color) gd.Brush = new SolidColorBrush(Of(fill.Color)) { Opacity = fill.Opacity };
            if (gd.Pen is { Brush: SolidColorBrush stroke } pen && Of(stroke.Color) != stroke.Color)
            {
                var copy = pen.CloneCurrentValue();
                copy.Brush = new SolidColorBrush(Of(stroke.Color)) { Opacity = stroke.Opacity };
                gd.Pen = copy;
            }
        }
    }
}

/// <summary>A colour of the dark design in XAML, turned for the light theme: {ctl:Tone #191919}.</summary>
public sealed class ToneExtension(string hex) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services)
    {
        var color = Tone.Of(hex);
        if (services.GetService(typeof(IProvideValueTarget)) is IProvideValueTarget { TargetProperty: DependencyProperty p } && p.PropertyType == typeof(Color)) return color;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
