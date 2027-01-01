using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>Layout helpers shared by the tool dialogs below (the Figma file has no frames for them; they reuse 046/047's parts).</summary>
internal static class DialogParts
{
    public static readonly Brush Bright = Kit.Frozen("#C6C6C6");

    public static FrameworkElement Labeled(string label, FrameworkElement control, double top = 24)
    {
        var stack = new StackPanel { Margin = new Thickness(0, top, 0, 0) };
        var t = Kit.Text(label, 14, Kit.Fg2);
        t.Margin = new Thickness(0, 0, 0, 10);
        stack.Children.Add(t);
        stack.Children.Add(control);
        return stack;
    }

    /// <summary>Label on the left, toggle on the right.</summary>
    public static FrameworkElement ToggleLine(string label, bool value, Action<bool> changed, double top = 22)
    {
        var g = new Grid { Margin = new Thickness(0, top, 0, 0) };
        var t = Kit.Text(label, 14, Kit.Fg2);
        t.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(t);
        var toggle = Kit.Toggle(value, changed);
        toggle.HorizontalAlignment = HorizontalAlignment.Right;
        g.Children.Add(toggle);
        return g;
    }

    /// <summary>A text field with a raised button at its end (Browse…).</summary>
    public static FrameworkElement FieldWithButton(Border field, string button, Action click)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(field);
        var b = Kit.WideButton(button, null, click, 35);
        b.Width = 100;
        b.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(b, 1);
        g.Children.Add(b);
        return g;
    }

    /// <summary>A 6px progress track: #090909 with the accent fill growing from the left.</summary>
    public static (FrameworkElement Root, Action<double> Set) Progress()
    {
        var fill = new Border { CornerRadius = new CornerRadius(3), Background = Kit.Accent, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = Kit.Field, Child = fill };
        return (track, v => fill.Width = Math.Clamp(v, 0, 1) * Math.Max(0, track.ActualWidth));
    }

    /// <summary>A fact: small dim label over a larger bright value — the hierarchy carries the list, no rules between items.</summary>
    public static FrameworkElement Fact(string label, string value, double width = 196)
    {
        var stack = new StackPanel { Width = width, Margin = new Thickness(0, 0, 12, 20) };
        var l = Kit.Text(label.ToUpperInvariant(), 11, Kit.Fg3, FontWeights.SemiBold);
        l.Margin = new Thickness(0, 0, 0, 5);
        stack.Children.Add(l);
        var v = Kit.Text(value, 15, Bright);
        v.TextWrapping = TextWrapping.Wrap;
        v.TextTrimming = TextTrimming.CharacterEllipsis;
        v.MaxHeight = 44;
        v.ToolTip = value;
        stack.Children.Add(v);
        return stack;
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} bytes",
    };

    public static string Duration(long ms)
    {
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    public static string LocalAddress()
    {
        try
        {
            return Dns.GetHostAddresses(Dns.GetHostName())
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))?.ToString() ?? "localhost";
        }
        catch (SocketException) { return "localhost"; }
    }
}

// <summary>Convert: transcodes files with libVLC, showing progress per file.</summary>
public sealed class ConvertDialog : ThemedDialog
{
    private readonly List<string> _files;
    private readonly AppSettings _settings;
    private readonly TextBlock _sources;
    private readonly TextBox _folder;
    private readonly Border _folderField;
    private readonly TextBlock _folderError;
    private readonly StackPanel _progress = new() { Margin = new Thickness(0, 26, 0, 0) };
    private int _profile;
    private Converter? _converter;
    private bool _running, _finished;
    private string? _lastOutput;

