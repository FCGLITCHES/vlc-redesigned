using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VlcRedesign.Services;
using System.Windows.Media;
using VlcRedesign.Controls;

namespace VlcRedesign;

/// <summary>
/// A keyboard command: what the key handler runs and what the shortcut editor lists, from one table. Fixed commands
/// (Esc) show their key but can't be moved.
/// </summary>
public sealed record ShortcutAction(string Id, string Group, string Label, string Default, Action Run, bool Fixed = false);

/// <summary>
/// User shortcuts: General["hotkeys.&lt;id&gt;"] holds the gesture ("Ctrl+Shift+L", or "None" for a removed key).
/// RunKey matches the exact gesture (modifiers included) against each command's current key.
/// </summary>
public partial class MainWindow
{
    private List<ShortcutAction>? _shortcuts;

    private List<ShortcutAction> Shortcuts => _shortcuts ??= AllShortcuts.Where(a => SystemFeatures.ScreenCapture || a.Id is not ("capture" or "screenshot" or "screenrecord")).ToList();

    private List<ShortcutAction> AllShortcuts =>
    [
        new("fullscreen", "Basic", "Toggle fullscreen", "F", ToggleFullscreen),
        new("escape", "Basic", "Exit fullscreen / close dialog", "Escape", () => { }, Fixed: true),
        new("position", "Basic", "Show playback position and time", "T", ShowPositionOsd),
        new("controls", "Basic", "Show interface controls in fullscreen", "I", ShowFullscreenChrome),
        new("play", "Playback", "Play / pause", "Space", () => _player.TogglePlay()),
        new("stop", "Playback", "Stop playback", "S", () => _player.Stop()),
        new("next", "Playback", "Next track", "N", () => _player.Next()),
        new("previous", "Playback", "Previous track", "P", () => _player.Previous()),
        new("program", "Playback", "Next program / Service ID", "X", NextProgram),
        new("forward", "Playback", "Jump forward", "Right", () => SkipBy(SkipMs(false, false, false))),
        new("back", "Playback", "Jump back", "Left", () => SkipBy(-SkipMs(false, false, false))),
        new("start", "Playback", "Go to the start", "Home", () => _player.SeekTo(0L)),
        new("end", "Playback", "Go to the end", "End", () => _player.SeekTo(Math.Max(0, _length - 2000))),
        new("frame", "Playback", "Next frame", "E", () => _player.NextFrame()),
        new("prevframe", "Playback", "Previous frame", "Shift+E", PreviousFrame),
        new("reverse", "Playback", "Play in reverse", "Shift+Space", ToggleReverse),
        new("loop", "Playback", "Repeat", "L", ToggleLoop),
        new("abloop", "Playback", "A-B loop: start, end, off", "Shift+L", ToggleAbLoop),
        new("slower", "Playback", "Slower", "[", () => _player.Rate = (float)Math.Round(_player.Rate - 0.1f, 2)),
        new("faster", "Playback", "Faster", "]", () => _player.Rate = (float)Math.Round(_player.Rate + 0.1f, 2)),
        new("normal", "Playback", "Normal speed", "=", () => _player.Rate = 1f),
        new("volup", "Audio", "Volume up", "Up", () => _player.Volume += VolumeStep),
        new("voldown", "Audio", "Volume down", "Down", () => _player.Volume -= VolumeStep),
        new("mute", "Audio", "Mute", "M", () => _player.Muted = !_player.Muted),
        new("audiotrack", "Audio", "Next audio track", "B", CycleAudio),
        new("lyrics", "Audio", "Lyrics", "Y", ToggleLyrics),
        new("audiolater", "Audio", "Audio later", "K", () => NudgeDelay(true, 50)),
        new("audioearlier", "Audio", "Audio earlier", "J", () => NudgeDelay(true, -50)),
        new("aspect", "Video", "Next aspect ratio", "A", () => CycleView(crop: false)),
        new("crop", "Video", "Next crop", "C", () => CycleView(crop: true)),
        new("subtitle", "Subtitles", "Next subtitle track", "V", CycleSubtitles),
        new("sublarger", "Subtitles", "Larger subtitles", "Ctrl+=", () => ResizeSubtitles(1)),
        new("subsmaller", "Subtitles", "Smaller subtitles", "Ctrl+-", () => ResizeSubtitles(-1)),
        new("subnormal", "Subtitles", "Normal subtitle size", "Ctrl+0", () => ResizeSubtitles(0)),
        new("subup", "Subtitles", "Move subtitles up", "Shift+Up", () => MoveSubtitles(1)),
        new("subdown", "Subtitles", "Move subtitles down", "Shift+Down", () => MoveSubtitles(-1)),
        new("sublater", "Subtitles", "Subtitles later", "H", () => NudgeDelay(false, 50)),
        new("subearlier", "Subtitles", "Subtitles earlier", "G", () => NudgeDelay(false, -50)),
        new("hideui", "Window", "Hide the interface", "Ctrl+\\", ToggleHideUi),
        new("pip", "Window", "Picture in picture", "Ctrl+T", TogglePip),
        new("library", "Window", "Library", "Ctrl+L", ToggleLibrary),
        new("fulllibrary", "Window", "Full library", "Ctrl+Shift+L", () => SetLibraryMode(_libMode == LibMode.Full ? LibMode.Closed : LibMode.Full)),
        new("stats", "Window", "Statistics", "Ctrl+I", ShowStatisticsToggle),
        new("settings", "Window", "Settings", "Ctrl+P", ShowSettings),
        new("about", "Window", "About", "Shift+F1", ShowAbout),
        new("open", "Media", "Open files", "Ctrl+O", OpenFiles),
        new("openfolder", "Media", "Open folder", "Ctrl+F", OpenFolder),
        new("network", "Media", "Open network stream", "Ctrl+N", OpenNetworkStream),
        new("disc", "Media", "Open disc", "Ctrl+D", OpenDisc),
        new("capture", "Media", "Open capture device", "Ctrl+C", OpenCaptureDevice),
        new("convert", "Media", "Convert / save", "Ctrl+R", () => ShowConvert(_player.Current is { } c && System.IO.File.Exists(c) ? [c] : [])),
        new("snapshot", "Media", "Snapshot", "Shift+S", TakeSnapshot),
        new("record", "Media", "Record", "R", ToggleRecord),
        new("screenshot", "Media", "Screenshot of the screen", "Ctrl+Shift+S", TakeScreenshot),
        new("screenrecord", "Media", "Record the screen", "Ctrl+Shift+R", ToggleScreenRecord),
        new("bookmark", "Media", "Add bookmark", "Ctrl+B", AddBookmark),
        new("quit", "Media", "Quit", "Ctrl+Q", Close),
    ];

