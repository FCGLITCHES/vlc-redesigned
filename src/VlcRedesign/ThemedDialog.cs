using System.Windows.Documents;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Frame shared by the Figma dialogs (046 "Open network stream", 047 "New Playlist"): a 14px-radius #191919 card,
/// 50px #090909 header with a close button, and a Cancel / Save footer.
/// </summary>
public class ThemedDialog : Window
{
    private static readonly Brush HintFg = Kit.Frozen("#404040");
    private static readonly Brush SaveOff = Kit.Frozen("#202020");
    private readonly ContentControl _body = new() { Margin = new Thickness(20, 28, 20, 0) };
    private readonly Border _save;
    private readonly Border _cancel;
    private readonly TextBlock _saveText;
    private readonly TextBlock _cancelText;
    private readonly ContentControl _footerMiddle = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private bool _canSave = true;

    protected ThemedDialog(Window owner, string title, double width, string save = "Save")
    {
        Owner = owner;
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = Kit.Inter;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        // Hand activation back before the dialog goes away, or Windows may bring another app forward.
        Closing += (_, _) => owner.Activate();

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(50) });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new Grid { Margin = new Thickness(20, 0, 15, 0) };
        head.Children.Add(Kit.Text(title, 14, Kit.Fg2));
        var close = Kit.IconButton("close", OnCancel, "Close");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Center;
        close.Padding = new Thickness(4);
        head.Children.Add(close);
        var header = new Border { Background = Kit.HeaderFill, CornerRadius = new CornerRadius(14, 14, 0, 0), Child = head };
        // DragMove captures the mouse, so starting it over the close button would swallow that button's click.
        header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && !close.IsMouseOver) DragMove(); };
        grid.Children.Add(header);

        Grid.SetRow(_body, 1);
        grid.Children.Add(_body);

        var footer = new Grid { Margin = new Thickness(20, 40, 20, 20) };
        _cancel = Button("Cancel", Kit.Frozen("#1B1B1B"), Kit.Fg2, () => OnCancelButton(), out _cancelText);
        _cancel.HorizontalAlignment = HorizontalAlignment.Left;
        footer.Children.Add(_cancel);
        footer.Children.Add(_footerMiddle);
        _save = Button(save, (Brush)Application.Current.FindResource("Brush.BG.AccentBright"), Kit.Accent, () =>
        {
            if (_canSave) OnSave();
        }, out _saveText);
        _save.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(_save);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);

        Content = new Border
        {
            Margin = new Thickness(24, 16, 24, 32), Width = width, CornerRadius = new CornerRadius(14),
            Background = (Brush)Application.Current.FindResource("Brush.Menu"), Child = grid,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 8, Direction = 270, Opacity = 0.46 },
        };

        LightDismiss.Attach(this, () =>
        {
            if (!CanLightDismiss) return;
            OnCancel();
            if (IsVisible) Close();
        });

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { OnCancel(); e.Handled = true; }
            else if (e.Key == Key.Enter && !(Keyboard.FocusedElement is TextBox { AcceptsReturn: true }) && _canSave)
            {
                OnSave();
                e.Handled = true;
            }
        };
    }

    protected UIElement Body { set => _body.Content = value; }

    protected bool CanSave
    {
        get => _canSave;
        set
        {
            _canSave = value;
            _save.Background = value ? (Brush)Application.Current.FindResource("Brush.BG.AccentBright") : SaveOff;
            _saveText.Foreground = value ? Kit.Accent : Kit.Fg3;
            _save.Cursor = value ? Cursors.Hand : null;
        }
    }

    protected virtual void OnSave() => DialogResult = true;

    protected virtual void OnCancel() => DialogResult = false;

    /// <summary>The button on the left, which a dialog of several steps uses to go back. Closing the window is always <see cref="OnCancel"/>.</summary>
    protected virtual void OnCancelButton() => OnCancel();

    /// <summary>Something small between the two buttons.</summary>
    protected UIElement FooterMiddle { set => _footerMiddle.Content = value; }

    /// <summary>Whether a click elsewhere in the app may cancel the dialog (not while it is busy with work).</summary>
    protected virtual bool CanLightDismiss => true;

    protected string SaveLabel { set => _saveText.Text = value; }

    protected string CancelLabel { set => _cancelText.Text = value; }

    /// <summary>Messages with a single answer have no Cancel button.</summary>
    protected bool CancelVisible { set => _cancel.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }

    private static Border Button(string text, Brush fill, Brush fg, Action click, out TextBlock label)
    {
        label = Kit.Text(text, 14, fg, FontWeights.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        // 100 wide like Figma; longer labels ("Open Disc Image…") grow the button instead of clipping.
        var b = new Border
        {
            MinWidth = 100, Height = 32, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(6), Background = fill,
            Child = label, Cursor = Cursors.Hand,
        };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    /// <summary>Figma "Frame 86" input: #090909, radius 5, 1px #191919 stroke, #404040 placeholder.</summary>
    protected static Border Field(string placeholder, out TextBox box, double height = 35)
    {
        var hint = Kit.Text(placeholder, 14, HintFg);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(2, 0, 0, 0);
        box = new TextBox
        {
            FontFamily = Kit.Inter, FontSize = 14, Foreground = Kit.Fg1, CaretBrush = Kit.Accent, SelectionBrush = Kit.Accent,
            SelectionOpacity = 0.35, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var b = box;
        box.TextChanged += (_, _) => hint.Visibility = b.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var g = new Grid();
        g.Children.Add(hint);
        g.Children.Add(box);
        return new Border
        {
            Height = height, Background = Kit.Field, BorderBrush = Kit.FieldStroke, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 0, 9, 0), Child = g,
        };
    }

    protected static TextBlock Heading(string text, double top = 0)
    {
        var t = Kit.Text(text, 16, Kit.Frozen("#C6C6C6"));
        t.Margin = new Thickness(0, top, 0, 0);
        return t;
    }

    protected static TextBlock Note(string text, double top = 21)
    {
        var t = Kit.Text(text, 14, Kit.Fg3);
        t.Margin = new Thickness(0, top, 0, 0);
        return t;
    }
}

/// <summary>One-field dialog in the same style (rename, add podcast / radio station…).</summary>
public sealed class InputDialog : ThemedDialog
{
    private readonly TextBox _box;

    private InputDialog(Window owner, string title, string heading, string note, string placeholder, string initial, string save)
        : base(owner, title, 560, save)
    {
        var field = Field(placeholder, out _box);
        field.Margin = new Thickness(1, 17, 1, 0);
        _box.Text = initial;
        var box = _box;
        _box.TextChanged += (_, _) => CanSave = box.Text.Trim().Length > 0;
        CanSave = initial.Trim().Length > 0;
        var stack = new StackPanel();
        stack.Children.Add(Heading(heading));
        if (note.Length > 0) stack.Children.Add(Note(note));
        stack.Children.Add(field);
        Body = stack;
        Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
    }

    public static string? Ask(Window owner, string title, string heading, string note, string placeholder, string initial = "",
        string save = "Save")
    {
        var dlg = new InputDialog(owner, title, heading, note, placeholder, initial, save);
        return dlg.ShowDialog() == true ? dlg._box.Text.Trim() : null;
    }
}

/// <summary>Figma "New Playlist" (6259:14954): title + thumbnail, then a drop box for the files.</summary>
public sealed class NewPlaylistDialog : ThemedDialog
{
    private readonly TextBox _name;
    private readonly List<string> _files = [];
    private string? _thumbnail;

    private NewPlaylistDialog(Window owner, IEnumerable<string> files) : base(owner, "New Playlist", 713)
    {
        _files.AddRange(files);
        var root = new StackPanel();

        // Playlist Details: text on the left, 108px thumbnail picker on the right.
        var details = new Grid();
        details.ColumnDefinitions.Add(new ColumnDefinition());
        details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });
        var left = new StackPanel();
        left.Children.Add(Heading("Playlist Details", 0));
        left.Children.Add(Note("The playlist will be saved and displayed with this title and thumbnail."));
        var field = Field("e.g., Favorite Videos", out _name, 33);
        field.Margin = new Thickness(1, 33, 0, 0);
        left.Children.Add(field);
        details.Children.Add(left);

        var thumbImage = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        var plus = PlusButton(30, 30);
        var thumbGrid = new Grid();
        thumbGrid.Children.Add(thumbImage);
        thumbGrid.Children.Add(plus);
        var thumb = new Border
        {
            Width = 108, Height = 108, CornerRadius = new CornerRadius(6), Background = Kit.Field, Child = thumbGrid,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand,
            ClipToBounds = true, ToolTip = "Choose a thumbnail image",
        };
        thumb.MouseLeftButtonUp += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp", Title = "Choose Playlist Thumbnail", ClientGuid = PickerMemory.Images };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                thumbImage.Source = new BitmapImage(new Uri(dlg.FileName));
                thumbImage.Visibility = Visibility.Visible;
                plus.Visibility = Visibility.Collapsed;
                _thumbnail = dlg.FileName;
            }
            catch (Exception ex) when (ex is NotSupportedException or IOException or UriFormatException) { }
        };
        Grid.SetColumn(thumb, 1);
        details.Children.Add(thumb);
        root.Children.Add(details);

        root.Children.Add(Heading("Select Files", 40));
        root.Children.Add(Note("These files will be added to the playlist."));

        // Dashed drop box.
        var prompt = Kit.Text("", 14, Kit.Fg3);
        prompt.HorizontalAlignment = HorizontalAlignment.Center;
        prompt.TextAlignment = TextAlignment.Center;
        prompt.TextWrapping = TextWrapping.Wrap;
        prompt.MaxWidth = 600;
        var add = PlusButton(84, 30);
        add.Margin = new Thickness(0, 20, 0, 0);
        add.HorizontalAlignment = HorizontalAlignment.Center;
        var inner = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        inner.Children.Add(prompt);
        inner.Children.Add(add);
        var dash = new Rectangle
        {
            Stroke = Kit.Frozen("#3A3A3A"), StrokeThickness = 1.5, StrokeDashArray = [3, 3], RadiusX = 6, RadiusY = 6,
            Fill = Kit.Field,
        };
        var dropGrid = new Grid { Height = 184, Margin = new Thickness(0, 31, 0, 0), AllowDrop = true, Cursor = Cursors.Hand };
        dropGrid.Children.Add(dash);
        dropGrid.Children.Add(inner);
        void Refresh()
        {
            prompt.Text = _files.Count == 0
                ? "Drag files into the box or click here to select files."
                : $"{_files.Count} file{(_files.Count == 1 ? "" : "s")} selected: " +
                  string.Join(", ", _files.Take(4).Select(PlayerService.DisplayName)) + (_files.Count > 4 ? ", …" : "");
            prompt.Foreground = _files.Count == 0 ? Kit.Fg3 : Kit.Fg1;
        }
        void AddInputs(IEnumerable<string> inputs)
        {
            foreach (var p in inputs)
            {
                if (Directory.Exists(p)) _files.AddRange(PlayerService.MediaInFolder(p));
                else if (!_files.Contains(p, StringComparer.OrdinalIgnoreCase)) _files.Add(p);
            }
            Refresh();
        }
        dropGrid.MouseLeftButtonUp += (_, _) =>
        {
            var dlg = new OpenFileDialog { Multiselect = true, Filter = MediaFormats.OpenFileFilter, Title = "Add Files to Playlist", ClientGuid = PickerMemory.Media };
            if (dlg.ShowDialog(this) == true) AddInputs(dlg.FileNames);
        };
        dropGrid.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        dropGrid.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped) AddInputs(dropped);
            e.Handled = true;
        };
        Refresh();
        root.Children.Add(dropGrid);
        Body = root;

        var nameBox = _name;
        _name.TextChanged += (_, _) => CanSave = nameBox.Text.Trim().Length > 0;
        CanSave = false;
        Loaded += (_, _) => nameBox.Focus();
    }

    private static Border PlusButton(double w, double h) => new()
    {
        Width = w, Height = h, CornerRadius = new CornerRadius(4), Background = Kit.Raised, Child = Kit.Icon("ui-add"),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
    };

    public static UserPlaylist? Ask(Window owner, IEnumerable<string>? files = null)
    {
        var dlg = new NewPlaylistDialog(owner, files ?? []);
        if (dlg.ShowDialog() != true) return null;
        return new UserPlaylist { Name = dlg._name.Text.Trim(), Items = dlg._files, Thumbnail = dlg._thumbnail };
    }
}

