using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Full-window library (Figma 003/004), the mini player card that keeps playing in its corner (003, 081) and the
/// picture-in-picture window that is just that card, always on top.
/// </summary>
public partial class MainWindow
{
    private readonly List<UniformGrid> _libGrids = [];

    // ---------------------------------------------------------------- full window (003)

    private void RenderFull()
    {
        _libFull.Children.Clear();
        _libFull.ColumnDefinitions.Clear();
        _libFull.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(209) });
        _libFull.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Rail: #191919 r8 card, 46px rows, the open section in its filled ("-selected") icon.
        var section = SectionOf(_libLoc);
        var rows = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
        foreach (var (key, glyph, label) in RailSections)
        {
            var k = key;
            bool on = k == section;
            var g = new Grid { Height = 46 };
            var icon = Kit.Icon(on ? glyph + "-selected" : glyph);
            if (on && !SvgExists(glyph + "-selected")) icon.Glyph = glyph + "-active";
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.Margin = new Thickness(12, 0, 0, 0);
            g.Children.Add(icon);
            var t = Kit.Text(label, 15, on ? CrumbLast : Kit.Fg2);
            t.Margin = new Thickness(48, 0, 8, 0);
            g.Children.Add(t);
            Border? b = null;
            b = Kit.Clickable(g, () =>
            {
                if (k == "add") ShowAddMenu(b!, PlacementMode.Bottom);
                else Navigate(new LibLoc(k));
            }, 6, Kit.RowHover);
            b.Margin = new Thickness(6, 0, 6, 0);
            rows.Children.Add(b);
        }
        var rail = new Border
        {
            Margin = new Thickness(8, 2, 0, 8), Background = Kit.Raised, CornerRadius = new CornerRadius(8),
            Child = new ScrollViewer
            {
                Style = (Style)FindResource("PanelScroll"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows,
            },
        };
        _libFull.Children.Add(rail);

        var main = new Grid { Margin = new Thickness(28, 0, 20, 0) };
        Grid.SetColumn(main, 1);
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _libFull.Children.Add(main);

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.Children.Add(head);

        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-5, 0, 0, 0) };
        left.Children.Add(LibButton("ui-arrow-left", LibGoBack, "Back (Alt+Left)", _libBack.Count > 0, 34));
        var fwd = LibButton("ui-arrow-right", LibGoForward, "Forward (Alt+Right)", _libForward.Count > 0, 34);
        fwd.Margin = new Thickness(4, 0, 12, 0);
        left.Children.Add(fwd);
        var crumbs = Crumbs(full: true, 900);
        crumbs.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(crumbs);
        head.Children.Add(left);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 0, -5, 0) };
        Grid.SetColumn(right, 1);
        _libCount = Kit.Text("", 14, Kit.Fg3);
        _libCount.Margin = new Thickness(0, 0, 14, 0);
        right.Children.Add(_libCount);
        Border? sort = null, view = null, add = null, more = null;
        sort = LibButton(_settings.Library.Sort == LibraryPrefs.DefaultSort ? "ui-sort" : "ui-sort-active", () => ShowSortMenu(sort!), "Sort", size: 34);
        right.Children.Add(sort);
        view = LibButton(_settings.Library.Grid ? "ui-grid" : "ui-view", () => ShowViewMenu(view!), "View", size: 34);
        view.Margin = new Thickness(10, 0, 14, 0);
        right.Children.Add(view);
        if (_libLoc.Kind == "tv") sort.Visibility = view.Visibility = Visibility.Collapsed; // channels keep their list's order
        var search = SearchField(325, 35, withIcon: true);
        search.VerticalAlignment = VerticalAlignment.Center;
        right.Children.Add(search);
        add = LibButton("ui-add", () => ShowAddMenu(add!, PlacementMode.Bottom), "Add", size: 34);
        add.Margin = new Thickness(16, 0, 2, 0);
        right.Children.Add(add);
        more = LibButton("ui-more", () => ShowLocationMenu(more!), "More", size: 34);
        right.Children.Add(more);
        head.Children.Add(right);

        _libScroll = new ScrollViewer
        {
            Style = (Style)FindResource("PanelScroll"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, -14, 0),
        };
        _libScroll.SizeChanged += (_, _) => UpdateLibColumns();
        _libListHost = new ContentControl { Focusable = false, Margin = new Thickness(0, 0, 14, 0) };
        _libScroll.Content = _libListHost;
        Grid.SetRow(_libScroll, 1);
        main.Children.Add(_libScroll);
        RenderLibraryList(keepScroll: false);
    }

    private static readonly HashSet<string> KnownGlyphs = new(StringComparer.OrdinalIgnoreCase);

    private static bool SvgExists(string glyph)
    {
        if (KnownGlyphs.Count == 0)
            foreach (var g in new[] { "ui-home", "ui-videos", "ui-songs", "ui-streaming", "ui-tv", "ui-playlist-rail", "ui-recent", "ui-add" })
                KnownGlyphs.Add(g + "-selected");
        return KnownGlyphs.Contains(glyph);
    }

    private double LibListWidth => Math.Max(300, (_libScroll?.ActualWidth ?? 1400) - 14);

    private int LibColumns(bool grid) => grid
        ? Math.Max(2, (int)((LibListWidth + 20) / 250))
        : Math.Clamp((int)(LibListWidth / 400), 1, 6);

    private void UpdateLibColumns()
    {
        foreach (var g in _libGrids) g.Columns = LibColumns(_settings.Library.Grid && g.Tag is not "list");
    }

    /// <summary>Full-window content: list view as 42px rows in columns (003) or grid view as 16:9 tiles; Home keeps its sections.</summary>
    private FrameworkElement FullList(List<LibEntry> entries, IReadOnlyList<string> playable, int count)
    {
        _libGrids.Clear();
        bool grid = _settings.Library.Grid;
        var stack = new StackPanel { Margin = new Thickness(0, 24, 0, 24) };
        var block = new List<LibEntry>();
        bool firstHeader = true;
        bool homeRows = grid && _libLoc.Kind == "home" && _libSearch.Trim().Length == 0;
        string? section = null;

        void Flush()
        {
            var tiles = block.Where(e => e.Kind != EntryKind.Note).ToList();
            foreach (var n in block.Where(e => e.Kind == EntryKind.Note)) stack.Children.Add(NoteRow(n.Name));
            block.Clear();
            if (tiles.Count == 0) return;
            // Actions ("Add", "Create playlist") sit on their own line above the items in both views.
            var actions = tiles.Where(e => e.Kind == EntryKind.Action).ToList();
            var items = tiles.Where(e => e.Kind != EntryKind.Action).ToList();
            if (actions.Count > 0)
            {
                var ug = new UniformGrid { Columns = LibColumns(false), Tag = "list", Margin = new Thickness(0, 0, 0, grid ? 16 : 0) };
                foreach (var a in actions) ug.Children.Add(ListRow(a, playable, docked: false));
                _libGrids.Add(ug);
                stack.Children.Add(ug);
            }
            if (items.Count == 0) return;
            if (homeRows)
            {
                var row = new OneRowPanel { Gap = 20, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var e in items) row.Children.Add(HomeTile(e, playable, wide: section == "Continue Watching"));
                stack.Children.Add(row);
                return;
            }
            var g = new UniformGrid { Columns = LibColumns(grid), VerticalAlignment = VerticalAlignment.Top, Tag = grid ? "grid" : "list" };
            foreach (var e in items) g.Children.Add(grid ? GridTile(e, playable) : ListRow(e, playable, docked: false));
            _libGrids.Add(g);
            stack.Children.Add(g);
        }

        foreach (var e in entries)
        {
            if (e.Kind == EntryKind.Header)
            {
                Flush();
                section = e.Name;
                var h = SectionHeader(e, firstHeader, 0);
                h.HorizontalAlignment = HorizontalAlignment.Left;
                ((Border)h).Margin = new Thickness(-4, firstHeader ? 0 : 26, 0, 6);
                if (((Border)h).Child is Grid hg)
                {
                    hg.Children.OfType<TextBlock>().First().FontSize = 16;
                    hg.Children.OfType<TextBlock>().First().Margin = new Thickness(4, 0, 34, 0);
                }
                stack.Children.Add(h);
                firstHeader = false;
            }
            else block.Add(e);
        }
        Flush();
        if (_libSearch.Length > 0 && count == 0) stack.Children.Add(NoteRow($"No results for “{_libSearch.Trim()}”"));
        return stack;
    }

    /// <summary>Grid view tile: 16:9 thumbnail (folders / groups as a large icon), name and a secondary line.</summary>
    private FrameworkElement GridTile(LibEntry e, IReadOnlyList<string> playable)
    {
        _libRowsOnly = false; // tiles show playing / progress state of their own
        var lib = _settings.Library;
        bool current = e.Path != null && string.Equals(e.Path, _player.Current, StringComparison.OrdinalIgnoreCase);
        bool watched = e.Path != null && lib.Watched.Contains(e.Path, Ignore);
        var stack = new StackPanel();
        var art = new Grid();
        art.SizeChanged += (_, _) => art.Height = art.ActualWidth * 9 / 16;
        Border? shade = null;
        if (e.Kind == EntryKind.File && e.Path != null)
        {
            var host = new Border { CornerRadius = new CornerRadius(6), Background = ThumbFill, ClipToBounds = true };
            var inner = new Grid();
            var fallback = Kit.Icon(MediaFormats.IsAudio(e.Path) ? "ui-music" : "ui-video", 36);
            inner.Children.Add(fallback);
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            inner.Children.Add(img);
            host.Child = inner;
            art.Children.Add(host);
            art.SizeChanged += (_, _) => art.Clip = new RectangleGeometry(new Rect(0, 0, art.ActualWidth, art.ActualHeight), 6, 6);
            ShellThumbnails.Request(e.Path, 256, src =>
            {
                if (src == null) return;
                img.Source = src;
                fallback.Visibility = Visibility.Collapsed;
            });
            double progress = watched ? 1 : 0;
            if (!watched && _settings.ResumePositions.TryGetValue(e.Path, out var ms) && _player.DurationOf(e.Path) is long len && len > 0)
                progress = Math.Clamp((double)ms / len, 0, 1);
            if (progress > 0)
            {
                var track = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
                    Background = Kit.Frozen("#B3000000") };
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(progress, GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - progress, GridUnitType.Star) });
                track.Children.Add(new Border { Background = Kit.Accent });
                art.Children.Add(track);
            }
            var path = e.Path;
            shade = new Border
            {
                Background = ShadeFill, CornerRadius = new CornerRadius(6), Opacity = current ? 1 : 0, Cursor = Cursors.Hand,
                Child = Kit.Icon(current ? "ui-play-active" : "ui-play", 36),
            };
            shade.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; PlayFromList(playable, path); };
            art.Children.Add(shade);
        }
        else
        {
            art.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = ThumbFill });
            var glyph = Kit.Icon(current ? "ui-play-active" : e.Glyph, 44);
            art.Children.Add(glyph);
            if (e.Target?.Kind == "folder" && e.Path != null) FolderMosaic(art, glyph, e.Path);
        }
        stack.Children.Add(art);

        var name = Kit.Text(e.Name, 14, current ? Kit.Accent : watched ? Kit.Fg3 : Kit.Fg1);
        name.Margin = new Thickness(2, 10, 2, 0);
        stack.Children.Add(name);
        var secondary = e.Secondary ?? e.Kind switch
        {
            EntryKind.File when e.Path != null && _player.DurationOf(e.Path) is long d && d > 0 => FormatDuration(d),
            EntryKind.Container when e.Target?.Kind == "folder" => "Folder",
            EntryKind.Stream => "Stream",
            _ => null,
        };
        if (secondary != null)
        {
            var s = Kit.Text(secondary, 12, Kit.Fg3);
            s.Margin = new Thickness(2, 4, 2, 0);
            stack.Children.Add(s);
            if (e.Secondary == null && e.Target?.Kind == "folder" && e.Path != null)
                FolderCount(e.Path, n => s.Text = n == 0 ? "Empty folder" : $"{n} item{(n == 1 ? "" : "s")}");
        }

        var tile = new Border
        {
            Child = stack, Padding = new Thickness(8), Margin = new Thickness(0, 0, 4, 12), CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = e.Path,
        };
        ToolTipService.SetInitialShowDelay(tile, 900);
        tile.MouseEnter += (_, _) => { tile.Background = Kit.Raised; if (shade != null && !current) shade.Opacity = 1; };
        tile.MouseLeave += (_, _) =>
        {
            tile.Background = tile == _libSelectedRow ? Kit.Raised : Brushes.Transparent;
            if (shade != null && !current) shade.Opacity = 0;
        };
        WireRowInput(tile, e, playable);
        return tile;
    }

    private static readonly Brush HomeTileFill = Kit.Frozen("#171717");
    private static readonly Brush HomeFolderFill = Kit.Frozen("#1E1E1E");

    /// <summary>
    /// Home tile (007): 316x178 frames for videos (<paramref name="wide"/>, with a bare progress strip along the bottom),
    /// 200x200 covers for audio with the title over the artist, and 200x200 #1E1E1E squares with a centred icon for
    /// folders, playlists and artists. Radius 12; the name sits 10px below.
    /// </summary>
    private FrameworkElement HomeTile(LibEntry e, IReadOnlyList<string> playable, bool wide)
    {
        _libRowsOnly = false;
        bool current = e.Path != null && string.Equals(e.Path, _player.Current, StringComparison.OrdinalIgnoreCase);
        bool file = e.Kind == EntryKind.File && e.Path != null;
        bool audio = file && MediaFormats.IsAudio(e.Path!);
        double w = wide && !audio ? 316 : 200, h = wide && !audio ? 177.75 : 200;
        var art = new Grid { Width = w, Height = h, Clip = new RectangleGeometry(new Rect(0, 0, w, h), 12, 12) };
        Border? shade = null;
        string name = e.Name;
        string? secondary = null;
        if (file)
        {
            art.Children.Add(new Border { Background = HomeTileFill });
            var fallback = Kit.Icon(audio ? "ui-music" : "ui-video", 40);
            art.Children.Add(fallback);
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            art.Children.Add(img);
            ShellThumbnails.Request(e.Path!, 400, src =>
            {
                if (src == null) return;
                img.Source = src;
                fallback.Visibility = Visibility.Collapsed;
            });
            if (audio && MediaTags.Get(e.Path!) is { } tag)
            {
                if (tag.Title is { Length: > 0 } t) name = t;
                if (tag.Artist is { Length: > 0 } a) secondary = a;
            }
            if (!audio && _settings.ResumePositions.TryGetValue(e.Path!, out var ms) && _player.DurationOf(e.Path!) is long len && len > 0)
            {
                double progress = Math.Clamp((double)ms / len, 0, 1);
                art.Children.Add(new Border
                {
                    Background = Kit.Accent, Height = 4, Width = Math.Max(4, w * progress), IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                });
            }
            var path = e.Path!;
            shade = new Border
            {
                Background = ShadeFill, Opacity = current ? 1 : 0, Cursor = Cursors.Hand,
                Child = Kit.Icon(current ? "ui-play-active" : "ui-play", 40),
            };
            shade.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; PlayFromList(playable, path); };
            art.Children.Add(shade);
        }
        else
        {
            art.Children.Add(new Border { Background = HomeFolderFill });
            art.Children.Add(Kit.Icon(e.Glyph, 32));
        }

        var stack = new StackPanel { Width = w };
        stack.Children.Add(art);
        var title = Kit.Text(name, 14, current ? Kit.Accent : Kit.Fg1);
        title.Margin = new Thickness(0, 10, 0, 0);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        stack.Children.Add(title);
        if (secondary != null)
        {
            var s = Kit.Text(secondary, 12, Kit.Fg3);
            s.Margin = new Thickness(0, 4, 0, 0);
            s.TextTrimming = TextTrimming.CharacterEllipsis;
            stack.Children.Add(s);
        }

        var tile = new Border { Child = stack, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = e.Path };
        ToolTipService.SetInitialShowDelay(tile, 900);
        tile.MouseEnter += (_, _) => { if (shade != null && !current) shade.Opacity = 1; };
        tile.MouseLeave += (_, _) => { if (shade != null && !current) shade.Opacity = 0; };
        WireRowInput(tile, e, playable);
        return tile;
    }

    private static readonly Dictionary<string, (List<string> Media, int Count)> FolderPeek = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The first media in a folder and how many there are, read off the UI thread once and cached.</summary>
    private void PeekFolder(string folder, Action<List<string>, int> done)
    {
        lock (FolderPeek)
            if (FolderPeek.TryGetValue(folder, out var hit)) { done(hit.Media, hit.Count); return; }
        Task.Run(() =>
        {
            try
            {
                var all = PlayerService.MediaInFolder(folder).ToList();
                int subs = Directory.EnumerateDirectories(folder).Count();
                return (Media: all.Where(p => !MediaFormats.IsAudio(p)).Concat(all.Where(MediaFormats.IsAudio)).Take(4).ToList(), Count: all.Count + subs);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (Media: new List<string>(), Count: 0); }
        }).ContinueWith(t =>
        {
            var r = t.Result;
            lock (FolderPeek) FolderPeek[folder] = r;
            done(r.Media, r.Count);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void FolderCount(string folder, Action<int> done) => PeekFolder(folder, (_, n) => done(n));

    /// <summary>
    /// Folder tile art: up to four frames of what is inside in a 2x2 grid, with the folder glyph as a badge. It only
    /// replaces the plain folder once a real frame or cover arrives, so art-less folders (bare audio) stay clean.
    /// </summary>
    private void FolderMosaic(Grid art, FrameworkElement glyph, string folder) => PeekFolder(folder, (media, _) =>
    {
        if (media.Count == 0) return;
        var mosaic = new UniformGrid { Rows = 2, Columns = 2, Margin = new Thickness(-1) };
        void Show()
        {
            if (mosaic.Parent != null) return;
            art.Children.Insert(1, mosaic);
            art.SizeChanged += (_, _) => art.Clip = new RectangleGeometry(new Rect(0, 0, art.ActualWidth, art.ActualHeight), 6, 6);
            if (art.ActualWidth > 0) art.Clip = new RectangleGeometry(new Rect(0, 0, art.ActualWidth, art.ActualHeight), 6, 6);
            // The glyph becomes a small badge in the corner so the tile still reads as a folder.
            art.Children.Remove(glyph);
            art.Children.Add(new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Background = Kit.Frozen("#D90E0E0E"),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8),
                Child = Kit.Icon("ui-folder", 20),
            });
        }
        for (int i = 0; i < 4; i++)
        {
            var cell = new Border { Background = ThumbFill, Margin = new Thickness(1) };
            if (i < media.Count)
            {
                var path = media[i];
                var img = new Image { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                cell.Child = new Grid { Children = { Kit.Icon(MediaFormats.IsAudio(path) ? "ui-music" : "ui-video", 20), img } };
                ShellThumbnails.Request(path, 128, src =>
                {
                    if (src == null) return;
                    img.Source = src;
                    Show();
                });
            }
            mosaic.Children.Add(cell);
        }
    });

    private static string FormatDuration(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    // ---------------------------------------------------------------- mini player (003 / 081)

    private Border _miniCard = null!;
    private Grid _miniOverlay = null!;
    private Border _miniFill = null!, _miniKnob = null!;
    private Grid _miniTrack = null!;
    private TextBlock _miniTitle = null!, _miniFolder = null!, _miniArtist = null!;
    private Border _miniQueue = null!, _miniFolderLink = null!, _miniArtistLink = null!;
    private SvgIcon _miniPlayGlyph = null!;
    private StackPanel _miniControls = null!;
    private Border _miniClose = null!, _miniPop = null!;
    private bool _miniSeeking;

    private const double MiniTrackWidth = 372;

    private void InitMiniCard()
    {
        var canvas = new Canvas { Width = 390, Height = 338, ClipToBounds = true };

        _miniTrack = new Grid { Width = MiniTrackWidth, Height = 14.5, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        // A thin 4px line with the full 14.5px strip still hit-testable; the knob shows only while hovering or seeking.
        _miniTrack.Children.Add(new Border { Height = 4, Background = Kit.Frozen("#2A2A2A"), CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false });
        _miniFill = new Border { Height = 4, Background = Kit.Accent, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center, Width = 0, IsHitTestVisible = false };
        _miniTrack.Children.Add(_miniFill);
        _miniKnob = new Border
        {
            Width = 6, Height = 14.5, CornerRadius = new CornerRadius(3), Background = Kit.Accent, HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Hidden, IsHitTestVisible = false,
        };
        _miniTrack.Children.Add(_miniKnob);
        _miniTrack.MouseEnter += (_, _) => _miniKnob.Visibility = Visibility.Visible;
        _miniTrack.MouseLeave += (_, _) => { if (!_miniSeeking) _miniKnob.Visibility = Visibility.Hidden; };
        _miniTrack.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _miniSeeking = _miniTrack.CaptureMouse();
            MiniSeek(e.GetPosition(_miniTrack).X);
        };
        _miniTrack.MouseMove += (_, e) => { if (_miniSeeking) MiniSeek(e.GetPosition(_miniTrack).X); };
        _miniTrack.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _miniSeeking = false;
            _miniTrack.ReleaseMouseCapture();
            if (!_miniTrack.IsMouseOver) _miniKnob.Visibility = Visibility.Hidden;
        };
        Canvas.SetLeft(_miniTrack, 9);
        Canvas.SetTop(_miniTrack, 223);
        canvas.Children.Add(_miniTrack);

        _miniTitle = Kit.Text("", 16, Kit.Fg1);
        _miniTitle.Width = 356;
        _miniTitle.Height = 24;
        Canvas.SetLeft(_miniTitle, 17);
        Canvas.SetTop(_miniTitle, 259);
        canvas.Children.Add(_miniTitle);

        _miniFolderLink = MiniMeta("ui-folder", out _miniFolder);
        Canvas.SetLeft(_miniFolderLink, 10);
        Canvas.SetTop(_miniFolderLink, 296);
        canvas.Children.Add(_miniFolderLink);
        _miniArtistLink = MiniMeta("ui-artist", out _miniArtist);
        Canvas.SetTop(_miniArtistLink, 296);
        canvas.Children.Add(_miniArtistLink);
        _miniFolderLink.SizeChanged += (_, _) => Canvas.SetLeft(_miniArtistLink, 10 + _miniFolderLink.ActualWidth + 4);
        _miniFolderLink.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_player.Current is { } c && !IsUrl(c) && Path.GetDirectoryName(c) is { } dir)
            {
                if (_pip) ExitPip();
                _libSelectedPath = c;
                if (_libMode != LibMode.Full) SetLibraryMode(LibMode.Full);
                Navigate(new LibLoc("folder", dir));
            }
        };
        _miniArtistLink.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_player.Current is not { } c || IsUrl(c)) return;
            if (_pip) ExitPip();
            if (_libMode != LibMode.Full) SetLibraryMode(LibMode.Full);
            if (MediaTags.Get(c)?.Artist is { Length: > 0 } artist) Navigate(new LibLoc("artist", artist));
            else if (Path.GetDirectoryName(c) is { } dir) Navigate(new LibLoc("folder", dir));
        };

        _miniQueue = Kit.Clickable(Kit.Icon("ui-queue"), () => TogglePanel(PanelKind.Playlist, -1), 4, tip: "Queue");
        _miniQueue.Width = _miniQueue.Height = 30;
        Canvas.SetLeft(_miniQueue, 344);
        Canvas.SetTop(_miniQueue, 295);
        canvas.Children.Add(_miniQueue);

        _miniCard = new Border
        {
            Width = 390, Height = 338, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 7, 7), Background = (Brush)FindResource("Brush.BG.A3"), CornerRadius = new CornerRadius(14),
            Child = canvas, Visibility = Visibility.Collapsed,
        };
        System.Windows.Automation.AutomationProperties.SetName(_miniCard, "MiniPlayer");
        Grid.SetRow(_miniCard, 1);
        Grid.SetRowSpan(_miniCard, 2);
        Panel.SetZIndex(_miniCard, 21);
        _miniCard.MouseLeftButtonDown += (_, e) => PipDragArm(e);
        _miniCard.MouseMove += (_, e) => PipDragMove(e);
        _miniCard.PreviewMouseLeftButtonUp += (_, _) => _pipDragFrom = null;
        Root.Children.Add(_miniCard);

        // Hover controls over the video: close / pop out in the corners, transport in the middle.
        _miniOverlay = new Grid
        {
            Width = 372.5, Height = 208.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 15, 127.5), Background = Brushes.Transparent, Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(_miniOverlay, 1);
        Grid.SetRowSpan(_miniOverlay, 2);
        Panel.SetZIndex(_miniOverlay, 23);
        var shade = new Border { Background = ShadeFill, CornerRadius = new CornerRadius(6), Opacity = 0, IsHitTestVisible = false };
        _miniOverlay.Children.Add(shade);
        _miniClose = Kit.Clickable(Kit.Icon("ui-close"), MiniClose, 4, tip: "Close");
        _miniClose.HorizontalAlignment = HorizontalAlignment.Left;
        _miniClose.VerticalAlignment = VerticalAlignment.Top;
        _miniClose.Margin = new Thickness(8);
        _miniClose.Padding = new Thickness(3);
        _miniOverlay.Children.Add(_miniClose);
        _miniPop = Kit.Clickable(Kit.Icon("ui-open"), MiniPopOut, 4, tip: "Back to the player");
        _miniPop.HorizontalAlignment = HorizontalAlignment.Right;
        _miniPop.VerticalAlignment = VerticalAlignment.Top;
        _miniPop.Margin = new Thickness(8);
        _miniPop.Padding = new Thickness(3);
        _miniOverlay.Children.Add(_miniPop);
        _miniControls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var prev = Kit.Clickable(Kit.Icon("previous", 28), () => _player.Previous(), 6, tip: "Previous");
        prev.Padding = new Thickness(6);
        _miniPlayGlyph = Kit.Icon("ui-play", 36);
        var play = Kit.Clickable(_miniPlayGlyph, MiniPlay, 8, tip: "Play / Pause");
        play.Padding = new Thickness(8);
        play.Margin = new Thickness(18, 0, 18, 0);
        var next = Kit.Clickable(Kit.Icon("next", 28), () => _player.Next(), 6, tip: "Next");
        next.Padding = new Thickness(6);
        _miniControls.Children.Add(prev);
        _miniControls.Children.Add(play);
        _miniControls.Children.Add(next);
        _miniOverlay.Children.Add(_miniControls);
        foreach (UIElement c in new UIElement[] { _miniClose, _miniPop, _miniControls }) c.Opacity = 0;
        void Show(bool on)
        {
            shade.Opacity = on ? 1 : 0;
            foreach (UIElement c in new UIElement[] { _miniClose, _miniPop, _miniControls }) c.Opacity = on ? 1 : 0;
        }
        _miniOverlay.MouseEnter += (_, _) => Show(true);
        _miniOverlay.MouseLeave += (_, _) => Show(false);
        _miniOverlay.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { e.Handled = true; _pipDragFrom = null; MiniPopOut(); }
            else PipDragArm(e);
        };
        _miniOverlay.MouseMove += (_, e) => PipDragMove(e);
        _miniOverlay.PreviewMouseLeftButtonUp += (_, _) => _pipDragFrom = null;
        Root.Children.Add(_miniOverlay);

        _player.TimeChanged += (_, _) => UpdateMiniProgress();
        _player.LengthChanged += (_, _) => UpdateMiniProgress();
        _player.StateChanged += (_, _) => UpdateMiniCard();
        _player.CurrentChanged += (_, _) => UpdateMiniCard();
    }

    private Border MiniMeta(string glyph, out TextBlock text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Kit.Icon(glyph));
        text = Kit.Text("", 16, Kit.Fg2);
        text.Margin = new Thickness(8, 0, 2, 0);
        text.MaxWidth = 120;
        row.Children.Add(text);
        var b = Kit.Clickable(row, () => { }, 4);
        b.Padding = new Thickness(4, 3, 4, 3);
        return b;
    }

    private void MiniSeek(double x)
    {
        if (!_player.IsSeekable) return;
        _player.SeekTo(Math.Clamp(x / MiniTrackWidth, 0, 1));
        UpdateMiniProgress(Math.Clamp(x / MiniTrackWidth, 0, 1));
    }

    private void UpdateMiniProgress(double? at = null)
    {
        if (_miniCard.Visibility != Visibility.Visible) return;
        double p = at ?? (_length > 0 ? Math.Clamp((double)_time / _length, 0, 1) : 0);
        _miniFill.Width = MiniTrackWidth * p;
        _miniKnob.Margin = new Thickness(Math.Clamp(MiniTrackWidth * p - 3, 0, MiniTrackWidth - 6), 0, 0, 0);
    }

    private void MiniPlay()
    {
        if (_player.State == PlaybackState.Ended && _player.Index >= 0) _player.PlayAt(_player.Index);
        else _player.TogglePlay();
    }

    // The mini player window is dragged by its card. The drag starts once the pointer moves, not on press: DragMove
    // swallows the button release, which would stop the card's buttons and links from ever being clicked.
    private Point? _pipDragFrom;

    private void PipDragArm(MouseButtonEventArgs e)
    {
        if (_pip && e.ButtonState == MouseButtonState.Pressed && e.ClickCount == 1) _pipDragFrom = e.GetPosition(this);
    }

    private void PipDragMove(MouseEventArgs e)
    {
        if (_pipDragFrom is not { } from) return;
        if (!_pip || e.LeftButton != MouseButtonState.Pressed) { _pipDragFrom = null; return; }
        var d = e.GetPosition(this) - from;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pipDragFrom = null;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void MiniClose()
    {
        if (_pip) ExitPip();
        else _player.Stop();
        UpdateMiniCard();
    }

    private void MiniPopOut()
    {
        if (_pip) { ExitPip(); return; }
        SetLibraryMode(_settings.Library.Open ? LibMode.Docked : LibMode.Closed);
    }

    private void UpdateMiniCard()
    {
        if (_miniCard == null) return;
        bool show = !_fullscreen && (_pip || (_libMode == LibMode.Full && _player.Current != null));
        _miniCard.Visibility = _miniOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_libMode == LibMode.Full && !_pip && !_fullscreen) Video.Visibility = show ? Visibility.Visible : Visibility.Hidden;
        else Video.Visibility = Visibility.Visible;
        _miniQueue.Visibility = _pip ? Visibility.Collapsed : Visibility.Visible;
        if (_sleepPill != null && _sleepPill.Visibility == Visibility.Visible) PlaceSleepPill();
        if (!show) return;

        var cur = _player.Current;
        _miniTitle.Text = cur == null ? "Nothing playing" : PlayerService.DisplayName(cur);
        _miniTitle.FontFamily = Kit.FontFor(_miniTitle.Text);
        var folder = cur != null && !IsUrl(cur) ? FolderName(Path.GetDirectoryName(cur) ?? "") : cur != null && Uri.TryCreate(cur, UriKind.Absolute, out var u) ? u.Host : "";
        _miniFolder.Text = folder;
        // Only a real tagged artist; repeating the folder name as a second chip said the same thing twice.
        var artist = cur != null && !IsUrl(cur) && MediaTags.Get(cur)?.Artist is { Length: > 0 } a ? a : "";
        _miniArtist.Text = artist;
        _miniFolderLink.Visibility = folder.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _miniArtistLink.Visibility = artist.Length > 0 && !string.Equals(artist, folder, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        _miniPlayGlyph.Glyph = _player.State switch
        {
            PlaybackState.Playing or PlaybackState.Opening => "ui-pause",
            PlaybackState.Ended => "ui-replay",
            _ => "ui-play",
        };
        if (_miniQueue.Child is SvgIcon q) q.Glyph = _panel == PanelKind.Playlist ? "ui-queue-active" : "ui-queue";
        UpdateMiniProgress();
    }

    // ---------------------------------------------------------------- picture in picture

    private bool _pip;
    private Rect _pipRestore;
    private WindowState _pipRestoreState;
    private double _pipMinWidth, _pipMinHeight;

    private void PipButton_Click(object sender, RoutedEventArgs e) => TogglePip();

    private void TogglePip()
    {
        Usage.Count("picture-in-picture");
        if (_pip) ExitPip();
        else EnterPip();
    }

    /// <summary>Shrinks the window to the mini player card, docked bottom-right of the work area and kept on top.</summary>
    private void EnterPip()
    {
        if (_pip) return;
        if (_fullscreen) ToggleFullscreen();
        if (_uiHidden) ToggleHideUi();
        ClosePanel();
        SuspendLibrary();
        _pipRestoreState = WindowState;
        _pipRestore = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _pipMinWidth = MinWidth;
        _pipMinHeight = MinHeight;
        _pip = true;

        if (WindowChrome.GetWindowChrome(this) is { } chrome) chrome.CaptionHeight = 0;
        Root.RowDefinitions[0].Height = new GridLength(0);
        Root.RowDefinitions[2].Height = new GridLength(0);
        TopBar.Visibility = ControlsBar.Visibility = Visibility.Collapsed;
        WindowState = WindowState.Normal;
        MinWidth = 300;
        MinHeight = 240;
        var work = SystemParameters.WorkArea;
        Width = 404;
        Height = 352;
        Left = work.Right - Width - 16;
        Top = work.Bottom - Height - 16;
        ApplyTopmost();
        if (PipButton.Content is SvgIcon g) g.Glyph = "ui-pip";
        PlaceVideo();
        PlacePanelHost();
        UpdateMiniCard();
    }

    private void ExitPip()
    {
        if (!_pip) return;
        _pip = false;
        if (WindowChrome.GetWindowChrome(this) is { } chrome) chrome.CaptionHeight = 46;
        Root.RowDefinitions[0].Height = new GridLength(46);
        Root.RowDefinitions[2].Height = new GridLength(BottomBarHeight);
        TopBar.Visibility = ControlsBar.Visibility = Visibility.Visible;
        ApplyTopmost();
        MinWidth = _pipMinWidth;
        MinHeight = _pipMinHeight;
        if (!_pipRestore.IsEmpty && _pipRestore.Width > 0)
        {
            Left = _pipRestore.Left;
            Top = _pipRestore.Top;
            Width = _pipRestore.Width;
            Height = _pipRestore.Height;
        }
        WindowState = _pipRestoreState == WindowState.Minimized ? WindowState.Normal : _pipRestoreState;
        PlaceVideo();
        PlacePanelHost();
        UpdateMiniCard();
        ResumeLibrary();
    }
}
