using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using VlcRedesign.Services;
using Path = System.IO.Path;
using VlcRedesign.Controls;

namespace VlcRedesign;

/// <summary>
/// What the video area shows with nothing loaded: a drop target, the three ways to open something (with their current
/// keys) and the last few items, instead of a bare black rectangle.
/// </summary>
public partial class MainWindow
{
    private static readonly Brush DropStroke = Kit.Frozen("#3A3A3A");
    private static readonly Brush KeyFace = Kit.Frozen("#2C2C2C");
    private static readonly Brush KeyText = Kit.Frozen("#BDBDBD");

    private Grid? _empty;
    private Rectangle? _dropEdge;
    private Border? _dropZone;
    private StackPanel? _recentList;

    private void InitEmptyState()
    {
        var edge = new Rectangle
        {
            RadiusX = 14, RadiusY = 14, Stroke = DropStroke, StrokeThickness = 1.5, StrokeDashArray = [5, 4],
            IsHitTestVisible = false,
        };
        var icon = Kit.Icon("ui-open", 32);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        var title = Kit.Text("Drop media here", 18, Kit.Fg1, FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.Margin = new Thickness(0, 14, 0, 4);
        var sub = Kit.Text("Videos, music, folders, playlists or a link", 13, Kit.Fg3);
        sub.HorizontalAlignment = HorizontalAlignment.Center;
        var zone = new Border
        {
            Width = 460, Height = 170, CornerRadius = new CornerRadius(14),
            Child = new Grid
            {
                Children =
                {
                    edge,
                    new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { icon, title, sub } },
                },
            },
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0) };
        actions.Children.Add(OpenAction("Open Files", "ui-open-file", "open", OpenFiles));
        actions.Children.Add(OpenAction("Open Folder", "ui-folder", "openfolder", OpenFolder));
        actions.Children.Add(OpenAction("Open URL", "ui-link", "network", OpenNetworkStream));

        _recentList = new StackPanel { Margin = new Thickness(0, 30, 0, 0), Width = 460 };

