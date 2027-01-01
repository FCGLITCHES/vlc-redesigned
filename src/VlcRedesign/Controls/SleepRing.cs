using System.Windows;
using System.Windows.Media;

namespace VlcRedesign.Controls;

/// <summary>
/// Sleep countdown ring: a dim track with an accent arc for the share still to run, emptying clockwise from the top.
/// <see cref="EndOfMedia"/> adds a small stop square in the middle (the timer ends with the item, not at a time).
/// </summary>
public sealed class SleepRing : FrameworkElement
{
    private static readonly Pen Track = MakePen(Kit.Tick);
    private static readonly Pen Arc = MakePen(Kit.Accent);   // left unfrozen: the accent can change
    private double _fraction = 1;
    private bool _endOfMedia;

    public SleepRing()
    {
        Width = Height = 26;
        IsHitTestVisible = false;
    }

    private static Pen MakePen(Brush brush)
    {
        var pen = new Pen(brush, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (brush.IsFrozen) pen.Freeze();
        return pen;
    }

    /// <summary>Share still to run, 0–1. Redraws only when the arc visibly moves.</summary>
    public double Fraction
    {
        get => _fraction;
        set
        {
            value = Math.Clamp(double.IsFinite(value) ? value : 1, 0, 1);
            if (Math.Abs(value - _fraction) < 0.002) return;
            _fraction = value;
            InvalidateVisual();
        }
    }

    public bool EndOfMedia
    {
        get => _endOfMedia;
        set
        {
            if (_endOfMedia == value) return;
            _endOfMedia = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight), r = size / 2 - 2;
        if (r <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, Track, c, r, r);
        if (_fraction >= 0.999) dc.DrawEllipse(null, Arc, c, r, r);
        else if (_fraction > 0.001)
        {
            // From 12 o'clock clockwise over the remaining share.
            double a = 2 * Math.PI * _fraction;
            var start = new Point(c.X, c.Y - r);
            var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, Arc, g);
        }
        if (_endOfMedia) dc.DrawRoundedRectangle(Kit.AccentKnob, null, new Rect(c.X - 3.5, c.Y - 3.5, 7, 7), 1.5, 1.5);
        else dc.DrawEllipse(Kit.AccentKnob, null, c, 2.5, 2.5);
    }
}