/// <summary>Message or question in the dialog style: libVLC errors and questions, confirmations.</summary>
public sealed class MessageDialog : ThemedDialog
{
    private MessageDialog(Window owner, string title, string heading, string text, string ok, string? cancel)
        : base(owner, title, 520, ok)
    {
        CancelVisible = cancel != null;
        if (cancel != null) CancelLabel = cancel;
        var stack = new StackPanel();
        stack.Children.Add(Heading(heading));
        if (text.Length > 0)
        {
            var note = Note(text);
            note.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(note);
        }
        Body = stack;
    }

    /// <summary>True when the main button was chosen; with no <paramref name="cancel"/> it is a plain message.</summary>
    public static bool Show(Window owner, string title, string heading, string text, string ok = "OK", string? cancel = null)
    {
        var dlg = new MessageDialog(owner, title, heading, text, ok, cancel);
        return dlg.ShowDialog() == true;
    }

    /// <summary>Closes the dialog from outside (libVLC withdrew the question).</summary>
    public static MessageDialog Create(Window owner, string title, string heading, string text, string ok, string? cancel) =>
        new(owner, title, heading, text, ok, cancel);
}

/// <summary>About: the logo, version chips and the credits, with links.</summary>
public sealed class AboutDialog : ThemedDialog
{
    private AboutDialog(Window owner, string version, string libVlc) : base(owner, "About VLC", 560, "OK")
    {
        CancelVisible = false;
        var stack = new StackPanel();

        var hero = new StackPanel { Orientation = Orientation.Horizontal };
        hero.Children.Add(Kit.Icon("logo", 44));
        var names = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Kit.Text("VLC Media Player", 18, Kit.Frozen("#EAEAEA"), FontWeights.SemiBold));
        var sub = Kit.Text("Redesign", 13, Kit.Fg2);
        sub.Margin = new Thickness(0, 2, 0, 0);
        names.Children.Add(sub);
        hero.Children.Add(names);
        stack.Children.Add(hero);

