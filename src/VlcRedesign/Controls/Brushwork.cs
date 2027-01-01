using System.Windows;
using System.Windows.Media;

namespace VlcRedesign.Controls;

/// <summary>Gradient and picture brushes, frozen. One place, because the Linux and macOS toolkit makes them another way.</summary>
internal static class Brushwork
{
    /// <summary>The middle of an element, as the point its transform turns or scales it round.</summary>
    public static Point Middle => new(0.5, 0.5);

    private static Brush Done(Brush b)
    {
        b.Freeze();
        return b;
    }

    private static GradientStopCollection Stops(IEnumerable<GradientStop> stops) => [.. stops];

    /// <summary>Across the shape at an angle: 0 left to right, 90 top to bottom.</summary>
    public static Brush Linear(Color a, Color b, double angle) => Done(new LinearGradientBrush(a, b, angle));
    public static Brush Linear(IEnumerable<GradientStop> stops, double angle) => Done(new LinearGradientBrush(Stops(stops), angle));

    /// <summary>From one point to another, in the drawing's own pixels.</summary>
    public static Brush LinearAt(IEnumerable<GradientStop> stops, Point from, Point to) =>
        Done(new LinearGradientBrush(Stops(stops), from, to) { MappingMode = BrushMappingMode.Absolute });

    /// <summary>From the middle of the shape to its edges.</summary>
    public static Brush Radial(IEnumerable<GradientStop> stops) => Done(new RadialGradientBrush(Stops(stops)));
    public static Brush Radial(Color a, Color b) => Done(new RadialGradientBrush(a, b));
    public static Brush Radial(Color a, Color b, Point origin) => Done(new RadialGradientBrush(a, b) { GradientOrigin = origin });

    /// <summary>Round a point, in the drawing's own pixels.</summary>
    public static Brush RadialAt(IEnumerable<GradientStop> stops, Point centre, double radius) => Done(new RadialGradientBrush(Stops(stops))
    {
        MappingMode = BrushMappingMode.Absolute, Center = centre, GradientOrigin = centre, RadiusX = radius, RadiusY = radius,
    });

    /// <summary>A picture filling the shape, its overhang cut off.</summary>
    public static Brush Picture(ImageSource image) => Done(new ImageBrush(image) { Stretch = Stretch.UniformToFill });
}
