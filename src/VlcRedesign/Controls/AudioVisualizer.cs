using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

/// <summary>
/// The picture behind audio-only items: the track's spectrum, analysed locally from the file (<see cref="AudioSpectrum"/>)
/// and drawn in the accent colour around the cover art, title and artist. Styles: 1 Halo (a liquid ring around the
/// cover), 2 Horizon (mirrored bars over a reflection), 3 Ribbon (layered waves). Streams and files it cannot read get
/// a slow ambient motion.
/// <para>
/// Kept light: everything that only moves (the lights, the dial, the cover) is drawn once into a cached layer and then
/// just transformed, which the GPU composes; only the spectrum shape is drawn again each frame, at most 60 times a
/// second. Paused, it settles and stops asking for frames.
/// </para>
/// </summary>
public sealed class AudioVisualizer : FrameworkElement
{
    private const int Bands = AudioSpectrum.Bands;
    private const double GlowRadius = 128; // the lights are drawn at this radius and scaled
    private static readonly Typeface TitleFace = new(Kit.Inter, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface BodyFace = new(Kit.Inter, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    // Layers, back to front.
    private readonly DrawingVisual _base = new(), _glowA = Cached(2), _glowB = Cached(2), _vignette = new(), _dial = Cached(),
        _shape = new(), _sparkLayer = new(), _cover = Cached(1.06), _info = new();
    private readonly List<Visual> _layers;

    private readonly Stopwatch _clockWatch = Stopwatch.StartNew();
    private readonly float[] _target = new float[Bands], _level = new float[Bands], _peak = new float[Bands], _smooth = new float[Bands];
    private readonly List<Spark> _sparks = [];
    private readonly Random _random = new(7);
    private PlayerService? _player;
    private AudioSpectrum? _spectrum;
    private string? _path;
    private ImageSource? _art;
    private string _title = "", _artist = "";
    private bool _running, _analysed, _live, _stale = true;
    private double _lastFrame, _time, _clockMs, _reportedAt;
    private long _reported = -1;
    private float _bass, _bassAverage, _treble, _energy;
    private double _sparkCooldown;
    private Color _accent, _light, _second;
    private int _style = 1;
    // Where the Halo sits, set by Layout.
    private Point _centre;
    private double _radius;

    public AudioVisualizer()
    {
        _layers = [_base, _glowA, _glowB, _vignette, _dial, _shape, _sparkLayer, _cover, _info];
        foreach (var layer in _layers) AddVisualChild(layer);
        IsHitTestVisible = false;
        IsVisibleChanged += (_, _) => Wake();
        SizeChanged += (_, _) =>
        {
            Clip = new RectangleGeometry(new Rect(RenderSize), 9, 9);
            Restyle();
        };
        MediaTags.Changed += (_, _) => { if (_path != null) LoadText(_path); };
    }

    private static DrawingVisual Cached(double scale = 1) =>
        new() { CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = false, EnableClearType = false } };

    protected override int VisualChildrenCount => _layers.Count;
    protected override Visual GetVisualChild(int index) => _layers[index];

    /// <summary>1 Halo, 2 Horizon, 3 Ribbon.</summary>
    public int Look
    {
        get => _style;
        set
        {
            int style = Math.Clamp(value, 1, 3);
            if (style == _style) return;
            _style = style;
            Restyle();
        }
    }

    public void Attach(PlayerService player)
    {
        _player = player;
        player.StateChanged += (_, _) => Wake();
        player.TimeChanged += (_, _) => { if (!_running) Wake(); };
    }

    /// <summary>The item shown (an audio-only one), or null when the visualizer is hidden.</summary>
    public void Track(string? path)
    {
        if (string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) return;
        Diagnostics.Note("visualizer track " + (path == null ? "none" : Path.GetFileName(path)));
        _spectrum?.Dispose();
        _spectrum = null;
        _path = path;
        _art = null;
        _analysed = false;
        _live = false;
        _stale = true;
        _reported = -1;
        Array.Clear(_peak);
        _sparks.Clear();
        if (path == null) { Stop(); Restyle(); return; }
        _spectrum = AudioSpectrum.Open(path);
        LoadText(path);
        if (File.Exists(path))
            ShellThumbnails.Request(path, 512, img =>
            {
                if (_path != path) return;
                _art = TrimBars(img);
                Restyle();
            });
        Wake();
    }

    /// <summary>For the test log: whether the spectrum is live and how loud it is right now.</summary>
    public string Describe() =>
        $"visible={IsVisible} style={_style} running={_running} local={_spectrum != null} failed={_spectrum?.Failed} analysed={_analysed} live={_live} " +
        $"clock={_clockMs:0} energy={_energy:0.000} bass={_bass:0.000} art={_art != null} cacheChunks={_spectrum?.CachedChunks ?? 0} cacheBytes={_spectrum?.CachedBytes ?? 0} title=\"{_title}\"";

    private void LoadText(string path)
    {
        bool remote = Uri.TryCreate(path, UriKind.Absolute, out var uri) && !uri.IsFile;
        var tag = remote ? null : MediaTags.Get(path);
        var title = tag is { Title.Length: > 0 } ? tag.Title : remote ? uri!.Host : Path.GetFileNameWithoutExtension(path);
        var artist = tag == null ? "" : string.Join("  ·  ", new[] { tag.Artist, tag.Album }.Where(s => s.Length > 0));
        if (!_stale && _title == title && _artist == artist) return;
        _title = title;
        _artist = artist;
        Restyle();
    }

    // ---- frame loop ----------------------------------------------------------------------------------------

    private void Wake()
    {
        if (IsVisible && _path != null && !_running)
        {
            _running = true;
            _lastFrame = _clockWatch.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnRendering;
        }
        else if (!IsVisible) Stop();
        Frame();
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double now = _clockWatch.Elapsed.TotalSeconds;
        double dt = now - _lastFrame;
        if (dt < 1 / 62.0) return; // at most ~60 a second, whatever the display's refresh
        _lastFrame = now;
        dt = Math.Min(dt, 0.1);
        bool playing = _player?.State == PlaybackState.Playing;
        if (playing) _time += dt;
        Step(dt, playing);
        Frame();
        // Paused and settled: the last picture stays up and nothing more is drawn until playback moves.
        if (!playing && _energy < 0.004 && _sparks.Count == 0 && _peak.All(p => p < 0.01)) Stop();
    }

    private void Step(double dt, bool playing)
    {
        // A smooth media clock: libVLC's time moves in steps, so it is extrapolated between reports and eased onto them.
        if (_player != null)
        {
            long t = _player.Time;
            double now = _clockWatch.Elapsed.TotalSeconds;
            float rate = _player.Rate;
            if (t != _reported) { _reported = t; _reportedAt = now; }
            double expected = _reported + (playing ? (now - _reportedAt) * 1000 * rate : 0);
            if (playing) _clockMs += dt * 1000 * rate;
            double error = expected - _clockMs;
            _clockMs = Math.Abs(error) > 250 || !playing ? expected : _clockMs + error * 0.08;
        }

        Span<float> bands = stackalloc float[Bands];
        bool live = false;
        if (_spectrum != null)
        {
            _spectrum.Want(_clockMs);
            // libVLC's clock runs a little ahead of what is heard (the output's buffer), so the picture follows it.
            live = playing && _spectrum.Get(_clockMs - 60, bands);
            if (live) _analysed = true;
        }
        for (int i = 0; i < Bands; i++)
        {
            float ambient = (float)(0.10 + 0.07 * Math.Sin(_time * 1.3 + i * 0.31) + 0.05 * Math.Sin(_time * 0.7 - i * 0.17));
            _target[i] = !playing ? 0 : live ? MathF.Pow(bands[i], 1.35f) : (_spectrum == null || _spectrum.Failed ? ambient : 0);
        }
        _live = live;

        float attack = 1 - MathF.Pow(1 - 0.55f, (float)(dt * 60)), release = 1 - MathF.Pow(1 - 0.16f, (float)(dt * 60));
        float sumLow = 0, sumHigh = 0, sum = 0;
        for (int i = 0; i < Bands; i++)
        {
            float d = _target[i] - _level[i];
            _level[i] += d * (d > 0 ? attack : release);
            _peak[i] = _level[i] > _peak[i] ? _level[i] : Math.Max(0, _peak[i] - (float)dt * 0.35f);
            sum += _level[i];
            if (i < 8) sumLow += _level[i];
            else if (i >= Bands * 2 / 3) sumHigh += _level[i];
        }
        _energy = sum / Bands;
        _bass = sumLow / 8;
        _treble = sumHigh / (Bands - Bands * 2 / 3);
        _bassAverage += (_bass - _bassAverage) * (float)Math.Min(1, dt * 1.5);

        // Sparks fly off on a kick: the bass jumping above its running average.
        _sparkCooldown -= dt;
        if (playing && _bass - _bassAverage > 0.09 && _sparkCooldown <= 0)
        {
            _sparkCooldown = 0.18;
            int n = 6 + (int)(_bass * 14);
            for (int i = 0; i < n && _sparks.Count < 60; i++)
            {
                double a = _random.NextDouble() * Math.PI * 2;
                _sparks.Add(new Spark(a, 1.15 + _random.NextDouble() * 0.2, 0.25 + _random.NextDouble() * 0.6, 1.1 + _random.NextDouble() * 1.1,
                    0.8 + _random.NextDouble() * 1.6));
            }
        }
        for (int i = _sparks.Count - 1; i >= 0; i--)
        {
            var s = _sparks[i];
            s.Age += dt;
            s.Distance += s.Speed * dt;
            if (s.Age >= s.Life) _sparks.RemoveAt(i);
        }
    }

    // ---- drawing -------------------------------------------------------------------------------------------

    /// <summary>The still layers need drawing again (size, style, accent, track, art or tags changed).</summary>
    private void Restyle()
    {
        _stale = true;
        Frame();
    }

    /// <summary>One picture: the still layers when stale, then the moving parts.</summary>
    private void Frame()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2 || !IsVisible) return;
        if (Kit.Accent.Color != _accent)
        {
            // A duotone from the accent: the accent itself, a lighter tint, and a partner hue 40 degrees round
            // (orange pairs with rose, blue with teal) so every accent gets a palette that belongs to it.
            _accent = Kit.Accent.Color;
            _light = Mix(_accent, Colors.White, 0.35);
            _second = Hue(_accent, -40, 1.05);
            _sparkBrushes[0] = null!;
            _stale = true;
        }
        if (_stale) Layout(w, h);
        // Neighbouring bands blended, so shapes read as one surface rather than a comb.
        for (int i = 0; i < Bands; i++)
            _smooth[i] = 0.25f * _level[Math.Max(0, i - 1)] + 0.5f * _level[i] + 0.25f * _level[Math.Min(Bands - 1, i + 1)];

