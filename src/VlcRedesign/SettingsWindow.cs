using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Figma "Settings" (frames 022–040): a borderless window with a search box, a grouped page list and one scrolling
/// page of rows. Pages are written in a small row DSL (Section / Toggle / Choice / Input / Slider …) which also feeds
/// the search index and the "dimmed until" dependencies. Values live in <see cref="GeneralPrefs"/>, except the picture,
/// equalizer and subtitle-style rows, which edit the shared Video / Audio / Subtitles prefs.
/// </summary>
public sealed class SettingsWindow : Window
{
    private const double ControlWidth = 320, RowGap = 10, Dimmed = 0.35;

    private static readonly Brush Heading = Kit.Frozen("#C6C6C6");
    private static readonly Brush Bright = Kit.Frozen("#EAEAEA");
    private static readonly Brush Hint = Kit.Frozen("#404040");
    private static readonly Brush NavSelected = Kit.Frozen("#222222");
    private static readonly Brush SearchFill = Kit.Frozen("#151515");
    private static readonly Brush WindowFill = Kit.Frozen("#0E0E0E");
    private static readonly Brush TickOn = Kit.Frozen("#4B3217");
    private static readonly Brush TickOff = Kit.Frozen("#221E19");

    private static readonly (string Id, string Name, string Group, string Glyph, string Title)[] PageTable =
    [
        ("general", "General", "App", "ui-preferences", "Global Settings"),
        ("interface", "Interface", "App", "ui-interface", "Interface Settings"),
        ("privacy", "Privacy", "App", "ui-privacy", "Privacy Settings"),
        ("controls", "Controls", "App", "ui-hotkeys", "Mouse, Keyboard & Remote Controls"),
        ("playback", "Playback", "Media", "ui-playback", "Playback Preferences"),
        ("video", "Video", "Media", "ui-video", "Video Defaults"),
        ("audio", "Audio", "Media", "ui-audio", "Audio Defaults"),
        ("subtitles", "Subtitles", "Media", "ui-subtitles", "Subtitle Defaults"),
        ("library", "Library", "Media", "ui-folder", "Playlists, Folders & Files"),
        ("network", "Network", "System", "ui-network", "Network Connections & Security"),
        ("performance", "Performance", "System", "ui-performance", "Performance Settings"),
        ("recording", "Recording", "System", "ui-record", "Recording, Casting & Streaming Out"),
    ];

    private static readonly string[] Languages =
        ["English", "Deutsch", "Español", "Français", "Italiano", "Nederlands", "Polski", "Português", "Русский", "Türkçe", "中文", "日本語", "한국어"];

    private static readonly string[] Ratios = ["1:1", "4:3", "5:4", "16:9", "16:10", "2.21:1", "2.35:1", "2.39:1"];

    internal static readonly string[] Accents =
        ["#D37918", "#A03B26", "#8C711B", "#147427", "#147A96", "#144496", "#6631B5", "#AB3C80", "#7D7D7D"];

    /// <summary>Names of the audio outputs libVLC can play to (set by the main window).</summary>
    public static Func<IEnumerable<string>>? AudioDevices { get; set; }

    private readonly AppSettings _settings;
    private readonly List<PageView> _pages = [];
    private readonly List<RowRef> _rows = [];
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _title;
    private readonly TextBox _search;
    private readonly StackPanel _nav = new();
    private PageView _current = null!;
    private PageView? _selectedNav;

    // Build state: the DSL appends rows to _target and indexes them under _building / _section.
    private PageView _building = null!;
    private int _advancedIndex;
    private readonly HashSet<string> _openAdvanced = [];
    private readonly Dictionary<string, (Range Range, TextBlock Readout, Action Refresh)> _picture = [];
    private readonly HashSet<PageView> _stale = [];
    private Panel _target = null!;
    private string _section = "";
    private Action? _reveal;

    /// <summary>A setting changed: a GeneralPrefs key, or "video.picture" / "audio.equalizer" / "subtitles.style".</summary>
    public event Action<string>? Changed;

    /// <summary>"clear-history", "edit-shortcuts", "reset-shortcuts", or "rescan-plugins".</summary>
    public event Action<string>? ActionRequested;

