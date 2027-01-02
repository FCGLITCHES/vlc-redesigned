using System.Windows.Media;
using Microsoft.Win32;

namespace VlcRedesign.Services;

/// <summary>What this system offers the player. The Linux and macOS build has a class of the same name with its own answers.</summary>
internal static class SystemFeatures
{
    /// <summary>Recording and picturing the screen, and the capture devices dialog.</summary>
    public static bool ScreenCapture => true;
    /// <summary>The icon next to the clock and the progress on the taskbar button.</summary>
    public static bool Tray => true;
    /// <summary>Knowing that another app makes sound.</summary>
    public static bool OtherAudio => true;
    /// <summary>libVLC drawing straight into a window of its own, which also gives HDR output.</summary>
    public static bool NativeVideo => true;
    /// <summary>FFmpeg, which the waveform, the visualizers, the colour reading and reverse playback use.</summary>
    public static bool FFmpeg => true;
    /// <summary>Raising this process above others.</summary>
    public static bool RaisePriority => true;

    /// <summary>The theme choice that follows the system.</summary>
    public const string SystemTheme = "Same as Windows";

    public static bool SystemIsLight()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is 1; }
        catch (Exception ex) when (ex is System.Security.SecurityException or System.IO.IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The app's own font, and the system's for scripts it has no glyphs for.</summary>
    public static FontFamily Inter() => new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Inter");
    public const string SystemFont = "Segoe UI";

    /// <summary>The user's own Videos, Music or Pictures folder, to save in.</summary>
    public static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    /// <summary>Opens the file manager with this file selected.</summary>
    public static void Reveal(string file) => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"");

    /// <summary>A text that names parts of the system, in this system's words.</summary>
    public static string Words(string text) => text;

    /// <summary>libVLC's decoder for "Automatic", and the choices Settings offers.</summary>
    public const string HardwareDecoder = "d3d11va";
    public static readonly string[] HardwareChoices = ["Automatic", "Direct3D 11", "DXVA2", "Off"];
    public static string? HardwareChoice(string choice) => null;
    /// <summary>The graphics card's decoder where the app weighs it against the processor for each film; null where it doesn't.</summary>
    public const string? CopyBackDecoder = null;
    /// <summary>Whether a decoder that runs late goes on with every picture instead of skipping ahead.</summary>
    public const bool NeverHurry = false;
    /// <summary>What else libVLC must be told to decode without the graphics card.</summary>
    public const string? SoftwareDecoding = null;
}
