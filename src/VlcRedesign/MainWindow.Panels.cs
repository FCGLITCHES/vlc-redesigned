using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// The bottom-bar popovers of Figma frame 061 "Controls": tracks (Video / Audio / Subtitles), settings
/// (Playback / Video / Audio / Subtitles) and playlist (Queue / Bookmarks / Chapters). Coordinates are the
/// Figma ones, measured from the panel's top-left corner.
/// </summary>
public partial class MainWindow
{
    private enum PanelKind { None, Tracks, Settings, Playlist }

    private const double TracksHeight = 524, TallHeight = 946, HeaderHeight = 50, FooterTop = 821;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly Brush BlockFill = Kit.Frozen("#1B1B1B");

    private static readonly string[] ZoomNames = ["Fit Screen", "1:4 Quarter", "1:2 Half", "1:1 Original", "2:1 Double"];
    private static readonly double[] ZoomValues = [0, 0.25, 0.5, 1, 2];
    // libVLC's HDR output modes. The kind of HDR (HDR10, HLG, Dolby Vision) comes from the file and is not a choice.
    private static readonly string[] HdrNames = ["Auto", "Off", "Always on"];
    private static readonly string[] HdrModes = ["auto", "never", "always"];
    private static readonly string[] ResolutionNames = ["Best Available", "2160p", "1440p", "1080p", "720p", "480p", "360p"];
    private static readonly int[] ResolutionValues = [0, 2160, 1440, 1080, 720, 480, 360];
    private static readonly string[] RatioNames = ["Default", "16:9", "4:3", "1:1", "16:10", "2.21:1", "2.35:1", "2.39:1", "5:4"];
    private static readonly double?[] RatioValues = [null, 16 / 9.0, 4 / 3.0, 1, 1.6, 2.21, 2.35, 2.39, 1.25];
    private static readonly string[] StereoNames = ["Stereo", "Mono", "Reverse Stereo", "Left", "Right", "Dolby Surround"];
    // libVLC stereo modes. "Stereo" keeps the source's own layout (0): a stereo source plays as stereo, and 5.1 is not
    // folded down unless Settings → Speaker setup asks for stereo.
    private static readonly int[] StereoValues = [0, 7, 2, 3, 4, 5];
    private static readonly string[] SleepNames = ["Off", "15 min", "30 min", "45 min", "1 hour", "2 hours", "End of Media"];
    private static readonly int[] SleepMinutes = [0, 15, 30, 45, 60, 120, -1];
    // Drawn by the app (Controls/AudioVisualizer) from the file's own spectrum; the old libVLC modules' indexes 1..4
    // map onto these styles, Waveform (4) landing on Ribbon.
    private static readonly string[] VisualizerNames = ["Off", "Halo", "Horizon", "Ribbon"];
    private const string DefaultPreset = "Default Preset";

