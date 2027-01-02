using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using VlcRedesign.Platform;

namespace VlcRedesign.Services;

/// <summary>A libVLC of its own for reading files in the background: no sound, no subtitles, no window.</summary>
internal static class FileReader
{
    private static LibVLC? _lib;
    private static readonly Queue<IDisposable> Spent = new();

    public static LibVLC Lib
    {
        get
        {
            lock (Spent)
            {
                if (_lib != null) return _lib;
                LibVlcLoader.Load();
                return _lib = new LibVLC("--quiet", "--no-audio", "--no-spu", "--no-osd", "--no-video-title-show", "--no-sub-autodetect-file");
            }
        }
    }

    /// <summary>Lets go of a media later: freed at once after parsing, libVLC could still be using it.</summary>
    public static void Retire(IDisposable media)
    {
        lock (Spent)
        {
            Spent.Enqueue(media);
            while (Spent.Count > 12) Spent.Dequeue().Dispose();
        }
    }
}

/// <summary>What a media file says about itself, under the property names the shared code asks for.</summary>
internal sealed class FileProperties
{
    public static FileProperties? Open() => new();

    public Func<string, object?>? Of(string path)
    {
        if (!File.Exists(path)) return null;
        var tags = new Lazy<Tags>(() => Tags.Read(path));
        var facts = new Lazy<Dictionary<string, object>>(() => Parse(path));
        return key => key switch
        {
            "System.Title" => tags.Value.Get("title"),
            "System.Music.Artist" => tags.Value.Get("artist"),
            "System.Music.AlbumArtist" => tags.Value.Get("albumartist"),
            "System.Music.AlbumTitle" => tags.Value.Get("album"),
            "System.Music.Genre" => tags.Value.Get("genre"),
            "System.Music.TrackNumber" => tags.Value.Get("track").Split('/')[0],
            "System.Music.DiscNumber" => tags.Value.Get("disc").Split('/')[0],
            "System.Media.Year" => tags.Value.Get("year"),
            "System.Comment" => tags.Value.Get("comment"),
            _ => facts.Value.GetValueOrDefault(key),
        };
    }

    private static Dictionary<string, object> Parse(string path)
    {
        var d = new Dictionary<string, object>();
        try
        {
            var media = new Media(FileReader.Lib, path, FromType.FromPath);
            FileReader.Retire(media);
            if (media.Parse(MediaParseOptions.ParseLocal, 5000).GetAwaiter().GetResult() != MediaParsedStatus.Done) return d;
            if (media.Duration > 0)
            {
                d["System.Media.Duration"] = (ulong)media.Duration * 10_000;
                d["System.Video.TotalBitrate"] = new FileInfo(path).Length * 8000 / media.Duration;
            }
            foreach (var t in media.Tracks)
            {
                if (t.TrackType == TrackType.Video && !d.ContainsKey("System.Video.FrameWidth"))
                {
                    var v = t.Data.Video;
                    d["System.Video.FrameWidth"] = v.Width;
                    d["System.Video.FrameHeight"] = v.Height;
                    if (v.FrameRateDen > 0) d["System.Video.FrameRate"] = (uint)Math.Round(v.FrameRateNum * 1000.0 / v.FrameRateDen);
                    d["System.Video.Compression"] = media.CodecDescription(TrackType.Video, t.Codec);
                    if (t.Bitrate > 0) d["System.Video.EncodingBitrate"] = t.Bitrate;
                }
                else if (t.TrackType == TrackType.Audio && !d.ContainsKey("System.Audio.ChannelCount"))
                {
                    d["System.Audio.ChannelCount"] = t.Data.Audio.Channels;
                    d["System.Audio.SampleRate"] = t.Data.Audio.Rate;
                    if (t.Bitrate > 0) d["System.Audio.EncodingBitrate"] = t.Bitrate;
                }
            }
        }
        catch (Exception ex) when (ex is VLCException or IOException or DllNotFoundException) { Diagnostics.Note("file properties: " + ex.Message); }
        return d;
    }
}

