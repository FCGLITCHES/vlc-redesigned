using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VlcRedesign.Services;

public readonly record struct SubtitleCue(long Start, long End, string Text);

/// <summary>Reads when each line of a subtitle file shows and what it says (SubRip, WebVTT, SubStation Alpha).</summary>
public static partial class SubtitleCues
{
    private const int MaxBytes = 16 * 1024 * 1024;

    public static IReadOnlyList<SubtitleCue> Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > MaxBytes) return [];
            return Parse(Decode(File.ReadAllBytes(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    public static IReadOnlyList<SubtitleCue> Parse(string text)
    {
        var cues = new List<SubtitleCue>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (text.Contains("[Events]", StringComparison.OrdinalIgnoreCase)) ParseAss(lines, cues);
        else ParseBlocks(lines, cues);
        cues.Sort((a, b) => a.Start.CompareTo(b.Start));
        return cues;
    }

    /// <summary>UTF-8 or UTF-16 by its marks or its content, else Windows-1252: the timing is ASCII in every case.</summary>
    public static string Decode(byte[] data, string? declared = null)
    {
        if (data is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        if (data is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data); }
        catch (DecoderFallbackException) { }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { if (!string.IsNullOrWhiteSpace(declared)) return Encoding.GetEncoding(declared.Replace("CP", "windows-", StringComparison.OrdinalIgnoreCase)).GetString(data); }
        catch (ArgumentException) { }
        return Encoding.GetEncoding(1252).GetString(data);
    }

    private static void ParseBlocks(string[] lines, List<SubtitleCue> cues)
    {
        for (int i = 0; i < lines.Length; i++)
        {
            int arrow = lines[i].IndexOf("-->", StringComparison.Ordinal);
            if (arrow < 0 || Time(lines[i][..arrow]) is not { } start || Time(lines[i][(arrow + 3)..]) is not { } end) continue;
            var said = new List<string>();
            while (++i < lines.Length && lines[i].Trim().Length > 0) said.Add(Clean(lines[i]));
            if (end > start) cues.Add(new(start, end, string.Join("\n", said.Where(s => s.Length > 0))));
        }
    }

    private static void ParseAss(string[] lines, List<SubtitleCue> cues)
    {
        int start = 1, end = 2, text = 9;
        foreach (var line in lines)
        {
            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                var names = line[7..].Split(',').Select(n => n.Trim().ToLowerInvariant()).ToList();
                if (!names.Contains("text")) continue; // the styles' own Format line
                (start, end, text) = (names.IndexOf("start"), names.IndexOf("end"), names.IndexOf("text"));
                continue;
            }
            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase) || start < 0 || end < 0) continue;
            var parts = line[9..].Split(',', text + 1);
            if (parts.Length <= text || Time(parts[start]) is not { } s || Time(parts[end]) is not { } e || e <= s) continue;
            cues.Add(new(s, e, Clean(parts[text].Replace("\\N", "\n").Replace("\\n", "\n"))));
        }
    }

    private static string Clean(string s) => Tags().Replace(s, "").Trim();

    /// <summary>"01:02:03,450", "02:03.450" or "1:02:03.45" in ms; anything after the time (WebVTT settings) is ignored.</summary>
    private static long? Time(string s)
    {
        var m = Clock().Match(s);
        if (!m.Success) return null;
        long N(int g) => m.Groups[g].Success ? long.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture) : 0;
        var fraction = m.Groups[4].Success ? (m.Groups[4].Value + "00")[..3] : "0";
        return ((N(1) * 60 + N(2)) * 60 + N(3)) * 1000 + long.Parse(fraction, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"(?:(\d{1,3}):)?(\d{1,2}):(\d{1,2})(?:[.,](\d{1,3}))?")]
    private static partial Regex Clock();

    [GeneratedRegex(@"<[^>]{0,80}>|\{\\?[^}]{0,200}\}")]
    private static partial Regex Tags();
}
