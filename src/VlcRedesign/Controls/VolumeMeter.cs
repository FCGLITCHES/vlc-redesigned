using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VlcRedesign.Controls;

/// <summary>
/// Figma "volume" component (88x28): a dark wedge with a green→red gradient wedge revealed from the left.
/// Shapes, gradient stops and the per-level reveal widths (0%–200%) are taken from the component's variants.
/// With a lower <see cref="Maximum"/> the scale is stretched, so the limit always fills the wedge and every level
/// keeps its own colour: at a limit of 100% there is no red.
/// </summary>
public sealed class VolumeMeter : DrawnElement
{
    public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register(
        nameof(Volume), typeof(double), typeof(VolumeMeter),
        new FrameworkPropertyMetadata(100d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(VolumeMeter),
        new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsRender));

    // Variant level (%) → reveal width in px, from the component's mask sizes.
    private static readonly (double Level, double Width)[] Reveal =
    [
        (0, 1), (10, 7), (20, 14), (30, 20), (40, 26), (50, 33), (60, 41),
        (70, 48), (80, 53), (90, 58), (100, 63), (150, 75), (200, 88),
    ];

    private static readonly Geometry Track = Freeze(Geometry.Parse(
        "M3.59756 19.0454C1.55468 18.8388 0 17.119 0 15.0657V12.2975C0 10.2442 1.55467 8.52441 3.59756 8.31783" +
        "L85.6982 0.0155207C87.4654 -0.163183 89 1.2241 89 3.0003V24.363C89 26.1392 87.4654 27.5264 85.6982 27.3477" +
        "L3.59756 19.0454Z"), new TranslateTransform(0, 0.3184));

    private static readonly Geometry Level = Freeze(Geometry.Parse(
        "M1.79183 15.9675C0.773415 15.8609 0 15.0023 0 13.9783V10.5816C0 9.55761 0.773416 8.69903 1.79183 8.59245" +
        "L83.7918 0.0110748C84.9723 -0.112463 86 0.813294 86 2.00021V22.5597C86 23.7467 84.9723 24.6724 83.7918 24.5489" +
        "L1.79183 15.9675Z"), new TranslateTransform(1.5, 1.72));

    private static readonly Brush TrackBrush = FreezeBrush(new SolidColorBrush(Tone.Of(0x09, 0x09, 0x09)));
    private static readonly Brush ShadeBrush = FreezeBrush(new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)));
    private static Brush Gradient(double stretch) => Brushwork.LinearAt(
        [
            new GradientStop(Color.FromRgb(0x95, 0xD3, 0x18), 0),
            new GradientStop(Color.FromRgb(0xB2, 0xA9, 0x18), 0.578809),
            new GradientStop(Color.FromRgb(0xD3, 0x79, 0x18), 0.792379),
            new GradientStop(Color.FromRgb(0xFF, 0x37, 0x37), 1),
        ],
        // Gradient line x1=-2.5 → x2=87.5 in the 86px wedge's space, offset by its 1.5px placement.
        new Point(-1 * stretch, 0), new Point(89 * stretch, 0));

    private Brush _gradient = Gradient(1);
    private double _gradientStretch = 1;

    public VolumeMeter()
    {
        Width = 88;
        Height = 28;
        Cursor = Cursors.Hand;
    }

    /// <summary>Raised when the user changes the level (0–<see cref="Maximum"/>).</summary>
    public event EventHandler<double>? VolumeChanging;

    /// <summary>Volume in percent, 0–200 (VLC allows amplification above 100).</summary>
    public double Volume
    {
        get => (double)GetValue(VolumeProperty);
        set => SetValue(VolumeProperty, value);
    }

    /// <summary>The level at the right edge: Settings › Audio "Maximum volume", 100–200.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    private double Stretch => Reveal[^1].Width / WidthFor(Maximum);

    protected override void OnRender(DrawingContext dc)
    {
        double stretch = Stretch;
        if (stretch != _gradientStretch) (_gradient, _gradientStretch) = (Gradient(stretch), stretch);
        dc.DrawGeometry(TrackBrush, null, Track);
        dc.PushClip(new RectangleGeometry(new Rect(0, -2, Math.Min(Reveal[^1].Width, WidthFor(Volume) * stretch), 32)));
        dc.DrawGeometry(_gradient, null, Level);
        dc.DrawGeometry(ShadeBrush, null, Level);
        dc.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        SetFromX(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured) SetFromX(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Change(Volume + Math.Sign(e.Delta) * 5);
        e.Handled = true;
    }

    internal void SetFromX(double x) => Change(LevelFor(x / Stretch));

    private void Change(double level)
    {
        Volume = Math.Clamp(Math.Round(level), 0, Maximum);
        VolumeChanging?.Invoke(this, Volume);
    }

    private static double WidthFor(double level)
    {
        level = Math.Clamp(level, 0, 200);
        for (int i = 1; i < Reveal.Length; i++)
        {
            var (l0, w0) = Reveal[i - 1];
            var (l1, w1) = Reveal[i];
            if (level <= l1) return w0 + (w1 - w0) * (level - l0) / (l1 - l0);
        }
        return Reveal[^1].Width;
    }

    private static double LevelFor(double width)
    {
        width = Math.Clamp(width, Reveal[0].Width, Reveal[^1].Width);
        for (int i = 1; i < Reveal.Length; i++)
        {
            var (l0, w0) = Reveal[i - 1];
            var (l1, w1) = Reveal[i];
            if (width <= w1) return l0 + (l1 - l0) * (width - w0) / (w1 - w0);
        }
        return 200;
    }

    private static Geometry Freeze(Geometry g, Transform t)
    {
        var clone = g.Clone();
        clone.Transform = t;
        clone.Freeze();
        return clone;
    }

    private static Brush FreezeBrush(Brush b)
    {
        b.Freeze();
        return b;
    }
}
