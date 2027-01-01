using System.Windows;
using System.Windows.Controls;

namespace VlcRedesign.Controls;

/// <summary>
/// Children left to right with a gap, keeping only those that fit whole on the one row (the rest are laid past the
/// edge and clipped away), as the home sections of Figma 007 show one row each.
/// </summary>
public sealed class OneRowPanel : Panel
{
    public double Gap { get; set; } = 20;

    public OneRowPanel() => ClipToBounds = true;

    protected override Size MeasureOverride(Size available)
    {
        double w = 0, h = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            w += (w > 0 ? Gap : 0) + c.DesiredSize.Width;
            h = Math.Max(h, c.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(available.Width) ? w : Math.Min(w, available.Width), h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        bool full = false;
        foreach (UIElement c in InternalChildren)
        {
            var size = c.DesiredSize;
            full |= x + size.Width > final.Width + 0.5;
            c.Arrange(new Rect(full ? final.Width + 1 : x, 0, size.Width, final.Height));
            x += size.Width + Gap;
        }
        return final;
    }
}
