using System.IO;
using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace VlcRedesign.Services;

/// <summary>
/// The desktop's media keys and media panel on Linux (MPRIS, the D-Bus interface GNOME, KDE and playerctl use):
/// play, pause, previous, next, seek and volume, with the title and the position. Other systems have none here.
/// </summary>
public sealed class MediaControls : IPathMethodHandler
{
    private const string Root = "org.mpris.MediaPlayer2", PlayerFace = "org.mpris.MediaPlayer2.Player", Track = "/org/mpris/MediaPlayer2/track/";
    private readonly Avalonia.Controls.Window _window;
    private readonly PlayerService _player;
    private DBusConnection? _bus;
    private long _time;

    public string Path => "/org/mpris/MediaPlayer2";
    public bool HandlesChildPaths => false;

    private MediaControls(Avalonia.Controls.Window window, PlayerService player)
    {
        _window = window;
        _player = player;
    }

    public static MediaControls? TryCreate(Avalonia.Controls.Window window, PlayerService player)
    {
        // A test run keeps off the user's desktop unless it has one of its own.
        if (!OperatingSystem.IsLinux() || DBusAddress.Session is not { Length: > 0 } address) return null;
        var controls = new MediaControls(window, player);
        _ = controls.Start(address);
        return controls;
    }

    private async Task Start(string address)
    {
        try
        {
            var bus = new DBusConnection(address);
            await bus.ConnectAsync();
            bus.AddMethodHandler(this);
            // A second window adds its process to the name, as the interface asks.
            if (!await bus.TryRequestNameAsync(Root + ".vlc_redesigned", RequestNameOptions.None))
                await bus.TryRequestNameAsync($"{Root}.vlc_redesigned.instance{Environment.ProcessId}", RequestNameOptions.None);
            _bus = bus;
            _player.StateChanged += (_, _) => Changed("PlaybackStatus", "Metadata", "CanPlay", "CanPause", "CanSeek");
            _player.CurrentChanged += (_, _) => Changed("Metadata", "CanGoNext", "CanGoPrevious");
            _player.LengthChanged += (_, _) => Changed("Metadata", "CanSeek");
            _player.QueueChanged += (_, _) => Changed("CanGoNext", "CanGoPrevious");
            _player.VolumeChanged += (_, _) => Changed("Volume");
            _player.RateChanged += (_, _) => Changed("Rate");
            MediaTags.Changed += (_, _) => Changed("Metadata");
            _player.TimeChanged += (_, ms) =>
            {
                // Readers count the time on by themselves; only a jump is told.
                if (Math.Abs(ms - _time) > 1500) Signal(w =>
                {
                    w.WriteSignalHeader(null, Path, PlayerFace, "Seeked", "x");
                    w.WriteInt64(ms * 1000);
                    return w.CreateMessage();
                });
                _time = ms;
            };
            Diagnostics.Note("media controls: on the session bus");
        }
        catch (Exception e) { Diagnostics.Note("media controls unavailable: " + e.Message); }
    }

    private delegate MessageBuffer Writing(MessageWriter writer);

    private void Signal(Writing write)
    {
        if (_bus is not { } bus) return;
        try
        {
            using var writer = bus.GetMessageWriter();
            bus.TrySendMessage(write(writer));
        }
        catch (Exception e) { Diagnostics.Note("media controls: " + e.Message); }
    }

    private void Changed(params string[] names) => Dispatcher.UIThread.Post(() => Signal(w =>
    {
        w.WriteSignalHeader(null, Path, "org.freedesktop.DBus.Properties", "PropertiesChanged", "sa{sv}as");
        w.WriteString(PlayerFace);
        w.WriteDictionary(names.Select(n => new KeyValuePair<string, VariantValue>(n, Value(PlayerFace, n)!.Value)).ToArray());
        w.WriteArray(Array.Empty<string>());
        return w.CreateMessage();
    }));

    // ---------------------------------------------------------------- what it tells

    private static readonly string[] RootNames = ["CanQuit", "CanRaise", "HasTrackList", "Identity", "DesktopEntry", "SupportedUriSchemes", "SupportedMimeTypes"];
    private static readonly string[] PlayerNames = ["PlaybackStatus", "Rate", "MinimumRate", "MaximumRate", "Metadata", "Volume", "Position",
        "CanGoNext", "CanGoPrevious", "CanPlay", "CanPause", "CanSeek", "CanControl"];