    public SettingsWindow(Window owner, AppSettings settings, string? page = null)
    {
        _settings = settings;

        Owner = owner;
        Title = "Settings";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = Kit.Inter;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        // 1048x865 frame plus the shadow margin; shrink to the work area on small screens (the page scrolls).
        Width = 1048 + 48;
        Height = Math.Min(865 + 48, SystemParameters.WorkArea.Height);
        Closing += (_, _) =>
        {
            _settings.Save();
            owner.Activate();
        };
        KeyDown += OnKeyDown;

        // ---- header: search, page title, close
        _search = Plain(new TextBox(), 15);
        _search.Margin = new Thickness(40, 0, 10, 0);
        var searchHint = Kit.Text("Search", 15, Hint);
        searchHint.IsHitTestVisible = false;
        searchHint.Margin = new Thickness(42, 0, 0, 0);
        var searchIcon = Kit.Icon("ui-search");
        searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
        searchIcon.Margin = new Thickness(7, 0, 0, 0);
        var searchBox = new Border
        {
            Width = 200, Height = 34, Margin = new Thickness(8, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            Background = SearchFill, CornerRadius = new CornerRadius(6), Cursor = Cursors.IBeam,
            Child = new Grid { Children = { searchIcon, searchHint, _search } },
        };
        searchBox.MouseLeftButtonDown += (_, e) => { _search.Focus(); e.Handled = true; };
        _search.TextChanged += (_, _) =>
        {
            searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RunSearch();
        };
        _search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (Matches(_search.Text.Trim()).FirstOrDefault() is { } first) Jump(first);
        };

        _title = Kit.Text("", 16.5, Kit.Fg1);
        _title.Margin = new Thickness(241, 0, 60, 0);
        var close = Kit.IconButton("close", Close, "Close");
        close.Padding = new Thickness(4);
        close.Margin = new Thickness(0, 0, 15, 0);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Center;
        var header = new Border
        {
            Height = 50, Background = Kit.HeaderFill, CornerRadius = new CornerRadius(14, 14, 0, 0),
            Child = new Grid { Children = { _title, searchBox, close } },
        };
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !close.IsMouseOver) DragMove();
        };

        // ---- body: page list on the left, the scrolling page on the right
        var side = new Border
        {
            Background = Kit.Raised, CornerRadius = new CornerRadius(8), Margin = new Thickness(8),
            Child = new ScrollViewer
            {
                Style = (Style)FindResource("PanelScroll"), Content = _nav,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
        _scroll = new ScrollViewer
        {
            Style = (Style)FindResource("PanelScroll"), Margin = new Thickness(0, 0, 0, 8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(216) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_scroll, 1);
        body.Children.Add(side);
        body.Children.Add(_scroll);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);
        var card = new Border
        {
            Margin = new Thickness(24, 16, 24, 32), Background = WindowFill, CornerRadius = new CornerRadius(14), Child = root,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 8, Direction = 270, Opacity = 0.46 },
        };
        Content = card;

        // The shadow margin around the card belongs to this window, but reads as the player behind it: a press there is
        // a click away, like one on the player itself. (Nearly transparent instead of transparent so it receives the press.)
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        MouseLeftButtonDown += (_, e) =>
        {
            var at = e.GetPosition(card);
            Diagnostics.Note(FormattableString.Invariant($"settings press at {at.X:0},{at.Y:0} of card {card.ActualWidth:0}x{card.ActualHeight:0}"));
            if (at.X >= 0 && at.Y >= 0 && at.X < card.ActualWidth && at.Y < card.ActualHeight) return;
            e.Handled = true;
            Close();
        };

        foreach (var p in PageTable) Build(new PageView(p.Id, p.Name, p.Group, p.Glyph, p.Title));
        BuildNav();
        RefreshConditions();
        ShowPage(page ?? "general");
    }

    private GeneralPrefs G => _settings.General;

    /// <summary>Shows a page by id ("general" … "recording"); unknown ids fall back to General.</summary>
    public void ShowPage(string page)
    {
        _current = _pages.FirstOrDefault(p => p.Id == page) ?? _pages[0];
        Usage.Count("settings." + _current.Id);
        Rebuild(_current);
        _title.Text = _current.Title;
        _scroll.Content = _current.Panel;
        _scroll.ScrollToTop();
        SelectNav(_current);
    }

    internal string ActivePage => _current.Id;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_search.Text.Length > 0) _search.Text = "";
        else Close();
    }

    private void Commit(string key, string value)
    {
        G.Set(key, value);
        if (key == Usage.Key) 
        {
            // The switch says what is sent, so nobody has to be told again.
            _settings.TelemetryShown = _settings.TelemetryDeviceShown = Usage.TellDevice = true;
            Usage.Follow(value == "true");
        }
        else if (GeneralPrefs.Defaults.ContainsKey(key)) Usage.Count("changed." + key);
        if (key == "subtitles.sizeunit")
        {
            // The size list switches between named sizes and pixel heights.
            G.Set("subtitles.size", "Automatic");
            Changed?.Invoke("subtitles.size");
            Dispatcher.BeginInvoke(() => Reload("subtitles"));
        }
        Changed?.Invoke(key);
        RefreshConditions();
    }

    private void RefreshConditions()
    {
        foreach (var r in _rows)
        {
            if (r.Condition == null) continue;
            bool on = r.Condition();
            r.Element.IsEnabled = on;
            r.Element.Opacity = on ? 1 : Dimmed;
        }
    }

    // =================================================================== pages

    /// <summary>
    /// Re-reads the settings objects after a change made elsewhere (playback panel, profile switch, preset, option
    /// change): <paramref name="pageId"/>, or every page when null. Only the page on screen is rebuilt now; the others
    /// are marked stale and rebuilt when shown, so a change costs one page, not all thirteen. Keeps the page, scroll
    /// position, search and open "Advanced Options" sections.
    /// </summary>
    public void Reload(string? pageId = null)
    {
        long started = Stopwatch.GetTimestamp();
        foreach (var page in _pages)
            if (pageId == null || page.Id == pageId) _stale.Add(page);
        if (_search.Text.Trim().Length > 0)
        {
            // Results list rows from every page, so every page must be current.
            foreach (var page in _pages) Rebuild(page);
            RunSearch();
        }
        else if (_stale.Contains(_current))
        {
            double offset = _scroll.VerticalOffset;
            ShowPage(_current.Id);
            _scroll.ScrollToVerticalOffset(offset);
        }
        VlcRedesign.Services.Diagnostics.Note(FormattableString.Invariant(
            $"settings reload {pageId ?? "all"}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.00} ms"));
    }

    /// <summary>
    /// Picture values changed elsewhere (panel slider, "Reset filters", a new video): moves the five sliders and their
    /// readouts in place. Nothing is rebuilt, so this is cheap enough to follow a panel drag.
    /// </summary>
    public void RefreshPicture()
    {
        long started = Stopwatch.GetTimestamp();
        foreach (var row in _picture.Values) row.Refresh();
        VlcRedesign.Services.Diagnostics.Note(FormattableString.Invariant(
            $"settings refresh picture: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.00} ms"));
    }

    private void Rebuild(PageView page)
    {
        if (!_stale.Remove(page)) return;
        _rows.RemoveAll(r => r.Page == page);
        if (page.Id == "video") _picture.Clear();
        page.Panel.Children.Clear();
        Fill(page);
        RefreshConditions();
    }

    private void Build(PageView page)
    {
        _pages.Add(page);
        Fill(page);
    }

    private void Fill(PageView page)
    {
        (_building, _target, _section, _reveal, _advancedIndex) = (page, page.Panel, "", null, 0);
        switch (page.Id)
        {
            case "general": GeneralPage(); break;
            case "interface": InterfacePage(); break;
            case "privacy": PrivacyPage(); break;
            case "controls": ControlsPage(); break;
            case "playback": PlaybackPage(); break;
            case "video": VideoPage(); break;
            case "audio": AudioPage(); break;
            case "subtitles": SubtitlesPage(); break;
            case "library": LibraryPage(); break;
            case "network": NetworkPage(); break;
            case "performance": PerformancePage(); break;
            case "recording": RecordingPage(); break;
        }
    }

    private void GeneralPage()
    {
        Section("Appearance");
        Choice("Theme", "general.theme", ["Dark", "Light", SystemFeatures.SystemTheme], info: false);
        Row("The new theme shows after a restart", ActionButton("Restart now", "restart", 120), info: false)
            .When(() => Tone.Wanted(G.Get("general.theme")) != Tone.Light);
        Row("Accent color", Swatches("general.accent"), info: false);
        Section("Updates");
        Toggle("Update automatically", "general.updates");
        _target.Children.Add(UpdateLine.Build(() => ActionRequested?.Invoke("update-restart")));
        Section("Default player");
        Row("Open videos and music with this player", ActionButton("Choose", "default-player", 120), info: false);
        Row("The steps of the first start", ActionButton("Show again", "welcome", 120), info: false);
        Section("Startup");
        Toggle("Show confirmation and error dialogs", "general.dialogs");
        Section("Diagnostics");
        Toggle("Save a log", "general.log");
        Browse("Log file", "general.logfile", folder: false, filter: "Log files (*.log;*.txt)|*.log;*.txt|All files|*.*")
            .When(() => G.Bool("general.log"));
        Choice("Log details", "general.logdetail", ["Errors only", "Errors and warnings", "Everything (debug)"])
            .When(() => G.Bool("general.log"));
        Advanced(() =>
        {
            Section("Advanced");
            Toggle("Show minor warnings", "general.minorwarnings");
            Input("Additional command line options", "general.cmdline");
            Choice("Log format", "general.logformat", ["Plain text", "HTML"]);
            Toggle("Collect playback statistics", "general.stats");
        });
    }

    private void InterfacePage()
    {
        Section("Window");
        Choice("Resize window to fit video", "interface.resize", ["Never", "Always", "Only for the first video"]);
        Toggle("Remember window size and position", "interface.remember", info: false);
        Toggle("Keep window above other windows", "interface.ontop");
        Toggle("Show window decorations", "interface.decorations");
        Toggle("Show the file name in the title bar", "interface.filetitle");
        Choice("Open fullscreen on", "interface.fullscreenscreen", ["Current screen", "Primary screen", "Secondary screen"]);
        Section("Playback Controls");
        Toggle("Start in compact mode", "interface.compact");
        Choice("Auto-hide the controls", "interface.autohide", ["Never", "In fullscreen only", "Always"]);
        Slider("Hide after", "interface.hideafter", 0, 10, 0.5, 0.5, ["0 s", "5 s", "10s"]);
        Toggle("Show controls in fullscreen", "interface.fscontrols");
        if (!SystemFeatures.Tray) return;
        Section("Notifications and System Tray");
        Toggle("Show VLC in the system tray", "interface.tray");
        Toggle("Show a notification when the track changes", "interface.notify");
        Toggle("Show playback progress on the taskbar button", "interface.taskbar");
    }

    private void PrivacyPage()
    {
        Section("History");
        Toggle("Save recently played items", "privacy.recent");
        Toggle("Remember the playback position", "privacy.resume");
        Input("Never remember items matching", "privacy.exclude");
        Row("Clear history now", ActionButton("Clear", "clear-history", 98));
        Section("Telemetry");
        Toggle("Send anonymous usage, errors and hardware", Usage.Key);
        Row("What is sent", ActionButton("Read", "privacy-page", 98), info: false);
    }

    private void ControlsPage()
    {
        Section("Keyboard Shortcuts");
        Row("Defaults", ActionButton("Edit Keyboard Shortcuts", "edit-shortcuts", ControlWidth), info: false);
        Row("Reset all shortcuts", ActionButton("Reset", "reset-shortcuts", ControlWidth), info: false);
        Section("Skip Amounts");
        Input("Very short skip", "controls.veryshort", info: false, unit: " s");
        Input("Short skip", "controls.short", info: false, unit: " s");
        Input("Medium skip", "controls.medium", info: false, unit: " s");
        Input("Long skip", "controls.long", info: false, unit: " s");
        Section("Mouse");
        Choice("Single click on the video", "controls.click", ["Play / Pause", "Toggle fullscreen", "Show controls", "Nothing"], info: false);
        Choice("Double click on the video", "controls.dblclick", ["Toggle fullscreen", "Play / Pause", "Nothing"], info: false);
        Choice("Scroll wheel", "controls.wheel", ["Volume", "Seek", "Nothing"], info: false);
        Choice("Horizontal scroll", "controls.hwheel", ["Seek", "Volume", "Nothing"], info: false);
        Toggle("Reverse scroll direction", "controls.reversewheel", info: false);
        Section("Remotes");
        Toggle("Web remote control", "controls.webremote", info: false);
        Input("Port", "controls.port", info: false);
        // The remote stays off until a password is set; any user name works in the browser's sign-in prompt.
        Secret("Password", "controls.password", info: false);
    }

    private void PlaybackPage()
    {
        Section("Startup");
        Choice("Continue where you left off", "playback.continue", ["Always", "Ask", "Never"]);
        Toggle("Start playing as soon as a file opens", "playback.autoplay");
        Slider("Default playback speed", "playback.speed", 0.25, 2, 0.25, 0.25, ["0.25", "0.5", "0.75", "1", "1.25", "1.5", "1.75", "2"]);
        if (SystemFeatures.OtherAudio) Toggle("Pause when another app uses audio", "playback.pauseothers");
        Section("Tracks");
        Choice("Preferred video quality", "playback.quality", ["Best available", "2160p", "1440p", "1080p", "720p", "480p", "360p"]);
        Choice("Preferred menu language", "playback.menulang", ["Automatic", .. Languages]);
        Input("Default audio track", "playback.audiotrack");
        Input("Default subtitle track", "playback.subtrack");
        Section("Order");
        Choice("Repeat", "playback.repeat", ["Off", "Repeat one", "Repeat all"]);
        Toggle("Shuffle", "playback.shuffle");
        Toggle("Stop after each item", "playback.stopeach");
        Choice("When playback finishes", "playback.finish", ["Stop", "Close VLC"]);
        Section("Seeking");
        Toggle("Seek precisely", "playback.precise");
    }

    private void VideoPage()
    {
        Section("Output");
        Toggle("Enable video", "video.enable");
        Toggle("Start videos in fullscreen", "video.fullscreen");
        Toggle("Stop the screensaver during playback", "video.screensaver");
        Section("Picture");
        PictureRows();
        Section("Filters");
        Choice("After each video", "video.filters", ["Keep across videos", "Reset to default"]);
        Section("Deinterlacing");
        Choice("Deinterlacing", "video.deinterlace", ["Automatic", "On", "Off"]);
        Choice("Method", "video.deintmode",
            ["Automatic", "Blend", "Bob", "Discard", "Linear", "Mean", "X", "Yadif", "Yadif (2x)", "Phosphor", "Film NTSC (IVTC)"]);
        Section("Framing");
        Choice("Aspect ratio", "video.aspect", ["Automatic", .. Ratios]);
        Choice("Crop", "video.crop", ["None", .. Ratios]);
    }

    private void AudioPage()
    {
        Section("Output");
        Toggle("Enable audio", "audio.enable");
        Choice("Output device", "audio.device", ["System default", .. (AudioDevices?.Invoke() ?? [])]);
        Choice("Speaker setup", "audio.speakers", ["Automatic", "Mono", "Stereo"]);
        Section("Volume");
        Slider("Maximum volume", "audio.maxvolume", 100, 200, 5, 25, ["100%", "150%", "200%"], info: true);
        Row("Startup volume", StartupVolume());
        Input("Volume step", "audio.step");
        Section("Loudness");
        Toggle("Normalize loudness", "audio.normalize");
        Input("Target level", "audio.target");
        Toggle("Night mode", "audio.night");
        Choice("Replay gain", "audio.replaygain", ["Off", "Track", "Album"]);
        Input("Replay gain preamp", "audio.replaypreamp");
        Section("Effects");
        EqualizerRows();
        var audio = _settings.Audio;
        Row("Two-pass", Kit.Toggle(audio.TwoPass, v =>
        {
            audio.TwoPass = v;
            Changed?.Invoke("audio.equalizer");
        }).Sized(13));
        Toggle("Spatial audio", "audio.spatial");
        Choice("Spatial audio mode", "audio.spatialmode", ["Headphone virtualization", "Binaural"]);
        Toggle("Stereo widening", "audio.widen");
    }

    private void SubtitlesPage()
    {
        var subs = _settings.Subtitles;
        void Style() => Changed?.Invoke("subtitles.style");

        Section("Tracks & Languages");
        Toggle("Enable subtitles", "subtitles.enable");
        Choice("Preferred language", "subtitles.language", ["Automatic", "System language", .. Languages]);
        Choice("Text encoding", "subtitles.encoding",
            ["Automatic", "UTF-8", "UTF-16", "Windows-1252 (Western)", "ISO-8859-15", "Windows-1251 (Cyrillic)", "Shift-JIS", "GB18030", "Big5", "EUC-KR"]);
        Section("Loading Subtitles");
        Toggle("Load subtitle files automatically", "subtitles.autoload");
        Choice("File name matching", "subtitles.matching", ["Exact title", "Title with extra characters", "Any file in the folder"]);
        Toggle("Find subtitles online when a video has none", "subtitles.online");
        Section("Appearance");
        var font = Kit.ValueBox(subs.Font, v =>
        {
            subs.Font = v.Trim();
            Style();
        }, ControlWidth, 36);
        font.FontSize = 15;
        Row("Font", font);
        Segments("Size values", "subtitles.sizeunit", ["Relative", "Pixels"]);
        Choice("Font size", "subtitles.size", G.Get("subtitles.sizeunit") == "Pixels"
            ? ["Automatic", "16", "20", "24", "28", "32", "40", "48", "56", "64"]
            : ["Automatic", "Smaller", "Small", "Normal", "Large", "Larger"], info: false);
        Toggle("Bold", "subtitles.bold", info: false);
        Row("Text color", ColorField(subs.TextColor, h =>
        {
            subs.TextColor = h;
            Style();
        }), info: false);
        Slider("Text opacity", "subtitles.opacity", 0, 100, 1, 10, ["0%", "50%", "100%"]);
        Choice("Outline thickness", "subtitles.outline", ["None", "Thin", "Normal", "Thick"], info: false);
        Row("Outline color", ColorField(subs.OutlineColor, h =>
        {
            subs.OutlineColor = h;
            Style();
        }), info: false);
        Toggle("Shadow", "subtitles.shadow", info: false);
    }

    private void LibraryPage()
    {
        bool single() => G.Bool("library.single");
        Section("Opening Files");
        Toggle("Only allow one VLC window", "library.single");
        // VLC's "Use only one instance when started from file manager": the exception when windows are not shared.
        Toggle("Still use one window for files opened from the file manager", "library.singlefm").When(() => !single());
        Toggle("Add to the playlist instead of replacing it", "library.enqueue").When(single);
        Choice("When opening a folder", "library.folder", ["Include subfolders", "This folder only"]);
        Toggle("Show hidden files", "library.hidden");
        Section("Metadata & Artwork");
        // Nothing is fetched from the internet (no metadata service is wired up), so that choice is not offered.
        if (G.Get("library.metadata") != "Never") G.Set("library.metadata", "From the file only");
        Choice("Read titles and artwork", "library.metadata", ["From the file only", "Never"]);
        Toggle("Use the media library", "library.medialib");
        Advanced(() =>
        {
            Section("Advanced");
            Toggle("Scan library folders on startup", "library.scanstartup");
            Choice("Playlist file format", "library.playlistformat", ["M3U8", "XSPF", "HTML"]);
        });
    }

    private void NetworkPage()
    {
        bool custom() => G.Get("network.buffering") == "Custom";
        Section("Buffering");
        Choice("Buffering", "network.buffering", ["Low", "Normal", "High", "Custom"]);
        Input("Local files", "network.local", info: false, unit: " ms").When(custom);
        Input("Discs", "network.disc", info: false, unit: " ms").When(custom);
        Input("Network streams", "network.stream", info: false, unit: " ms").When(custom);
        Input("Live capture", "network.live", info: false, unit: " ms").When(custom);
        Section("Proxy");
        Input("HTTP proxy", "network.proxy", hint: "System proxy");
        Secret("HTTP proxy password", "network.proxypass");
        Section("Security");
        Toggle("Verify certificates against the system trust store", "network.verify");
        Advanced(() =>
        {
            Section("Advanced");
            Toggle("Use IPv6 when available", "network.ipv6");
            Input("User agent", "network.useragent", hint: "VLC media player");
        });
    }

    private void PerformancePage()
    {
        Section("Decoding");
        Choice("Hardware-accelerated decoding", "performance.hw", SystemFeatures.HardwareChoices);
        Choice("Video post-processing", "performance.postproc", ["Off", "Low", "Medium", "High"]);
        Choice("Skip the H.264 loop filter", "performance.loopfilter", ["Never", "Non-reference frames", "Bidirectional frames", "Non-key frames", "Always"]);
        Input("Decoding threads", "performance.threads");
        Section("Smooth Playback");
        Toggle("Drop frames when the system can't keep up", "performance.dropframes", info: false);
        if (SystemFeatures.RaisePriority)
        {
            Toggle("Give VLC real-time priority", "performance.realtime", info: false);
            Input("Process priority", "performance.priority");
        }
        Row("Rescan plugins", ActionButton("Rescan", "rescan-plugins", ControlWidth), info: false);
        Section("Rendering");
        // Hardware composition is the default; software composition is for machines where the window stays blank.
        Toggle("Software rendering (compatibility, after restart)", "performance.softwarerender", info: false);
        Advanced(() =>
        {
            Section("Developer");
            // The bundled libVLC encodes H.264 only through x264 10-bit (High 10); "FFmpeg" means MPEG-2, which any player opens.
            Choice("Encoder", "performance.encoder", ["Automatic", "x264", "FFmpeg"]);
            Choice("Clock synchronisation", "performance.clocksync", ["Default", "Enabled", "Disabled"]);
            Input("Clock jitter", "performance.jitter", unit: " ms");
            Input("Clock reference averaging", "performance.clockavg");
        });
    }

    private void RecordingPage()
    {
        Section("Recording");
        Browse("Save recordings to", "recording.folder", folder: true, hint: "~/Videos");
        Toggle("Record without re-encoding when possible", "recording.copy", info: false);
        if (SystemFeatures.ScreenCapture)
        {
            Section("Screen capture");
            Choice("Screen to capture", "capture.screen", MainWindow.ScreenChoices());
            Segments("Screen recording frame rate", "capture.fps", ["30", "60"]);
            Toggle("Record the computer's sound", "capture.audio");
            Toggle("Record the microphone", "capture.mic");
            Toggle("Show the mouse pointer", "capture.cursor");
            Toggle("Count down 3-2-1 before recording", "capture.countdown");
        }
        Section("Streaming");
        Toggle("Play locally while streaming", "recording.local", info: false);
        Toggle("Include audio", "recording.audio", info: false);
        Toggle("Include video", "recording.video", info: false);
        Toggle("Include subtitles", "recording.subs", info: false);
        Choice("Encoding preset", "recording.preset",
            ["Ultrafast", "Superfast", "Veryfast", "Faster", "Fast", "Medium", "Slow", "Slower", "Veryslow"]);
        Choice("Tuning", "recording.tune", ["None", "Film", "Animation", "Grain", "Still image", "Fast decode", "Zero latency"]);
        Advanced(() =>
        {
            Section("Advanced");
            Choice("Recording format", "recording.format", RecordingChain.Formats);
            Input("File name prefix", "recording.prefix", hint: "vlc-record");
        });
    }

    // =================================================================== row DSL

    /// <summary>What each setting does, shown when the pointer rests on the info dot beside its label.</summary>
    private static readonly Dictionary<string, string> InfoText = new()
    {
        // General
        ["Show confirmation and error dialogs"] = "Lets VLC show pop-up messages, such as playback errors or questions about a file. When off, errors are only written to the log.",
        ["Save a log"] = "Writes what VLC does while it plays to a file on your computer. Useful when reporting a problem.",
        ["Log file"] = "Where the log is saved. Leave empty to use the default location.",
        ["Log details"] = "How much goes into the log. Everything includes debug messages and makes the file grow quickly.",
        ["Show minor warnings"] = "Also logs small issues that don't stop playback.",
        ["Additional command line options"] = "Extra VLC options applied to every item, separated by spaces, for example --no-osd. For advanced use only.",
        ["Log format"] = "Save the log as plain text or as a web page.",
        ["Collect playback statistics"] = "Keeps track of frames, bitrate and dropped frames so the statistics overlay can show them.",
        // Interface
        ["Resize window to fit video"] = "Changes the window size to match the video's own size when something starts playing.",
        ["Keep window above other windows"] = "The player stays on top, even when you click another app.",
        ["Show window decorations"] = "Shows the top bar with the title and window buttons. When off, the video goes right to the top edge.",
        ["Show the file name in the title bar"] = "Shows what's playing in the title bar instead of just VLC Media Player.",
        ["Open fullscreen on"] = "Which screen fullscreen uses when you have more than one display.",
        ["Start in compact mode"] = "Opens VLC with a smaller window and fewer controls.",
        ["Auto-hide the controls"] = "Hides the bars after a few seconds without mouse movement, so only the video shows.",
        ["Show controls in fullscreen"] = "Shows the playback bar when you move the mouse in fullscreen.",
        ["Show VLC in the system tray"] = "Adds a VLC icon next to the clock, so you can control playback while the window is hidden.",
        ["Show a notification when the track changes"] = "Shows a Windows notification with the new title when the next item starts while VLC is minimised or hidden.",
        ["Show playback progress on the taskbar button"] = "Fills the VLC taskbar button with how far the current item has played.",
        ["Update automatically"] = "Asks GitHub for a new version once a day and downloads it. It is put in place when you restart the app from the message, the menu or About.",
        // Privacy
        ["Share anonymous usage and errors"] = "Sends which parts of the app you use and where errors happen, to show what to fix first. Never the names of your files, what you watch, links or searches.",
        ["Save recently played items"] = "Keeps a list of what you played, shown under Recent on the home screen and in the menu.",
        ["Remember the playback position"] = "Remembers where you stopped each file so it can continue from there next time.",
        ["Never remember items matching"] = "Files that never go into history. Separate entries with commas; a plain word matches anywhere in the name or path, and * and ? work as wildcards.",
        ["Clear history now"] = "Forgets every recently played item, saved playback position and the taskbar's recent list. VLC asks first.",
        // Playback
        ["Continue where you left off"] = "When you reopen a file you didn't finish: resume automatically, ask first, or always start from the beginning.",
        ["Start playing as soon as a file opens"] = "Starts playback immediately. When off, files open paused on the first frame.",
        ["Pause when another app uses audio"] = "Pauses VLC when another app starts making sound, such as a call, and resumes when it stops. Pressing play over it keeps both playing.",
        ["Preferred video quality"] = "For online videos that come in several qualities, the highest one VLC picks. Lower saves data.",
        ["Preferred menu language"] = "Language used for DVD and Blu-ray menus when the disc has several.",
        ["Default audio track"] = "Which audio track a file starts with when it has more than one: 1 is the first track.",
        ["Find subtitles online when a video has none"] = "Looks the video up on OpenSubtitles by its size and a checksum, and by the title in its file name. Off: only when you press search in the Subtitles panel.",
        ["Default subtitle track"] = "Which subtitle track is chosen when a file has more than one: 1 is the first track.",
        ["Repeat"] = "Play the current item again, or the whole list again, when it ends.",
        ["Shuffle"] = "Plays the items in the list in random order.",
        ["Stop after each item"] = "Stops when an item ends instead of moving on to the next one.",
        ["When playback finishes"] = "What happens after the last item in the list ends.",
        ["Seek precisely"] = "Jumps to the exact moment you pick. When off, VLC jumps to the nearest keyframe, which is faster but less exact.",
        // Video
        ["Enable video"] = "When off, VLC plays only the sound of videos.",
        ["Start videos in fullscreen"] = "Every video opens in fullscreen.",
        ["Stop the screensaver during playback"] = "Keeps the screen from sleeping or locking while a video plays.",
        ["After each video"] = "Keep your picture adjustments, such as brightness and filters, for the next video, or reset them each time.",
        ["Deinterlacing"] = "Removes the comb-like lines that interlaced video, such as old TV recordings, shows on motion.",
        ["Method"] = "How the lines are removed. Yadif gives the best quality for most video; Blend and Bob are lighter on older computers.",
        ["Aspect ratio"] = "Forces the shape of the picture. Use this when a video looks stretched or squashed.",
        ["Crop"] = "Cuts the picture to a shape, for example to remove black bars that are part of the video itself.",
        // Audio
        ["Enable audio"] = "When off, VLC plays videos silently.",
        ["Output device"] = "The speakers or headphones VLC plays through. System default follows the Windows setting.",
        ["Speaker setup"] = "Mixes the sound for your speakers, for example Stereo for multichannel films on two speakers.",
        ["Maximum volume"] = "The volume never goes above this. 100% is as loud as the file itself; louder helps with quiet videos but can distort the sound.",
        ["Startup volume"] = "The volume VLC starts at, instead of where you last left it.",
        ["Volume step"] = "How much the volume changes with each key press or scroll, in percent.",
        ["Normalize loudness"] = "Evens out volume between quiet and loud files so you don't need to keep adjusting.",
        ["Target level"] = "How loud normalised audio may get. Higher allows louder peaks.",
        ["Night mode"] = "Makes loud scenes quieter and quiet dialogue easier to hear, for late-night watching.",
        ["Replay gain"] = "Uses the loudness information saved in music files so songs play at the same volume. Album keeps the album's own dynamics.",
        ["Replay gain preamp"] = "Raises or lowers the level when replay gain is applied, in dB.",
        ["Two-pass"] = "Runs the equalizer twice for a stronger effect.",
        ["Spatial audio"] = "Makes stereo and surround sound feel more like it comes from around you.",
        ["Spatial audio mode"] = "Headphone virtualization simulates speakers in a room; Binaural is tuned for headphones.",
        ["Stereo widening"] = "Makes the stereo image feel wider than your speakers.",
        ["Equalizer"] = "Turns the equalizer on to shape bass, mid and treble.",
        ["Equalizer preset"] = "A ready-made equalizer curve for a style of music or listening.",
        // Subtitles
        ["Enable subtitles"] = "Shows subtitles when a file has them. When off, none are shown until you pick a track.",
        ["Preferred language"] = "The subtitle language VLC picks first when a file has several.",
        ["Text encoding"] = "How the characters in subtitle files are read. Change this if subtitles show garbled letters.",
        ["Load subtitle files automatically"] = "Loads a subtitle file that sits next to the video, such as an .srt with the same name.",
        ["File name matching"] = "How closely a subtitle file's name has to match the video's name to be loaded.",
        ["Font"] = "The typeface subtitles use.",
        ["Size values"] = "Relative scales subtitles with the video; Pixels keeps them a fixed size.",
        // Library
        ["Only allow one VLC window"] = "Files you open from elsewhere play in the VLC window that's already open, instead of starting another one.",
        ["Still use one window for files opened from the file manager"] = "Applies the single window to files you double-click in File Explorer too.",
        ["Add to the playlist instead of replacing it"] = "Files opened from elsewhere are added to the end of the list instead of replacing what's playing.",
        ["When opening a folder"] = "Whether opening a folder also plays what's inside its subfolders.",
        ["Show hidden files"] = "Includes hidden files and folders when browsing and adding folders.",
        ["Read titles and artwork"] = "Reads song titles, artists and cover art from the files themselves.",
        ["Use the media library"] = "Shows the library sidebar with your videos, music and playlists.",
        ["Scan library folders on startup"] = "Looks for new and removed files in your library folders each time VLC starts.",
        ["Playlist file format"] = "The format playlists are saved in.",
        // Network
        ["Buffering"] = "How much VLC loads ahead before playing. Higher copes better with slow connections but takes longer to start.",
        ["HTTP proxy"] = "A proxy server for web streams, as host:port. Leave empty to use the system proxy.",
        ["HTTP proxy password"] = "The password for the proxy, if it needs one.",
        ["Verify certificates against the system trust store"] = "Refuses secure streams whose certificate Windows doesn't trust. Turn off only for servers you know.",
        ["Use IPv6 when available"] = "Uses the newer internet protocol when the network supports it.",
        ["User agent"] = "How VLC identifies itself to web servers. Some sites only work with a specific value.",
        // Performance
        ["Hardware-accelerated decoding"] = "Uses the graphics card to decode video, which uses much less CPU and power. Try Off if a video shows glitches.",
        ["Video post-processing"] = "Smooths blocky compression artefacts in low-quality video. Higher levels use more CPU.",
        ["Skip the H.264 loop filter"] = "Skips a decoding step for H.264 video to save CPU, at some cost to picture quality. Only for slow computers.",
        ["Decoding threads"] = "How many CPU threads decode video. 0 lets VLC decide.",
        ["Process priority"] = "How much Windows favours VLC over other apps: -1 lower, 0 normal, 1 above normal, 2 high.",
        ["Encoder"] = "The encoder used when converting or streaming video.",
        ["Clock synchronisation"] = "Syncs playback to the source's clock for live streams. Default suits most cases.",
        ["Clock jitter"] = "How much timing wobble VLC tolerates in a stream before correcting it, in milliseconds.",
        ["Clock reference averaging"] = "How many timing samples are averaged to keep live streams smooth.",
        // Recording
        ["Save recordings to"] = "The folder recordings are saved in. Leave empty to use your Videos folder.",
        ["Encoding preset"] = "Faster presets record with less CPU but bigger files; slower ones make smaller files.",
        ["Tuning"] = "Optimises encoding for the kind of video you record.",
        ["Recording format"] = "The file type recordings are saved as.",
        ["File name prefix"] = "Text at the start of each recording's file name.",
        ["Screen to capture"] = "What Screenshot and Record Screen capture from the keyboard shortcuts: the screen the player is on, one particular screen, or all screens side by side in one picture. The right-click menu and Open Capture Device let you pick each time. While recording, a small bar with Pause and Stop floats at the top of the screen; it is left out of the video.",
        ["Screen recording frame rate"] = "Frames per second for screen recordings. 60 is smoother for games and scrolling; 30 makes smaller files.",
        ["Record the computer's sound"] = "Adds what you hear from the speakers or headphones to screen recordings.",
        ["Record the microphone"] = "Adds your voice from the default microphone to screen recordings, mixed with the computer's sound when that is on too.",
        ["Show the mouse pointer"] = "Draws the mouse pointer in screenshots and screen recordings.",
        ["Count down 3-2-1 before recording"] = "Shows 3, 2, 1 in the middle of what will be recorded before a screen recording starts, so you have a moment to get ready. The countdown isn't in the video.",
    };

    private void Section(string title)
    {
        _section = title;
        var t = Kit.Text(title, 16.5, Heading, FontWeights.Medium);
        t.Margin = new Thickness(0, _target.Children.Count == 0 ? 0 : 24, 0, 15);
        _target.Children.Add(t);
    }

    /// <summary>Label (+ info icon) on the left, control right-aligned; registered for search and dependencies.</summary>
    private RowRef Row(string label, FrameworkElement? control, bool info = true)
    {
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Kit.Text(label, 15, Kit.Fg2));
        if (info && InfoText.TryGetValue(label, out var help))
        {
            help = SystemFeatures.Words(help);
            var icon = Kit.Icon("ui-info", 19);
            icon.Opacity = 0.45;
            // A padded hit area so the small dot is easy to land on; it brightens while its explanation shows.
            var dot = new Border
            {
                Child = icon, Background = Brushes.Transparent, Padding = new Thickness(4), Margin = new Thickness(5, 0, 0, 0),
                ToolTip = help,
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(dot, "InfoDot");
            System.Windows.Automation.AutomationProperties.SetHelpText(dot, help);
            ToolTipService.SetInitialShowDelay(dot, 150);
            ToolTipService.SetShowDuration(dot, int.MaxValue);
            ToolTipService.SetPlacement(dot, PlacementMode.Bottom);
            dot.MouseEnter += (_, _) => icon.Opacity = 0.9;
            dot.MouseLeave += (_, _) => icon.Opacity = 0.45;
            left.Children.Add(dot);
        }
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        if (control != null)
        {
            System.Windows.Automation.AutomationProperties.SetName(control, label);
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }
        // The 8px bleed lets a search jump flash the row without touching the layout.
        var row = new Border
        {
            Child = grid, MinHeight = 32, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent,
            Margin = new Thickness(-8, 0, -8, RowGap), Padding = new Thickness(8, 0, 8, 0),
        };
        _target.Children.Add(row);
        var r = new RowRef(_building, _section, label, row, _reveal);
        _rows.Add(r);
        return r;
    }

    private RowRef Toggle(string label, string key, bool info = true) =>
        Row(label, Kit.Toggle(G.Bool(key), v => Commit(key, v ? "true" : "false")).Sized(13), info);

    private RowRef Choice(string label, string key, IReadOnlyList<string> options, bool info = true)
    {
        var list = options.ToList();
        var current = G.Get(key);
        if (current.Length > 0 && !list.Contains(current)) list.Add(current);
        return Row(label, Dropdown(list, list.IndexOf(current), i => Commit(key, list[i])), info);
    }

    private RowRef Segments(string label, string key, string[] options, bool info = true)
    {
        var seg = Kit.Segmented(options, Array.IndexOf(options, G.Get(key)), i => Commit(key, options[i]), 36).Sized(15);
        seg.Width = ControlWidth;
        return Row(label, seg, info);
    }

    private RowRef Input(string label, string key, bool info = true, string? unit = null, string? hint = null)
    {
        // Text rows sit 1px lower than dropdown rows in the frames.
        var field = Field(key, unit, hint, ControlWidth, out _);
        field.Margin = new Thickness(0, 1, 0, 0);
        return Row(label, field, info);
    }

    /// <summary>Text field bound to a key; an optional unit (" ms", " s", "%") is shown after the value but not stored.</summary>
    private FrameworkElement Field(string key, string? unit, string? hint, double width, out TextBox box)
    {
        string Show(string v) => unit == null || v.Length == 0 ? v : v + unit;
        TextBox b = null!;
        b = Kit.ValueBox(Show(G.Get(key)), text =>
        {
            var v = text.Trim();
            if (unit != null && v.EndsWith(unit.Trim(), StringComparison.OrdinalIgnoreCase)) v = v[..^unit.Trim().Length].TrimEnd();
            Commit(key, v);
            if (unit != null) b.Text = Show(v);
        }, width, 36);
        b.FontSize = 15;
        box = b;
        return WithHint(b, hint);
    }

    private RowRef Secret(string label, string key, bool info = true)
    {
        var box = Plain(new PasswordBox { Password = G.Get(key), Width = ControlWidth, Height = 36 }, 15, Kit.Field, Kit.FieldStroke,
            new Thickness(10, 0, 8, 0));
        void Save()
        {
            if (box.Password != G.Get(key)) Commit(key, box.Password);
        }
        box.LostKeyboardFocus += (_, _) => Save();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Save();
            Keyboard.ClearFocus();
            e.Handled = true;
        };
        return Row(label, box, info);
    }

    /// <summary>Text field plus a "Browse" button that fills it from a file or folder picker.</summary>
    private RowRef Browse(string label, string key, bool folder, string filter = "All files|*.*", string? hint = null, bool info = true)
    {
        var field = Field(key, null, hint, 210, out var box);
        var browse = Button("Browse", () =>
        {
            string? path = null;
            if (folder)
            {
                var d = new OpenFolderDialog { Title = label, ClientGuid = PickerMemory.SettingsPaths };
                if (d.ShowDialog(this) == true) path = d.FolderName;
            }
            else
            {
                var d = new OpenFileDialog { Title = label, Filter = filter, CheckFileExists = false, ClientGuid = PickerMemory.SettingsPaths };
                if (d.ShowDialog(this) == true) path = d.FileName;
            }
            if (path == null) return;
            box.Text = path;
            Commit(key, path);
        }, 98);
        browse.Margin = new Thickness(12, 0, 0, 0);
        return Row(label, new StackPanel { Orientation = Orientation.Horizontal, Children = { field, browse } }, info);
    }

    private RowRef Slider(string label, string key, double min, double max, double step, double tick, string[]? labels, bool info = false)
    {
        var range = new Range(false) { Minimum = min, Maximum = max, Snap = step, Tick = tick, Value = G.Num(key, min) };
        range.ValueChanged += v => Commit(key, Math.Round(v, 3).ToString(CultureInfo.InvariantCulture));
        return Row(label, Labeled(range, labels), info);
    }

    private Border ActionButton(string text, string action, double width) =>
        Button(text, () => ActionRequested?.Invoke(action), width);

    /// <summary>Collapsed "Advanced Options" bar; rows built inside <paramref name="rows"/> appear under it when opened.</summary>
    private void Advanced(Action rows)
    {
        var body = new StackPanel { Margin = new Thickness(0, 28, 0, 0), Visibility = Visibility.Collapsed };
        var chevron = Kit.Icon("ui-chevron-right");
        chevron.Margin = new Thickness(8, 0, 0, 0);
        var id = _building.Id + "#" + _advancedIndex++;
        void Expand(bool open)
        {
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = open ? "ui-chevron-down" : "ui-chevron-right";
            if (open) _openAdvanced.Add(id);
            else _openAdvanced.Remove(id);
        }
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Kit.Text("Advanced Options", 15, Kit.Fg2), chevron },
        };
        var bar = Kit.Clickable(content, () => Expand(body.Visibility != Visibility.Visible), 4, Kit.RowHover);
        bar.Height = 38;
        bar.Margin = new Thickness(0, 15, 0, 0);
        bar.Background = Kit.Raised;
        bar.MouseLeave += (_, _) => bar.Background = Kit.Raised;
        _target.Children.Add(bar);
        _target.Children.Add(body);
        if (_openAdvanced.Contains(id)) Expand(true);

        var (outer, outerReveal, outerSection) = (_target, _reveal, _section);
        (_target, _reveal) = (body, () => Expand(true));
        rows();
        (_target, _reveal, _section) = (outer, outerReveal, outerSection);
    }

    // =================================================================== composite rows

    /// <summary>
    /// Video "Picture": five sliders on the shared <see cref="VideoPrefs"/> plus "Reset picture". Ranges, steps, neutral
    /// values and readouts match the playback panel. Each accessor reads <c>_settings.Video</c> when used, so a profile
    /// switch that replaces the object can never leave these rows editing a detached copy.
    /// </summary>
    private void PictureRows()
    {
        var resets = new List<Action>();
        void Add(string label, double min, double max, double tick, double snap, double key, double neutral, string format,
            Func<VideoPrefs, double> get, Action<VideoPrefs, double> set)
        {
            string Fmt(double v) => v.ToString(format, CultureInfo.InvariantCulture);
            var range = new Range(false)
            {
                Minimum = min, Maximum = max, Tick = tick, Snap = snap, KeyStep = key, ResetValue = neutral,
                Value = get(_settings.Video), Width = ControlWidth,
            };
            var readout = Kit.Text(Fmt(range.Value), 15, Kit.Fg3);
            readout.Width = 56;
            readout.TextAlignment = TextAlignment.Right;
            readout.Margin = new Thickness(0, 0, 16, 0);
            readout.VerticalAlignment = VerticalAlignment.Center;
            range.ValueChanged += v =>
            {
                set(_settings.Video, Math.Round(v, 2));
                readout.Text = Fmt(v);
                Changed?.Invoke("video.picture");
            };
            resets.Add(() =>
            {
                set(_settings.Video, neutral);
                range.Value = neutral;
                readout.Text = Fmt(neutral);
            });
            Row(label, new StackPanel { Orientation = Orientation.Horizontal, Children = { readout, range } }, info: false);
            _picture[label] = (range, readout, () =>
            {
                range.Value = get(_settings.Video);
                readout.Text = Fmt(range.Value);
            });
        }

        Add("Hue", -180, 180, 0, 1, 1, 0, "0'°'", v => v.Hue, (v, x) => v.Hue = x);
        Add("Brightness", 0, 2, 0, 0.01, 0.01, 1, "0.00", v => v.Brightness, (v, x) => v.Brightness = x);
        Add("Contrast", 0, 2, 0, 0.01, 0.01, 1, "0.00", v => v.Contrast, (v, x) => v.Contrast = x);
        Add("Saturation", 0, 3, 1, 0.01, 0.01, 1, "0.00", v => v.Saturation, (v, x) => v.Saturation = x);
        Add("Gamma", VideoPrefs.MinGamma, VideoPrefs.MaxGamma, 1, 0.01, 0.05, 1, "0.00", v => v.Gamma, (v, x) => v.Gamma = x);
        Row("Reset picture", Button("Reset", () =>
        {
            foreach (var reset in resets) reset();
            Changed?.Invoke("video.picture");
        }, 98), info: false);
    }

    /// <summary>
    /// Audio "Equalizer": on/off, preset and the band panel, all on the shared <see cref="AudioPrefs"/>.
    /// On = a preset or custom bands are set; moving a band or picking a preset turns it on.
    /// </summary>
    private void EqualizerRows()
    {
        var audio = _settings.Audio;
        IReadOnlyList<string> presets;
        IReadOnlyList<float> freqs;
        try
        {
            presets = PlayerService.EqualizerPresets;
            freqs = PlayerService.EqualizerBands;
        }
        catch (Exception)
        {
            // libVLC not loaded (design-time / tests): keep the standard 10-band layout.
            presets = [];
            freqs = [60, 170, 310, 600, 1000, 3000, 6000, 12000, 14000, 16000];
        }

        float preamp = audio.Preamp;
        float[] bands = audio.Bands is { } saved && saved.Length == freqs.Count ? (float[])saved.Clone()
            : audio.Equalizer >= 0 && Preset(audio.Equalizer) is { } p ? p.Bands
            : new float[freqs.Count];
        var ranges = new List<Range>();
        var boxes = new List<TextBox>();
        var toggleHost = new Border();
        var presetHost = new Border();
        bool On() => audio.Equalizer >= 0 || audio.Bands != null;

        void Store()
        {
            audio.Preamp = preamp;
            audio.Bands = (float[])bands.Clone();
        }

        void Sync()
        {
            toggleHost.Child = Kit.Toggle(On(), v =>
            {
                if (v) Store();
                else (audio.Equalizer, audio.Bands) = (-1, null);
                Sync();
                Changed?.Invoke("audio.equalizer");
            }).Sized(13);
            var names = new List<string> { "None" };
            names.AddRange(presets);
            presetHost.Child = Dropdown(names, Math.Clamp(audio.Equalizer + 1, 0, names.Count - 1), i =>
            {
                audio.Equalizer = i - 1;
                if (i > 0 && Preset(i - 1) is { } values)
                {
                    preamp = values.Preamp;
                    bands = values.Bands;
                    Store();
                    for (int k = 0; k < ranges.Count; k++) Show(k);
                }
                Sync();
                Changed?.Invoke("audio.equalizer");
            });
        }

        float ValueAt(int column) => column == 0 ? preamp : bands[column - 1];

        void Show(int column)
        {
            ranges[column].Value = ValueAt(column);
            boxes[column].Text = Db(ValueAt(column));
        }

        void SetValue(int column, double v)
        {
            bool was = On();
            v = Math.Round(Math.Clamp(v, -20, 20), 1);
            if (column == 0) preamp = (float)v;
            else bands[column - 1] = (float)v;
            Show(column);
            Store();
            if (!was) Sync();
            Changed?.Invoke("audio.equalizer");
        }

        Sync();
        Row("Equalizer", toggleHost);
        Row("Equalizer preset", presetHost);

        var columns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        for (int c = 0; c <= freqs.Count; c++)
        {
            int column = c;
            var range = new Range(true) { Minimum = -20, Maximum = 20, Snap = 0.1, Value = ValueAt(c), Height = 320, HorizontalAlignment = HorizontalAlignment.Center };
            range.ValueChanged += v => SetValue(column, v);
            var name = Kit.Text(c == 0 ? "Preamp" : Freq(freqs[c - 1]), 15, Kit.Fg3);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.Margin = new Thickness(0, 34, 0, 0);
            var box = CellBox(Db(ValueAt(c)), text =>
            {
                var t = text.Replace("dB", "", StringComparison.OrdinalIgnoreCase).Trim();
                if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) SetValue(column, v);
                else Show(column);
            });
            box.Margin = new Thickness(0, 12, 0, 0);
            ranges.Add(range);
            boxes.Add(box);
            columns.Children.Add(new StackPanel { Width = 68, Children = { range, name, box } });
        }

        // "Close Equalizer v" folds the band panel down to its header.
        var bandsPanel = new Border { Margin = new Thickness(0, 16, 0, 20), Child = columns };
        var caption = Kit.Text("Close Equalizer", 15, Kit.Fg2);
        var chevron = Kit.Icon("ui-chevron-down");
        chevron.Margin = new Thickness(8, 0, 0, 0);
        var head = Kit.Clickable(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { caption, chevron },
        }, () =>
        {
            bool open = bandsPanel.Visibility != Visibility.Visible;
            bandsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            caption.Text = open ? "Close Equalizer" : "Open Equalizer";
            chevron.Glyph = open ? "ui-chevron-down" : "ui-chevron-right";
        }, 4, Kit.RowHover);
        head.Height = 38;
        _target.Children.Add(new Border
        {
            Background = Kit.Raised, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, RowGap),
            Child = new StackPanel { Children = { head, bandsPanel } },
        });
    }

    private static (float Preamp, float[] Bands)? Preset(int index)
    {
        try { return PlayerService.EqualizerValues(index); }
        catch (Exception) { return null; }
    }

    private static string Db(float v) => v.ToString("0.0", CultureInfo.InvariantCulture) + " dB";

    private static string Freq(float hz) =>
        hz < 1000 ? $"{hz:0} Hz" : (hz / 1000).ToString("0.#", CultureInfo.InvariantCulture) + " KHz";

    /// <summary>Audio "Startup volume": "Remember last volume" stacked over "Always starts at: [n%]".</summary>
    private FrameworkElement StartupVolume()
    {
        bool remember = G.Get("audio.startup") != "fixed";
        var rememberText = Kit.Text("Remember last volume", 15);
        var rememberBlock = new Border
        {
            Height = 36, CornerRadius = new CornerRadius(4), Padding = new Thickness(14, 0, 14, 0), Cursor = Cursors.Hand, Child = rememberText,
        };
        var fixedText = Kit.Text("Always starts at:", 15);
        fixedText.Margin = new Thickness(12, 0, 0, 0);
        var fixedFace = new Border { CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand };
        TextBox value = null!;
        value = Kit.ValueBox(G.Get("audio.startupvalue") + "%", text =>
        {
            if (double.TryParse(text.Replace("%", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                var n = Math.Round(Math.Clamp(v, 0, G.Num("audio.maxvolume", 200)));
                Commit("audio.startupvalue", n.ToString(CultureInfo.InvariantCulture));
                Pick(false);
            }
            value.Text = G.Get("audio.startupvalue") + "%";
        }, 184, 32, stroke: false);
        value.FontSize = 15;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.GotKeyboardFocus += (_, _) => Pick(false);
        fixedFace.Child = new Grid { Children = { fixedText, value } };
        var fixedBlock = new Border
        {
            Height = 36, Margin = new Thickness(0, 2, 0, 0), Background = Kit.Field, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2), Child = fixedFace,
        };

        void Apply()
        {
            rememberBlock.Background = remember ? Kit.AccentDim : Kit.Raised;
            rememberText.Foreground = remember ? Kit.Accent : Kit.Fg3;
            fixedFace.Background = remember ? Kit.Raised : Kit.AccentDim;
            fixedText.Foreground = remember ? Kit.Fg2 : Kit.Accent;
            value.Foreground = remember ? Hint : Kit.Fg2;
        }

        void Pick(bool r)
        {
            if (remember == r) return;
            remember = r;
            Apply();
            Commit("audio.startup", r ? "remember" : "fixed");
        }

        rememberBlock.MouseLeftButtonUp += (_, e) => { e.Handled = true; Pick(true); };
        fixedFace.MouseLeftButtonUp += (_, e) => { e.Handled = true; Pick(false); };
        Apply();
        return new StackPanel { Width = ControlWidth, Margin = new Thickness(0, 14, 0, 10), Children = { rememberBlock, fixedBlock } };
    }

    /// <summary>General "Accent color": nine swatches in a #090909 tray, the chosen one on an accent-dim cell.</summary>
    private FrameworkElement Swatches(string key)
    {
        var grid = new UniformGrid { Rows = 1 };
        var cells = new List<(Border Cell, string Hex)>();
        void Apply()
        {
            foreach (var (cell, hex) in cells)
                cell.Background = string.Equals(hex, G.Get(key), StringComparison.OrdinalIgnoreCase) ? Kit.AccentDim : Brushes.Transparent;
        }
        foreach (var hex in Accents)
        {
            var cell = new Border
            {
                CornerRadius = new CornerRadius(4), Margin = new Thickness(1, 0, 1, 0), Cursor = Cursors.Hand, ToolTip = hex,
                Child = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(2), Background = Kit.Exact(hex) },
            };
            cell.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Commit(key, hex);
                Apply();
            };
            cells.Add((cell, hex));
            grid.Children.Add(cell);
        }
        Apply();
        return new Border
        {
            Width = ControlWidth, Height = 36, Background = Kit.Field, CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Child = grid,
        };
    }

    /// <summary>Full-width hex field with a live swatch at its right end (subtitle text / outline colour).</summary>
    private static FrameworkElement ColorField(string hex, Action<string> commit)
    {
        var swatch = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 4, 0), BorderBrush = Kit.Frozen("#595959"), BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
        };
        void Paint(string h)
        {
            try { swatch.Background = Kit.Exact(h); }
            catch (FormatException) { }
        }
        Paint(hex);
        var box = Kit.ValueBox(hex, v =>
        {
            var h = v.Trim().StartsWith('#') ? v.Trim() : "#" + v.Trim();
            if (h.Length != 7 || !int.TryParse(h[1..], NumberStyles.HexNumber, null, out _)) return;
            Paint(h);
            commit(h.ToUpperInvariant());
        }, ControlWidth, 36, stroke: false);
        box.FontSize = 15;
        return new Grid { Width = ControlWidth, Children = { box, swatch } };
    }

    // =================================================================== search and navigation

    private IEnumerable<RowRef> Matches(string query) =>
        query.Length == 0 ? [] : _rows.Where(r => r.Label.Contains(query, StringComparison.OrdinalIgnoreCase));

    /// <summary>Replaces the page with matching rows from every page, grouped by page; a click jumps to the row.</summary>
    private void RunSearch()
    {
        var q = _search.Text.Trim();
        if (q.Length == 0)
        {
            ShowPage(_current.Id);
            return;
        }
        var panel = new StackPanel { Margin = new Thickness(25, 29, 23, 32) };
        foreach (var group in Matches(q).GroupBy(r => r.Page))
        {
            var icon = Kit.Icon(group.Key.Glyph + "-active", 20);
            icon.Margin = new Thickness(0, 0, 10, 0);
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 24, 0, 8),
                Children = { icon, Kit.Text(group.Key.Name, 16.5, Heading, FontWeights.Medium) },
            });
            foreach (var hit in group) panel.Children.Add(ResultRow(hit));
        }
        if (panel.Children.Count == 0) panel.Children.Add(Kit.Text($"No settings match “{q}”", 15, Kit.Fg3));
        _title.Text = "Search Results";
        _scroll.Content = panel;
        _scroll.ScrollToTop();
        SelectNav(null);
    }

    private Border ResultRow(RowRef hit)
    {
        var where = Kit.Text(hit.Section, 14, Kit.Fg3);
        where.HorizontalAlignment = HorizontalAlignment.Right;
        var item = Kit.Clickable(new Grid { Height = 40, Children = { Kit.Text(hit.Label, 15, Kit.Fg2), where } }, () => Jump(hit), 4, Kit.RowHover);
        item.Padding = new Thickness(30, 0, 12, 0);
        item.Margin = new Thickness(-12, 0, -12, 2);
        return item;
    }

    private void Jump(RowRef hit)
    {
        _search.Text = "";
        ShowPage(hit.Page.Id);
        hit.Reveal?.Invoke();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var top = hit.Element.TransformToAncestor(hit.Page.Panel).Transform(new Point()).Y;
            _scroll.ScrollToVerticalOffset(Math.Max(0, top - 120));
            var c = ((SolidColorBrush)Kit.AccentDim).Color;
            var flash = new SolidColorBrush(c);
            hit.Element.Background = flash;
            flash.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(Color.FromArgb(0, c.R, c.G, c.B), TimeSpan.FromSeconds(1.2)) { BeginTime = TimeSpan.FromSeconds(0.5) });
        });
    }

    private void BuildNav()
    {
        string? group = null;
        foreach (var page in _pages)
        {
            if (page.Group != group)
            {
                group = page.Group;
                _nav.Children.Add(new Border
                {
                    Height = 33, Margin = new Thickness(16, _nav.Children.Count == 0 ? 6 : 8, 0, 0), Child = Kit.Text(group, 15, Kit.Fg3),
                });
            }
            page.NavIcon.Margin = new Thickness(8, 0, 12, 0);
            page.NavText.FontSize = 15;
            var item = page.NavItem;
            item.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { page.NavIcon, page.NavText } };
            item.MouseEnter += (_, _) =>
            {
                if (_selectedNav != page) item.Background = Kit.Hover;
            };
            item.MouseLeave += (_, _) => item.Background = _selectedNav == page ? NavSelected : Brushes.Transparent;
            void PickPage()
            {
                _current = page;
                _search.Text = "";
                ShowPage(page.Id);
            }
            item.MouseLeftButtonUp += (_, e) => { e.Handled = true; PickPage(); };
            Kit.KeyboardAction(item, PickPage);
            _nav.Children.Add(item);
        }
    }

    private void SelectNav(PageView? selected)
    {
        _selectedNav = selected;
        foreach (var page in _pages)
        {
            bool on = page == selected;
            page.NavItem.Background = on ? NavSelected : Brushes.Transparent;
            page.NavIcon.Glyph = on ? page.Glyph + "-active" : page.Glyph;
            page.NavText.Foreground = on ? Bright : Kit.Fg2;
        }
    }

    // =================================================================== small controls

    private static FrameworkElement Dropdown(IReadOnlyList<string> options, int selected, Action<int> changed) =>
        Kit.Dropdown(options, selected, changed, ControlWidth, 36).Sized(15);

    /// <summary>Kit-style 32px #191919 button with semibold text.</summary>
    private static Border Button(string text, Action click, double width)
    {
        var label = Kit.Text(text, 15, Kit.Fg2, FontWeights.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        var b = Kit.Clickable(label, click, 4, Kit.RowHover);
        b.Width = width;
        b.Height = 32;
        b.Background = Kit.Raised;
        b.MouseLeave += (_, _) => b.Background = Kit.Raised;
        return b;
    }

    /// <summary>Overlays a #404040 placeholder that shows while the box is empty.</summary>
    private static FrameworkElement WithHint(TextBox box, string? hint)
    {
        if (hint == null) return box;
        var t = Kit.Text(hint, 15, Hint);
        t.IsHitTestVisible = false;
        t.Margin = new Thickness(13, 0, 0, 0);
        void Sync() => t.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        Sync();
        return new Grid { Width = box.Width, Children = { box, t } };
    }

    /// <summary>Equalizer value cell: 60x32 #090909, centred "0.0 dB".</summary>
    private static TextBox CellBox(string text, Action<string> commit)
    {
        var box = Plain(new TextBox { Text = text, Width = 60, Height = 32, TextAlignment = TextAlignment.Center }, 13, Kit.Field, null,
            new Thickness(2, 0, 2, 0));
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            commit(box.Text);
            Keyboard.ClearFocus();
            e.Handled = true;
        };
        box.LostKeyboardFocus += (_, _) => commit(box.Text);
        return box;
    }

    /// <summary>Gives a TextBox / PasswordBox the flat field look: a rounded border around the bare content host.</summary>
    private static T Plain<T>(T box, double size, Brush? fill = null, Brush? stroke = null, Thickness padding = default) where T : Control
    {
        box.FontFamily = Kit.Inter;
        box.FontSize = size;
        box.Foreground = Kit.Fg2;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        switch (box)
        {
            case TextBox t:
                t.CaretBrush = Kit.Accent;
                t.SelectionBrush = Kit.Accent;
                t.SelectionOpacity = 0.35;
                break;
            case PasswordBox p:
                p.CaretBrush = Kit.Accent;
                p.SelectionBrush = Kit.Accent;
                p.SelectionOpacity = 0.35;
                break;
        }
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, fill ?? Brushes.Transparent);
        border.SetValue(Border.BorderBrushProperty, stroke ?? Brushes.Transparent);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(stroke == null ? 0 : 1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetValue(Border.PaddingProperty, padding);
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        border.AppendChild(host);
        box.Template = new ControlTemplate(typeof(T)) { VisualTree = border };
        return box;
    }

    /// <summary>Slider with value labels spread under it (first left-aligned, last right-aligned).</summary>
    private static FrameworkElement Labeled(Range range, string[]? labels)
    {
        range.Width = ControlWidth;
        if (labels == null) return range;
        var canvas = new Canvas { Height = 16, Margin = new Thickness(0, 7, 0, 0) };
        for (int i = 0; i < labels.Length; i++)
        {
            var t = Kit.Text(labels[i], 13, Kit.Fg3);
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = t.DesiredSize.Width, x = labels.Length == 1 ? 0 : ControlWidth * i / (labels.Length - 1) - w / 2;
            Canvas.SetLeft(t, Math.Clamp(x, 0, ControlWidth - w));
            canvas.Children.Add(t);
        }
        return new StackPanel { Width = ControlWidth, Margin = new Thickness(0, 1, 0, 0), Children = { range, canvas } };
    }

    // =================================================================== test hooks (VLC_REDESIGN_SCRIPT)

    /// <summary>What the picture rows show: "Hue=30/30° Brightness=1.25/1.25 …" (slider value / readout text).</summary>
    internal string PictureText() => string.Join(" ", _picture.Select(kv =>
        $"{kv.Key}={kv.Value.Range.Value.ToString(CultureInfo.InvariantCulture)}/{kv.Value.Readout.Text}"));

    /// <summary>Focuses a picture slider and delivers one key to it, as a keyboard user would.</summary>
    internal void PictureKey(string label, Key key)
    {
        var range = _picture[label].Range;
        range.Focus();
#if DESKTOP_PORT
        range.RaiseEvent(new KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = key });