        var chips = new WrapPanel { Margin = new Thickness(0, 20, 0, 0) };
        chips.Children.Add(Chip("v" + version, true));
        chips.Children.Add(Chip("libVLC " + libVlc, false));
        chips.Children.Add(Chip("LGPL-2.1", false));
        stack.Children.Add(chips);

        var update = UpdateLine.Build(() => { _restart = true; Close(); });
        update.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(update);

        var give = Kit.Clickable(new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(12, 7, 16, 7), HorizontalAlignment = HorizontalAlignment.Left,
            Children = { Kit.Icon("ui-favorite-active", 20), Kit.Text("  Leave a tip", 14, Kit.Fg1, FontWeights.SemiBold) },
        }, Links.Donate, 8);
        var giving = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0),
            Children = { new Border { Background = Kit.Frozen("#232323"), CornerRadius = new CornerRadius(8), Child = give } },
        };
        var whom = Kit.Text("I make this app on my own. Even a small tip helps me maintain it.", 12.5, Kit.Fg3);
        whom.VerticalAlignment = VerticalAlignment.Center;
        whom.Margin = new Thickness(14, 0, 0, 0);
        giving.Children.Add(whom);
        stack.Children.Add(giving);

        var credits = new TextBlock
        {
            Margin = new Thickness(0, 20, 0, 0), FontFamily = Kit.Inter, FontSize = 13, Foreground = Kit.Fg3,
            TextWrapping = TextWrapping.Wrap, LineHeight = 20,
        };
        credits.Inlines.Add("Playback by ");
        credits.Inlines.Add(Link("libVLC", "https://www.videolan.org/vlc/libvlc.html"));
        credits.Inlines.Add(" (VideoLAN). Interface after ");
        credits.Inlines.Add(Link("Juxtopposed's VLC Redesign", "https://www.figma.com/community/file/1691465999134370980"));
        credits.Inlines.Add(". ");
        credits.Inlines.Add(Link("Inter", "https://rsms.me/inter/"));
        credits.Inlines.Add(" typeface, SIL Open Font License. An unofficial project, not made or endorsed by VideoLAN. ");
        credits.Inlines.Add(Link("Website", Updater.Website + "?ref=app-" + Usage.Platform));
        credits.Inlines.Add(" · ");
        credits.Inlines.Add(Link("What's new", Updater.Website + "changelog?ref=app-" + Usage.Platform));
        credits.Inlines.Add(" · ");
        credits.Inlines.Add(Link("Source code", Updater.Project));
        credits.Inlines.Add(" · ");
        credits.Inlines.Add(Link("Privacy", Usage.PrivacyPage));
        stack.Children.Add(credits);
        Body = stack;
    }

    private static Border Chip(string text, bool accent) => new()
    {
        Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(11, 5, 11, 5), CornerRadius = new CornerRadius(999),
        Background = accent ? Kit.AccentDim : Kit.Frozen("#232323"),
        Child = Kit.Text(text, 12.5, accent ? Kit.Accent : Kit.Fg1, accent ? FontWeights.SemiBold : FontWeights.Normal),
    };

    internal static System.Windows.Documents.Hyperlink Link(string text, string url)
    {
        var link = new System.Windows.Documents.Hyperlink(new Run(text))
        {
            Foreground = Kit.Fg1, Cursor = Cursors.Hand, ToolTip = url,
        };
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        };
        return link;
    }

    private bool _restart;

    /// <summary>True when the user pressed "Restart to update" there.</summary>
    public static bool Show(Window owner, string version, string libVlc)
    {
        var about = new AboutDialog(owner, version, libVlc);
        about.ShowDialog();
        return about._restart;
    }
}

