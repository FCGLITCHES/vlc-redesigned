using System.Collections;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Live TV: the library's TV section (channels of the user's own sources, by group, with what is on), the programme
/// list of a channel, channel up / down, and the banner that names the channel after a switch.
/// </summary>
public partial class MainWindow
{
    private const string AllChannels = "All channels", FavoriteChannels = "Favorites";

    private List<TvChannel> _tv = [];
    private readonly Dictionary<string, TvChannel> _tvByUrl = new(StringComparer.Ordinal);
    private bool _tvLoaded;
    private string _tvNote = "";
    private string _tvGroup = AllChannels;
    private CancellationTokenSource? _tvStop;
    private string? _tvLast, _tvBefore;
    private ListBox? _tvList;
    private StackPanel? _tvGuide;
    private TvChannel? _tvGuideFor;
    private Border? _tvBanner;
    private readonly DispatcherTimer _tvBannerTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _tvClock = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly Dictionary<string, BitmapImage?> _tvLogos = new(StringComparer.Ordinal);

    private void InitTv()
    {
        _tvBannerTimer.Tick += (_, _) => { _tvBannerTimer.Stop(); if (_tvBanner != null) _tvBanner.Visibility = Visibility.Collapsed; };
        _tvClock.Tick += (_, _) => { if (_tvList?.IsVisible == true) { _tvList.Items.Refresh(); ShowGuide(_tvGuideFor); } };
        _tvClock.Start();
        _player.CurrentChanged += (_, path) =>
        {
            if (CurrentChannel is { } c)
            {
                if (_tvLast != c.Url) (_tvBefore, _tvLast) = (_tvLast, c.Url);
                Dispatcher.BeginInvoke(() => ShowTvBanner(c));
            }
            else if (_tvBanner != null) _tvBanner.Visibility = Visibility.Collapsed;
            _tvList?.Items.Refresh();
        };
    }

    private TvChannel? CurrentChannel => _player.Current is { } cur ? _tvByUrl.GetValueOrDefault(cur) : null;

    private static string ChannelKey(TvChannel c) => c.GuideId.Length > 0 ? c.GuideId : c.Name;

    private bool IsFavoriteChannel(TvChannel c) => _settings.Library.TvFavorites.Contains(ChannelKey(c));

    private List<TvChannel> ShownChannels()
    {
        IEnumerable<TvChannel> list = _tvGroup switch
        {
            AllChannels => _tv,
            FavoriteChannels => _tv.Where(IsFavoriteChannel),
            _ => _tv.Where(c => c.Group == _tvGroup),
        };
        // A search looks through every channel, whatever the group shown.
        if (_libSearch.Trim() is { Length: > 0 } q)
            list = _tv.Where(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Number.ToString(Inv) == q
                || c.At(DateTimeOffset.Now)?.Title.Contains(q, StringComparison.OrdinalIgnoreCase) == true);
        return list.ToList();
    }

    // ---------------------------------------------------------------- loading

    private async void LoadTv()
    {
        _tvStop?.Cancel();
        var stop = (_tvStop = new CancellationTokenSource()).Token;
        _tvLoaded = true;
        _tvNote = "Loading channels…";
        RenderTvSoon();
        var all = new List<TvChannel>();
        var guides = new List<string>();
        var failed = new List<string>();
        foreach (var source in _settings.Library.TvSources.ToList())
        {
            if (source.Link is not { } link) { failed.Add(source.Name); continue; }
            try
            {
                var (channels, guide) = await LiveTv.Load(link, stop);
                if (channels.Count == 0) failed.Add(source.Name);
                all.AddRange(channels);
                if ((source.Guide ?? guide) is { Length: > 0 } g && !guides.Contains(g) && (File.Exists(g) || IsUrl(g))) guides.Add(g);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or UriFormatException)
            {
                failed.Add(source.Name); // the message can hold the link, and the link a password
                Diagnostics.Note("live tv: a source failed, " + ex.GetType().Name);
            }
        }
        if (stop.IsCancellationRequested) return;
        _tv = all;
        // Several sources each count from 1; then the order of the list is the number.
        if (_tv.Select(c => c.Number).Distinct().Count() != _tv.Count) for (int i = 0; i < _tv.Count; i++) _tv[i].Number = i + 1;
        _tvByUrl.Clear();
        foreach (var c in _tv)
        {
            _tvByUrl[c.Url] = c;
            PlayerService.ItemTitles[c.Url] = c.Name;
            if (c.Options.Count > 0) _player.ItemOptions[c.Url] = [.. c.Options];
        }
        if (_tvGroup is not (AllChannels or FavoriteChannels) && _tv.All(c => c.Group != _tvGroup)) _tvGroup = AllChannels;
        _tvNote = failed.Count > 0 ? $"{string.Join(", ", failed)} didn't load. Check the link, or try again" : "";
        Diagnostics.Note($"live tv: {_tv.Count} channels, {guides.Count} guides, {failed.Count} failed");
        RenderTvSoon();
        foreach (var g in guides)
        {
            try
            {
                int filled = await LiveTv.LoadGuide(g, _tv, stop);
                Diagnostics.Note($"live tv: guide for {filled} channels");
                RenderTvSoon();
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex) { Diagnostics.Note("live tv: a guide failed, " + ex.GetType().Name); }
        }
    }

