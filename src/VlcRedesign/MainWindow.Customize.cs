using System.Windows.Threading;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Customize Player (Figma 013–021): the top and bottom bars are built from <see cref="PlayerLayout"/> zones, and an
/// in-window palette lets items be dragged between zones, re-ordered, added and removed, with a live preview.
/// </summary>
public partial class MainWindow
{
    private sealed record CzItem(string Id, string Label, string? Glyph);

    private sealed record CzDrag(string Id, string? Zone, int Index);

    private sealed class CzZone(string key, bool top, HorizontalAlignment align)
    {
        public string Key { get; } = key;
        public bool Top { get; } = top;
        public HorizontalAlignment Align { get; } = align;
        public Grid Host { get; } = new() { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Stretch };
        public Grid Items { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
        public Rectangle Outline { get; } = CzDashed(-5, -3);
    }

    /// <summary>The palette, in the order of Figma frame 013.</summary>
    private static readonly CzItem[] CzPalette = [.. CzAll.Where(i => SystemFeatures.NativeVideo || i.Id != "hdr")];

    private static CzItem[] CzAll =>
    [
        new("spacer", "Spacer", null), new("divider", "Divider", "divider"), new("speed", "Playback Speed", "ui-speed"),
        new("fwd10", "Forward 10s", "cz-forward10"), new("back10", "Backward 10s", "cz-backward10"),
        new("fwd15", "Forward 15s", "cz-forward15"), new("back15", "Backward 15s", "cz-backward15"),
        new("stop", "Stop", "ui-stop"), new("repeat", "Repeat", "ui-repeat-right"),
        new("shuffle", "Shuffle", "ui-shuffle-right"), new("record", "Record", "ui-record"),
        new("snapshot", "Snapshot", "ui-snapshot"), new("pip", "Picture in Picture", "ui-pip"),
        new("hdr", "HDR", "cz-hdr"), new("zoom", "Zoom", "cz-zoom"), new("rightsidebar", "Right Sidebar", "cz-right-sidebar"),
        new("quit", "Quit VLC", "cz-quit"), new("vlcsettings", "VLC Settings", "ui-settings"),
        new("home", "Go Home", "ui-home"), new("thumbnail", "Thumbnail", null), new("filename", "File Name", "ui-info"),
        new("artist", "Artist Name", "ui-info"), new("foldername", "Folder Name", "ui-info"),
        new("playlistname", "Playlist Name", "ui-info"), new("properties", "Properties", "ui-info"),
        new("replay", "Replay", "ui-replay"), new("chapters", "Chapters", "ui-chapters"),
        new("favorite", "Favorite", "ui-favorite"), new("bookmark", "Bookmark", "ui-bookmark"),
        new("bookmarks", "Bookmarks", "ui-bookmarks"), new("playlists", "Playlists", "ui-lists"),
        new("prevframe", "Previous Frame", "ui-frame-prev"), new("nextframe", "Next Frame", "ui-frame-next"),
        new("abloop", "A-B Loop", "ui-ab-loop"), new("cast", "Play on a Device", "ui-cast"), new("lyrics", "Lyrics", "ui-lyrics"),
    ];

    /// <summary>Built-in items; once removed from the bars they show up at the end of the palette.</summary>
    private static readonly CzItem[] CzCoreItems =
    [
        new("more", "Main Menu", "more"), new("sidebar", "Library", "sidebar"), new("folder", "Folder", "folder"),
        new("title", "Title", "ui-info"), new("prev", "Previous", "previous"), new("play", "Play / Pause", "play"),
        new("next", "Next", "next"), new("volume", "Volume", "volume"), new("audio", "Audio Track", "audio-track"),
        new("subtitles", "Subtitles", "subtitles"), new("playback", "Playback Settings", "playback-settings"),
        new("playlist", "Playlist", "playlist"), new("fullscreen", "Fullscreen", "fullscreen"),
    ];

    private static readonly HashSet<string> CzRepeatable = ["spacer", "divider"];
    private static readonly HashSet<string> CzWindowButtons = ["minimize", "maximize", "close"];
    private static readonly Brush CzDash = Kit.Frozen("#6B6B6B");