    private ConvertDialog(Window owner, AppSettings settings, IEnumerable<string> files) : base(owner, "Convert", 680, "Start")
    {
        _settings = settings;
        _files = files.Where(File.Exists).ToList();
        _profile = Math.Clamp((int)settings.General.Num("convert.profile", 0), 0, ConvertProfile.All.Length - 1);
        var body = new StackPanel();
        body.Children.Add(Heading("Source"));
        _sources = Note("");
        _sources.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(_sources);
        var choose = Kit.WideButton("Choose Files…", "ui-add", ChooseFiles, 35);
        choose.Margin = new Thickness(0, 16, 0, 0);
        choose.HorizontalAlignment = HorizontalAlignment.Left;
        choose.Width = 160;
        body.Children.Add(choose);

        body.Children.Add(Heading("Profile", 32));
        var profiles = Kit.Dropdown(ConvertProfile.All.Select(p => p.Name).ToList(), _profile, i =>
        {
            _profile = i;
            _settings.General.Set("convert.profile", i);
        }, double.NaN, 40);
        profiles.Margin = new Thickness(0, 16, 0, 0);
        body.Children.Add(profiles);

        body.Children.Add(Heading("Destination", 32));
        body.Children.Add(Note("Leave empty to save each file next to its original. Existing files are never overwritten."));
        var field = Field("Next to the original file", out _folder);
        _folderField = field;
        _folder.Text = settings.General.Get("convert.folder");
        var folder = DialogParts.FieldWithButton(field, "Browse", () =>
        {
            var dlg = new OpenFolderDialog { Title = "Choose Destination Folder", ClientGuid = PickerMemory.ConvertOutput };
            if (dlg.ShowDialog(this) == true) _folder.Text = dlg.FolderName;
        });
        folder.Margin = new Thickness(0, 16, 0, 0);
        body.Children.Add(folder);
        // A folder that can't be created is reported here rather than in a second window over this one.
        _folderError = Kit.Text("", 13, FolderErrorFg);
        _folderError.TextWrapping = TextWrapping.Wrap;
        _folderError.Margin = new Thickness(1, 9, 0, 0);
        _folderError.Visibility = Visibility.Collapsed;
        body.Children.Add(_folderError);
        _folder.TextChanged += (_, _) => ShowFolderError(null);
        body.Children.Add(_progress);
        Body = body;
        RefreshSources();
    }

    private void ChooseFiles()
    {
        if (_running) return;
        var dlg = new OpenFileDialog { Multiselect = true, Filter = MediaFormats.OpenFileFilter, Title = "Choose Files to Convert", ClientGuid = PickerMemory.Media };
        if (dlg.ShowDialog(this) != true) return;
        _files.Clear();
        _files.AddRange(dlg.FileNames);
        _finished = false;
        SaveLabel = "Start";
        RefreshSources();
    }

    private static readonly Brush FolderErrorFg = Kit.Frozen("#F08A8D");
    private static readonly Brush FolderErrorStroke = Kit.Frozen("#E5484D");

    /// <summary>Marks the destination field as unusable (null clears it); Start stays off until the path changes.</summary>
    private void ShowFolderError(string? message)
    {
        if (message == null && _folderError.Visibility != Visibility.Visible) return;
        _folderError.Text = message ?? "";
        _folderError.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        _folderField.BorderBrush = message == null ? Kit.FieldStroke : FolderErrorStroke;
        if (!_running) CanSave = message == null && _files.Count > 0;
    }

    private void RefreshSources()
    {
        _sources.Text = _files.Count switch
        {
            0 => "No files selected.",
            1 => _files[0],
            _ => $"{_files.Count} files: " + string.Join(", ", _files.Take(3).Select(Path.GetFileName)) + (_files.Count > 3 ? ", …" : ""),
        };
        _sources.Foreground = _files.Count == 0 ? Kit.Fg3 : Kit.Fg1;
        CanSave = _files.Count > 0;
    }

