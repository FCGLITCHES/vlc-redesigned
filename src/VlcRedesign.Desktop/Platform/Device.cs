using System.Diagnostics;
using VlcRedesign.Platform;

namespace VlcRedesign.Services;

/// <summary>What the computer is, for the telemetry: many faults happen with one graphics card, desktop or driver only. Nothing
/// that belongs to this one computer alone, so no name, serial number or identifier.</summary>
public static partial class Device
{
    public static Dictionary<string, object> Describe()
    {
        var d = Common();
        d["kind"] = Updater.Installed switch { Updater.Way.Deb => "deb", Updater.Way.AppImage => "AppImage", _ => OperatingSystem.IsMacOS() ? "dmg" : "other" };
        // Screens are only known to the UI thread, which may be waiting for this one as the app closes.
        var screen = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => Screens.Primary is { } s ? (Size: $"{s.Bounds.Width}x{s.Bounds.Height}", Scale: s.Scaling) : default).GetTask();
        if (screen.Wait(500) && screen.Result.Size != null) { d["screen"] = screen.Result.Size; d["scale"] = (int)Math.Round(screen.Result.Scale * 100); }
        if (OperatingSystem.IsMacOS())
        {
            if (Ask("machdep.cpu.brand_string") is { Length: > 0 } cpu) d["cpu"] = cpu;
            if (Ask("hw.model") is { Length: > 0 } model) { d["maker"] = "Apple"; d["model"] = model; }
            return d;
        }
        var desktop = $"{Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Replace(':', ' ')} {Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")}".Trim();
        if (desktop.Length > 0) d["desktop"] = Short(desktop);
        try
        {
            if (File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal)) is { } line) d["cpu"] = Short(line[(line.IndexOf(':') + 1)..].Trim());
            var cards = new List<(string, string)>();
            foreach (var card in Directory.EnumerateDirectories("/sys/class/drm", "card*").Where(c => !Path.GetFileName(c).Contains('-')).Order())
            {
                string vendor = Hex(card, "vendor"), device = Hex(card, "device");
                if (vendor.Length > 0) cards.Add((CardName(vendor, device), Directory.ResolveLinkTarget(Path.Combine(card, "device/driver"), true)?.Name ?? ""));
            }
            Cards(d, cards);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return d;
    }

    private static string Hex(string card, string file)
    {
        var path = Path.Combine(card, "device", file);
        return File.Exists(path) ? File.ReadAllText(path).Trim().Replace("0x", "") : "";
    }

    /// <summary>The card's name from the list most distributions have, or its two numbers.</summary>
    private static string CardName(string vendor, string device)
    {
        foreach (var list in new[] { "/usr/share/hwdata/pci.ids", "/usr/share/misc/pci.ids" })
        {
            if (!File.Exists(list)) continue;
            string maker = "";
            foreach (var line in File.ReadLines(list))
            {
                if (maker.Length == 0) { if (line.StartsWith(vendor + "  ", StringComparison.Ordinal)) maker = line[6..]; }
                else if (line.StartsWith("\t" + device + "  ", StringComparison.Ordinal)) return $"{maker.Split(' ')[0].TrimEnd(',')} {line[7..]}";
                else if (line.Length > 0 && line[0] is not '\t' and not '#') break;
            }
        }
        return $"{vendor}:{device}";
    }

    private static string? Ask(string name)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/usr/sbin/sysctl", ["-n", name]) { RedirectStandardOutput = true });
            return p?.StandardOutput.ReadToEnd().Trim();
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
