using System.Net.Http;
using System.Text.Json;

namespace VlcRedesign.Services;

/// <summary>Asks GitHub for the newest release. Sends nothing about the user; the app never downloads or installs by itself.</summary>
public static class UpdateCheck
{
    public const string Project = "https://github.com/FCGLITCHES/vlc-redesigned";

    public static Version Current => typeof(UpdateCheck).Assembly.GetName().Version is { } v ? new(v.Major, v.Minor, Math.Max(0, v.Build)) : new(1, 0, 0);

    /// <summary>The newest version and its page when it is newer than this one; null when this is the newest.</summary>
    public static async Task<(Version Version, string Page)?> Newer()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VLC-Redesign/" + Current);
        using var doc = JsonDocument.Parse(await http.GetStringAsync("https://api.github.com/repos/FCGLITCHES/vlc-redesigned/releases/latest"));
        var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        return Version.TryParse(tag.TrimStart('v', 'V'), out var v) && v > Current ? (v, $"{Project}/releases/tag/{Uri.EscapeDataString(tag)}") : null;
    }
}
