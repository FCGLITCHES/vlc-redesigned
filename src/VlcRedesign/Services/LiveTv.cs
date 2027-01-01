using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace VlcRedesign.Services;

public sealed record TvProgramme(DateTimeOffset Start, DateTimeOffset End, string Title, string About);

public sealed class TvChannel
{
    public int Number { get; set; }
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string Logo { get; init; } = "";
    public string Group { get; init; } = "";
    public string GuideId { get; init; } = "";
    public List<string> Options { get; } = [];
    public IReadOnlyList<TvProgramme> Guide { get; set; } = [];

    public TvProgramme? At(DateTimeOffset t) => Guide.FirstOrDefault(p => p.Start <= t && t < p.End);
    public TvProgramme? After(DateTimeOffset t) => Guide.FirstOrDefault(p => p.Start > t);
}

/// <summary>
/// A source of channels as it is saved. Its links often carry the user's login, so they are encrypted for this Windows
/// account and never written to a log.
/// </summary>
public sealed class TvSource
{
    public string Name { get; set; } = "";
    public string Secret { get; set; } = "";
    public string GuideSecret { get; set; } = "";

    public static TvSource Create(string name, string link, string guide) =>
        new() { Name = name, Secret = Protect(link), GuideSecret = guide.Length > 0 ? Protect(guide) : "" };

    public string? Link => Reveal(Secret);
    public string? Guide => Reveal(GuideSecret);

    private static string Protect(string text) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    private static string? Reveal(string secret)
    {
        if (secret.Length == 0) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }
}

/// <summary>Live TV: channel lists (M3U, or an Xtream account) and programme guides (XMLTV, plain or gzip).</summary>
public static partial class LiveTv
{
    private const int MaxListBytes = 64 * 1024 * 1024;
    private const long MaxGuideChars = 1_500_000_000;

    private static readonly HttpClient Http = Create();