    private readonly Dictionary<string, CzZone> _czZones = new();
    private readonly Dictionary<string, Grid> _czSlots = new();
    private readonly List<Grid> _czSpares = [];
    private readonly Dictionary<string, Button> _czButtons = new();
    private readonly Dictionary<string, TextBlock> _czTexts = new();
    private Image _czThumb = null!;
    private TextBlock? _czSpeedText;
    private Grid _czMainRow = null!;
    private RowDefinition _czSeekRowDef = null!;
    private PlayerLayout _layout = new();
    private bool _customizing;
    private PlayerLayout _czWorking = null!;
    private Grid? _czOverlay;
    private WrapPanel _czPalette = null!;
    private Border _czSaveButton = null!;
    private TextBlock _czSaveText = null!;
    private Border _czPaletteDrop = null!;
    private LibMode _czLibRestore;
    private Point _czDownAt;
    private Func<CzDrag>? _czPending;

    /// <summary>Height of the controls area: one 54px row, plus the separate seek row when it's in use.</summary>
    private double BottomBarHeight => _czSeekRowDef.Height.Value + 54;

    private static Rectangle CzDashed(double h = -2, double v = -2) => new()
    {
        Stroke = CzDash, StrokeThickness = 1, StrokeDashArray = [3, 3], Fill = Brushes.Transparent, RadiusX = 2, RadiusY = 2,
        Margin = new Thickness(h, v, h, v), Visibility = Visibility.Collapsed, SnapsToDevicePixels = true,
    };

    // ------------------------------------------------------------------ bars

    private void InitCustomize()
    {
        var topLeft = (StackPanel)MoreButton.Parent;
        var topRight = (StackPanel)MinimizeButton.Parent;
        var logo = (FrameworkElement)topLeft.Children[0];
        var transport = (StackPanel)PlayButton.Parent;
        var tracks = (StackPanel)AudioTrackButton.Parent;
        var seekGroup = (Grid)Seek.Parent;
        var volumeGroup = (StackPanel)Volume.Parent;
        var bottomInner = (Grid)seekGroup.Parent;
        foreach (var p in new Panel[] { topLeft, topRight, transport, tracks, bottomInner, TopBar, ControlsBar }) p.Children.Clear();

        MoreButton.Margin = SidebarButton.Margin = SubtitlesButton.Margin = PlaybackSettingsButton.Margin = new Thickness(0);
        logo.Margin = new Thickness(0, 0, 7, 0);
        TitleText.Margin = new Thickness(0);
        TitleText.VerticalAlignment = VerticalAlignment.Center;
        seekGroup.VerticalAlignment = VerticalAlignment.Stretch;

        var elements = new Dictionary<string, FrameworkElement>
        {
            ["more"] = MoreButton, ["sidebar"] = SidebarButton, ["divider"] = TopDivider, ["folder"] = FolderButton,
            ["title"] = TitleText, ["minimize"] = MinimizeButton, ["pip"] = PipButton, ["maximize"] = MaximizeButton,
            ["fullscreen"] = FullscreenButton, ["close"] = CloseButton, ["prev"] = PreviousButton, ["play"] = PlayButton,
            ["next"] = NextButton, ["seek"] = seekGroup, ["volume"] = volumeGroup, ["audio"] = AudioTrackButton,
            ["subtitles"] = SubtitlesButton, ["playback"] = PlaybackSettingsButton, ["playlist"] = PlaylistButton,
        };
        foreach (var item in CzPalette)
            if (!CzRepeatable.Contains(item.Id) && !elements.ContainsKey(item.Id)) elements[item.Id] = CzCreate(item);
        foreach (var (id, el) in elements) _czSlots[id] = CzSlot(id, el);
        // The full library hides the folder controls; extra dividers follow the first one.
        foreach (var id in new[] { "sidebar", "folder" })
            _czSlots[id].SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = elements[id] });

