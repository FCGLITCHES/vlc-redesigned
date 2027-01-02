using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// The first start, in four steps: the look, the media folders, the default player and what may go online. Settings opens it
/// again, or only the step about the default player.
/// </summary>
public sealed class WelcomeDialog : ThemedDialog
{
    private static readonly string[] Themes = ["Dark", "Light", SystemFeatures.SystemTheme];
    private readonly AppSettings _settings;
    private readonly Func<bool, bool> _addFolder;
    private readonly List<Func<UIElement>> _steps;
    private readonly List<Border> _dots = [];
    private readonly Grid _page = new() { Height = 322 };
    private readonly bool _first;
    private int _step;

    /// <summary>The step about going online was on screen, so telemetry was told about.</summary>
    private bool _toldOnline;

    private WelcomeDialog(Window owner, AppSettings settings, Func<bool, bool> addFolder, bool first, bool onlyDefault)
        : base(owner, onlyDefault ? "Default player" : "Welcome", 620, onlyDefault ? "Done" : "Next")
    {
        _settings = settings;
        _addFolder = addFolder;
        _first = first;
        _steps = onlyDefault ? [DefaultStep] : [LookStep, MediaStep, DefaultStep, OnlineStep];
        CancelLabel = "Back";
        if (!onlyDefault)
        {
            var dots = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < _steps.Count; i++)
            {
                var dot = new Border { Height = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(3, 0, 3, 0) };
                _dots.Add(dot);
                dots.Children.Add(dot);
            }
            FooterMiddle = dots;
        }
        Body = _page;
        ((Border)Content).Background = Kit.Raised;   // solid: the empty page's words would show through behind these
        Go(0);
    }

    internal void Go(int step)
    {
        _step = step;
        _page.Children.Clear();
        _page.Children.Add(_steps[step]());
        CancelVisible = step > 0;
        if (_dots.Count == 0) return;
        SaveLabel = step == _steps.Count - 1 ? "Start watching" : "Next";
        for (int i = 0; i < _dots.Count; i++)
        {
            _dots[i].Width = i == step ? 22 : 6;
            _dots[i].Background = i == step ? Kit.Accent : Kit.KnobOff;
        }
    }

    protected override void OnSave() { if (_step < _steps.Count - 1) Go(_step + 1); else DialogResult = true; }

    protected override void OnCancelButton() => Go(_step - 1);

    // A closed window is an answer too: what was picked so far counts.
    protected override void OnCancel() => DialogResult = true;

    protected override bool CanLightDismiss => false;

    private static StackPanel Step(string title, string note)
    {
        var text = Note(note, 8);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = 20;
        return new StackPanel { Children = { Kit.Text(title, 22, Kit.Frozen("#EAEAEA"), FontWeights.SemiBold), text } };
    }

    private UIElement LookStep()
    {
        var g = _settings.General;
        var s = Step("Make it yours", "Pick a look. Everything in these steps can be changed later in Settings.");
        var cards = new Grid { Margin = new Thickness(0, 26, 0, 0) };
        var faces = new List<Border>();
        void Mark() { for (int i = 0; i < faces.Count; i++) faces[i].BorderBrush = Themes[i] == g.Get("general.theme") ? Kit.Accent : Kit.Tick; }
        for (int i = 0; i < Themes.Length; i++)
        {
            var theme = Themes[i];
            cards.ColumnDefinitions.Add(new ColumnDefinition());
            var face = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Height = 112, ClipToBounds = true, Child = Preview(i) };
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

        var accents = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 26, 0, 0) };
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

        return s;
    }

    private UIElement MediaStep()
    {
        var s = Step("Where is your media?", "These folders make up your library. New files in them show up by themselves.");
        var lists = new Grid { Margin = new Thickness(0, 26, 0, 0), ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        lists.Children.Add(Folders(true));
        var music = Folders(false);
        Grid.SetColumn(music, 1);
        lists.Children.Add(music);
        s.Children.Add(lists);
        return s;
    }

    private FrameworkElement Folders(bool video)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        s.Children.Add(Named(video ? "ui-videos" : "ui-songs", video ? "Videos" : "Music"));
        var roots = video ? _settings.Library.VideoFolders : _settings.Library.MusicFolders;
        foreach (var folder in roots.TakeLast(4).Reverse())
        {
            var line = Kit.Text(folder, 13, Kit.Fg3);
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            line.Margin = new Thickness(34, 10, 0, 0);
            line.ToolTip = folder;
            s.Children.Add(line);
        }
        var add = Add(video ? "Add a video folder" : "Add a music folder", "ui-add", () => { if (_addFolder(video)) Go(_step); });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 18, 0, 0);
        s.Children.Add(add);
        return s;
    }

    private UIElement DefaultStep()
    {
        var s = Step("Open your files with it", "Make this your default player, so a double-click on a film or song opens it here. Skip this if you like what you have.");
        s.Children.Add(new DefaultPlayerPanel { Margin = new Thickness(0, 26, 0, 0) });
        return s;
    }

    private UIElement OnlineStep()
    {
        var g = _settings.General;
        var s = Step("Going online", "Playing your files needs no connection. These do, and each can be turned off.");
        s.Children.Add(Switch("Find subtitles online when a video has none", "Asks OpenSubtitles, by the file's fingerprint or title", "subtitles.online", 26));
        if (_first && !_toldOnline) g.Set("general.updates", true);
        _toldOnline = true;
        s.Children.Add(Switch("Update automatically", "Asks GitHub once a day and downloads the new version; you choose when to restart", "general.updates"));
        s.Children.Add(Switch("Telemetry", "Which parts are used, where errors happen and on what hardware, never what you play", Usage.Key));
        var sent = new TextBlock { Margin = new Thickness(0, 6, 0, 0), FontFamily = Kit.Inter, FontSize = 12.5 };
        sent.Inlines.Add(AboutDialog.Link("What is sent", Usage.PrivacyPage));
        s.Children.Add(sent);
        return s;

        FrameworkElement Switch(string title, string note, string key, double top = 20)
        {
            var row = new DockPanel { Margin = new Thickness(0, top, 0, 0) };
            var toggle = Kit.Toggle(g.Bool(key), v => g.Set(key, v));
            System.Windows.Automation.AutomationProperties.SetName(toggle, title);
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle);
            var below = Kit.Text(note, 12.5, Kit.Fg3);
            below.Margin = new Thickness(0, 3, 24, 0);
            below.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(new StackPanel { Children = { Kit.Text(title, 14, Kit.Fg1), below } });
            return row;
        }
    }

    internal static StackPanel Named(string glyph, string text)
    {
        var name = Kit.Text(text, 15, Kit.Frozen("#C6C6C6"), FontWeights.Medium);
        name.Margin = new Thickness(10, 0, 0, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { Kit.Icon(glyph), name } };
    }

    internal static Border Add(string text, string glyph, Action click)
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

    /// <summary>True when the word about telemetry was among the steps that were seen.</summary>
    public static bool Show(Window owner, AppSettings settings, Func<bool, bool> addFolder, bool first)
    {
        var dialog = new WelcomeDialog(owner, settings, addFolder, first, onlyDefault: false);
        dialog.ShowDialog();
        return dialog._toldOnline;
    }

    public static void ShowDefaultPlayer(Window owner, AppSettings settings) => new WelcomeDialog(owner, settings, _ => false, first: false, onlyDefault: true).ShowDialog();
}
