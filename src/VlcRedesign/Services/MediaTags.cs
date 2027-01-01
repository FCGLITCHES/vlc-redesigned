using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Windows.Threading;

namespace VlcRedesign.Services;

public sealed record MediaTag(string Title, string Artist, string Album, string Genre, int Track, int Disc);

/// <summary>
/// Music metadata (artist / album / genre / track) read through Windows' property handlers on a background STA
/// thread; libVLC's parser is avoided here for the same crash reason as durations.
/// </summary>
public static class MediaTags
{
    private static readonly ConcurrentDictionary<string, MediaTag> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<string> Requests = new();
    private static readonly ConcurrentDictionary<string, byte> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static int _started;
    private static Dispatcher? _ui;
    private static DispatcherTimer? _notify;

    /// <summary>Raised (debounced, on the UI thread) when newly read tags arrive.</summary>
    public static event EventHandler? Changed;

    /// <summary>Settings → Library → "Read titles and artwork" set to Never: names come from the file names only.</summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>Cached tags, or null while they are being read (Changed fires when they arrive).</summary>
    public static MediaTag? Get(string path)
    {
        if (!Enabled) return null;
        if (Cache.TryGetValue(path, out var t)) return t;
        if (!File.Exists(path)) return null;
        if (!Pending.TryAdd(path, 0)) return null;
        _ui ??= Dispatcher.CurrentDispatcher;
        Requests.Add(path);
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            var thread = new Thread(Work) { IsBackground = true, Name = "MediaTags", Priority = ThreadPriority.BelowNormal };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        return null;
    }

    private static void Work()
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType == null) return;
        dynamic shell = Activator.CreateInstance(shellType)!;
        foreach (var path in Requests.GetConsumingEnumerable())
        {
            MediaTag tag;
            try
            {
                dynamic? folder = shell.NameSpace(Path.GetDirectoryName(path));
                dynamic? item = folder?.ParseName(Path.GetFileName(path));
                string Str(string prop)
                {
                    object? v = item?.ExtendedProperty(prop);
                    return v switch
                    {
                        null => "",
                        string s => s.Trim(),
                        IEnumerable e => string.Join(", ", e.Cast<object>().Select(o => o?.ToString()?.Trim()).Where(s => !string.IsNullOrEmpty(s))),
                        _ => v.ToString()?.Trim() ?? "",
                    };
                }
                int Num(string prop) => int.TryParse(Str(prop).Split('/')[0], out var n) ? n : 0;
                var artist = Str("System.Music.Artist");
                if (artist.Length == 0) artist = Str("System.Music.AlbumArtist");
                tag = new MediaTag(Str("System.Title"), artist, Str("System.Music.AlbumTitle"), Str("System.Music.Genre"),
                    Num("System.Music.TrackNumber"), Num("System.Music.DiscNumber"));
            }
            catch (Exception)
            {
                tag = new MediaTag("", "", "", "", 0, 0);
            }
            Cache[path] = tag;
            Pending.TryRemove(path, out _);
            _ui?.BeginInvoke(() =>
            {
                _notify ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
                {
                    _notify!.Stop();
                    Changed?.Invoke(null, EventArgs.Empty);
                }, _ui);
                _notify.Stop();
                _notify.Start();
            });
        }
    }
}
