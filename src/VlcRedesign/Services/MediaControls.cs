using System.IO;
using System.Windows.Threading;
using Windows.Media;

namespace VlcRedesign.Services;

/// <summary>
/// The Windows media controls for the player window: media keys while another window has focus, the media flyout
/// (title, play/pause, previous/next), and apps that pause what is playing (a dictation tool pauses the player
/// through these instead of muting its audio session). Buttons arrive on a WinRT thread and run on the UI thread.
/// </summary>
public sealed class MediaControls
{
    private readonly SystemMediaTransportControls _smtc;
    private readonly PlayerService _player;
    private readonly Dispatcher _ui;

    private MediaControls(SystemMediaTransportControls smtc, PlayerService player, Dispatcher ui)
    {
        _smtc = smtc;
        _player = player;
        _ui = ui;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsStopEnabled = true;
        _smtc.ButtonPressed += (_, e) => _ui.BeginInvoke(() => OnButton(e.Button));
        _player.StateChanged += (_, state) => OnState(state);
        _player.CurrentChanged += (_, path) => OnCurrent(path);
        _player.QueueChanged += (_, _) => UpdateSkips();
        OnCurrent(_player.Current);
        OnState(_player.State);
    }

    /// <summary>The controls for this window, or null where Windows has none to give (they are only a convenience).</summary>
    public static MediaControls? TryCreate(IntPtr hwnd, PlayerService player, Dispatcher ui)
    {
        try { return new MediaControls(SystemMediaTransportControlsInterop.GetForWindow(hwnd), player, ui); }
        catch (Exception e) { Diagnostics.Note("media controls unavailable: " + e.Message); return null; }
    }

    private void OnButton(SystemMediaTransportControlsButton button)
    {
        Diagnostics.Note("media button " + button);
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play when _player.State != PlaybackState.Playing:
            case SystemMediaTransportControlsButton.Pause when _player.State == PlaybackState.Playing:
                _player.TogglePlay();
                break;
            case SystemMediaTransportControlsButton.Stop: _player.Stop(); break;
            case SystemMediaTransportControlsButton.Next: _player.Next(); break;
            case SystemMediaTransportControlsButton.Previous: _player.Previous(); break;
        }
    }

    private void OnState(PlaybackState state)
    {
        _smtc.PlaybackStatus = state switch
        {
            PlaybackState.Playing => MediaPlaybackStatus.Playing,
            PlaybackState.Paused => MediaPlaybackStatus.Paused,
            PlaybackState.Opening => MediaPlaybackStatus.Changing,
            _ when _player.Current == null => MediaPlaybackStatus.Closed,
            _ => MediaPlaybackStatus.Stopped,
        };
        // Shown only while there is something to control, so an empty player never takes the media keys.
        _smtc.IsEnabled = _player.Current != null;
    }

    private void OnCurrent(string? path)
    {
        var display = _smtc.DisplayUpdater;
        display.ClearAll();
        if (path != null)
        {
            string title = Uri.TryCreate(path, UriKind.Absolute, out var uri) && !uri.IsFile ? path : Path.GetFileNameWithoutExtension(path);
            if (MediaFormats.IsAudio(path))
            {
                display.Type = MediaPlaybackType.Music;
                display.MusicProperties.Title = title;
            }
            else
            {
                display.Type = MediaPlaybackType.Video;
                display.VideoProperties.Title = title;
            }
        }
        display.Update();
        UpdateSkips();
    }

    private void UpdateSkips()
    {
        int count = _player.Queue.Count;
        _smtc.IsNextEnabled = count > 1 && (_player.Index + 1 < count || _player.Loop);
        _smtc.IsPreviousEnabled = _player.Current != null;
    }
}