    protected override async void OnSave()
    {
        if (_finished)
        {
            if (_lastOutput != null) SystemFeatures.Reveal(_lastOutput);
            return;
        }
        if (_running) return;
        var folder = _folder.Text.Trim();
        if (folder.Length > 0 && !Directory.Exists(folder))
        {
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowFolderError($"Can't create this folder: {ex.Message} Choose another location.");
                return;
            }
        }
        _settings.General.Set("convert.folder", folder);
        _running = true;
        CanSave = false;
        SaveLabel = "Converting…";
        _progress.Children.Clear();
        var profile = ConvertProfile.All[_profile];
        int ok = 0;
        foreach (var file in _files.ToList())
        {
            var dest = Converter.Destination(file, folder, profile);
            var name = Kit.Text(Path.GetFileName(dest), 14, Kit.Fg1);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var percent = Kit.Text("0%", 14, Kit.Fg3);
            percent.HorizontalAlignment = HorizontalAlignment.Right;
            var head = new Grid { Margin = new Thickness(0, 14, 0, 8) };
            head.Children.Add(name);
            head.Children.Add(percent);
            var (bar, set) = DialogParts.Progress();
            _progress.Children.Add(head);
            _progress.Children.Add(bar);

            _converter = new Converter();
            _converter.Progress += p => Dispatcher.BeginInvoke(() => { set(p); percent.Text = $"{p * 100:0}%"; });
            bool success = await _converter.RunAsync(file, dest, profile);
            _converter.Dispose();
            _converter = null;
            if (!_running) return; // cancelled and closed
            set(success ? 1 : 0);
            percent.Text = success ? "Done" : "Failed";
            percent.Foreground = success ? Kit.Accent : Kit.Frozen("#C0503A");
            if (success) { ok++; _lastOutput = dest; }
        }
        _running = false;
        _finished = true;
        CancelLabel = "Close";
        SaveLabel = ok > 0 ? "Show in Folder" : "Start";
        CanSave = ok > 0;
        if (ok == 0) _finished = false;
    }

    // A stray click must not stop a conversion that is under way.
    protected override bool CanLightDismiss => !_running;

    protected override void OnCancel()
    {
        if (_running)
        {
            _running = false;
            _converter?.Cancel();
        }
        DialogResult = false;
    }

    public static void Show(Window owner, AppSettings settings, IEnumerable<string> files) =>
        new ConvertDialog(owner, settings, files).ShowDialog();
}

/// <summary>Stream: serves the media over HTTP / RTSP / UDP while (optionally) still playing it here.</summary>
public sealed class StreamOutDialog : ThemedDialog
{
    private static readonly string[] Protocols = ["HTTP", "RTSP", "UDP"];
    private static readonly string[] Encodings = ["Keep original streams", "Video – re-encoded + AAC", "Audio – MP3"];
    private readonly AppSettings _settings;
    private readonly TextBox _port, _path;
    private readonly TextBlock _pathLabel;
    private int _protocol, _encoding;
    private bool _local;

    public string Chain { get; private set; } = "";
    public string Address { get; private set; } = "";

    private StreamOutDialog(Window owner, AppSettings settings, string source) : base(owner, "Stream", 620, "Stream")
    {
        _settings = settings;
        _local = settings.General.Bool("recording.local");
        var body = new StackPanel();
        body.Children.Add(Heading("Source"));
        var src = Note(PlayerService.DisplayName(source));
        src.Foreground = Kit.Fg1;
        src.TextTrimming = TextTrimming.CharacterEllipsis;
        body.Children.Add(src);

        body.Children.Add(Heading("Destination", 32));
        body.Children.Add(Note("Other devices on your network can open the address shown after you start streaming."));
        var seg = Kit.Segmented(Protocols, 0, i => { _protocol = i; UpdateFields(); });
        seg.Margin = new Thickness(0, 18, 0, 0);
        body.Children.Add(seg);

        var row = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var portField = Field("8080", out _port);
        _port.Text = "8080";
        row.Children.Add(DialogParts.Labeled("Port", portField, 0));
        var pathField = Field("stream", out _path);
        var pathBlock = DialogParts.Labeled("Path", pathField, 0);
        _pathLabel = (TextBlock)((StackPanel)pathBlock).Children[0];
        Grid.SetColumn(pathBlock, 2);
        row.Children.Add(pathBlock);
        body.Children.Add(row);

        body.Children.Add(Heading("Encoding", 32));
        var enc = Kit.Dropdown(Encodings, 0, i => _encoding = i, double.NaN, 40);
        enc.Margin = new Thickness(0, 16, 0, 0);
        body.Children.Add(enc);
        body.Children.Add(DialogParts.ToggleLine("Play locally while streaming", _local, v => _local = v, 26));
        Body = body;
        UpdateFields();
    }

