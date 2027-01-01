using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

public partial class MainWindow : Window
{
    private readonly PlayerService _player;
    // Read by the start-up thread while WPF loaded (Warmup); the one copy the app works on.
    private readonly AppSettings _settings = Warmup.TakeSettings();
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private IntPtr _hwnd;
    private bool _fullscreen;
    private bool _uiHidden;
    private WindowState _stateBeforeFullscreen;
    private Rect _fullscreenRestore;
    private bool _maxButtonHot;
    private long _length;
    private long _time;

    public MainWindow()
    {
        Diagnostics.Mark("ctor");
        InitializeComponent();
        Diagnostics.Mark("InitializeComponent done");
        _player = new PlayerService(Dispatcher, Video);
        // Videos with a subtitle file beside them start software-decoded so the subtitle shows from the first frame.
        _player.SubtitlesExpected = path =>
        {
            if (IsUrl(path) || !_settings.General.Bool("subtitles.enable") || !_settings.General.Bool("subtitles.autoload")) return false;
            try
            {
                var dir = Path.GetDirectoryName(path);
                var stem = Path.GetFileNameWithoutExtension(path);
                return dir != null && Directory.EnumerateFiles(dir, stem + "*").Any(f =>
                    Array.Exists(MediaFormats.Subtitles, e => e != ".txt" && f.EndsWith(e, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception) { return false; }
        };

        if (_settings.General.Bool("interface.remember")) RestoreWindowPlacement();
        // Test runs: VLC_REDESIGN_WINDOW_AT=left,top (device-independent pixels) keeps the window on a chosen screen.
        if (Environment.GetEnvironmentVariable("VLC_REDESIGN_WINDOW_AT") is { Length: > 0 } at && at.Split(',') is [var atLeft, var atTop]
            && double.TryParse(atLeft, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
            && double.TryParse(atTop, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            WindowState = WindowState.Normal;
            Left = x;
            Top = y;
        }
        // WPF activates a window as it shows it, which took the keyboard (and a game's controller) from the user.
        if (BackgroundRun) ShowActivated = false;
        // "Always on top" used to live in AppSettings; move it to the Preferences key once, then drop the old flag.
        if (_settings.AlwaysOnTop) { _settings.General.Set("interface.ontop", true); _settings.AlwaysOnTop = false; }
        ApplyTopmost();
        _player.Loop = _settings.Loop;
        _player.RepeatOne = _settings.RepeatOne;
        _player.Volume = _settings.Volume;
        _player.Muted = _settings.Muted;
        UpdateVolumeUi();

        _player.StateChanged += (_, s) => OnStateChanged(s);
        _player.TimeChanged += (_, t) => { _time = t; UpdateTimeUi(); };
        _player.LengthChanged += (_, l) => { _length = l; UpdateTimeUi(); };
        _player.CurrentChanged += (_, path) => OnCurrentChanged(path);
        _player.VolumeChanged += (_, _) => UpdateVolumeUi();
        _player.ExternalMuteChanged += (_, muted) => { if (muted) ShowOsd("Muted by another app — press M to unmute"); };

        Seek.Seeking += (_, p) =>
        {
            _player.SeekTo(p);
            if (_length > 0) { _time = (long)(p * _length); UpdateTimeUi(); }
        };
        Volume.VolumeChanging += (_, v) => _player.Volume = (int)v;

        _idleTimer.Tick += (_, _) => HideFullscreenChrome();

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => Diagnostics.Mark("Loaded");
        ContentRendered += (_, _) => { Diagnostics.Mark("ContentRendered"); SvgIcon.RememberStartupIcons(); Warmup.ReleaseWpf(); };
        PreviewKeyDown += OnPreviewKeyDown;
        Drop += OnDrop;
        DragOver += OnDragOver;
        Video.MouseLeftButtonDown += OnVideoMouseDown;
        Video.MouseWheel += OnVideoWheel;
        Video.MouseRightButtonUp += (_, _) => ShowRightClickMenu();
        MouseMove += (_, _) => { if (ChromeAutoHides && !_uiHidden) ShowFullscreenChrome(); };
        StateChanged += (_, _) => UpdateWindowFrame();
        SizeChanged += (_, _) => UpdateMaximizedInset();
        LocationChanged += (_, _) => UpdateMaximizedInset();
        InitPanels();
        InitLibrary();
        InitTools();
        InitPrefs();
        InitCustomize();
        InitScrub();
        InitWatching();
        InitTv();
        InitLyrics();
        InitWelcome();
        InitTestScript();
        InitEmptyState();
        InitNativeVideo();
        UpdateTimeUi();
    }

    // ---------------------------------------------------------------- opening

    public void OpenPaths(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return;
        _player.Open(list);
    }

    /// <summary>Files handed over by a second launch (Explorer "Open"); queued instead when the setting asks for it.</summary>
    public void OpenForwarded(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (TryAttachSubtitles(list)) return;
        paths = list;
        if (_settings.General.Bool("library.enqueue") && _player.Current != null) _player.Enqueue(paths);
        else OpenPaths(paths);
    }

    /// <summary>Whether a second launch of the player (with or without files) belongs to this window.</summary>
    public bool TakesOtherLaunches(bool withFiles) => Program.TakesOtherLaunches(_settings, withFiles);

    /// <summary>A test run that must leave the foreground alone (see <see cref="TakeForeground"/>).</summary>
    private static bool BackgroundRun => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR"))
        && Environment.GetEnvironmentVariable("VLC_REDESIGN_FOREGROUND") != "1";

    /// <summary>
    /// The first window of a launch comes up in front. Showing it only activated it within the app, and the right to
    /// take the foreground that Explorer gives a launch had lapsed by then, so it opened behind the window it was
    /// started from (measured 2026-12-08). Program.Main claims that right as the launch starts; it is used here only
    /// while the window the launch started from is still in front, so a user who moved on to another app keeps it.
    /// Test runs (their own settings folder) stay in the background unless VLC_REDESIGN_FOREGROUND=1, so they never
    /// take the keyboard from whoever is at the machine.
    /// </summary>
    public void TakeForeground()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (BackgroundRun) return;
        var front = GetForegroundWindow();
        GetWindowThreadProcessId(front, out uint owner);
        if (owner == (uint)Environment.ProcessId) return;
        if (front != Program.LaunchForeground && front != IntPtr.Zero)
        {
            Diagnostics.Mark("take foreground: left alone (the user moved to another window)");
            return;
        }
        bool taken = SetForegroundWindow(_hwnd);
        Diagnostics.Mark($"take foreground: {(taken ? "taken" : "refused")}");
    }

    /// <summary>
    /// Another launch (a file opened from Explorer) brings the window into view: out of the tray, out of the taskbar
    /// (back to maximized if it was), and in front. The launch hands over its right to take the foreground first
    /// (<see cref="Program"/>); without it Windows leaves the window behind and flashes its taskbar button.
    /// </summary>
    public void BringToFront()
    {
        if (!IsVisible) Show();
        // SW_RESTORE returns a minimized window to the state it had before, maximized included.
        if (WindowState == WindowState.Minimized && _hwnd != IntPtr.Zero) ShowWindow(_hwnd, 9);
        else if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Topmost = true;
        ApplyTopmost();
        bool front = Activate();
        Focus();
        Diagnostics.Note($"bring to front: activated={front} state={WindowState}");
    }

    private void OpenFiles()
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = MediaFormats.OpenFileFilter, Title = "Open Files", ClientGuid = PickerMemory.Media };
        if (dlg.ShowDialog(this) == true) OpenPaths(dlg.FileNames);
    }

    private void OpenFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Open Folder", Multiselect = true, ClientGuid = PickerMemory.Media };
        if (dlg.ShowDialog(this) == true) OpenPaths(dlg.FolderNames);
    }

    private void OpenNetworkStream()
    {
        var urls = NetworkStreamDialog.Ask(this);
        if (urls.Count > 0) OpenPaths(urls);
    }

    private void AddSubtitleFile()
    {
        var dlg = new OpenFileDialog { Filter = MediaFormats.SubtitleFilter, Title = "Add Subtitle File", ClientGuid = PickerMemory.Tracks };
        if (_player.Current is { } cur && File.Exists(cur)) dlg.InitialDirectory = Path.GetDirectoryName(cur);
        if (dlg.ShowDialog(this) == true) _player.AddSubtitle(dlg.FileName);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Handled) return;
        var items = DroppedItems(e.Data);
        if (items.Count == 0) return;
        if (TryAttachSubtitles(items)) return;
        OpenPaths(items);
    }

