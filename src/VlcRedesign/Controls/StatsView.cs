using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace VlcRedesign.Controls;

/// <summary>
/// What the statistics overlay shows: one immutable sample. Text that is <c>null</c> means "Unavailable"; a section
/// whose measurement does not exist (no video, no audio) is left out rather than shown as zero.
/// </summary>
public sealed record StatsSnapshot
{
    public string State { get; init; } = "Nothing playing";
    public bool HasVideo { get; init; }
    public string? Resolution { get; init; }       // "3840 × 2160" (decoded picture)
    public string? Codec { get; init; }            // "HEVC"
    public string? Output { get; init; }           // "converted 1920 × 1080"
    public string? SourceFps { get; init; }        // "59.94"
    public string? ShownFps { get; init; }         // "59.9" measured; null while not measurable
    public string Rate { get; init; } = "1×";
    public double BitrateKbps { get; init; } = double.NaN;
    public double[] BitrateHistory { get; init; } = [];   // oldest first, kb/s, NaN = no sample
    public long Delivered { get; init; }       // pictures libVLC handed to the player
    public long Converted { get; init; }
    public long Presented { get; init; }
    public long Startup { get; init; }
    public long Seek { get; init; }
    public long Unexpected { get; init; }      // dropped in the player outside startup and seek flushes
    public long Sampled { get; init; }
    public long LibVlcLate { get; init; }      // dropped as late by libVLC outside startup and seek flushes
    public long Skipped { get; init; }         // never delivered (estimated from media time) outside startup and seeks
    public string Decoder { get; init; } = "Unavailable";
    public string? DecoderDetail { get; init; }
    public DecoderKind DecoderKind { get; init; }
    public string Renderer { get; init; } = "";
    public double CpuPercent { get; init; } = double.NaN;
    public string? Memory { get; init; }
    public bool HasAudio { get; init; }
    public string? AudioFormat { get; init; }     // "AAC · 48 kHz · 2 ch"
    public long AudioPlayed { get; init; }
    public long AudioLost { get; init; }          // outside startup and seek flushes
    public long AudioLostExpected { get; init; }  // at startup or in a seek flush
    public long AudioGaps { get; init; }          // silence played or buffers flushed by libVLC, outside startup and seeks
    public long AudioGapsExpected { get; init; }
    public string Window { get; init; } = "";
}

public enum DecoderKind { Unknown, Hardware, Software }