#else
        range.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(range)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
#endif
    }

    // =================================================================== types

    private sealed class PageView(string id, string name, string group, string glyph, string title)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public string Group { get; } = group;
        public string Glyph { get; } = glyph;
        public string Title { get; } = title;
        public StackPanel Panel { get; } = new() { Margin = new Thickness(25, 29, 23, 32) };
        public Border NavItem { get; } = new()
        {
            Height = 40, Margin = new Thickness(6, 8, 6, 0), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = Cursors.Hand,
        };
        public SvgIcon NavIcon { get; } = Kit.Icon(glyph);
        public TextBlock NavText { get; } = Kit.Text(name, 15, Kit.Fg2);
    }

    /// <summary>One settings row: its search label, where it lives, and an optional "enabled only when" rule.</summary>
    private sealed class RowRef(PageView page, string section, string label, Border element, Action? reveal)
    {
        public PageView Page { get; } = page;
        public string Section { get; } = section;
        public string Label { get; } = label;
        public Border Element { get; } = element;
        public Action? Reveal { get; } = reveal;
        public Func<bool>? Condition { get; private set; }

        public RowRef When(Func<bool> condition)
        {
            Condition = condition;
            return this;
        }
    }

    /// <summary>
    /// Figma settings slider: 16px #090909 r6 track, #371F06 fill from the minimum, 2x8 ticks (lighter over the fill)
    /// and an 8x24 #AB6314 thumb. Vertical tracks (equalizer) fill from the bottom.
    /// Keyboard: arrows step by <see cref="KeyStep"/> (else <see cref="Snap"/>), Page Up/Down by ten steps, Home/End to
    /// the ends; a double-click returns to <see cref="ResetValue"/> when one is set.
    /// </summary>
    private sealed class Range : DrawnElement
    {
        private const double Track = 16, ThumbLong = 24, ThumbShort = 8, Inset = 2;
        private static readonly Pen FocusPen = MakeFocusPen();
        private readonly bool _vertical;
        private double _value;
        private bool _dragging;

        public Range(bool vertical)
        {
            _vertical = vertical;
            if (vertical) Width = ThumbLong;
            else Height = ThumbLong;
            Cursor = Cursors.Hand;
            Focusable = true;
            FocusVisualStyle = null;
        }

        private static Pen MakeFocusPen()
        {
            var pen = new Pen(Kit.AccentKnob, 1.5);   // unfrozen: the accent can change
            return pen;
        }

        public double Minimum { get; init; }
        public double Maximum { get; init; } = 1;
        public double Snap { get; init; }
        public double Tick { get; init; }
        public double KeyStep { get; init; }
        public double? ResetValue { get; init; }

        private double Step => KeyStep > 0 ? KeyStep : Snap > 0 ? Snap : (Maximum - Minimum) / 100;

        public double Value
        {
            get => _value;
            set
            {
                _value = Math.Clamp(value, Minimum, Maximum);
                InvalidateVisual();
            }
        }

        public event Action<double>? ValueChanged;

        private double Length => _vertical ? ActualHeight : ActualWidth;

        /// <summary>Distance of a value's thumb centre from the start (left, or bottom when vertical).</summary>
        private double Pos(double v) => Inset + ThumbShort / 2 + (Length - 2 * Inset - ThumbShort) * (v - Minimum) / (Maximum - Minimum);

        private Rect Box(double a0, double a1, double c0, double c1) =>
            _vertical ? new Rect(c0, Length - a1, c1 - c0, a1 - a0) : new Rect(a0, c0, a1 - a0, c1 - c0);

        protected override void OnRender(DrawingContext dc)
        {
            double len = Length, cross = (ThumbLong - Track) / 2;
            if (len <= 0) return;
            double p = Pos(_value);
            dc.DrawRoundedRectangle(Kit.Field, IsKeyboardFocused ? FocusPen : null, Box(0, len, cross, cross + Track), 6, 6);
            dc.DrawRoundedRectangle(Kit.AccentDim, null, Box(Inset, p + ThumbShort / 2, cross + Inset, cross + Track - Inset), 4, 4);
            if (Tick > 0)
            {
                int n = (int)Math.Round((Maximum - Minimum) / Tick);
                for (int i = 1; i < n; i++)
                {
                    double a = Math.Round(Pos(Minimum + i * Tick));
                    dc.DrawRectangle(a < p ? TickOn : TickOff, null, Box(a - 1, a + 1, cross + 4, cross + Track - 4));
                }
            }
            dc.DrawRoundedRectangle(Kit.AccentKnob, null, Box(p - ThumbShort / 2, p + ThumbShort / 2, 0, ThumbLong), 4, 4);
        }

        protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            e.Handled = true;
            Focus();
            if (e.ClickCount == 2 && ResetValue is { } reset)
            {
                Set(reset);
                return;
            }
            _dragging = CaptureMouse();
            Update(e.GetPosition(this));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            double? target = e.Key switch
            {
                Key.Left or Key.Down => _value - Step,
                Key.Right or Key.Up => _value + Step,
                Key.PageDown => _value - 10 * Step,
                Key.PageUp => _value + 10 * Step,
                Key.Home => Minimum,
                Key.End => Maximum,
                _ => null,
            };
            if (target is not { } v) return;
            e.Handled = true;
            // Land on the step grid so repeated presses give round numbers (1.25, not 1.2499999).
            Set(e.Key is Key.Home or Key.End ? v : Math.Round(v / Step) * Step);
        }

        protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e) => InvalidateVisual();

        private void Set(double v)
        {
            double old = _value;
            Value = Math.Round(v, 6);
            if (_value != old) ValueChanged?.Invoke(_value);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) Update(e.GetPosition(this));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            _dragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }

        private void Update(Point point)
        {
            double span = Length - 2 * Inset - ThumbShort;
            if (span <= 0) return;
            double a = _vertical ? ActualHeight - point.Y : point.X;
            double v = Minimum + (a - Inset - ThumbShort / 2) / span * (Maximum - Minimum);
            if (Snap > 0) v = Minimum + Math.Round((v - Minimum) / Snap) * Snap;
            v = Math.Clamp(v, Minimum, Maximum);
            if (v == _value) return;
            Value = v;
            ValueChanged?.Invoke(_value);
        }
    }
}

/// <summary>Font-size restyling for Kit controls, whose defaults are a size smaller than the settings frames.</summary>
file static class SettingsSizing
{
    public static T Sized<T>(this T root, double size) where T : DependencyObject
    {
        switch (root)
        {
            case TextBlock t: t.FontSize = size; break;
            case Control c: c.FontSize = size; break;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) child.Sized(size);
        return root;
    }
}
