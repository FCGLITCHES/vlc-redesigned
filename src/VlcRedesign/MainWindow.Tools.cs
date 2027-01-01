using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

// Menu tools: profiles, recording, capture devices, convert / stream, statistics and the Settings window.
public partial class MainWindow
{
    private static readonly string[] BuiltInProfiles = ["Movies", "Shows", "Music", "Work"];

    private bool _recording;
    private string? _recordSource, _recordFile, _streamSource, _streamAddress;
    private DateTime _liveStart;
    // A local file is recorded as a range of the source (_recordFrom.._recordLast), saved when recording stops; a jump in
    // time (a seek) closes the range and starts the next part. Saves run one at a time, after the window closes too.
    private bool _recordRange;
    private long _recordFrom, _recordLast;
    private int _recordPart;
    private string _recordFormat = "MP4";
    private Task _recordSaves = Task.CompletedTask;
    private int _recordSavesPending;
    private Border _livePill = null!;
    private TextBlock _liveText = null!;
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SettingsWindow? _settingsWindow;

    private void InitTools()
    {
        // "● REC 00:12" / "● LIVE http://…" pill over the top-centre of the video; click it to stop.
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Kit.Frozen("#E0473A"), VerticalAlignment = VerticalAlignment.Center };
        _liveText = Kit.Text("", 13, Kit.Fg1, FontWeights.SemiBold);
        _liveText.Margin = new Thickness(8, 0, 0, 0);
        var stop = Kit.Text("Stop", 13, Kit.Accent, FontWeights.SemiBold);
        stop.Margin = new Thickness(14, 0, 0, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, _liveText, stop } };
        _livePill = new Border
        {
            Background = Kit.Frozen("#E6090909"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 20, 0, 0),
            Child = row, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed, ToolTip = "Stop",
        };
        _livePill.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_recording) EndRecording(reload: true);
            else EndStream();
        };
        Grid.SetRow(_livePill, 1);
        Panel.SetZIndex(_livePill, 6);
        Root.Children.Add(_livePill);
        _liveTimer.Tick += (_, _) => UpdateLivePill();

        _player.TimeChanged += (_, t) => OnRecordTime(t);
        _player.CurrentChanged += (_, path) =>
        {
            // Output chains belong to one item: moving on ends them.
            if (_recording && !string.Equals(path, _recordSource, StringComparison.OrdinalIgnoreCase)) EndRecording(reload: false);
            if (_streamSource != null && !string.Equals(path, _streamSource, StringComparison.OrdinalIgnoreCase)) EndStream(reload: false);
        };
    }

    private void UpdateLivePill()
    {
        // A screen recording has its own bar outside the player (RecordingBar): anything shown here would be in the video.
        bool on = _recording || _streamSource != null;
        _livePill.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { _liveTimer.Stop(); return; }
        var t = DateTime.Now - _liveStart;
        _liveText.Text = _recording ? $"REC  {(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : $"LIVE  {_streamAddress}";
        if (!_liveTimer.IsEnabled) _liveTimer.Start();
    }

    // ---------------------------------------------------------------- recording

    private void ToggleRecord()
    {
        if (_recording) { EndRecording(reload: true); return; }
        var source = _player.Current;
        if (source == null) { ShowOsd("Nothing to record"); return; }

        var folder = _settings.General.Get("recording.folder");
        if (string.IsNullOrWhiteSpace(folder)) folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowOsd("Can't write to the recordings folder");
            return;
        }
        var stem = string.Concat(PlayerService.DisplayName(source).Split(System.IO.Path.GetInvalidFileNameChars()));
        if (stem.Length > 60) stem = stem[..60];
        var g = _settings.General;
        var format = RecordingChain.Formats.Contains(g.Get("recording.format")) ? g.Get("recording.format") : "MP4";
        var prefix = string.Concat(g.Get("recording.prefix").Trim().Split(System.IO.Path.GetInvalidFileNameChars()));
        if (prefix.Length == 0) prefix = "vlc-record";
        var file = System.IO.Path.Combine(folder,
            $"{prefix}-{DateTime.Now:yyyy-MM-dd-HH'h'mm'm'ss's'}-{System.IO.Path.GetFileNameWithoutExtension(stem)}{RecordingChain.Container(format).Extension}");
        _recording = true;
        _recordSource = source;
        _recordFile = file;
        _recordFormat = format;
        _liveStart = DateTime.Now;
        _recordRange = File.Exists(source) && _length > 0;
        if (_recordRange)
        {
            // Playback goes on untouched; the range is cut from the file when recording stops.
            _recordFrom = _recordLast = Math.Max(0, _player.Time);
            _recordPart = 1;
        }
        else
        {
            if (_streamSource != null) EndStream(reload: false);
            // Duplicate the stream: one branch keeps playing here, the other is copied to the file.
            _player.ItemOptions[source] = [$":sout=#duplicate{{dst=display,{RecordingChain.Destination(file, format)}}}"];
            _player.Reload();
        }
        UpdateLivePill();
        ShowOsd("Recording");
    }

    /// <summary>Called when the window closes: a live copy is finalised by the player's own shutdown, a range is saved.</summary>
    private void StopRecording()
    {
        if (_recording) EndRecording(reload: false);
    }

    private void EndRecording(bool reload)
    {
        if (!_recording) return;
        _recording = false;
        bool current = string.Equals(_player.Current, _recordSource, StringComparison.OrdinalIgnoreCase);
        if (_recordRange)
        {
            // Stopped on the same item: up to now, unless that is a jump from the last tick; moved on: up to the last tick.
            long now = _player.Time;
            long end = current && now >= _recordLast && now - _recordLast < 3000 ? now : _recordLast;
            SaveRange(_recordFrom, end);
        }
        else
        {
            if (_recordSource != null) _player.ItemOptions.Remove(_recordSource);
            if (reload && current) _player.Reload();
            if (_recordFile != null) ShowOsd($"Recording saved to {System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(_recordFile))}");
        }
        _recordSource = _recordFile = null;
        UpdateLivePill();
    }

    private void OnRecordTime(long time)
    {
        if (!_recording || !_recordRange || !string.Equals(_player.Current, _recordSource, StringComparison.OrdinalIgnoreCase)) return;
        // An item reopened in place (software decoding for subtitles) reports 0 until it is back at its spot: not a seek.
        if (Environment.TickCount64 - _player.ItemOpenedTick < 2000) return;
        long step = time - _recordLast;
        // Ticks come a few times a second: a step back, or one well beyond the playback rate, is a seek.
        if (step < -500 || step > 2000 + 1000 * Math.Max(1, _player.Rate))
        {
            SaveRange(_recordFrom, _recordLast);
            _recordFrom = time;
            _recordPart++;
        }
        _recordLast = time;
    }

    private void SaveRange(long from, long to)
    {
        if (_recordSource == null || _recordFile == null) return;
        if (to - from < 500) { Diagnostics.Note($"recording part {_recordPart} too short ({to - from} ms)"); return; }
        var file = _recordPart == 1 ? _recordFile
            : System.IO.Path.ChangeExtension(_recordFile, null) + $"-{_recordPart}" + System.IO.Path.GetExtension(_recordFile);
        var g = _settings.General;
        bool current = string.Equals(_player.Current, _recordSource, StringComparison.OrdinalIgnoreCase);
        // The tracks playing now, by position among their kind: libVLC numbers them the same way when it opens the file again.
        static int Index(IReadOnlyList<(int Id, string Name)> tracks, int id) => tracks.Where(t => t.Id >= 0).Select(t => t.Id).ToList().IndexOf(id);
        int audio = current ? Index(_player.AudioTracks, _player.AudioTrack) : -1;
        int subtitle = current && g.Bool("recording.subs") ? Index(_player.SubtitleTracks, _player.SubtitleTrack) : -1;
        var slaves = (_player.Attachments?.Invoke(_recordSource) ?? []).Concat(_player.ExternalSubtitles.Select(s => (false, s))).ToList();
        var request = new RecordingExport.Request(_recordSource, from, to, file, _recordFormat, g.Bool("recording.copy"),
            audio, subtitle, slaves, g.Get("performance.encoder"));
        Diagnostics.Note($"recording range {from}..{to} ms -> {file} copy={request.Copy} audio={audio} subtitle={subtitle}");
        _recordSavesPending++;
        if (!request.Copy) ShowOsd("Saving the recording…");
        var save = _recordSaves.ContinueWith(_ => RecordingExport.RunAsync(request), TaskScheduler.Default).Unwrap();
        _recordSaves = save;
        save.ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _recordSavesPending--;
            var result = t.IsCompletedSuccessfully ? t.Result : new RecordingExport.Result(false, false);
            if (t.Exception is { } ex) Diagnostics.Note("recording save failed: " + ex.InnerException?.Message);
            Diagnostics.Note($"recording {file}: saved={result.Saved} subtitlesDropped={result.SubtitlesDropped}");
            var folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file));
            ShowOsd(!result.Saved ? "The recording couldn't be saved"
                : result.SubtitlesDropped ? $"Recording saved to {folder}, without subtitles (this format can't be burnt in)"
                : $"Recording saved to {folder}");
        }), TaskScheduler.Default);
    }

    /// <summary>Called once the player is gone: recordings still being saved are finished before the process ends.</summary>
    private void FinishRecordingSaves()
    {
        if (_recordSavesPending == 0) return;
        Diagnostics.Note($"finishing {_recordSavesPending} recording save(s)");
        try { _recordSaves.Wait(); }
        catch (AggregateException ex) { Diagnostics.Note("recording save failed: " + ex.InnerException?.Message); }
    }

    // ---------------------------------------------------------------- capture, convert, stream

    private void OpenCaptureDevice() => OpenCaptureDevice(_screenRec != null ? 2 : 0);

    private void OpenCaptureDevice(int mode)
    {
        var folder = CaptureFolder(G.Get("recording.folder"), Environment.SpecialFolder.MyVideos);
        int playerScreen = ScreensFor(PlayerScreen)[0].Number;
        if (CaptureDialog.Ask(this, G, mode, ScreensFor(G.Get("capture.screen")), playerScreen, folder, _screenRec != null) is not { } capture) return;
        if (capture.Choice == CaptureDialog.Kind.Record)
        {
            if (capture.RecordWindow is { } window) _ = StartScreenRecording(null, window: window);
            else if (capture.RecordArea) _ = RecordAreaAsync();
            else _ = StartScreenRecording(capture.RecordScreens);
            return;
        }
        if (capture.Choice == CaptureDialog.Kind.StopRecord) { _ = StopScreenRecording(); return; }
        PlayerService.ItemTitles[capture.Mrl] = capture.DeviceTitle;
        _player.ItemOptions[capture.Mrl] = [.. capture.Options];
        OpenPaths([capture.Mrl]);
    }

    private void ShowConvert(IReadOnlyList<string> files) => ConvertDialog.Show(this, _settings, files);

    private void ShowStreamOut(string path)
    {
        if (StreamOutDialog.Ask(this, _settings, path) is not { } stream) return;
        if (_recording) EndRecording(reload: false);
        if (_streamSource != null && _streamSource != path) EndStream(reload: false);
        _player.ItemOptions[path] = [":sout=" + stream.Chain];
        _streamSource = path;
        _streamAddress = stream.Address;
        _liveStart = DateTime.Now;
        UpdateLivePill();
        if (string.Equals(_player.Current, path, StringComparison.OrdinalIgnoreCase)) _player.Reload();
        else OpenPaths([path]);
        try { Clipboard.SetText(stream.Address); ShowOsd("Stream address copied"); }
        catch (System.Runtime.InteropServices.COMException) { ShowOsd(stream.Address); }
    }

    private void EndStream(bool reload = true)
    {
        if (_streamSource == null) return;
        _player.ItemOptions.Remove(_streamSource);
        bool current = string.Equals(_player.Current, _streamSource, StringComparison.OrdinalIgnoreCase);
        _streamSource = _streamAddress = null;
        UpdateLivePill();
        if (reload && current) _player.Reload();
    }

    private void ShowStatisticsToggle()
    {
        _settings.Playback.ShowStatistics = !_settings.Playback.ShowStatistics;
        SetStatisticsVisible(_settings.Playback.ShowStatistics);
        if (_panel == PanelKind.Settings) BuildPanel(keepScroll: true);
    }

    // ---------------------------------------------------------------- profiles

    private ProfileSnapshot Snapshot() => new()
    {
        Playback = _settings.Playback, Video = _settings.Video, Audio = _settings.Audio, Subtitles = _settings.Subtitles,
        General = _settings.General.Values.Where(kv => ProfileSnapshot.Includes(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value),
        Volume = _player.Volume,
    };

    /// <summary>What a built-in profile starts as before the user changes anything in it.</summary>
    private static ProfileSnapshot DefaultProfile(string name)
    {
        // Movies, the first profile, is the neutral one: every option at its default.
        var p = new ProfileSnapshot();
        var presets = PlayerService.EqualizerPresets;
        switch (name)
        {
            case "Shows":
                // Dialogue first: the Voice EQ and loudness levelling between episodes.
                p.Audio.Equalizer = presets.ToList().IndexOf("Voice");
                p.General["audio.normalize"] = "true";
                break;
            case "Music":
                p.Playback.Visualizer = 1;
                p.General["audio.normalize"] = "true";
                p.General["playback.repeat"] = "All";
                break;
            case "Work":
                p.Volume = 60;
                p.General["audio.night"] = "true";
                p.General["interface.ontop"] = "true";
                break;
        }
        return p;
    }

    private void ApplyProfile(string name)
    {
        if (name != _settings.Profile)
        {
            _settings.ProfileData[_settings.Profile] = JsonSerializer.Serialize(Snapshot());
            ProfileSnapshot? snap = null;
            if (_settings.ProfileData.TryGetValue(name, out var json))
            {
                try { snap = JsonSerializer.Deserialize<ProfileSnapshot>(json); }
                catch (JsonException) { }
            }
            RestoreProfile(snap ?? DefaultProfile(name));
            _settings.Profile = name;
            _settings.Save();
        }
        ShowOsd($"Profile: {name}");
        if (_libMode != LibMode.Closed) Navigate(new LibLoc(name == "Music" ? "music" : "videos"));
    }

    private void RestoreProfile(ProfileSnapshot s)
    {
        _settings.Playback = s.Playback;
        _settings.Video = s.Video;
        _settings.Audio = s.Audio;
        _settings.Subtitles = s.Subtitles;
        _settings.Video.Normalize();
        // Only the profile's own options change (older saves held every option: the rest is ignored). Each one that
        // differs is applied as the Settings window applies it, and the item reloads once at most (ScheduleReload).
        var before = _settings.General.Values;
        var values = before.Where(kv => !ProfileSnapshot.Includes(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (k, v) in s.General)
            if (ProfileSnapshot.Includes(k)) values[k] = v;
        static string Value(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : GeneralPrefs.Defaults.GetValueOrDefault(k, "");
        var changed = before.Keys.Concat(values.Keys).Distinct()
            .Where(k => ProfileSnapshot.Includes(k) && Value(before, k) != Value(values, k)).ToList();
        _settings.General.Values = values;
        _player.Volume = s.Volume;
        ApplyVideoView();
        ApplyAdjust();
        ApplyStereo();
        ApplyEqualizer();
        ApplyAudioChain();
        ApplyVisualizer();
        SetStatisticsVisible(_settings.Playback.ShowStatistics);
        foreach (var k in changed) ApplyGeneralSettings(k);
        Diagnostics.Note($"profile options changed: {(changed.Count == 0 ? "none" : string.Join(", ", changed))}");
        ScheduleReload();
        if (_panel != PanelKind.None) BuildPanel(keepScroll: true);
    }

    private void NewProfile()
    {
        var name = InputDialog.Ask(this, "New Profile", "Profile Name",
            "The new profile starts with your current settings. Switch profiles from the menu at any time.", "e.g., Late Night");
        if (string.IsNullOrWhiteSpace(name)) return;
        if (Profiles.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            ApplyProfile(Profiles.First(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)));
            return;
        }
        _settings.CustomProfiles.Add(name);
        _settings.ProfileData[name] = JsonSerializer.Serialize(Snapshot());
        ApplyProfile(name);
    }

    // ---------------------------------------------------------------- settings window

    private DispatcherTimer? _settingsSync;
    private SettingsSync _settingsSyncPending;
    private bool _applyingSettingsChange;

    [Flags]
    private enum SettingsSync { None = 0, Picture = 1, Audio = 2, All = 4 }

    /// <summary>
    /// Values changed outside the Settings window (panel sliders, resets, profiles, presets, a new video): bring an open
    /// window up to date from the live settings objects. Picture values move in place; audio and wider changes rebuild
    /// only the page on screen (see <see cref="SettingsWindow.Reload"/>). Coalesced, so a panel drag costs one update
    /// when it pauses, and held while any drag is in progress so it never cancels one or stalls the video during it.
    /// Changes made in the Settings window are already shown there and are skipped.
    /// </summary>
    private void SyncSettingsWindow(SettingsSync what = SettingsSync.All)
    {
        if (_applyingSettingsChange || _settingsWindow is not { IsLoaded: true }) return;
        _settingsSyncPending |= what;
        _settingsSync ??= new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, (_, _) =>
        {
            if (_settingsWindow is not { IsLoaded: true } w)
            {
                _settingsSync!.Stop();
                _settingsSyncPending = SettingsSync.None;
                return;
            }
            if (Mouse.Captured != null && Mouse.LeftButton == MouseButtonState.Pressed) return;
            _settingsSync!.Stop();
            var pending = _settingsSyncPending;
            _settingsSyncPending = SettingsSync.None;
            if (pending.HasFlag(SettingsSync.All)) w.Reload();
            else
            {
                if (pending.HasFlag(SettingsSync.Audio)) w.Reload("audio");
                if (pending.HasFlag(SettingsSync.Picture)) w.RefreshPicture();
            }
        }, Dispatcher);
        _settingsSync.Stop();
        _settingsSync.Start();
    }

    private void ShowSettings() => ShowSettingsPage(null);

    private void ShowSettingsPage(string? page)
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            if (page != null) _settingsWindow.ShowPage(page);
            _settingsWindow.Activate();
            return;
        }
        SettingsWindow.AudioDevices ??= () => _player.OutputDevices.Select(d => d.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith("Default", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        _settingsWindow = new SettingsWindow(this, _settings, page);
        _settingsWindow.Changed += OnSettingChanged;
        _settingsWindow.ActionRequested += OnSettingsAction;
        _settingsWindow.Closed += (_, _) => { _settingsWindow = null; _settings.Save(); };
        _settingsWindow.Show();
    }

    private void OnSettingChanged(string key)
    {
        _applyingSettingsChange = true;
        try
        {
            switch (key)
            {
                case "video.picture": ApplyAdjust(); break;
                case "audio.equalizer": ApplyEqualizer(); ApplyAudioChain(); break;
                case "subtitles.style": ScheduleReload(); break;
                default: ApplyGeneralSettings(key); break;
            }
        }
        finally { _applyingSettingsChange = false; }
        if (_panel != PanelKind.None) BuildPanel(keepScroll: true);
    }

    private void OnSettingsAction(string action)
    {
        switch (action)
        {
            case "restart": _settings.Save(); RestartApp(); break;
            case "update-check": _ = CheckForUpdates(quiet: false); break;
            case "clear-history":
                if (!Confirm("Clear history?", "Recently played items, saved playback positions and the taskbar's recent list will be cleared.", "Clear")) break;
                ClearJumpList();
                _settings.Recent.Clear();
                _settings.ResumePositions.Clear();
                _settings.Save();
                ShowOsd("History cleared");
                if (_libMode != LibMode.Closed) RenderLibrary();
                break;
            case "edit-shortcuts":
                EditShortcuts();
                break;
            case "reset-shortcuts":
                ResetShortcuts();
                break;
            case "rescan-plugins":
                // libVLC rebuilds plugins.dat on its next start when the cache is missing.
                var cache = System.IO.Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64", "plugins", "plugins.dat");
                try { if (File.Exists(cache)) File.Delete(cache); ShowOsd("Plugins will be rescanned on the next start"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowOsd("Can't reset the plugin cache"); }
                break;
            case "find-extensions":
                Process.Start(new ProcessStartInfo("https://addons.videolan.org/browse?cat=226") { UseShellExecute = true });
                break;
        }
    }
}