/// <summary>Shown once to those who had the app before it had telemetry, or before that said what the computer is: what it sends, and a way to turn it off right here.</summary>
public sealed class UsageDialog : ThemedDialog
{
    private UsageDialog(Window owner, bool again) : base(owner, "Telemetry", 520, "OK")
    {
        CancelLabel = "Turn off";
        var s = new StackPanel();
        s.Children.Add(Heading(again ? "Telemetry now includes your hardware" : "Telemetry is on"));
        var text = Note((again
            ? "Many problems happen with only one kind of graphics card or driver, so from this version on the app also sends its model, and the processor, memory, screen and language."
            : "The app now counts which parts of it are used, where errors happen and on what hardware, so I can see what to fix first.") + " It's anonymous, and never includes the names of your files, what you watch, links or searches.", 12);
        text.TextWrapping = TextWrapping.Wrap;
        text.LineHeight = 21;
        s.Children.Add(text);
        var more = new TextBlock { Margin = new Thickness(0, 14, 0, 0), FontFamily = Kit.Inter, FontSize = 13, Foreground = Kit.Fg3, TextWrapping = TextWrapping.Wrap };
        more.Inlines.Add("You can turn it off at any time under Settings → Privacy. ");
        more.Inlines.Add(AboutDialog.Link("What is sent", Usage.PrivacyPage));
        s.Children.Add(more);
        Body = s;
    }

    protected override bool CanLightDismiss => false;

    /// <summary>True when the user turned it off, or closed the window without an OK.</summary>
    public static bool TurnedOff(Window owner, bool again) => new UsageDialog(owner, again).ShowDialog() != true;
}