    // Subtitle files dropped on (or opened while) a playing video are attached rather than played.
    private bool TryAttachSubtitles(IReadOnlyList<string> items)
    {
        if (_player.Current == null || items.Count == 0 || !items.All(p => File.Exists(p) && MediaFormats.IsSubtitle(p))) return false;
        foreach (var sub in items) _player.AddSubtitle(sub);
        ShowOsd(items.Count == 1 ? "Subtitle added" : $"{items.Count} subtitles added");
        return true;
    }

    // ---------------------------------------------------------------- player → UI

    private void OnStateChanged(PlaybackState state)
    {
        bool playing = state == PlaybackState.Playing;
        PlayGlyph.Glyph = playing ? "pause" : "play";
        PlayButton.Tag = playing ? "pause" : null;
        PlayButton.ToolTip = playing ? "Pause (Space)" : "Play (Space)";
        Native.KeepDisplayOn(playing && Video.HasVideo && _settings.General.Bool("video.screensaver"));

        if (state == PlaybackState.Playing) TryResume();
        if (state == PlaybackState.Error && _player.Current is { } failed && (IsUrl(failed) || File.Exists(failed)))
            ShowOsd("Can't play this file");
        if (state is PlaybackState.Idle or PlaybackState.Ended)
        {
            if (state == PlaybackState.Ended && _player.Current is { } done) _settings.ResumePositions.Remove(done);
            _time = 0;
            UpdateTimeUi();
        }
    }

    private string? _resumeCheckedFor;
    // The item _time and _length describe: the player has already moved on when CurrentChanged arrives.
    private string? _timedItem;

    private void TryResume()
    {
        var cur = _player.Current;
        if (cur == null || _resumeCheckedFor == cur) return;
        _resumeCheckedFor = cur;
        if (!_settings.General.Bool("privacy.resume") || _settings.General.Get("playback.continue") == "Never" || ExcludedFromHistory(cur)) return;
        if (!_settings.ResumePositions.TryGetValue(cur, out var ms) || ms <= 10_000) return;
        if (_settings.General.Get("playback.continue") == "Ask") AskContinue(ms);
        else
        {
            _player.SeekTo(ms);
            AskContinue(ms, resumed: true);
        }
    }

