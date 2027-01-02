using System.IO;
using System.Text.Json;

namespace VlcRedesign.Services;

/// <summary>Small persisted preferences, stored in %AppData%\VlcRedesign\settings.json.</summary>
public sealed class AppSettings
{
    /// <summary>VLC_REDESIGN_SETTINGS_DIR moves settings to a test-only folder so test runs never touch the user's file.</summary>
    public static readonly string Folder = Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR") is { Length: > 0 } dir
        ? Path.GetFullPath(dir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VlcRedesign");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public int Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public bool Loop { get; set; }
    public bool RepeatOne { get; set; }
    public bool ShowRemainingTime { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 760;
    public bool WindowMaximized { get; set; }
    public List<string> Recent { get; set; } = [];
    public string Profile { get; set; } = "Movies";
    /// <summary>Legacy: moved to General["interface.ontop"] on first start. Nothing writes it any more.</summary>
    public bool AlwaysOnTop { get; set; }
    public List<string> CustomProfiles { get; set; } = [];
    public GeneralPrefs General { get; set; } = new();

    /// <summary>Saved settings per profile (JSON of <see cref="ProfileSnapshot"/>), written when switching away.</summary>
    public Dictionary<string, string> ProfileData { get; set; } = new();
    /// <summary>Customize Player arrangement of the top bar, seek row and controls bar.</summary>
    public PlayerLayout Layout { get; set; } = new();

    public PlaybackPrefs Playback { get; set; } = new();
    public VideoPrefs Video { get; set; } = new();
    public AudioPrefs Audio { get; set; } = new();
    public SubtitlePrefs Subtitles { get; set; } = new();
    public LibraryPrefs Library { get; set; } = new();

    /// <summary>Extra subtitle / audio files attached to a media file from the library ("Add Subtitle Tracks").</summary>
    public Dictionary<string, List<string>> ExtraSubtitles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>How often a subtitle language was picked by hand lately (code to score; see MainWindow.PickSubtitle).</summary>
    public Dictionary<string, double> SubtitlePicks { get; set; } = new();
    public Dictionary<string, List<string>> ExtraAudio { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named presets per settings tab ("Video", "Audio", "Subtitles") → JSON of that tab's prefs.</summary>
    public Dictionary<string, Dictionary<string, string>> Presets { get; set; } = new();

    /// <summary>Preset currently applied per settings tab (absent = "Default Preset").</summary>
    public Dictionary<string, string> ActivePresets { get; set; } = new();

    /// <summary>Bookmarks per media file.</summary>
    public Dictionary<string, List<Bookmark>> Bookmarks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Last position (ms) per file, so long videos can resume where they stopped.</summary>
    public Dictionary<string, long> ResumePositions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>No settings file yet: the welcome shows once.</summary>
    public bool FirstRun { get; set; }

    /// <summary>The user has seen that telemetry is on and where to turn it off.</summary>
    public bool TelemetryShown { get; set; }
    /// <summary>The user has also seen that telemetry says what the computer is, which it didn't in 1.2.0.</summary>
    public bool TelemetryDeviceShown { get; set; }
    /// <summary>See PlayerService.HardwareKinds.</summary>
    public List<string> HardwareKinds { get; set; } = [];
    /// <summary>See PlayerService.ProcessorKinds.</summary>
    public List<string> ProcessorKinds { get; set; } = [];

    /// <summary>What was playing when the app closed to be updated; opened again once, by the new version.</summary>
    public string Reopen { get; set; } = "";

    /// <summary>When GitHub was last asked for a new version.</summary>
    public DateTime UpdateAsked { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) is { } loaded)
            {
                loaded.Video.Normalize();
                if (!loaded.Library.SortMigrated)
                {
                    if (loaded.Library.Sort == "title-az") loaded.Library.Sort = LibraryPrefs.DefaultSort;
                    loaded.Library.SortMigrated = true;
                }
                return loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Corrupt or unreadable settings fall back to defaults.
        }
        var fresh = new AppSettings();
        fresh.Library.SortMigrated = true;
        fresh.FirstRun = !File.Exists(FilePath);
        return fresh;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void AddRecent(string path)
    {
        Recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0, path);
        if (Recent.Count > 15) Recent.RemoveRange(15, Recent.Count - 15);
    }
}

/// <summary>Values from the Settings window, keyed "page.option"; defaults match the design.</summary>
public sealed class GeneralPrefs
{
    public static readonly Dictionary<string, string> Defaults = new()
    {
        ["general.accent"] = "#D37918", ["general.theme"] = "Dark", ["general.updates"] = "false", ["general.dialogs"] = "false", ["general.log"] = "false", ["general.logfile"] = "",
        ["general.logdetail"] = "Errors only", ["general.minorwarnings"] = "false", ["general.cmdline"] = "",
        ["general.logformat"] = "Plain text", ["general.stats"] = "true",

        ["interface.resize"] = "Never", ["interface.remember"] = "true",
        ["interface.ontop"] = "false", ["interface.decorations"] = "true", ["interface.filetitle"] = "true",
        ["interface.fullscreenscreen"] = "Current screen",
        ["interface.compact"] = "false", ["interface.autohide"] = "In fullscreen only", ["interface.hideafter"] = "3",
        ["interface.fscontrols"] = "true",
        ["interface.tray"] = "false", ["interface.notify"] = "true", ["interface.taskbar"] = "true",

        ["privacy.recent"] = "true", ["privacy.resume"] = "true", ["privacy.exclude"] = "", [Usage.Key] = "true",

        ["playback.continue"] = "Always", ["playback.autoplay"] = "true", ["playback.speed"] = "1",
        ["playback.pauseothers"] = "false", ["playback.quality"] = "Best available",
        ["playback.menulang"] = "Automatic", ["playback.audiotrack"] = "1", ["playback.subtrack"] = "1",
        ["playback.repeat"] = "Off", ["playback.shuffle"] = "false", ["playback.stopeach"] = "false",
        ["playback.finish"] = "Stop", ["playback.precise"] = "true",

        ["video.enable"] = "true", ["video.fullscreen"] = "false", ["video.screensaver"] = "true",
        ["video.deinterlace"] = "Automatic", ["video.deintmode"] = "Automatic",
        ["video.aspect"] = "Automatic", ["video.crop"] = "None",
        ["video.filters"] = "Keep across videos",

        ["audio.enable"] = "true", ["audio.device"] = "System default", ["audio.speakers"] = "Automatic",
        ["audio.maxvolume"] = "200", ["audio.startup"] = "remember", ["audio.startupvalue"] = "100",
        ["audio.step"] = "5", ["audio.normalize"] = "false", ["audio.target"] = "1",
        ["audio.night"] = "false", ["audio.replaygain"] = "Off", ["audio.replaypreamp"] = "0.0",
        ["audio.spatial"] = "false", ["audio.spatialmode"] = "Headphone virtualization", ["audio.widen"] = "false",

        ["subtitles.enable"] = "true", ["subtitles.language"] = "Automatic", ["subtitles.encoding"] = "Automatic",
        ["subtitles.autoload"] = "true", ["subtitles.matching"] = "Title with extra characters",
        ["subtitles.sizeunit"] = "Relative", ["subtitles.size"] = "Automatic", ["subtitles.bold"] = "false",
        ["subtitles.opacity"] = "100", ["subtitles.outline"] = "Normal", ["subtitles.shadow"] = "true",
        ["subtitles.online"] = "false", ["subtitles.scale"] = "100", ["subtitles.raise"] = "0",

        ["controls.veryshort"] = "3", ["controls.short"] = "10", ["controls.medium"] = "60", ["controls.long"] = "300",
        ["controls.click"] = "Play / Pause", ["controls.dblclick"] = "Toggle fullscreen",
        ["controls.wheel"] = "Volume", ["controls.hwheel"] = "Seek", ["controls.reversewheel"] = "false",
        ["controls.webremote"] = "false", ["controls.port"] = "8080", ["controls.password"] = "",

        ["library.single"] = "true", ["library.singlefm"] = "true", ["library.enqueue"] = "false",
        ["library.folder"] = "Include subfolders", ["library.hidden"] = "false",
        ["library.metadata"] = "From the file only", ["library.medialib"] = "true",

        ["network.buffering"] = "Normal", ["network.local"] = "300", ["network.disc"] = "300",
        ["network.stream"] = "1000", ["network.live"] = "300", ["network.proxy"] = "", ["network.proxypass"] = "",
        ["network.verify"] = "true",

        ["performance.hw"] = "Automatic", ["performance.postproc"] = "Off", ["performance.loopfilter"] = "Never",
        ["performance.threads"] = "0", ["performance.dropframes"] = "true", ["performance.realtime"] = "false",
        ["performance.priority"] = "0", ["performance.clocksync"] = "Default", ["performance.jitter"] = "5000",
        ["performance.clockavg"] = "40",

        ["recording.folder"] = "", ["recording.copy"] = "true", ["recording.local"] = "true", ["recording.audio"] = "true",
        ["recording.video"] = "true", ["recording.subs"] = "true", ["recording.preset"] = "Medium",
        ["recording.tune"] = "None",

        ["library.scanstartup"] = "true", ["library.playlistformat"] = "M3U8",
        ["network.ipv6"] = "true", ["network.useragent"] = "",
        ["performance.softwarerender"] = "false", ["performance.encoder"] = "Automatic",
        ["recording.format"] = "MP4", ["recording.prefix"] = "",
        ["capture.screen"] = "Screen with the player", ["capture.fps"] = "30", ["capture.audio"] = "true", ["capture.cursor"] = "true", ["capture.mic"] = "false", ["capture.countdown"] = "true",
    };

