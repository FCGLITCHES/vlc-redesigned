using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// The media library of Figma frames 002 (docked sidebar), 003 (full window) and 074–080 (sidebar, sorting, context menus,
/// view options): home, videos, music, network, playlists and recent, with navigation history, sort / view / search, context
/// menus and drag &amp; drop into the queue or onto the video.
/// </summary>
public partial class MainWindow
{
    private enum LibMode { Closed, Docked, Full }

    private sealed record LibLoc(string Kind, string? Arg = null);

    private enum EntryKind { Action, Header, Container, File, Stream, Note }

    private sealed class LibEntry
    {
        public EntryKind Kind { get; init; }
        public string Name { get; init; } = "";
        public string Glyph { get; init; } = "ui-file";
        /// <summary>File path or stream URL (files / streams), folder path (folder containers).</summary>
        public string? Path { get; init; }
        public LibLoc? Target { get; init; }
        public Action? Run { get; init; }
        public string? Secondary { get; init; }
    }

    private const string DragMarker = "VlcRedesignLibrary";
    private const double DockWidth = 427;
    private static readonly Brush DockPanelFill = Kit.Frozen("#0F0F0F");
    private static readonly Brush FullFill = Kit.Frozen("#0E0E0E");
    private static readonly Brush CrumbLast = Kit.Frozen("#B4B4B4");
    private static readonly Brush SearchFill = Kit.Frozen("#131313");
    private static readonly Brush ThumbFill = Kit.Frozen("#1B1B1B");
    private static readonly Brush ShadeFill = Kit.Frozen("#99000000");
    private static readonly HttpClient Http = CreateHttp();
    private static readonly StringComparer Ignore = StringComparer.OrdinalIgnoreCase;

    private static readonly (string Key, string Name)[] SortOptions =
    [
        ("unwatched", "Unwatched First"), ("watched", "Watched First"), ("newest", "Newest First"), ("oldest", "Oldest First"),
        ("title-az", "Title A-Z"), ("title-za", "Title Z-A"), ("artist-az", "Artist A-Z"), ("artist-za", "Artist Z-A"),
        ("album-az", "Album A-Z"), ("album-za", "Album Z-A"), ("track-asc", "Track Number Ascending"),
        ("track-desc", "Track Number Descending"), ("uri-asc", "URI Ascending"), ("uri-desc", "URI Descending"),
        ("disc-asc", "Disc Number Ascending"), ("disc-desc", "Disc Number Descending"),
    ];

    private static readonly (string Key, string Glyph, string Label)[] RailSections =
    [
        ("home", "ui-home", "Home"), ("videos", "ui-videos", "Videos"), ("music", "ui-songs", "Music"),
        ("network", "ui-streaming", "Network"), ("tv", "ui-tv", "Live TV"), ("playlists", "ui-playlist-rail", "Playlists"), ("recent", "ui-recent", "Recent"),
        ("add", "ui-add", "Add item"),
    ];

    private static readonly string[] DefaultRadio =
    [
        "radio|SomaFM Groove Salad|https://ice1.somafm.com/groovesalad-128-mp3",
        "radio|SomaFM Drone Zone|https://ice1.somafm.com/dronezone-128-mp3",
        "radio|SomaFM Lush|https://ice1.somafm.com/lush-128-mp3",
        "radio|SomaFM Deep Space One|https://ice1.somafm.com/deepspaceone-128-mp3",
    ];