        _empty = new Grid
        {
            Margin = new Thickness(10, 0, 10, 0), Background = Tone.Light ? Kit.Frozen("#0E0E0E") : null, // the stage behind is black
            Children =
            {
                new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Children = { zone, actions, _recentList },
                },
            },
        };
        Grid.SetRow(_empty, 1);
        // Above the video and visualizer, below the bars and every panel added later.
        Root.Children.Insert(Root.Children.IndexOf(Visualizer) + 1, _empty);
        _dropEdge = edge;
        _dropZone = zone;

        PreviewDragEnter += (_, _) => HighlightDrop(true);
        PreviewDragLeave += (_, e) =>
        {
            // DragLeave also fires moving between children; only clear once the pointer is really outside the window.
            var p = e.GetPosition(this);
            if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) HighlightDrop(false);
        };
        PreviewDrop += (_, _) => HighlightDrop(false);
        _player.CurrentChanged += (_, _) => Dispatcher.BeginInvoke(RefreshEmptyState);
        RefreshEmptyState();
    }

    private void RefreshEmptyState()
    {
        if (_empty == null || _recentList == null) return;
        bool idle = _player.Current == null;
        _empty.Visibility = idle ? Visibility.Visible : Visibility.Collapsed;
        UpdateTimeUi();
        if (!idle) return;

        _recentList.Children.Clear();
        var recent = _settings.Recent.Where(p => IsUrl(p) || File.Exists(p) || Directory.Exists(p)).Take(4).ToList();
        if (recent.Count == 0)
        {
            // The library starts out watching Windows' own Videos and Music folders; until the user adds one of
            // theirs, invite them to.
            var lib = _settings.Library;
            var defaults = new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) };
            bool onlyDefaults = lib.VideoFolders.Concat(lib.MusicFolders).All(f => defaults.Contains(f, StringComparer.OrdinalIgnoreCase));
            if (onlyDefaults && G.Bool("library.medialib"))
                _recentList.Children.Add(LibrarySetupPrompt());
            return;
        }
        var head = Kit.Text("Recent", 12, Kit.Fg3, FontWeights.SemiBold);
        head.Margin = new Thickness(14, 0, 0, 8);
        _recentList.Children.Add(head);
        foreach (var path in recent)
        {
            var glyph = IsUrl(path) ? "ui-link" : Directory.Exists(path) ? "ui-folder" : "ui-recent";
            var name = Kit.Text(Directory.Exists(path) ? Path.GetFileName(path.TrimEnd('\\', '/')) : PlayerService.DisplayName(path), 14, Kit.Fg1);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            var where = Kit.Text(IsUrl(path) ? new Uri(path).Host : Path.GetFileName(Path.GetDirectoryName(path) ?? ""), 12, Kit.Fg3);
            where.VerticalAlignment = VerticalAlignment.Center;
            where.Margin = new Thickness(12, 0, 0, 0);
            // A 16:9 frame of the file (Explorer's thumbnail, with how far it was watched); links and folders get
            // their glyph on the same tile so the column stays aligned.
            FrameworkElement thumb;
            Border? shade = null;
            if (File.Exists(path)) (thumb, shade) = Thumbnail(path, 64, 36, 5, false, false, 128);
            else thumb = new Border { Width = 64, Height = 36, CornerRadius = new CornerRadius(5), Background = ThumbFill, Child = Kit.Icon(glyph, 20) };
            thumb.Margin = new Thickness(0, 0, 14, 0);
            var row = new DockPanel { Margin = new Thickness(6, 0, 12, 0), Height = 48 };
            DockPanel.SetDock(thumb, Dock.Left);
            DockPanel.SetDock(where, Dock.Right);
            row.Children.Add(thumb);
            row.Children.Add(where);
            row.Children.Add(name);
            var item = Kit.Clickable(row, () => OpenPaths([path]), 8, tip: path);
            item.Margin = new Thickness(0, 0, 0, 4);
            if (shade != null)
            {
                item.MouseEnter += (_, _) => shade.Opacity = 1;
                item.MouseLeave += (_, _) => shade.Opacity = 0;
            }
            _recentList.Children.Add(item);
        }
    }

    /// <summary>
    /// First run (nothing played, only the default Videos/Music folders): one invitation to point the library at the user's folders,
    /// on an accent field so it reads as the next step rather than another list.
    /// </summary>
    private FrameworkElement LibrarySetupPrompt()
    {
        var badge = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(12), Background = Kit.AccentDim,
            Child = Kit.Icon("ui-folder-active", 24), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 16, 0),
        };
        var title = Kit.Text("Set up your library", 15, Kit.Fg1, FontWeights.SemiBold);
        var body = Kit.Text(SystemFeatures.Words("The library looks in Windows' Videos and Music folders. Add the folders where you keep media and they're sorted into Videos, Albums, Artists and Genres."), 13, Kit.Fg2);
        body.TextWrapping = TextWrapping.Wrap;
        body.TextTrimming = TextTrimming.None;
        body.Margin = new Thickness(0, 4, 0, 14);
        Border Pick(string label, string glyph, Action run)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = Kit.Icon(glyph, 16);
            ic.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(ic);
            row.Children.Add(Kit.Text(label, 13, Kit.Accent, FontWeights.SemiBold));
            var hit = Kit.Clickable(new Border { Padding = new Thickness(12, 7, 14, 8), Child = row }, run, 15);
            return new Border { CornerRadius = new CornerRadius(15), Background = Kit.AccentWash, Margin = new Thickness(0, 0, 8, 0), Child = hit };
        }
        var picks = new StackPanel { Orientation = Orientation.Horizontal, Children =
        {
            Pick("Add video folder", "ui-videos", () => { AddVideoFolder(); RefreshEmptyState(); }),
            Pick("Add music folder", "ui-songs", () => { AddMusicFolder(); RefreshEmptyState(); }),
        } };
        var words = new StackPanel { Children = { title, body, picks } };
        var row = new DockPanel();
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);
        row.Children.Add(words);
        return new Border
        {
            Child = row, Padding = new Thickness(18), CornerRadius = new CornerRadius(14),
            Background = Brushwork.Linear(Tone.Of("#2A1A0B"), Tone.Of("#151515"), 0),
        };
    }

    private void HighlightDrop(bool on)
    {
        if (_dropEdge == null || _dropZone == null || _empty?.Visibility != Visibility.Visible) return;
        _dropEdge.Stroke = on ? Kit.Accent : DropStroke;
        _dropZone.Background = on ? Kit.AccentWash : null;
    }

    private Border OpenAction(string label, string glyph, string shortcutId, Action open)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ic = Kit.Icon(glyph, 18);
        ic.Margin = new Thickness(0, 0, 8, 0);
        content.Children.Add(ic);
        var text = Kit.Text(label, 13, Kit.Fg1, FontWeights.SemiBold);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(0, 0, 10, 0);
        content.Children.Add(text);
        var action = Shortcuts.FirstOrDefault(a => a.Id == shortcutId);
        var key = action == null ? null : ShortcutOverride(action) ?? action.Default;
        if (key is { Length: > 0 } and not "None")
            foreach (var part in key.Split('+'))
                content.Children.Add(new Border
                {
                    MinWidth = 20, Height = 20, Margin = new Thickness(0, 0, 3, 0), Padding = new Thickness(6, 0, 6, 0),
                    CornerRadius = new CornerRadius(5), Background = KeyFace,
                    Child = new TextBlock { Text = part, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = KeyText,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });
        var hit = Kit.Clickable(new Border { Padding = new Thickness(14, 0, 11, 0), Child = content }, open, 8);
        return new Border { Height = 40, CornerRadius = new CornerRadius(8), Background = Kit.Raised, Margin = new Thickness(5, 0, 5, 0),
            Child = hit };
    }
}
