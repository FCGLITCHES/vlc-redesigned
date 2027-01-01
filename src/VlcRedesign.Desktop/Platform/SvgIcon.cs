using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace VlcRedesign.Controls;

/// <summary>
/// Draws one of the icon SVGs from Assets/Icons as-is, at its native 24px frame. The icons use a small part of SVG
/// (groups, paths, rectangles, circles, one level of clip paths), which is read here.
/// </summary>
public sealed partial class SvgIcon : Image
{
    public static readonly StyledProperty<string?> GlyphProperty = AvaloniaProperty.Register<SvgIcon, string?>(nameof(Glyph));
    private static readonly Dictionary<string, DrawingImage> Cache = new();
    internal static bool FastLayout = true;

    protected override Type StyleKeyOverride => typeof(Image);

    public SvgIcon()
    {
        Width = 24;
        Height = 24;
        Stretch = Stretch.Fill;
    }

    public string? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == GlyphProperty) Source = string.IsNullOrEmpty(Glyph) ? null : Load(Glyph);
    }

    internal static void RememberStartupIcons() { }

    public static DrawingImage Load(string name)
    {
        if (Cache.TryGetValue(name, out var image)) return image;
        var uri = new Uri($"avares://VlcRedesign/Assets/Icons/{name}.svg");
        if (!AssetLoader.Exists(uri)) throw new InvalidOperationException($"Missing icon '{name}'.");
        XElement svg;
        using (var s = AssetLoader.Open(uri)) svg = XDocument.Load(s).Root!;
        var drawing = new DrawingGroup();
        var ids = svg.Descendants().Where(e => e.Attribute("id") != null).GroupBy(e => e.Attribute("id")!.Value).ToDictionary(g => g.Key, g => g.First());
        Read(svg, drawing, new Look(), ids);
        if (name != "logo")
        {
            if (Tone.Light) Tone.Apply(drawing);
            UseAccent(drawing);
        }
        // Pinned to the file's own frame, so the glyph's place inside it is kept.
        var box = svg.Attribute("viewBox")?.Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
        var frame = box is { Length: 4 } ? new Rect(box[0], box[1], box[2], box[3]) : new Rect(0, 0, 24, 24);
        var pinned = new DrawingGroup { ClipGeometry = new RectangleGeometry(frame) };
        pinned.Children.Add(new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(frame) });
        pinned.Children.Add(drawing);
        return Cache[name] = new DrawingImage(pinned) { Viewbox = frame };
    }

    // ---------------------------------------------------------------- reading

    /// <summary>What a shape inherits from the groups round it.</summary>
    private sealed record Look(string Fill = "#000000", string Stroke = "none", double Width = 1, PenLineCap Cap = PenLineCap.Flat,
        PenLineJoin Join = PenLineJoin.Miter, double FillOpacity = 1, double StrokeOpacity = 1, FillRule Rule = FillRule.NonZero);

    private static double Num(XElement e, string name, double or = 0) =>
        e.Attribute(name) is { } a && double.TryParse(a.Value.TrimEnd('p', 'x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : or;

    private static Look Inherit(XElement e, Look from)
    {
        string S(string name, string or) => e.Attribute(name)?.Value ?? or;
        return new Look(S("fill", from.Fill), S("stroke", from.Stroke), Num(e, "stroke-width", from.Width),
            e.Attribute("stroke-linecap")?.Value switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, "butt" => PenLineCap.Flat, _ => from.Cap },
            e.Attribute("stroke-linejoin")?.Value switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, "miter" => PenLineJoin.Miter, _ => from.Join },
            Num(e, "fill-opacity", from.FillOpacity), Num(e, "stroke-opacity", from.StrokeOpacity),
            e.Attribute("fill-rule")?.Value switch { "evenodd" => FillRule.EvenOdd, "nonzero" => FillRule.NonZero, _ => from.Rule });
    }

    private static void Read(XElement e, DrawingGroup into, Look look, Dictionary<string, XElement> ids)
    {
        look = e.Name.LocalName == "svg" ? look with { Fill = e.Attribute("fill")?.Value ?? look.Fill } : Inherit(e, look);
        foreach (var child in e.Elements())
        {
            string tag = child.Name.LocalName;
            if (tag is "defs" or "clipPath" or "title" or "desc") continue;
            var target = into;
            var transform = Transforms(child.Attribute("transform")?.Value);
            var clip = ClipOf(child, ids);
            double opacity = Num(child, "opacity", 1);
            if (tag == "g" || transform != null || clip != null || opacity < 1)
            {
                target = new DrawingGroup { Opacity = opacity };
                if (transform is { } m) target.Transform = new MatrixTransform(m);
                if (clip != null) target.ClipGeometry = clip;
                into.Children.Add(target);
            }
            if (tag is "g" or "svg") { Read(child, target, look, ids); continue; }
            var own = Inherit(child, look);
            if (Shape(child, own.Rule) is not { } shape) continue;
            var drawing = new GeometryDrawing { Geometry = shape, Brush = Paint(own.Fill, own.FillOpacity) };
            if (own.Width > 0 && Paint(own.Stroke, own.StrokeOpacity) is { } stroke)
                drawing.Pen = new Pen(stroke, own.Width) { LineCap = own.Cap, LineJoin = own.Join };
            target.Children.Add(drawing);
        }
    }

    private static Geometry? ClipOf(XElement e, Dictionary<string, XElement> ids)
    {
        if (e.Attribute("clip-path")?.Value is not { } url || !url.StartsWith("url(#", StringComparison.Ordinal)) return null;
        if (!ids.TryGetValue(url[5..].TrimEnd(')'), out var clip) || clip.Elements().FirstOrDefault() is not { } shape) return null;
        var g = Shape(shape, FillRule.NonZero);
        if (g != null && Transforms(shape.Attribute("transform")?.Value) is { } m) g.Transform = new MatrixTransform(m);
        return g;
    }

    private static Geometry? Shape(XElement e, FillRule rule)
    {
        switch (e.Name.LocalName)
        {
            case "path":
                if (e.Attribute("d")?.Value is not { Length: > 0 } d) return null;
                return StreamGeometry.Parse((rule == FillRule.NonZero ? "F1 " : "F0 ") + d);
            case "rect":
            {
                double rx = Num(e, "rx", Num(e, "ry")), ry = Num(e, "ry", rx), w = Num(e, "width"), h = Num(e, "height");
                return new RectangleGeometry(new Rect(Num(e, "x"), Num(e, "y"), w, h), Math.Min(rx, w / 2), Math.Min(ry, h / 2));
            }
            case "circle":
            {
                double r = Num(e, "r"), x = Num(e, "cx"), y = Num(e, "cy");
                return new EllipseGeometry(new Rect(x - r, y - r, 2 * r, 2 * r));
            }
            case "ellipse":
            {
                double rx = Num(e, "rx"), ry = Num(e, "ry"), x = Num(e, "cx"), y = Num(e, "cy");
                return new EllipseGeometry(new Rect(x - rx, y - ry, 2 * rx, 2 * ry));
            }
            default: return null;
        }
    }

    private static IBrush? Paint(string colour, double opacity) =>
        colour is "none" or "" || !Color.TryParse(colour == "currentColor" ? "#000000" : colour, out var c) ? null : new SolidColorBrush(c, opacity);

    [GeneratedRegex(@"(\w+)\s*\(([^)]*)\)")]
    private static partial Regex Step();

    private static Matrix? Transforms(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Matrix.Identity;
        foreach (Match step in Step().Matches(text))
        {
            var v = step.Groups[2].Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(n => double.Parse(n, CultureInfo.InvariantCulture)).ToArray();
            var one = step.Groups[1].Value switch
            {
                "matrix" => new Matrix(v[0], v[1], v[2], v[3], v[4], v[5]),
                "translate" => Matrix.CreateTranslation(v[0], v.Length > 1 ? v[1] : 0),
                "scale" => Matrix.CreateScale(v[0], v.Length > 1 ? v[1] : v[0]),
                "rotate" when v.Length == 3 => Matrix.CreateTranslation(-v[1], -v[2]) * Matrix.CreateRotation(v[0] * Math.PI / 180) * Matrix.CreateTranslation(v[1], v[2]),
                "rotate" => Matrix.CreateRotation(v[0] * Math.PI / 180),
                _ => Matrix.Identity,
            };
            m = one * m; // the first step in the list is the outermost
        }
        return m;
    }

    // ---------------------------------------------------------------- accent

    // The design's accent in an icon follows Settings > Accent color: those parts are painted with Kit's live brushes.
    private static void UseAccent(Drawing d)
    {
        if (d is DrawingGroup g) foreach (var child in g.Children) UseAccent(child);
        else if (d is GeometryDrawing gd)
        {
            if (Accent(gd.Brush) is { } fill) gd.Brush = fill;
            if (gd.Pen is Pen pen && Accent(pen.Brush) is { } stroke) pen.Brush = stroke;
        }
    }

    private static IBrush? Accent(IBrush? b) => b is SolidColorBrush { Opacity: 1 } s && s.Color.A == 255
        ? (s.Color.R, s.Color.G, s.Color.B) switch
        {
            (0xD3, 0x79, 0x18) => Kit.Accent,
            (0xAB, 0x63, 0x14) => Kit.AccentKnob,
            (0x37, 0x1F, 0x06) => Kit.AccentDim,
            _ => null,
        }
        : null;
}