        double big = Math.Max(w, h);
        // Two soft lights drifting slowly: the accent breathes with the bass, its partner hue with the treble.
        Place(_glowA, w * (0.5 + 0.16 * Math.Sin(_time * 0.071)), h * (0.45 + 0.1 * Math.Cos(_time * 0.053)),
            big * (0.36 + 0.1 * _bass) / GlowRadius, 0, 0.16 + 0.3 * _bass);
        Place(_glowB, w * (0.5 - 0.3 * Math.Sin(_time * 0.043 + 1)), h * (0.55 + 0.16 * Math.Sin(_time * 0.061)),
            big * (0.3 + 0.08 * _treble) / GlowRadius, 0, 0.08 + 0.26 * _treble);

        if (_path == null)
        {
            using (_shape.RenderOpen()) { }
            using (_sparkLayer.RenderOpen()) { }
            return;
        }
        switch (_style)
        {
            case 2: DrawHorizon(w, h); break;
            case 3: DrawRibbon(w, h); break;
            default:
                Place(_dial, _centre.X, _centre.Y, 1, _time * 6, 1);
                Place(_cover, _centre.X, _centre.Y, 1 + 0.035 * _bass, 0, 1);
                DrawHalo();
                break;
        }
    }

    /// <summary>Moves a layer drawn round the origin: scaled, turned, then placed at (x, y).</summary>
    private static void Place(DrawingVisual layer, double x, double y, double scale, double degrees, double opacity)
    {
        var m = Matrix.Identity;
        m.Scale(scale, scale);
        if (degrees != 0) m.Rotate(degrees % 360);
        m.Translate(x, y);
        if (layer.Transform is MatrixTransform { IsFrozen: false } transform) transform.Matrix = m;
        else layer.Transform = new MatrixTransform(m);
        layer.Opacity = opacity;
    }

    /// <summary>Draws the layers that only move or stay put: backdrop, lights, dial, cover and titles.</summary>
    private void Layout(double w, double h)
    {
        _stale = false;
        double big = Math.Max(w, h);
        using (var dc = _base.RenderOpen())
            dc.DrawRectangle(Solid(Mix(Color.FromRgb(9, 9, 11), _accent, 0.05)), null, new Rect(0, 0, w, h));
        DrawGlow(_glowA, _accent);
        DrawGlow(_glowB, _second);
        using (var dc = _vignette.RenderOpen())
        {
            var vignette = new RadialGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(140, 0, 0, 0))
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(w / 2, h / 2),
                GradientOrigin = new Point(w / 2, h / 2),
                RadiusX = big * 0.62,
                RadiusY = big * 0.62,
            };
            vignette.GradientStops[0].Offset = 0.4;
            vignette.Freeze();
            dc.DrawRectangle(vignette, null, new Rect(0, 0, w, h));
        }

        using var dial = _dial.RenderOpen();
        using var cover = _cover.RenderOpen();
        using var info = _info.RenderOpen();
        _dial.Transform = _cover.Transform = null;
        if (_path == null) return;
        if (_style == 1)
        {
            bool text = h >= 300;
            _radius = Math.Clamp(Math.Min(w, h) * (text ? 0.16 : 0.2), 34, 210);
            _centre = new Point(w / 2, text ? h * 0.43 : h / 2);
            // A slowly turning dial just outside the cover, drawn round the origin and turned each frame.
            var pen = new Pen(Solid(WithAlpha(_light, 0.22)), 1.4) { DashStyle = new DashStyle([0.6, 3.4], 0), DashCap = PenLineCap.Round };
            pen.Freeze();
            dial.DrawEllipse(null, pen, new Point(), _radius * 1.03, _radius * 1.03);
            DrawCover(cover, new Point(), _radius * 0.94);
            if (text) DrawTitles(info, w * 0.8, w * 0.1, _centre.Y + _radius * 2 + 22, TextAlignment.Center);
        }
        else
        {
            // Cover and titles side by side: top left over the Horizon, bottom left under the Ribbon.
            double art = _style == 2 ? Math.Clamp(h * 0.14, 44, 96) : Math.Clamp(h * 0.12, 40, 84);
            double left = _style == 2 ? w * 0.08 : Math.Max(22, w * 0.05);
            double top = _style == 2 ? Math.Max(20, h * 0.1) : h - art - Math.Max(22, h * 0.07);
            DrawCoverSquare(info, new Rect(left, top, art, art));
            DrawTitles(info, w - left * 2 - art - 18, left + art + 18, top + art / 2, TextAlignment.Left);
        }
    }

    private static void DrawGlow(DrawingVisual layer, Color color)
    {
        var brush = new RadialGradientBrush(
            new GradientStopCollection
            {
                new(WithAlpha(color, 1), 0),
                new(WithAlpha(color, 0.35), 0.45),
                new(WithAlpha(color, 0), 1),
            });
        brush.Freeze();
        using var dc = layer.RenderOpen();
        dc.DrawEllipse(brush, null, new Point(), GlowRadius, GlowRadius);
    }

    private void DrawHalo()
    {
        Point c = _centre;
        double radius = _radius;
        // The ring: lows at the top, highs down both sides to the bottom, as one smooth closed curve.
        const int Side = 32;
        var pts = new Point[Side * 2];
        var echo = new Point[Side * 2];
        for (int k = 0; k < Side * 2; k++)
        {
            double pos = (k < Side ? k : Side * 2 - 1 - k) * (Bands - 1) / (double)(Side - 1);
            double angle = -Math.PI / 2 + (k + 0.5) / (Side * 2) * Math.PI * 2;
            double r = radius * (1.1 + 0.7 * Sample(_smooth, pos));
            double re = radius * (1.16 + 0.7 * Sample(_peak, pos));
            pts[k] = new Point(c.X + Math.Cos(angle) * r, c.Y + Math.Sin(angle) * r);
            echo[k] = new Point(c.X + Math.Cos(angle) * re, c.Y + Math.Sin(angle) * re);
        }
        var fill = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = c,
            GradientOrigin = c,
            RadiusX = radius * 2,
            RadiusY = radius * 2,
            GradientStops =
            {
                new(WithAlpha(_accent, 0), 0.5),
                new(WithAlpha(_accent, 0.5 + 0.3 * _bass), 0.62),
                new(WithAlpha(_second, 0.25), 1),
            },
        };
        fill.Freeze();
        Pens();
        using (var dc = _shape.RenderOpen())
        {
            dc.DrawGeometry(fill, _ringPen, Smooth(pts));
            dc.DrawGeometry(null, _echoPen, Smooth(echo));
        }
        using (var dc = _sparkLayer.RenderOpen())
            foreach (var s in _sparks)
            {
                double life = s.Age / s.Life, d = radius * (s.Start + s.Distance);
                double alpha = (1 - life) * (1 - life) * 0.9;
                // A square this small reads as a dot, and costs WPF less than an ellipse.
                dc.DrawRectangle(SparkBrush(alpha), null, new Rect(c.X + Math.Cos(s.Angle) * d - s.Size, c.Y + Math.Sin(s.Angle) * d - s.Size, s.Size * 2, s.Size * 2));
            }
    }

    private static float Sample(float[] values, double pos)
    {
        int i = (int)pos;
        if (i >= values.Length - 1) return values[^1];
        float t = (float)(pos - i);
        return values[i] * (1 - t) + values[i + 1] * t;
    }

    // Pens and brushes kept between frames, made again when the accent or the size changes.
    private Pen? _ringPen, _echoPen, _horizonPen;
    private Brush? _barFill, _capFill;
    private (double W, double H, Color Accent) _pensFor;

    private void Pens()
    {
        var key = (ActualWidth, ActualHeight, _accent);
        if (_pensFor == key && _ringPen != null) return;
        _pensFor = key;
        double h = ActualHeight, baseY = h * 0.66, tall = h * 0.4;
        _ringPen = Frozen(new Pen(Gradient(WithAlpha(_light, 0.95), WithAlpha(Mix(_light, _second, 0.5), 0.95), 90), 2) { LineJoin = PenLineJoin.Round });
        _echoPen = Frozen(new Pen(Solid(WithAlpha(_light, 0.28)), 1));
        // One brush for a bar and its reflection: light at the top, the accent at the horizon, a clear gap, then the
        // reflection fading out below. Each bar is then a single rectangle.
        double top = baseY - tall, bottom = baseY + 3 + tall * 0.4, span = bottom - top;
        double at = (baseY - top) / span, gap = (baseY + 3 - top) / span;
        var bar = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(_light, 0),
                new(_accent, at),
                new(WithAlpha(_accent, 0), at),
                new(WithAlpha(_accent, 0), gap),
                new(WithAlpha(_accent, 0.35), gap),
                new(WithAlpha(_accent, 0), 1),
            })
        { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, top), EndPoint = new Point(0, bottom) };
        bar.Freeze();
        _barFill = bar;
        _capFill = Solid(WithAlpha(Mix(_light, _second, 0.4), 0.85));
        _horizonPen = Frozen(new Pen(Gradient(WithAlpha(_light, 0), WithAlpha(_light, 0.5), 0), 1));
    }

    private static Pen Frozen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }

    private void DrawHorizon(double w, double h)
    {
        Pens();
        double baseY = h * 0.66, span = w * 0.84, x0 = (w - span) / 2;
        double slot = span / (Bands * 2), r = Math.Max(1, slot * 0.29), tall = h * 0.4, dot = r * 0.64;
        // Each bar with its reflection is one rectangle under one shared brush, and a peak dot is only drawn where
        // it floats clear of its bar: around a hundred plain shapes a frame (each shape costs WPF about the same
        // whatever its size, and curves cost more).
        using (var dc = _shape.RenderOpen())
        {
            for (int k = 0; k < Bands * 2; k++)
            {
                // Lows in the middle, highs out to both edges.
                int band = k < Bands ? Bands - 1 - k : k - Bands;
                double x = x0 + k * slot + slot / 2;
                double hgt = 3 + _smooth[band] * tall;
                dc.DrawRectangle(_barFill, null, new Rect(x - r, baseY - hgt, r * 2, hgt * 1.4 + 3));
                if (_peak[band] - _smooth[band] > 0.03)
                    dc.DrawRectangle(_capFill, null, new Rect(x - r, baseY - 7 - _peak[band] * tall - dot, r * 2, dot * 2));
            }
            dc.DrawLine(_horizonPen, new Point(x0, baseY + 1.5), new Point(x0 + span, baseY + 1.5));
        }
        using (_sparkLayer.RenderOpen()) { }
    }

    private void DrawRibbon(double w, double h)
    {
        Color[] colors = [_accent, _second, Mix(_accent, _second, 0.5), Mix(_accent, Colors.White, 0.7)];
        double cy = h * 0.5;
        const int Steps = 64;
        var top = new Point[Steps + 1];
        var bottom = new Point[Steps + 1];
        using (var dc = _shape.RenderOpen())
            for (int layer = 0; layer < 4; layer++)
            {
                // Each ribbon follows a quarter of the spectrum: its height and swell come from those bands.
                float e = 0;
                int from = layer * Bands / 4, to = (layer + 1) * Bands / 4;
                for (int i = from; i < to; i++) e += _level[i];
                e /= to - from;
                double amp = h * (0.04 + 0.3 * e), freq = 1.2 + layer * 0.55, speed = (layer % 2 == 0 ? 1 : -1) * (0.5 + layer * 0.22);
                double phase = _time * speed + layer * 1.7;
                for (int s = 0; s <= Steps; s++)
                {
                    double u = s / (double)Steps, x = u * w;
                    double env = Math.Pow(Math.Sin(Math.PI * u), 1.6);
                    int band = from + (int)(u * (to - from - 1) + 0.5);
                    double y = cy + env * (amp * Math.Sin(u * Math.PI * 2 * freq + phase) + h * 0.08 * _smooth[band] * Math.Sin(u * 31 + phase * 2));
                    double thick = env * (1.5 + h * 0.05 * e + h * 0.03 * _smooth[band]);
                    top[s] = new Point(x, y - thick);
                    bottom[Steps - s] = new Point(x, y + thick);
                }
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(top[0], true, true);
                    ctx.PolyLineTo(top, true, true);
                    ctx.PolyLineTo(bottom, true, true);
                }
                g.Freeze();
                var brush = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new(WithAlpha(colors[layer], 0), 0),
                        new(WithAlpha(colors[layer], 0.42 + 0.4 * e), 0.5),
                        new(WithAlpha(colors[layer], 0), 1),
                    }, 0);
                brush.Freeze();
                dc.DrawGeometry(brush, null, g);
            }
        using (_sparkLayer.RenderOpen()) { }
    }

    private readonly SolidColorBrush[] _sparkBrushes = new SolidColorBrush[12];

    private SolidColorBrush SparkBrush(double alpha)
    {
        if (_sparkBrushes[0] == null)
            for (int i = 0; i < _sparkBrushes.Length; i++) _sparkBrushes[i] = Solid(WithAlpha(_light, (i + 1) / (double)_sparkBrushes.Length));
        return _sparkBrushes[Math.Clamp((int)(alpha * _sparkBrushes.Length), 0, _sparkBrushes.Length - 1)];
    }

    private void DrawCover(DrawingContext dc, Point c, double r)
    {
        var shadow = new RadialGradientBrush(Color.FromArgb(140, 0, 0, 0), Color.FromArgb(0, 0, 0, 0));
        shadow.Freeze();
        dc.DrawEllipse(shadow, null, new Point(c.X, c.Y + r * 0.08), r * 1.25, r * 1.25);
        if (_art != null)
        {
            var art = new ImageBrush(_art) { Stretch = Stretch.UniformToFill };
            art.Freeze();
            dc.DrawEllipse(art, null, c, r, r);
        }
        else
        {
            var disc = new RadialGradientBrush(Mix(_accent, Colors.Black, 0.55), Mix(_accent, Colors.Black, 0.85)) { GradientOrigin = new Point(0.35, 0.3) };
            disc.Freeze();
            dc.DrawEllipse(disc, null, c, r, r);
            DrawMonogram(dc, c, r * 0.95);
        }
        dc.DrawEllipse(null, Frozen(new Pen(Solid(WithAlpha(_light, 0.35)), 1)), c, r, r);
    }

    private void DrawCoverSquare(DrawingContext dc, Rect rect)
    {
        double radius = rect.Width * 0.14;
        if (_art != null)
        {
            var art = new ImageBrush(_art) { Stretch = Stretch.UniformToFill };
            art.Freeze();
            dc.DrawRoundedRectangle(art, null, rect, radius, radius);
            return;
        }
        var tile = new LinearGradientBrush(Mix(_accent, Colors.Black, 0.45), Mix(_accent, Colors.Black, 0.8), 45);
        tile.Freeze();
        dc.DrawRoundedRectangle(tile, null, rect, radius, radius);
        DrawMonogram(dc, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), rect.Height * 0.5);
    }

    /// <summary>The title's first letter, on covers without art.</summary>
    private void DrawMonogram(DrawingContext dc, Point c, double size)
    {
        var e = StringInfo.GetTextElementEnumerator(_title.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ' ', '-', '_', '.', '(', '['));
        if (!e.MoveNext()) return;
        var t = Text(e.GetTextElement().ToUpperInvariant(), TitleFace, size, _light);
        dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
    }

    /// <summary>Title over artist · album; <paramref name="y"/> is the top for centred text, the middle for left-aligned.</summary>
    private void DrawTitles(DrawingContext dc, double max, double left, double y, TextAlignment align)
    {
        if (max < 60) return;
        double size = Math.Clamp(ActualHeight * 0.042, 17, 30);
        var title = Text(_title, TitleFace, size, Color.FromArgb(245, 255, 255, 255), max, align);
        var artist = _artist.Length == 0 ? null : Text(_artist, BodyFace, size * 0.56, Color.FromArgb(170, 255, 255, 255), max, align);
        double total = title.Height + (artist == null ? 0 : artist.Height + 4);
        double top = align == TextAlignment.Center ? y : y - total / 2;
        dc.DrawText(title, new Point(left, top));
        if (artist != null) dc.DrawText(artist, new Point(left, top + title.Height + 4));
    }

    private FormattedText Text(string s, Typeface face, double size, Color color, double max = 0, TextAlignment align = TextAlignment.Left)
    {
        // Arabic and Hebrew titles run right to left; their "leading" edge is then the right one, so a left-aligned
        // block (beside the cover) aligns to its trailing edge instead.
        bool rtl = RightToLeft(s);
        if (rtl && align == TextAlignment.Left) align = TextAlignment.Right;
        var t = new FormattedText(s, CultureInfo.CurrentUICulture, rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, face, size,
            Solid(color), VisualTreeHelper.GetDpi(this).PixelsPerDip) { TextAlignment = align, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        if (max > 0) t.MaxTextWidth = max;
        return t;
    }

    /// <summary>Whether the first strongly directional letter is Hebrew or Arabic.</summary>
    private static bool RightToLeft(string s)
    {
        foreach (char ch in s)
        {
            if (ch is >= '֐' and <= 'ࣿ' or >= 'יִ' and <= '﷿' or >= 'ﹰ' and <= '﻿') return true;
            if (char.IsLetter(ch)) return false;
        }
        return false;
    }

    /// <summary>
    /// Cover art without the black bars a video thumbnail often carries (downloaded talks and music videos keep
    /// the 4:3 letterboxed frame as their art); the art itself when there are none.
    /// </summary>
    private static ImageSource? TrimBars(ImageSource? art)
    {
        if (art is not BitmapSource bmp || bmp.Format != PixelFormats.Bgr32 || bmp.PixelWidth < 16 || bmp.PixelHeight < 16) return art;
        int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bmp.CopyPixels(px, stride, 0);
        bool Dark(int x0, int y0, int dx, int dy, int n)
        {
            for (int i = 0; i < n; i++)
            {
                int o = (y0 + dy * i) * stride + (x0 + dx * i) * 4;
                if (px[o] > 24 || px[o + 1] > 24 || px[o + 2] > 24) return false;
            }
            return true;
        }
        int top = 0, bottom = h, left = 0, right = w;
        while (top < h / 3 && Dark(0, top, 1, 0, w)) top++;
        while (bottom > h * 2 / 3 && Dark(0, bottom - 1, 1, 0, w)) bottom--;
        while (left < w / 3 && Dark(left, top, 0, 1, bottom - top)) left++;
        while (right > w * 2 / 3 && Dark(right - 1, top, 0, 1, bottom - top)) right--;
        if (top == 0 && left == 0 && bottom == h && right == w) return art;
        var cropped = new CroppedBitmap(bmp, new Int32Rect(left, top, right - left, bottom - top));
        cropped.Freeze();
        return cropped;
    }

    // ---- geometry and colour helpers --------------------------------------------------------------------------

    /// <summary>A closed Catmull-Rom curve through the points.</summary>
    private static StreamGeometry Smooth(Point[] p)
    {
        var g = new StreamGeometry();
        int n = p.Length;
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(p[0], true, true);
            for (int i = 0; i < n; i++)
            {
                Point p0 = p[(i - 1 + n) % n], p1 = p[i], p2 = p[(i + 1) % n], p3 = p[(i + 2) % n];
                ctx.BezierTo(new Point(p1.X + (p2.X - p0.X) / 6, p1.Y + (p2.Y - p0.Y) / 6),
                    new Point(p2.X - (p3.X - p1.X) / 6, p2.Y - (p3.Y - p1.Y) / 6), p2, true, true);
            }
        }
        g.Freeze();
        return g;
    }

    private static SolidColorBrush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush Gradient(Color a, Color b, double angle)
    {
        var g = new LinearGradientBrush(a, b, angle);
        g.Freeze();
        return g;
    }

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>The colour turned <paramref name="degrees"/> round the hue wheel, its lightness scaled.</summary>
    private static Color Hue(Color c, double degrees, double light)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), l = (max + min) / 2, s = 0, h = 0;
        if (max > min)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h *= 60;
        }
        h = ((h + degrees) % 360 + 360) % 360;
        l = Math.Clamp(l * light, 0, 0.85);
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        double Channel(double t)
        {
            t = (t % 1 + 1) % 1;
            return t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p;
        }
        return Color.FromRgb((byte)(Channel(h / 360 + 1 / 3.0) * 255), (byte)(Channel(h / 360) * 255), (byte)(Channel(h / 360 - 1 / 3.0) * 255));
    }

    private sealed class Spark(double angle, double start, double speed, double life, double size)
    {
        public double Angle = angle, Start = start, Speed = speed, Life = life, Size = size, Age, Distance;
    }
}