    private void OnCurrentChanged(string? path)
    {
        SaveResumePosition();
        _timedItem = path;
        // A reload (subtitle switch, option change) restarts the same item where it was: no second resume or prompt.
        if (path == null || _player.LastReason is PlayReason.Open or PlayReason.Advance) _resumeCheckedFor = null;
        _time = 0;
        _length = 0;
        UpdateTimeUi();
        if (path == null)
        {
            TitleText.Text = "VLC Media Player";
            Title = "VLC Media Player";
            return;
        }
        // A new video is one the user opened (even the same file again) or the queue moved on to. Repeat One and
        // reloads (subtitle switch, option change, renderer switch) restart the same video and keep what the user set.
        bool newItem = _player.LastReason is PlayReason.Open or PlayReason.Advance;
        if (newItem && _settings.General.Get("video.filters") == "Reset to default")
        {
            ResetFilters();
            Diagnostics.Note("filters reset for new item");
        }

        bool isUrl = Uri.TryCreate(path, UriKind.Absolute, out var uri) && !uri.IsFile;
        // Capture devices and the desktop have no file or host name; they carry a title of their own.
        bool device = PlayerService.ItemTitles.TryGetValue(path, out var deviceName);
        string name = PlayerService.DisplayName(path);
        TitleText.Text = name;
        Title = _settings.General.Bool("interface.filetitle") ? $"{name} - VLC Media Player" : "VLC Media Player";
        FolderText.Text = _tvByUrl.ContainsKey(path) ? "Live TV" : device ? "Capture" : isUrl ? (uri!.Host is { Length: > 0 } host ? host : uri.Scheme.ToUpperInvariant())
            : Path.GetFileName(Path.GetDirectoryName(path)) ?? "Videos";
        if (device) return;
        if (!isUrl && !File.Exists(path) && !Directory.Exists(path))
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ShowOsd("File not found"));
        // "Save recently played items" covers Windows' recent list (jump list) as well as the app's own.
        if (!_settings.General.Bool("privacy.recent") || ExcludedFromHistory(path)) return;
        if (!isUrl && File.Exists(path))
        {
            // The shell rejects paths it can't resolve (missing, or no registered handler); the jump list is optional.
            try { JumpList.AddToRecentCategory(path); }
            catch (Exception) { }
        }
        _settings.AddRecent(path);
    }

    private void SaveResumePosition()
    {
        var cur = _timedItem;
        if (cur == null || _length <= 0 || !_settings.General.Bool("privacy.resume") || _tvByUrl.ContainsKey(cur)) return;
        if (ExcludedFromHistory(cur)) { _settings.ResumePositions.Remove(cur); return; }
        // Like VLC: remember only for longer media and not right at the start or end.
        if (_length > 5 * 60_000 && _time > 10_000 && _time < _length - 20_000)
            _settings.ResumePositions[cur] = _time;
        else
            _settings.ResumePositions.Remove(cur);
        if (_settings.ResumePositions.Count > 200)
            foreach (var k in _settings.ResumePositions.Keys.Take(_settings.ResumePositions.Count - 200).ToList())
                _settings.ResumePositions.Remove(k);
    }

    private void UpdateTimeUi()
    {
        bool media = _player.Current != null;
        Seek.IsEnabled = media;
        if (!CurrentTimeEditor.IsVisible) CurrentTimeButton.Content = media ? FormatTime(_time, _length) : "-:--";
        DurationButton.Content = !media ? "-:--"
            : _settings.ShowRemainingTime && _length > 0 ? "-" + FormatTime(Math.Max(0, _length - _time), _length)
            : FormatTime(_length, _length);
        if (!Seek.IsDragging) Seek.Position = _length > 0 ? Math.Clamp((double)_time / _length, 0, 1) : 0;
    }

    private void UpdateVolumeUi()
    {
        Volume.Volume = _player.Muted ? 0 : _player.Volume;
        MuteButton.ToolTip = _player.ExternallyMuted ? "Muted by Windows or another app — Unmute (M)"
            : _player.Muted ? "Unmute (M)" : $"Volume {_player.Volume}% — Mute (M)";
    }

    /// <summary>m:ss, or h:mm:ss once the item (<paramref name="scale"/>) runs an hour or more, so both ends line up.</summary>
    private static string FormatTime(long ms, long scale = 0)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return Math.Max(ms, scale) >= 3_600_000
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private static bool TryParseTime(string text, out long ms)
    {
        ms = 0;
        var parts = text.Trim().Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > 3) return false;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var v) || v < 0) return false;
            total = total * 60 + v;
        }
        ms = (long)(total * 1000);
        return true;
    }

    // ---------------------------------------------------------------- controls

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_player.Current == null) { OpenFiles(); return; }
        _player.TogglePlay();
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => _player.Previous();
    private void NextButton_Click(object sender, RoutedEventArgs e) => _player.Next();
    private void MuteButton_Click(object sender, RoutedEventArgs e) => _player.Muted = !_player.Muted;

    private void DurationButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowRemainingTime = !_settings.ShowRemainingTime;
        DurationButton.ToolTip = _settings.ShowRemainingTime ? "Show duration" : "Show remaining time";
        UpdateTimeUi();
    }

    private void CurrentTimeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_player.Current == null || !_player.IsSeekable) return;
        CurrentTimeEditor.Text = FormatTime(_time, _length);
        CurrentTimeButton.Visibility = Visibility.Hidden;
        CurrentTimeEditor.Visibility = Visibility.Visible;
        CurrentTimeEditor.Focus();
        CurrentTimeEditor.SelectAll();
    }

    private void CurrentTimeEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (TryParseTime(CurrentTimeEditor.Text, out var ms)) _player.SeekTo(ms);
            EndTimeEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndTimeEdit();
            e.Handled = true;
        }
    }

    private void CurrentTimeEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EndTimeEdit();

    private void EndTimeEdit()
    {
        if (CurrentTimeEditor.Visibility != Visibility.Visible) return;
        CurrentTimeEditor.Visibility = Visibility.Collapsed;
        CurrentTimeButton.Visibility = Visibility.Visible;
        Keyboard.Focus(this);
        UpdateTimeUi();
    }

    private void FolderButton_Click(object sender, RoutedEventArgs e)
    {
        var cur = _player.Current;
        if (cur != null && File.Exists(cur))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{cur}\"") { UseShellExecute = true });
        else
            OpenFolder();
    }

    // ---------------------------------------------------------------- menus

    private IEnumerable<string> Profiles => new[] { "Movies", "Shows", "Music", "Work" }.Concat(_settings.CustomProfiles);

    private void MoreButton_Click(object sender, RoutedEventArgs e) => ShowMainMenu(MoreButton, PlacementMode.Bottom);

    /// <summary>Figma "menu" (6062:13354), opened from the top bar's More button.</summary>
    private void ShowMainMenu(UIElement target, PlacementMode placement) =>
        Kit.ToggleMenu(target, () => BuildMainMenu(target, placement));

    private ContextMenu BuildMainMenu(UIElement target, PlacementMode placement)
    {
        var menu = NewMenu(target, placement, 375);
        AddOpenItems(menu.Items);
        menu.Items.Add(new Separator());

        // Figma "Profiles" (6648:20666).
        var profile = Item($"Profile ({_settings.Profile})", "menu-profile", null, null);
        foreach (var name in Profiles)
        {
            var n = name;
            profile.Items.Add(Sub(Item(n, null, null, () => ApplyProfile(n), check: n == _settings.Profile)));
        }
        profile.Items.Add(new Separator());
        profile.Items.Add(Item("New", "menu-add", null, NewProfile));
        menu.Items.Add(profile);

        menu.Items.Add(Item("Keyboard Shortcuts", "menu-hotkeys", null, ShowShortcuts));
        menu.Items.Add(Item("Customize Player", "menu-paint", null, ShowCustomize));
        menu.Items.Add(Item("Settings", "menu-settings", "Ctrl + P", ShowSettings));
        menu.Items.Add(Item("About VLC", "menu-info", "Shift + F1", ShowAbout));
        return menu;
    }

    /// <summary>Figma "right-click menu" (6065:13616), opened on the video.</summary>
    private void ShowRightClickMenu()
    {
        var menu = NewMenu(Video, PlacementMode.MousePoint, 292);
        bool playing = _player.State == PlaybackState.Playing;
        menu.Items.Add(Item(playing ? "Pause" : "Play", playing ? "menu-pause" : "menu-play", "Space", PlayPause));
        menu.Items.Add(Item("Stop", "menu-stop", "S", _player.Stop));
        menu.Items.Add(Item("Previous Item", "menu-previous", "P", _player.Previous));
        menu.Items.Add(Item("Next Item", "menu-next", "N", _player.Next));
        menu.Items.Add(Item(_recording ? "Stop Recording" : "Record", "menu-record", "R", ToggleRecord, check: _recording));
        menu.Items.Add(_screenRec != null
            ? Item("Stop Screen Recording", "menu-screen-record", "Ctrl + Shift + R", () => _ = StopScreenRecording(), check: true)
            : ScreenMenu("Record Screen", "menu-screen-record", "Ctrl + Shift + R", s => _ = StartScreenRecording(s)));
        if (_screenRec == null)
        {
            menu.Items.Add(Item("Record Area…", "menu-screen-record", null, () => _ = RecordAreaAsync()));
            menu.Items.Add(WindowMenu());
        }
        menu.Items.Add(ScreenMenu("Screenshot", "menu-screenshot", "Ctrl + Shift + S", s => _ = ScreenshotAsync(s)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(_uiHidden ? "Show UI" : "Hide UI", "menu-hide-ui", "Ctrl + \\", ToggleHideUi));
        menu.Items.Add(new Separator());

        var playback = Item("Playback", "menu-playback", null, null);
        AddPlaybackItems(playback.Items, submenu: true);
        menu.Items.Add(playback);
        menu.Items.Add(Item("Play on a Device", "menu-streaming", null, () => Dispatcher.BeginInvoke(() => ShowCastMenu(Video, PlacementMode.MousePoint)), check: _player.Renderer != null));

        var video = Item("Video", "menu-video", null, null);
        video.Items.Add(Sub(Item("Fullscreen", null, "F", ToggleFullscreen, check: _fullscreen)));
        video.Items.Add(Sub(Item("Always on Top", null, null, ToggleAlwaysOnTop, check: AlwaysOnTop)));
        video.Items.Add(Item("Take Snapshot", null, "Shift + S", TakeSnapshot));
        menu.Items.Add(video);

        var audio = Item("Audio", "menu-audio", null, null);
        AddAudioItems(audio.Items, submenu: true);
        audio.Items.Add(new Separator());
        audio.Items.Add(Sub(Item("Mute", null, "M", () => _player.Muted = !_player.Muted, check: _player.Muted)));
        audio.Items.Add(Item("Volume Up", null, "Up", () => _player.Volume += 5));
        audio.Items.Add(Item("Volume Down", null, "Down", () => _player.Volume -= 5));
        menu.Items.Add(audio);

        var subtitle = Item("Subtitle", "menu-subtitle", null, null);
        AddSubtitleItems(subtitle.Items, submenu: true);
        menu.Items.Add(subtitle);
        menu.Items.Add(new Separator());

        var more = Item("More Settings", "menu-more-settings", null, null);
        more.Items.Add(Item("Keyboard Shortcuts", null, null, ShowShortcuts));
        more.Items.Add(Item("Customize Player", null, null, ShowCustomize));
        more.Items.Add(Item("Settings", null, "Ctrl + P", ShowSettings));
        more.Items.Add(Item("About VLC", null, "Shift + F1", ShowAbout));
        menu.Items.Add(more);

        var playlist = Item("Playlist", "menu-playlist", null, null);
        AddPlaylistItems(playlist.Items, submenu: true);
        menu.Items.Add(playlist);

        var open = Item("Open Media", "menu-open-media", null, null);
        AddOpenItems(open.Items);
        menu.Items.Add(open);

        menu.Items.Add(Item("Quit VLC", "menu-quit", "Ctrl + Q", Close));
        menu.IsOpen = true;
        _rightMenu = menu;
    }

    private ContextMenu? _rightMenu; // the last right-click menu, for the test scripts

    private void AddOpenItems(ItemCollection items)
    {
        items.Add(Item("Open File(s)", "menu-file", "Ctrl + O", OpenFiles));
        items.Add(Item("Open Folder", "menu-folder", "Ctrl + F", OpenFolder));
        items.Add(Item("Open Network Stream", "menu-streaming", "Ctrl + N", OpenNetworkStream));
        items.Add(Item("Open Disc", "menu-disc", "Ctrl + D", OpenDisc));
        items.Add(Item("Open Capture Device", "menu-capture-device", "Ctrl + C", OpenCaptureDevice));
        items.Add(Item("Convert", "menu-swap", "Ctrl + R", () => ShowConvert(_player.Current is { } c && File.Exists(c) ? [c] : [])));

        var recent = Item("Open Recent", "menu-recent", null, null);
        foreach (var path in _settings.Recent.Take(10))
        {
            var p = path;
            recent.Items.Add(Item(Path.GetFileName(p) is { Length: > 0 } n ? n : p, null, null, () => OpenPaths([p])));
        }
        if (recent.Items.Count > 0)
        {
            recent.Items.Add(new Separator());
            recent.Items.Add(Item("Clear", null, null, () => _settings.Recent.Clear()));
        }
        else
        {
            recent.Items.Add(Placeholder("No recent media"));
        }
        items.Add(recent);
    }

    private void AddAudioItems(ItemCollection items, bool submenu)
    {
        foreach (var (id, name) in _player.AudioTracks)
        {
            var i = id;
            items.Add(Sub(Item(name, null, null, () => _player.AudioTrack = i, check: id == _player.AudioTrack), submenu));
        }
        if (items.Count == 0) items.Add(Placeholder("No audio tracks"));
        if (submenu && _player.Current is { } song && MediaFormats.IsAudio(song)) items.Add(Sub(Item("Lyrics", null, "Y", ToggleLyrics, check: LyricsWanted)));
    }

    private void AddSubtitleItems(ItemCollection items, bool submenu)
    {
        foreach (var (id, name) in _player.SubtitleTracks)
        {
            var i = id;
            items.Add(Sub(Item(name, null, null, () => PickSubtitle(i), check: id == _player.SubtitleTrack), submenu));
        }
        if (items.Count > 0) items.Add(new Separator());
        items.Add(_player.Current == null
            ? Placeholder("Add Subtitle File…")
            : Item("Add Subtitle File…", null, null, AddSubtitleFile));
        if (_player.Current == null) return;
        items.Add(Item("Find Subtitles Online", null, null, () => { OpenPanel(PanelKind.Tracks, 2); FindSubtitles(); }));
        items.Add(Item("Larger", null, "Ctrl + =", () => ResizeSubtitles(1)));
        items.Add(Item("Smaller", null, "Ctrl + -", () => ResizeSubtitles(-1)));
    }

    private void AddPlaybackItems(ItemCollection items, bool submenu)
    {
        var speed = Item("Speed", null, $"{_player.Rate:0.##}×", null);
        foreach (var r in new[] { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f, 3f })
        {
            var rate = r;
            speed.Items.Add(Sub(Item(r == 1f ? "Normal" : $"{r:0.##}×", null, null, () => _player.Rate = rate,
                check: Math.Abs(_player.Rate - r) < 0.01f)));
        }
        items.Add(speed);
        items.Add(Sub(Item("Repeat All", null, "L", ToggleLoop, check: _player.Loop), submenu));
        items.Add(Sub(Item("Repeat One", null, null, ToggleRepeatOne, check: _player.RepeatOne), submenu));
        items.Add(new Separator());
        items.Add(Item("Jump Forward", null, "Right", () => SkipBy(10_000)));
        items.Add(Item("Jump Backward", null, "Left", () => SkipBy(-10_000)));
        items.Add(Item("Next Frame", null, "E", _player.NextFrame));
        items.Add(Item("Previous Frame", null, "Shift + E", PreviousFrame));
        items.Add(Item(_loopEnd != null ? "Stop A-B Loop" : _loopStart != null ? "End A-B Loop Here" : "Start A-B Loop Here", null, "Shift + L", ToggleAbLoop));
    }

    private void AddPlaylistItems(ItemCollection items, bool submenu)
    {
        var q = _player.Queue;
        int start = Math.Max(0, Math.Min(_player.Index - 7, q.Count - 15));
        for (int i = start; i < Math.Min(q.Count, start + 15); i++)
        {
            int idx = i;
            var label = Uri.TryCreate(q[i], UriKind.Absolute, out var u) && !u.IsFile ? q[i] : Path.GetFileName(q[i]);
            items.Add(Sub(Item(label, null, null, () => _player.PlayAt(idx), check: i == _player.Index), submenu));
        }
        if (q.Count == 0) items.Add(Item("Open File(s)…", null, "Ctrl + O", OpenFiles));
    }

    private void PlayPause()
    {
        if (_player.Current == null) OpenFiles();
        else _player.TogglePlay();
    }

    private void ToggleLoop()
    {
        _player.Loop = _settings.Loop = !_player.Loop;
        if (_player.Loop) _player.RepeatOne = _settings.RepeatOne = false;
        UpdateModeButtons();
    }

    private void ToggleRepeatOne()
    {
        _player.RepeatOne = _settings.RepeatOne = !_player.RepeatOne;
        if (_player.RepeatOne) _player.Loop = _settings.Loop = false;
        UpdateModeButtons();
    }

    /// <summary>The Repeat buttons: off → repeat all → repeat one → off.</summary>
    private void CycleRepeat()
    {
        if (_player.RepeatOne) ToggleRepeatOne();
        else if (_player.Loop) ToggleRepeatOne();
        else ToggleLoop();
        ShowOsd(RepeatTip);
    }

    /// <summary>The Shuffle buttons turn Settings → Playback → Shuffle on and off (turning it on also mixes the queue).</summary>
    private void ToggleShuffle()
    {
        G.Set("playback.shuffle", !_player.ShuffleMode);
        ApplyGeneralSettings("playback.shuffle");
        ShowOsd(ShuffleTip);
    }

    // Off is the plain icon struck through; on is the accent icon, with a "1" inside for repeating the one item.
    private string RepeatGlyph => _player.RepeatOne ? "ui-repeat-one" : _player.Loop ? "ui-repeat-all" : "ui-repeat-off";
    private string RepeatTip => _player.RepeatOne ? "Repeat one" : _player.Loop ? "Repeat all" : "Repeat off";
    private string ShuffleGlyph => _player.ShuffleMode ? "ui-shuffle-on" : "ui-shuffle-off";
    private string ShuffleTip => _player.ShuffleMode ? "Shuffle on" : "Shuffle off";

    /// <summary>Shows the repeat and shuffle state on the bar buttons (Customize Player items).</summary>
    private void UpdateModeButtons()
    {
        if (_czButtons.TryGetValue("repeat", out var repeat) && repeat.Content is SvgIcon ri)
        {
            ri.Glyph = RepeatGlyph;
            repeat.ToolTip = RepeatTip;
        }
        if (_czButtons.TryGetValue("shuffle", out var shuffle) && shuffle.Content is SvgIcon si)
        {
            si.Glyph = ShuffleGlyph;
            shuffle.ToolTip = ShuffleTip;
        }
        // The queue panel has the same two buttons.
        if (_panel == PanelKind.Playlist && _playlistTab == 0 && !_queueDragging) RefreshPanelSoon();
    }

    /// <summary>The Video menu's "Always on Top" and Preferences' "Keep window above other windows" are one setting.</summary>
    private bool AlwaysOnTop => G.Bool("interface.ontop");

    private void ToggleAlwaysOnTop()
    {
        G.Set("interface.ontop", !AlwaysOnTop);
        ApplyTopmost();
    }

    /// <summary>Picture-in-picture stays on top while it is active; otherwise the setting decides.</summary>
    private void ApplyTopmost() => Topmost = _pip || AlwaysOnTop;

    private void ToggleHideUi()
    {
        ClosePanel();
        _uiHidden = !_uiHidden;
        if (_fullscreen)
        {
            SyncChrome();
            return;
        }
        if (_uiHidden) SuspendLibrary();
        PlaceVideo();
        if (!_uiHidden) ResumeLibrary();
    }

    private void OpenDisc()
    {
        var drive = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.CDRom && d.IsReady);
        if (drive != null)
            OpenPaths([$"dvd:///{drive.Name.Replace('\\', '/')}"]);
        else if (MessageDialog.Show(this, "Open Disc", "No disc in the drive",
                     "Insert a DVD or Blu-ray, or open a disc image instead.", "Open Disc Image…", "Close"))
        {
            var dlg = new OpenFileDialog
            {
                Filter = "Disc images|*.iso;*.img;*.bin;*.cue;*.nrg;*.mdf|All files|*.*", Title = "Open Disc Image",
                ClientGuid = PickerMemory.DiscImage,
            };
            if (dlg.ShowDialog(this) == true) OpenPaths([dlg.FileName]);
        }
    }


    private void TakeSnapshot()
    {
        var folder = Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR") != null
            && Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") is { Length: > 0 } trace
            ? Path.Combine(trace, "snapshots") : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (_player.NativeOutput && !Reversing && !Restoring)
        {
            // The GPU route has no frame in the app: libVLC saves the picture it is showing, at the video's own size.
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowOsd("Snapshot could not be saved: " + ex.Message);
                return;
            }
            _player.TakeNativeSnapshot(Path.Combine(folder, $"vlcsnap-{DateTime.Now:yyyy-MM-dd-HHmmss}-{Guid.NewGuid():N}.png"),
                saved => ShowOsd(saved ? "Snapshot saved" : "No video frame to capture"));
            return;
        }
        if (Video.CaptureFrame() is not { } frame) { ShowOsd("No video frame to capture"); return; }
        try
        {
            Directory.CreateDirectory(folder);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            // Two quick presses must not overwrite the first capture.
            using var file = new FileStream(Path.Combine(folder, $"vlcsnap-{DateTime.Now:yyyy-MM-dd-HHmmss}-{Guid.NewGuid():N}.png"), FileMode.CreateNew);
            encoder.Save(file);
            ShowOsd("Snapshot saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowOsd("Snapshot could not be saved: " + ex.Message);
        }
    }

    private static ContextMenu NewMenu(UIElement target, PlacementMode placement, double width = 265)
    {
        // The menu template keeps a transparent margin for its shadow (16 left/right, 6 top, 26 bottom);
        // offset so the visible surface lines up with the button.
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement, MinWidth = width + 32 };
        switch (placement)
        {
            case PlacementMode.Bottom:
                menu.HorizontalOffset = -16;
                menu.VerticalOffset = 2;
                break;
            case PlacementMode.Top:
                menu.HorizontalOffset = -16;
                menu.VerticalOffset = 26 - 8;
                break;
            case PlacementMode.MousePoint:
                menu.HorizontalOffset = -16;
                menu.VerticalOffset = -6;
                break;
        }
        return menu;
    }

    private static MenuItem Item(string header, string? icon, string? gesture, Action? click, bool check = false)
    {
        var item = new MenuItem
        {
            Header = new TextBlock { Text = header, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 },
            InputGestureText = gesture ?? "",
            IsChecked = check,
        };
        // Hebrew / Arabic file names: see Kit.FontFor; everything else keeps the menu style's font.
        if (Kit.FontFor(header) is var font && font != Kit.Inter) ((TextBlock)item.Header).FontFamily = font;
        if (icon != null) item.Icon = new SvgIcon { Glyph = icon };
        if (click != null) item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Marks a row as living in a submenu, where Figma puts the check in the icon slot.</summary>
    private static MenuItem Sub(MenuItem item, bool submenu = true)
    {
        if (submenu) item.Tag = "check-left";
        return item;
    }

    private static MenuItem Placeholder(string header)
    {
        var item = Item(header, null, null, null);
        item.IsEnabled = false;
        return item;
    }

    private void ShowShortcuts() => EditShortcuts();

    private void ShowAbout()
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var libvlc = _player.LibVlcVersion;
        // libVLC reports "3.0.21 Vetinari"; the chip only needs the number.
        AboutDialog.Show(this, version, libvlc.Split(' ')[0]);
    }

    // ---------------------------------------------------------------- keyboard & mouse

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_customizing && e.Key == Key.Escape) { EndCustomize(false); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox or PasswordBox) return;
        if (_pip && e.Key == Key.Escape) { ExitPip(); e.Handled = true; return; }
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // A focused panel slider takes its own arrow/page/home/end keys instead of seeking or changing the volume.
        if (Keyboard.FocusedElement is PanelSlider && mods == ModifierKeys.None
            && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End) return;
        // A keyboard-focused button (sleep pill: Hide countdown / Cancel) is pressed by Enter/Space instead of play/pause.
        if (mods == ModifierKeys.None && key is Key.Enter or Key.Space
            && (Keyboard.FocusedElement is Button { Focusable: true }
                || Keyboard.FocusedElement is Border { Focusable: true } border
                    && System.Windows.Automation.AutomationProperties.GetAutomationId(border) is "Action" or "Dropdown")) return;
        e.Handled = RunKey(mods, key);
    }

    /// <summary>Runs the command bound to a key; false when the key means nothing here.</summary>
    private bool RunKey(ModifierKeys mods, Key key)
    {
        if (GestureText(mods, key) is not { } gesture) return false;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift), alt = mods.HasFlag(ModifierKeys.Alt);

        // Esc and the library's back / forward depend on what is open; they come first and can't be moved.
        switch (gesture)
        {
            case "Escape" when _panel != PanelKind.None: ClosePanel(); return true;
            case "Escape" when _fullscreen: ToggleFullscreen(); return true;
            case "Escape" when _uiHidden: ToggleHideUi(); return true;
            case "Escape" when _libMode == LibMode.Full: MiniPopOut(); return true;
            case "PageUp" when ZapChannel(1): case "PageDown" when ZapChannel(-1): case "Back" when LastChannel(): return true;
            case "Alt+Left" when _libMode != LibMode.Closed: LibGoBack(); return true;
            case "Alt+Right" when _libMode != LibMode.Closed: LibGoForward(); return true;
        }

        // The shortcut table (Settings → Controls → Edit Keyboard Shortcuts): exact modifiers, the user's keys first.
        if (ShortcutFor(gesture) is { } action) { action.Run(); return true; }

        // Fixed extras VLC also has: media keys, F11 and Alt+Enter, the keypad's - and +, and the longer jumps with modifiers.
        switch (key)
        {
            case Key.MediaPlayPause: case Key.Play: _player.TogglePlay(); break;
            case Key.MediaNextTrack: _player.Next(); break;
            case Key.MediaPreviousTrack: _player.Previous(); break;
            case Key.MediaStop: _player.Stop(); break;
            case Key.F11 when mods == ModifierKeys.None: ToggleFullscreen(); break;
            case Key.Enter when mods == ModifierKeys.Alt: ToggleFullscreen(); break;
            case Key.Subtract when mods == ModifierKeys.None: _player.Rate = (float)Math.Round(_player.Rate - 0.1f, 2); break;
            case Key.Add when mods == ModifierKeys.None: _player.Rate = (float)Math.Round(_player.Rate + 0.1f, 2); break;
            case Key.Right when mods != ModifierKeys.None: SkipBy(SkipMs(ctrl, shift, alt)); break;
            case Key.Left when mods != ModifierKeys.None: SkipBy(-SkipMs(ctrl, shift, alt)); break;
            default: return false;
        }
        return true;
    }

    // ---------------------------------------------------------------- window chrome

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeButton_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        if (_fullscreen) { ToggleFullscreen(); return; }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void ToggleFullscreen()
    {
        var chrome = WindowChrome.GetWindowChrome(this);
        if (!_fullscreen)
        {
            _fullscreen = true;
            if (_pip) ExitPip();
            SuspendLibrary();
            _stateBeforeFullscreen = WindowState;
            _fullscreenRestore = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            chrome.ResizeBorderThickness = new Thickness(0);
            chrome.CaptionHeight = 0;
            // A maximised window is kept inside the work area (so the taskbar shows) and padded by an invisible resize
            // frame. A normal window with no resize frame can cover the whole monitor exactly, taskbar included.
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            if (FullscreenMonitor() is { } mon)
            {
                var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
                Left = mon.rcMonitor.Left / dpi.M11;
                Top = mon.rcMonitor.Top / dpi.M22;
                Width = (mon.rcMonitor.Right - mon.rcMonitor.Left) / dpi.M11;
                Height = (mon.rcMonitor.Bottom - mon.rcMonitor.Top) / dpi.M22;
                // Another screen may have another scale: place it in pixels once Windows has moved it there.
                CoverMonitor(mon);
            }
            PlaceVideo();
            PlacePanelHost();
            UpdateMiniCard();
            ShowFullscreenChrome();
        }
        else
        {
            _fullscreen = false;
            _uiHidden = false;
            _idleTimer.Stop();
            chrome.ResizeBorderThickness = new Thickness(6);
            chrome.CaptionHeight = 46;
            ResizeMode = ResizeMode.CanResize;
            WindowState = WindowState.Normal;
            if (!_fullscreenRestore.IsEmpty)
            {
                Left = _fullscreenRestore.Left;
                Top = _fullscreenRestore.Top;
                Width = _fullscreenRestore.Width;
                Height = _fullscreenRestore.Height;
            }
            if (_stateBeforeFullscreen == WindowState.Maximized) WindowState = WindowState.Maximized;
            Cursor = null;
            PlaceVideo();
            ResumeLibrary();
        }
        UpdateWindowFrame();
    }

    /// <summary>Shows the bars over the picture (fullscreen, or windowed with auto-hide "Always") and restarts the hide timer.</summary>
    private void ShowFullscreenChrome()
    {
        // "Show controls in fullscreen" off: the bars stay away in fullscreen; only the pointer comes back.
        bool bars = !_fullscreen || _settings.General.Bool("interface.fscontrols");
        ControlsBar.Visibility = bars ? Visibility.Visible : Visibility.Hidden;
        TopBar.Visibility = bars && TopBarWanted ? Visibility.Visible : Visibility.Hidden;
        Cursor = null;
        _idleTimer.Stop();
        _idleTimer.Start();
    }

    private void HideFullscreenChrome()
    {
        _idleTimer.Stop();
        if (!ChromeAutoHides) return;
        bool fsBarsOff = _fullscreen && !_settings.General.Bool("interface.fscontrols");
        if (_settings.General.Get("interface.autohide") == "Never" && !fsBarsOff) return;
        // In a window the bars only get out of the way while the video plays.
        if (!_fullscreen && _player.State != PlaybackState.Playing) return;
        // Keep the bars while the pointer is on them or a menu / the time editor is open.
        if (TopBar.IsMouseOver || ControlsBar.IsMouseOver || CurrentTimeEditor.IsVisible || Seek.IsDragging || _panel != PanelKind.None
            || Mouse.Captured != null)
        {
            _idleTimer.Start();
            return;
        }
        TopBar.Visibility = ControlsBar.Visibility = Visibility.Hidden;
        Cursor = Cursors.None;
    }

    private void UpdateWindowFrame()
    {
        if (_hwnd == IntPtr.Zero) return;
        // Square corners when maximised or fullscreen (both fill their edge), Windows 11 rounded corners otherwise.
        Native.SetAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE,
            _fullscreen || WindowState == WindowState.Maximized ? Native.DWMWCP_DONOTROUND : Native.DWMWCP_ROUND);
        UpdateMaximizedInset();
    }

    /// <summary>
    /// Windows places a maximised window its resize frame (8px at 100%) past every edge of the work area, and with
    /// WindowChrome that frame is client area: the top bar lost 8 of its 46px off-screen and the controls 8 of their
    /// 54px under the taskbar, so the bars looked unevenly padded. Inset the layout by exactly the overhang.
    /// </summary>
    private void UpdateMaximizedInset()
    {
        var inset = new Thickness();
        if (_hwnd != IntPtr.Zero && !_fullscreen && WindowState == WindowState.Maximized
            && GetWindowRect(_hwnd, out var r) && Native.MonitorFor(_hwnd) is { } mon)
        {
            var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
            var work = mon.rcWork;
            inset = new Thickness(Math.Max(0, work.Left - r.Left) * dpi.M11, Math.Max(0, work.Top - r.Top) * dpi.M22,
                Math.Max(0, r.Right - work.Right) * dpi.M11, Math.Max(0, r.Bottom - work.Bottom) * dpi.M22);
        }
        if (Root.Margin != inset) Root.Margin = inset;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.SetAttribute(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, Tone.Light ? 0 : 1);
        Native.SetAttribute(_hwnd, Native.DWMWA_BORDER_COLOR, Tone.Light ? 0x00C8C8C8 : 0x001B1B1B);
        UpdateWindowFrame();
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        if (_settings.WindowMaximized && _settings.General.Bool("interface.remember")) WindowState = WindowState.Maximized;
        // After the first paint: the WinRT projection it loads is not needed to show the window.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _mediaControls = MediaControls.TryCreate(_hwnd, _player, Dispatcher));
    }

    private MediaControls? _mediaControls;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_GETMINMAXINFO:
                // Maximise to the work area rather than past the screen edge.
                if (Native.MonitorFor(hwnd) is { } mon)
                {
                    var mmi = Marshal.PtrToStructure<Native.MINMAXINFO>(lParam);
                    var area = mon.rcWork;
                    mmi.ptMaxPosition.X = area.Left - mon.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = area.Top - mon.rcMonitor.Top;
                    mmi.ptMaxSize.X = area.Right - area.Left;
                    mmi.ptMaxSize.Y = area.Bottom - area.Top;
                    Marshal.StructureToPtr(mmi, lParam, false);
                }
                break;

            case Native.WM_NCHITTEST:
                // Report the maximise button as HTMAXBUTTON so Windows 11 shows Snap Layouts on hover.
                if (!_fullscreen && IsOverMaximizeButton(lParam))
                {
                    SetMaxButtonHot(true);
                    handled = true;
                    return Native.HTMAXBUTTON;
                }
                SetMaxButtonHot(false);
                break;

            case Native.WM_NCMOUSELEAVE:
                SetMaxButtonHot(false);
                break;

            case Native.WM_NCLBUTTONDOWN when wParam == Native.HTMAXBUTTON:
                handled = true;
                break;

            case Native.WM_NCLBUTTONDOWN:
                // A press on the caption (the top bar's empty space) is a click away from an open panel or Settings too.
                if (_settingsWindow is { IsVisible: true } settings) Dispatcher.BeginInvoke(settings.Close);
                else if (_panel != PanelKind.None) ClosePanel();
                break;

            case Native.WM_NCLBUTTONUP when wParam == Native.HTMAXBUTTON:
                handled = true;
                ToggleMaximize();
                break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaximizeButton(IntPtr lParam)
    {
        if (!MaximizeButton.IsVisible) return false;
        int x = unchecked((short)(long)lParam), y = unchecked((short)((long)lParam >> 16));
        try
        {
            var p = MaximizeButton.PointFromScreen(new Point(x, y));
            return p.X >= 0 && p.Y >= 0 && p.X < MaximizeButton.ActualWidth && p.Y < MaximizeButton.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void SetMaxButtonHot(bool hot)
    {
        if (_maxButtonHot == hot) return;
        _maxButtonHot = hot;
        if (hot) MaximizeButton.Background = (System.Windows.Media.Brush)FindResource("Brush.Hover");
        else MaximizeButton.ClearValue(BackgroundProperty);
    }

    private void RestoreWindowPlacement()
    {
        Width = Math.Max(MinWidth, _settings.WindowWidth);
        Height = Math.Max(MinHeight, _settings.WindowHeight);
        if (_settings.WindowLeft is double l && _settings.WindowTop is double t
            && l > SystemParameters.VirtualScreenLeft - 100 && t > SystemParameters.VirtualScreenTop - 100
            && l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _nativeClosing = true;
        ExitPip();
        if (_fullscreen) ToggleFullscreen();
        StopRecording();
        FinishScreenRecording();
        SaveResumePosition();
        var bounds = _fullscreen || WindowState != WindowState.Normal ? RestoreBounds : new Rect(Left, Top, Width, Height);
        if (!bounds.IsEmpty)
        {
            _settings.WindowLeft = bounds.Left;
            _settings.WindowTop = bounds.Top;
            _settings.WindowWidth = bounds.Width;
            _settings.WindowHeight = bounds.Height;
        }
        _settings.WindowMaximized = _fullscreen ? _stateBeforeFullscreen == WindowState.Maximized : WindowState == WindowState.Maximized;
        _settings.Volume = _player.Volume;
        _settings.Muted = _player.UserMuted;
        _settings.Save();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        Native.KeepDisplayOn(false);
        _player.Dispose();
        DisposeNativeVideo();
        // After the player: libVLC no longer calls the surface, so its converter can end and free its buffers.
        Video.Shutdown();
        FinishRecordingSaves();
        Diagnostics.Shutdown();
        base.OnClosed(e);
    }
}
