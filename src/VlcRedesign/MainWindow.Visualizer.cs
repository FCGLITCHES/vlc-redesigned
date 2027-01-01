using System.ComponentModel;
using System.Windows;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>The audio visualizer: shown in the video area for audio-only items, in the style Settings picks.</summary>
public partial class MainWindow
{
    private void InitVisualizer()
    {
        Visualizer.Attach(_player);
        _player.CurrentChanged += (_, _) => ApplyVisualizer();
        _player.StateChanged += (_, _) => ApplyVisualizer();
        _player.TracksChanged += (_, _) => ApplyVisualizer();
        // Out of sight (the full library covers the video area, or the window is minimized) it stops drawing.
        DependencyPropertyDescriptor.FromProperty(VisibilityProperty, typeof(UIElement)).AddValueChanged(Video, (_, _) => ApplyVisualizer());
        StateChanged += (_, _) => ApplyVisualizer();
        ApplyVisualizer();
    }

    private void ApplyVisualizer()
    {
        int style = Math.Clamp(_settings.Playback.Visualizer, 0, VisualizerNames.Length - 1);
        var current = _player.Current;
        // Audio files by their extension (cover art some carry is not a video); anything else once it plays with no
        // video track (radio streams, audio in a video container).
        bool audioOnly = current != null && (MediaFormats.IsAudio(current)
            || _player.State == PlaybackState.Playing && !Video.HasVideo && _player.VideoTracks.Count == 0);
        bool show = style > 0 && audioOnly;
        bool seen = Video.Visibility == Visibility.Visible && WindowState != WindowState.Minimized;
        if (show) Visualizer.Look = style;
        // Hidden only for a while, it keeps its track (and the analysis so far); turned off or not audio, it lets go.
        Visualizer.Visibility = show && seen ? Visibility.Visible : Visibility.Collapsed;
        Visualizer.Track(show ? current : null);
    }
}
