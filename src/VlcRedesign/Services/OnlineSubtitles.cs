using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VlcRedesign.Services;

public sealed record FoundSubtitle(string Id, string Name, string Language, string LanguageCode, int Downloads, bool ThisFile,
    bool HearingImpaired, string Encoding, string Format, string Url);

/// <summary>
/// Subtitles from OpenSubtitles. A search sends the video's fingerprint (its size and a checksum of its first and last
/// 64 KB) and, when that finds nothing, the title read from its file name; nothing else about the file or its user.
/// </summary>
public static partial class OnlineSubtitles
{
    private const string Service = "https://rest.opensubtitles.org/search/";
    private const int MaxSubtitleBytes = 16 * 1024 * 1024;

    private static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VLC-Redesign/1.0");
        return http;
    }

    /// <summary>What a file name says about the video: "Show.Name.S01E02.1080p.mkv" is show name, season 1, episode 2.</summary>
    public static (string Title, int? Year, int? Season, int? Episode) Identify(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Replace('.', ' ');
        int? season = null, episode = null, year = null;
        int cut = name.Length;
        if (SeasonEpisode().Match(name) is { Success: true } se)
        {
            season = int.Parse(se.Groups[1].Success ? se.Groups[1].Value : se.Groups[3].Value, CultureInfo.InvariantCulture);
            episode = int.Parse(se.Groups[2].Success ? se.Groups[2].Value : se.Groups[4].Value, CultureInfo.InvariantCulture);
            cut = Math.Min(cut, se.Index);
        }
        // A year that opens the name is the title itself ("1917", "2012").
        foreach (Match y in Year().Matches(name))
            if (y.Index > 0) { year = int.Parse(y.Value, CultureInfo.InvariantCulture); cut = Math.Min(cut, y.Index); break; }
        if (Release().Match(name) is { Success: true, Index: > 0 } r) cut = Math.Min(cut, r.Index);
        var title = Spaces().Replace(name[..cut].Replace('(', ' ').Replace('[', ' '), " ").Trim(' ', '-');
        return (title.Length > 0 ? title : name.Trim(), year, season, episode);
    }

    /// <summary>OpenSubtitles' fingerprint: the file size plus the 64-bit words of its first and last 64 KB.</summary>
    public static (string Hash, long Size)? Fingerprint(string path)
    {
        const int Block = 65536;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long size = file.Length;
            if (size < Block * 2) return null;
            ulong sum = (ulong)size;
            var buffer = new byte[Block];
            foreach (long at in new[] { 0, size - Block })
            {
                file.Position = at;
                file.ReadExactly(buffer);
                for (int i = 0; i < Block; i += 8) sum = unchecked(sum + BitConverter.ToUInt64(buffer, i));
            }
            return (sum.ToString("x16", CultureInfo.InvariantCulture), size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Subtitles for a video in <paramref name="languages"/> (ISO 639-1, best first). Those made for this very file come
    /// first, then by language, then the most downloaded.
    /// </summary>
    public static async Task<IReadOnlyList<FoundSubtitle>> Search(string path, string? title, IReadOnlyList<string> languages, CancellationToken stop)
    {
        var codes = languages.Select(Code3).Where(c => c != null).Distinct().Take(3).ToList();
        var about = Identify(title ?? path);
        if (title != null) about.Title = title.Trim();
        var print = title == null && File.Exists(path) ? await Task.Run(() => Fingerprint(path), stop) : null;
        var found = new List<FoundSubtitle>();
        // The service takes one language per request.
        foreach (var batch in await Task.WhenAll(codes.Select(async code =>
        {
            var mine = new List<FoundSubtitle>();
            if (print is { } p) mine.AddRange(await Ask($"moviebytesize-{p.Size}/moviehash-{p.Hash}/sublanguageid-{code}", true, stop));
            if (mine.Count == 0 && about.Title.Length > 1)
            {
                // Path parts must be in alphabetical order, lower case.
                var query = "query-" + Uri.EscapeDataString(about.Title.ToLowerInvariant());
                mine.AddRange(await Ask(about is { Season: { } s, Episode: { } e }
                    ? $"episode-{e}/{query}/season-{s}/sublanguageid-{code}"
                    : $"{query}/sublanguageid-{code}", false, stop, about.Year));
            }
            return mine;
        }))) found.AddRange(batch);
        return found.DistinctBy(f => f.Id).OrderByDescending(f => f.ThisFile)
            .ThenBy(f => Math.Max(0, languages.ToList().IndexOf(f.LanguageCode))).ThenBy(f => f.HearingImpaired)
            .ThenByDescending(f => f.Downloads).ToList();
    }

    private static async Task<List<FoundSubtitle>> Ask(string query, bool byHash, CancellationToken stop, int? year = null)
    {
        using var answer = await Http.GetAsync(Service + query, stop);
        answer.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(stop));
        var list = new List<FoundSubtitle>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string S(string key) => e.TryGetProperty(key, out var v) ? v.ToString() : "";
            if (!Uri.TryCreate(S("SubDownloadLink"), UriKind.Absolute, out var link) || link.Scheme != Uri.UriSchemeHttps) continue;
            if (S("SubBad") == "1" || S("SubFormat") is not ("srt" or "ass" or "ssa" or "vtt")) continue;
            // A film of the same name from another year is another film.
            if (year is { } y && int.TryParse(S("MovieYear"), out var made) && made > 0 && Math.Abs(made - y) > 1) continue;
            list.Add(new(S("IDSubtitleFile"), S("SubFileName"), S("LanguageName"), S("ISO639"), int.TryParse(S("SubDownloadsCnt"), out var n) ? n : 0,
                byHash, S("SubHearingImpaired") == "1", S("SubEncoding"), S("SubFormat"), link.AbsoluteUri));
        }
        return list;
    }

    /// <summary>Downloads a subtitle into the app's cache as UTF-8 and returns its path; one already there is not fetched again.</summary>
    public static async Task<string> Download(FoundSubtitle sub, string videoPath, CancellationToken stop)
    {
        var folder = Path.Combine(AppSettings.Folder, "subtitles");
        Directory.CreateDirectory(folder);
        var stem = new string(Path.GetFileNameWithoutExtension(videoPath).Where(c => !Path.GetInvalidFileNameChars().Contains(c)).Take(60).ToArray());
        var id = new string(sub.Id.Where(char.IsAsciiDigit).ToArray());
        var file = Path.Combine(folder, $"{stem}.{id}.{sub.LanguageCode}.{sub.Format}");
        if (File.Exists(file)) return file;
        using var packed = new MemoryStream(await Http.GetByteArrayAsync(sub.Url, stop));
        using var unpacked = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionMode.Decompress))
        {
            var buffer = new byte[65536];
            for (int n; (n = await gzip.ReadAsync(buffer, stop)) > 0;)
            {
                if (unpacked.Length + n > MaxSubtitleBytes) throw new InvalidDataException("The subtitle is too large");
                unpacked.Write(buffer, 0, n);
            }
        }
        var text = SubtitleCues.Decode(unpacked.ToArray(), sub.Encoding);
        if (SubtitleCues.Parse(text).Count == 0) throw new InvalidDataException("The file holds no subtitles");
        await File.WriteAllTextAsync(file, text, new UTF8Encoding(true), stop);
        return file;
    }

    /// <summary>The service's three-letter code of a language; null when it has none.</summary>
    private static string? Code3(string two)
    {
        try
        {
            return two switch { "pt" => "por", "zh" => "chi", "de" => "ger", "fr" => "fre", "nl" => "dut", "cs" => "cze", "el" => "ell", "fa" => "per",
                "ro" => "rum", "sk" => "slo", "sq" => "alb", "hy" => "arm", "eu" => "baq", "ka" => "geo", "is" => "ice", "mk" => "mac", "ms" => "may",
                _ => CultureInfo.GetCultureInfo(two).ThreeLetterISOLanguageName is { Length: 3 } c && c != "ivl" ? c : null };
        }
        catch (CultureNotFoundException) { return null; }
    }

    [GeneratedRegex(@"\b[Ss](\d{1,2})\s?[Ee](\d{1,3})\b|\b(\d{1,2})x(\d{2,3})\b")]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"\b(?:19|20)\d{2}\b(?!p)")]
    private static partial Regex Year();

    [GeneratedRegex(@"\b(?:\d{3,4}[pi]|4k|8k|uhd|hdr|web[- ]?(?:dl|rip)?|blu-?ray|b[dr]rip|dvdrip|hdtv|x26[45]|h ?26[45]|hevc|av1|remux|proper|repack|extended|unrated)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Release();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