    private static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VLC-Redesign/1.0");
        return http;
    }

    /// <summary>The list and guide links of an Xtream account.</summary>
    public static (string List, string Guide) Xtream(string server, string user, string password)
    {
        var root = server.Trim().TrimEnd('/');
        if (!root.Contains("://", StringComparison.Ordinal)) root = "http://" + root;
        var login = $"username={Uri.EscapeDataString(user)}&password={Uri.EscapeDataString(password)}";
        return ($"{root}/get.php?{login}&type=m3u_plus&output=ts", $"{root}/xmltv.php?{login}");
    }

    public static async Task<(List<TvChannel> Channels, string? Guide)> Load(string link, CancellationToken stop)
    {
        string text;
        if (File.Exists(link))
        {
            if (new FileInfo(link).Length > MaxListBytes) throw new InvalidDataException("The list is too large");
            text = await File.ReadAllTextAsync(link, stop);
        }
        else
        {
            using var answer = await Http.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, stop);
            answer.EnsureSuccessStatusCode();
            await using var body = await answer.Content.ReadAsStreamAsync(stop);
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            for (int n; (n = await body.ReadAsync(buffer, stop)) > 0;)
            {
                if (copy.Length + n > MaxListBytes) throw new InvalidDataException("The list is too large");
                copy.Write(buffer, 0, n);
            }
            text = Encoding.UTF8.GetString(copy.GetBuffer(), 0, (int)copy.Length);
        }
        return await Task.Run(() => Parse(text), stop);
    }

    public static (List<TvChannel> Channels, string? Guide) Parse(string text)
    {
        var channels = new List<TvChannel>();
        string? guide = null, info = null, group = null;
        var options = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            {
                var head = Attributes(line);
                guide = (head.GetValueOrDefault("url-tvg") ?? head.GetValueOrDefault("x-tvg-url"))?.Split(',')[0].Trim();
            }
            else if (line.StartsWith("#EXTINF", StringComparison.OrdinalIgnoreCase)) info = line;
            else if (line.StartsWith("#EXTGRP:", StringComparison.OrdinalIgnoreCase)) group = line[8..].Trim();
            else if (line.StartsWith("#EXTVLCOPT:", StringComparison.OrdinalIgnoreCase))
            {
                // Only how to ask for the stream; a list must not be able to set any other option of the player.
                var option = line[11..].Trim();
                if (option.StartsWith("http-user-agent=", StringComparison.OrdinalIgnoreCase)
                    || option.StartsWith("http-referrer=", StringComparison.OrdinalIgnoreCase)) options.Add(":" + option);
            }
            else if (line[0] != '#')
            {
                // A list names streams of the network, never files of this computer.
                if (info != null && Uri.TryCreate(line, UriKind.Absolute, out var uri)
                    && uri.Scheme is "http" or "https" or "rtmp" or "rtmps" or "rtsp" or "udp" or "rtp" or "mms" or "srt")
                {
                    var a = Attributes(info);
                    int comma = NameStart(info);
                    var name = comma >= 0 ? info[(comma + 1)..].Trim() : "";
                    if (name.Length == 0) name = a.GetValueOrDefault("tvg-name") ?? uri.Host;
                    var c = new TvChannel
                    {
                        Number = int.TryParse(a.GetValueOrDefault("tvg-chno"), out var n) ? n : channels.Count + 1, Name = name, Url = line,
                        Logo = a.GetValueOrDefault("tvg-logo") ?? "", Group = a.GetValueOrDefault("group-title") ?? group ?? "",
                        GuideId = a.GetValueOrDefault("tvg-id") ?? "",
                    };
                    c.Options.AddRange(options);
                    channels.Add(c);
                }
                info = group = null;
                options.Clear();
            }
        }
        return (channels, guide);
    }

    private static Dictionary<string, string> Attributes(string line)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Attribute().Matches(line)) found.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim());
        return found;
    }

    // The name follows the first comma outside quotes.
    private static int NameStart(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == ',' && !quoted) return i;
        }
        return -1;
    }

    /// <summary>
    /// Fills in what is on, from two hours ago to two days ahead, for the channels the guide knows by id or by name.
    /// Returns how many of them have a guide.
    /// </summary>
    public static async Task<int> LoadGuide(string link, IReadOnlyList<TvChannel> channels, CancellationToken stop)
    {
        Stream source;
        HttpResponseMessage? answer = null;
        if (File.Exists(link)) source = File.OpenRead(link);
        else
        {
            answer = await Http.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, stop);
            answer.EnsureSuccessStatusCode();
            source = await answer.Content.ReadAsStreamAsync(stop);
        }
        using (answer)
        await using (var buffered = new BufferedStream(source, 65536))
            return await Task.Run(() => ReadGuide(buffered, channels, DateTimeOffset.Now, stop), stop);
    }

    public static int ReadGuide(Stream stream, IReadOnlyList<TvChannel> channels, DateTimeOffset now, CancellationToken stop)
    {
        // Sniff gzip by its two first bytes: servers name these files any way they like.
        var head = new byte[2];
        int got = stream.ReadAtLeast(head, 2, throwOnEndOfStream: false);
        Stream all = new Prefixed(head.AsSpan(0, got).ToArray(), stream);
        if (got == 2 && head[0] == 0x1F && head[1] == 0x8B) all = new GZipStream(all, CompressionMode.Decompress);

        var byId = channels.Where(c => c.GuideId.Length > 0).ToLookup(c => c.GuideId, StringComparer.OrdinalIgnoreCase);
        var byName = channels.ToLookup(c => Plain(c.Name));
        var wanted = new Dictionary<string, List<TvChannel>>(StringComparer.Ordinal);
        var shows = new Dictionary<string, List<TvProgramme>>(StringComparer.Ordinal);
        var from = now.AddHours(-2);
        var to = now.AddHours(48);
        using var reader = XmlReader.Create(all, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxGuideChars, IgnoreWhitespace = true, IgnoreComments = true,
        });
        reader.MoveToContent();
        reader.Read();
        while (!reader.EOF)
        {
            stop.ThrowIfCancellationRequested();
            if (reader is { NodeType: XmlNodeType.Element, Name: "channel" })
            {
                var id = reader.GetAttribute("id") ?? "";
                var mine = byId[id].ToList();
                using (var sub = reader.ReadSubtree())
                    while (sub.Read())
                        if (sub is { NodeType: XmlNodeType.Element, Name: "display-name" } && mine.Count == 0) mine.AddRange(byName[Plain(sub.ReadString())]);
                if (mine.Count > 0) wanted[id] = mine;
                reader.Read();
            }
            else if (reader is { NodeType: XmlNodeType.Element, Name: "programme" })
            {
                var id = reader.GetAttribute("channel") ?? "";
                if ((wanted.ContainsKey(id) || byId.Contains(id)) && Time(reader.GetAttribute("start")) is { } start
                    && Time(reader.GetAttribute("stop")) is { } end && end > from && start < to && end > start)
                {
                    string title = "", about = "";
                    using (var sub = reader.ReadSubtree())
                        while (sub.Read())
                        {
                            if (sub.NodeType != XmlNodeType.Element) continue;
                            if (sub.Name == "title" && title.Length == 0) title = sub.ReadString().Trim();
                            else if (sub.Name == "desc" && about.Length == 0) about = sub.ReadString().Trim();
                        }
                    if (!shows.TryGetValue(id, out var list)) shows[id] = list = [];
                    list.Add(new(start, end, title, about.Length > 600 ? about[..600] + "…" : about));
                    reader.Read();
                }
                else reader.Skip();
            }
            else reader.Read();
        }
        int filled = 0;
        foreach (var (id, list) in shows)
        {
            list.Sort((a, b) => a.Start.CompareTo(b.Start));
            foreach (var c in wanted.GetValueOrDefault(id) ?? byId[id].ToList()) { c.Guide = list; filled++; }
        }
        return filled;
    }

    /// <summary>"20270101183000 +0100"; without an offset the time is UTC.</summary>
    public static DateTimeOffset? Time(string? s)
    {
        if (s == null) return null;
        var m = Stamp().Match(s);
        if (!m.Success || !DateTime.TryParseExact((m.Groups[1].Value + "00")[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return null;
        var offset = TimeSpan.Zero;
        if (m.Groups[2].Success)
        {
            var z = m.Groups[2].Value;
            offset = new TimeSpan(int.Parse(z[1..3], CultureInfo.InvariantCulture), int.Parse(z[3..5], CultureInfo.InvariantCulture), 0);
            if (offset > TimeSpan.FromHours(14)) return null;
            if (z[0] == '-') offset = -offset;
        }
        return new DateTimeOffset(t, offset);
    }

    // "BBC One HD" and "bbc one" are the same channel to a guide.
    private static string Plain(string name) => Quality().Replace(name.ToLowerInvariant(), "").Trim() is var s ? new string(s.Where(char.IsLetterOrDigit).ToArray()) : "";

    private sealed class Prefixed(byte[] first, Stream rest) : Stream
    {
        private int _at;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_at >= first.Length) return rest.Read(buffer, offset, count);
            int n = Math.Min(count, first.Length - _at);
            Array.Copy(first, _at, buffer, offset, n);
            _at += n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [GeneratedRegex("([A-Za-z0-9-]+)=\"([^\"]*)\"")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^\s*(\d{12}(?:\d{2})?)\s*([+-]\d{4})?")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"\b(?:f?hd|uhd|4k|sd|hevc|1080p|720p)\b|\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Quality();
}