    private VariantValue? Value(string face, string name) => (face, name) switch
    {
        (Root, "CanQuit" or "CanRaise") => VariantValue.Bool(true),
        (Root, "HasTrackList") => VariantValue.Bool(false),
        (Root, "Identity") => VariantValue.String("VLC Redesigned"),
        (Root, "DesktopEntry") => VariantValue.String("vlc-redesigned"),
        (Root, "SupportedUriSchemes") => VariantValue.Array(new[] { "file", "http", "https", "rtsp", "rtp", "udp", "smb" }),
        (Root, "SupportedMimeTypes") => VariantValue.Array(new[] { "video/mp4", "video/x-matroska", "video/webm", "video/x-msvideo", "audio/mpeg", "audio/flac", "audio/ogg" }),
        (PlayerFace, "PlaybackStatus") => VariantValue.String(_player.State switch { PlaybackState.Playing or PlaybackState.Opening => "Playing", PlaybackState.Paused => "Paused", _ => "Stopped" }),
        (PlayerFace, "Rate") => VariantValue.Double(_player.Rate),
        (PlayerFace, "MinimumRate") => VariantValue.Double(0.25),
        (PlayerFace, "MaximumRate") => VariantValue.Double(4),
        (PlayerFace, "Metadata") => Metadata(),
        (PlayerFace, "Volume") => VariantValue.Double(_player.Volume / 100.0),
        (PlayerFace, "Position") => VariantValue.Int64(Math.Max(0, _player.Time) * 1000),
        (PlayerFace, "CanGoNext") => VariantValue.Bool(_player.Queue.Count > 1 && (_player.Index + 1 < _player.Queue.Count || _player.Loop)),
        (PlayerFace, "CanGoPrevious" or "CanPlay" or "CanPause") => VariantValue.Bool(_player.Current != null),
        (PlayerFace, "CanSeek") => VariantValue.Bool(_player.Current != null && _player.IsSeekable),
        (PlayerFace, "CanControl") => VariantValue.Bool(true),
        _ => null,
    };

    private VariantValue Metadata()
    {
        var all = new Dict<string, VariantValue>();
        if (_player.Current is not { } path)
        {
            all.Add("mpris:trackid", VariantValue.ObjectPath(new ObjectPath("/org/mpris/MediaPlayer2/TrackList/NoTrack")));
            return all.AsVariantValue();
        }
        bool link = Uri.TryCreate(path, UriKind.Absolute, out var uri) && !uri.IsFile;
        var tag = link ? null : MediaTags.Get(path);
        string title = PlayerService.ItemTitles.GetValueOrDefault(path) ?? (tag is { Title.Length: > 0 } ? tag.Title : link ? path : System.IO.Path.GetFileNameWithoutExtension(path));
        all.Add("mpris:trackid", VariantValue.ObjectPath(new ObjectPath(Track + _player.Index)));
        all.Add("xesam:title", VariantValue.String(title));
        if (_player.Length > 0) all.Add("mpris:length", VariantValue.Int64(_player.Length * 1000));
        if (tag is { Artist.Length: > 0 }) all.Add("xesam:artist", VariantValue.Array(new[] { tag.Artist }));
        if (tag is { Album.Length: > 0 }) all.Add("xesam:album", VariantValue.String(tag.Album));
        if (!link) all.Add("xesam:url", VariantValue.String(new Uri(path).AbsoluteUri));
        return all.AsVariantValue();
    }

    // ---------------------------------------------------------------- what it is asked