/// <summary>
/// Pictures for the library: the cover of a song, a frame of a film. Made on one background thread and kept in memory
/// and, as small files, in the cache folder, so a film is decoded for its picture once.
/// </summary>
public static class ShellThumbnails
{
    private static readonly ConcurrentDictionary<string, IImage?> Cache = new();
    private static readonly BlockingCollection<(string Key, string Path, int Size, Action<IImage?> Done)> Requests = new();
    private static int _started;

    private static string Folder => Path.Combine(Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR") is { Length: > 0 } test ? test
        : OperatingSystem.IsMacOS() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "VlcRedesign")
        : OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VlcRedesign.Desktop")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } cache ? cache
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"), "VlcRedesign"), "thumbnails");

    /// <summary>Calls <paramref name="done"/> on the UI thread with the picture, or null when the file has none.</summary>
    public static void Request(string path, int size, Action<IImage?> done)
    {
        // Two sizes are enough; each is drawn smaller where less is needed.
        size = size <= 256 ? 320 : 480;
        var key = size + "|" + path;
        if (Cache.TryGetValue(key, out var hit)) { done(hit); return; }
        if (!File.Exists(path)) return;
        Requests.Add((key, path, size, done));
        if (Interlocked.Exchange(ref _started, 1) == 0)
            new Thread(Work) { IsBackground = true, Name = "Thumbnails", Priority = ThreadPriority.BelowNormal }.Start();
    }

    public static void Clear() => Cache.Clear();

    private static void Work()
    {
        foreach (var r in Requests.GetConsumingEnumerable())
        {
            if (!Cache.TryGetValue(r.Key, out var image))
            {
                try { image = Load(r.Path, r.Size); }
                catch (Exception ex) { Diagnostics.Note("thumbnail: " + ex.Message); image = null; }
                Cache[r.Key] = image;
            }
            var made = image;
            Dispatcher.UIThread.Post(() => r.Done(made), DispatcherPriority.Background);
        }
    }

    private static Bitmap? Load(string path, int size)
    {
        if (MediaFormats.IsAudio(path))
        {
            if (Tags.Read(path).Cover is not { } cover) return null;
            using var s = new MemoryStream(cover);
            return Bitmap.DecodeToWidth(s, size);
        }
        var info = new FileInfo(path);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{size}")))[..32];
        var file = Path.Combine(Folder, id + ".jpg");
        if (File.Exists(file)) try { return new Bitmap(file); } catch (Exception) { }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var frame = QuickFrame.Grab(path, size);
        string how = "FFmpeg";
        if (frame == null) { frame = VideoFrame.Grab(path, size); how = "libVLC"; }
        Diagnostics.Note($"thumbnail of {Path.GetFileName(path)}: {(frame == null ? "none" : $"{frame.PixelSize}")} by {how} in {clock.ElapsedMilliseconds} ms");
        if (frame == null) return null;
        try
        {
            Directory.CreateDirectory(Folder);
            frame.Save(file, PngBitmapEncoderOptions.Default);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return frame;
    }
}

/// <summary>One picture from a video file, about a fifth of the way in (the start is often black).</summary>
internal static class VideoFrame
{
    public static Bitmap? Grab(string path, int width)
    {
        var lib = FileReader.Lib;
        var media = new Media(lib, new Uri(path), ":no-audio", ":no-spu", ":no-sub-autodetect-file", ":avcodec-threads=2", ":input-fast-seek");
        FileReader.Retire(media);
        if (media.Parse(MediaParseOptions.ParseLocal, 5000).GetAwaiter().GetResult() != MediaParsedStatus.Done) return Failed("could not be read");
        var (w, h) = Size(media, width);
        if (w == 0) return Failed("has no picture");
        if (media.Duration > 4000) media.AddOption($":start-time={media.Duration / 5000}");

        // The format is fixed beforehand, as for the seek preview: libVLC scales and turns the picture itself.
        var buffer = Marshal.AllocHGlobal(w * h * 4);
        object gate = new();
        int frames = 0;
        using var any = new ManualResetEventSlim();
        using var got = new ManualResetEventSlim();
        var player = new MediaPlayer(lib) { EnableHardwareDecoding = false };
        MediaPlayer.LibVLCVideoLockCb locked = (_, planes) => { Monitor.Enter(gate); Marshal.WriteIntPtr(planes, buffer); return IntPtr.Zero; };
        MediaPlayer.LibVLCVideoUnlockCb unlocked = (_, _, _) => Monitor.Exit(gate);
        // Nothing of the player may be asked here: Stop holds its lock while it waits for this very callback.
        MediaPlayer.LibVLCVideoDisplayCb display = (_, _) =>
        {
            any.Set();
            if (++frames >= 3) got.Set();
        };
        try
        {
            player.SetAudioOutput("adummy");
            player.SetVideoFormat("RV32", (uint)w, (uint)h, (uint)w * 4);
            player.SetVideoCallbacks(locked, unlocked, display);
            if (!player.Play(media)) return Failed("did not start");
            // A file that can't be played ends at once, and the next one need not wait for it.
            for (int tries = 0; !any.Wait(100); tries++)
                if (tries == 100 || player.State is VLCState.Ended or VLCState.Error) return Failed($"gave no frame ({player.State})");
            got.Wait(1000);
            lock (gate)
                return new Bitmap(Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Opaque, buffer, new PixelSize(w, h), new Vector(96, 96), w * 4);
        }
        finally
        {
            player.Stop();
            player.Dispose();
            Marshal.FreeHGlobal(buffer);
            GC.KeepAlive((locked, unlocked, display));
        }

        Bitmap? Failed(string why) { Diagnostics.Note($"thumbnail by libVLC: {Path.GetFileName(path)} {why}"); return null; }
    }