    private void ShowPositionOsd() =>
        ShowOsd(_length > 0 ? $"{FormatTime(_time, _length)} / {FormatTime(_length)}" : FormatTime(_time));

    /// <summary>
    /// X: VLC steps to the next program of a multi-program stream (DVB / MPEG-TS). libVLC 3 offers no program list or
    /// switch to an embedding app (that arrives in libVLC 4), so the key says so instead of doing something else.
    /// </summary>
    private void NextProgram() => ShowOsd("Switching programs needs libVLC 4");

    /// <summary>The command on this exact key (modifiers included), after the user's changes; null when none.</summary>
    private ShortcutAction? ShortcutFor(string gesture) =>
        Shortcuts.FirstOrDefault(a => !a.Fixed && (ShortcutOverride(a) ?? a.Default) == gesture);

    private string? ShortcutOverride(ShortcutAction a) =>
        G.Values.TryGetValue("hotkeys." + a.Id, out var v) && v.Length > 0 ? v : null;

    /// <summary>"Ctrl+Shift+L" style text, or null for a bare modifier key.</summary>
    public static string? GestureText(ModifierKeys mods, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin or Key.None or Key.System) return null;
        var name = key switch
        {
            Key.Oem5 => "\\", Key.OemOpenBrackets => "[", Key.OemCloseBrackets => "]", Key.OemPlus => "=", Key.OemMinus => "-",
            Key.OemComma => ",", Key.OemPeriod => ".", Key.Oem2 => "/", Key.Oem1 => ";", Key.Oem7 => "'", Key.Oem3 => "`",
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            Key.Return => "Enter", Key.Next => "PageDown", Key.Prior => "PageUp",
            _ => key.ToString(),
        };
        var text = "";
        if (mods.HasFlag(ModifierKeys.Control)) text += "Ctrl+";
        if (mods.HasFlag(ModifierKeys.Shift)) text += "Shift+";
        if (mods.HasFlag(ModifierKeys.Alt)) text += "Alt+";
        return text + name;
    }

    private void EditShortcuts()
    {
        Window owner = _settingsWindow is { IsVisible: true } s ? s : this;
        var current = Shortcuts.ToDictionary(a => a.Id, a => ShortcutOverride(a) ?? a.Default);
        var edited = ShortcutsDialog.Edit(owner, Shortcuts, current);
        if (edited == null) return;
        foreach (var a in Shortcuts)
        {
            if (edited[a.Id] == a.Default) G.Values.Remove("hotkeys." + a.Id);
            else G.Values["hotkeys." + a.Id] = edited[a.Id];
        }
        _settings.Save();
        ShowOsd("Shortcuts saved");
    }

    private void ResetShortcuts()
    {
        if (!G.Values.Keys.Any(k => k.StartsWith("hotkeys.", StringComparison.Ordinal))) { ShowOsd("Shortcuts are already the defaults"); return; }
        if (!Confirm("Reset all shortcuts?", "Every keyboard shortcut goes back to its default key.", "Reset")) return;
        G.ResetPage("hotkeys");
        _settings.Save();
        ShowOsd("Shortcuts reset");
    }
}