/// <summary>
/// The statistics overlay, drawn in one pass: a header (picture size, codec, frame rates), the input bitrate with a
/// 30-second sparkline, a frame-health ring next to the decode → convert → present pipeline and its loss tags, process
/// gauges and the decoder that libVLC reported, and an audio-buffer strip. Every section uses a different device;
/// nothing is a ruled list. <see cref="Compact"/> keeps only the header strip for small pictures (mini player).
/// </summary>
public sealed class StatsView : FrameworkElement
{
    public const double FullWidth = 344;
    private const double Pad = 18;
    private static readonly Brush Bright = Kit.Frozen("#EAEAEA");
    // Small text keeps at least 4.5:1 on the panel over a white picture (#1A1A1A) and on its chip fills: the theme's
    // Fg3 caption grey measures 3.3:1 there, so captions use Fg2 (5.4:1); loss red is lifted from #E5534B (4.35:1 on
    // its dark red chip) to 5.3:1.
    private static readonly Brush Caption = Kit.Fg2;
    private static readonly Brush Loss = Kit.Frozen("#F06A62");
    private static readonly Brush LossDim = Kit.Frozen("#3A1614");
    private static readonly Brush Good = Kit.Frozen("#5FB878");
    private static readonly Brush Expected = Kit.Frozen("#5A5A5A");
    private static readonly Brush SparkFill = Kit.AccentWash;
    private static readonly Pen SparkPen = new(Kit.Accent, 1.5) { LineJoin = PenLineJoin.Round };   // unfrozen: the accent can change
    private static readonly Typeface Regular = new(Kit.Inter, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface Semi = new(Kit.Inter, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private StatsSnapshot _s = new();
    private bool _compact;

    public StatsView() => IsHitTestVisible = false;

    /// <summary>Time the last OnRender took, in Stopwatch ticks (overlay cost measurement).</summary>
    public long LastRenderTicks { get; private set; }

    public StatsSnapshot Snapshot
    {
        get => _s;
        set
        {
            int rows = value.HasVideo ? TagRows(value) : 0;
            bool reshape = value.HasVideo != _s.HasVideo || value.HasAudio != _s.HasAudio || rows != _tagRows;
            _s = value;
            _tagRows = rows;
            if (reshape) InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public bool Compact
    {
        get => _compact;
        set
        {
            if (_compact == value) return;
            _compact = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Space the drawn content leaves at the bottom for the copy button (full layout only).</summary>
    public const double FooterHeight = 44;

    private const double HeaderH = 70, BitrateH = 74, HealthH = 100, TagRowH = 22, SystemH = 92, AudioH = 52, CompactH = 52;
    private const double StagesX = Pad + 74;
    private int _tagRows;

    /// <summary>The health section grows by a row for each extra row of loss tags.</summary>
    private double HealthHeight => HealthH + Math.Max(0, _tagRows - 1) * TagRowH;

    /// <summary>Height of the full layout for the current sections (placement decides between full and compact).</summary>
    public double FullHeight => Pad + HeaderH + BitrateH + (_s.HasVideo ? HealthHeight : 0) + SystemH + (_s.HasAudio ? AudioH : 0) + FooterHeight;

    protected override Size MeasureOverride(Size available)
    {
        if (_compact) return new Size(250, CompactH);
        return new Size(FullWidth, FullHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRoundedRectangle(Kit.PanelFill, null, new Rect(0, 0, w, h), 14, 14);
        if (_compact) RenderCompact(dc, w);
        else
        {
            double y = Pad;
            y = Header(dc, y, w);
            y = Bitrate(dc, y, w);
            if (_s.HasVideo) y = Health(dc, y, w);
            y = SystemGauges(dc, y, w);
            if (_s.HasAudio) y = Audio(dc, y, w);
            // The window line sits in the footer, left of the copy button.
            Draw(dc, _s.Window, 10.5, Caption, Pad, h - FooterHeight + 14, maxWidth: w - Pad - 150);
        }
        // Texts drawn this time are kept for the next render; the rest are let go.
        (_texts, _drawn) = (_drawn, _texts);
        _drawn.Clear();
        LastRenderTicks = System.Diagnostics.Stopwatch.GetTimestamp() - start;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        _texts.Clear();
        _drawn.Clear();
        _tagWidths.Clear();
        _pixelsPerDip = newDpi.PixelsPerDip;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ sections

    private double Header(DrawingContext dc, double y, double w)
    {
        if (!_s.HasVideo)
        {
            var title = Draw(dc, _s.State, 18, Bright, Pad, y, semi: true);
            Draw(dc, _s.HasAudio ? "Audio only · no video track" : "No video", 12, Caption, Pad, y + title.Height + 4);
            return y + HeaderH;
        }
        var res = Draw(dc, _s.Resolution ?? "Unavailable", 20, Bright, Pad, y, semi: true);
        double x = Pad + res.WidthIncludingTrailingWhitespace + 10;
        if (_s.Codec is { } codec) x += Chip(dc, codec, x, y + 4, Kit.AccentDim, Kit.Accent) + 6;
        if (_s.State != "Playing") Chip(dc, _s.State, x, y + 4, Kit.Raised, Kit.Fg1);
        // Source rate → what reached the screen, and the speed: three different facts, three weights.
        string src = _s.SourceFps is { } f ? f + " fps source" : "source fps unavailable";
        string shown = _s.ShownFps is { } s ? s + " fps shown" : _s.State == "Playing" ? "measuring…" : _s.State.ToLowerInvariant();
        var line = Draw(dc, $"{src}  →  {shown}", 12, Kit.Fg2, Pad, y + res.Height + 5);
        Draw(dc, _s.Rate, 12, Kit.Accent, Pad + line.WidthIncludingTrailingWhitespace + 10, y + res.Height + 5, semi: true);
        if (_s.Output is { } output) Draw(dc, output, 10.5, Caption, Pad, y + res.Height + 22);
        return y + HeaderH;
    }

    private double Bitrate(DrawingContext dc, double y, double w)
    {
        bool known = double.IsFinite(_s.BitrateKbps);
        string value = !known ? "—" : _s.BitrateKbps >= 1000 ? (_s.BitrateKbps / 1000).ToString(_s.BitrateKbps >= 100_000 ? "0" : "0.0", Inv) : _s.BitrateKbps.ToString("0", Inv);
        string unit = !known ? "bitrate unavailable" : _s.BitrateKbps >= 1000 ? "Mb/s in" : "kb/s in";
        var big = Draw(dc, value, 30, Bright, Pad, y, semi: true);
        Draw(dc, unit, 11, Caption, Pad + big.WidthIncludingTrailingWhitespace + 6, y + big.Baseline - 12);

        // Sparkline: the last 30 s on the right; its own peak sets the scale, labelled so the shape can be read.
        var area = new Rect(w - Pad - 150, y + 4, 150, 34);
        Sparkline(dc, area);
        double peak = _s.BitrateHistory.Where(double.IsFinite).DefaultIfEmpty(0).Max();
        string peakText = peak <= 0 ? "30 s" : $"30 s · peak {(peak >= 1000 ? (peak / 1000).ToString("0.0", Inv) + " Mb/s" : peak.ToString("0", Inv) + " kb/s")}";
        var p = Text(peakText, 10, Caption);
        Put(dc, p, new Point(area.Right - p.Width, area.Bottom + 4));
        return y + BitrateH;
    }

    private void Sparkline(DrawingContext dc, Rect area)
    {
        var data = _s.BitrateHistory;
        dc.DrawRoundedRectangle(Kit.HeaderFill, null, area, 5, 5);
        if (data.Length < 2) return;
        double peak = 0;
        foreach (var v in data) if (double.IsFinite(v) && v > peak) peak = v;
        if (peak <= 0) return;
        double step = area.Width / (data.Length - 1), top = area.Top + 4, span = area.Height - 6;
        var line = new StreamGeometry();
        var fill = new StreamGeometry();
        using (var l = line.Open())
        using (var f = fill.Open())
        {
            bool open = false;
            Point last = default;
            for (int i = 0; i < data.Length; i++)
            {
                if (!double.IsFinite(data[i])) continue;
                var pt = new Point(area.Left + i * step, top + span * (1 - data[i] / peak));
                if (!open) { l.BeginFigure(pt, false, false); f.BeginFigure(new Point(pt.X, area.Bottom - 2), true, true); f.LineTo(pt, false, false); open = true; }
                else { l.LineTo(pt, true, true); f.LineTo(pt, false, false); }
                last = pt;
            }
            if (open) f.LineTo(new Point(last.X, area.Bottom - 2), false, false);
        }
        line.Freeze();
        fill.Freeze();
        dc.DrawGeometry(SparkFill, null, fill);
        dc.DrawGeometry(null, SparkPen, line);
        for (int i = data.Length - 1; i >= 0; i--)
            if (double.IsFinite(data[i]))
            {
                dc.DrawEllipse(Kit.Accent, null, new Point(area.Left + i * step, top + span * (1 - data[i] / peak)), 2.5, 2.5);
                break;
            }
    }

    private double Health(DrawingContext dc, double y, double w)
    {
        // Ring: everything that reached the converter in this window. Presented in accent, losses with a known cause
        // (opening, seek flushes) in grey, unexplained losses in red. Sampling at >1× is not a loss and not drawn.
        var c = new Point(Pad + 30, y + 34);
        const double r = 26;
        long expected = _s.Startup + _s.Seek, unexpected = _s.Unexpected + _s.LibVlcLate + _s.Skipped, total = _s.Presented + expected + unexpected;
        dc.DrawEllipse(null, Pen(Kit.Tick, 6), c, r, r);
        if (total > 0)
        {
            double a = 0;
            a = Arc(dc, c, r, a, _s.Presented / (double)total, Kit.Accent);
            a = Arc(dc, c, r, a, expected / (double)total, Expected);
            Arc(dc, c, r, a, unexpected / (double)total, Loss);
        }
        var n = Text(unexpected.ToString("N0", Inv), 16, unexpected > 0 ? Loss : Bright, semi: true);
        Put(dc, n, new Point(c.X - n.Width / 2, c.Y - n.Height / 2 - 5));
        var lost = Text("lost", 9.5, Caption);
        Put(dc, lost, new Point(c.X - lost.Width / 2, c.Y + 5));

        // Pipeline: libVLC → convert → present, counts big, stage names small.
        double x = StagesX, colW = (w - Pad - x) / 3;
        string[] names = ["from libVLC", "converted", "presented"];
        long[] values = [_s.Delivered, _s.Converted, _s.Presented];
        for (int i = 0; i < 3; i++)
        {
            double cx = x + i * colW;
            Draw(dc, Abbrev(values[i]), 15, i == 2 ? Bright : Kit.Fg1, cx, y + 2, semi: true);
            Draw(dc, names[i], 10, Caption, cx, y + 23);
            if (i < 2) Draw(dc, "›", 15, Caption, cx + colW - 12, y + 1);
        }

        // Loss tags: only the causes that occurred, each with its own colour; "none" when the window is clean.
        double tx = x, ty = y + 50;
        foreach (var (text, fill, fg) in Tags(_s))
        {
            double tw = TagWidth(text);
            if (tx > x && tx + tw + 16 > w - Pad) { tx = x; ty += TagRowH; }
            var t = Text(text, 10.5, fg, semi: true);
            dc.DrawRoundedRectangle(fill, null, new Rect(tx, ty, tw + 14, 19), 9.5, 9.5);
            Put(dc, t, new Point(tx + 7 + (tw - t.Width) / 2, ty + (19 - t.Height) / 2));
            tx += tw + 20;
        }
        return y + HealthHeight;
    }

    private static List<(string Text, Brush Fill, Brush Fg)> Tags(StatsSnapshot s)
    {
        var tags = new List<(string, Brush, Brush)>();
        if (s.Unexpected > 0) tags.Add(($"{s.Unexpected:N0} dropped in player", LossDim, Loss));
        if (s.LibVlcLate > 0) tags.Add(($"{s.LibVlcLate:N0} late in libVLC", LossDim, Loss));
        if (s.Skipped > 0) tags.Add(($"≈{s.Skipped:N0} never delivered", LossDim, Loss));
        if (s.Seek > 0) tags.Add(($"{s.Seek:N0} seek flush", Kit.Raised, Kit.Fg1));
        if (s.Startup > 0) tags.Add(($"{s.Startup:N0} startup", Kit.Raised, Kit.Fg1));
        if (s.Sampled > 0) tags.Add(($"{s.Sampled:N0} sampled to refresh", Kit.AccentDim, Kit.Accent));
        if (tags.Count == 0) tags.Add(("no frames lost", Kit.Raised, Good));
        return tags;
    }

    /// <summary>Rows the loss tags wrap into, laid out as <see cref="Health"/> draws them.</summary>
    private int TagRows(StatsSnapshot s)
    {
        double tx = StagesX;
        int rows = 1;
        foreach (var (text, _, _) in Tags(s))
        {
            double tw = TagWidth(text);
            if (tx > StagesX && tx + tw + 16 > FullWidth - Pad) { tx = StagesX; rows++; }
            tx += tw + 20;
        }
        return rows;
    }

    // Tag widths by text with every digit as 0: one measurement per digit count, and a pill keeps its width while its
    // count ticks (a count that changes every sample would otherwise be laid out twice a second just to place it).
    private readonly Dictionary<string, double> _tagWidths = [];

    private double TagWidth(string text)
    {
        var digits = text.ToCharArray();
        for (int i = 0; i < digits.Length; i++) if (char.IsAsciiDigit(digits[i])) digits[i] = '0';
        var key = new string(digits);
        if (_tagWidths.TryGetValue(key, out var width)) return width;
        if (_pixelsPerDip == 0) _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // Never narrower than the text itself, whatever its digits.
        width = Math.Max(new FormattedText(key, Inv, FlowDirection.LeftToRight, Semi, 10.5, Kit.Fg1, _pixelsPerDip).Width,
            Text(text, 10.5, Kit.Fg1, semi: true).Width);
        _tagWidths[key] = width;
        return width;
    }

    private double SystemGauges(DrawingContext dc, double y, double w)
    {
        // Decoder: a status dot (green observed hardware, accent software, grey unknown) and what libVLC said.
        Brush dot = _s.DecoderKind switch { DecoderKind.Hardware => Good, DecoderKind.Software => Kit.Accent, _ => Kit.KnobOff };
        dc.DrawEllipse(dot, null, new Point(Pad + 4, y + 9), 4, 4);
        Draw(dc, _s.Decoder, 12.5, Bright, Pad + 14, y, semi: true, maxWidth: w - Pad * 2 - 14);
        Draw(dc, _s.DecoderDetail ?? "", 10.5, Caption, Pad + 14, y + 18, maxWidth: w - Pad * 2 - 14);

        // CPU as a filled bar (share of all cores), memory as a figure; renderer as a caption beside them.
        double gy = y + 46, bar = 92;
        Draw(dc, "CPU", 10, Caption, Pad, gy + 1);
        var track = new Rect(Pad + 28, gy + 5, bar, 6);
        dc.DrawRoundedRectangle(Kit.Tick, null, track, 3, 3);
        if (double.IsFinite(_s.CpuPercent))
        {
            double f = Math.Clamp(_s.CpuPercent / 100, 0, 1);
            if (f > 0) dc.DrawRoundedRectangle(_s.CpuPercent > 85 ? Loss : Kit.Accent, null, new Rect(track.X, track.Y, Math.Max(6, bar * f), 6), 3, 3);
        }
        Draw(dc, double.IsFinite(_s.CpuPercent) ? _s.CpuPercent.ToString("0", Inv) + "%" : "Unavailable", 11, Kit.Fg1, track.Right + 8, gy, semi: true);
        Draw(dc, _s.Memory is { } m ? m + " private" : "memory unavailable", 11, Kit.Fg1, Pad + 190, gy, semi: true, maxWidth: w - Pad - 190);
        Draw(dc, _s.Renderer, 10, Caption, Pad, gy + 17, maxWidth: w - Pad * 2);
        return y + SystemH;
    }

    private double Audio(DrawingContext dc, double y, double w)
    {
        Draw(dc, _s.AudioFormat ?? "Audio", 12, Kit.Fg1, Pad, y, semi: true, maxWidth: w - Pad * 2);
        // Buffer strip: 24 cells, the share of buffers played on time in accent and any lost ones in red at the end.
        // Losses at startup or in a seek flush are grey, others red; each kind that occurred gets at least one cell.
        long all = _s.AudioPlayed + _s.AudioLost + _s.AudioLostExpected;
        int Cells(long n) => all == 0 || n == 0 ? 0 : Math.Max(1, (int)Math.Round(24 * n / (double)all));
        int cells = 24, lostCells = Cells(_s.AudioLost), expectedCells = Cells(_s.AudioLostExpected);
        double cw = (w - Pad * 2 - 120) / cells;
        for (int i = 0; i < cells; i++)
        {
            Brush b = all == 0 ? Kit.Tick : i >= cells - lostCells ? Loss : i >= cells - lostCells - expectedCells ? Expected : Kit.AccentKnob;
            dc.DrawRoundedRectangle(b, null, new Rect(Pad + i * cw, y + 22, cw - 2, 10), 2, 2);
        }
        bool bad = _s.AudioLost + _s.AudioGaps > 0;
        string text = bad ? (_s.AudioGaps > 0 ? $"{_s.AudioGaps:N0} gap{(_s.AudioGaps == 1 ? "" : "s")} · {_s.AudioLost:N0} lost" : $"{_s.AudioLost:N0} lost of {all:N0}")
            : _s.AudioLostExpected + _s.AudioGapsExpected > 0 ? $"{_s.AudioLostExpected:N0} lost at start/seek" : $"{_s.AudioPlayed:N0} buffers, 0 lost";
        Draw(dc, text, 10.5, bad ? Loss : Caption, w - Pad - 112, y + 20, maxWidth: 112);
        return y + AudioH;
    }

    private void RenderCompact(DrawingContext dc, double w)
    {
        var c = new Point(30, CompactH / 2);
        long expected = _s.Startup + _s.Seek, unexpected = _s.Unexpected + _s.LibVlcLate + _s.Skipped, total = _s.Presented + expected + unexpected;
        dc.DrawEllipse(null, Pen(Kit.Tick, 4), c, 14, 14);
        if (total > 0)
        {
            double a = Arc(dc, c, 14, 0, _s.Presented / (double)total, Kit.Accent, 4);
            a = Arc(dc, c, 14, a, expected / (double)total, Expected, 4);
            Arc(dc, c, 14, a, unexpected / (double)total, Loss, 4);
        }
        string kbps = !double.IsFinite(_s.BitrateKbps) ? "—" : _s.BitrateKbps >= 1000 ? (_s.BitrateKbps / 1000).ToString("0.0", Inv) + " Mb/s" : _s.BitrateKbps.ToString("0", Inv) + " kb/s";
        var top = Draw(dc, kbps, 15, Bright, 54, 8, semi: true);
        string sub = _s.HasVideo ? $"{_s.Resolution} · {_s.Codec} · {unexpected:N0} lost" : _s.State;
        Draw(dc, sub, 10.5, unexpected > 0 ? Loss : Caption, 54, 8 + top.Height + 1, maxWidth: w - 64);
    }

    // ------------------------------------------------------------------ drawing helpers

    private static double Arc(DrawingContext dc, Point c, double r, double from, double share, Brush brush, double thickness = 6)
    {
        if (share <= 0) return from;
        double to = Math.Min(1, from + share);
        if (to - from >= 0.999) { dc.DrawEllipse(null, Pen(brush, thickness), c, r, r); return to; }
        Point P(double f) => new(c.X + r * Math.Sin(2 * Math.PI * f), c.Y - r * Math.Cos(2 * Math.PI * f));
        // A visible minimum so a single lost frame among thousands still shows as a mark.
        if ((to - from) * 2 * Math.PI * r < 2) to = Math.Min(1, from + 2 / (2 * Math.PI * r));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(from), false, false);
            ctx.ArcTo(P(to), new Size(r, r), 0, to - from > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, Pen(brush, thickness), g);
        return to;
    }

    private static readonly Dictionary<(Brush, double), Pen> Pens = [];

    private static Pen Pen(Brush brush, double thickness)
    {
        if (Pens.TryGetValue((brush, thickness), out var pen)) return pen;
        pen = new Pen(brush, thickness);
        if (brush.IsFrozen) pen.Freeze();   // an accent brush must stay changeable
        return Pens[(brush, thickness)] = pen;
    }

    private double Chip(DrawingContext dc, string text, double x, double y, Brush fill, Brush fg)
    {
        var t = Text(text, 10.5, fg, semi: true);
        dc.DrawRoundedRectangle(fill, null, new Rect(x, y, t.Width + 14, 19), 5, 5);
        Put(dc, t, new Point(x + 7, y + (19 - t.Height) / 2));
        return t.Width + 14;
    }

    private Shaped Draw(DrawingContext dc, string text, double size, Brush fg, double x, double y, bool semi = false, double maxWidth = 0)
    {
        var t = Text(text, size, fg, semi, maxWidth);
        Put(dc, t, new Point(x, y));
        return t;
    }

    private static void Put(DrawingContext dc, Shaped t, Point at)
    {
        dc.PushTransform(new TranslateTransform(at.X, at.Y));
        dc.DrawDrawing(t.Drawing);
        dc.Pop();
    }

    /// <summary>
    /// A text laid out once and recorded as a frozen drawing: FormattedText lays its lines out again on every DrawText,
    /// so drawing the recording is what makes an unchanged label nearly free on the next sample.
    /// </summary>
    private sealed class Shaped(FormattedText text, bool freeze)
    {
        private Drawing? _drawing;
        public double Width => text.Width;
        public double Height => text.Height;
        public double WidthIncludingTrailingWhitespace => text.WidthIncludingTrailingWhitespace;
        public double Baseline => text.Baseline;

        public Drawing Drawing
        {
            get
            {
                if (_drawing != null) return _drawing;
                var group = new DrawingGroup();
                using (var dc = group.Open()) dc.DrawText(text, new Point());
                if (freeze) group.Freeze();   // not with an accent brush: freezing would freeze it too
                return _drawing = group;
            }
        }
    }

    // Texts by content and style; what a render did not draw is let go after it.
    private Dictionary<(string, double, Brush, bool, double), Shaped> _texts = [], _drawn = [];
    private double _pixelsPerDip;

    private Shaped Text(string text, double size, Brush fg, bool semi = false, double maxWidth = 0)
    {
        var key = (text, size, fg, semi, maxWidth);
        if (_drawn.TryGetValue(key, out var shaped)) return shaped;
        if (!_texts.Remove(key, out shaped))
        {
            if (_pixelsPerDip == 0) _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var t = new FormattedText(text, Inv, FlowDirection.LeftToRight, semi ? Semi : Regular, size, fg, _pixelsPerDip);
            if (maxWidth > 0)
            {
                t.MaxTextWidth = maxWidth;
                t.MaxLineCount = 1;
                t.Trimming = TextTrimming.CharacterEllipsis;
            }
            shaped = new Shaped(t, fg.IsFrozen);
        }
        _drawn[key] = shaped;
        return shaped;
    }

    private static string Abbrev(long n) => n >= 1_000_000 ? (n / 1e6).ToString("0.0", Inv) + "M" : n >= 100_000 ? (n / 1e3).ToString("0", Inv) + "k" : n.ToString("N0", Inv);
}
