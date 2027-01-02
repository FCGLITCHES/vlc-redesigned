using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>What opens videos and music now, type by type, and the way to make it this player. Follows along while it is changed in the system's settings.</summary>
public sealed class DefaultPlayerPanel : StackPanel
{
    private sealed record Kind(bool Video, string[] Types, TextBlock Now, List<(Border Chip, TextBlock Text)> Chips, Border? Use);

    private static readonly Brush Plain = Kit.Frozen("#232323");
    private readonly List<Kind> _kinds = [];
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };

    public DefaultPlayerPanel()
    {
        _kinds.Add(Section(true, "ui-videos", "Videos", MediaFormats.CommonVideo));
        _kinds.Add(Section(false, "ui-songs", "Music", MediaFormats.CommonAudio));

        var how = Kit.Text(DefaultPlayer.Blocked ?? DefaultPlayer.How, 12.5, Kit.Fg3);
        how.TextWrapping = TextWrapping.Wrap;
        how.LineHeight = 18;
        if (DefaultPlayer.SetsItself) { how.Margin = new Thickness(34, 24, 0, 0); Children.Add(how); }
        else
        {
            var open = WelcomeDialog.Add("Open Windows Settings", "ui-preferences", () => DefaultPlayer.Choose(true));
            DockPanel.SetDock(open, Dock.Left);
            how.Margin = new Thickness(8, 0, 0, 0);
            how.VerticalAlignment = VerticalAlignment.Center;
            Children.Add(new DockPanel { Margin = new Thickness(0, 28, 0, 0), Children = { open, how } });
        }

        Look();
        _watch.Tick += (_, _) => Look();
        Loaded += (_, _) => _watch.Start();
        Unloaded += (_, _) => _watch.Stop();
    }

    private Kind Section(bool video, string glyph, string title, string[] types)
    {
        // As high with the button as without it, so nothing moves when it goes.
        var head = new DockPanel { Margin = new Thickness(0, video ? 0 : 22, 0, 0), MinHeight = DefaultPlayer.SetsItself ? 36 : 0 };
        Border? use = null;
        if (DefaultPlayer.SetsItself && DefaultPlayer.Blocked == null)
        {
            use = WelcomeDialog.Add(video ? "Use for videos" : "Use for music", video ? "ui-play" : "ui-music", () => Choose(video));
            use.Margin = new Thickness(0);
            DockPanel.SetDock(use, Dock.Right);
            head.Children.Add(use);
        }
        var name = WelcomeDialog.Named(glyph, title);
        var now = Kit.Text("", 13, Kit.Fg3);
        now.Margin = new Thickness(12, 1, 0, 0);
        now.VerticalAlignment = VerticalAlignment.Center;
        name.Children.Add(now);
        head.Children.Add(name);
        Children.Add(head);

        var row = new WrapPanel { Margin = new Thickness(34, 10, 0, 0) };
        var chips = new List<(Border, TextBlock)>();
        foreach (var type in types)
        {
            var text = Kit.Text(type, 12.5, Kit.Fg3);
            var chip = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0), Child = text };
            chips.Add((chip, text));
            row.Children.Add(chip);
        }
        Children.Add(row);
        return new Kind(video, types, now, chips, use);
    }

    // The system may ask about each type in turn; a second press meanwhile would ask twice.
    private async void Choose(bool video)
    {
        if (_choosing) return;
        _choosing = true;
        try { await DefaultPlayer.Choose(video); }
        finally { _choosing = false; }
        Look();
    }

    private bool _choosing;

    private void Look()
    {
        foreach (var kind in _kinds)
        {
            var open = kind.Types.Select(DefaultPlayer.Opens).ToList();
            int ours = open.Count(o => o.Ours);
            for (int i = 0; i < open.Count; i++)
            {
                kind.Chips[i].Chip.Background = open[i].Ours ? Kit.AccentDim : Plain;
                kind.Chips[i].Text.Foreground = open[i].Ours ? Kit.Accent : Kit.Fg3;
                kind.Chips[i].Chip.ToolTip = open[i].App.Length > 0 ? $"Opens in {open[i].App}" : "Nothing opens it yet";
            }
            kind.Now.Text = ours == open.Count ? "open here" : ours > 0 ? $"{ours} of {open.Count} open here" : open[0].App is { Length: > 0 } app ? $"open in {app}" : "nothing opens them yet";
            kind.Now.Foreground = ours == open.Count ? Kit.Accent : Kit.Fg3;
            if (kind.Use != null) kind.Use.Visibility = ours == open.Count ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
