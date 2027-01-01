using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SharpVectors.Converters;
using SharpVectors.Renderers.Wpf;

namespace VlcRedesign.Controls;

/// <summary>
/// Draws one of the Figma icon SVGs from Assets/Icons as-is (no redrawing), at its native 24px frame.
/// </summary>
public sealed class SvgIcon : Image
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(SvgIcon),
        new PropertyMetadata(null, (d, _) => ((SvgIcon)d).Reload()));

    private static readonly ConcurrentDictionary<string, DrawingImage> Cache = new();
    // Read ahead of the window by Preload but finished on the UI thread, because they take the live accent brushes.
    // Guarded by Reader, like SharpVectors' reader itself (one thread at a time).
    private static readonly Dictionary<string, DrawingGroup> ReadAhead = [];
    private static readonly object Reader = new();
    private static readonly System.Resources.ResourceManager Icons = new("VlcRedesign.g", typeof(SvgIcon).Assembly);
    // The icons asked for until the first frame, in order: next start's read-ahead list (UI thread only).
    private static List<string>? _startupUse = [];
    private static string StartupList => Path.Combine(Services.AppSettings.Folder, "startup-icons.txt");

    public SvgIcon()
    {
        Width = 24;
        Height = 24;
        Stretch = Stretch.Fill;
        SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public string? Glyph
    {
        get => (string?)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    internal static bool FastLayout = true; // test switch (textprobe compares both)

    // Stretch.Fill: the icon is always exactly the size it is given, so Image's measure and arrange, which compute the
    // drawing's bounds (a walk over every path of the SVG) on each layout pass, can be skipped.
    protected override Size MeasureOverride(Size constraint) =>
        !FastLayout || Stretch != Stretch.Fill || StretchDirection != StretchDirection.Both || double.IsInfinity(constraint.Width) || double.IsInfinity(constraint.Height)
            ? base.MeasureOverride(constraint)
            : Source == null ? default : constraint;

    protected override Size ArrangeOverride(Size arrangeSize) =>
        !FastLayout || Stretch != Stretch.Fill || StretchDirection != StretchDirection.Both ? base.ArrangeOverride(arrangeSize) : Source == null ? default : arrangeSize;

    private void Reload() => Source = string.IsNullOrEmpty(Glyph) ? null : Load(Glyph);

    public static DrawingImage Load(string name)
    {
        _startupUse?.Add(name);
        if (Cache.TryGetValue(name, out var image)) return image;
        DrawingGroup? drawing;
        lock (Reader)
        {
            if (Cache.TryGetValue(name, out image)) return image; // finished by Preload while this thread waited
            if (!ReadAhead.Remove(name, out drawing)) drawing = Read(name);
        }
        // The Figma accent in the "-active" glyphs follows Settings > Accent color: those parts are painted with Kit's
        // live accent brushes, so such an icon is left unfrozen (freezing it would freeze the shared brushes).
        if (Tone.Light && name != "logo")
        {
            if (drawing.IsFrozen) drawing = drawing.Clone();
            Tone.Apply(drawing);
        }
        bool live = name != "logo" && HasAccent(drawing);
        if (live)
        {
            if (drawing.IsFrozen) drawing = drawing.Clone();
            UseAccent(drawing);
        }
        image = Pin(drawing);
        if (!live) image.Freeze();
        Cache[name] = image;
        return image;
    }

    /// <summary>
    /// Reads the icons the last start drew before its first frame, on a background thread while WPF and the window
    /// load. Parsing them on the UI thread was 250 to 390 ms of the 580 ms the window's XAML took (measured
    /// 2026-12-07): 118 ms for SharpVectors' first use, then 1 to 3 ms for each of about 70 icons.
    /// </summary>
    internal static void Preload()
    {
        try
        {
            string[] names = File.Exists(StartupList) ? File.ReadAllLines(StartupList) : ["logo"];
            foreach (var name in names)
            {
                if (name.Length == 0) continue;
                lock (Reader)
                {
                    if (Cache.ContainsKey(name) || ReadAhead.ContainsKey(name)) continue;
                    var drawing = Read(name);
                    // Only what can be frozen may cross to the UI thread.
                    if (!drawing.IsFrozen && !drawing.CanFreeze) continue;
                    if (name != "logo" && (Tone.Light || HasAccent(drawing)))
                    {
                        drawing.Freeze();
                        ReadAhead[name] = drawing;
                    }
                    else
                    {
                        var image = Pin(drawing);
                        image.Freeze();
                        Cache.TryAdd(name, image);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // A missing or renamed icon in an old list, an unreadable file: the UI thread reads what is left.
            Services.Diagnostics.Note("icon read-ahead: " + ex.Message);
        }
        finally
        {
            // The drawings made here gave this thread a dispatcher; nothing will ever run on it.
            System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            Services.Diagnostics.Mark("icons read ahead");
        }
    }

    /// <summary>Saves the list for <see cref="Preload"/>; called once, when the first frame is up (UI thread).</summary>
    internal static void RememberStartupIcons()
    {
        if (_startupUse is not { } used) return;
        _startupUse = null;
        var text = string.Join('\n', used.Distinct());
        Task.Run(() =>
        {
            try
            {
                if (File.Exists(StartupList) && File.ReadAllText(StartupList) == text) return;
                Directory.CreateDirectory(Services.AppSettings.Folder);
                File.WriteAllText(StartupList, text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
    }

    private static DrawingGroup Read(string name)
    {
        using var stream = Icons.GetStream($"assets/icons/{name}.svg", System.Globalization.CultureInfo.InvariantCulture)
                           ?? throw new InvalidOperationException($"Missing icon '{name}'.");
        using var reader = new FileSvgReader(new WpfDrawingSettings { IncludeRuntime = false, TextAsGeometry = true });
        return reader.Read(stream);
    }

    // Pin the drawing to the SVG's 24x24 frame so glyph placement inside the frame is preserved
    // (SVG readers otherwise crop to the painted bounds).
    private static DrawingImage Pin(DrawingGroup drawing)
    {
        var frame = new Rect(0, 0, 24, 24);
        var pinned = new DrawingGroup { ClipGeometry = new RectangleGeometry(frame) };
        pinned.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(frame)));
        pinned.Children.Add(drawing);
        return new DrawingImage(pinned);
    }

    private static bool HasAccent(Drawing d) => d switch
    {
        DrawingGroup g => g.Children.Any(HasAccent),
        GeometryDrawing gd => AccentSlot(gd.Brush) != 0 || AccentSlot(gd.Pen?.Brush) != 0,
        _ => false,
    };

    private static bool UseAccent(Drawing d)
    {
        bool any = false;
        if (d is DrawingGroup g)
            foreach (var child in g.Children) any |= UseAccent(child);
        else if (d is GeometryDrawing gd)
        {
            if (Accent(gd.Brush) is { } fill) { gd.Brush = fill; any = true; }
            if (gd.Pen is { } pen && Accent(pen.Brush) is { } stroke)
            {
                var copy = pen.CloneCurrentValue();
                copy.Brush = stroke;
                gd.Pen = copy;
                any = true;
            }
        }
        return any;
    }

    private static Brush? Accent(Brush? b) => AccentSlot(b) switch
    {
        1 => Kit.Accent,
        2 => Kit.AccentKnob,
        3 => Kit.AccentDim,
        _ => null,
    };

    // #D37918 / #AB6314 / #371F06: the accent (1), its knob shade (2) and its dim fill (3). Reads the brush only, so
    // it is safe on the read-ahead thread (Kit's brushes belong to the UI thread).
    private static int AccentSlot(Brush? b) => b is SolidColorBrush { Opacity: 1 } s && s.Color.A == 255
        ? (s.Color.R, s.Color.G, s.Color.B) switch
        {
            (0xD3, 0x79, 0x18) => 1,
            (0xAB, 0x63, 0x14) => 2,
            (0x37, 0x1F, 0x06) => 3,
            _ => 0,
        }
        : 0;
}
