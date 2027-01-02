using System.Globalization;
using System.Runtime.InteropServices;

namespace VlcRedesign.Services;

public static partial class Device
{
    /// <summary>What .NET itself knows, the same on every system.</summary>
    private static Dictionary<string, object> Common()
    {
        var d = new Dictionary<string, object>
        {
            ["arch"] = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
            ["cores"] = Environment.ProcessorCount,
            ["ram"] = (int)Math.Ceiling(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (double)(1L << 30)),
        };
        if (CultureInfo.InstalledUICulture.Name is { Length: > 0 } lang) d["lang"] = lang;
        return d;
    }

    private static void Cards(Dictionary<string, object> d, IReadOnlyList<(string Name, string Driver)> cards)
    {
        if (cards.Count == 0) return;
        d["gpu"] = Short(string.Join(" + ", cards.Select(c => c.Name)));
        if (string.Join(" + ", cards.Select(c => c.Driver).Where(v => v.Length > 0)) is { Length: > 0 } drivers) d["driver"] = Short(drivers);
    }

    private static string Short(string text) => text.Length <= 80 ? text : text[..80];
}
