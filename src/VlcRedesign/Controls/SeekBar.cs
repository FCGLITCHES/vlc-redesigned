using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace VlcRedesign.Controls;

/// <summary>
/// Figma "Controls" seek bar: a #090909 track (radius 6) with a #371F06 fill and an 8px #D37918 thumb,
/// both inset 2px and radius 4. The thumb's right edge is the fill's right edge.
/// With a <see cref="Waveform"/> (audio, Figma 009) the fill gives way to the sound's outline: 2px bars on a 5px pitch,
/// 2-14px tall, #AB6314 where played and #404040 ahead, under a 4x24 #D37918 thumb.
/// </summary>
public sealed class SeekBar : FrameworkElement
{
    public static readonly DependencyProperty PositionProperty = DependencyProperty.Register(
        nameof(Position), typeof(double), typeof(SeekBar),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush TrackBrush = Freeze(new SolidColorBrush(Tone.Of(0x09, 0x09, 0x09)));
    private static readonly Brush FillBrush = Kit.AccentDim;
    private static readonly Brush NotchBrush = Freeze(new SolidColorBrush(Tone.Of(0x1B, 0x1B, 0x1B)));
    private static readonly Brush ThumbBrush = Kit.Accent;
    private static readonly Brush PlayedBarBrush = Kit.AccentKnob;
    private static readonly Brush AheadBarBrush = Freeze(new SolidColorBrush(Tone.Of(0x40, 0x40, 0x40)));

    private static readonly Brush CueBrush = Freeze(new SolidColorBrush(Tone.Of(0x4A, 0x4A, 0x4A)));
    private static readonly Brush PlayedCueBrush = Kit.AccentKnob;

    private const double Inset = 2;
    private const double ThumbWidth = 8;

    public SeekBar()
    {
        Height = 28;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
        IsEnabledChanged += (_, _) => { Cursor = IsEnabled ? Cursors.Hand : null; InvalidateVisual(); };
    }

    /// <summary>Raised while the user clicks or drags, with the new position (0..1).</summary>
    public event EventHandler<double>? Seeking;

    /// <summary>Raised as the pointer moves over the bar, with the position under it (0..1).</summary>
    public event EventHandler<double>? Hovering;

    /// <summary>Raised when the pointer leaves the bar.</summary>
    public event EventHandler? HoverEnded;

    private IReadOnlyList<double> _marks = [];

    /// <summary>Chapter starts (0..1); each one cuts a notch through the track.</summary>
    public IReadOnlyList<double> Marks
    {
        get => _marks;
        set { _marks = value ?? []; InvalidateVisual(); }
    }

    private IReadOnlyList<(double Start, double End)> _cues = [];

    /// <summary>When the lines of the subtitle on screen show (0..1): thin marks along the bottom of the bar.</summary>
    public IReadOnlyList<(double Start, double End)> Cues
    {
        get => _cues;
        set { _cues = value ?? []; InvalidateVisual(); }
    }

    private (double Start, double? End)? _loop;

    /// <summary>The part that repeats (0..1); its end is null until it is chosen.</summary>
    public (double Start, double? End)? Loop
    {
        get => _loop;
        set { _loop = value; InvalidateVisual(); }
    }

    private float[]? _waveform;

    /// <summary>Loudness levels (0..1, or below 0 where not yet known) across the whole item; null for the plain bar.</summary>
    public float[]? Waveform
    {
        get => _waveform;
        set { _waveform = value; InvalidateVisual(); }
    }

    /// <summary>The bar position (0..1) for a point in the bar.</summary>
    public double FractionAt(double x) => Math.Clamp((x - Inset - ThumbWidth / 2) / Math.Max(1, ActualWidth - Inset * 2 - ThumbWidth), 0, 1);

    /// <summary>The x (in the bar) of a position, centred on where the thumb would be.</summary>
    public double XAt(double fraction) => Inset + ThumbWidth / 2 + Math.Clamp(fraction, 0, 1) * Math.Max(0, ActualWidth - Inset * 2 - ThumbWidth);

    public bool IsDragging { get; private set; }

    public double Position
    {
        get => (double)GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        dc.DrawRoundedRectangle(TrackBrush, null, new Rect(0, 0, w, h), 6, 6);
        // Nothing loaded: an empty track, no thumb to suggest there's somewhere to seek to.
        if (!IsEnabled) return;

        if (_waveform is { Length: > 0 } wave)
        {
            DrawWaveform(dc, wave, w, h);
            DrawLoop(dc, h);
            return;
        }

        double travel = Math.Max(0, w - Inset * 2 - ThumbWidth);
        double thumbLeft = Inset + Math.Clamp(Position, 0, 1) * travel;
        double inner = h - Inset * 2;
        dc.DrawRoundedRectangle(FillBrush, null, new Rect(Inset, Inset, thumbLeft + ThumbWidth - Inset, inner), 4, 4);
        // One mark per pixel column at most: a film has over a thousand lines.
        double drawn = -1;
        foreach (var (start, end) in _cues)
        {
            double x = Math.Max(Math.Floor(XAt(start)), drawn), right = Math.Max(x + 1, Math.Floor(XAt(end)));
            if (start >= 1 || right <= drawn) continue;
            dc.DrawRectangle(x < thumbLeft ? PlayedCueBrush : CueBrush, null, new Rect(x, h - 7, right - x, 3));
            drawn = right + 1;
        }
        // Chapter notches: a 2px gap of the control-bar colour cut through the whole bar, skipped under the thumb.
        foreach (var m in _marks)
        {
            if (m <= 0.001 || m >= 0.999) continue;
            double x = Math.Round(XAt(m)) - 1;
            if (x + 2 > thumbLeft - 1 && x < thumbLeft + ThumbWidth + 1) continue;
            dc.DrawRectangle(NotchBrush, null, new Rect(x, 0, 2, h));
        }
        dc.DrawRoundedRectangle(ThumbBrush, null, new Rect(thumbLeft, Inset, ThumbWidth, inner), 4, 4);
        DrawLoop(dc, h);
    }

    private void DrawLoop(DrawingContext dc, double h)
    {
        if (_loop is not { } loop) return;
        double a = Math.Round(XAt(loop.Start));
        if (loop.End is { } end)
        {
            double b = Math.Round(XAt(end));
            dc.DrawRectangle(Kit.AccentWash, null, new Rect(a, Inset, Math.Max(2, b - a), h - Inset * 2));
            dc.DrawRectangle(Kit.Accent, null, new Rect(b - 1, 0, 2, h));
        }
        dc.DrawRectangle(Kit.Accent, null, new Rect(a - 1, 0, 2, h));
    }

    private void DrawWaveform(DrawingContext dc, float[] wave, double w, double h)
    {
        const double Pitch = 5, Bar = 2, Pad = 6, ThumbW = 4;
        double thumbX = Math.Round(XAt(Position));
        double mid = Math.Round(h / 2);
        int bars = (int)((w - Pad * 2 + (Pitch - Bar)) / Pitch);
        for (int i = 0; i < bars; i++)
        {
            double x = Pad + i * Pitch;
            if (x + Bar > thumbX - ThumbW / 2 - 1 && x < thumbX + ThumbW / 2 + 1) continue;
            // The loudest slice under this bar.
            int from = (int)((long)i * wave.Length / bars), to = Math.Max(from + 1, (int)((long)(i + 1) * wave.Length / bars));
            float level = -1;
            for (int k = from; k < to && k < wave.Length; k++) level = Math.Max(level, wave[k]);
            double bh = level < 0 ? 2 : 2 + Math.Round(level * 6) * 2;
            dc.DrawRoundedRectangle(x + Bar <= thumbX ? PlayedBarBrush : AheadBarBrush, null, new Rect(x, mid - bh / 2, Bar, bh), 1, 1);
        }
        foreach (var m in _marks)
        {
            if (m <= 0.001 || m >= 0.999) continue;
            double x = Math.Round(XAt(m)) - 1;
            if (Math.Abs(x + 1 - thumbX) < ThumbW) continue;
            dc.DrawRectangle(NotchBrush, null, new Rect(x, 0, 2, h));
        }
        dc.DrawRoundedRectangle(ThumbBrush, null, new Rect(thumbX - ThumbW / 2, Inset, ThumbW, h - Inset * 2), 2, 2);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        IsDragging = true;
        CaptureMouse();
        SeekTo(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double x = e.GetPosition(this).X;
        if (IsDragging) SeekTo(x);
        Hovering?.Invoke(this, FractionAt(x));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (!IsDragging) HoverEnded?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsDragging) return;
        IsDragging = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        IsDragging = false;
        if (!IsMouseOver) HoverEnded?.Invoke(this, EventArgs.Empty);
    }

    private void SeekTo(double x)
    {
        Position = FractionAt(x);
        Seeking?.Invoke(this, Position);
    }

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}
