using System.Windows.Media.Effects;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Seek-bar extras: chapter notches, and the hover card from the Figma "thumbnail" component
/// (272×189, #1B1B1B, radius 14; a 252×142 frame at 10,10 and the time in 14px #8F8F8F below it),
/// with the chapter name added above the time when the file has chapters. Audio files draw their sound's outline
/// on the bar instead of the plain fill (009).
/// </summary>
public partial class MainWindow
{
    private ScrubPreview? _scrub;
    private Popup? _scrubPopup;
    private Border _scrubFrame = null!;
    private Image _scrubImage = null!;
    private TextBlock _scrubChapter = null!, _scrubTime = null!;
    private IReadOnlyList<(string Name, long Time)> _chapterList = [];
    private long _scrubAt;
    private AudioWaveform? _waveform;

    private void InitScrub()
    {
        Seek.Hovering += (_, f) => ShowScrub(f);
        Seek.HoverEnded += (_, _) => HideScrub();
        Seek.SizeChanged += (_, _) => RefreshChapterMarks();
        _player.LengthChanged += (_, _) => RefreshChapterMarks();
        _player.StateChanged += (_, s) => { if (s == PlaybackState.Playing) RefreshChapterMarks(); };
        _player.CurrentChanged += (_, _) =>
        {
            _chapterList = [];
            Seek.Marks = [];
            _scrub?.Reset();
            HideScrub();
            LoadWaveform();
        };
        Closed += (_, _) => { _scrub?.Dispose(); _waveform?.Cancel(); };
    }

    private void LoadWaveform()
    {
        _waveform?.Cancel();
        _waveform = null;
        Seek.Waveform = null;
        var path = _player.Current;
        if (path == null || !MediaFormats.IsAudio(path)) return;
        _waveform = AudioWaveform.Start(path, (levels, _) => Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(_player.Current, path, StringComparison.OrdinalIgnoreCase)) Seek.Waveform = levels;
        }));
    }

    private void RefreshChapterMarks()
    {
        _chapterList = _player.Current == null ? [] : _player.Chapters;
        Seek.Marks = _length > 0 && _chapterList.Count > 1
            ? _chapterList.Select(c => (double)c.Time / _length).ToList()
            : [];
    }

    private void BuildScrubPopup()
    {
        _scrubImage = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(_scrubImage, BitmapScalingMode.HighQuality);
        _scrubFrame = new Border
        {
            Width = 252, Height = 142, CornerRadius = new CornerRadius(4), Background = Kit.Frozen("#2D2B29"),
            Child = _scrubImage, ClipToBounds = true,
        };
        _scrubFrame.SizeChanged += (_, _) => _scrubFrame.Clip = new RectangleGeometry(new Rect(0, 0, 252, 142), 4, 4);
        _scrubChapter = Kit.Text("", 13, Kit.Fg1, FontWeights.Medium);
        _scrubChapter.HorizontalAlignment = HorizontalAlignment.Center;
        _scrubChapter.TextTrimming = TextTrimming.CharacterEllipsis;
        _scrubChapter.MaxWidth = 252;
        _scrubChapter.Margin = new Thickness(0, 9, 0, 0);
        _scrubTime = Kit.Text("00:00:00", 14, Kit.Fg2);
        _scrubTime.HorizontalAlignment = HorizontalAlignment.Center;
        _scrubTime.Margin = new Thickness(0, 10, 0, 0);
        var stack = new StackPanel();
        stack.Children.Add(_scrubFrame);
        stack.Children.Add(_scrubChapter);
        stack.Children.Add(_scrubTime);
        var card = new Border
        {
            Width = 272, Background = Kit.Frozen("#1B1B1B"), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 10, 10, 10), Child = stack, Margin = new Thickness(12),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black },
        };
        _scrubPopup = new Popup
        {
            Child = card, AllowsTransparency = true, Placement = PlacementMode.Relative, PlacementTarget = Seek,
            IsHitTestVisible = false, Focusable = false, StaysOpen = true, PopupAnimation = PopupAnimation.None,
        };
        _scrub = new ScrubPreview(Dispatcher, _player.LibVlc);
        _scrub.FrameReady += (img, _) =>
        {
            _scrubImage.Source = img;
#if DESKTOP_PORT
            _scrubImage.InvalidateVisual(); // the same bitmap with other pixels: Avalonia has to be told
#endif
        };
    }

    private void ShowScrub(double fraction)
    {
        if (_player.Current is not { } path || _length <= 0 || _customizing) { HideScrub(); return; }
        if (_scrubPopup == null) BuildScrubPopup();
        _scrubAt = (long)(fraction * _length);
        _scrubTime.Text = FormatTime(_scrubAt, _length);

        var chapter = _chapterList.Count > 1 ? _chapterList.LastOrDefault(c => c.Time <= _scrubAt + 250) : default;
        // What is said there, when the subtitle on screen comes from a file; else the chapter.
        var said = LineAt(_scrubAt)?.Replace('\n', ' ') ?? chapter.Name;
        _scrubChapter.Text = said ?? "";
        _scrubChapter.FontFamily = Kit.FontFor(said);
        _scrubChapter.Visibility = said != null ? Visibility.Visible : Visibility.Collapsed;
        _scrubTime.Margin = new Thickness(0, said != null ? 2 : 10, 0, 0);

        bool video = Video.HasVideo;
        _scrubFrame.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        if (!video) { _scrubChapter.Margin = new Thickness(0); _scrubTime.Margin = new Thickness(0, said != null ? 2 : 0, 0, 0); }
        else _scrubChapter.Margin = new Thickness(0, 9, 0, 0);
        if (video) _scrub!.Request(path, _scrubAt);

        var card = (Border)_scrubPopup!.Child;
        // Audio-only: just a pill around the time (and chapter), not the empty 272px thumbnail card.
        card.Width = video ? 272 : double.NaN;
        card.Padding = video ? new Thickness(10) : new Thickness(14, 7, 14, 8);
        card.CornerRadius = new CornerRadius(video ? 14 : 10);
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = card.DesiredSize.Width, h = card.DesiredSize.Height;
        // Centre on the pointer, kept inside the window; sit 6px above the bar (the 12px margin holds the shadow).
        var origin = Seek.TranslatePoint(new Point(0, 0), this);
        double x = Seek.XAt(fraction) - w / 2;
        x = Math.Clamp(x, -origin.X + 4 - 12, ActualWidth - origin.X - w - 4 + 12);
        _scrubPopup.HorizontalOffset = x;
        _scrubPopup.VerticalOffset = -h + 12 - 6;
        _scrubPopup.IsOpen = true;
    }

    private void HideScrub()
    {
        if (_scrubPopup != null) _scrubPopup.IsOpen = false;
        _scrub?.Idle();
    }
}