        // Top bar: [logo + left zone] [centre zone] [right zone] with equal sides so the title stays centred.
        // 46px row, 30px items (the same box as the toolbar buttons): 8px above and below so the bar reads evenly padded.
        var bar = new Grid { Margin = new Thickness(6, 8, 6, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new DockPanel();
        DockPanel.SetDock(logo, Dock.Left);
        left.Children.Add(logo);
        left.Children.Add(CzAddZone("TopLeft", true, HorizontalAlignment.Left).Host);
        var center = CzAddZone("TopCenter", true, HorizontalAlignment.Center).Host;
        center.Margin = new Thickness(10, 0, 10, 0);
        Grid.SetColumn(center, 1);
        var right = CzAddZone("TopRight", true, HorizontalAlignment.Right).Host;
        Grid.SetColumn(right, 2);
        bar.Children.Add(left);
        bar.Children.Add(center);
        bar.Children.Add(right);
        bar.SizeChanged += (_, _) => TitleText.MaxWidth = Math.Max(60, bar.ActualWidth * 0.4);
        TopBar.Children.Add(bar);

        // Controls: an optional full-width seek row above the main row (frame 016).
        var rows = new Grid();
        _czSeekRowDef = new RowDefinition { Height = new GridLength(0) };
        rows.RowDefinitions.Add(_czSeekRowDef);
        rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(54) });
        var seekRow = CzAddZone("SeekRow", false, HorizontalAlignment.Left).Host;
        seekRow.Margin = new Thickness(20, 11, 20, 11);
        rows.Children.Add(seekRow);
        _czMainRow = new Grid { Margin = new Thickness(20, 11, 20, 11) };
        Grid.SetRow(_czMainRow, 1);
        foreach (var w in new[] { 1.0, 0, 1, 0, 1 })
            _czMainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(20) : GridLength.Auto });
        foreach (var (key, align, col) in new[] { ("BottomLeft", HorizontalAlignment.Left, 0), ("BottomCenter", HorizontalAlignment.Center, 2), ("BottomRight", HorizontalAlignment.Right, 4) })
        {
            var host = CzAddZone(key, false, align).Host;
            Grid.SetColumn(host, col);
            _czMainRow.Children.Add(host);
        }
        rows.Children.Add(_czMainRow);
        ControlsBar.Children.Add(rows);

        _layout = _settings.Layout ?? new PlayerLayout();
        CzSanitize(_layout);
        _settings.Layout = _layout;
        ApplyLayout(_layout);
        _player.CurrentChanged += (_, _) => Dispatcher.BeginInvoke(RefreshCzItems);
        _player.StateChanged += (_, _) => Dispatcher.BeginInvoke(RefreshCzItems);
    }

    private static void CzSanitize(PlayerLayout layout)
    {
        var known = new HashSet<string>(CzPalette.Select(i => i.Id).Concat(CzCoreItems.Select(i => i.Id)).Concat(CzWindowButtons)) { "seek" };
        layout.Sanitize(known, CzRepeatable);
    }

    private CzZone CzAddZone(string key, bool top, HorizontalAlignment align)
    {
        var zone = new CzZone(key, top, align);
        zone.Host.Children.Add(zone.Outline);
        zone.Host.Children.Add(zone.Items);
        zone.Host.DragEnter += (_, e) => CzDragOver(zone, e);
        zone.Host.DragOver += (_, e) => CzDragOver(zone, e);
        zone.Host.DragLeave += (_, _) => CzShowChrome();
        zone.Host.Drop += (_, e) => CzDrop(zone, e);
        _czZones[key] = zone;
        return zone;
    }

    /// <summary>Wraps a bar item with the dashed outline that grabs it while customizing.</summary>
    private Grid CzSlot(string id, FrameworkElement content)
    {
        var slot = new Grid { Tag = id, VerticalAlignment = id == "seek" ? VerticalAlignment.Stretch : VerticalAlignment.Center };
        slot.Children.Add(content);
        var grab = CzDashed();
        grab.Cursor = Cursors.SizeAll;
        WindowChrome.SetIsHitTestVisibleInChrome(grab, true);
        grab.MouseLeftButtonDown += (_, e) =>
        {
            var zone = _czZones.Values.FirstOrDefault(z => z.Items.Children.Contains(slot));
            if (zone == null) return;
            int index = zone.Items.Children.IndexOf(slot);
            CzArm(grab, e, () => new CzDrag(id, zone.Key, index));
        };
        grab.MouseMove += (_, e) => CzMaybeDrag(grab, e);
        slot.Children.Add(grab);
        return slot;
    }

    private Grid CzSpare(string id)
    {
        FrameworkElement content = id == "divider"
            ? new Border { Padding = new Thickness(0, 2, 0, 2), Child = new SvgIcon { Glyph = "divider" } }
            : new Border { Width = 24, Height = 28 };
        var slot = CzSlot(id, content);
        if (id == "divider") slot.SetBinding(VisibilityProperty, new Binding(nameof(Visibility)) { Source = TopDivider });
        return slot;
    }

    private static List<string> CzList(PlayerLayout l, string key) => key switch
    {
        "TopLeft" => l.TopLeft, "TopCenter" => l.TopCenter, "TopRight" => l.TopRight, "SeekRow" => l.SeekRow,
        "BottomLeft" => l.BottomLeft, "BottomCenter" => l.BottomCenter, _ => l.BottomRight,
    };

    private static readonly HashSet<string> CzTransport = ["prev", "play", "next"];

    private static double CzGap(bool top, string zone, string a, string b)
    {
        if (top) return a == "divider" || b == "divider" || zone == "TopRight" ? 0 : 10;
        if (CzTransport.Contains(a) && CzTransport.Contains(b)) return 0;
        if (a == "divider" || b == "divider") return 10;
        bool Small(string id) => !CzTransport.Contains(id) && id is not ("seek" or "volume" or "title" or "spacer" or "thumbnail")
            && !id.EndsWith("name");
        return Small(a) && Small(b) && b != "playlist" ? 12 : 20;
    }

    /// <summary>Lays the bars out from <paramref name="layout"/>.</summary>
    private void ApplyLayout(PlayerLayout layout)
    {
        foreach (var zone in _czZones.Values)
        {
            zone.Items.Children.Clear();
            zone.Items.ColumnDefinitions.Clear();
        }
        int spare = 0;
        foreach (var zone in _czZones.Values)
        {
            var ids = CzList(layout, zone.Key);
            string? prev = null;
            foreach (var id in ids)
            {
                Grid slot;
                if (CzRepeatable.Contains(id) && !(id == "divider" && _czSlots["divider"].Parent == null))
                {
                    while (_czSpares.Count <= spare) _czSpares.Add(new Grid());
                    if (_czSpares[spare].Tag as string != id) _czSpares[spare] = CzSpare(id);
                    slot = _czSpares[spare++];
                    if (slot.Parent is Panel old) old.Children.Remove(slot);
                }
                else if (!_czSlots.TryGetValue(id, out slot!)) continue;
                zone.Items.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = id == "seek" ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                });
                Grid.SetColumn(slot, zone.Items.Children.Count);
                slot.Margin = new Thickness(prev == null ? 0 : CzGap(zone.Top, zone.Key, prev, id), 0, 0, 0);
                zone.Items.Children.Add(slot);
                prev = id;
            }
            bool stretch = ids.Contains("seek");
            zone.Items.HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : zone.Align;
            zone.Items.VerticalAlignment = stretch ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        }

        bool seekInRow = layout.BottomCenter.Contains("seek");
        var side = seekInRow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _czMainRow.ColumnDefinitions[0].Width = _czMainRow.ColumnDefinitions[4].Width = side;
        _czMainRow.ColumnDefinitions[2].Width = seekInRow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        _czSeekRowDef.Height = new GridLength(layout.SeekRow.Count > 0 || _customizing ? 54 : 0);
        if (!_pip) Root.RowDefinitions[2].Height = new GridLength(BottomBarHeight);
        CzShowChrome();
        RefreshCzItems();
    }

    /// <summary>Dashed outlines and the drop targets exist only while customizing.</summary>
    private void CzShowChrome()
    {
        var vis = _customizing ? Visibility.Visible : Visibility.Collapsed;
        foreach (var zone in _czZones.Values)
        {
            // Top-bar zones only show their outline when empty (frame 013); the bottom ones always do (frame 016).
            zone.Outline.Visibility = _customizing && (!zone.Top || zone.Items.Children.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
            zone.Outline.Stroke = CzDash;
            zone.Host.AllowDrop = _customizing;
            zone.Host.MinWidth = _customizing ? 60 : 0;
            zone.Host.MinHeight = _customizing ? 28 : 0;
            WindowChrome.SetIsHitTestVisibleInChrome(zone.Host, _customizing);
            foreach (var slot in zone.Items.Children.OfType<Grid>())
                slot.Children[^1].Visibility = vis;
        }
    }

    // ------------------------------------------------------------------ palette items in the bars

    private FrameworkElement CzCreate(CzItem item)
    {
        if (item.Id is "filename" or "artist" or "foldername" or "playlistname")
        {
            var text = new TextBlock
            {
                Style = (Style)FindResource("BarText"), MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, ToolTip = item.Label,
            };
            _czTexts[item.Id] = text;
            return new Border { Padding = new Thickness(4, 0, 4, 0), Height = 28, Background = Brushes.Transparent, Child = text };
        }
        if (item.Id == "thumbnail")
        {
            _czThumb = new Image { Stretch = Stretch.UniformToFill };
            return new Border
            {
                Width = 50, Height = 28, CornerRadius = new CornerRadius(3), ClipToBounds = true,
                Background = Kit.Frozen("#3A3A3A"), Child = _czThumb, ToolTip = "Thumbnail",
            };
        }
        var button = new Button
        {
            Style = (Style)FindResource("IconWrapper"), ToolTip = item.Label, Content = new SvgIcon { Glyph = item.Glyph },
        };
        if (item.Id == "speed")
        {
            // The current rate, tucked into the button's bottom-right corner on a bar-coloured pill that cuts the icon.
            _czSpeedText = new TextBlock { FontFamily = Kit.Inter, FontSize = 9, FontWeight = FontWeights.SemiBold, LineHeight = 10, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
            var badge = new Border
            {
                Background = (Brush)FindResource("Brush.BG.A3"), CornerRadius = new CornerRadius(3), Padding = new Thickness(2, 0, 2, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -3, -3), IsHitTestVisible = false, Child = _czSpeedText,
            };
            button.Content = new Grid { Children = { new SvgIcon { Glyph = item.Glyph }, badge } };
            _player.RateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateSpeedBadge);
            UpdateSpeedBadge();
        }
        button.Click += (_, _) => CzRun(item.Id, button);
        _czButtons[item.Id] = button;
        if (item.Id is "repeat" or "shuffle") UpdateModeButtons();
        return button;
    }

    private void CzRun(string id, Button button)
    {
        if (_customizing) return;
        var cur = _player.Current;
        switch (id)
        {
            case "speed":
                Kit.ToggleMenu(button, () =>
                {
                    var menu = NewMenu(button, System.Windows.Controls.Primitives.PlacementMode.Top, 160);
                    foreach (var r in new[] { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f, 3f })
                    {
                        var rate = r;
                        menu.Items.Add(Item(r == 1f ? "Normal" : $"{r:0.##}×", null, null, () => _player.Rate = rate,
                            check: Math.Abs(_player.Rate - r) < 0.01f));
                    }
                    return menu;
                });
                break;
            case "fwd10": SkipBy(10_000); break;
            case "back10": SkipBy(-10_000); break;
            case "fwd15": SkipBy(15_000); break;
            case "back15": SkipBy(-15_000); break;
            case "stop": _player.Stop(); break;
            case "repeat": CycleRepeat(); break;
            case "shuffle": ToggleShuffle(); break;
            case "record": ToggleRecord(); break;
            case "snapshot": TakeSnapshot(); break;
            case "pip": TogglePip(); break;
            case "hdr":
                SetHdr((_settings.Video.HdrOutput + 1) % HdrNames.Length);
                ShowOsd("HDR: " + HdrNames[_settings.Video.HdrOutput]);
                if (_panel != PanelKind.None) BuildPanel(keepScroll: true);
                break;
            case "zoom":
                _settings.Video.Zoom = (_settings.Video.Zoom + 1) % ZoomNames.Length;
                ApplyVideoView();
                ShowOsd("Zoom: " + ZoomNames[_settings.Video.Zoom]);
                break;
            case "rightsidebar": TogglePanel(PanelKind.Playlist, -1); break;
            case "quit": Close(); break;
            case "vlcsettings": ShowSettings(); break;
            case "home": SetLibraryMode(LibMode.Full); Navigate(new LibLoc("home", null)); break;
            case "properties": if (cur != null && File.Exists(cur)) PropertiesDialog.Show(this, cur); break;
            case "replay":
                if (_player.State is PlaybackState.Playing or PlaybackState.Paused) { _player.SeekTo(0L); if (_player.State == PlaybackState.Paused) _player.TogglePlay(); }
                else if (_player.Index >= 0) _player.PlayAt(_player.Index);
                break;
            case "prevframe": PreviousFrame(); break;
            case "nextframe": _player.NextFrame(); break;
            case "abloop": ToggleAbLoop(); break;
            case "lyrics": ToggleLyrics(); break;
            case "cast": ShowCastMenu(button, System.Windows.Controls.Primitives.PlacementMode.Top); break;
            case "chapters": TogglePanel(PanelKind.Playlist, 2); break;
            case "favorite": if (cur != null) { ToggleFavorite(cur); RefreshCzItems(); } break;
            case "bookmark": AddBookmark(); break;
            case "bookmarks": TogglePanel(PanelKind.Playlist, 1); break;
            case "playlists": SetLibraryMode(LibMode.Full); Navigate(new LibLoc("playlists", null)); break;
        }
    }

    private string? _czThumbFor;

    /// <summary>Keeps the text, thumbnail and toggle items in step with the current media.</summary>
    private void RefreshCzItems()
    {
        var cur = _player.Current;
        bool file = cur != null && File.Exists(cur);
        void Set(string id, string? text)
        {
            if (_czTexts.TryGetValue(id, out var t)) t.Text = text ?? "";
        }
        Set("filename", cur == null ? "No media" : TitleText.Text);
        Set("foldername", cur == null ? "" : FolderText.Text);
        Set("artist", file ? MediaTags.Get(cur!)?.Artist is { Length: > 0 } a ? a : "Unknown Artist" : "");
        Set("playlistname", cur == null ? "" : _settings.Library.Playlists
            .FirstOrDefault(p => p.Items.Contains(cur, StringComparer.OrdinalIgnoreCase))?.Name ?? "Queue");
        if (_czButtons.TryGetValue("favorite", out var fav) && fav.Content is SvgIcon fi)
            fi.Glyph = cur != null && IsFavorite(cur) ? "ui-favorite-active" : "ui-favorite";
        if (_czButtons.TryGetValue("record", out var rec) && rec.Content is SvgIcon ri)
            ri.Glyph = _recording ? "ui-record-active" : "ui-record";
        UpdateSpeedBadge();
        if (_czThumbFor != cur)
        {
            _czThumbFor = cur;
            _czThumb.Source = null;
            if (file)
            {
                var want = cur;
                ShellThumbnails.Request(cur!, 96, img => { if (_czThumbFor == want) _czThumb.Source = img; });
            }
        }
    }

    private void UpdateSpeedBadge()
    {
        if (_czSpeedText == null) return;
        float rate = _player.Rate;
        if (rate <= 0) rate = 1;
        _czSpeedText.Text = rate.ToString("0.##", CultureInfo.InvariantCulture) + "x";
        // Normal speed sits quietly; any other speed takes the accent so it is not forgotten.
        _czSpeedText.Foreground = Math.Abs(rate - 1) < 0.01f ? Kit.Fg1 : Kit.Accent;
    }

    // ------------------------------------------------------------------ editor

    private void ShowCustomize()
    {
        Usage.Count("customize");
        if (_customizing) return;
        if (_pip) ExitPip();
        if (_fullscreen) ToggleFullscreen();
        if (_uiHidden) ToggleHideUi();
        ClosePanel();
        _czLibRestore = _libMode;
        if (_libMode == LibMode.Full) SetLibraryMode(LibMode.Closed, persist: false);
        _customizing = true;
        _czWorking = _layout.Clone();
        _czOverlay ??= CzBuildOverlay();
        if (_czOverlay.Parent == null) Root.Children.Add(_czOverlay);
        _czOverlay.Visibility = Visibility.Visible;
        ApplyLayout(_czWorking);
        CzRefreshPalette();
        CzFocus();
    }

    /// <summary>Keeps keyboard focus on the editor so Esc cancels even after a drag or a menu closed.</summary>
    private void CzFocus() =>
        Dispatcher.BeginInvoke(() => { if (_customizing && _czOverlay != null) Keyboard.Focus(_czOverlay); },
            DispatcherPriority.Input);

    private void EndCustomize(bool save)
    {
        if (!_customizing) return;
        _customizing = false;
        if (save && !_czWorking.SameAs(_layout))
        {
            _layout = _czWorking.Clone();
            _settings.Layout = _layout;
            _settings.Save();
        }
        if (_czOverlay != null) _czOverlay.Visibility = Visibility.Collapsed;
        ApplyLayout(_layout);
        if (_czLibRestore == LibMode.Full) SetLibraryMode(LibMode.Full, persist: false);
    }

    private Grid CzBuildOverlay()
    {
        var overlay = new Grid { Background = Kit.Frozen("#B8000000"), AllowDrop = true, Focusable = true, FocusVisualStyle = null };
        overlay.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { EndCustomize(false); e.Handled = true; }
            else if (e.Key == Key.Enter) { EndCustomize(true); e.Handled = true; }
        };
        Grid.SetRow(overlay, 1);
        Panel.SetZIndex(overlay, 1000);
        // Dropping a bar item anywhere outside the bars removes it, like dropping it on the palette.
        overlay.DragOver += (_, e) => CzPaletteDragOver(e);
        overlay.Drop += (_, e) => CzPaletteDrop(e);
        overlay.MouseLeftButtonDown += (_, e) => { e.Handled = true; CzFocus(); };

        var card = new Grid { Width = 1048, Height = 654 };
        card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(93) });
        card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var frame = new Border
        {
            CornerRadius = new CornerRadius(14), Background = Kit.Frozen("#0F0F0F"), Child = card, ClipToBounds = false,
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Opacity = 0.55, Color = Colors.Black },
        };

        // Header: title + close, then the description (frame 013, #090909).
        var header = new Grid { Background = Kit.HeaderFill };
        var headerClip = new Border { CornerRadius = new CornerRadius(14, 14, 0, 0), Background = Kit.HeaderFill, Child = header };
        var title = Kit.Text("Customize Player", 14, Kit.Fg2);
        title.VerticalAlignment = VerticalAlignment.Top;
        title.Margin = new Thickness(19, 16, 0, 0);
        var desc = Kit.Text("Drag items around and out of the box below to re-order them. Drag items into the box to remove them from the player.", 13, Kit.Fg3);
        desc.VerticalAlignment = VerticalAlignment.Top;
        desc.Margin = new Thickness(19, 60, 60, 0);
        var close = Kit.IconButton("ui-close", () => EndCustomize(false), "Cancel");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, 12, 13, 0);
        header.Children.Add(title);
        header.Children.Add(desc);
        header.Children.Add(close);
        card.Children.Add(headerClip);

        _czPalette = new WrapPanel { ItemWidth = 110, ItemHeight = 118, Margin = new Thickness(22, 26, 22, 0) };
        _czPaletteDrop = new Border { Background = Brushes.Transparent, AllowDrop = true, Child = new ScrollViewer
        {
            Content = _czPalette, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
        } };
        _czPaletteDrop.DragOver += (_, e) => CzPaletteDragOver(e);
        _czPaletteDrop.Drop += (_, e) => CzPaletteDrop(e);
        Grid.SetRow(_czPaletteDrop, 1);
        card.Children.Add(_czPaletteDrop);

        var footer = new Grid { Margin = new Thickness(20, 10, 20, 20) };
        var cancel = new Border
        {
            Width = 100, Height = 32, CornerRadius = new CornerRadius(4), Background = Kit.Frozen("#1B1B1B"),
            Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
            Child = CzCentered(Kit.Text("Cancel", 14, Kit.Fg2, FontWeights.SemiBold)),
        };
        cancel.MouseLeftButtonUp += (_, _) => EndCustomize(false);
        _czSaveText = Kit.Text("Save", 14, Kit.Fg3, FontWeights.SemiBold);
        _czSaveButton = new Border
        {
            Width = 100, Height = 32, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Right,
            Child = CzCentered(_czSaveText),
        };
        _czSaveButton.MouseLeftButtonUp += (_, _) => { if (!_czWorking.SameAs(_layout)) EndCustomize(true); };
        footer.Children.Add(cancel);
        footer.Children.Add(_czSaveButton);
        Grid.SetRow(footer, 2);
        card.Children.Add(footer);

        overlay.Children.Add(new Viewbox
        {
            Child = frame, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        return overlay;
    }

    private static TextBlock CzCentered(TextBlock t)
    {
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }

    private void CzRefreshPalette()
    {
        _czPalette.Children.Clear();
        var placed = _czWorking.Zones.SelectMany(z => z).ToHashSet();
        foreach (var item in CzPalette.Concat(CzCoreItems))
            if (CzRepeatable.Contains(item.Id) || !placed.Contains(item.Id)) _czPalette.Children.Add(CzCell(item));
        bool dirty = !_czWorking.SameAs(_layout);
        _czSaveButton.Background = dirty ? (Brush)FindResource("Brush.BG.AccentBright") : Kit.Frozen("#202020");
        _czSaveText.Foreground = dirty ? Kit.Accent : Kit.Fg3;
        _czSaveButton.Cursor = dirty ? Cursors.Hand : null;
    }

    private FrameworkElement CzCell(CzItem item)
    {
        var box = new Grid { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
        box.Children.Add(new Rectangle
        {
            Stroke = CzDash, StrokeThickness = 1, StrokeDashArray = [3, 3], RadiusX = 2, RadiusY = 2, SnapsToDevicePixels = true,
        });
        if (item.Id == "thumbnail")
            box.Children.Add(new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(2), Background = Kit.Frozen("#3A3A3A") });
        else if (item.Glyph != null)
            box.Children.Add(new SvgIcon { Glyph = item.Glyph, Width = 24, Height = 24 });
        var label = Kit.Text(item.Label, 14, Kit.Fg2);
        label.TextWrapping = TextWrapping.Wrap;
        label.TextTrimming = TextTrimming.None;
        label.TextAlignment = TextAlignment.Center;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Top;
        label.MaxWidth = 88;
        label.Margin = new Thickness(0, 16, 0, 0);
        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(box);
        stack.Children.Add(label);
        var cell = new Border
        {
            Child = stack, Background = Brushes.Transparent, CornerRadius = new CornerRadius(6), Cursor = Cursors.SizeAll,
        };
        cell.MouseEnter += (_, _) => cell.Background = Kit.Hover;
        cell.MouseLeave += (_, _) => cell.Background = Brushes.Transparent;
        cell.MouseLeftButtonDown += (_, e) => CzArm(cell, e, () => new CzDrag(item.Id, null, -1));
        cell.MouseMove += (_, e) => CzMaybeDrag(cell, e);
        return cell;
    }

    // ------------------------------------------------------------------ drag and drop

    private void CzArm(UIElement source, MouseButtonEventArgs e, Func<CzDrag> drag)
    {
        if (!_customizing) return;
        _czDownAt = e.GetPosition(this);
        _czPending = drag;
        e.Handled = true;
    }

    private void CzMaybeDrag(UIElement source, MouseEventArgs e)
    {
        if (_czPending == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _czPending = null; return; }
        var d = e.GetPosition(this) - _czDownAt;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var drag = _czPending();
        _czPending = null;
        try { DragDrop.DoDragDrop(source, new DataObject(typeof(CzDrag), drag), DragDropEffects.Move); }
        finally { CzShowChrome(); CzFocus(); }
    }

    private static bool CzAllowed(string zone, string id) => id switch
    {
        "seek" => zone is "BottomCenter" or "SeekRow",
        "minimize" or "maximize" or "close" => zone == "TopRight",
        _ => true,
    };

    private static bool CzRemovable(string id) => id != "seek" && !CzWindowButtons.Contains(id);

    private void CzDragOver(CzZone zone, DragEventArgs e)
    {
        e.Handled = true;
        bool ok = _customizing && e.Data.GetData(typeof(CzDrag)) is CzDrag d && CzAllowed(zone.Key, d.Id);
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        zone.Outline.Stroke = ok ? Kit.Accent : CzDash;
        if (ok) zone.Outline.Visibility = Visibility.Visible;
    }

    private void CzDrop(CzZone zone, DragEventArgs e)
    {
        e.Handled = true;
        zone.Outline.Stroke = CzDash;
        if (!_customizing || e.Data.GetData(typeof(CzDrag)) is not CzDrag d || !CzAllowed(zone.Key, d.Id)) return;
        double x = e.GetPosition(zone.Items).X;
        int index = zone.Items.Children.OfType<FrameworkElement>()
            .Count(c => c.TranslatePoint(new Point(c.ActualWidth / 2, 0), zone.Items).X < x);
        CzMove(d, zone.Key, index);
    }

    private void CzPaletteDragOver(DragEventArgs e)
    {
        e.Handled = true;
        bool ok = _customizing && e.Data.GetData(typeof(CzDrag)) is CzDrag { Zone: not null } d && CzRemovable(d.Id);
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void CzPaletteDrop(DragEventArgs e)
    {
        e.Handled = true;
        if (_customizing && e.Data.GetData(typeof(CzDrag)) is CzDrag { Zone: not null } d && CzRemovable(d.Id))
            CzMove(d, null, 0);
    }

    private void CzMove(CzDrag d, string? toZone, int toIndex)
    {
        if (Environment.GetEnvironmentVariable("VLC_CZ_TRACE") is { } trace)
            File.AppendAllText(trace, $"{DateTime.Now:HH:mm:ss.fff} move {d} -> {toZone}@{toIndex}" + Environment.NewLine);
        if (d.Zone != null)
        {
            var from = CzList(_czWorking, d.Zone);
            if (d.Index < 0 || d.Index >= from.Count || from[d.Index] != d.Id) return;
            from.RemoveAt(d.Index);
            if (toZone == d.Zone && toIndex > d.Index) toIndex--;
        }
        if (toZone != null)
        {
            var to = CzList(_czWorking, toZone);
            to.Insert(Math.Clamp(toIndex, 0, to.Count), d.Id);
        }
        ApplyLayout(_czWorking);
        CzRefreshPalette();
    }
}