    public Dictionary<string, string> Values { get; set; } = new();

    public string Get(string key) =>
        Values.TryGetValue(key, out var v) ? v : Defaults.GetValueOrDefault(key, "");

    public bool Bool(string key) => Get(key) == "true";

    public double Num(string key, double fallback = 0) =>
        double.TryParse(Get(key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;

    public void Set(string key, string value)
    {
        if (Defaults.TryGetValue(key, out var def) && def == value) Values.Remove(key);
        else Values[key] = value;
    }

    public void Set(string key, bool value) => Set(key, value ? "true" : "false");

    public void Set(string key, double value) => Set(key, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public void ResetPage(string page)
    {
        foreach (var k in Values.Keys.Where(k => k.StartsWith(page + ".", StringComparison.Ordinal)).ToList()) Values.Remove(k);
    }
}

public sealed class LibraryPrefs
{
    public bool Initialized { get; set; }
    public bool Open { get; set; }
    public List<string> VideoFolders { get; set; } = [];
    public List<string> MusicFolders { get; set; } = [];
    /// <summary>User playlists in creation order: name → items.</summary>
    public List<UserPlaylist> Playlists { get; set; } = [];
    public List<string> Streams { get; set; } = [];
    public List<string> Watched { get; set; } = [];
    public List<string> Favorites { get; set; } = [];
    public List<TvSource> TvSources { get; set; } = [];
    public List<string> TvFavorites { get; set; } = [];
    public Dictionary<string, int> FolderVisits { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> PlaylistVisits { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Unwatched first (then by title), so finished episodes drop to the end of a season.</summary>
    public const string DefaultSort = "unwatched";
    public string Sort { get; set; } = DefaultSort;
    /// <summary>Set once a library saved under the old "title-az" default has moved to <see cref="DefaultSort"/>.</summary>
    public bool SortMigrated { get; set; }
    // Thumbnails first for a fresh library; a saved choice still wins.
    public bool Grid { get; set; } = true;
}

public sealed class UserPlaylist
{
    public string Name { get; set; } = "";
    public List<string> Items { get; set; } = [];
    public string? Thumbnail { get; set; }
}

public sealed class Bookmark
{
    public string Name { get; set; } = "";
    public long Time { get; set; }
}

public sealed class PlaybackPrefs
{
    /// <summary>Marks on the seek bar where the lines of a subtitle file show. (Saved as ShowSubtitleTimeline before it did anything.)</summary>
    public bool SubtitleLines { get; set; } = true;
    public bool Lyrics { get; set; }
    public bool ShowStatistics { get; set; }
    public bool Reverse { get; set; }
    /// <summary>The audio visualizer's style: 0 off, 1 Halo, 2 Horizon, 3 Ribbon (older files' 4 reads as Ribbon).</summary>
    public int Visualizer { get; set; } = 1;

    /// <summary>Hides the sleep countdown pill; the timer itself still runs. The countdown is session-only and never saved.</summary>
    public bool HideSleepCountdown { get; set; }
}

public sealed class VideoPrefs
{
    public int Flip { get; set; }
    public int Rotation { get; set; }
    public int Zoom { get; set; }
    /// <summary>HDR output: 0 auto, 1 off, 2 always on. (Older files have an "Hdr" that never did anything.)</summary>
    public int HdrOutput { get; set; }
    public int Resolution { get; set; }
    public int Aspect { get; set; }
    public int Crop { get; set; }
    public double Hue { get; set; }
    public double Brightness { get; set; } = 1;
    public double Contrast { get; set; } = 1;
    public double Saturation { get; set; } = 1;
    public double Gamma { get; set; } = 1;
    public double Sharpen { get; set; }
    public double Banding { get; set; }
    public double FilmGrain { get; set; }

    /// <summary>Gamma range shared by both settings surfaces and the renderer (libVLC's adjust filter uses the same).</summary>
    public const double MinGamma = 0.01, MaxGamma = 10;

    /// <summary>
    /// Brings hand-edited or older saved values back into the ranges the sliders and renderer support.
    /// Gamma 0 used to be reachable from Settings and blacked out the picture; it is treated as neutral.
    /// </summary>
    public void Normalize()
    {
        static double Fix(double v, double min, double max, double neutral) => double.IsFinite(v) ? Math.Clamp(v, min, max) : neutral;
        Hue = Fix(Hue, -180, 180, 0);
        Brightness = Fix(Brightness, 0, 2, 1);
        Contrast = Fix(Contrast, 0, 2, 1);
        Saturation = Fix(Saturation, 0, 3, 1);
        Gamma = Gamma > 0 ? Fix(Gamma, MinGamma, MaxGamma, 1) : 1;
        Sharpen = Fix(Sharpen, 0, 1, 0);
        Banding = Fix(Banding, 0, 28, 0);
        FilmGrain = Fix(FilmGrain, 0, 10, 0);
    }
}

public sealed class AudioPrefs
{
    public int StereoMode { get; set; }
    public int Equalizer { get; set; } = -1;
    public float Preamp { get; set; } = 12;
    public float[]? Bands { get; set; }
    public bool TwoPass { get; set; }
    public string Language { get; set; } = "";

    // Dynamic range compressor (065), libVLC defaults.
    public bool Compressor { get; set; }
    public float RmsPeak { get; set; } = 0.2f;
    public float Attack { get; set; } = 25f;
    public float Release { get; set; } = 100f;
    public float Threshold { get; set; } = -11f;
    public float Ratio { get; set; } = 4f;
    public float Knee { get; set; } = 5f;
    public float MakeupGain { get; set; } = 7f;

    // Room spatializer (067), shown on VLC's 0–10 scale.
    public bool Spatializer { get; set; }
    public float RoomSize { get; set; } = 8f;
    public float RoomWidth { get; set; } = 10f;
    public float Wet { get; set; } = 4f;
    public float Dry { get; set; } = 5f;
    public float Damp { get; set; } = 5f;

    // Stereo widener (068).
    public bool Widener { get; set; }
    public float WidenDelay { get; set; } = 20f;
    public float Feedback { get; set; } = 0.3f;
    public float Crossfeed { get; set; } = 0.3f;
    public float DryMix { get; set; } = 0.8f;
}

public sealed class SubtitlePrefs
{
    public string Language { get; set; } = "";
    public double Fps { get; set; } = 1;
    public double DurationFactor { get; set; }
    public bool EmbeddedFormat { get; set; }
    public string Font { get; set; } = "Inter";
    public string TextColor { get; set; } = "#B8B8B8";
    public string OutlineColor { get; set; } = "#0C0C0C";
}

/// <summary>Everything a profile switch swaps: the per-tab prefs, Settings window values and the volume.</summary>
public sealed class ProfileSnapshot
{
    public PlaybackPrefs Playback { get; set; } = new();
    public VideoPrefs Video { get; set; } = new();
    public AudioPrefs Audio { get; set; } = new();
    public SubtitlePrefs Subtitles { get; set; } = new();
    public Dictionary<string, string> General { get; set; } = new();
    public int Volume { get; set; } = 100;

    /// <summary>
    /// Settings-window options a profile carries: playback, video, audio and subtitles, and "always on top" (Work).
    /// Everything else (interface, privacy, controls and shortcuts, library, network, performance, recording, logging)
    /// is shared by all profiles, as is the output device, which belongs to the machine rather than to a kind of media.
    /// </summary>
    public static bool Includes(string key) => key == "interface.ontop"
        || (key.StartsWith("audio.", StringComparison.Ordinal) && key != "audio.device")
        || key.StartsWith("playback.", StringComparison.Ordinal) || key.StartsWith("video.", StringComparison.Ordinal)
        || key.StartsWith("subtitles.", StringComparison.Ordinal);
}

/// <summary>Item ids per bar zone (Customize Player, 013–021). Logo and minimise / maximise / close stay fixed.</summary>
public sealed class PlayerLayout
{
    public List<string> TopLeft { get; set; } = ["more", "sidebar", "divider", "folder"];
    public List<string> TopCenter { get; set; } = ["title"];
    public List<string> TopRight { get; set; } = ["minimize", "pip", "maximize", "fullscreen", "close"];
    public List<string> SeekRow { get; set; } = [];
    public List<string> BottomLeft { get; set; } = ["prev", "play", "next"];
    public List<string> BottomCenter { get; set; } = ["seek"];
    public List<string> BottomRight { get; set; } = ["volume", "audio", "subtitles", "playback", "playlist"];

    public PlayerLayout Clone() => new()
    {
        TopLeft = [.. TopLeft], TopCenter = [.. TopCenter], TopRight = [.. TopRight], SeekRow = [.. SeekRow],
        BottomLeft = [.. BottomLeft], BottomCenter = [.. BottomCenter], BottomRight = [.. BottomRight],
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<List<string>> Zones => [TopLeft, TopCenter, TopRight, SeekRow, BottomLeft, BottomCenter, BottomRight];

    public bool SameAs(PlayerLayout other) => Zones.Zip(other.Zones).All(z => z.First.SequenceEqual(z.Second));

    /// <summary>Drops unknown or duplicated items and puts back the ones the player can't do without.</summary>
    public void Sanitize(ISet<string> known, ISet<string> repeatable)
    {
        var seen = new HashSet<string>();
        foreach (var zone in Zones)
            zone.RemoveAll(id => id == null || !known.Contains(id) || (!repeatable.Contains(id) && !seen.Add(id)));
        if (!seen.Contains("seek")) BottomCenter.Insert(0, "seek");
        foreach (var id in new[] { "minimize", "maximize", "close" })
        {
            foreach (var zone in Zones) if (zone != TopRight) zone.Remove(id);
            if (!TopRight.Contains(id)) TopRight.Add(id);
        }
    }
}
