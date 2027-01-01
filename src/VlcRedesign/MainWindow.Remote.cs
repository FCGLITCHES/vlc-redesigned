using System.Net.Sockets;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Settings that react to the world outside the window: the web remote (Controls), "Continue where you left off: Ask"
/// (a short-lived prompt instead of a silent jump) and "Pause when another app uses audio" (Playback).
/// </summary>
public partial class MainWindow
{
    private WebRemote? _remote;
    private string? _remoteConfig;

    // Other-audio watch: polled only while the setting is on and VLC is playing, or paused by the watch itself.
    private readonly DispatcherTimer _otherAudioTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private int _otherLoudTicks, _otherQuietTicks;
    private bool _pausedForOthers, _ignoreOthersUntilQuiet, _pausingForOthers;

    private Border? _continuePill;
    private TextBlock? _continueText;
    private readonly DispatcherTimer _continueTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private long _continueMs;
    private TextBlock? _continueGo, _continueAlt;
    private bool _continueResumed;

    private void InitRemote()
    {
        _otherAudioTimer.Tick += (_, _) => PollOtherAudio();
        _player.StateChanged += (_, s) => OnStateForOthers(s);
        _player.CurrentChanged += (_, _) => HideContinue();
        // Stopping (or reaching the end) leaves nothing to continue.
        _player.StateChanged += (_, s) => { if (s is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error) Dispatcher.BeginInvoke(HideContinue); };
        _continueTimer.Tick += (_, _) => HideContinue();
        Closed += (_, _) =>
        {
            _otherAudioTimer.Stop();
            _continueTimer.Stop();
            StopRemote();
        };
    }

    private void ApplyRemote(string? key)
    {
        if (key is null or "controls.webremote" or "controls.port" or "controls.password") ApplyWebRemote(key != null);
        if (key is null or "playback.pauseothers") OnStateForOthers(_player.State);
    }

    // ---------------------------------------------------------------- web remote

    private void ApplyWebRemote(bool tell)
    {
        bool on = G.Bool("controls.webremote");
        var password = G.Get("controls.password");
        int port = int.TryParse(G.Get("controls.port").Trim(), out var p) ? p : -1;
        var config = on ? $"{port}\n{password}" : null;
        if (config == _remoteConfig && (_remote != null || !on)) return;
        StopRemote();
        _remoteConfig = config;
        if (!on) { if (tell) ShowOsd("Web remote off"); return; }
        if (password.Length == 0) { if (tell) ShowOsd("Set a web remote password to turn it on"); return; }
        if (port is < 1 or > 65535) { if (tell) ShowOsd("Web remote: the port must be 1–65535"); return; }
        try
        {
            _remote = WebRemote.Start(port, password, RemoteStatusAsync, RemoteCommandAsync);
            Diagnostics.Note($"web remote on port {port}");
            if (tell) ShowOsd($"Web remote on http://{DialogParts.LocalAddress()}:{port}");
        }
        catch (SocketException ex)
        {
            Diagnostics.Note($"web remote port {port}: {ex.SocketErrorCode}");
            if (tell) ShowOsd($"Web remote: port {port} is in use");
        }
    }

    private void StopRemote()
    {
        _remote?.Dispose();
        _remote = null;
        _remoteConfig = null;
    }

    private Task<RemoteStatus> RemoteStatusAsync() => Dispatcher.InvokeAsync(() =>
    {
        var state = _player.State switch
        {
            PlaybackState.Playing => "playing", PlaybackState.Paused => "paused", PlaybackState.Opening => "opening", _ => "stopped",
        };
        var title = _player.Current != null ? TitleText.Text : "";
        return new RemoteStatus(title, state, Math.Max(0, _time), Math.Max(0, _length), _player.Volume, _player.MaxVolume,
            _player.Muted, _fullscreen, Kit.Accent.Color.ToString().Remove(1, 2));
    }).Task;

    private Task RemoteCommandAsync(string command, double value) => Dispatcher.InvokeAsync(() =>
    {
        switch (command)
        {
            case "play": _player.TogglePlay(); break;
            case "stop": _player.Stop(); break;
            case "next": _player.Next(); break;
            case "previous": _player.Previous(); break;
            case "seek": _player.SeekBy((long)(Math.Clamp(value, -3600, 3600) * 1000)); break;
            case "position":
                if (_length <= 0) break;
                _player.SeekTo(Math.Clamp(value, 0, 1));
                // As the seek bar: show the target now, libVLC reports the new time once the seek lands.
                _time = (long)(Math.Clamp(value, 0, 1) * _length);
                UpdateTimeUi();
                break;
            case "volume": _player.Volume = (int)Math.Clamp(value, 0, _player.MaxVolume); break;
            case "mute": _player.Muted = !_player.Muted; break;
            case "fullscreen": ToggleFullscreen(); break;
        }
    }).Task;

    // ---------------------------------------------------------------- continue: ask

