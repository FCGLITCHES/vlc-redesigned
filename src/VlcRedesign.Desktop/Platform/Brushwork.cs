using Avalonia;
using Avalonia.Media;

namespace VlcRedesign.Controls;

/// <summary>Gradient and picture brushes.</summary>
internal static class Brushwork
{
    /// <summary>The middle of an element, as the point its transform turns or scales it round.</summary>
    public static RelativePoint Middle => RelativePoint.Center;

    private static GradientStops Stops(IEnumerable<GradientStop> stops) => [.. stops.OrderBy(s => s.Offset)];
    private static GradientStops Stops(Color a, Color b) => [new GradientStop(a, 0), new GradientStop(b, 1)];

    private static IBrush Linear(GradientStops stops, double angle)
    {
        double r = angle * Math.PI / 180;
        return new LinearGradientBrush
        {
            GradientStops = stops, StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(Math.Round(Math.Cos(r), 6), Math.Round(Math.Sin(r), 6), RelativeUnit.Relative),
        };
    }

    /// <summary>Across the shape at an angle: 0 left to right, 90 top to bottom.</summary>
    public static IBrush Linear(Color a, Color b, double angle) => Linear(Stops(a, b), angle);
    public static IBrush Linear(IEnumerable<GradientStop> stops, double angle) => Linear(Stops(stops), angle);

    public static IBrush LinearAt(IEnumerable<GradientStop> stops, Point from, Point to) => new LinearGradientBrush
    {
        GradientStops = Stops(stops), StartPoint = new RelativePoint(from, RelativeUnit.Absolute), EndPoint = new RelativePoint(to, RelativeUnit.Absolute),
    };

    private static IBrush Radial(GradientStops stops, Point origin) => new RadialGradientBrush
    {
        GradientStops = stops, Center = RelativePoint.Center, GradientOrigin = new RelativePoint(origin, RelativeUnit.Relative),
        RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative), RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
    };

    public static IBrush Radial(IEnumerable<GradientStop> stops) => Radial(Stops(stops), new Point(0.5, 0.5));
    public static IBrush Radial(Color a, Color b) => Radial(Stops(a, b), new Point(0.5, 0.5));
    public static IBrush Radial(Color a, Color b, Point origin) => Radial(Stops(a, b), origin);

    public static IBrush RadialAt(IEnumerable<GradientStop> stops, Point centre, double radius) => new RadialGradientBrush
    {
        GradientStops = Stops(stops), Center = new RelativePoint(centre, RelativeUnit.Absolute), GradientOrigin = new RelativePoint(centre, RelativeUnit.Absolute),
        RadiusX = new RelativeScalar(radius, RelativeUnit.Absolute), RadiusY = new RelativeScalar(radius, RelativeUnit.Absolute),
    };

    /// <summary>A picture filling the shape, its overhang cut off.</summary>
    public static IBrush Picture(IImage image) =>
        new ImageBrush((image as System.Windows.Media.Imaging.BitmapImage)?.Bitmap ?? image as IImageBrushSource) { Stretch = Stretch.UniformToFill };
}