    public async ValueTask HandleMethodAsync(MethodContext context)
    {
        if (context.IsDBusIntrospectRequest) { context.ReplyIntrospectXml([Introspection]); return; }
        string face = context.Request.InterfaceAsString ?? "", member = context.Request.MemberAsString ?? "";
        string a = "", b = "";
        long number = 0;
        VariantValue given = default;
        if (face == "org.freedesktop.DBus.Properties" && member is "Get" or "GetAll" or "Set") ReadProperty();
        else if (face == PlayerFace && member is "Seek" or "SetPosition" or "OpenUri") ReadCall();

        // The player belongs to the window's thread. The reply is written there too, in one go.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            try { Answer(); }
            catch (Exception e) { if (!context.ReplySent) context.ReplyError("org.freedesktop.DBus.Error.Failed", e.Message); }
        });

        void ReadProperty()
        {
            var reader = context.Request.GetBodyReader();
            a = reader.ReadString();
            if (member != "GetAll") b = reader.ReadString();
            if (member == "Set") given = reader.ReadVariantValue();
        }
        void ReadCall()
        {
            var reader = context.Request.GetBodyReader();
            if (member != "Seek") a = member == "OpenUri" ? reader.ReadString() : reader.ReadObjectPathAsString();
            if (member != "OpenUri") number = reader.ReadInt64();
        }
        void Answer()
        {
            switch (face, member)
            {
                case ("org.freedesktop.DBus.Properties", "Get"):
                {
                    if (Value(a, b) is not { } value) { context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", b); return; }
                    using var w = context.CreateReplyWriter("v");
                    w.WriteVariant(value);
                    context.Reply(w.CreateMessage());
                    return;
                }
                case ("org.freedesktop.DBus.Properties", "GetAll"):
                {
                    using var w = context.CreateReplyWriter("a{sv}");
                    w.WriteDictionary((a == Root ? RootNames : a == PlayerFace ? PlayerNames : [])
                        .Select(n => new KeyValuePair<string, VariantValue>(n, Value(a, n)!.Value)).ToArray());
                    context.Reply(w.CreateMessage());
                    return;
                }
                case ("org.freedesktop.DBus.Properties", "Set"):
                    if (b == "Volume") _player.Volume = (int)Math.Round(Math.Clamp(given.GetDouble() * 100, 0, _player.MaxVolume));
                    else if (b == "Rate" && given.GetDouble() > 0) _player.Rate = (float)Math.Clamp(given.GetDouble(), 0.25, 4);
                    break;
                case (Root, "Raise"): (_window as MainWindow)?.BringToFront(); break;
                case (Root, "Quit"): Dispatcher.UIThread.Post(_window.Close); break;
                case (PlayerFace, "PlayPause"): _player.TogglePlay(); break;
                case (PlayerFace, "Play") when _player.State != PlaybackState.Playing:
                case (PlayerFace, "Pause") when _player.State == PlaybackState.Playing: _player.TogglePlay(); break;
                case (PlayerFace, "Play" or "Pause"): break;
                case (PlayerFace, "Stop"): _player.Stop(); break;
                case (PlayerFace, "Next"): _player.Next(); break;
                case (PlayerFace, "Previous"): _player.Previous(); break;
                case (PlayerFace, "Seek"): _player.SeekTo(Math.Max(0, _player.Time + number / 1000)); break;
                case (PlayerFace, "SetPosition"):
                    if (a == Track + _player.Index && number >= 0 && number / 1000 <= _player.Length) _player.SeekTo(number / 1000);
                    break;
                case (PlayerFace, "OpenUri"): (_window as MainWindow)?.OpenForwarded([Uri.TryCreate(a, UriKind.Absolute, out var u) && u.IsFile ? u.LocalPath : a]); break;
                default: context.ReplyUnknownMethodError(); return;
            }
            Diagnostics.Note("media button " + member);
            if (context.NoReplyExpected) return;
            using var done = context.CreateReplyWriter("");
            context.Reply(done.CreateMessage());
        }
    }

    private static string Describe(string name, string type, bool set = false) => $"<property name=\"{name}\" type=\"{type}\" access=\"{(set ? "readwrite" : "read")}\"/>";

    private static readonly ReadOnlyMemory<byte> Introspection = System.Text.Encoding.UTF8.GetBytes(
        $"<interface name=\"{Root}\"><method name=\"Raise\"/><method name=\"Quit\"/>"
        + string.Concat(RootNames.Select(n => Describe(n, n switch { "Identity" or "DesktopEntry" => "s", "SupportedUriSchemes" or "SupportedMimeTypes" => "as", _ => "b" })))
        + $"</interface><interface name=\"{PlayerFace}\">"
        + string.Concat(new[] { "Next", "Previous", "Pause", "PlayPause", "Stop", "Play" }.Select(n => $"<method name=\"{n}\"/>"))
        + "<method name=\"Seek\"><arg direction=\"in\" name=\"Offset\" type=\"x\"/></method>"
        + "<method name=\"SetPosition\"><arg direction=\"in\" name=\"TrackId\" type=\"o\"/><arg direction=\"in\" name=\"Position\" type=\"x\"/></method>"
        + "<method name=\"OpenUri\"><arg direction=\"in\" name=\"Uri\" type=\"s\"/></method><signal name=\"Seeked\"><arg name=\"Position\" type=\"x\"/></signal>"
        + string.Concat(PlayerNames.Select(n => Describe(n, n switch { "PlaybackStatus" => "s", "Metadata" => "a{sv}", "Position" => "x", _ when n.StartsWith("Can", StringComparison.Ordinal) => "b", _ => "d" }, n is "Volume" or "Rate")))
        + "</interface>");
}