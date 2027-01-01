using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sdcb.FFmpeg.Raw;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Services;

/// <summary>The words of a song; <see cref="Timed"/> when each line knows its moment (in ms).</summary>
public sealed record SongLyrics(IReadOnlyList<(long Time, string Text)> Lines, bool Timed);

/// <summary>
/// Lyrics from a .lrc or .txt file beside the song, from its tags, or (only when asked) from LRCLIB, which needs no account.
/// </summary>
public static partial class Lyrics
{
    private static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VLC-Redesign/1.0");
        return http;
    }

    private static string CacheFile(string path) => Path.Combine(AppSettings.Folder, "lyrics",
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..24] + ".lrc");

    public static SongLyrics? Read(string path)
    {
        foreach (var file in new[] { Path.ChangeExtension(path, ".lrc"), CacheFile(path), Path.ChangeExtension(path, ".txt") })
        {
            try
            {
                if (File.Exists(file) && new FileInfo(file).Length < 1_000_000 && Parse(SubtitleCues.Decode(File.ReadAllBytes(file))) is { } beside) return beside;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return FromTags(path) is { Length: > 0 } text ? Parse(text) : null;
    }

    public static SongLyrics? Parse(string text)
    {
        var timed = new List<(long, string)>();
        var plain = new List<(long, string)>();
        long shift = 0;
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = raw.Trim();
            if (Offset().Match(line) is { Success: true } o) { shift = long.Parse(o.Groups[1].Value, CultureInfo.InvariantCulture); continue; }
            if (Header().IsMatch(line)) continue;
            var stamps = Stamp().Matches(line);
            var words = WordStamp().Replace(Stamp().Replace(line, ""), "").Trim();
            foreach (Match m in stamps)
            {
                var fraction = m.Groups[3].Success ? (m.Groups[3].Value + "00")[..3] : "0";
                timed.Add(((int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60L + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) * 1000
                    + int.Parse(fraction, CultureInfo.InvariantCulture), words));
            }
            if (stamps.Count == 0) plain.Add((0, words));
        }
        // A positive offset shows the words sooner.
        if (timed.Count > 1) return new(timed.Select(l => (Math.Max(0, l.Item1 - shift), l.Item2)).OrderBy(l => l.Item1).ToList(), true);
        while (plain.Count > 0 && plain[^1].Item2.Length == 0) plain.RemoveAt(plain.Count - 1);
        return plain.Any(l => l.Item2.Length > 0) ? new(plain, false) : null;
    }

    private static unsafe string? FromTags(string path)
    {
        AVFormatContext* fmt = null;
        try
        {
            if (avformat_open_input(&fmt, path, null, null) < 0) return null;
            string? Look(AVDictionary* tags)
            {
                AVDictionaryEntry* e = null;
                while ((e = av_dict_get(tags, "", e, (int)AV_DICT_READ.IgnoreSuffix)) != null)
                {
                    var key = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)e->key) ?? "";
                    if (key.StartsWith("lyrics", StringComparison.OrdinalIgnoreCase) || key.Equals("UNSYNCEDLYRICS", StringComparison.OrdinalIgnoreCase)
                        || key.Equals("SYNCEDLYRICS", StringComparison.OrdinalIgnoreCase))
                        return System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)e->value);
                }
                return null;
            }
            var found = Look(fmt->metadata);
            for (int i = 0; found == null && i < fmt->nb_streams; i++) found = Look(fmt->streams[i]->metadata);
            return found;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
        finally { if (fmt != null) avformat_close_input(&fmt); }
    }

    /// <summary>Asks LRCLIB by artist, title and length, and keeps the answer for next time. Null when it has none.</summary>
    public static async Task<SongLyrics?> Find(string path, string artist, string title, long lengthMs)
    {
        var query = $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(title)}" + (artist.Length > 0 ? $"&artist_name={Uri.EscapeDataString(artist)}" : "");
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(query));
        string? best = null;
        double near = 4; // seconds: another length is another recording, and its times would drift
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            double off = e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? Math.Abs(d.GetDouble() - lengthMs / 1000.0) : 99;
            if (S("syncedLyrics") is { Length: > 0 } synced && off < near) { best = synced; near = off; }
            else if (best == null && off < 15 && S("plainLyrics") is { Length: > 0 } words) best = words;
        }
        if (best == null || Parse(best) is not { } lyrics) return null;
        var file = CacheFile(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, best);
        return lyrics;
    }

    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"<\d{1,3}:\d{2}(?:[.:]\d{1,3})?>")]
    private static partial Regex WordStamp();

    [GeneratedRegex(@"^\[offset:\s*([+-]?\d{1,6})\s*\]$", RegexOptions.IgnoreCase)]
    private static partial Regex Offset();

    [GeneratedRegex(@"^\[[a-z#]+:.*\]$", RegexOptions.IgnoreCase)]
    private static partial Regex Header();
}