    /// <summary>
    /// "Continue from 12:34?" with Continue / Start over (playback starts from the beginning meanwhile), or, when the
    /// player already jumped there by itself, "Continued from 12:34" with Start over. Goes away by itself after 10 s.
    /// </summary>
    private void AskContinue(long ms, bool resumed = false)
    {
        if (_continuePill == null)
        {
            _continueText = Kit.Text("", 14, Kit.Frozen("#EAEAEA"));
            _continueText.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
            _continueText.VerticalAlignment = VerticalAlignment.Center;
            _continueText.Margin = new Thickness(4, 0, 14, 0);

            var go = _continueGo = Kit.Text("Continue", 14, Kit.Accent, FontWeights.SemiBold);
            go.VerticalAlignment = VerticalAlignment.Center;
            var goButton = new Border
            {
                Child = go, Background = Kit.AccentWash, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 5, 14, 6),
                Cursor = System.Windows.Input.Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(goButton, "Continue");
            goButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (_continueResumed) StartOver(); else ContinueNow(); };

            // The second choice is spelled out rather than an X, so it is clear dismissing means "from the beginning".
            var alt = _continueAlt = Kit.Text("Start over", 14, Kit.Fg2, FontWeights.SemiBold);
            alt.VerticalAlignment = VerticalAlignment.Center;
            var altButton = new Border
            {
                Child = alt, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 5, 12, 6), Background = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
            };
            altButton.MouseEnter += (_, _) => alt.Foreground = Kit.Fg1;
            altButton.MouseLeave += (_, _) => alt.Foreground = Kit.Fg2;
            altButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (_continueResumed) HideContinue(); else StartOver(); };
            var close = altButton;

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Kit.Icon("ui-recent", 20);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 6, 0);
            row.Children.Add(icon);
            row.Children.Add(_continueText);
            row.Children.Add(goButton);
            row.Children.Add(close);
            _continuePill = new Border
            {
                Child = row, Background = Kit.PanelFill, CornerRadius = new CornerRadius(18), Padding = new Thickness(12, 4, 6, 4),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(20, 20, 0, 0), Visibility = Visibility.Collapsed,
            };
            AutomationProperties.SetName(_continuePill, "Continue where you left off");
            Grid.SetRow(_continuePill, 1);
            Panel.SetZIndex(_continuePill, 6);
            Root.Children.Add(_continuePill);
        }
        _continueMs = ms;
        _continueResumed = resumed;
        _continueText!.Text = resumed ? $"Continued from {Clock(ms)}" : $"Continue from {Clock(ms)}?";
        _continueGo!.Text = resumed ? "Start over" : "Continue";
        _continueAlt!.Text = resumed ? "Keep going" : "Start over";
        // Beside a docked library, not under it.
        _continuePill.Margin = new Thickness(Video.Margin.Left + 10, 20, 0, 0);
        _continuePill.Visibility = Visibility.Visible;
        _continueTimer.Stop();
        _continueTimer.Start();
        Diagnostics.Note($"continue asked at {ms} ms");
    }

    private static string Clock(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private void ContinueNow()
    {
        var ms = _continueMs;
        HideContinue();
        if (ms > 0) _player.SeekTo(ms);
    }

    private void StartOver()
    {
        bool rewind = _continueResumed;
        HideContinue();
        if (rewind) _player.SeekTo(0L);
    }

    private void HideContinue()
    {
        _continueTimer.Stop();
        _continueMs = 0;
        if (_continuePill != null) _continuePill.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- pause when another app uses audio

    private void OnStateForOthers(PlaybackState state)
    {
        bool on = G.Bool("playback.pauseothers");
        if (!on) { _pausedForOthers = _ignoreOthersUntilQuiet = false; }
        else if (state == PlaybackState.Playing && _pausedForOthers && !_pausingForOthers)
        {
            // The user played again over the other sound: leave it until that sound stops.
            _pausedForOthers = false;
            _ignoreOthersUntilQuiet = true;
        }
        else if (state is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error) _pausedForOthers = false;
        bool watch = on && (state == PlaybackState.Playing || _pausedForOthers);
        if (watch && !_otherAudioTimer.IsEnabled) { _otherLoudTicks = _otherQuietTicks = 0; _otherAudioTimer.Start(); }
        else if (!watch) _otherAudioTimer.Stop();
    }

    private void PollOtherAudio()
    {
        bool loud = OtherAudio.Peak() > 0;
        _otherLoudTicks = loud ? _otherLoudTicks + 1 : 0;
        _otherQuietTicks = loud ? 0 : _otherQuietTicks + 1;
        if (_ignoreOthersUntilQuiet)
        {
            if (_otherQuietTicks >= 6) _ignoreOthersUntilQuiet = false;
            return;
        }
        // A second of other sound pauses (a notification ding doesn't); three quiet seconds resume what was paused here.
        if (_player.State == PlaybackState.Playing && _otherLoudTicks >= 2)
        {
            _pausedForOthers = true;
            _pausingForOthers = true;
            try { _player.SetPause(true); }
            finally { _pausingForOthers = false; }
            Diagnostics.Note("paused for another app's audio");
            ShowOsd("Paused: another app is playing sound");
        }
        else if (_pausedForOthers && _player.State == PlaybackState.Paused && _otherQuietTicks >= 6)
        {
            _pausingForOthers = true;
            try { _player.SetPause(false); }
            finally { _pausingForOthers = false; }
            Diagnostics.Note("resumed after another app's audio");
        }
    }
}
