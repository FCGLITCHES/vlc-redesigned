using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;
using Path = System.Windows.Shapes.Path;

namespace VlcRedesign;

/// <summary>
/// Small confirmations for actions that otherwise happen silently: how far a skip jumped, a play / pause flash in the
/// middle of the picture, and bar icons that show whether subtitles are on and whether there is another audio track.
/// </summary>
public partial class MainWindow
{
    private long _skipTotal;
    private readonly DispatcherTimer _skipReset = new() { Interval = TimeSpan.FromSeconds(1.2) };
    private Border? _flash;
    private Path? _flashGlyph;
    private PlaybackState _lastState;

    private static readonly Geometry PauseShape = Geometry.Parse("M0,0 H8 V28 H0 Z M16,0 H24 V28 H16 Z");
    private static readonly Geometry PlayShape = Geometry.Parse("M3,0 L27,14 L3,28 Z");

    private void InitFeedback()
    {
        _skipReset.Tick += (_, _) => { _skipReset.Stop(); _skipTotal = 0; };
        _player.StateChanged += (_, s) => Dispatcher.BeginInvoke(() =>
        {
            // Only a toggle between playing and paused flashes; opening, buffering and stopping stay quiet.
            if ((_lastState, s) is (PlaybackState.Playing, PlaybackState.Paused) or (PlaybackState.Paused, PlaybackState.Playing))
                FlashPlayState(s == PlaybackState.Playing);
            _lastState = s;
        });
        _player.TracksChanged += (_, _) => Dispatcher.BeginInvoke(UpdateBarIcons);
        _player.CurrentChanged += (_, _) => Dispatcher.BeginInvoke(UpdateBarIcons);
    }

    /// <summary>Seeks and says by how much; quick repeats add up ("+30 s") while the message is still showing.</summary>
    private void SkipBy(long ms)
    {
        if (_player.Current == null || ms == 0) return;
        _player.SeekBy(ms);
        if (Math.Sign(_skipTotal) != Math.Sign(ms)) _skipTotal = 0;
        _skipTotal += ms;
        _skipReset.Stop();
        _skipReset.Start();
        long s = Math.Abs(_skipTotal) / 1000;
        string amount = s >= 60 ? (s % 60 == 0 ? $"{s / 60} min" : $"{s / 60}:{s % 60:00}") : $"{s} s";
        ShowOsd($"{(_skipTotal > 0 ? "+" : "−")}{amount}");
    }

    private void FlashPlayState(bool playing)
    {
        if (_player.Current == null || MiniVideo) return;
        if (_flash == null)
        {
            _flashGlyph = new Path { Fill = Kit.Fg1, Stretch = Stretch.Uniform, Width = 26, Height = 28,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _flash = new Border
            {
                Width = 76, Height = 76, CornerRadius = new CornerRadius(38), Background = Kit.Frozen("#B30E0E0E"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false, Opacity = 0, Child = _flashGlyph,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
            };
            Grid.SetRow(_flash, 1);
            Panel.SetZIndex(_flash, 5);
            Root.Children.Add(_flash);
        }
        // Centred on the picture, not the window, so it sits beside a docked library rather than under it.
        _flash.Margin = new Thickness(Video.Margin.Left, 0, Video.Margin.Right, 0);
        _flashGlyph!.Data = playing ? PlayShape : PauseShape;
        _flashGlyph.Margin = new Thickness(playing ? 5 : 0, 0, 0, 0);
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(650)) { BeginTime = TimeSpan.FromMilliseconds(150) };
        var grow = new DoubleAnimation(0.85, 1.12, TimeSpan.FromMilliseconds(800)) { EasingFunction = new QuadraticEase() };
        _flash.Opacity = 1;
        _flash.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        var scale = (ScaleTransform)_flash.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    /// <summary>Subtitles shows an "on" face while a subtitle track is showing; Audio fades when there is nothing to switch to.</summary>
    private (string Subtitles, string Audio, double AudioOpacity, string AudioTip) TrackIconState()
    {
        bool media = _player.Current != null;
        bool subsOn = media && _player.SubtitleTrack >= 0;
        int audio = media ? _player.AudioTracks.Count(t => t.Id >= 0) : 0;
        return (subsOn ? "subtitles-on" : "subtitles", "audio-track", audio > 1 ? 1 : 0.45,
            audio > 1 ? $"Audio ({audio} tracks)" : media ? "Audio (only one track)" : "Audio");
    }
}
