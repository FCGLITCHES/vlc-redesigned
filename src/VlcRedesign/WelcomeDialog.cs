using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>Shown once, on the very first start: the look, the media folders and what may go online.</summary>
public sealed class WelcomeDialog : ThemedDialog
{
    private static readonly string[] Themes = ["Dark", "Light", SystemFeatures.SystemTheme];

    private WelcomeDialog(Window owner, AppSettings settings, Action<bool> addFolder) : base(owner, "Welcome", 620, "Start watching")
    {
        CancelVisible = false;
        var g = settings.General;
        var s = new StackPanel();
        s.Children.Add(Heading("Make it yours"));
        s.Children.Add(Note("Everything here can be changed later in Settings.", 8));

        var cards = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        var faces = new List<Border>();
        void Mark() { for (int i = 0; i < faces.Count; i++) faces[i].BorderBrush = Themes[i] == g.Get("general.theme") ? Kit.Accent : Kit.Tick; }
        for (int i = 0; i < Themes.Length; i++)
        {
            var theme = Themes[i];
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            var face = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Height = 92, ClipToBounds = true, Child = Preview(i) };
            faces.Add(face);
            var label = Kit.Text(theme, 13, Kit.Fg1);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new Thickness(0, 8, 0, 0);
            var card = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 7, 0, i == 2 ? 0 : 7, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, Children = { face, label } };
            card.MouseLeftButtonUp += (_, _) => { g.Set("general.theme", theme); Mark(); };
            Grid.SetColumn(card, i);
            cards.Children.Add(card);
        }
        Mark();
        s.Children.Add(cards);

        var accents = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 22, 0, 0) };
        var dots = new List<(Border Ring, string Hex)>();
        void Ring() { foreach (var (ring, hex) in dots) ring.BorderBrush = hex == g.Get("general.accent") ? Kit.Accent : Brushes.Transparent; }
        foreach (var hex in SettingsWindow.Accents)
        {
            var ring = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(2), Padding = new Thickness(3), Margin = new Thickness(0, 0, 10, 0),
                Cursor = Cursors.Hand, Background = Brushes.Transparent, Child = new Border { CornerRadius = new CornerRadius(12), Background = Kit.Exact(hex) },
            };
            ring.MouseLeftButtonUp += (_, _) => { g.Set("general.accent", hex); Kit.SetAccent(hex); Ring(); };
            dots.Add((ring, hex));
            accents.Children.Add(ring);
        }
        Ring();
        s.Children.Add(accents);

        s.Children.Add(Heading("Your media", 30));
        s.Children.Add(Note(SystemFeatures.Words("Windows' own Videos and Music folders are already in the library."), 8));
        var folders = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        folders.Children.Add(Add("Add a video folder", "ui-videos", () => addFolder(true)));
        folders.Children.Add(Add("Add a music folder", "ui-songs", () => addFolder(false)));
        s.Children.Add(folders);

        s.Children.Add(Heading("Going online", 30));
        s.Children.Add(Switch("Find subtitles online when a video has none", "Asks OpenSubtitles, by the file's fingerprint or title", "subtitles.online"));
        g.Set("general.updates", true);
        s.Children.Add(Switch("Update automatically", "Asks GitHub once a day and downloads the new version; you choose when to restart", "general.updates"));
        s.Children.Add(Switch("Telemetry", "Sends which features are used and where errors happen. Never file names, links or searches", Usage.Key));
        var sent = new TextBlock { Margin = new Thickness(0, 6, 0, 0), FontFamily = Kit.Inter, FontSize = 12.5 };
        sent.Inlines.Add(AboutDialog.Link("What is sent", Usage.PrivacyPage));
        s.Children.Add(sent);
        Body = s;

        FrameworkElement Switch(string title, string note, string key)
        {
            var row = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
            var toggle = Kit.Toggle(g.Bool(key), v => g.Set(key, v));
            System.Windows.Automation.AutomationProperties.SetName(toggle, title);
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle);
            var below = Kit.Text(note, 12.5, Kit.Fg3);
            below.Margin = new Thickness(0, 3, 0, 0);
            row.Children.Add(new StackPanel { Children = { Kit.Text(title, 14, Kit.Fg1), below } });
            return row;
        }
    }

    // A closed window is an answer too: what was picked so far counts.
    protected override void OnCancel() => DialogResult = true;

    protected override bool CanLightDismiss => false;

    private static Border Add(string text, string glyph, Action click)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 7, 16, 7), Children = { Kit.Icon(glyph, 20), Kit.Text("  " + text, 14, Kit.Fg1) } };
        return new Border { Background = Kit.Frozen("#232323"), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 10, 0), Child = Kit.Clickable(row, click, 8) };
    }

    // A small window in the theme's own colours, whatever theme is on now.
    private static FrameworkElement Preview(int theme)
    {
        static Grid Window(bool light)
        {
            Brush B(string dark, string bright) => Kit.Exact(light ? bright : dark);
            var g = new Grid { Background = B("#1B1B1B", "#F2F2F2") };
            g.Children.Add(new Border { Background = B("#0E0E0E", "#FFFFFF"), CornerRadius = new CornerRadius(4), Margin = new Thickness(10, 10, 10, 26) });
            g.Children.Add(new Border { Background = B("#090909", "#DEDEDE"), CornerRadius = new CornerRadius(3), Height = 8, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(34, 0, 10, 9) });
            g.Children.Add(new Border { Background = Kit.Accent, CornerRadius = new CornerRadius(3), Width = 18, Height = 10, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 8) });
            for (int i = 0; i < 3; i++)
                g.Children.Add(new Border { Background = B("#404040", "#B4B4B4"), CornerRadius = new CornerRadius(2), Height = 4, Width = 70 - i * 16, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, 20 + i * 11, 0, 0) });
            return g;
        }
        var face = new Grid();
        face.Children.Add(Window(theme == 1));
        if (theme == 2)
        {
            var right = Window(true);
            face.SizeChanged += (_, e) => right.Clip = new RectangleGeometry(new Rect(e.NewSize.Width / 2, 0, e.NewSize.Width / 2, e.NewSize.Height));
            face.Children.Add(right);
        }
        face.SizeChanged += (_, e) => face.Clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);
        return face;
    }

    public static void Show(Window owner, AppSettings settings, Action<bool> addFolder) => new WelcomeDialog(owner, settings, addFolder).ShowDialog();
}
