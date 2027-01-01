using System.Runtime.InteropServices;

namespace VlcRedesign.Services;

/// <summary>Explorer's sort order ("Episode 2" before "Episode 10").</summary>
public sealed partial class NaturalComparer : IComparer<string?>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StrCmpLogicalW(string x, string y);
}