    private static (int Width, int Height) Size(Media media, int width)
    {
        foreach (var track in media.Tracks)
        {
            if (track.TrackType != TrackType.Video || track.Data.Video is not { Width: > 0, Height: > 0 } v) continue;
            double w = v.Width, h = v.Height;
            if (v.SarNum > 0 && v.SarDen > 0) w = w * v.SarNum / v.SarDen;
            if (v.Orientation >= VideoOrientation.LeftTop) (w, h) = (h, w);
            double scale = Math.Min(1, width / w);
            return (Math.Max(2, (int)(w * scale) & ~1), Math.Max(2, (int)(h * scale) & ~1));
        }
        return (0, 0);
    }
}

/// <summary>
/// Keeps links that carry a login unreadable in settings.json: encrypted with a key of this user's own, in a file beside
/// it that only they may read. It guards a settings file that is shared or backed up, not one taken with its key.
/// </summary>
internal static class Secrets
{
    private static byte[]? _key;

    private static byte[] Key()
    {
        if (_key != null) return _key;
        var file = Path.Combine(AppSettings.Folder, "links.key");
        if (File.Exists(file) && File.ReadAllBytes(file) is { Length: 32 } known) return _key = known;
        Directory.CreateDirectory(AppSettings.Folder);
        var key = RandomNumberGenerator.GetBytes(32);
        var how = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var f = new FileStream(file, how)) f.Write(key);
        return _key = key;
    }

    public static string Protect(string text)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        var nonce = RandomNumberGenerator.GetBytes(12);
        byte[] sealedText = new byte[plain.Length], tag = new byte[16];
        using (var aes = new AesGcm(Key(), 16)) aes.Encrypt(nonce, plain, sealedText, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. sealedText]);
    }

    public static string? Reveal(string secret)
    {
        if (secret.Length == 0) return null;
        try
        {
            var b = Convert.FromBase64String(secret);
            if (b.Length < 28) return null;
            var plain = new byte[b.Length - 28];
            using var aes = new AesGcm(Key(), 16);
            aes.Decrypt(b.AsSpan(0, 12), b.AsSpan(28), b.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or IOException or UnauthorizedAccessException) { return null; }
    }
}