    private LibMode _libMode, _libModeSuspended;
    private LibLoc _libLoc = new("home");
    private readonly Stack<LibLoc> _libBack = new(), _libForward = new();
    private Grid _libDock = null!, _libFull = null!;
    private ContentControl? _libListHost;
    private ScrollViewer? _libScroll;
    private TextBlock? _libCount;
    private string _libSearch = "";
    private bool _libSearchOpen, _libRenderQueued;
    // The item rows on show by path, so a new "playing" item or a watched mark restyles a row or two instead of
    // rebuilding the whole list (82 rows took ~45 ms of UI time on every track change).
    private readonly Dictionary<string, (Border Row, LibEntry Entry, IReadOnlyList<string> Playable, bool Docked)> _libRows =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _libRowsOnly;
    private string? _libShownCurrent;
    private Border? _libSelectedRow;
    private string? _libSelectedPath;
    private List<string>? _musicFiles;
    private bool _musicScanning;
    private readonly Dictionary<string, List<(string Title, string Url)>> _podcastItems = new(Ignore);
    private readonly HashSet<string> _podcastLoading = new(Ignore);

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VLC/3.0 LibVLC/3.0");
        return http;
    }

    // ---------------------------------------------------------------- setup & modes

    private void InitLibrary()
    {
        var lib = _settings.Library;
        if (!lib.Initialized)
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (Directory.Exists(videos) && !lib.VideoFolders.Contains(videos, Ignore)) lib.VideoFolders.Add(videos);
            if (Directory.Exists(music) && !lib.MusicFolders.Contains(music, Ignore)) lib.MusicFolders.Add(music);
            foreach (var r in DefaultRadio)
                if (!lib.Streams.Contains(r, Ignore)) lib.Streams.Add(r);
            lib.Initialized = true;
        }

        _libDock = new Grid { Width = DockWidth, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetName(_libDock, "LibraryDock");
        Grid.SetRow(_libDock, 1);
        Panel.SetZIndex(_libDock, 4);
        Root.Children.Add(_libDock);

        _libFull = new Grid { Background = FullFill, Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetName(_libFull, "LibraryFull");
        Grid.SetRow(_libFull, 1);
        Grid.SetRowSpan(_libFull, 2);
        Panel.SetZIndex(_libFull, 20);
        Root.Children.Add(_libFull);

        foreach (var host in new[] { _libDock, _libFull })
        {
            host.AllowDrop = true;
            host.DragOver += LibDragOver;
            host.Drop += LibDrop;
        }

        InitMiniCard();

        _player.Attachments = path =>
        {
            var extra = new List<(bool, string)>();
            if (_settings.ExtraSubtitles.TryGetValue(path, out var subs)) extra.AddRange(subs.Select(s => (false, s)));
            if (_settings.ExtraAudio.TryGetValue(path, out var auds)) extra.AddRange(auds.Select(a => (true, a)));
            return extra;
        };
        _player.CurrentChanged += (_, _) => { if (_libMode != LibMode.Closed) HighlightPlayingSoon(); };
        _player.StateChanged += (_, s) =>
        {
            if (s == PlaybackState.Ended && _player.Current is { } done) MarkWatched(done, true);
        };
        _player.TimeChanged += (_, t) =>
        {
            if (_length > 60_000 && t > _length * 0.9 && _player.Current is { } p && !_settings.Library.Watched.Contains(p, Ignore))
                MarkWatched(p, true);
        };
        MediaTags.Changed += (_, _) =>
        {
            if (_libMode != LibMode.Closed && LibUsesTags()) RenderLibrarySoon();
            UpdateMiniCard();
        };

        if (lib.Open) SetLibraryMode(LibMode.Docked);
    }

    private void SidebarButton_Click(object sender, RoutedEventArgs e) => ToggleLibrary();

    private void ToggleLibrary() => SetLibraryMode(_libMode == LibMode.Docked ? LibMode.Closed : LibMode.Docked);

    private void SetLibraryMode(LibMode mode, bool persist = true)
    {
        // "Use the media library" off: the library stays shut (what was open comes back when it is turned on again).
        if (mode != LibMode.Closed && !G.Bool("library.medialib"))
        {
            if (persist && IsLoaded) ShowOsd("The media library is turned off in Settings");
            mode = LibMode.Closed;
            persist = false;
        }
        if (mode != LibMode.Closed)
        {
            if (_pip) ExitPip();
            if (_fullscreen) ToggleFullscreen();
            if (_uiHidden) ToggleHideUi();
        }
        bool wasFull = _libMode == LibMode.Full;
        _libMode = mode;
        if (persist && mode != LibMode.Full) _settings.Library.Open = mode == LibMode.Docked;
        _libDock.Visibility = mode == LibMode.Docked ? Visibility.Visible : Visibility.Collapsed;
        _libFull.Visibility = mode == LibMode.Full ? Visibility.Visible : Visibility.Collapsed;
        bool full = mode == LibMode.Full;
        SidebarButton.Visibility = TopDivider.Visibility = full || !G.Bool("library.medialib") ? Visibility.Collapsed : Visibility.Visible;
        FolderButton.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
        if (SidebarButton.Content is SvgIcon g) g.Glyph = mode == LibMode.Docked ? "sidebar-active" : "sidebar";
        _libSearchOpen = false;
        _libSearch = "";
        if (full != wasFull) ClosePanel();
        PlaceVideo();
        PlacePanelHost();
        UpdateMiniCard();
        RenderLibrary();
    }

    /// <summary>Hides the library while fullscreen / UI-hidden / pip take over, and brings it back afterwards.</summary>
    private void SuspendLibrary()
    {
        _libModeSuspended = _libMode;
        if (_libMode != LibMode.Closed) SetLibraryMode(LibMode.Closed, persist: false);
    }

    private void ResumeLibrary()
    {
        var mode = _libModeSuspended;
        _libModeSuspended = LibMode.Closed;
        if (mode != LibMode.Closed && _libMode == LibMode.Closed) SetLibraryMode(mode, persist: false);
    }

    private bool MiniVideo => (_libMode == LibMode.Full || _pip) && !_fullscreen;

    /// <summary>Puts the video where the current mode wants it: framed in the player, edge to edge, or in the mini card.</summary>
    private void PlaceVideo()
    {
        if (MiniVideo)
        {
            Grid.SetRow(Video, 1);
            Grid.SetRowSpan(Video, 2);
            Video.HorizontalAlignment = HorizontalAlignment.Right;
            Video.VerticalAlignment = VerticalAlignment.Bottom;
            Video.Width = 372.5;
            Video.Height = 208.5;
            Video.Margin = new Thickness(0, 0, 15, 127.5);
            Video.CornerRadius = 6;
            Panel.SetZIndex(Video, 22);
            return;
        }
        bool edge = VideoEdgeToEdge;
        // Without window decorations the top bar is gone and the picture starts at the top of the window.
        bool noTop = !edge && !TopBarWanted;
        Video.HorizontalAlignment = HorizontalAlignment.Stretch;
        Video.VerticalAlignment = VerticalAlignment.Stretch;
        Video.Width = double.NaN;
        Video.Height = double.NaN;
        Panel.SetZIndex(Video, 0);
        Grid.SetRow(Video, edge || noTop ? 0 : 1);
        Grid.SetRowSpan(Video, edge ? 3 : noTop ? 2 : 1);
        Video.CornerRadius = edge ? 0 : 9;
        Video.Visibility = Visibility.Visible;
        UpdateVideoMargin();
        SyncChrome();
    }

    /// <summary>Fullscreen, Hide UI, and windowed auto-hide "Always" put the picture under the bars, edge to edge.</summary>
    private bool VideoEdgeToEdge => _fullscreen || _uiHidden || OverlayChrome;

    private void UpdateVideoMargin()
    {
        if (MiniVideo) return;
        bool docked = _libMode == LibMode.Docked;
        // The docked library is a column, not an overlay: the picture always starts at its right edge, even edge to edge.
        Video.Margin = VideoEdgeToEdge
            ? new Thickness(docked ? DockWidth : 0, 0, 0, 0)
            : new Thickness(docked ? DockWidth : 10, TopBarWanted ? 0 : 10, 10, 0);
        PlaceTvBanner();
        if (_lyricsView != null) _lyricsView.Margin = Video.Margin;
        if (_empty != null) _empty.Margin = new Thickness(docked ? DockWidth : 10, 0, 10, 0);
    }

    /// <summary>In the full-window library the bar popovers open above the mini player card.</summary>
    private void PlacePanelHost()
    {
        bool mini = _libMode == LibMode.Full && !_fullscreen;
        Grid.SetRowSpan(_panelHost, mini ? 2 : 1);
        Panel.SetZIndex(_panelHost, mini ? 25 : 10);
        _panelHost.Margin = mini ? new Thickness(0, 0, 2, 7 + 338 + 10) : new Thickness(0, 0, 20, 20);
        UpdatePanelHeight();
    }

    // ---------------------------------------------------------------- navigation

    private void Navigate(LibLoc loc, bool record = true)
    {
        lock (FolderPeek) FolderPeek.Clear(); // folder counts / mosaics are read fresh for each page
        if (record && loc != _libLoc)
        {
            _libBack.Push(_libLoc);
            _libForward.Clear();
        }
        _libLoc = loc;
        _libSearch = "";
        _libSearchOpen = false;
        _libSelectedPath = null;
        var lib = _settings.Library;
        if (loc.Kind == "folder" && loc.Arg != null) lib.FolderVisits[loc.Arg] = lib.FolderVisits.GetValueOrDefault(loc.Arg) + 1;
        if (loc.Kind == "playlist" && loc.Arg != null) lib.PlaylistVisits[loc.Arg] = lib.PlaylistVisits.GetValueOrDefault(loc.Arg) + 1;
        if (_libMode == LibMode.Closed) SetLibraryMode(LibMode.Docked);
        else RenderLibrary();
    }

    private void LibGoBack()
    {
        if (_libBack.Count == 0) return;
        _libForward.Push(_libLoc);
        Navigate(_libBack.Pop(), record: false);
    }

    private void LibGoForward()
    {
        if (_libForward.Count == 0) return;
        _libBack.Push(_libLoc);
        Navigate(_libForward.Pop(), record: false);
    }

    private string SectionOf(LibLoc loc) => loc.Kind switch
    {
        "videos" => "videos",
        "folder" => loc.Arg != null && MusicRootOf(loc.Arg) != null ? "music" : "videos",
        "music" or "songs" or "albums" or "album" or "artists" or "artist" or "genres" or "genre" => "music",
        "network" or "podcasts" or "podcast" or "radio" => "network",
        "playlists" or "playlist" => "playlists",
        "tv" => "tv",
        "recent" => "recent",
        _ => "home",
    };

    private string? VideoRootOf(string path) => _settings.Library.VideoFolders
        .Where(r => IsUnder(path, r)).OrderByDescending(r => r.Length).FirstOrDefault();

    private string? MusicRootOf(string path) => _settings.Library.MusicFolders
        .Where(r => IsUnder(path, r)).OrderByDescending(r => r.Length).FirstOrDefault();

    private static bool IsUnder(string path, string root)
    {
        var p = Path.TrimEndingDirectorySeparator(path);
        var r = Path.TrimEndingDirectorySeparator(root);
        return p.Equals(r, StringComparison.OrdinalIgnoreCase)
               || p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string FolderName(string path) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path;

    private List<(string Label, LibLoc Loc)> LibCrumbs(LibLoc loc)
    {
        var videos = ("Videos", new LibLoc("videos"));
        var music = ("Music", new LibLoc("music"));
        var network = ("Network", new LibLoc("network"));
        var playlists = ("Playlists", new LibLoc("playlists"));
        switch (loc.Kind)
        {
            case "videos": return [videos];
            case "music": return [music];
            case "songs": return [music, ("Songs", loc)];
            case "albums": return [music, ("Albums", loc)];
            case "artists": return [music, ("Artists", loc)];
            case "genres": return [music, ("Genres", loc)];
            case "album": return [music, ("Albums", new LibLoc("albums")), (loc.Arg ?? "", loc)];
            case "artist": return [music, ("Artists", new LibLoc("artists")), (loc.Arg ?? "", loc)];
            case "genre": return [music, ("Genres", new LibLoc("genres")), (loc.Arg ?? "", loc)];
            case "network": return [network];
            case "podcasts": return [network, ("Podcasts", loc)];
            case "radio": return [network, ("Radio", loc)];
            case "podcast": return [network, ("Podcasts", new LibLoc("podcasts")), (PodcastTitle(loc.Arg ?? ""), loc)];
            case "playlists": return [playlists];
            case "tv": return [("Live TV", loc)];
            case "playlist": return [playlists, (loc.Arg ?? "", loc)];
            case "recent": return [("Recent", loc)];
            case "folder":
            {
                var path = loc.Arg ?? "";
                var crumbs = new List<(string, LibLoc)>();
                string? root = MusicRootOf(path);
                if (root != null) crumbs.AddRange([music, ("Songs", new LibLoc("songs"))]);
                else
                {
                    root = VideoRootOf(path);
                    crumbs.Add(videos);
                }
                if (root == null) return [.. crumbs, (FolderName(path), loc)];
                crumbs.Add((FolderName(root), new LibLoc("folder", root)));
                var rel = Path.GetRelativePath(root, path);
                if (rel != ".")
                {
                    var acc = root;
                    foreach (var part in rel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                    {
                        acc = Path.Combine(acc, part);
                        crumbs.Add((part, new LibLoc("folder", acc)));
                    }
                }
                return crumbs;
            }
            default: return [("Home", new LibLoc("home"))];
        }
    }

    // ---------------------------------------------------------------- entries

    private static bool IsUrl(string s) => Uri.TryCreate(s, UriKind.Absolute, out var u) && !u.IsFile;

    private static LibEntry Act(string name, Action run, string glyph = "ui-add") =>
        new() { Kind = EntryKind.Action, Name = name, Glyph = glyph, Run = run };

    private static LibEntry Cont(string name, string glyph, LibLoc target, string? path = null, string? secondary = null) =>
        new() { Kind = EntryKind.Container, Name = name, Glyph = glyph, Target = target, Path = path, Secondary = secondary };

    private static LibEntry FolderEntry(string path) => Cont(FolderName(path), "ui-folder", new LibLoc("folder", path), path);

    private static LibEntry ItemEntry(string path, string? name = null) => IsUrl(path)
        ? new LibEntry { Kind = EntryKind.Stream, Name = name ?? path, Glyph = "ui-streaming", Path = path }
        : new LibEntry
        {
            Kind = EntryKind.File, Name = name ?? PlayerService.DisplayName(path), Path = path,
            Glyph = MediaFormats.IsAudio(path) ? "ui-music" : "ui-video",
        };

    private static (string Category, string Name, string Url) ParseStream(string s)
    {
        var parts = s.Split('|');
        return parts.Length switch
        {
            >= 3 => (parts[0], parts[1], string.Join('|', parts.Skip(2))),
            2 => (parts[0], parts[1], parts[1]),
            _ => ("", s, s),
        };
    }

    private IEnumerable<LibEntry> StreamsIn(string category) => _settings.Library.Streams
        .Select(ParseStream).Where(s => s.Category == category)
        .Select(s => category == "podcast"
            ? Cont(s.Name, "ui-streaming", new LibLoc("podcast", s.Url), s.Url)
            : ItemEntry(s.Url, s.Name));

    private string PodcastTitle(string url) => _settings.Library.Streams.Select(ParseStream)
        .FirstOrDefault(s => s.Category == "podcast" && s.Url == url).Name ?? url;

    private List<LibEntry> LibEntries(LibLoc loc)
    {
        var lib = _settings.Library;
        switch (loc.Kind)
        {
            case "home": return HomeEntries();
            case "videos": return [Act("Add", AddVideoFolder), .. lib.VideoFolders.Select(FolderEntry)];
            case "folder": return FolderEntries(loc.Arg ?? "");
            case "music":
                return
                [
                    Act("Add", AddMusicFolder),
                    Cont("Songs", "ui-music", new LibLoc("songs")),
                    Cont("Albums", "ui-album", new LibLoc("albums")),
                    Cont("Artists", "ui-artist", new LibLoc("artists")),
                    Cont("Genres", "ui-genre", new LibLoc("genres")),
                    .. MusicHomeRows(),
                ];
            case "songs": return [Act("Add", AddMusicFolder), .. lib.MusicFolders.Select(FolderEntry)];
            case "albums": return MusicGroups(AlbumOf, "ui-album", "album");
            case "artists": return MusicGroups(ArtistOf, "ui-artist", "artist");
            case "genres": return MusicGroups(GenreOf, "ui-genre", "genre");
            case "album": return GroupFiles(loc).Select(p => ItemEntry(p)).ToList();
            case "artist": return GroupFiles(loc).Select(p => ItemEntry(p)).ToList();
            case "genre": return GroupFiles(loc).Select(p => ItemEntry(p)).ToList();
            case "network":
                return
                [
                    Act("Add Network Stream", () => AddStreams("")),
                    Cont("Podcasts", "ui-streaming", new LibLoc("podcasts")),
                    Cont("Radio", "ui-streaming", new LibLoc("radio")),
                    .. StreamsIn(""),
                ];
            case "podcasts": return [Act("Add Podcast", AddPodcast), .. StreamsIn("podcast")];
            case "podcast": return PodcastEntries(loc.Arg ?? "");
            case "radio": return [Act("Add Station", () => AddStreams("radio")), .. StreamsIn("radio")];
            case "playlists":
                return
                [
                    Act("Create playlist", () => CreatePlaylist(null)),
                    .. lib.Playlists.Select(p => Cont(p.Name, "ui-playlist-rail", new LibLoc("playlist", p.Name),
                        secondary: $"{p.Items.Count} item{(p.Items.Count == 1 ? "" : "s")}")),
                ];
            case "playlist":
                return FindPlaylist(loc.Arg) is { } pl ? pl.Items.Select(p => ItemEntry(p)).ToList() : [];
            case "recent": return _settings.Recent.Select(p => ItemEntry(p)).ToList();
            default: return [];
        }
    }

    /// <summary>
    /// Under the music categories in the expanded library: the folders added most recently and songs to carry on
    /// with. The docked column keeps just the categories.
    /// </summary>
    private List<LibEntry> MusicHomeRows()
    {
        var list = new List<LibEntry>();
        if (_libMode != LibMode.Full) return list;
        var added = Enumerable.Reverse(_settings.Library.MusicFolders).Where(Directory.Exists).Take(4).Select(FolderEntry).ToList();
        if (added.Count > 0)
        {
            list.Add(new LibEntry { Kind = EntryKind.Header, Name = "Recently Added Folders", Target = new LibLoc("songs") });
            list.AddRange(added);
        }
        var listening = ContinueItems(MediaFormats.IsAudio).Take(4).ToList();
        if (listening.Count > 0)
        {
            list.Add(new LibEntry { Kind = EntryKind.Header, Name = "Continue Listening", Target = new LibLoc("recent") });
            list.AddRange(listening);
        }
        return list;
    }

    /// <summary>
    /// Recent local items that were left part-way (with how much is left), then the other recent unfinished ones.
    /// </summary>
    private IEnumerable<LibEntry> ContinueItems(Func<string, bool> kind)
    {
        var lib = _settings.Library;
        var recent = _settings.Recent.Where(p => !IsUrl(p) && kind(p) && File.Exists(p) && !lib.Watched.Contains(p, Ignore)).ToList();
        string? Left(string p) => _settings.ResumePositions.TryGetValue(p, out var ms) && ms > 10_000 && _player.DurationOf(p) is long len && len > ms
            ? $"{FormatDuration(len - ms)} left" : null;
        return recent.Select(p => (Path: p, Left: Left(p)))
            .OrderBy(x => x.Left == null)
            .Select(x => new LibEntry
            {
                Kind = EntryKind.File, Name = PlayerService.DisplayName(x.Path), Path = x.Path, Secondary = x.Left,
                Glyph = MediaFormats.IsAudio(x.Path) ? "ui-music" : "ui-video",
            });
    }

    private List<LibEntry> HomeEntries()
    {
        var lib = _settings.Library;
        var list = new List<LibEntry>();
        void Section(string title, LibLoc target, IEnumerable<LibEntry> items)
        {
            // The sidebar lists three of each; the full window's rows show as many as fit (007).
            var take = items.Take(_libMode == LibMode.Full && lib.Grid ? 12 : 3).ToList();
            if (take.Count == 0) return;
            list.Add(new LibEntry { Kind = EntryKind.Header, Name = title, Target = target });
            list.AddRange(take);
        }

        var recent = _settings.Recent.Where(p => !IsUrl(p) && File.Exists(p)).ToList();
        Section("Continue Watching", new LibLoc("recent"), ContinueItems(p => !MediaFormats.IsAudio(p)));
        Section("Listen Again", new LibLoc("recent"), recent.Where(MediaFormats.IsAudio).Select(p => ItemEntry(p)));
        Section("Frequently Visited Folders", new LibLoc("videos"),
            lib.FolderVisits.OrderByDescending(v => v.Value).Select(v => v.Key).Where(Directory.Exists).Select(FolderEntry));
        Section("Frequently Visited Playlists", new LibLoc("playlists"),
            lib.PlaylistVisits.OrderByDescending(v => v.Value).Select(v => FindPlaylist(v.Key)).OfType<UserPlaylist>()
                .Select(p => Cont(p.Name, "ui-playlist-rail", new LibLoc("playlist", p.Name))));
        Section("Frequently Listened Artists", new LibLoc("artists"),
            recent.Where(MediaFormats.IsAudio).Select(p => MediaTags.Get(p)?.Artist).OfType<string>().Where(a => a.Length > 0)
                .GroupBy(a => a, Ignore).OrderByDescending(g => g.Count())
                .Select(g => Cont(g.Key, "ui-artist", new LibLoc("artist", g.Key))));
        if (list.Count == 0)
        {
            list.Add(new LibEntry { Kind = EntryKind.Note, Name = "Nothing here yet. Play something, or add a folder." });
            list.Add(Act("Add a video folder", AddVideoFolder));
            list.Add(Act("Add a music folder", AddMusicFolder));
        }
        return list;
    }

    private List<LibEntry> FolderEntries(string path)
    {
        var list = new List<LibEntry> { Act("Add", () => AddFilesTo(path)) };
        try
        {
            list.AddRange(Directory.EnumerateDirectories(path)
                .Where(d => (new DirectoryInfo(d).Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .OrderBy(d => d, NaturalComparer.Instance)
                .Select(FolderEntry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        list.AddRange(PlayerService.MediaInFolder(path).Select(p => ItemEntry(p)));
        return list;
    }

    // ---- music

    private List<string> MusicFiles()
    {
        if (_musicFiles != null) return _musicFiles;
        if (!_musicScanning)
        {
            _musicScanning = true;
            var roots = _settings.Library.MusicFolders.ToList();
            Task.Run(() =>
            {
                var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true };
                var found = new List<string>();
                foreach (var root in roots)
                {
                    try
                    {
                        found.AddRange(Directory.EnumerateFiles(root, "*", opts).Where(MediaFormats.IsAudio).Take(5000 - found.Count));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    if (found.Count >= 5000) break;
                }
                return found.Distinct(Ignore).OrderBy(Path.GetFileName, NaturalComparer.Instance).ToList();
            }).ContinueWith(t =>
            {
                _musicScanning = false;
                _musicFiles = t.IsCompletedSuccessfully ? t.Result : [];
                if (_libMode != LibMode.Closed) RenderLibraryList();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        return [];
    }

    private static string AlbumOf(string p) =>
        MediaTags.Get(p)?.Album is { Length: > 0 } a ? a : FolderName(Path.GetDirectoryName(p) ?? p);

    private static string ArtistOf(string p) => MediaTags.Get(p)?.Artist is { Length: > 0 } a ? a : "Unknown Artist";

    private static string GenreOf(string p) => MediaTags.Get(p)?.Genre is { Length: > 0 } g ? g : "Unknown Genre";

    private List<LibEntry> MusicGroups(Func<string, string> key, string glyph, string kind)
    {
        var files = MusicFiles();
        if (_musicScanning) return [new LibEntry { Kind = EntryKind.Note, Name = "Scanning your music folders…" }];
        if (files.Count == 0) return [Act("Add a music folder", AddMusicFolder)];
        return files.GroupBy(key, Ignore).OrderBy(g => g.Key, NaturalComparer.Instance)
            .Select(g => Cont(g.Key, glyph, new LibLoc(kind, g.Key), secondary: $"{g.Count()} song{(g.Count() == 1 ? "" : "s")}"))
            .ToList();
    }

    private IEnumerable<string> GroupFiles(LibLoc loc)
    {
        Func<string, string> key = loc.Kind switch { "album" => AlbumOf, "artist" => ArtistOf, _ => GenreOf };
        var pool = MusicFiles().Concat(_settings.Recent.Where(p => !IsUrl(p) && MediaFormats.IsAudio(p) && File.Exists(p)))
            .Distinct(Ignore);
        return pool.Where(p => string.Equals(key(p), loc.Arg, StringComparison.OrdinalIgnoreCase));
    }

    private bool LibUsesTags() =>
        SectionOf(_libLoc) == "music" || _libLoc.Kind == "home" || _settings.Library.Sort.StartsWith("artist")
        || _settings.Library.Sort.StartsWith("album") || _settings.Library.Sort.StartsWith("track")
        || _settings.Library.Sort.StartsWith("disc");

    // ---- podcasts

    private List<LibEntry> PodcastEntries(string url)
    {
        if (_podcastItems.TryGetValue(url, out var items))
            return items.Count == 0
                ? [new LibEntry { Kind = EntryKind.Note, Name = "No episodes found in this feed." }]
                : items.Select(i => ItemEntry(i.Url, i.Title)).ToList();
        LoadPodcast(url);
        return [new LibEntry { Kind = EntryKind.Note, Name = "Loading episodes…" }];
    }

    private async void LoadPodcast(string url, Action<string?>? titled = null)
    {
        if (!_podcastLoading.Add(url)) return;
        string? title = null;
        var items = new List<(string, string)>();
        try
        {
            using var stream = await Http.GetStreamAsync(url);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, Async = true, MaxCharactersInDocument = 50_000_000,
            });
            var doc = await XDocument.LoadAsync(reader, LoadOptions.None, CancellationToken.None);
            var channel = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "channel");
            title = channel?.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim();
            foreach (var item in doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry"))
            {
                var name = item.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim() ?? "Episode";
                var link = item.Elements().FirstOrDefault(e => e.Name.LocalName == "enclosure")?.Attribute("url")?.Value
                           ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "link" && e.Attribute("rel")?.Value == "enclosure")
                               ?.Attribute("href")?.Value;
                if (link != null && IsUrl(link)) items.Add((name, link));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or XmlException or IOException
                                       or InvalidOperationException or UriFormatException)
        {
        }
        _podcastLoading.Remove(url);
        _podcastItems[url] = items;
        titled?.Invoke(title);
        if (_libMode != LibMode.Closed && _libLoc.Kind is "podcast" or "podcasts") RenderLibrary();
    }

    // ---------------------------------------------------------------- sort & filter

    private List<LibEntry> VisibleEntries()
    {
        var entries = LibEntries(_libLoc);
        if (_libSearch.Trim() is { Length: > 0 } q)
            entries = entries.Where(e => e.Kind is EntryKind.Container or EntryKind.File or EntryKind.Stream
                                         && (e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                             || e.Path is { } p && !IsUrl(p) && Path.GetFileName(p).Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        // Home and the Music root are laid out in sections (categories, then headed rows): keep that order.
        if (_libLoc.Kind == "home" || _libLoc.Kind == "music" && _libSearch.Trim().Length == 0) return entries;
        return SortEntries(entries);
    }

    private List<LibEntry> SortEntries(List<LibEntry> entries)
    {
        var sort = _settings.Library.Sort;
        bool desc = sort.EndsWith("-za") || sort.EndsWith("-desc");
        var lib = _settings.Library;
        var head = entries.Where(e => e.Kind is EntryKind.Action or EntryKind.Note).ToList();
        var containers = entries.Where(e => e.Kind == EntryKind.Container).ToList();
        var items = entries.Where(e => e.Kind is EntryKind.File or EntryKind.Stream).ToList();

        // Library roots and playlists keep their own order unless a title sort is picked.
        bool keepContainers = _libLoc.Kind is "videos" or "songs" or "music" or "network" or "playlists" or "podcasts";
        if (!keepContainers || sort.StartsWith("title"))
            containers = (sort == "title-za"
                ? containers.OrderByDescending(e => e.Name, NaturalComparer.Instance)
                : containers.OrderBy(e => e.Name, NaturalComparer.Instance)).ToList();

        if (_libLoc.Kind is "playlist" or "recent" or "podcast" && sort == "title-az")
            return [.. head, .. containers, .. items];

        IComparer<string?> nat = NaturalComparer.Instance;
        Func<LibEntry, string> title = e => e.Path is { } p && !IsUrl(p) && MediaTags.Get(p)?.Title is { Length: > 0 } t ? t : e.Name;
        Func<LibEntry, string> s(Func<string, string> f) => e => e.Path is { } p && !IsUrl(p) ? f(p) : "";
        Func<LibEntry, int> n(Func<MediaTag, int> f) => e => e.Path is { } p && !IsUrl(p) && MediaTags.Get(p) is { } t ? f(t) : 0;
        Func<LibEntry, DateTime> written = e =>
        {
            try { return e.Path is { } p && File.Exists(p) ? File.GetLastWriteTimeUtc(p) : DateTime.MinValue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
        };
        Func<LibEntry, int> watched = e => e.Path != null && lib.Watched.Contains(e.Path, Ignore) ? 1 : 0;

        var keyed = items.Select(e => (Entry: e, Title: title(e))).ToList();
        IOrderedEnumerable<(LibEntry Entry, string Title)> ordered = sort switch
        {
            "unwatched" => keyed.OrderBy(x => watched(x.Entry)).ThenBy(x => x.Title, nat),
            "watched" => keyed.OrderByDescending(x => watched(x.Entry)).ThenBy(x => x.Title, nat),
            "newest" => keyed.OrderByDescending(x => written(x.Entry)),
            "oldest" => keyed.OrderBy(x => written(x.Entry)),
            "artist-az" or "artist-za" => Dir(keyed, x => s(ArtistOf)(x.Entry), nat, desc).ThenBy(x => x.Title, nat),
            "album-az" or "album-za" => Dir(keyed, x => s(AlbumOf)(x.Entry), nat, desc)
                .ThenBy(x => n(t => t.Disc)(x.Entry)).ThenBy(x => n(t => t.Track)(x.Entry)),
            "track-asc" or "track-desc" => Dir(keyed, x => n(t => t.Track)(x.Entry), Comparer<int>.Default, desc).ThenBy(x => x.Title, nat),
            "disc-asc" or "disc-desc" => Dir(keyed, x => n(t => t.Disc)(x.Entry), Comparer<int>.Default, desc)
                .ThenBy(x => n(t => t.Track)(x.Entry)),
            "uri-asc" or "uri-desc" => Dir(keyed, x => x.Entry.Path ?? "", nat, desc),
            _ => Dir(keyed, x => x.Title, nat, desc),
        };
        return [.. head, .. containers, .. ordered.Select(x => x.Entry)];

        static IOrderedEnumerable<T> Dir<T, TK>(IEnumerable<T> src, Func<T, TK> key, IComparer<TK> cmp, bool d) =>
            d ? src.OrderByDescending(key, cmp) : src.OrderBy(key, cmp);
    }

    // ---------------------------------------------------------------- rendering

    private void RenderLibrary()
    {
        if (_libMode == LibMode.Docked) RenderDock();
        else if (_libMode == LibMode.Full) RenderFull();
    }

    private Border LibIcon(Canvas c, string glyph, double cx, double cy, Action? click, string? tip, bool enabled = true)
    {
        var b = Kit.Clickable(Kit.Icon(glyph), enabled ? click : null, 4, tip: tip);
        b.Width = b.Height = 30;
        b.Opacity = enabled ? 1 : 0.4;
        Canvas.SetLeft(b, cx - 15);
        Canvas.SetTop(b, cy - 15);
        c.Children.Add(b);
        return b;
    }

    private Border LibButton(string glyph, Action click, string? tip, bool enabled = true, double size = 30)
    {
        var b = Kit.Clickable(Kit.Icon(glyph), enabled ? click : null, 4, tip: tip);
        b.Width = b.Height = size;
        b.Opacity = enabled ? 1 : 0.4;
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    private void RenderDock()
    {
        _libDock.Children.Clear();
        _libDock.ColumnDefinitions.Clear();
        _libDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
        _libDock.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Rail: 36px hover squares, centres 46px apart; the open section shows its accent icon.
        var section = SectionOf(_libLoc);
        var rail = new StackPanel { Margin = new Thickness(0, 1, 0, 0) };
        foreach (var (key, glyph, label) in RailSections)
        {
            var k = key;
            Border? b = null;
            b = Kit.Clickable(Kit.Icon(k == section ? glyph + "-active" : glyph), () =>
            {
                if (k == "add") ShowAddMenu(b!, PlacementMode.Right);
                else Navigate(new LibLoc(k));
            }, 6, tip: label);
            b.Width = b.Height = 36;
            b.Margin = new Thickness(7, 5, 7, 5);
            rail.Children.Add(b);
        }
        var railHost = new Border { Background = (Brush)FindResource("Brush.BG.A3"), Child = rail };
        _libDock.Children.Add(railHost);

        var panel = new Grid { Background = DockPanelFill };
        Grid.SetColumn(panel, 1);
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(106) });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _libDock.Children.Add(panel);

        var head = new Canvas();
        panel.Children.Add(head);
        LibIcon(head, "ui-arrow-left", 32, 32, LibGoBack, "Back", _libBack.Count > 0);
        LibIcon(head, "ui-arrow-right", 68, 32, LibGoForward, "Forward", _libForward.Count > 0);
        var crumbs = Crumbs(full: false, 200);
        Canvas.SetLeft(crumbs, 88);
        Canvas.SetTop(crumbs, 20);
        head.Children.Add(crumbs);
        Border? more = null;
        more = LibIcon(head, "ui-more", 309, 32, () => ShowLocationMenu(more!), "More");
        LibIcon(head, "ui-open", 345, 32, () => SetLibraryMode(LibMode.Full), "Open the full library");

        if (_libSearchOpen)
        {
            var search = SearchField(313, 32, withIcon: false);
            Canvas.SetLeft(search, 20);
            Canvas.SetTop(search, 60);
            head.Children.Add(search);
            _libCount = null;
        }
        else
        {
            _libCount = Kit.Text("", 14, Kit.Fg3);
            _libCount.Height = 24;
            Canvas.SetLeft(_libCount, 20);
            Canvas.SetTop(_libCount, 64);
            head.Children.Add(_libCount);
            Border? sort = null, view = null;
            sort = LibIcon(head, _settings.Library.Sort == LibraryPrefs.DefaultSort ? "ui-sort" : "ui-sort-active", 273, 76,
                () => ShowSortMenu(sort!), "Sort");
            view = LibIcon(head, "ui-view", 309, 76, () => ShowViewMenu(view!), "View");
            if (_libLoc.Kind == "tv") sort.Visibility = view.Visibility = Visibility.Collapsed; // channels keep their list's order
        }
        LibIcon(head, _libSearchOpen ? "ui-close" : "ui-search", 345, 76, ToggleLibSearch, _libSearchOpen ? "Close search" : "Search");

        _libScroll = new ScrollViewer
        {
            Style = (Style)FindResource("PanelScroll"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        _libListHost = new ContentControl { Focusable = false };
        _libScroll.Content = _libListHost;
        Grid.SetRow(_libScroll, 1);
        panel.Children.Add(_libScroll);
        RenderLibraryList(keepScroll: false);
    }

    private void ToggleLibSearch()
    {
        _libSearchOpen = !_libSearchOpen;
        _libSearch = "";
        RenderLibrary();
    }

    /// <summary>Search box (Figma: #131313 r6, magnifier inset 11, "Search" placeholder); filters as you type.</summary>
    private FrameworkElement SearchField(double width, double height, bool withIcon)
    {
        var grid = new Grid { Width = width, Height = height };
        grid.Children.Add(new Border { Background = SearchFill, CornerRadius = new CornerRadius(6) });
        double textLeft = 12;
        if (withIcon)
        {
            var icon = Kit.Icon("ui-search");
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new Thickness(9, 0, 0, 0);
            icon.IsHitTestVisible = false;
            grid.Children.Add(icon);
            textLeft = 42;
        }
        var hint = Kit.Text("Search", 14, Kit.Frozen("#4A4A4A"));
        hint.Margin = new Thickness(textLeft, 0, 0, 0);
        hint.IsHitTestVisible = false;
        grid.Children.Add(hint);
        var box = new TextBox
        {
            Text = _libSearch, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Kit.Fg2,
            CaretBrush = Kit.Accent, SelectionBrush = Kit.Accent, SelectionOpacity = 0.35, FontFamily = Kit.Inter, FontSize = 14,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(textLeft - 3, 0, 8, 0),
        };
        hint.Visibility = box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        box.TextChanged += (_, _) =>
        {
            hint.Visibility = box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            _libSearch = box.Text;
            RenderLibraryList(keepScroll: false);
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (_libMode == LibMode.Docked) ToggleLibSearch();
            else { box.Text = ""; Keyboard.Focus(this); }
        };
        grid.Children.Add(box);
        if (_libMode == LibMode.Docked) grid.Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };
        return grid;
    }

    private FrameworkElement Crumbs(bool full, double maxWidth)
    {
        var crumbs = LibCrumbs(_libLoc);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 24, MaxWidth = maxWidth, ClipToBounds = true };
        int first = 0;
        double size = full ? 17 : 16;
        if (!full && crumbs.Count >= 3)
        {
            first = crumbs.Count - 2;
            var up = crumbs[first - 1].Loc;
            row.Children.Add(CrumbLink(Kit.Text("…", size, Kit.Fg3), () => Navigate(up)));
            row.Children.Add(CrumbSeparator(full));
        }
        for (int i = first; i < crumbs.Count; i++)
        {
            bool last = i == crumbs.Count - 1;
            var t = Kit.Text(crumbs[i].Label, size, last && full ? CrumbLast : Kit.Fg2,
                last && full ? FontWeights.SemiBold : FontWeights.Normal);
            t.MaxWidth = last ? maxWidth * 0.7 : maxWidth * 0.35;
            var loc = crumbs[i].Loc;
            row.Children.Add(last ? new Border { Child = t, Padding = new Thickness(2, 0, 2, 0) } : CrumbLink(t, () => Navigate(loc)));
            if (!last) row.Children.Add(CrumbSeparator(full));
        }
        return row;
    }

    private static Border CrumbLink(TextBlock t, Action click)
    {
        var b = Kit.Clickable(t, click, 4);
        b.Padding = new Thickness(2, 0, 2, 0);
        return b;
    }

    private static TextBlock CrumbSeparator(bool full)
    {
        var t = Kit.Text("▸", full ? 10 : 9, Kit.Fg3);
        t.Margin = new Thickness(full ? 6 : 4, 1, full ? 6 : 4, 0);
        return t;
    }

    // A new item starts first; the list's "playing" highlight follows once input and rendering have had their turn.
    private void RenderLibrarySoon()
    {
        if (_libRenderQueued) return;
        _libRenderQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _libRenderQueued = false;
            RenderLibraryList();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // Only the old and new "playing" rows change, unless the view itself follows playback (home, recent, and
    // album / artist / genre views that also pool recently played files).
    private void HighlightPlayingSoon()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_libMode == LibMode.Closed || _libRenderQueued || _libListHost == null) return;
            var cur = _player.Current;
            if (string.Equals(cur, _libShownCurrent, StringComparison.OrdinalIgnoreCase)) return;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            var old = _libShownCurrent;
            _libShownCurrent = cur;
            bool pooled = _libLoc.Kind is "album" or "artist" or "genre" && cur != null && !_libRows.ContainsKey(cur);
            if (pooled || !RestyleLibraryRows(old, cur)) { RenderLibraryList(); return; }
            if (Diagnostics.Trace != null)
                Diagnostics.Note($"library highlight {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Rebuilds just the rows for these paths in place; false when the whole list has to be rebuilt instead.</summary>
    private bool RestyleLibraryRows(params string?[] paths)
    {
        if (_libLoc.Kind == "tv") return true;
        if (!_libRowsOnly || _libListHost == null || SectionOf(_libLoc) is "home" or "recent") return false;
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (p == null || !_libRows.TryGetValue(p, out var r)) continue;
            if (r.Row.Parent is not Panel parent || parent.Children.IndexOf(r.Row) is var i && i < 0) return false;
            _libRows.Remove(p);
            var fresh = ListRow(r.Entry, r.Playable, r.Docked);
            parent.Children.RemoveAt(i); // a panel's indexer cannot replace a child that is still connected
            parent.Children.Insert(i, fresh);
        }
        return true;
    }

    private void RenderLibraryList(bool keepScroll = true)
    {
        if (_libMode == LibMode.Closed || _libListHost == null) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        _libRows.Clear();
        _libRowsOnly = true;
        _libShownCurrent = _player.Current;
        bool tv = _libLoc.Kind == "tv";
        // The channel list scrolls and virtualizes by itself, which needs the page's own height rather than an endless one.
        if (_libScroll != null) _libScroll.VerticalScrollBarVisibility = tv ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        _tvList = null;
        if (tv)
        {
            if (_libCount != null) _libCount.Text = "";
            _libListHost.Content = TvPage(_libMode == LibMode.Docked);
            return;
        }
        double offset = keepScroll ? _libScroll?.VerticalOffset ?? 0 : 0;
        var entries = VisibleEntries();
        var playable = entries.Where(e => e.Kind is EntryKind.File or EntryKind.Stream).Select(e => e.Path!).ToList();
        int count = entries.Count(e => e.Kind is EntryKind.Container or EntryKind.File or EntryKind.Stream);
        if (_libCount != null) _libCount.Text = $"{count} item{(count == 1 ? "" : "s")}";
        _libSelectedRow = null;

        if (_libMode == LibMode.Docked)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 14, 0, 14) };
            bool firstHeader = true;
            foreach (var e in entries)
            {
                if (e.Kind == EntryKind.Header)
                {
                    stack.Children.Add(SectionHeader(e, firstHeader, 345));
                    firstHeader = false;
                }
                else stack.Children.Add(ListRow(e, playable, docked: true));
            }
            if (_libSearch.Length > 0 && count == 0) stack.Children.Add(NoteRow($"No results for “{_libSearch.Trim()}”"));
            _libListHost.Content = stack;
        }
        else
        {
            _libListHost.Content = FullList(entries, playable, count);
        }
        if (offset > 0 && _libScroll is { } sc)
            sc.Dispatcher.BeginInvoke(() => sc.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
        if (Diagnostics.Trace != null)
            Diagnostics.Note($"library list {_libMode} {count} items {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms");
    }

    private FrameworkElement SectionHeader(LibEntry e, bool first, double chevronX)
    {
        var g = new Grid { Height = 42 };
        var t = Kit.Text(e.Name, 14, Kit.Fg2);
        t.Margin = new Thickness(8, 0, 40, 0);
        g.Children.Add(t);
        var chevron = Kit.Icon("ui-chevron-right");
        chevron.HorizontalAlignment = HorizontalAlignment.Right;
        chevron.Margin = new Thickness(0, 0, 0, 0);
        g.Children.Add(chevron);
        var target = e.Target;
        var b = Kit.Clickable(g, target == null ? null : () => Navigate(target), 4, Kit.RowHover);
        b.Padding = new Thickness(4, 0, 6, 0);
        b.Margin = new Thickness(12, first ? 0 : 18, _libMode == LibMode.Docked ? 377 - chevronX - 12 - 12 + 6 : 0, 5);
        return b;
    }

    private static FrameworkElement NoteRow(string text)
    {
        var t = Kit.Text(text, 14, Kit.Fg3);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.Margin = new Thickness(24, 10, 24, 10);
        return t;
    }

    /// <summary>
    /// Library row (frame 002): 42px, icon at 12 / 32px thumbnail at 8, label at 50, hover #1F1F1F r4 with a "…" button.
    /// Containers open on click; files play on double-click or the thumbnail's play button; rows drag into the queue.
    /// </summary>
    private FrameworkElement ListRow(LibEntry e, IReadOnlyList<string> playable, bool docked)
    {
        if (e.Kind == EntryKind.Note) return NoteRow(e.Name);
        var lib = _settings.Library;
        bool isItem = e.Kind is EntryKind.File or EntryKind.Stream;
        bool current = isItem && string.Equals(e.Path, _player.Current, StringComparison.OrdinalIgnoreCase);
        bool watched = e.Path != null && lib.Watched.Contains(e.Path, Ignore);

        var grid = new Grid { Height = 42 };
        FrameworkElement? overlay = null;
        if (e.Kind == EntryKind.File && e.Path != null)
        {
            // Full window: a 16:9 frame rather than a square crop, so the row reads as a video at a glance.
            var (thumb, shade) = docked ? Thumbnail(e.Path, 32, 32, 4, current, watched, 64) : Thumbnail(e.Path, 56, 32, 4, current, watched, 112);
            thumb.HorizontalAlignment = HorizontalAlignment.Left;
            thumb.Margin = new Thickness(docked ? 8 : 0, 0, 0, 0);
            grid.Children.Add(thumb);
            overlay = shade;
            var path = e.Path;
            shade.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; PlayFromList(playable, path); };
        }
        else
        {
            var icon = Kit.Icon(current ? "ui-play-active" : e.Glyph);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new Thickness(docked ? 12 : 4, 0, 0, 0);
            grid.Children.Add(icon);
        }

        var name = Kit.Text(e.Name, 14,
            current ? Kit.Accent : e.Kind == EntryKind.Action || watched ? Kit.Fg3 : Kit.Fg1);
        name.Margin = new Thickness(50, 0, 40, 0);
        grid.Children.Add(name);
        if (!docked)
        {
            name.Margin = new Thickness(e.Kind == EntryKind.File ? 68 : 42, 0, 36, 0);
            if (e.Kind == EntryKind.File && e.Path != null && _player.DurationOf(e.Path) is long d && d > 0)
            {
                var chip = new Border
                {
                    Height = 20, Padding = new Thickness(7, 0, 7, 0), CornerRadius = new CornerRadius(5), Background = Kit.Raised,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 36, 0), IsHitTestVisible = false,
                    Child = new TextBlock { Text = FormatDuration(d), FontSize = 11, Foreground = Kit.Fg2, VerticalAlignment = VerticalAlignment.Center },
                };
                grid.Children.Add(chip);
                name.Margin = new Thickness(68, 0, 100, 0);
            }
        }

        Border? more = null;
        if (e.Kind != EntryKind.Action)
        {
            more = Kit.Clickable(Kit.Icon("ui-more"), null, 4, tip: "More");
            more.Width = more.Height = 28;
            more.HorizontalAlignment = HorizontalAlignment.Right;
            more.Margin = new Thickness(0, 0, docked ? 6 : 2, 0);
            more.Visibility = Visibility.Hidden;
            more.Cursor = Cursors.Hand;
            more.MouseEnter += (_, _) => more.Background = Kit.Hover;
            more.MouseLeave += (_, _) => more.Background = Brushes.Transparent;
            var m = more;
            more.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; ShowEntryMenu(e, m, PlacementMode.Bottom); };
            grid.Children.Add(more);
        }

        var row = new Border
        {
            Child = grid, CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            Margin = docked ? new Thickness(12, 0, 12, 0) : new Thickness(0, 0, 16, 0),
            ToolTip = e.Path != null && e.Kind != EntryKind.Container ? e.Path : null,
        };
        ToolTipService.SetInitialShowDelay(row, 900);
        bool selected = e.Path != null && string.Equals(e.Path, _libSelectedPath, StringComparison.OrdinalIgnoreCase) && isItem;
        if (selected)
        {
            row.Background = Kit.RowHover;
            _libSelectedRow = row;
        }
        row.MouseEnter += (_, _) =>
        {
            row.Background = Kit.RowHover;
            if (more != null) more.Visibility = Visibility.Visible;
            if (overlay != null && !current) overlay.Opacity = 1;
        };
        row.MouseLeave += (_, _) =>
        {
            row.Background = row == _libSelectedRow ? Kit.RowHover : Brushes.Transparent;
            if (more != null) more.Visibility = Visibility.Hidden;
            if (overlay != null && !current) overlay.Opacity = 0;
        };
        WireRowInput(row, e, playable);
        // The same item twice in one view: rebuild rather than guess which row is meant.
        if (isItem && e.Path != null && !_libRows.TryAdd(e.Path, (row, e, playable, docked))) _libRowsOnly = false;
        return row;
    }

    /// <summary>Click / double-click / right-click / drag behaviour shared by list rows and grid tiles.</summary>
    private void WireRowInput(Border row, LibEntry e, IReadOnlyList<string> playable)
    {
        Point? down = null;
        row.PreviewMouseLeftButtonDown += (_, ev) => down = ev.GetPosition(row);
        row.MouseLeftButtonDown += (_, ev) =>
        {
            if (ev.ClickCount == 2 && e.Kind is EntryKind.File or EntryKind.Stream)
            {
                down = null;
                ev.Handled = true;
                PlayFromList(playable, e.Path!);
            }
        };
        row.MouseMove += (_, ev) =>
        {
            if (down is not { } p || ev.LeftButton != MouseButtonState.Pressed) return;
            if ((ev.GetPosition(row) - p).Length < 5) return;
            down = null;
            if (e.Kind is EntryKind.Container or EntryKind.File or EntryKind.Stream) StartLibraryDrag(row, e);
        };
        row.MouseLeftButtonUp += (_, ev) =>
        {
            if (down == null) return;
            down = null;
            ev.Handled = true;
            switch (e.Kind)
            {
                case EntryKind.Action: e.Run?.Invoke(); break;
                case EntryKind.Container when e.Target != null: Navigate(e.Target); break;
                case EntryKind.File or EntryKind.Stream:
                    if (_libSelectedRow != null && _libSelectedRow != row) _libSelectedRow.Background = Brushes.Transparent;
                    _libSelectedRow = row;
                    _libSelectedPath = e.Path;
                    row.Background = Kit.RowHover;
                    break;
            }
        };
        row.MouseRightButtonUp += (_, ev) =>
        {
            if (e.Kind is EntryKind.Action or EntryKind.Header or EntryKind.Note) return;
            ev.Handled = true;
            ShowEntryMenu(e, row, PlacementMode.MousePoint);
        };
    }

    /// <summary>Explorer thumbnail with a fallback icon, a watched-progress bar and a play shade (returned for hover).</summary>
    private (Grid Thumb, Border Shade) Thumbnail(string path, double w, double h, double radius, bool current, bool watched, int size)
    {
        var g = new Grid { Width = w, Height = h };
        var clip = new Border { CornerRadius = new CornerRadius(radius), Background = ThumbFill, ClipToBounds = true };
        var inner = new Grid();
        var fallback = Kit.Icon(MediaFormats.IsAudio(path) ? "ui-music" : "ui-video", Math.Min(24, w * 0.75));
        inner.Children.Add(fallback);
        var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        inner.Children.Add(img);
        clip.Child = inner;
        g.Clip = new RectangleGeometry(new Rect(0, 0, w, h), radius, radius);
        g.Children.Add(clip);
        ShellThumbnails.Request(path, size, src =>
        {
            if (src == null) return;
            img.Source = src;
            fallback.Visibility = Visibility.Collapsed;
        });

        double progress = watched ? 1 : 0;
        if (!watched && _settings.ResumePositions.TryGetValue(path, out var ms) && _player.DurationOf(path) is long len && len > 0)
            progress = Math.Clamp((double)ms / len, 0, 1);
        if (progress > 0)
        {
            g.Children.Add(new Border
            {
                Height = 3, Width = w * progress, Background = Kit.Accent, VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
            });
        }

        var shade = new Border
        {
            Background = ShadeFill, CornerRadius = new CornerRadius(radius), Opacity = current ? 1 : 0, Cursor = Cursors.Hand,
            Child = Kit.Icon(current ? "ui-play-active" : "ui-play", Math.Min(24, w * 0.7)),
        };
        g.Children.Add(shade);
        return (g, shade);
    }

    private void PlayFromList(IReadOnlyList<string> playable, string path)
    {
        int index = playable.ToList().FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) _player.OpenAt([path], 0);
        else _player.OpenAt(playable, index);
    }

    // ---------------------------------------------------------------- items behind an entry

    private List<string> ItemsOf(LibEntry e)
    {
        if (e.Kind is EntryKind.File or EntryKind.Stream) return e.Path != null ? [e.Path] : [];
        if (e.Target is not { } t) return [];
        return t.Kind switch
        {
            "folder" => t.Arg != null ? [t.Arg] : [],
            "playlist" => FindPlaylist(t.Arg)?.Items.ToList() ?? [],
            "album" or "artist" or "genre" => GroupFiles(t).ToList(),
            "podcast" => t.Arg != null && _podcastItems.TryGetValue(t.Arg, out var eps) ? eps.Select(x => x.Url).ToList() : [],
            "songs" => MusicFiles().ToList(),
            _ => LibEntries(t).Where(x => x.Kind is EntryKind.File or EntryKind.Stream).Select(x => x.Path!).ToList(),
        };
    }

    /// <summary>Files (folders expanded) behind an entry, for playlists and track attachments.</summary>
    private List<string> FilesOf(LibEntry e) => ItemsOf(e)
        .SelectMany(p => Directory.Exists(p) ? MediaInFolderDeep(p) : [p]).ToList();

    private static IEnumerable<string> MediaInFolderDeep(string folder)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
        try
        {
            return Directory.EnumerateFiles(folder, "*", opts).Where(MediaFormats.IsMedia).Take(3000)
                .OrderBy(p => p, NaturalComparer.Instance).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    // ---------------------------------------------------------------- drag & drop

    private void StartLibraryDrag(DependencyObject source, LibEntry e)
    {
        var items = ItemsOf(e);
        if (items.Count == 0) return;
        var data = new DataObject();
        var local = items.Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
        var urls = items.Where(IsUrl).ToList();
        if (local.Length > 0) data.SetData(DataFormats.FileDrop, local);
        if (urls.Count > 0) data.SetData(DataFormats.UnicodeText, string.Join("\n", urls));
        data.SetData(DragMarker, "1");
        try
        {
            DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Link);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    /// <summary>Paths and URLs carried by a drag (Explorer files, library rows, links from a browser).</summary>
    private static List<string> DroppedItems(IDataObject data)
    {
        var items = new List<string>();
        if (data.GetData(DataFormats.FileDrop) is string[] files) items.AddRange(files);
        if (data.GetData(DataFormats.UnicodeText) is string text || data.GetData(DataFormats.Text) is string text2 && (text = text2) != null)
            items.AddRange(text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(s => Uri.IsWellFormedUriString(s, UriKind.Absolute) && IsUrl(s)));
        return items.Distinct(Ignore).ToList();
    }

    private void LibDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        bool internalDrag = e.Data.GetDataPresent(DragMarker);
        bool any = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Text);
        e.Effects = !internalDrag && any ? DragDropEffects.Copy : DragDropEffects.None;
    }

    /// <summary>
    /// Drops from outside: into a playlist when one is open, folders become library folders, everything else is queued.
    /// </summary>
    private void LibDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetDataPresent(DragMarker)) return;
        var items = DroppedItems(e.Data);
        if (items.Count == 0) return;
        var lib = _settings.Library;
        if (_libLoc.Kind == "playlist" && FindPlaylist(_libLoc.Arg) is { } pl)
        {
            pl.Items.AddRange(items.SelectMany(p => Directory.Exists(p) ? MediaInFolderDeep(p) : [p]));
        }
        else
        {
            bool music = SectionOf(_libLoc) == "music";
            foreach (var dir in items.Where(Directory.Exists))
            {
                var roots = music ? lib.MusicFolders : lib.VideoFolders;
                if (!roots.Contains(dir, Ignore)) roots.Add(dir);
                if (music) _musicFiles = null;
            }
            var rest = items.Where(p => !Directory.Exists(p)).ToList();
            if (rest.Count > 0) _player.Enqueue(rest);
        }
        _settings.Save();
        RenderLibrary();
    }

    // ---------------------------------------------------------------- adding things

    private void AddVideoFolder() => AddFoldersTo(video: true, PickFolders("Add Video Folder"));

    private void AddMusicFolder() => AddFoldersTo(video: false, PickFolders("Add Music Folder"));

    private string[] PickFolders(string title)
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = true, ClientGuid = PickerMemory.LibraryFolders };
        return dlg.ShowDialog(this) == true ? dlg.FolderNames : [];
    }

    /// <summary>Puts picked folders in the video or music library and says where they went (or that they were there).</summary>
    private void AddFoldersTo(bool video, IReadOnlyList<string> folders)
    {
        if (folders.Count == 0) return;
        var roots = video ? _settings.Library.VideoFolders : _settings.Library.MusicFolders;
        var added = new List<string>();
        foreach (var f in folders)
            if (!roots.Contains(f, Ignore)) { roots.Add(f); added.Add(f); }
        _settings.Save();
        if (!video) _musicFiles = null;
        RenderLibrary();
        if (added.Count == 0)
            ShowToast("ui-folder", "Already in your library", $"“{FolderName(folders[0])}” was added before.");
        else if (video)
            AnnounceFolders(added, "Videos", "video", p => !MediaFormats.IsAudio(p), new LibLoc("videos"));
        else
            AnnounceFolders(added, "Music", "song", MediaFormats.IsAudio, new LibLoc("music"));
    }

    /// <summary>Toast for new library folders: where they went, then (after a quick count) how much they brought.</summary>
    private void AnnounceFolders(List<string> added, string section, string noun, Func<string, bool> kind, LibLoc home)
    {
        string names = added.Count == 1 ? $"“{FolderName(added[0])}”" : $"“{FolderName(added[0])}” and {added.Count - 1} more";
        var open = added.Count == 1 ? new LibLoc("folder", added[0]) : home;
        string where = section == "Music" ? "Songs, Albums, Artists and Genres" : "Videos";
        ShowToast(section == "Music" ? "ui-songs" : "ui-videos", $"Added to {section}", $"{names} · counting {noun}s…", "Show", () =>
        {
            // New music lands in the expanded Music page's Recently Added Folders row.
            if (section == "Music")
            {
                if (_libMode != LibMode.Full) SetLibraryMode(LibMode.Full);
                Navigate(new LibLoc("music"));
                return;
            }
            if (_libMode == LibMode.Closed) SetLibraryMode(LibMode.Docked);
            Navigate(open);
        });
        Task.Run(() =>
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true };
            int n = 0;
            foreach (var root in added)
                try { n += Directory.EnumerateFiles(root, "*", opts).Count(f => MediaFormats.IsMedia(f) && kind(f)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return n;
        }).ContinueWith(t =>
        {
            int n = t.IsCompletedSuccessfully ? t.Result : 0;
            UpdateToast(n == 0 ? $"{names} · no {noun}s found yet" : $"{n} {noun}{(n == 1 ? "" : "s")} from {names} · now in {where}");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>"Add" inside a folder copies the picked media into it.</summary>
    private void AddFilesTo(string folder)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = MediaFormats.OpenFileFilter, Title = $"Add to {FolderName(folder)}", ClientGuid = PickerMemory.Media };
        if (dlg.ShowDialog(this) == true) CopyIntoFolder(folder, dlg.FileNames);
    }

    private void CopyIntoFolder(string folder, IReadOnlyList<string> files)
    {
        int copied = 0, failed = 0;
        foreach (var f in files)
        {
            var dest = Path.Combine(folder, Path.GetFileName(f));
            if (string.Equals(Path.GetFullPath(f), dest, StringComparison.OrdinalIgnoreCase) || File.Exists(dest)) continue;
            try { File.Copy(f, dest); copied++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
        }
        if (failed > 0) ShowOsd($"{failed} file{(failed == 1 ? "" : "s")} could not be copied");
        lock (FolderPeek) FolderPeek.Remove(folder);
        RenderLibrary();
        if (copied > 0)
            ShowToast("ui-folder", $"Copied {copied} file{(copied == 1 ? "" : "s")}", $"Into “{FolderName(folder)}” · {folder}", "Show", () =>
            {
                if (_libMode == LibMode.Closed) SetLibraryMode(LibMode.Docked);
                Navigate(new LibLoc("folder", folder));
            });
        else if (failed == 0 && files.Count > 0)
            ShowToast("ui-folder", "Already there", $"“{FolderName(folder)}” already has {(files.Count == 1 ? "that file" : "those files")}.");
    }

    private void AddSubfolder(string folder)
    {
        var name = InputDialog.Ask(this, "New Folder", "Folder name", $"Creates a folder inside {FolderName(folder)}.", "e.g., Season 2");
        if (name == null) return;
        try
        {
            var path = Path.Combine(folder, string.Join("_", name.Split(Path.GetInvalidFileNameChars())));
            Directory.CreateDirectory(path);
            Navigate(new LibLoc("folder", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowOsd("The folder could not be created");
        }
    }

    private void AddStreams(string category)
    {
        var urls = NetworkStreamDialog.Ask(this);
        foreach (var url in urls)
        {
            var name = Uri.TryCreate(url, UriKind.Absolute, out var u)
                ? (u.Segments.LastOrDefault()?.Trim('/') is { Length: > 0 } seg ? $"{u.Host} - {Uri.UnescapeDataString(seg)}" : u.Host)
                : url;
            _settings.Library.Streams.Add($"{category}|{name}|{url}");
        }
        if (urls.Count == 0) return;
        _settings.Save();
        RenderLibrary();
    }

    private void AddPodcast()
    {
        var url = InputDialog.Ask(this, "Add Podcast", "Feed URL", "Paste the RSS feed address of the podcast.",
            "e.g., https://example.com/feed.xml", save: "Add");
        if (url == null || !IsUrl(url)) return;
        var lib = _settings.Library;
        var entry = $"podcast|{url}|{url}";
        lib.Streams.Add(entry);
        _settings.Save();
        LoadPodcast(url, title =>
        {
            if (string.IsNullOrWhiteSpace(title)) return;
            int i = lib.Streams.IndexOf(entry);
            if (i >= 0) lib.Streams[i] = $"podcast|{title.Replace('|', '/')}|{url}";
        });
        RenderLibrary();
    }

    private UserPlaylist? FindPlaylist(string? name) =>
        name == null ? null : _settings.Library.Playlists.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private void CreatePlaylist(IEnumerable<string>? files)
    {
        var pl = NewPlaylistDialog.Ask(this, files);
        if (pl == null) return;
        var name = pl.Name;
        for (int n = 2; FindPlaylist(pl.Name) != null; n++) pl.Name = $"{name} ({n})";
        _settings.Library.Playlists.Add(pl);
        _settings.Save();
        if (_libMode != LibMode.Closed) RenderLibrary();
        ShowOsd($"Created playlist “{pl.Name}”");
    }

    private void MarkWatched(string path, bool on)
    {
        var w = _settings.Library.Watched;
        bool has = w.Contains(path, Ignore);
        if (on == has) return;
        if (on) w.Add(path);
        else w.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (w.Count > 5000) w.RemoveRange(0, w.Count - 5000);
        if (_libMode != LibMode.Closed && (_settings.Library.Sort is "watched" or "unwatched" || !RestyleLibraryRows(path)))
            RenderLibraryList();
    }

    private void ToggleFavorite(string key)
    {
        var f = _settings.Library.Favorites;
        if (f.RemoveAll(p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase)) == 0) f.Add(key);
    }

    private bool IsFavorite(string key) => _settings.Library.Favorites.Contains(key, Ignore);

    /// <summary>Attaches subtitle / audio files to media ("Add Subtitle Tracks"); several targets are matched by file name.</summary>
    private void AttachTracks(IReadOnlyList<string> targets, bool audio)
    {
        targets = targets.Where(p => !IsUrl(p) && MediaFormats.IsMedia(p)).ToList();
        if (targets.Count == 0) { ShowOsd("No media files to attach tracks to"); return; }
        var dlg = new OpenFileDialog
        {
            Multiselect = true, Title = audio ? "Add Audio Tracks" : "Add Subtitle Tracks",
            Filter = audio ? "Audio files|" + string.Join(";", MediaFormats.Audio.Select(x => "*" + x)) + "|All files|*.*"
                           : MediaFormats.SubtitleFilter,
            InitialDirectory = Path.GetDirectoryName(targets[0]), ClientGuid = PickerMemory.Tracks,
        };
        if (dlg.ShowDialog(this) != true) return;
        var map = audio ? _settings.ExtraAudio : _settings.ExtraSubtitles;
        int attached = 0;
        foreach (var track in dlg.FileNames)
        {
            var match = targets.Count == 1 ? targets[0] : BestMatch(track, targets);
            if (match == null) continue;
            if (!map.TryGetValue(match, out var list)) map[match] = list = [];
            if (!list.Contains(track, Ignore)) list.Add(track);
            attached++;
            if (string.Equals(match, _player.Current, StringComparison.OrdinalIgnoreCase))
            {
                if (audio) _player.Reload();
                else _player.AddSubtitle(track);
            }
        }
        _settings.Save();
        ShowOsd(attached == 0 ? "No matching media for those files" : $"Attached {attached} {(audio ? "audio" : "subtitle")} track{(attached == 1 ? "" : "s")}");
    }

    /// <summary>The media file whose name best matches a track file (shared prefix / episode code).</summary>
    private static string? BestMatch(string track, IReadOnlyList<string> media)
    {
        var stem = Path.GetFileNameWithoutExtension(track);
        var code = System.Text.RegularExpressions.Regex.Match(stem, @"[sS]\d{1,2}[eE]\d{1,3}").Value;
        string? best = null;
        int bestScore = 0;
        foreach (var m in media)
        {
            var ms = Path.GetFileNameWithoutExtension(m);
            int score = 0;
            if (stem.StartsWith(ms, StringComparison.OrdinalIgnoreCase)) score = 1000 + ms.Length;
            else if (code.Length > 0 && ms.Contains(code, StringComparison.OrdinalIgnoreCase)) score = 500;
            else
            {
                int i = 0;
                while (i < Math.Min(stem.Length, ms.Length) && char.ToLowerInvariant(stem[i]) == char.ToLowerInvariant(ms[i])) i++;
                score = i >= 4 ? i : 0;
            }
            if (score > bestScore) { bestScore = score; best = m; }
        }
        return best;
    }

    private void ExportPlaylist(UserPlaylist pl)
    {
        // Settings → Library → "Playlist file format" is offered first; the type picked in the dialog decides.
        (string Ext, string Filter)[] formats =
        [
            ("m3u8", "M3U8 playlist|*.m3u8"), ("xspf", "XSPF playlist|*.xspf"), ("html", "HTML page|*.html"),
        ];
        var preferred = G.Get("library.playlistformat").ToLowerInvariant();
        var ordered = formats.OrderBy(f => f.Ext == preferred ? 0 : 1).ToArray();
        var dlg = new SaveFileDialog
        {
            Title = "Export Playlist", FileName = string.Join("_", pl.Name.Split(Path.GetInvalidFileNameChars())) + "." + ordered[0].Ext,
            Filter = string.Join("|", ordered.Select(f => f.Filter)), AddExtension = true, DefaultExt = ordered[0].Ext,
            ClientGuid = PickerMemory.PlaylistExport,
        };
        if (dlg.ShowDialog(this) != true) return;
        var ext = Path.GetExtension(dlg.FileName).TrimStart('.').ToLowerInvariant();
        if (ext is not ("xspf" or "html" or "htm")) ext = dlg.FilterIndex >= 1 && dlg.FilterIndex <= ordered.Length ? ordered[dlg.FilterIndex - 1].Ext : "m3u8";
        string Name(string item) => IsUrl(item) ? item : Path.GetFileNameWithoutExtension(item);
        var sb = new StringBuilder();
        if (ext == "xspf")
        {
            var doc = new System.Xml.Linq.XDocument(new System.Xml.Linq.XDeclaration("1.0", "UTF-8", null));
            System.Xml.Linq.XNamespace ns = "http://xspf.org/ns/0/";
            doc.Add(new System.Xml.Linq.XElement(ns + "playlist", new System.Xml.Linq.XAttribute("version", "1"),
                new System.Xml.Linq.XElement(ns + "title", pl.Name),
                new System.Xml.Linq.XElement(ns + "trackList", pl.Items.Select(item => new System.Xml.Linq.XElement(ns + "track",
                    new System.Xml.Linq.XElement(ns + "location", IsUrl(item) ? item : new Uri(item).AbsoluteUri),
                    new System.Xml.Linq.XElement(ns + "title", Name(item)))))));
            sb.Append(doc.Declaration).Append('\n').Append(doc.Root);
        }
        else if (ext is "html" or "htm")
        {
            string H(string s) => System.Net.WebUtility.HtmlEncode(s);
            sb.Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>").Append(H(pl.Name)).Append("</title></head>\n<body>\n<h1>")
                .Append(H(pl.Name)).Append("</h1>\n<ol>\n");
            foreach (var item in pl.Items)
                sb.Append("<li><a href=\"").Append(H(IsUrl(item) ? item : new Uri(item).AbsoluteUri)).Append("\">").Append(H(Name(item))).Append("</a></li>\n");
            sb.Append("</ol>\n</body></html>\n");
        }
        else
        {
            sb.Append("#EXTM3U\n#PLAYLIST:").Append(pl.Name).Append('\n');
            foreach (var item in pl.Items)
            {
                sb.Append("#EXTINF:-1,").Append(Name(item)).Append('\n');
                sb.Append(item).Append('\n');
            }
        }
        try { File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(false)); ShowOsd("Playlist exported"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowOsd("The playlist could not be saved"); }
    }

    private static void ShowInExplorer(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- menus

    private void ShowAddMenu(FrameworkElement anchor, PlacementMode placement)
    {
        Kit.ToggleMenu(anchor, () =>
        {
            var menu = NewMenu(anchor, placement, 265);
            if (placement == PlacementMode.Right) { menu.HorizontalOffset = -8; menu.VerticalOffset = -6; }
            menu.Items.Add(Item("Add Video Folder", "menu-folder", null, AddVideoFolder));
            menu.Items.Add(Item("Add Music Folder", "menu-new-folder", null, AddMusicFolder));
            menu.Items.Add(Item("Add Network Stream", "menu-streaming", null, () => AddStreams("")));
            menu.Items.Add(Item("Add Podcast", "menu-streaming2", null, AddPodcast));
            menu.Items.Add(Item("Add Radio Station", "menu-audio", null, () => AddStreams("radio")));
            menu.Items.Add(Item("Add Live TV", "menu-video", null, AddTvSource));
            menu.Items.Add(Item("Create Playlist", "menu-playlist", null, () => CreatePlaylist(null)));
            return menu;
        });
    }

    private void ShowSortMenu(FrameworkElement anchor)
    {
        Kit.TogglePopup(anchor, () =>
        {
            var popup = Kit.OptionList(SortOptions.Select(o => (o.Name, o.Key == _settings.Library.Sort)).ToList(), 265, i =>
            {
                _settings.Library.Sort = SortOptions[i].Key;
                RenderLibrary();
            });
            popup.PlacementTarget = anchor;
            popup.Placement = PlacementMode.Bottom;
            popup.HorizontalOffset = -16;
            popup.VerticalOffset = 0;
            return popup;
        });
    }

    private void ShowViewMenu(FrameworkElement anchor)
    {
        Kit.TogglePopup(anchor, () =>
        {
            bool grid = _settings.Library.Grid;
            var popup = Kit.OptionList([("Grid View", grid), ("List View", !grid)], 220, i =>
            {
                _settings.Library.Grid = i == 0;
                if (_libMode == LibMode.Docked && i == 0) SetLibraryMode(LibMode.Full);
                else RenderLibrary();
            }, ["ui-grid", "ui-list"]);
            popup.PlacementTarget = anchor;
            popup.Placement = PlacementMode.Bottom;
            popup.HorizontalOffset = -16;
            return popup;
        });
    }

    /// <summary>The header "…": the open folder's / playlist's own menu, or library-wide actions.</summary>
    private void ShowLocationMenu(FrameworkElement anchor)
    {
        Kit.ToggleMenu(anchor, () =>
        {
            if (_libLoc.Kind == "folder" && _libLoc.Arg != null)
                return EntryMenu(FolderEntry(_libLoc.Arg), anchor, PlacementMode.Bottom);
            if (_libLoc.Kind == "playlist" && FindPlaylist(_libLoc.Arg) is { } pl)
                return EntryMenu(Cont(pl.Name, "ui-playlist-rail", _libLoc), anchor, PlacementMode.Bottom);
            var menu = NewMenu(anchor, PlacementMode.Bottom, 265);
            var items = VisibleEntries().Where(e => e.Kind is EntryKind.File or EntryKind.Stream).Select(e => e.Path!).ToList();
            menu.Items.Add(items.Count > 0 ? Item("Play All", "menu-play", null, () => _player.OpenAt(items, 0)) : Placeholder("Play All"));
            menu.Items.Add(items.Count > 0 ? Item("Add All to Queue", "menu-queue", null, () => _player.Enqueue(items)) : Placeholder("Add All to Queue"));
            menu.Items.Add(new Separator());
            AddLocationAddItems(menu.Items);
            menu.Items.Add(Item("Resync", "menu-refresh", null, ResyncLibrary));
            return menu;
        });
    }

    private void AddLocationAddItems(ItemCollection items)
    {
        switch (SectionOf(_libLoc))
        {
            case "music": items.Add(Item("Add Music Folder", "menu-new-folder", null, AddMusicFolder)); break;
            case "network":
                items.Add(Item("Add Network Stream", "menu-streaming", null, () => AddStreams(_libLoc.Kind == "radio" ? "radio" : "")));
                items.Add(Item("Add Podcast", "menu-streaming2", null, AddPodcast));
                break;
            case "tv": items.Add(Item("Add TV Source", "menu-add", null, AddTvSource)); break;
            case "playlists": items.Add(Item("Create Playlist", "menu-playlist", null, () => CreatePlaylist(null))); break;
            case "recent": items.Add(Item("Clear Recent", "menu-recent", null, () => { _settings.Recent.Clear(); RenderLibrary(); })); break;
            default: items.Add(Item("Add Video Folder", "menu-new-folder", null, AddVideoFolder)); break;
        }
    }

    private void ResyncLibrary()
    {
        _musicFiles = null;
        _podcastItems.Clear();
        ShellThumbnails.Clear();
        RenderLibrary();
        ShowOsd("Library resynced");
    }

    private void ShowEntryMenu(LibEntry e, FrameworkElement anchor, PlacementMode placement)
    {
        if (placement == PlacementMode.MousePoint) EntryMenu(e, anchor, placement).IsOpen = true;
        else Kit.ToggleMenu(anchor, () => EntryMenu(e, anchor, placement));
    }

    /// <summary>Figma context menus: folder (077), file (078) and playlist (079); streams and music groups get the file set.</summary>
    private ContextMenu EntryMenu(LibEntry e, FrameworkElement anchor, PlacementMode placement)
    {
        var menu = NewMenu(anchor, placement, 292);
        var lib = _settings.Library;
        if (e.Target?.Kind == "folder" && e.Path is { } folder)
        {
            menu.Items.Add(Item("Add File", "menu-add", null, () => AddFilesTo(folder)));
            menu.Items.Add(Item("Add Folder", "menu-new-folder", null, () => AddSubfolder(folder)));
            menu.Items.Add(Item("Edit Subtitle Tracks", "menu-subtitle", null, () => AttachTracks(MediaInFolderDeep(folder).ToList(), false)));
            menu.Items.Add(Item("Edit Audio Tracks", "menu-audio", null, () => AttachTracks(MediaInFolderDeep(folder).ToList(), true)));
            menu.Items.Add(Item("Resync", "menu-refresh", null, ResyncLibrary));
            menu.Items.Add(Item("Info", "menu-info", null, () => PropertiesDialog.Show(this, folder)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Play", "menu-play", null, () => _player.Open([folder])));
            menu.Items.Add(Item("Add to Queue", "menu-queue", null, () => _player.Enqueue([folder])));
            menu.Items.Add(Item("Show in File Explorer", "menu-folder", null, () => ShowInExplorer(folder)));
            bool root = lib.VideoFolders.Contains(folder, Ignore) || lib.MusicFolders.Contains(folder, Ignore);
            if (root)
                menu.Items.Add(Item("Remove from Library", "menu-quit", null, () =>
                {
                    lib.VideoFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
                    lib.MusicFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
                    _musicFiles = null;
                    if (_libLoc.Kind == "folder" && _libLoc.Arg != null && IsUnder(_libLoc.Arg, folder)) Navigate(new LibLoc(SectionOf(_libLoc) == "music" ? "songs" : "videos"));
                    else RenderLibrary();
                }));
            return menu;
        }

        if (e.Target?.Kind == "playlist" && FindPlaylist(e.Target.Arg) is { } pl)
        {
            var key = "playlist:" + pl.Name;
            menu.Items.Add(Item("Play", "menu-play", null, () => { if (pl.Items.Count > 0) _player.OpenAt(pl.Items.ToList(), 0); }));
            menu.Items.Add(Item(IsFavorite(key) ? "Unfavorite" : "Favorite", "menu-favorite", null, () => ToggleFavorite(key)));
            menu.Items.Add(Item("Shuffle", "menu-shuffle", null, () =>
            {
                if (pl.Items.Count == 0) return;
                _player.OpenAt(pl.Items.OrderBy(_ => Random.Shared.Next()).ToList(), 0);
            }));
            menu.Items.Add(Item("Export Playlist", "menu-save", null, () => ExportPlaylist(pl)));
            menu.Items.Add(Item("Add to Queue", "menu-queue", null, () => _player.Enqueue(pl.Items)));
            menu.Items.Add(Item("Add Subtitle Tracks", "menu-subtitle", null, () => AttachTracks(pl.Items, false)));
            menu.Items.Add(Item("Add Audio Tracks", "menu-audio", null, () => AttachTracks(pl.Items, true)));
            menu.Items.Add(Item("Properties & Metadata", "menu-info", null, () => { if (PropertiesDialog.ShowPlaylist(this, pl, _player)) RenderLibrary(); }));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Rename", "menu-paint", null, () =>
            {
                var name = InputDialog.Ask(this, "Rename Playlist", "Playlist name", "", "e.g., Favorite Videos", pl.Name);
                if (name == null || name == pl.Name) return;
                if (FindPlaylist(name) != null) { ShowOsd("A playlist with that name already exists"); return; }
                if (lib.PlaylistVisits.Remove(pl.Name, out var visits)) lib.PlaylistVisits[name] = visits;
                bool here = _libLoc.Kind == "playlist" && _libLoc.Arg == pl.Name;
                pl.Name = name;
                if (here) _libLoc = new LibLoc("playlist", name);
                RenderLibrary();
            }));
            menu.Items.Add(Item("Delete", "menu-quit", null, () =>
            {
                lib.Playlists.Remove(pl);
                lib.PlaylistVisits.Remove(pl.Name);
                if (_libLoc.Kind == "playlist" && _libLoc.Arg == pl.Name) Navigate(new LibLoc("playlists"));
                else RenderLibrary();
            }));
            return menu;
        }

        if (e.Target?.Kind == "podcast" && e.Path is { } feed)
        {
            menu.Items.Add(Item("Open", "menu-play", null, () => Navigate(e.Target)));
            menu.Items.Add(Item("Refresh", "menu-refresh", null, () => { _podcastItems.Remove(feed); LoadPodcast(feed); }));
            menu.Items.Add(Item("Copy Feed URL", "menu-link", null, () => Clipboard.SetText(feed)));
            menu.Items.Add(Item("Remove", "menu-quit", null, () =>
            {
                lib.Streams.RemoveAll(s => ParseStream(s) is var p && p.Category == "podcast" && p.Url == feed);
                RenderLibrary();
            }));
            return menu;
        }

        if (e.Kind == EntryKind.Container)
        {
            // Albums / artists / genres / built-in sections.
            var items = ItemsOf(e);
            menu.Items.Add(Item("Open", "menu-folder", null, () => Navigate(e.Target!)));
            menu.Items.Add(items.Count > 0 ? Item("Play", "menu-play", null, () => _player.OpenAt(items, 0)) : Placeholder("Play"));
            menu.Items.Add(items.Count > 0 ? Item("Add to Queue", "menu-queue", null, () => _player.Enqueue(items)) : Placeholder("Add to Queue"));
            menu.Items.Add(items.Count > 0 ? Item("Play Next", "menu-next", null, () => _player.PlayNext(items)) : Placeholder("Play Next"));
            if (items.Count > 0) menu.Items.Add(AddToPlaylistItem(items));
            return menu;
        }

        // File / stream (078).
        var path = e.Path!;
        bool local = !IsUrl(path);
        bool watched = lib.Watched.Contains(path, Ignore);
        menu.Items.Add(Item("Play", "menu-play", null, () => PlayFromList(VisibleEntries()
            .Where(x => x.Kind is EntryKind.File or EntryKind.Stream).Select(x => x.Path!).ToList(), path)));
        menu.Items.Add(Item(watched ? "Mark as Unwatched" : "Mark as Watched", "menu-check", null, () => MarkWatched(path, !watched)));
        menu.Items.Add(Item(IsFavorite(path) ? "Unfavorite" : "Favorite", "menu-favorite", null, () => ToggleFavorite(path)));
        menu.Items.Add(Item("Stream", "menu-streaming", null, () => ShowStreamOut(path)));
        menu.Items.Add(local ? Item("Convert", "menu-swap", null, () => ShowConvert([path])) : Placeholder("Convert"));
        menu.Items.Add(Item("Add to Queue", "menu-queue", null, () => _player.Enqueue([path])));
        menu.Items.Add(Item("Play Next", "menu-next", null, () => _player.PlayNext([path])));
        menu.Items.Add(AddToPlaylistItem([path]));
        if (local)
        {
            menu.Items.Add(Item("Show in File Explorer", "menu-folder", null, () => ShowInExplorer(path)));
            menu.Items.Add(Item("Go to Source", "menu-arrow-right", null, () =>
            {
                if (Path.GetDirectoryName(path) is { } dir) { _libSelectedPath = path; Navigate(new LibLoc("folder", dir)); _libSelectedPath = path; RenderLibraryList(); }
            }));
            menu.Items.Add(Item("Add Subtitle Tracks", "menu-subtitle", null, () => AttachTracks([path], false)));
            menu.Items.Add(Item("Add Audio Tracks", "menu-audio", null, () => AttachTracks([path], true)));
            menu.Items.Add(Item("Properties & Metadata", "menu-info", null, () => PropertiesDialog.Show(this, path)));
        }
        else
        {
            menu.Items.Add(Item("Copy Link", "menu-link", null, () => Clipboard.SetText(path)));
        }

        // Removing from the list that holds it.
        if (_libLoc.Kind == "playlist" && FindPlaylist(_libLoc.Arg) is { } holder)
            menu.Items.Add(Item("Remove from Playlist", "menu-quit", null, () =>
            {
                holder.Items.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                RenderLibrary();
            }));
        else if (_libLoc.Kind == "recent")
            menu.Items.Add(Item("Remove from Recent", "menu-quit", null, () =>
            {
                _settings.Recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                RenderLibrary();
            }));
        else if (!local && lib.Streams.Any(s => ParseStream(s).Url == path))
            menu.Items.Add(Item("Remove", "menu-quit", null, () =>
            {
                lib.Streams.RemoveAll(s => ParseStream(s).Url == path);
                RenderLibrary();
            }));
        return menu;
    }

    private MenuItem AddToPlaylistItem(IReadOnlyList<string> items)
    {
        var sub = Item("Add to Playlist", "menu-playlist", null, null);
        foreach (var pl in _settings.Library.Playlists)
        {
            var p = pl;
            sub.Items.Add(Item(p.Name, null, null, () =>
            {
                p.Items.AddRange(items.SelectMany(x => Directory.Exists(x) ? MediaInFolderDeep(x) : [x]));
                ShowOsd($"Added to “{p.Name}”");
                if (_libLoc.Kind is "playlist" or "playlists") RenderLibrary();
            }));
        }
        if (sub.Items.Count > 0) sub.Items.Add(new Separator());
        sub.Items.Add(Item("New Playlist…", "menu-add", null,
            () => CreatePlaylist(items.SelectMany(x => Directory.Exists(x) ? MediaInFolderDeep(x) : [x]).ToList())));
        return sub;
    }
}