/// <summary>
/// The shortcut editor (design frame 045): search, then Action / Hotkey / Global Hotkey rows grouped by what the keys
/// act on. Click a key, then press the new combination (Esc keeps the old one, Backspace removes it); a key already in
/// use moves to the new command. Global hotkeys (keys that work while another app is in front) don't exist yet, so that
/// column is shown switched off.
/// </summary>
public sealed class ShortcutsDialog : ThemedDialog
{
    private static readonly Brush CapFace = Kit.Frozen("#0B0B0B");
    private static readonly Brush CapCustom = Kit.Frozen("#2A1A08");
    private static readonly Brush GlobalFace = Kit.Frozen("#101010");
    private static readonly Brush ChipFace = Kit.Frozen("#2C2C2C");
    private static readonly Brush ChipText = Kit.Frozen("#BDBDBD");
    private static readonly string[] Fields = ["All Fields", "Action", "Hotkey"];
    private readonly IReadOnlyList<ShortcutAction> _actions;
    private readonly Dictionary<string, string> _keys;
    private readonly Dictionary<string, (Border Cap, TextBlock Text, SvgIcon Pen)> _caps = new();
    private readonly Dictionary<string, StackPanel> _chips = new();
    private readonly Dictionary<string, FrameworkElement> _rows = new();
    private readonly List<(string Group, FrameworkElement Head)> _heads = new();
    private readonly TextBlock _empty;
    private readonly TextBox _search;
    private int _field;
    private string? _listening;