    private void UpdateFields()
    {
        bool udp = _protocol == 2;
        _pathLabel.Text = udp ? "Destination address" : "Path";
        _path.Text = udp ? "239.255.12.42" : "stream";
        _port.Text = udp ? "1234" : _protocol == 1 ? "8554" : "8080";
    }

    protected override void OnSave()
    {
        if (!int.TryParse(_port.Text.Trim(), out var port) || port is < 1 or > 65535)
        {
            _port.Focus();
            return;
        }
        var path = _path.Text.Trim().Trim('/');
        var preset = _settings.General.Get("recording.preset").ToLowerInvariant();
        var tune = _settings.General.Get("recording.tune") switch
        {
            "Film" => "film", "Animation" => "animation", "Grain" => "grain", "Still image" => "stillimage",
            "Fast decode" => "fastdecode", "Zero latency" => "zerolatency", _ => null,
        };
        string venc = ConvertProfile.VideoEncoder(_settings.General.Get("performance.encoder"), preset, tune);
        bool video = _settings.General.Bool("recording.video"), audio = _settings.General.Bool("recording.audio");
        bool subs = _settings.General.Bool("recording.subs");
        string? transcode = _encoding switch
        {
            1 => $"transcode{{{(video ? venc + ",vb=3000" : "vcodec=none")},acodec={(audio ? "mp4a" : "none")},ab=160,channels=2,samplerate=48000,{(subs && video ? "soverlay" : "scodec=none")}}}",
            2 => "transcode{vcodec=none,acodec=mp3,ab=192,channels=2,samplerate=44100,scodec=none}",
            _ => null,
        };
        var host = DialogParts.LocalAddress();
        string output;
        switch (_protocol)
        {
            case 1:
                output = $"rtp{{sdp=rtsp://:{port}/{path}}}";
                Address = $"rtsp://{host}:{port}/{path}";
                break;
            case 2:
                output = $"std{{access=udp,mux=ts,dst={path}:{port}}}";
                Address = $"udp://@{path}:{port}";
                break;
            default:
                output = $"std{{access=http,mux=ts,dst=:{port}/{path}}}";
                Address = $"http://{host}:{port}/{path}";
                break;
        }
        var chain = (transcode != null ? transcode + ":" : "") + output;
        Chain = _local ? $"#duplicate{{dst=display,dst=\"{chain}\"}}" : "#" + chain;
        _settings.General.Set("recording.local", _local);
        DialogResult = true;
    }

    public static StreamOutDialog? Ask(Window owner, AppSettings settings, string source)
    {
        var dlg = new StreamOutDialog(owner, settings, source);
        return dlg.ShowDialog() == true ? dlg : null;
    }
}

/// <summary>Properties &amp; Metadata for a file, folder or playlist.</summary>
public sealed class PropertiesDialog : ThemedDialog
{
    private readonly string? _reveal;
    private readonly Func<bool>? _save;

    private PropertiesDialog(Window owner, string title, FrameworkElement body, string? reveal, Func<bool>? save)
        : base(owner, title, 700, save != null ? "Save" : "Show in Folder")
    {
        _reveal = reveal;
        _save = save;
        CancelLabel = "Close";
        CanSave = save != null || reveal != null;
        Body = new ScrollViewer
        {
            Content = body, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Style = (Style)Application.Current.FindResource("PanelScroll"),
        };
    }

    protected override void OnSave()
    {
        if (_save != null)
        {
            if (_save()) DialogResult = true;
            return;
        }
        if (_reveal != null) SystemFeatures.Reveal(_reveal);
    }