    private void RenderTvSoon()
    {
        if (_libLoc.Kind == "tv") RenderLibrarySoon();
    }

    private void AddTvSource()
    {
        if (TvSourceDialog.Ask(this) is not { } source) return;
        _settings.Library.TvSources.Add(source);
        _settings.Save();
        LoadTv();
        if (_libLoc.Kind != "tv") Navigate(new LibLoc("tv"));
    }

    // ---------------------------------------------------------------- the TV page

    /// <summary>A row of the channel list; built when it scrolls into view, so a list of ten thousand opens at once.</summary>
    private sealed class TvRow : ContentControl
    {
        public static Func<TvChannel, FrameworkElement>? Build;

        public TvRow()
        {
            Focusable = false;
            DataContextChanged += (_, _) => Content = DataContext is TvChannel c ? Build?.Invoke(c) : null;
        }
    }

    private FrameworkElement TvPage(bool docked)
    {
        if (!_tvLoaded && _settings.Library.TvSources.Count > 0) LoadTv();
        var page = new Grid { Margin = docked ? new Thickness(12, 8, 6, 8) : new Thickness(0, 12, 0, 12) };
        if (_settings.Library.TvSources.Count == 0) { page.Children.Add(TvInvitation(docked)); return page; }

        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        if (!docked)
        {
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 260 });
        }
        var groups = new List<string> { AllChannels, FavoriteChannels };
        groups.AddRange(_tv.Select(c => c.Group).Where(g => g.Length > 0).Distinct());
        var pick = Kit.Dropdown(groups, Math.Max(0, groups.IndexOf(_tvGroup)), i => { _tvGroup = groups[i]; RenderLibraryList(keepScroll: false); }, docked ? 236 : 300, 40);
        var bar = new DockPanel { Margin = new Thickness(0, 0, 8, 10), LastChildFill = false };
        bar.Children.Add(pick);
        Border? sources = null;
        sources = LibButton("ui-settings", () => ShowTvSources(sources!), "TV sources", size: 34);
        DockPanel.SetDock(sources, Dock.Right);
        bar.Children.Add(sources);
        page.Children.Add(bar);

        var shown = ShownChannels();
        if (_libCount != null) _libCount.Text = $"{shown.Count:N0} channel{(shown.Count == 1 ? "" : "s")}";
        TvRow.Build = TvChannelRow;
        var list = new ListBox
        {
            ItemsSource = shown, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false,
            ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(TvRow)) },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        list.Resources.Add(typeof(ScrollViewer), new Style(typeof(ScrollViewer), (Style)FindResource("PanelScroll")));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        // The rows draw themselves; the list's own selection and hover colours stay out of it.
        var plain = new Style(typeof(ListBoxItem));
        var bare = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        plain.Setters.Add(new Setter(TemplateProperty, bare));
        plain.Setters.Add(new Setter(FocusableProperty, false));
        list.ItemContainerStyle = plain;
        Grid.SetRow(list, 1);
        page.Children.Add(list);
        _tvList = list;
        if (shown.Count == 0)
        {
            var note = NoteRow(_tvNote.Length > 0 ? _tvNote : _libSearch.Trim().Length > 0 ? $"No results for “{_libSearch.Trim()}”"
                : _tvGroup == FavoriteChannels ? "Right-click a channel to add it to your favorites." : "No channels.");
            note.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(note, 1);
            page.Children.Add(note);
        }
        else if (CurrentChannel is { } playing) list.Loaded += (_, _) => list.ScrollIntoView(playing);

        _tvGuide = null;
        if (!docked)
        {
            _tvGuide = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
            var side = new Border
            {
                Background = Kit.Raised, CornerRadius = new CornerRadius(10), Margin = new Thickness(18, 0, 4, 0),
                Child = new ScrollViewer { Style = (Style)FindResource("PanelScroll"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _tvGuide },
            };
            Grid.SetColumn(side, 1);
            Grid.SetRowSpan(side, 2);
            page.Children.Add(side);
            ShowGuide(CurrentChannel ?? (_tvGuideFor != null && _tv.Contains(_tvGuideFor) ? _tvGuideFor : shown.FirstOrDefault()));
        }
        return page;
    }

    private FrameworkElement TvInvitation(bool docked)
    {
        var words = new StackPanel { MaxWidth = 430, Margin = new Thickness(docked ? 14 : 0, docked ? 18 : 40, 14, 0), HorizontalAlignment = docked ? HorizontalAlignment.Left : HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        var icon = Kit.Icon("ui-tv-active", 40);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        words.Children.Add(icon);
        var title = Kit.Text("Watch live TV", 18, Kit.Fg1, FontWeights.SemiBold);
        title.Margin = new Thickness(0, 14, 0, 6);
        words.Children.Add(title);
        var body = Kit.Text("Add the M3U link or Xtream login your TV provider gave you. The app comes with no channels of its own.", 14, Kit.Fg2);
        body.TextWrapping = TextWrapping.Wrap;
        body.TextTrimming = TextTrimming.None;
        body.Margin = new Thickness(0, 0, 0, 16);
        words.Children.Add(body);
        var add = Kit.Clickable(new Border { Padding = new Thickness(16, 9, 16, 10), Child = Kit.Text("Add a source", 14, Kit.Accent, FontWeights.SemiBold) }, AddTvSource, 8);
        words.Children.Add(new Border { Background = Kit.AccentDim, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, Child = add });
        return words;
    }

    private FrameworkElement TvChannelRow(TvChannel c)
    {
        bool on = _player.Current == c.Url;
        var now = c.At(DateTimeOffset.Now);
        var g = new Grid { Height = 56 };
        foreach (var w in new[] { new GridLength(46), new GridLength(52), new GridLength(1, GridUnitType.Star), GridLength.Auto }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var number = Kit.Text(c.Number.ToString(Inv), 13, on ? Kit.Accent : Kit.Fg3);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        g.Children.Add(number);
        var logo = new Border { Width = 42, Height = 34, CornerRadius = new CornerRadius(5), Background = Kit.Field, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(3) };
        if (TvLogo(c) is { } picture) logo.Child = new Image { Source = picture, Stretch = Stretch.Uniform };
        else logo.Child = Kit.Icon("ui-tv", 18);
        Grid.SetColumn(logo, 1);
        g.Children.Add(logo);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
        words.Children.Add(Kit.Text(c.Name, 14, on ? Kit.Accent : Kit.Fg1, on ? FontWeights.SemiBold : FontWeights.Normal));
        if (now != null)
        {
            var what = Kit.Text(now.Title, 12, Kit.Fg3);
            what.Margin = new Thickness(0, 2, 0, 3);
            words.Children.Add(what);
            words.Children.Add(TvProgress(now, _libMode == LibMode.Full ? 260 : 190));
        }
        Grid.SetColumn(words, 2);
        g.Children.Add(words);
        if (IsFavoriteChannel(c))
        {
            var heart = Kit.Icon("ui-favorite-active", 16);
            heart.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(heart, 3);
            g.Children.Add(heart);
        }
        var row = Kit.Clickable(g, () => WatchChannel(c), 6, Kit.RowHover);
        row.Margin = new Thickness(0, 0, 8, 2);
        row.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            var menu = NewMenu(row, PlacementMode.MousePoint, 220);
            menu.Items.Add(Item("Watch", "menu-play", null, () => WatchChannel(c)));
            menu.Items.Add(Item(IsFavoriteChannel(c) ? "Remove from Favorites" : "Add to Favorites", "menu-favorite", null, () =>
            {
                if (!_settings.Library.TvFavorites.Remove(ChannelKey(c))) _settings.Library.TvFavorites.Add(ChannelKey(c));
                _settings.Save();
                RenderLibraryList();
            }));
            if (_tvGuide != null) menu.Items.Add(Item("Show Programs", "menu-info", null, () => ShowGuide(c)));
            menu.IsOpen = true;
        };
        if (_tvGuide != null || _libMode == LibMode.Full) row.MouseEnter += (_, _) => GuideSoon(c);
        return row;
    }

    private static FrameworkElement TvProgress(TvProgramme p, double width)
    {
        double part = Math.Clamp((DateTimeOffset.Now - p.Start) / (p.End - p.Start), 0, 1);
        var g = new Grid { Height = 3, Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - part, GridUnitType.Star) });
        var back = new Border { Background = Kit.Tick, CornerRadius = new CornerRadius(1.5) };
        Grid.SetColumnSpan(back, 2);
        g.Children.Add(back);
        g.Children.Add(new Border { Background = Kit.Accent, CornerRadius = new CornerRadius(1.5) });
        return g;
    }

    private BitmapImage? TvLogo(TvChannel c)
    {
        if (c.Logo.Length == 0) return null;
        if (_tvLogos.TryGetValue(c.Logo, out var known)) return known;
        BitmapImage? image = null;
        if (Uri.TryCreate(c.Logo, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            try
            {
                image = new BitmapImage();
                image.BeginInit();
                image.DecodePixelHeight = 72;
                image.UriSource = uri;
                image.EndInit();
                image.DownloadFailed += (_, _) => _tvLogos[c.Logo] = null;
                image.DecodeFailed += (_, _) => _tvLogos[c.Logo] = null;
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or IOException) { image = null; }
        }
        return _tvLogos[c.Logo] = image;
    }

    private DispatcherTimer? _tvGuideWait;

    // The program list follows the pointer once it rests on a channel.
    private void GuideSoon(TvChannel c)
    {
        _tvGuideWait?.Stop();
        _tvGuideWait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _tvGuideWait.Tick += (s, _) => { ((DispatcherTimer)s!).Stop(); ShowGuide(c); };
        _tvGuideWait.Start();
    }

    private void ShowGuide(TvChannel? c)
    {
        if (_tvGuide == null) return;
        _tvGuideFor = c;
        _tvGuide.Children.Clear();
        if (c == null) return;
        _tvGuide.Children.Add(Kit.Text(c.Name, 17, Kit.Fg1, FontWeights.SemiBold));
        var now = DateTimeOffset.Now;
        var shows = c.Guide.Where(p => p.End > now).Take(24).ToList();
        if (shows.Count == 0)
        {
            var none = Kit.Text("No program guide for this channel.", 13, Kit.Fg3);
            none.Margin = new Thickness(0, 8, 0, 0);
            _tvGuide.Children.Add(none);
            return;
        }
        int day = now.LocalDateTime.DayOfYear;
        foreach (var p in shows)
        {
            bool on = p.Start <= now;
            var start = p.Start.LocalDateTime;
            if (start.DayOfYear != day && !on)
            {
                day = start.DayOfYear;
                var head = Kit.Text(start.ToString("dddd d MMMM", System.Globalization.CultureInfo.CurrentCulture), 12, Kit.Fg3, FontWeights.SemiBold);
                head.Margin = new Thickness(0, 18, 0, 0);
                _tvGuide.Children.Add(head);
            }
            var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var time = Kit.Text(start.ToString("t", System.Globalization.CultureInfo.CurrentCulture), 13, on ? Kit.Accent : Kit.Fg3);
            time.Width = 66;
            time.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(time);
            var words = new StackPanel();
            var title = Kit.Text(p.Title, 14, on ? Kit.Accent : Kit.Fg1, on ? FontWeights.SemiBold : FontWeights.Normal);
            title.TextWrapping = TextWrapping.Wrap;
            words.Children.Add(title);
            if (on)
            {
                var bar = TvProgress(p, 220);
                bar.Margin = new Thickness(0, 7, 0, 3);
                words.Children.Add(bar);
                if (p.About.Length > 0)
                {
                    var about = Kit.Text(p.About, 13, Kit.Fg2);
                    about.TextWrapping = TextWrapping.Wrap;
                    about.TextTrimming = TextTrimming.None;
                    about.Margin = new Thickness(0, 4, 0, 0);
                    words.Children.Add(about);
                }
            }
            row.Children.Add(words);
            _tvGuide.Children.Add(row);
        }
    }

    private void ShowTvSources(FrameworkElement anchor)
    {
        Kit.ToggleMenu(anchor, () =>
        {
            var menu = NewMenu(anchor, PlacementMode.Bottom, 260);
            menu.Items.Add(Item("Add a Source", "menu-add", null, AddTvSource));
            menu.Items.Add(Item("Update Channels and Guide", "menu-refresh", null, LoadTv));
            menu.Items.Add(new Separator());
            foreach (var s in _settings.Library.TvSources)
            {
                var source = s;
                var item = Item(source.Name, "menu-streaming", null, null);
                item.Items.Add(Item("Remove", null, null, () =>
                {
                    _settings.Library.TvSources.Remove(source);
                    _settings.Save();
                    _tv = [];
                    _tvByUrl.Clear();
                    LoadTv();
                    RenderLibrary();
                }));
                menu.Items.Add(item);
            }
            return menu;
        });
    }

    // ---------------------------------------------------------------- watching

    private void WatchChannel(TvChannel c)
    {
        if (_player.Current == c.Url && _player.State is PlaybackState.Playing or PlaybackState.Opening) return;
        _player.OpenAt([c.Url], 0);
    }

    /// <summary>Channel up (1) or down (-1) in the group shown; false when no channel plays.</summary>
    private bool ZapChannel(int step)
    {
        if (CurrentChannel is not { } now) return false;
        var list = ShownChannels();
        if (list.IndexOf(now) < 0) list = _tv;
        int at = list.IndexOf(now);
        WatchChannel(list[((at + step) % list.Count + list.Count) % list.Count]);
        return true;
    }

    private bool LastChannel()
    {
        if (CurrentChannel == null || _tvBefore == null || !_tvByUrl.TryGetValue(_tvBefore, out var c)) return false;
        WatchChannel(c);
        return true;
    }

    private void PlaceTvBanner()
    {
        if (_tvBanner != null) _tvBanner.Margin = new Thickness(Video.Margin.Left + 20, 0, 20, _fullscreen ? BottomBarHeight + 24 : 24);
    }

    private void ShowTvBanner(TvChannel c)
    {
        if (_pip) return;
        if (_tvBanner == null)
        {
            _tvBanner = new Border
            {
                Background = Kit.PanelFill, CornerRadius = new CornerRadius(14), Padding = new Thickness(18, 14, 22, 15), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = 520, MinWidth = 320,
            };
            Grid.SetRow(_tvBanner, 1);
            Panel.SetZIndex(_tvBanner, 6);
            Root.Children.Add(_tvBanner);
        }
        // Beside a docked library (which may open or close while it shows), above the bars that lie over the picture in fullscreen.
        PlaceTvBanner();
        var row = new DockPanel();
        var logo = new Border { Width = 64, Height = 52, CornerRadius = new CornerRadius(8), Background = Kit.Field, Padding = new Thickness(5), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        logo.Child = TvLogo(c) is { } picture ? new Image { Source = picture } : Kit.Icon("ui-tv-active", 26);
        row.Children.Add(logo);
        var words = new StackPanel();
        words.Children.Add(Kit.Text($"{c.Number} · {c.Name}", 17, Kit.Fg1, FontWeights.SemiBold));
        var now = c.At(DateTimeOffset.Now);
        if (now != null)
        {
            string T(DateTimeOffset t) => t.LocalDateTime.ToString("t", System.Globalization.CultureInfo.CurrentCulture);
            var what = Kit.Text($"{T(now.Start)} – {T(now.End)}  {now.Title}", 13, Kit.Fg2);
            what.Margin = new Thickness(0, 6, 0, 8);
            words.Children.Add(what);
            words.Children.Add(TvProgress(now, 260));
            if (c.After(DateTimeOffset.Now) is { } next)
            {
                var later = Kit.Text($"Next: {next.Title}", 12, Kit.Fg3);
                later.Margin = new Thickness(0, 8, 0, 0);
                words.Children.Add(later);
            }
        }
        else if (c.Group.Length > 0) words.Children.Add(Kit.Text(c.Group, 13, Kit.Fg3));
        row.Children.Add(words);
        _tvBanner.Child = row;
        _tvBanner.Visibility = Visibility.Visible;
        _tvBannerTimer.Stop();
        _tvBannerTimer.Start();
    }
}

/// <summary>"Add TV": a list link or file, or an Xtream server with its login; a guide link is optional.</summary>
public sealed class TvSourceDialog : ThemedDialog
{
    private readonly TextBox _name, _link, _user, _guide;
    private readonly PasswordBox _password;

    private TvSourceDialog(Window owner) : base(owner, "Add TV", 620, "Add")
    {
        var s = new StackPanel();
        s.Children.Add(Heading("Your provider's link"));
        s.Children.Add(Note("An M3U link or file. For an Xtream account, type the server and fill in the login."));
        var link = Field("https://…  or  http://server:port", out _link);
        link.Margin = new Thickness(1, 16, 1, 0);
        s.Children.Add(link);
        var login = new Grid { Margin = new Thickness(1, 10, 1, 0) };
        login.ColumnDefinitions.Add(new ColumnDefinition());
        login.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        login.ColumnDefinitions.Add(new ColumnDefinition());
        login.Children.Add(Field("User name (Xtream only)", out _user));
        _password = new PasswordBox
        {
            FontSize = 14, Foreground = Kit.Fg1, CaretBrush = Kit.Accent, Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center,
        };
        var hint = Kit.Text("Password", 14, Kit.Frozen("#404040"));
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(2, 0, 0, 0);
        _password.PasswordChanged += (_, _) => hint.Visibility = _password.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var secret = new Border
        {
            Height = 35, Background = Kit.Field, BorderBrush = Kit.FieldStroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 0, 9, 0), Child = new Grid { Children = { hint, _password } },
        };
        Grid.SetColumn(secret, 2);
        login.Children.Add(secret);
        s.Children.Add(login);
        s.Children.Add(Heading("Name and guide", 26));
        var name = Field("Name, e.g. Home TV", out _name);
        name.Margin = new Thickness(1, 14, 1, 0);
        s.Children.Add(name);
        var guide = Field("Program guide link (XMLTV), if the list doesn't name one", out _guide);
        guide.Margin = new Thickness(1, 10, 1, 0);
        s.Children.Add(guide);
        s.Children.Add(Note("Links and passwords are kept encrypted for your Windows account.", 14));
        Body = s;
        CanSave = false;
        _link.TextChanged += (_, _) => CanSave = _link.Text.Trim().Length > 0;
        Loaded += (_, _) => _link.Focus();
    }

    public static TvSource? Ask(Window owner)
    {
        var d = new TvSourceDialog(owner);
        if (d.ShowDialog() != true) return null;
        string link = d._link.Text.Trim().Trim('"'), guide = d._guide.Text.Trim();
        if (d._user.Text.Trim().Length > 0)
        {
            var (list, own) = LiveTv.Xtream(link, d._user.Text.Trim(), d._password.Password);
            link = list;
            if (guide.Length == 0) guide = own;
        }
        var name = d._name.Text.Trim();
        if (name.Length == 0) name = File.Exists(link) ? Path.GetFileNameWithoutExtension(link) : Uri.TryCreate(link, UriKind.Absolute, out var u) ? u.Host : "TV";
        return TvSource.Create(name, link, guide);
    }
}