    private ShortcutsDialog(Window owner, IReadOnlyList<ShortcutAction> actions, Dictionary<string, string> keys)
        : base(owner, "Keyboard Shortcuts", 900)
    {
        _actions = actions;
        _keys = new Dictionary<string, string>(keys);

        // ---- search, and which field it searches
        var searchBox = Field("Search Keyboard Shortcuts…", out _search, 44);
        var inner = (Grid)searchBox.Child;
        foreach (FrameworkElement child in inner.Children) child.Margin = new Thickness(32, 0, 0, 0);
        var glass = Kit.Icon("ui-search", 20);
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.VerticalAlignment = VerticalAlignment.Center;
        glass.IsHitTestVisible = false;
        inner.Children.Insert(0, glass);
        _search.TextChanged += (_, _) => Filter();
        var field = Kit.Dropdown(Fields, 0, i => { _field = i; Filter(); }, 180, 44);
        field.Margin = new Thickness(12, 0, 0, 0);
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(searchBox);
        Grid.SetColumn(field, 1);
        top.Children.Add(field);

        // ---- column heads, then the groups (spacing separates them; no rules between rows)
        var columns = Columns();
        columns.Margin = new Thickness(0, 24, 8, 0);
        columns.Children.Add(Kit.Text("Action", 13, Kit.Fg3));
        columns.Children.Add(Center(Kit.Text("Hotkey", 13, Kit.Fg3), 1));
        columns.Children.Add(Center(Kit.Text("Global Hotkey", 13, Kit.Fg3), 2));

        var stack = new StackPanel();
        foreach (var group in actions.GroupBy(a => a.Group))
        {
            var head = Kit.Text(group.Key, 16, Kit.Fg2, FontWeights.SemiBold);
            head.Margin = new Thickness(0, 26, 0, 12);
            stack.Children.Add(head);
            _heads.Add((group.Key, head));
            foreach (var a in group)
            {
                var row = Row(a);
                _rows[a.Id] = row;
                stack.Children.Add(row);
            }
        }
        _empty = Kit.Text("No shortcut matches the search.", 14, Kit.Fg3);
        _empty.Margin = new Thickness(0, 30, 0, 0);
        _empty.Visibility = Visibility.Collapsed;
        stack.Children.Add(_empty);
        var note = Note("Click a key, then press the new combination. Esc keeps it, Backspace removes it.", 26);
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        stack.Children.Add(note);

        var scroll = new ScrollViewer
        {
            Content = stack, Height = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0),
            Style = (Style)Application.Current.FindResource("PanelScroll"),
        };
        var body = new StackPanel();
        body.Children.Add(top);
        body.Children.Add(columns);
        body.Children.Add(scroll);
        // Pinned under the list so it's read before anyone goes looking for the empty column.
        var soon = new Border
        {
            Height = 20, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(10), Background = Kit.AccentDim,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            Child = new TextBlock { Text = "Soon", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Kit.Accent,
                VerticalAlignment = VerticalAlignment.Center },
        };
        var later = Kit.Text("Global hotkeys (work while the player is in the background) are coming later.", 13, Kit.Fg3);
        later.VerticalAlignment = VerticalAlignment.Center;
        later.TextWrapping = TextWrapping.Wrap;
        var laterRow = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(soon, Dock.Left);
        laterRow.Children.Add(soon);
        laterRow.Children.Add(later);
        body.Children.Add(laterRow);
        Body = body;
    }

    /// <summary>A wide Action column and two equal key columns, as in the design.</summary>
    private static Grid Columns()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        return g;
    }

    private static FrameworkElement Center(FrameworkElement e, int column)
    {
        e.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(e, column);
        return e;
    }

    // The class handler runs before ThemedDialog's own Esc/Enter handler, so a key being recorded never closes the dialog.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        OnKey(this, e);
        if (!e.Handled) base.OnPreviewKeyDown(e);
    }

    private FrameworkElement Row(ShortcutAction a)
    {
        var row = Columns();
        row.Height = 42;
        row.Margin = new Thickness(0, 0, 0, 8);
        var label = Kit.Text(a.Label, 14, Kit.Fg1);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);

        var text = Kit.Text("", 14, Kit.Fg1, FontWeights.SemiBold);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        var pen = Kit.Icon("ui-edit", 16);
        pen.HorizontalAlignment = HorizontalAlignment.Right;
        pen.VerticalAlignment = VerticalAlignment.Center;
        pen.Margin = new Thickness(0, 0, 12, 0);
        pen.Visibility = a.Fixed ? Visibility.Collapsed : Visibility.Visible;
        var chips = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        _chips[a.Id] = chips;
        var cap = new Border
        {
            Height = 40, Margin = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            Child = new Grid { Children = { text, chips, pen } },
            Cursor = a.Fixed ? null : Cursors.Hand,
            ToolTip = a.Fixed ? "Esc always does this" : "Default: " + a.Default,
        };
        if (!a.Fixed) cap.MouseLeftButtonUp += (_, e) => { e.Handled = true; Listen(a.Id); };
        Grid.SetColumn(cap, 1);
        row.Children.Add(cap);
        _caps[a.Id] = (cap, text, pen);
        Paint(a.Id);

        // Not editable yet: no pen, nothing that looks clickable, just a quiet placeholder until global hotkeys exist.
        var none = Kit.Text("—", 14, Kit.Fg3);
        none.HorizontalAlignment = HorizontalAlignment.Center;
        none.VerticalAlignment = VerticalAlignment.Center;
        var global = new Border
        {
            Height = 40, Margin = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(6), Background = GlobalFace,
            Opacity = 0.6, Child = none, ToolTip = "Global hotkeys are coming later",
        };
        Grid.SetColumn(global, 2);
        row.Children.Add(global);
        return row;
    }

    private void Paint(string id)
    {
        var (cap, text, pen) = _caps[id];
        var action = _actions.First(a => a.Id == id);
        bool listening = _listening == id, custom = _keys[id] != action.Default;
        bool asChips = !listening && _keys[id] != "None";
        text.Text = listening ? "Press a key…" : asChips ? "" : "—";
        text.Visibility = asChips ? Visibility.Collapsed : Visibility.Visible;
        var chips = _chips[id];
        chips.Children.Clear();
        if (asChips)
            foreach (var part in Display(_keys[id]).Split(" + "))
                chips.Children.Add(KeyChip(part, custom));
        cap.Background = listening ? Kit.AccentWash : custom ? CapCustom : CapFace;
        cap.BorderBrush = listening || custom ? Kit.Accent : Brushes.Transparent;
        text.Foreground = listening || custom ? Kit.Accent : Kit.Fg1;
        pen.Opacity = listening ? 0 : 0.7;
    }

    private static string Display(string gesture) => gesture == "Escape" ? "Esc" : gesture.Replace("+", " + ");

    /// <summary>One key of a combination, styled like the key chips in tooltips.</summary>
    private static Border KeyChip(string key, bool custom) => new()
    {
        MinWidth = 24, Height = 24, Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(7, 0, 7, 0),
        CornerRadius = new CornerRadius(5), Background = custom ? Kit.AccentDim : ChipFace,
        Child = new TextBlock
        {
            Text = key, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = custom ? Kit.Accent : ChipText,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private void Filter()
    {
        var q = _search.Text.Trim();
        bool Hit(ShortcutAction a)
        {
            if (q.Length == 0) return true;
            bool label = a.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || a.Group.Contains(q, StringComparison.OrdinalIgnoreCase);
            var key = _keys[a.Id];
            bool hotkey = key.Contains(q, StringComparison.OrdinalIgnoreCase) || Display(key).Contains(q, StringComparison.OrdinalIgnoreCase);
            return _field switch { 1 => label, 2 => hotkey, _ => label || hotkey };
        }
        int shown = 0;
        foreach (var a in _actions)
        {
            bool hit = Hit(a);
            if (hit) shown++;
            _rows[a.Id].Visibility = hit ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var (group, head) in _heads)
            head.Visibility = _actions.Any(a => a.Group == group && _rows[a.Id].Visibility == Visibility.Visible)
                ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Listen(string id)
    {
        if (_actions.First(a => a.Id == id).Fixed) return;
        var previous = _listening;
        _listening = _listening == id ? null : id;
        if (previous != null) Paint(previous);
        Paint(id);
        // The key being recorded goes to the dialog, not the search box.
        if (_listening != null) Keyboard.Focus(this);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_listening == null) return;
        e.Handled = true;
        Record(Keyboard.Modifiers, e.Key == Key.System ? e.SystemKey : e.Key);
    }

    private void Record(ModifierKeys mods, Key key)
    {
        if (_listening is not { } id) return;
        if (key == Key.Escape) { _listening = null; Paint(id); return; }
        string? gesture = key is Key.Back or Key.Delete && mods == ModifierKeys.None ? "None" : MainWindow.GestureText(mods, key);
        if (gesture == null) return; // a bare modifier: wait for the rest of the combination
        _listening = null;
        // One key, one command: whatever had this key gives it up.
        if (gesture != "None")
            foreach (var other in _keys.Where(k => k.Key != id && k.Value == gesture).Select(k => k.Key).ToList())
            {
                _keys[other] = "None";
                Paint(other);
            }
        _keys[id] = gesture;
        Paint(id);
    }

    internal void TestListen(string id) => Listen(id);

    internal void TestKey(ModifierKeys mods, Key key) => Record(mods, key);

    internal void TestSave() => DialogResult = true;

    internal void TestSearch(string text, int field)
    {
        _field = field;
        _search.Text = text;
        Filter();
    }

    internal string TestState() =>
        $"listening={_listening ?? "-"} shown={_actions.Count(a => _rows[a.Id].Visibility == Visibility.Visible)}/{_actions.Count} "
        + string.Join(" ", _keys.Where(k => k.Value != _actions.First(a => a.Id == k.Key).Default).Select(k => $"{k.Key}={k.Value}"));

    public static Dictionary<string, string>? Edit(Window owner, IReadOnlyList<ShortcutAction> actions, Dictionary<string, string> keys)
    {
        var dlg = new ShortcutsDialog(owner, actions, keys);
        return dlg.ShowDialog() == true ? dlg._keys : null;
    }
}