    private PanelKind _panel;
    private int _tracksTab = 1, _settingsTab, _playlistTab;
    private Border _panelHost = null!;
    private ScrollViewer? _panelScroll;
    private bool _videoExpanded, _audioExpanded, _compressorExpanded, _spatializerExpanded, _widenerExpanded;
    private int _selectedQueueRow = -1, _selectedBookmark = -1, _renamingBookmark = -1;
    private bool _sortDescending, _queueDragging, _panelRefreshQueued;
    // The queue's title text by row, so a track change recolours two names instead of rebuilding the panel.
    private List<TextBlock>? _queueNames;
    private List<Border>? _queueShades;
    private bool[] _queueNoDuration = [];
    private int _panelBuilds;
    private int _sleepChoice;
    private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };

    private void InitPanels()
    {
        _panelHost = new Border
        {
            Width = 400, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 20, 20), CornerRadius = new CornerRadius(10), Background = Kit.PanelFill,
            Visibility = Visibility.Collapsed,
        };
        System.Windows.Automation.AutomationProperties.SetName(_panelHost, "PanelHost");
        Grid.SetRow(_panelHost, 1);
        Panel.SetZIndex(_panelHost, 10);
        Root.Children.Add(_panelHost);

        InitStats();
        InitFeedback();

        Root.SizeChanged += (_, _) => UpdatePanelHeight();
        PreviewMouseDown += PanelClickAway;

        _player.TracksChanged += (_, _) => { if (_panel == PanelKind.Tracks) BuildPanel(keepScroll: true); };
        _player.QueueChanged += (_, _) =>
        {
            if (_panel == PanelKind.Playlist && _playlistTab == 0 && !_queueDragging) RefreshPanelSoon();
        };
        _player.ChaptersChanged += (_, _) =>
        {
            if (_panel == PanelKind.Playlist && _playlistTab == 2) BuildPanel(keepScroll: true);
        };
        _player.CurrentChanged += (_, _) =>
        {
            _selectedBookmark = -1;
            if (_panel == PanelKind.Playlist && _playlistTab == 0) RecolourQueueSoon();
            else if (_panel is PanelKind.Tracks or PanelKind.Playlist) RefreshPanelSoon();
        };
        _player.StateChanged += (_, s) =>
        {
            if (s == PlaybackState.Playing)
            {
                ApplyAdjust();
                ApplyStereo();
            }
        };

        _reloadTimer.Tick += (_, _) =>
        {
            _reloadTimer.Stop();
            UpdateMediaOptions();
            _player.Reload();
        };

        ApplyVideoView();
        ApplyEqualizer();
        ApplyAudioChain();
        ApplyStereo();
        UpdateMediaOptions();
        InitVisualizer();
        SetStatisticsVisible(_settings.Playback.ShowStatistics);
        InitSleep();
        InitReverse();
    }

    private TextBlock? _osd;
    private readonly DispatcherTimer _osdTimer = new() { Interval = TimeSpan.FromSeconds(1.6) };

    /// <summary>Short on-screen message at the top-right of the video.</summary>
    private void ShowOsd(string text)
    {
        Diagnostics.Note("osd " + text);
        if (_osd == null)
        {
            _osd = new TextBlock
            {
                FontFamily = Kit.Inter, FontSize = 14, Foreground = Kit.Fg1, Background = Kit.Frozen("#D90E0E0E"),
                Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 20, 30, 0), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetRow(_osd, 1);
            Panel.SetZIndex(_osd, 6);
            Root.Children.Add(_osd);
            _osdTimer.Tick += (_, _) => { _osdTimer.Stop(); _osd.Visibility = Visibility.Collapsed; };
        }
        _osd.Text = text;
        _osd.FontFamily = Kit.FontFor(text);
        _osd.Visibility = Visibility.Visible;
        _osdTimer.Stop();
        _osdTimer.Start();
    }

    /// <summary>
    /// A press anywhere outside the open panel closes it. Hooked on the main window and on the native-video overlay
    /// (which hosts the whole UI on the native route, so the main window never sees those presses). The buttons that
    /// toggle a panel are left to their own click, which would otherwise reopen what this just closed.
    /// </summary>
    private void PanelClickAway(object sender, MouseButtonEventArgs e)
    {
        // Settings floats over the player like a popup: a click on the player closes it, and does nothing else.
        if (_settingsWindow is { IsVisible: true } settings)
        {
            e.Handled = true;
            settings.Close();
            return;
        }
        if (_panel == PanelKind.None || e.OriginalSource is not DependencyObject d) return;
        if (IsWithin(d, _panelHost) || IsWithin(d, AudioTrackButton) || IsWithin(d, SubtitlesButton)
            || IsWithin(d, PlaybackSettingsButton) || IsWithin(d, PlaylistButton) || IsWithin(d, _miniQueue)) return;
        foreach (var id in new[] { "rightsidebar", "chapters", "bookmarks" })
            if (_czButtons.TryGetValue(id, out var b) && IsWithin(d, b)) return;
        ClosePanel();
    }

    private static bool IsWithin(DependencyObject? d, DependencyObject root)
    {
        while (d != null)
        {
            if (d == root) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    // ---------------------------------------------------------------- host

    private void AudioTrackButton_Click(object sender, RoutedEventArgs e) => TogglePanel(PanelKind.Tracks, 1);
    private void SubtitlesButton_Click(object sender, RoutedEventArgs e) => TogglePanel(PanelKind.Tracks, 2);
    private void PlaybackSettingsButton_Click(object sender, RoutedEventArgs e) => TogglePanel(PanelKind.Settings, -1);
    private void PlaylistButton_Click(object sender, RoutedEventArgs e) => TogglePanel(PanelKind.Playlist, -1);

    private void TogglePanel(PanelKind kind, int tab)
    {
        bool sameTab = tab < 0 || kind != PanelKind.Tracks || _tracksTab == tab;
        if (_panel == kind && sameTab)
        {
            ClosePanel();
            return;
        }
        OpenPanel(kind, tab);
    }

    private void OpenPanel(PanelKind kind, int tab)
    {
        Usage.Count("panel." + kind.ToString().ToLowerInvariant() + (tab >= 0 ? "." + tab : ""));
        if (tab >= 0)
        {
            if (kind == PanelKind.Tracks) _tracksTab = tab;
            else if (kind == PanelKind.Settings) _settingsTab = tab;
            else if (kind == PanelKind.Playlist) _playlistTab = tab;
        }
        _panel = kind;
        BuildPanel(keepScroll: false);
    }

    private void ClosePanel()
    {
        if (_panel == PanelKind.None) return;
        _panel = PanelKind.None;
        _renamingBookmark = -1;
        _queueNames = null;
        _panelHost.Child = null;
        _panelHost.Visibility = Visibility.Collapsed;
        _panelScroll = null;
        UpdateBarIcons();
        Keyboard.Focus(this);
    }

    private void UpdatePanelHeight()
    {
        double available = _libMode == LibMode.Full && !_fullscreen
            ? Root.RowDefinitions[1].ActualHeight + Root.RowDefinitions[2].ActualHeight - _panelHost.Margin.Bottom - 20
            : Root.RowDefinitions[1].ActualHeight - 40;
        _panelHost.MaxHeight = Math.Max(160, available);
    }

    private void UpdateBarIcons()
    {
        static void Set(Button b, string glyph) { if (b.Content is SvgIcon icon) icon.Glyph = glyph; }
        var tracks = TrackIconState();
        Set(AudioTrackButton, _panel == PanelKind.Tracks && _tracksTab != 2 ? "ui-audio-active" : tracks.Audio);
        Set(SubtitlesButton, _panel == PanelKind.Tracks && _tracksTab == 2 ? "ui-subtitles-active" : tracks.Subtitles);
        if (AudioTrackButton.Content is SvgIcon a) a.Opacity = _panel == PanelKind.Tracks && _tracksTab != 2 ? 1 : tracks.AudioOpacity;
        AudioTrackButton.ToolTip = tracks.AudioTip;
        Set(PlaybackSettingsButton, _panel == PanelKind.Settings ? "ui-playback-settings-active" : "playback-settings");
        Set(PlaylistButton, _panel == PanelKind.Playlist ? "ui-playlist-active" : "playlist");
        if (_miniQueue?.Child is SvgIcon q) q.Glyph = _panel == PanelKind.Playlist ? "ui-queue-active" : "ui-queue";
    }

    private void BuildPanel(bool keepScroll)
    {
        if (_panel == PanelKind.None) return;
        _panelBuilds++;
        _queueNames = null;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        double offset = keepScroll ? _panelScroll?.VerticalOffset ?? 0 : 0;

        (string Glyph, string Text)[] tabs;
        int active;
        double height = TallHeight;
        FrameworkElement body;
        FrameworkElement? footer = null;
        Action<int> pick;
        int[]? counts = null;
        switch (_panel)
        {
            case PanelKind.Tracks:
                tabs = [("ui-video", "Video"), ("ui-audio", "Audio"), ("ui-subtitles", "Subtitles")];
                active = _tracksTab;
                height = TracksHeight;
                body = TracksBody();
                footer = TracksFooter();
                pick = i => { _tracksTab = i; BuildPanel(false); };
                break;
            case PanelKind.Settings:
                tabs = [("ui-playback", "Playback"), ("ui-video", "Video"), ("ui-audio", "Audio"), ("ui-subtitles", "Subtitles")];
                active = _settingsTab;
                body = _settingsTab switch { 1 => VideoSettings(), 2 => AudioSettings(), 3 => SubtitleSettings(), _ => PlaybackSettings() };
                if (_settingsTab > 0) footer = PresetFooter(SettingsKey(_settingsTab));
                pick = i => { _settingsTab = i; BuildPanel(false); };
                break;
            default:
                tabs = [("ui-queue", "Queue"), ("ui-bookmarks", "Bookmarks"), ("ui-chapters", "Chapters")];
                int marks = _player.Current is { } cur && _settings.Bookmarks.TryGetValue(cur, out var bl) ? bl.Count : 0;
                counts = [_player.Queue.Count, marks, _player.Chapters.Count];
                active = _playlistTab;
                body = _playlistTab switch { 1 => BookmarksBody(), 2 => ChaptersBody(), _ => QueueBody() };
                pick = i => { _playlistTab = i; _renamingBookmark = -1; BuildPanel(false); };
                break;
        }

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(Header(tabs, active, pick, counts));

        var scroll = new ScrollViewer
        {
            Content = body, Style = (Style)FindResource("PanelScroll"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        if (footer != null)
        {
            Grid.SetRow(footer, 2);
            grid.Children.Add(footer);
        }

        _panelScroll = scroll;
        _panelHost.Height = height;
        _panelHost.Child = grid;
        _panelHost.Visibility = Visibility.Visible;
        UpdatePanelHeight();
        UpdateBarIcons();
        if (offset > 0) scroll.Dispatcher.BeginInvoke(() => scroll.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
        if (Diagnostics.Trace != null) Diagnostics.Note($"panel build {_panel} {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
    }

    /// <summary>Header: 50px #090909, tabs share the width inside a 14px inset; active tab gets the accent icon and underline.</summary>
    /// <remarks>
    /// With <paramref name="counts"/>, each tab carries how many things it holds; a tab with nothing in it is dimmed
    /// (still clickable, it explains how to add some).
    /// </remarks>
    private static Border Header(IReadOnlyList<(string Glyph, string Text)> tabs, int active, Action<int> pick,
        IReadOnlyList<int>? counts = null)
    {
        var grid = new UniformGrid { Rows = 1, Margin = new Thickness(14, 0, 14, 0) };
        for (int i = 0; i < tabs.Count; i++)
        {
            int index = i;
            bool on = i == active;
            var icon = Kit.Icon(on ? tabs[i].Glyph + "-active" : tabs[i].Glyph, 16);
            icon.Margin = new Thickness(0, 0, 8, 0);
            if (!on) icon.Opacity = 0.7;
            var content = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            content.Children.Add(icon);
            content.Children.Add(Kit.Text(tabs[i].Text, 13, on ? Kit.Fg2 : Kit.Fg3));
            if (counts != null && i < counts.Count && counts[i] > 0)
                content.Children.Add(new Border
                {
                    MinWidth = 18, Height = 18, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(6, 0, 0, 0),
                    CornerRadius = new CornerRadius(9), Background = on ? Kit.AccentDim : Kit.Raised,
                    Child = new TextBlock
                    {
                        Text = counts[i] > 99 ? "99+" : counts[i].ToString(), FontFamily = Kit.Inter, FontSize = 11,
                        FontWeight = FontWeights.SemiBold, Foreground = on ? Kit.Accent : Kit.Fg2,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                });
            else if (counts != null && i < counts.Count && !on) content.Opacity = 0.45;
            var cell = new Grid { Background = Brushes.Transparent, Cursor = on ? null : Cursors.Hand };
            System.Windows.Automation.AutomationProperties.SetName(cell, "Tab " + tabs[i].Text);
            cell.Children.Add(content);
            if (on)
            {
                content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                cell.Children.Add(new Border
                {
                    Height = 2, Width = content.DesiredSize.Width + 16, Background = Kit.Accent,
                    VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
                });
            }
            else
            {
                cell.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(index); };
            }
            grid.Children.Add(cell);
        }
        return new Border { Background = Kit.HeaderFill, CornerRadius = new CornerRadius(10, 10, 0, 0), Child = grid };
    }

    /// <summary>A canvas laid out in panel coordinates (y measured from the panel top).</summary>
    private sealed class Sheet
    {
        private readonly double _top;

        public Sheet(double top, double bottom)
        {
            _top = top;
            Canvas = new Canvas { Width = 400, Height = Math.Max(0, bottom - top), Background = Brushes.Transparent };
        }

        public Canvas Canvas { get; }

        public T Put<T>(T element, double x, double y) where T : UIElement
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y - _top);
            Canvas.Children.Add(element);
            return element;
        }

        /// <summary>Text vertically centred on <paramref name="cy"/>, left-aligned at x (or right-aligned to <paramref name="right"/>).</summary>
        public TextBlock Text(string text, double cy, double x = 24, double size = 14, Brush? fg = null, double? right = null,
            bool center = false)
        {
            var t = Kit.Text(text, size, fg);
            var box = new Grid { Height = 24 };
            box.Children.Add(t);
            if (right is double r)
            {
                box.Width = r - x;
                t.HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Right;
                t.TextAlignment = center ? TextAlignment.Center : TextAlignment.Right;
            }
            Put(box, x, cy - 12);
            return t;
        }

        /// <summary>
        /// Section title, flush with the rows below it. Sections are told apart by its weight and the space above
        /// them, not by divider lines or marker tiles.
        /// </summary>
        public TextBlock Title(string text, double cy)
        {
            var t = Text(text, cy, 24, 16, Kit.Fg1);
            t.FontWeight = FontWeights.SemiBold;
            return t;
        }


        public void IconAt(string glyph, double cx, double cy, Action click, string? tip = null, bool active = false)
        {
            var b = Kit.IconButton(glyph, click, tip);
            if (active)
            {
                b.Background = Kit.AccentDim;
                b.MouseLeave += (_, _) => b.Background = Kit.AccentDim;
            }
            Put(b, cx - 12, cy - 12);
        }
    }

    private static StackPanel Stack(params UIElement?[] children)
    {
        var s = new StackPanel();
        foreach (var c in children) if (c != null) s.Children.Add(c);
        return s;
    }

    // ---------------------------------------------------------------- tracks panel

    private static string TrackName(string name) => name == "Disable" ? "None" : name;

    private FrameworkElement TracksBody()
    {
        var s = new List<(string Label, IReadOnlyList<(string Text, bool On, Action Click)> Rows, (string Glyph, Action Click, string Tip)[] Icons)>();
        switch (_tracksTab)
        {
            case 0:
                s.Add(("Embedded Tracks", _player.VideoTracks
                    .Select(t => (TrackName(t.Name), t.Id == _player.VideoTrack, (Action)(() => { _player.VideoTrack = t.Id; Rebuild(); })))
                    .ToList(), []));
                break;
            case 1:
                s.Add(("Embedded Tracks", _player.AudioTracks
                    .Select(t => (TrackName(t.Name), t.Id == _player.AudioTrack, (Action)(() => { _player.AudioTrack = t.Id; Rebuild(); })))
                    .ToList(), []));
                var current = _player.OutputDevice;
                s.Add(("Output Device", _player.OutputDevices
                    .Select(d => (d.Name, d.Id == current, (Action)(() => { _player.OutputDevice = d.Id; Rebuild(); })))
                    .ToList(), [("ui-refresh", Rebuild, "Refresh devices")]));
                break;
            default:
                s.Add(("Embedded Tracks", _player.SubtitleTracks
                    .Select(t => (TrackName(t.Name), t.Id == _player.SubtitleTrack, (Action)(() => { PickSubtitle(t.Id); Rebuild(); })))
                    .ToList(), []));
                s.Add(("External Tracks", _player.ExternalSubtitles
                    .Select(f => (Path.GetFileName(f), false, (Action)(() => { })))
                    .ToList(), [("ui-edit", () => OpenPanel(PanelKind.Settings, 3), "Subtitle settings"),
                        ("ui-add", () => { if (_player.Current != null) AddSubtitleFile(); }, "Add subtitle file")]));
                s.Add(("Found Online", OnlineRows(), [("ui-edit", FindSubtitlesByTitle, "Search by title"),
                    ("ui-search", () => FindSubtitles(), "Search online")]));
                break;
        }

        // Section label centred at y79; rows every 43px from y125; the next section label sits 64px below the last row.
        double y = 79, bottom = 0;
        var sheetRows = new List<Action<Sheet>>();
        foreach (var (label, rows, icons) in s)
        {
            double ly = y;
            sheetRows.Add(sh =>
            {
                sh.Text(label, ly, 28);
                double cx = 352;
                foreach (var (glyph, click, tip) in icons.Reverse())
                {
                    sh.IconAt(glyph, cx, ly, click, tip);
                    cx -= 43;
                }
            });
            double ry = y + 46;
            if (rows.Count == 0)
            {
                double ey = ry;
                sheetRows.Add(sh => sh.Text(label == "External Tracks" ? "No external tracks" : label == "Found Online" ? _onlineNote : "None", ey, 61, 14, Kit.Fg3));
                ry += 43;
            }
            foreach (var (text, on, click) in rows)
            {
                double rowY = ry;
                sheetRows.Add(sh => sh.Put(TrackRow(text, on, click), 12, rowY - 21.5));
                ry += 43;
            }
            bottom = ry;
            y = ry - 43 + 64;
        }
        var sheet = new Sheet(HeaderHeight, Math.Max(bottom, TracksHeight - 52));
        foreach (var a in sheetRows) a(sheet);
        return sheet.Canvas;
    }

    private void Rebuild() => BuildPanel(keepScroll: true);

    // Changes that come in bunches (a click that also switches the item, durations arriving for a long queue) rebuild
    // the panel once, after input and rendering have had their turn; a build in the meantime already shows them.
    private void RefreshPanelSoon()
    {
        if (_panelRefreshQueued) return;
        _panelRefreshQueued = true;
        int seen = _panelBuilds;
        Dispatcher.BeginInvoke(() =>
        {
            _panelRefreshQueued = false;
            if (_panelBuilds == seen && !_queueDragging) BuildPanel(keepScroll: true);
        }, DispatcherPriority.Background);
    }

    private void RecolourQueueSoon()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_panelRefreshQueued || _queueDragging) return; // a full build is on its way
            int index = _player.Index;
            if (_panel != PanelKind.Playlist || _playlistTab != 0 || _queueNames is not { } names || names.Count != _player.Queue.Count
                || index < 0 || index >= names.Count || _queueNoDuration[index])
            {
                RefreshPanelSoon();
                return;
            }
            for (int i = 0; i < names.Count; i++)
            {
                names[i].Foreground = i == index ? Kit.Accent : Kit.Fg1;
                names[i].FontWeight = i == index ? FontWeights.SemiBold : FontWeights.Normal;
                if (_queueShades is { } shades && i < shades.Count)
                {
                    shades[i].Opacity = i == index ? 1 : 0;
                    if (shades[i].Child is SvgIcon g) g.Glyph = i == index ? "ui-play-active" : "ui-play";
                }
            }
            if (Diagnostics.Trace != null) Diagnostics.Note("panel recolour Queue");
        }, DispatcherPriority.Background);
    }

    private static Border TrackRow(string text, bool on, Action click)
    {
        var g = new Grid { Width = 376, Height = 43 };
        if (on)
        {
            var check = Kit.Icon("ui-check-active");
            check.HorizontalAlignment = HorizontalAlignment.Left;
            check.Margin = new Thickness(12, 0, 0, 0);
            g.Children.Add(check);
        }
        var t = Kit.Text(text, 14, Kit.Fg1);
        t.Margin = new Thickness(49, 0, 16, 0);
        g.Children.Add(t);
        return Kit.Clickable(g, click);
    }

    private FrameworkElement TracksFooter()
    {
        var button = Kit.WideButton("Show Preferences", null, () => OpenPanel(PanelKind.Settings, _tracksTab + 1));
        return new Border { Padding = new Thickness(20, 0, 20, 20), Child = button };
    }

    // ---------------------------------------------------------------- settings panel

    private static string SettingsKey(int tab) => tab switch { 1 => "Video", 2 => "Audio", _ => "Subtitles" };

    private static void DropRow(Sheet s, string label, double top, IReadOnlyList<string> options, int selected, Action<int> changed,
        IReadOnlyList<string?>? glyphs = null)
    {
        s.Text(label, top + 24);
        var d = Kit.Dropdown(options, Math.Clamp(selected, 0, options.Count - 1), changed);
        System.Windows.Automation.AutomationProperties.SetName(d, label);
        s.Put(d, 160, top);
    }

    /// <summary>Track picker: "None" then the item's tracks by name (libVLC's "Track 1 - [English]" etc.).</summary>
    private static void TrackRow(Sheet s, string label, double top, IReadOnlyList<(int Id, string Name)> all, int current,
        Action<int> pick)
    {
        var tracks = all.Where(t => t.Id != -1).ToList();
        var names = new List<string> { "None" };
        names.AddRange(tracks.Select(t => TrackName(t.Name)));
        DropRow(s, label, top, names, tracks.FindIndex(t => t.Id == current) + 1, i => pick(i == 0 ? -1 : tracks[i - 1].Id));
    }

    /// <summary>Greyed example text over an empty value box, gone as soon as it holds anything.</summary>
    private static void Hint(Sheet s, TextBox box, string text, double x, double top)
    {
        var hint = Kit.Text(text, 13, Kit.Fg3);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(11, 0, 0, 0);
        var holder = new Grid { Width = box.Width, Height = box.Height, IsHitTestVisible = false, Children = { hint } };
        hint.VerticalAlignment = VerticalAlignment.Center;
        void Sync() => holder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Sync();
        Sync();
        s.Put(holder, x, top);
    }

    private static TextBox Box(Sheet s, string label, double top, string text, Func<string, string?> commit, double x = 242.6,
        double width = 134.5, bool stroke = true)
    {
        s.Text(label, top + 15.25);
        TextBox? box = null;
        box = Kit.ValueBox(text, v =>
        {
            var shown = commit(v);
            if (shown != null && box != null) box.Text = shown;
        }, width, 30.5, stroke);
        s.Put(box, x, top);
        return box;
    }

    private static PanelSlider Slider(double min, double max, double value, double tick = 0, double snap = 0, double? origin = null,
        double width = 360) =>
        new() { Minimum = min, Maximum = max, Origin = origin ?? min, TickStep = tick, SnapStep = snap, Value = value, Width = width };

    private static void Toggle(Sheet s, string label, double top, bool value, Action<bool> changed)
    {
        s.Text(label, top + 16);
        var toggle = Kit.Toggle(value, changed);
        System.Windows.Automation.AutomationProperties.SetName(toggle, label);
        s.Put(toggle, 312, top);
    }

    private static string Seconds(double ms) => (ms / 1000.0).ToString("0.000", Inv) + " s";

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(new string(text.Trim().TakeWhile(c => char.IsDigit(c) || c is '.' or '-' or '+' or ',').ToArray()).Replace(',', '.'),
            NumberStyles.Float, Inv, out value);

    /// <summary>"Expand Settings" bar, or the open "Collapse Settings" block (069 / 066) holding the given content.</summary>
    private static FrameworkElement Expander(bool expanded, Action toggle, Func<Canvas> content)
    {
        if (!expanded)
        {
            var bar = Kit.ChevronBar("Expand Settings", "ui-chevron-right", toggle);
            bar.Margin = new Thickness(20, 0, 20, 0);
            return bar;
        }
        var head = Kit.ChevronBar("Collapse Settings", "ui-chevron-down", toggle);
        head.Background = BlockFill;
        head.MouseLeave += (_, _) => head.Background = BlockFill;
        return new Border
        {
            Margin = new Thickness(20, 0, 20, 0), Background = BlockFill, CornerRadius = new CornerRadius(6),
            Child = Stack(head, content()),
        };
    }

    /// <summary>Block rows: label at +67 (+76 each), slider at +102; optional value box beside the label (EQ: +76 / +116, pitch 90).</summary>
    private static Canvas SliderBlock(IReadOnlyList<(string Label, PanelSlider Slider, TextBox? Box)> items, bool boxes)
    {
        double pitch = boxes ? 90 : 76, labelY = boxes ? 76 : 67, sliderY = boxes ? 116 : 102;
        double height = sliderY + pitch * (items.Count - 1) + 32 - 48;
        var c = new Canvas { Width = 360, Height = height };
        for (int i = 0; i < items.Count; i++)
        {
            var (label, slider, box) = items[i];
            var t = Kit.Text(label);
            var holder = new Grid { Height = 24 };
            holder.Children.Add(t);
            if (slider.Format is { } format)
            {
                // Numeric readout at the right end of the label row, following the slider.
                var readout = Kit.Text(format(slider.Value), 13, Kit.Fg2);
                readout.HorizontalAlignment = HorizontalAlignment.Right;
                holder.Width = 328;
                holder.Children.Add(readout);
                slider.ValueChanged += (_, x) => readout.Text = format(x);
            }
            Canvas.SetLeft(holder, 16);
            Canvas.SetTop(holder, labelY + pitch * i - 48 - 12);
            c.Children.Add(holder);
            if (box != null)
            {
                Canvas.SetLeft(box, 205.5);
                Canvas.SetTop(box, labelY + pitch * i - 48 - 15.75);
                c.Children.Add(box);
            }
            slider.Width = 328;
            Canvas.SetLeft(slider, 16);
            Canvas.SetTop(slider, sliderY + pitch * i - 48 - 12);
            c.Children.Add(slider);
        }
        return c;
    }

    private FrameworkElement PlaybackSettings()
    {
        var p = _settings.Playback;
        var s = new Sheet(HeaderHeight, TallHeight - 10);
        Toggle(s, "Show Subtitle Timeline on Seekbar", 71, p.SubtitleLines, v => { p.SubtitleLines = v; RefreshCues(); });
        Toggle(s, "Show Statistics", 123, p.ShowStatistics, v => { p.ShowStatistics = v; SetStatisticsVisible(v); });
        Toggle(s, "Reverse", 175, Reversing, SetReverse);
        DropRow(s, "Sleep Timer", 226.9, SleepNames, _sleep.Mode == SleepMode.Off ? 0 : _sleepChoice, SetSleepTimer);
        // Show / hide the countdown pill; the timer runs either way.
        bool hidden = p.HideSleepCountdown;
        s.IconAt(hidden ? "ui-eye-off" : "ui-eye", 132, 226.9 + 24, () => SetSleepCountdownHidden(!hidden),
            hidden ? "Show countdown" : "Hide countdown", active: hidden);
        s.Text("Audio Visualizer", 294.9 + 24);
        var vis = Kit.Dropdown(VisualizerNames, Math.Clamp(p.Visualizer, 0, VisualizerNames.Length - 1), i =>
        {
            p.Visualizer = i;
            ApplyVisualizer();
        });
        s.Put(vis, 160, 294.9);

        var slider = Slider(0.25, 2, _player.Rate, 0.25, 0.05);
        TextBox? box = null;
        box = Box(s, "Speed", 368.9, RateText(_player.Rate), v =>
        {
            if (!TryNumber(v, out var r)) return RateText(_player.Rate);
            _player.Rate = (float)Math.Clamp(r, 0.25, 4);
            slider.Value = _player.Rate;
            return RateText(_player.Rate);
        }, 239.9, 140, stroke: false);
        slider.ValueChanged += (_, v) =>
        {
            _player.Rate = (float)Math.Round(v, 2);
            box.Text = RateText(_player.Rate);
        };
        s.Put(slider, 20, 424.8);
        foreach (var v in new[] { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2 })
        {
            double x = 20 + 2 + 4 + (360 - 4 - 8) * (v - 0.25) / 1.75;
            var label = v.ToString("0.##", Inv);
            if (v == 0.25) s.Text(label, 461, 20, 12);
            else if (v == 2) s.Text(label, 461, 300, 12, right: 380);
            else s.Text(label, 461, x - 20, 12, right: x + 20, center: true);
        }
        return s.Canvas;
    }

    private static string RateText(float rate) => rate.ToString("0.##", Inv) + "x";

    private FrameworkElement VideoSettings()
    {
        var v = _settings.Video;
        double up = SystemFeatures.NativeVideo ? 0 : 68;   // without the HDR row the rest moves up
        var a = new Sheet(HeaderHeight, 721.7 - up);
        a.Title("Defaults", 80);
        a.Text("Flip", 124.5);
        var flip = Kit.Segmented(["None", "Horizontal", "Vertical"], v.Flip, i => { v.Flip = i; ApplyVideoView(); });
        ((FrameworkElement)flip).Width = 360;
        a.Put(flip, 20, 152.9);
        // Quarter turns only; any other angle (from settings or older versions) shows with no segment lit.
        a.Text("Rotate", 226.6 + 15.25);
        var rotate = Kit.Segmented(["0°", "90°", "180°", "270°"], v.Rotation % 90 == 0 ? v.Rotation / 90 : -1,
            i => { v.Rotation = i * 90; ApplyVideoView(); }, 38);
        ((FrameworkElement)rotate).Width = 220;
        System.Windows.Automation.AutomationProperties.SetName(rotate, "Rotate");
        a.Put(rotate, 160, 222.6);
        DropRow(a, "Zoom", 285.9, ZoomNames, v.Zoom, i => { v.Zoom = i; ApplyVideoView(); });
        if (up == 0) DropRow(a, "HDR", 353.9, HdrNames, Math.Clamp(v.HdrOutput, 0, HdrNames.Length - 1), SetHdr);
        DropRow(a, "Resolution", 421.8 - up, ResolutionNames, v.Resolution, i => { v.Resolution = i; ScheduleReload(); });
        DropRow(a, "Aspect Ratio", 489.8 - up, RatioNames, v.Aspect, i => { v.Aspect = i; ApplyVideoView(); });
        DropRow(a, "Crop", 557.8 - up, RatioNames, v.Crop, i => { v.Crop = i; ApplyVideoView(); });
        a.Title("Filters", 654 - up);
        a.Text("Essential", 693 - up);
        var reset = Kit.Clickable(Kit.Text("Reset filters", 13, Kit.Fg2), ResetFilters, 4, Kit.RowHover);
        reset.Padding = new Thickness(6, 2, 6, 2);
        a.Put(reset, 270, 681 - up);

        var expander = Expander(_videoExpanded, () => { _videoExpanded = !_videoExpanded; Rebuild(); }, () =>
        {
            // Snap and key steps give round values (hue in degrees, the rest in hundredths); a double-click returns a
            // slider to neutral. Gamma stays above 0 (0 would be read as "neutral" by the renderer).
            PanelSlider S(double min, double max, double val, double tick, double snap, double key, double neutral, string format, Action<double> set)
            {
                var sl = new PanelSlider
                {
                    Minimum = min, Maximum = max, Origin = min, TickStep = tick, SnapStep = snap, KeyStep = key, ResetValue = neutral,
                    Format = x => x.ToString(format, Inv), Value = val, Width = 360,
                };
                sl.ValueChanged += (_, x) => { set(Math.Round(x, 2)); ApplyAdjust(); };
                return sl;
            }
            return SliderBlock(
            [
                ("Hue", S(-180, 180, v.Hue, 0, 1, 1, 0, "0'°'", x => v.Hue = x), null),
                ("Brightness", S(0, 2, v.Brightness, 0, 0.01, 0.01, 1, "0.00", x => v.Brightness = x), null),
                ("Contrast", S(0, 2, v.Contrast, 0, 0.01, 0.01, 1, "0.00", x => v.Contrast = x), null),
                ("Saturation", S(0, 3, v.Saturation, 1, 0.01, 0.01, 1, "0.00", x => v.Saturation = x), null),
                ("Gamma", S(VideoPrefs.MinGamma, 10, v.Gamma, 1, 0.01, 0.05, 1, "0.00", x => v.Gamma = x), null),
                ("Sharpen Sigma", S(0, 1, v.Sharpen, 0.5, 0.01, 0.05, 0, "0.00", x => v.Sharpen = x), null),
                ("Banding Removal Radius", S(0, 28, v.Banding, 4, 1, 1, 0, "0", x => v.Banding = x), null),
                ("Film Grain Variance", S(0, 10, v.FilmGrain, 1, 0.1, 0.5, 0, "0.0", x => v.FilmGrain = x), null),
            ], boxes: false);
        });
        return Stack(a.Canvas, expander, new Border { Height = 20 });
    }

    private FrameworkElement AudioSettings()
    {
        var au = _settings.Audio;
        var a = new Sheet(HeaderHeight, 614.7);
        a.Title("Defaults", 80);
        TrackRow(a, "Audio Track", 100, _player.AudioTracks, _player.AudioTrack, id => _player.AudioTrack = id);
        var lang = Box(a, "Audio Language", 161.7, au.Language, t => { au.Language = t.Trim(); ScheduleReload(); return au.Language; });
        Hint(a, lang, "Any (e.g. en, fr)", 242.6, 161.7);
        // Stereo Mode: dropdown in the value column with the left/right test beside it, like every other row.
        a.Text("Stereo Mode", 206 + 24);
        var test = new Border
        {
            Width = 40, Height = 48, CornerRadius = new CornerRadius(4), Background = Kit.AccentDim, Cursor = Cursors.Hand,
            Child = CenterText("L·R", Kit.AccentKnob), ToolTip = "Test: play left, then right",
        };
        ((TextBlock)((Grid)test.Child).Children[0]).FontSize = 12;
        System.Windows.Automation.AutomationProperties.SetName(test, "Test stereo, left then right");
        test.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            _player.Channel = AudioOutputChannel.Left;
            await Task.Delay(900);
            _player.Channel = AudioOutputChannel.Right;
            await Task.Delay(900);
            ApplyStereo();
        };
        a.Put(test, 340, 206);
        var stereo = Kit.Dropdown(StereoNames, Math.Clamp(au.StereoMode, 0, StereoNames.Length - 1), i => { au.StereoMode = i; ApplyStereo(); }, 174);
        System.Windows.Automation.AutomationProperties.SetName(stereo, "Stereo Mode");
        a.Put(stereo, 160, 206);
        a.Title("Synchronization", 305);
        var delay = Slider(-10_000, 10_000, _player.AudioDelay, 0, 50, 0);
        var delayBox = Box(a, "Audio Track Delay", 338.6, Seconds(_player.AudioDelay), t =>
        {
            if (TryNumber(t, out var sec)) _player.AudioDelay = (long)Math.Round(Math.Clamp(sec, -60, 60) * 1000);
            delay.Value = _player.AudioDelay;
            return Seconds(_player.AudioDelay);
        });
        delay.ValueChanged += (_, ms) => { _player.AudioDelay = (long)ms; delayBox.Text = Seconds(ms); };
        a.Put(delay, 20, 390.8);
        DelayLabels(a, 390.8 + 33);
        a.Title("Filters", 487);
        a.Text("Equalizer", 526);
        var presets = PlayerService.EqualizerPresets;
        var eq = Kit.Dropdown(["None", .. presets], au.Equalizer + 1, i =>
        {
            au.Equalizer = i - 1;
            if (au.Equalizer >= 0) (au.Preamp, au.Bands) = PlayerService.EqualizerValues(au.Equalizer);
            else au.Bands = null;
            ApplyEqualizer();
            if (_audioExpanded) Rebuild();
        }, 360);
        a.Put(eq, 20, 556.8);

        var expander = Expander(_audioExpanded, () => { _audioExpanded = !_audioExpanded; Rebuild(); }, EqualizerBlock);

        var c = new Sheet(0, 70);
        Toggle(c, "2 Pass", 18, au.TwoPass, x => { au.TwoPass = x; AudioEffectsChanged(); });

        // 065 / 067 / 068: each effect is a switch plus its own Expand Settings block.
        FrameworkElement Effect(string name, bool on, Action<bool> set, bool expanded, Action toggle, Func<Canvas> content)
        {
            var row = new Sheet(0, 70);
            Toggle(row, name, 18, on, x => { set(x); AudioEffectsChanged(); });
            return Stack(row.Canvas, Expander(expanded, toggle, content));
        }
        static string F(double v, string unit = "") => v.ToString("0.0", Inv) + unit;
        var compressor = Effect("Compressor", au.Compressor, x => au.Compressor = x, _compressorExpanded,
            () => { _compressorExpanded = !_compressorExpanded; Rebuild(); }, () => EffectBlock(
            [
                ("RMS / Peak", 0, 1, au.RmsPeak, 0, x => F(x), x => au.RmsPeak = x),
                ("Attack", 1.5, 400, au.Attack, 0, x => F(x, " ms"), x => au.Attack = x),
                ("Release", 2, 800, au.Release, 0, x => F(x, " ms"), x => au.Release = x),
                ("Threshold", -30, 0, au.Threshold, 0, x => F(x, " dB"), x => au.Threshold = x),
                ("Ratio", 1, 20, au.Ratio, 0, x => F(x, " : 1"), x => au.Ratio = x),
                ("Knee Radius", 1, 10, au.Knee, 0, x => F(x, " dB"), x => au.Knee = x),
                ("Makeup Gain", 0, 24, au.MakeupGain, 0, x => F(x, " dB"), x => au.MakeupGain = x),
            ], au.Compressor));
        var spatializer = Effect("Spatializer", au.Spatializer, x => au.Spatializer = x, _spatializerExpanded,
            () => { _spatializerExpanded = !_spatializerExpanded; Rebuild(); }, () => EffectBlock(
            [
                ("Size", 0, 11, au.RoomSize, 1, x => F(x), x => au.RoomSize = x),
                ("Width", 0, 10, au.RoomWidth, 1, x => F(x), x => au.RoomWidth = x),
                ("Wet", 0, 10, au.Wet, 1, x => F(x), x => au.Wet = x),
                ("Dry", 0, 10, au.Dry, 1, x => F(x), x => au.Dry = x),
                ("Damp", 0, 10, au.Damp, 1, x => F(x), x => au.Damp = x),
            ], au.Spatializer));
        var widener = Effect("Stereo Widener", au.Widener, x => au.Widener = x, _widenerExpanded,
            () => { _widenerExpanded = !_widenerExpanded; Rebuild(); }, () => EffectBlock(
            [
                ("Delay Time", 1, 100, au.WidenDelay, 0, x => F(x, " ms"), x => au.WidenDelay = x),
                ("Feedback Gain", 0, 0.9, au.Feedback, 0.1, x => F(x, " %"), x => au.Feedback = x),
                ("Crossfeed", 0, 0.8, au.Crossfeed, 0.1, x => F(x, " %"), x => au.Crossfeed = x),
                ("Dry Mix", 0, 1, au.DryMix, 0.1, x => F(x, " %"), x => au.DryMix = x),
            ], au.Widener));
        return Stack(a.Canvas, expander, c.Canvas, compressor, spatializer, widener, new Border { Height = 20 });
    }

    /// <summary>Effect sliders (065 / 067 / 068): label left, live value right, slider below; changes re-open the item in place.</summary>
    private Canvas EffectBlock(IReadOnlyList<(string Label, double Min, double Max, float Value, double Tick, Func<double, string> Format, Action<float> Set)> items,
        bool enabled)
    {
        const double pitch = 76;
        var c = new Canvas { Width = 360, Height = 102 + pitch * (items.Count - 1) + 32 - 48 };
        for (int i = 0; i < items.Count; i++)
        {
            var (label, min, max, value, tick, format, set) = items[i];
            var holder = new Grid { Width = 328, Height = 24 };
            holder.Children.Add(Kit.Text(label));
            var shown = Kit.Text(format(value));
            shown.HorizontalAlignment = HorizontalAlignment.Right;
            holder.Children.Add(shown);
            Canvas.SetLeft(holder, 16);
            Canvas.SetTop(holder, 67 + pitch * i - 48 - 12);
            c.Children.Add(holder);
            var slider = Slider(min, max, value, tick, 0, null, 328);
            slider.ValueChanged += (_, x) =>
            {
                shown.Text = format(x);
                set((float)x);
                if (enabled) AudioEffectsChanged();
            };
            Canvas.SetLeft(slider, 16);
            Canvas.SetTop(slider, 102 + pitch * i - 48 - 12);
            c.Children.Add(slider);
        }
        return c;
    }

    private Canvas EqualizerBlock()
    {
        var au = _settings.Audio;
        var (flatPreamp, flatBands) = PlayerService.EqualizerValues(-1);
        float preamp = au.Bands != null ? au.Preamp : flatPreamp;
        var bands = au.Bands?.ToArray() ?? flatBands;
        var freqs = PlayerService.EqualizerBands;

        void Commit()
        {
            au.Preamp = preamp;
            au.Bands = bands.ToArray();
            ApplyEqualizer();
        }

        static string Db(double v) => v.ToString("0.0", Inv) + " dB";
        (string, PanelSlider, TextBox?) Item(string label, double value, Action<float> set)
        {
            var slider = Slider(-20, 20, value, 0, 0.1);
            TextBox? box = null;
            box = Kit.ValueBox(Db(value), t =>
            {
                if (TryNumber(t, out var x)) { x = Math.Clamp(x, -20, 20); slider.Value = x; set((float)x); Commit(); }
                if (box != null) box.Text = Db(slider.Value);
            }, 136, 31.6);
            slider.ValueChanged += (_, x) => { box.Text = Db(x); set((float)x); Commit(); };
            return (label, slider, box);
        }

        var items = new List<(string, PanelSlider, TextBox?)> { Item("Preamp", preamp, x => preamp = x) };
        for (int i = 0; i < freqs.Count && i < bands.Length; i++)
        {
            int band = i;
            var f = freqs[i];
            var label = f >= 1000 ? (f / 1000).ToString("0.#", Inv) + " KHz" : f.ToString("0", Inv) + " Hz";
            items.Add(Item(label, bands[i], x => bands[band] = x));
        }
        return SliderBlock(items, boxes: true);
    }

    private FrameworkElement SubtitleSettings()
    {
        var su = _settings.Subtitles;
        var a = new Sheet(HeaderHeight, 837);
        a.Title("Defaults", 80);
        TrackRow(a, "Subtitle Track", 100, _player.SubtitleTracks, _player.SubtitleTrack, PickSubtitle);
        var lang = Box(a, "Subtitle Language", 161.6, su.Language, t => { su.Language = t.Trim(); ScheduleReload(); return su.Language; });
        Hint(a, lang, "Any (e.g. en, fr)", 242.6, 161.6);
        a.Title("Synchronization", 240);

        var delay = Slider(-10_000, 10_000, _player.SubtitleDelay, 0, 50, 0);
        var delayBox = Box(a, "Subtitle Track Delay", 272.6, Seconds(_player.SubtitleDelay), t =>
        {
            if (TryNumber(t, out var sec)) _player.SubtitleDelay = (long)Math.Round(Math.Clamp(sec, -600, 600) * 1000);
            delay.Value = _player.SubtitleDelay;
            return Seconds(_player.SubtitleDelay);
        });
        delay.ValueChanged += (_, ms) => { _player.SubtitleDelay = (long)ms; delayBox.Text = Seconds(ms); };
        a.Put(delay, 20, 324.9);
        DelayLabels(a, 324.9 + 33);

        var fps = Slider(1, 10, su.Fps, 0, 0.001);
        var fpsBox = Box(a, "Subtitle Speed", 387.6, su.Fps.ToString("0.000", Inv) + " fps", t =>
        {
            if (TryNumber(t, out var x)) su.Fps = Math.Clamp(x, 1, 10);
            fps.Value = su.Fps;
            return su.Fps.ToString("0.000", Inv) + " fps";
        });
        fps.ValueChanged += (_, x) => { su.Fps = Math.Round(x, 3); fpsBox.Text = su.Fps.ToString("0.000", Inv) + " fps"; };
        a.Put(fps, 20, 439.8);

        var dur = Slider(0, 20, su.DurationFactor, 0, 0.001);
        var durBox = Box(a, "Subtitle Duration Factor", 477.5, su.DurationFactor.ToString("0.000", Inv), t =>
        {
            if (TryNumber(t, out var x)) su.DurationFactor = Math.Clamp(x, 0, 20);
            dur.Value = su.DurationFactor;
            return su.DurationFactor.ToString("0.000", Inv);
        });
        dur.ValueChanged += (_, x) => { su.DurationFactor = Math.Round(x, 3); durBox.Text = su.DurationFactor.ToString("0.000", Inv); };
        a.Put(dur, 20, 529.8);

        a.Title("Appearance", 599);
        Toggle(a, "Embedded Sub Format", 628.7, su.EmbeddedFormat, x => { su.EmbeddedFormat = x; ScheduleReload(); });
        Box(a, "Subtitle Font", 680.5, su.Font, t =>
        {
            if (!string.IsNullOrWhiteSpace(t)) su.Font = t.Trim();
            ScheduleReload();
            return su.Font;
        });
        a.Text("Text Color", 733.4 + 15.25);
        a.Put(Kit.ColorBox(su.TextColor, h => { su.TextColor = h; ScheduleReload(); }), 242.6, 733.4);
        a.Text("Outline Color", 786.4 + 15.25);
        a.Put(Kit.ColorBox(su.OutlineColor, h => { su.OutlineColor = h; ScheduleReload(); }), 242.6, 786.4);
        return a.Canvas;
    }

    private static void DelayLabels(Sheet s, double cy)
    {
        s.Text("-10 s", cy, 20, 12);
        s.Text("0 s", cy, 170, 12, right: 230, center: true);
        s.Text("+10 s", cy, 300, 12, right: 380);
    }

    private static Grid CenterText(string text, Brush fg)
    {
        var t = Kit.Text(text, 14, fg);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return new Grid { Children = { t } };
    }

    /// <summary>Footer of the Video / Audio / Subtitles tabs: "Default Preset" bar (092) and "Open Advanced Settings".</summary>
    private FrameworkElement PresetFooter(string key)
    {
        var s = new Sheet(FooterTop, TallHeight);
        var name = _settings.ActivePresets.TryGetValue(key, out var n) ? n : DefaultPreset;
        Border? bar = null;
        bar = Kit.ChevronBar(name, "ui-chevron-up", () => ShowPresetMenu(key, bar!), 42, Kit.Fg2);
        bar.Width = 360;
        s.Put(bar, 20, 841.7);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var gear = Kit.Icon("menu-settings", 20);
        gear.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(gear);
        row.Children.Add(Kit.Text("Open Advanced Settings", 14, Kit.Fg2));
        var link = Kit.Clickable(row, ShowAdvancedSettings);
        link.Padding = new Thickness(6, 3, 8, 3);
        var holder = new Grid { Width = 400 };
        link.HorizontalAlignment = HorizontalAlignment.Center;
        holder.Children.Add(link);
        s.Put(holder, 0, 909 - 15);
        return s.Canvas;
    }

    private void ShowPresetMenu(string key, FrameworkElement anchor)
    {
        if (!_settings.Presets.TryGetValue(key, out var saved)) _settings.Presets[key] = saved = new Dictionary<string, string>();
        var active = _settings.ActivePresets.TryGetValue(key, out var n) ? n : DefaultPreset;
        var names = saved.Keys.ToList();
        var options = new List<(string, bool)> { ("New Preset", false) };
        var glyphs = new List<string?> { "ui-add" };
        foreach (var name in names)
        {
            options.Add((name, name == active));
            glyphs.Add("more");
        }
        options.Add((DefaultPreset, active == DefaultPreset));
        glyphs.Add(null);

        Kit.TogglePopup(anchor, () => PresetList(key, anchor, saved, names, options, glyphs));
    }

    private Popup PresetList(string key, FrameworkElement anchor, Dictionary<string, string> saved,
        List<string> names, List<(string, bool)> options, List<string?> glyphs)
    {
        var list = Kit.OptionList(options, anchor.ActualWidth, i =>
        {
            if (i == 0)
            {
                int k = 1;
                while (saved.ContainsKey($"Custom Preset {k:00}")) k++;
                var name = $"Custom Preset {k:00}";
                saved[name] = SerializePrefs(key);
                _settings.ActivePresets[key] = name;
            }
            else if (i <= names.Count)
            {
                DeserializePrefs(key, saved[names[i - 1]]);
                _settings.ActivePresets[key] = names[i - 1];
            }
            else
            {
                DeserializePrefs(key, null);
                _settings.ActivePresets.Remove(key);
            }
            Rebuild();
        }, glyphs, 39);
        list.PlacementTarget = anchor;
        list.Placement = PlacementMode.Top;
        list.HorizontalOffset = -16;
        list.VerticalOffset = -19;
        return list;
    }

    private string SerializePrefs(string key) => key switch
    {
        "Video" => JsonSerializer.Serialize(_settings.Video),
        "Audio" => JsonSerializer.Serialize(_settings.Audio),
        _ => JsonSerializer.Serialize(_settings.Subtitles),
    };

    private void DeserializePrefs(string key, string? json)
    {
        switch (key)
        {
            case "Video":
                _settings.Video = json == null ? new VideoPrefs() : JsonSerializer.Deserialize<VideoPrefs>(json) ?? new VideoPrefs();
                _settings.Video.Normalize();
                ApplyVideoView();
                ApplyAdjust();
                break;
            case "Audio":
                _settings.Audio = json == null ? new AudioPrefs() : JsonSerializer.Deserialize<AudioPrefs>(json) ?? new AudioPrefs();
                ApplyStereo();
                ApplyEqualizer();
                ApplyAudioChain();
                break;
            default:
                _settings.Subtitles = json == null ? new SubtitlePrefs() : JsonSerializer.Deserialize<SubtitlePrefs>(json) ?? new SubtitlePrefs();
                break;
        }
        ScheduleReload();
    }

    private void ShowAdvancedSettings()
    {
        ClosePanel();
        ShowSettings();
    }

    // ---------------------------------------------------------------- applying settings

    private void SetHdr(int mode)
    {
        _settings.Video.HdrOutput = mode;
        ApplyVideoView();
        // Only the GPU output knows HDR, and it takes its mode when it is made.
        if (_player.NativeOutput) ScheduleReload();
    }

    private void ApplyVideoView()
    {
        var v = _settings.Video;
        _player.HdrMode = HdrModes[Math.Clamp(v.HdrOutput, 0, HdrModes.Length - 1)];
        Video.FlipHorizontal = v.Flip == 1;
        Video.FlipVertical = v.Flip == 2;
        Video.Rotation = v.Rotation;
        Video.Zoom = ZoomValues[Math.Clamp(v.Zoom, 0, ZoomValues.Length - 1)];
        Video.AspectRatio = RatioValues[Math.Clamp(v.Aspect, 0, RatioValues.Length - 1)];
        Video.CropRatio = RatioValues[Math.Clamp(v.Crop, 0, RatioValues.Length - 1)];
        SyncVideoRoute();
    }

    private void ApplyAdjust()
    {
        var v = _settings.Video;
        _player.SetAdjust((float)v.Hue, (float)v.Brightness, (float)v.Contrast, (float)v.Saturation, (float)v.Gamma);
        _player.SetEffects(v.Sharpen, v.Banding, v.FilmGrain);
        SyncVideoRoute();
        SyncSettingsWindow(SettingsSync.Picture);
    }

    /// <summary>Every filter back to neutral: colour (hue, brightness, contrast, saturation, gamma) and the effects.</summary>
    private void ResetFilterValues()
    {
        var v = _settings.Video;
        v.Hue = 0;
        v.Brightness = 1;
        v.Contrast = 1;
        v.Saturation = 1;
        v.Gamma = 1;
        v.Sharpen = 0;
        v.Banding = 0;
        v.FilmGrain = 0;
    }

    /// <summary>"Reset filters" (panel): all eight values — colour and effects — back to neutral, in both UIs.</summary>
    private void ResetFilters()
    {
        ResetFilterValues();
        ApplyAdjust();
        if (_panel != PanelKind.None) BuildPanel(keepScroll: true);
    }

    /// <summary>
    /// The panel's stereo mode. Left at Stereo, Settings decides: Speaker setup Mono forces mono; otherwise Spatial audio
    /// forces stereo output: Binaural / Ambisonics as libVLC's Headphones mode (6), which renders surround and ambisonic
    /// sources through its HRTF binauralizer, Headphone virtualization as plain stereo (1) for the headphone filter to
    /// place the source's channels itself (both at once processed surround twice); otherwise Speaker setup Stereo folds
    /// surround down.
    /// </summary>
    private void ApplyStereo()
    {
        int mode = StereoValues[Math.Clamp(_settings.Audio.StereoMode, 0, StereoValues.Length - 1)];
        if (mode == 0)
            mode = G.Get("audio.speakers") == "Mono" ? 7
                : G.Bool("audio.spatial") ? (G.Get("audio.spatialmode").Contains("Headphone", StringComparison.OrdinalIgnoreCase) ? 1 : 6)
                : G.Get("audio.speakers") == "Stereo" ? 1 : 0;
        _player.StereoMode = mode;
    }

    private void ApplyEqualizer()
    {
        var a = _settings.Audio;
        if (a.Equalizer < 0 && a.Bands == null) _player.SetEqualizer(-1);
        else _player.SetEqualizer(a.Equalizer, a.Bands != null ? a.Preamp : null, a.Bands);
        SyncSettingsWindow(SettingsSync.Audio);
    }

    /// <summary>An audio effect switch or parameter changed (panel or test script): applied live, no reopen.</summary>
    private void AudioEffectsChanged()
    {
        SyncSettingsWindow();
        ApplyAudioChain();
    }

    private void ScheduleReload()
    {
        SyncSettingsWindow();
        UpdateMediaOptions();
        if (_player.Current == null) return;
        _reloadTimer.Stop();
        _reloadTimer.Start();
    }

    /// <summary>Settings libVLC only reads when an item opens: video filters, preferred resolution, languages, subtitle text style.</summary>
    private void UpdateMediaOptions()
    {
        var v = _settings.Video;
        var su = _settings.Subtitles;
        var o = _player.MediaOptions;
        o.Clear();
        int res = ResolutionValues[Math.Clamp(v.Resolution, 0, ResolutionValues.Length - 1)];
        if (res > 0) o.Add(":preferred-resolution=" + res.ToString(Inv));
        if (!string.IsNullOrWhiteSpace(_settings.Audio.Language)) o.Add(":audio-language=" + _settings.Audio.Language);
        if (!string.IsNullOrWhiteSpace(su.Language)) o.Add(":sub-language=" + su.Language);
        if (!string.IsNullOrWhiteSpace(su.Font)) o.Add(":freetype-font=" + su.Font);
        if (TryColor(su.TextColor, out var text)) o.Add(":freetype-color=" + text.ToString(Inv));
        if (TryColor(su.OutlineColor, out var outline)) o.Add(":freetype-outline-color=" + outline.ToString(Inv));
        if (!su.EmbeddedFormat) o.Add(":no-ssa-legacy");
        AddGeneralOptions(o);
    }

    private static bool TryColor(string hex, out int value)
    {
        value = 0;
        return hex.Length == 7 && hex[0] == '#' && int.TryParse(hex[1..], NumberStyles.HexNumber, Inv, out value);
    }

    // ---------------------------------------------------------------- playlist panel

    private static string Clock(long ms, bool millis = false)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        var s = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        return millis ? s + $":{t.Milliseconds:000}" : s;
    }

    private static string ShortDuration(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>
    /// Media in the playing file's folder that is not queued yet, offered while the queue is short (opening one file
    /// from Explorer). Empty for links, long queues, or a folder that is already all there.
    /// </summary>
    private List<string> RestOfFolder(IReadOnlyList<string> q)
    {
        if (q.Count > 3 || _player.Current is not { } cur || IsUrl(cur) || System.IO.Path.GetDirectoryName(cur) is not { } dir) return [];
        try
        {
            var queued = new HashSet<string>(q, StringComparer.OrdinalIgnoreCase);
            return Directory.EnumerateFiles(dir).Where(f => MediaFormats.IsMedia(f) && !queued.Contains(f))
                .OrderBy(f => System.IO.Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).Take(500).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private FrameworkElement QueueBody()
    {
        var q = _player.Queue;
        long total = 0;
        var durations = q.Select(p => _player.DurationOf(p)).ToList();
        foreach (var d in durations) total += d ?? 0;
        var tt = TimeSpan.FromMilliseconds(total);
        var summary = $"{q.Count} item{(q.Count == 1 ? "" : "s")}" +
                      (total > 0 ? " · " + (tt.TotalHours >= 1 ? $"{(int)tt.TotalHours} h {tt.Minutes} min"
                                          : tt.TotalMinutes >= 1 ? $"{(int)Math.Round(tt.TotalMinutes)} min" : $"{tt.Seconds} s") : "");

        const double firstRow = 137, pitch = 52;
        var rest = RestOfFolder(q);
        var s = new Sheet(HeaderHeight, Math.Max(TallHeight - 10, firstRow + pitch * q.Count + (rest.Count > 0 ? 60 : 0)));
        s.Text(summary, 83, 28);
        s.IconAt("ui-sort", 207, 83, () => { _sortDescending = !_sortDescending; _player.Sort(_sortDescending); },
            _sortDescending ? "Sort A → Z" : "Sort Z → A");
        s.IconAt(RepeatGlyph, 246, 83, CycleRepeat, RepeatTip, _player.Loop || _player.RepeatOne);
        s.IconAt(ShuffleGlyph, 286, 83, ToggleShuffle, ShuffleTip, _player.ShuffleMode);
        s.IconAt("ui-remove", 325, 83, () =>
        {
            if (_selectedQueueRow < 0 || _selectedQueueRow >= _player.Queue.Count) return;
            _player.RemoveAt(_selectedQueueRow);
            _selectedQueueRow = Math.Min(_selectedQueueRow, _player.Queue.Count - 1);
            Rebuild();
        }, "Remove selected");
        s.IconAt("ui-add", 360, 83, AddToQueue, "Add files");

        var names = new List<TextBlock>(q.Count);
        var shades = new List<Border>(q.Count);
        for (int i = 0; i < q.Count; i++)
        {
            double cy = firstRow + pitch * i;
            if (i == _selectedQueueRow)
                s.Put(new Border { Width = 376, Height = 50, CornerRadius = new CornerRadius(6), Background = Kit.RowHover }, 12, cy - 25);
            var move = Kit.Icon("ui-move");
            move.IsHitTestVisible = false;
            s.Put(move, 20, cy - 12);
            // A frame of each item; the one playing keeps its play shade on, so it reads without relying on colour.
            bool playing = i == _player.Index;
            FrameworkElement thumb;
            Border shade;
            if (IsUrl(q[i]))
            {
                shade = new Border { CornerRadius = new CornerRadius(5), Background = ShadeFill, Opacity = playing ? 1 : 0,
                    Child = Kit.Icon("ui-play-active", 18) };
                thumb = new Grid { Width = 64, Height = 36, Children =
                {
                    new Border { CornerRadius = new CornerRadius(5), Background = ThumbFill, Child = Kit.Icon("ui-streaming", 18) }, shade,
                } };
            }
            else (thumb, shade) = Thumbnail(q[i], 64, 36, 5, playing, false, 128);
            thumb.IsHitTestVisible = false;
            s.Put(thumb, 48, cy - 18);
            shades.Add(shade);
            var name = s.Text(PlayerService.DisplayName(q[i]), cy, 126, 14, playing ? Kit.Accent : Kit.Fg1);
            name.MaxWidth = 186;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            if (playing) name.FontWeight = FontWeights.SemiBold;
            names.Add(name);
            if (durations[i] is long d) s.Text(ShortDuration(d), cy, 300, 13, Kit.Fg3, right: 376);
        }
        if (rest.Count > 0)
        {
            // A short queue opened from one file: offer the rest of its folder in one go.
            var add = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var plus = Kit.Icon("ui-add", 20);
            plus.Margin = new Thickness(0, 0, 10, 0);
            add.Children.Add(plus);
            add.Children.Add(Kit.Text("Add the rest of this folder", 14, Kit.Accent, FontWeights.SemiBold));
            var count = Kit.Text($"{rest.Count} item{(rest.Count == 1 ? "" : "s")}", 13, Kit.Fg3);
            count.Margin = new Thickness(10, 1, 0, 0);
            add.Children.Add(count);
            var folder = Kit.Clickable(new Border { Padding = new Thickness(14, 0, 14, 0), Height = 44, Child = add }, () =>
            {
                _player.Enqueue(rest);
                ShowOsd($"Added {rest.Count} item{(rest.Count == 1 ? "" : "s")} to the queue");
                RefreshPanelSoon();
            }, 8);
            var wash = new Border { Width = 376, CornerRadius = new CornerRadius(8), Background = Kit.AccentWash, Child = folder };
            s.Put(wash, 12, firstRow + pitch * q.Count - pitch / 2 + 10);
        }
        _queueNames = names;
        _queueShades = shades;
        _queueNoDuration = durations.Select(d => d == null).ToArray();

        // Click plays (and selects), dragging a row reorders the queue.
        var canvas = s.Canvas;
        int dragFrom = -1;
        Point start = default;
        var marker = new Border { Width = 360, Height = 2, Background = Kit.Accent, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        canvas.Children.Add(marker);
        Canvas.SetLeft(marker, 20);
        int RowAt(double y) => (int)Math.Floor((y + HeaderHeight - (firstRow - pitch / 2)) / pitch);
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            var p = e.GetPosition(canvas);
            int row = RowAt(p.Y);
            if (row < 0 || row >= _player.Queue.Count) return;
            dragFrom = row;
            start = p;
            _selectedQueueRow = row;
            e.Handled = true;
        };
        canvas.MouseMove += (_, e) =>
        {
            if (dragFrom < 0 || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(canvas);
            if (!_queueDragging && Math.Abs(p.Y - start.Y) < 5) return;
            if (!_queueDragging)
            {
                _queueDragging = true;
                canvas.CaptureMouse();
                marker.Visibility = Visibility.Visible;
            }
            int target = Math.Clamp((int)Math.Round((p.Y + HeaderHeight - (firstRow - pitch / 2)) / pitch), 0, _player.Queue.Count);
            Canvas.SetTop(marker, firstRow - pitch / 2 + pitch * target - HeaderHeight - 1);
        };
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (dragFrom < 0) return;
            var p = e.GetPosition(canvas);
            int from = dragFrom;
            dragFrom = -1;
            if (_queueDragging)
            {
                _queueDragging = false;
                canvas.ReleaseMouseCapture();
                int target = Math.Clamp((int)Math.Round((p.Y + HeaderHeight - (firstRow - pitch / 2)) / pitch), 0, _player.Queue.Count);
                int to = target > from ? target - 1 : target;
                if (to != from)
                {
                    _selectedQueueRow = to;
                    _player.Move(from, to);
                }
            }
            // A click, not a drag: play that row (the one already playing carries on).
            else if (from != _player.Index && from < _player.Queue.Count) _player.PlayAt(from);
            RefreshPanelSoon();
            e.Handled = true;
        };

        // Files dragged in from the library or Explorer are inserted where the marker shows.
        int DropIndex(DragEventArgs e) =>
            Math.Clamp((int)Math.Round((e.GetPosition(canvas).Y + HeaderHeight - (firstRow - pitch / 2)) / pitch), 0, _player.Queue.Count);
        canvas.AllowDrop = true;
        canvas.DragOver += (_, e) =>
        {
            e.Handled = true;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.None; return; }
            e.Effects = DragDropEffects.Copy;
            marker.Visibility = Visibility.Visible;
            Canvas.SetTop(marker, firstRow - pitch / 2 + pitch * DropIndex(e) - HeaderHeight - 1);
        };
        canvas.DragLeave += (_, _) => marker.Visibility = Visibility.Collapsed;
        canvas.Drop += (_, e) =>
        {
            e.Handled = true;
            marker.Visibility = Visibility.Collapsed;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _player.Insert(DropIndex(e), files);
        };
        return canvas;
    }

    private void AddToQueue()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = MediaFormats.OpenFileFilter, Title = "Add to Queue", ClientGuid = PickerMemory.Media };
        if (dlg.ShowDialog(this) == true) _player.Enqueue(dlg.FileNames);
        Activate();
    }

    private List<Bookmark> CurrentBookmarks()
    {
        var cur = _player.Current;
        if (cur == null) return [];
        if (!_settings.Bookmarks.TryGetValue(cur, out var list)) _settings.Bookmarks[cur] = list = [];
        return list;
    }

    private void AddBookmark()
    {
        Usage.Count("bookmark");
        if (_player.Current == null) return;
        var list = CurrentBookmarks();
        int k = list.Count + 1;
        while (list.Any(b => b.Name == $"Bookmark {k}")) k++;
        list.Add(new Bookmark { Name = $"Bookmark {k}", Time = Math.Max(0, _player.Time) });
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        ShowOsd($"Bookmark {k} added at {Clock(_player.Time)}");
        if (_panel == PanelKind.Playlist && _playlistTab == 1) Rebuild();
    }

    private FrameworkElement BookmarksBody()
    {
        var list = CurrentBookmarks();
        const double firstRow = 129, pitch = 43;
        var s = new Sheet(HeaderHeight, Math.Max(TallHeight - 10, firstRow + pitch * list.Count));
        s.Text($"{list.Count} Bookmark{(list.Count == 1 ? "" : "s")}", 83, 28);
        s.IconAt("ui-remove", 325, 83, () =>
        {
            var l = CurrentBookmarks();
            if (_selectedBookmark < 0 || _selectedBookmark >= l.Count) return;
            l.RemoveAt(_selectedBookmark);
            _selectedBookmark = Math.Min(_selectedBookmark, l.Count - 1);
            Rebuild();
        }, "Remove selected bookmark");
        s.IconAt("ui-add", 360, 83, AddBookmark, "Add bookmark (Ctrl + B)");
        if (_player.Current == null) s.Text("Open a file to add bookmarks", firstRow, 20, 14, Kit.Fg3);

        for (int i = 0; i < list.Count; i++)
        {
            int index = i;
            var b = list[i];
            double cy = firstRow + pitch * i;
            var row = new Grid { Width = 376, Height = 43, Background = Brushes.Transparent };
            var holder = Kit.Clickable(row, null);
            holder.Background = i == _selectedBookmark ? Kit.RowHover : Brushes.Transparent;
            holder.Cursor = Cursors.Hand;
            holder.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (e.ClickCount == 2)
                {
                    _renamingBookmark = index;
                    Rebuild();
                    return;
                }
                _selectedBookmark = index;
                _player.SeekTo(b.Time);
                Rebuild();
            };
            s.Put(holder, 12, cy - 21.5);
            if (i == _renamingBookmark)
            {
                var box = Kit.ValueBox(b.Name, t =>
                {
                    if (!string.IsNullOrWhiteSpace(t)) b.Name = t.Trim();
                    _renamingBookmark = -1;
                    Dispatcher.BeginInvoke(Rebuild);
                }, 220, 30.5);
                s.Put(box, 12, cy - 15.25);
                Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Input);
            }
            else
            {
                var name = s.Text(b.Name, cy, 20, 14, Kit.Fg1);
                name.IsHitTestVisible = false;
                name.MaxWidth = 230;
            }
            var time = s.Text(Clock(b.Time, millis: true), cy, 250, 14, Kit.Fg3, right: 368);
            time.IsHitTestVisible = false;
        }
        return s.Canvas;
    }

    private FrameworkElement ChaptersBody()
    {
        var chapters = _player.Chapters;
        const double firstRow = 85, pitch = 43;
        var s = new Sheet(HeaderHeight, Math.Max(TallHeight - 10, firstRow + pitch * chapters.Count));
        if (chapters.Count == 0) s.Text(_player.Current == null ? "Nothing playing" : "This media has no chapters", firstRow, 28, 14, Kit.Fg3);
        int currentChapter = _player.Chapter;
        for (int i = 0; i < chapters.Count; i++)
        {
            var (name, time) = chapters[i];
            double cy = firstRow + pitch * i;
            long t = time;
            var row = Kit.Clickable(new Grid { Width = 376, Height = 43 }, () => _player.SeekTo(t));
            if (i == currentChapter)
            {
                row.Background = Kit.RowHover;
                row.MouseLeave += (_, _) => row.Background = Kit.RowHover;
            }
            s.Put(row, 12, cy - 21.5);
            s.Text((i + 1).ToString(Inv), cy, 28, 14, Kit.Accent).IsHitTestVisible = false;
            var label = s.Text(name, cy, 67, 14, Kit.Fg1);
            label.IsHitTestVisible = false;
            label.MaxWidth = 220;
            s.Text(Clock(t), cy, 280, 14, Kit.Fg3, right: 368).IsHitTestVisible = false;
        }
        return s.Canvas;
    }
}