    private static FrameworkElement Header(string name, string location, string? thumbOf)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var image = new Image { Stretch = Stretch.UniformToFill };
        var thumb = new Border
        {
            Width = 160, Height = 90, CornerRadius = new CornerRadius(6), Background = Kit.Field, ClipToBounds = true,
            Child = new Grid { Children = { Kit.Icon("ui-thumbnail", 32), image } }, Margin = new Thickness(0, 0, 20, 0),
        };
        if (thumbOf != null) ShellThumbnails.Request(thumbOf, 320, src => image.Source = src);
        g.Children.Add(thumb);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var n = Kit.Text(name, 18, DialogParts.Bright, FontWeights.SemiBold);
        n.TextWrapping = TextWrapping.Wrap;
        text.Children.Add(n);
        var l = Kit.Text(location, 13, Kit.Fg3);
        l.TextWrapping = TextWrapping.Wrap;
        l.Margin = new Thickness(0, 8, 0, 0);
        text.Children.Add(l);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        return g;
    }

    private static void Group(StackPanel body, string title, IEnumerable<(string Label, string Value)> facts)
    {
        var list = facts.Where(f => !string.IsNullOrWhiteSpace(f.Value)).ToList();
        if (list.Count == 0) return;
        var h = Kit.Text(title, 16, DialogParts.Bright);
        h.Margin = new Thickness(0, 30, 0, 16);
        body.Children.Add(h);
        var wrap = new WrapPanel();
        foreach (var (label, value) in list) wrap.Children.Add(DialogParts.Fact(label, value));
        body.Children.Add(wrap);
    }

    /// <summary>Windows property-system values for a file (read on the UI thread; it is an STA).</summary>
    private static Dictionary<string, string> ShellProperties(string path, params string[] keys)
    {
        var result = new Dictionary<string, string>();
        try
        {
            if (FileProperties.Open()?.Of(path) is not { } item) return result;
            foreach (var key in keys)
            {
                object? v = item(key);
                result[key] = v switch
                {
                    null => "",
                    string s => s.Trim(),
                    IEnumerable e => string.Join(", ", e.Cast<object>().Select(o => o?.ToString()?.Trim()).Where(s => !string.IsNullOrEmpty(s))),
                    _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "",
                };
            }
        }
        catch (Exception) { }
        return result;
    }

    public static void Show(Window owner, string path)
    {
        var body = new StackPanel();
        if (Directory.Exists(path))
        {
            var dir = new DirectoryInfo(path);
            var media = PlayerService.MediaInFolder(path).ToList();
            long size = 0;
            foreach (var f in media) { try { size += new FileInfo(f).Length; } catch (IOException) { } }
            body.Children.Add(Header(dir.Name, dir.FullName, media.FirstOrDefault()));
            Group(body, "Folder", [
                ("Media files", media.Count.ToString()),
                ("Videos", media.Count(m => !MediaFormats.IsAudio(m)).ToString()),
                ("Songs", media.Count(MediaFormats.IsAudio).ToString()),
                ("Total size", DialogParts.Size(size)),
                ("Created", dir.CreationTime.ToString("d MMM yyyy, HH:mm")),
                ("Modified", dir.LastWriteTime.ToString("d MMM yyyy, HH:mm")),
            ]);
            new PropertiesDialog(owner, "Folder Info", body, path, null).ShowDialog();
            return;
        }
        if (!File.Exists(path))
        {
            body.Children.Add(Header(PlayerService.DisplayName(path), path, null));
            Group(body, "Stream", [("Address", path), ("Type", Uri.TryCreate(path, UriKind.Absolute, out var u) ? u.Scheme.ToUpperInvariant() : "")]);
            new PropertiesDialog(owner, "Properties & Metadata", body, null, null).ShowDialog();
            return;
        }

        var info = new FileInfo(path);
        var p = ShellProperties(path, "System.Media.Duration", "System.Video.FrameWidth", "System.Video.FrameHeight",
            "System.Video.FrameRate", "System.Video.EncodingBitrate", "System.Video.Compression", "System.Video.TotalBitrate",
            "System.Audio.ChannelCount", "System.Audio.SampleRate", "System.Audio.EncodingBitrate", "System.Audio.Format",
            "System.Title", "System.Music.Artist", "System.Music.AlbumTitle", "System.Music.Genre", "System.Music.TrackNumber",
            "System.Media.Year", "System.Comment");
        string Get(string k) => p.GetValueOrDefault(k, "");
        static string Kbps(string bps) => long.TryParse(bps, out var b) && b > 0 ? $"{b / 1000} kb/s" : "";
        string duration = ulong.TryParse(Get("System.Media.Duration"), out var ticks) && ticks > 0
            ? DialogParts.Duration((long)(ticks / 10000)) : "";
        string resolution = Get("System.Video.FrameWidth") is { Length: > 0 } w && Get("System.Video.FrameHeight") is { Length: > 0 } h
            ? $"{w} × {h}" : "";
        string fps = double.TryParse(Get("System.Video.FrameRate"), out var fr) && fr > 0 ? $"{fr / 1000:0.###} fps" : "";
        string channels = Get("System.Audio.ChannelCount") switch { "1" => "Mono", "2" => "Stereo", "6" => "5.1", "8" => "7.1", var c => c };
        string rate = double.TryParse(Get("System.Audio.SampleRate"), out var sr) && sr > 0 ? $"{sr / 1000:0.#} kHz" : "";

        body.Children.Add(Header(Path.GetFileNameWithoutExtension(path), info.DirectoryName ?? "", path));
        Group(body, "File", [
            ("Format", info.Extension.TrimStart('.').ToUpperInvariant()),
            ("Size", DialogParts.Size(info.Length)),
            ("Duration", duration),
            ("Created", info.CreationTime.ToString("d MMM yyyy, HH:mm")),
            ("Modified", info.LastWriteTime.ToString("d MMM yyyy, HH:mm")),
            ("Total bitrate", Kbps(Get("System.Video.TotalBitrate"))),
        ]);
        Group(body, "Video", [
            ("Resolution", resolution),
            ("Frame rate", fps),
            ("Codec", Get("System.Video.Compression")),
            ("Bitrate", Kbps(Get("System.Video.EncodingBitrate"))),
        ]);
        Group(body, "Audio", [
            ("Channels", channels),
            ("Sample rate", rate),
            ("Bitrate", Kbps(Get("System.Audio.EncodingBitrate"))),
        ]);
        Group(body, "Metadata", [
            ("Title", Get("System.Title")),
            ("Artist", Get("System.Music.Artist")),
            ("Album", Get("System.Music.AlbumTitle")),
            ("Genre", Get("System.Music.Genre")),
            ("Track", Get("System.Music.TrackNumber") is "0" ? "" : Get("System.Music.TrackNumber")),
            ("Year", Get("System.Media.Year") is "0" ? "" : Get("System.Media.Year")),
            ("Comment", Get("System.Comment")),
        ]);
        new PropertiesDialog(owner, "Properties & Metadata", body, path, null).ShowDialog();
    }

    /// <summary>Playlist details with an editable name; true when it was renamed.</summary>
    public static bool ShowPlaylist(Window owner, UserPlaylist playlist, PlayerService player)
    {
        var body = new StackPanel();
        body.Children.Add(Header(playlist.Name, $"{playlist.Items.Count} item{(playlist.Items.Count == 1 ? "" : "s")}",
            playlist.Thumbnail ?? playlist.Items.FirstOrDefault(File.Exists)));
        var field = Field("Playlist name", out var name);
        name.Text = playlist.Name;
        body.Children.Add(DialogParts.Labeled("Name", field, 28));
        long total = 0;
        int known = 0;
        foreach (var item in playlist.Items)
            if (player.DurationOf(item) is { } d) { total += d; known++; }
        Group(body, "Contents", [
            ("Items", playlist.Items.Count.ToString()),
            ("Videos", playlist.Items.Count(i => MediaFormats.IsMedia(i) && !MediaFormats.IsAudio(i)).ToString()),
            ("Songs", playlist.Items.Count(MediaFormats.IsAudio).ToString()),
            ("Streams", playlist.Items.Count(i => !File.Exists(i) && Uri.TryCreate(i, UriKind.Absolute, out var u) && !u.IsFile).ToString()),
            ("Total length", known > 0 ? DialogParts.Duration(total) + (known < playlist.Items.Count ? "+" : "") : ""),
            ("Missing files", playlist.Items.Count(i => Path.IsPathRooted(i) && !File.Exists(i)) is var m and > 0 ? m.ToString() : ""),
        ]);
        bool renamed = false;
        var dlg = new PropertiesDialog(owner, "Properties & Metadata", body, null, () =>
        {
            var n = name.Text.Trim();
            if (n.Length == 0) return false;
            renamed = n != playlist.Name;
            playlist.Name = n;
            return true;
        });
        dlg.ShowDialog();
        return renamed;
    }
}
