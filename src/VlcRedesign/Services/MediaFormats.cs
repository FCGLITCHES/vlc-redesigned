using System.IO;

namespace VlcRedesign.Services;

/// <summary>File types the player opens and registers for (a subset of VLC's own list).</summary>
public static class MediaFormats
{
    public static readonly string[] Video =
    [
        ".3g2", ".3gp", ".asf", ".avi", ".divx", ".dv", ".f4v", ".flv", ".h264", ".hevc", ".m2t", ".m2ts",
        ".m2v", ".m4v", ".mkv", ".mov", ".mp4", ".mpeg", ".mpg", ".mts", ".mxf", ".ogm", ".ogv", ".rm",
        ".rmvb", ".ts", ".vob", ".webm", ".wmv",
    ];

    public static readonly string[] Audio =
    [
        ".aac", ".ac3", ".aif", ".aiff", ".alac", ".amr", ".ape", ".au", ".dts", ".eac3", ".flac", ".m4a",
        ".m4b", ".mka", ".mid", ".midi", ".mp2", ".mp3", ".mpc", ".oga", ".ogg", ".opus", ".ra", ".tta",
        ".wav", ".weba", ".wma", ".wv",
    ];

    public static readonly string[] Playlists = [".m3u", ".m3u8", ".pls", ".xspf", ".cue"];

    /// <summary>What most people have: shown one by one where the default player is chosen.</summary>
    public static readonly string[] CommonVideo = [".mp4", ".mkv", ".avi", ".mov", ".webm", ".wmv"], CommonAudio = [".mp3", ".flac", ".m4a", ".ogg", ".wav", ".opus"];

    public static readonly string[] Subtitles = [".srt", ".ass", ".ssa", ".sub", ".vtt", ".idx", ".smi", ".txt"];

    private static readonly HashSet<string> MediaSet =
        new(Video.Concat(Audio), StringComparer.OrdinalIgnoreCase);

    public static bool IsMedia(string path) => MediaSet.Contains(Path.GetExtension(path));

    public static bool IsAudio(string path) => Audio.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static bool IsSubtitle(string path) => Subtitles.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public static string OpenFileFilter =>
        "Media files|" + string.Join(';', Video.Concat(Audio).Concat(Playlists).Select(e => "*" + e)) +
        "|Video files|" + string.Join(';', Video.Select(e => "*" + e)) +
        "|Audio files|" + string.Join(';', Audio.Select(e => "*" + e)) +
        "|Playlists|" + string.Join(';', Playlists.Select(e => "*" + e)) +
        "|All files|*.*";

    public static string SubtitleFilter =>
        "Subtitles|" + string.Join(';', Subtitles.Select(e => "*" + e)) + "|All files|*.*";
}
