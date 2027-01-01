using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VlcRedesign.Controls;

/// <summary>
/// Figma "range" (frame 061): 16px #090909 r6 track, 12px #371F06 r4 fill from <see cref="Origin"/> to the value,
/// 8x24 #AB6314 r4 thumb. Optional tick marks every <see cref="TickStep"/>.
/// Keyboard: arrows step by <see cref="KeyStep"/>, Page Up/Down by ten steps, Home/End to the ends; a double-click
/// returns to <see cref="ResetValue"/> when one is set.
/// </summary>
public sealed class PanelSlider : FrameworkElement
{
    private const double TrackHeight = 16, ThumbWidth = 8, ThumbHeight = 24, Inset = 2;
    private static readonly Pen FocusPen = MakeFocusPen();
    private bool _dragging;
    private double _value;

    public PanelSlider()
    {
        Height = ThumbHeight;
        Cursor = Cursors.Hand;
        Focusable = true;
        FocusVisualStyle = null;
    }

    private static Pen MakeFocusPen()
    {
        var pen = new Pen(Kit.AccentKnob, 1.5);   // unfrozen: the accent can change
        return pen;
    }

    public double Minimum { get; init; }
    public double Maximum { get; init; } = 1;
    public double Origin { get; init; }
    public double TickStep { get; init; }
    public double SnapStep { get; init; }

    /// <summary>Arrow-key step; defaults to <see cref="SnapStep"/>, else a hundredth of the range.</summary>
    public double KeyStep { get; init; }

    /// <summary>Value a double-click returns to (the neutral value); null = no double-click reset.</summary>
    public double? ResetValue { get; init; }

    /// <summary>Text for the value readout beside the label (see MainWindow.SliderBlock); null = no readout.</summary>
    public Func<double, string>? Format { get; init; }

    public double Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, Minimum, Maximum);
            InvalidateVisual();
        }
    }

    /// <summary>Raised while dragging, on click, on a keyboard step and on a double-click reset.</summary>
    public event EventHandler<double>? ValueChanged;

    private double Step => KeyStep > 0 ? KeyStep : SnapStep > 0 ? SnapStep : (Maximum - Minimum) / 100;

    private double XFor(double v) =>
        Inset + ThumbWidth / 2 + (ActualWidth - 2 * Inset - ThumbWidth) * (v - Minimum) / (Maximum - Minimum);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, top = (ThumbHeight - TrackHeight) / 2;
        if (w <= 0) return;
        dc.DrawRoundedRectangle(Kit.Field, IsKeyboardFocused ? FocusPen : null, new Rect(0, top, w, TrackHeight), 6, 6);

        if (TickStep > 0)
        {
            for (double t = Minimum + TickStep; t < Maximum - TickStep / 2; t += TickStep)
            {
                double x = Math.Round(XFor(t)) + 0.5;
                dc.DrawRectangle(Kit.Tick, null, new Rect(x - 0.5, top + 5, 1, TrackHeight - 10));
            }
        }

        double x0 = XFor(Math.Clamp(Origin, Minimum, Maximum)), x1 = XFor(_value);
        double left = Math.Min(x0, x1) - ThumbWidth / 2, right = Math.Max(x0, x1) + ThumbWidth / 2;
        dc.DrawRoundedRectangle(Kit.AccentDim, null, new Rect(left, top + Inset, right - left, TrackHeight - 2 * Inset), 4, 4);
        dc.DrawRoundedRectangle(Kit.AccentKnob, null, new Rect(x1 - ThumbWidth / 2, 0, ThumbWidth, ThumbHeight), 4, 4);
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters p) =>
        new PointHitTestResult(this, p.HitPoint);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount == 2 && ResetValue is { } reset)
        {
            Set(reset);
            return;
        }
        _dragging = CaptureMouse();
        Update(e.GetPosition(this).X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging) Update(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        _dragging = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        double? target = e.Key switch
        {
            Key.Left or Key.Down => _value - Step,
            Key.Right or Key.Up => _value + Step,
            Key.PageDown => _value - 10 * Step,
            Key.PageUp => _value + 10 * Step,
            Key.Home => Minimum,
            Key.End => Maximum,
            _ => null,
        };
        if (target is not { } v) return;
        e.Handled = true;
        // Land on the step grid so repeated presses give round numbers (1.25, not 1.2499999).
        Set(Math.Round(v / Step) * Step);
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e) => InvalidateVisual();

    private void Set(double v)
    {
        double old = _value;
        Value = Math.Round(v, 6);
        if (_value != old) ValueChanged?.Invoke(this, _value);
    }

    private void Update(double x)
    {
        double span = ActualWidth - 2 * Inset - ThumbWidth;
        if (span <= 0) return;
        double v = Minimum + (x - Inset - ThumbWidth / 2) / span * (Maximum - Minimum);
        if (SnapStep > 0) v = Math.Round(v / SnapStep) * SnapStep;
        Value = v;
        ValueChanged?.Invoke(this, Value);
    }
}
