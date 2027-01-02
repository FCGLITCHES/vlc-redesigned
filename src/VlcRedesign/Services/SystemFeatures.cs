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
    /// <summary>
    /// A graphics card with a driver. Without one Windows imitates Direct3D on the processor, where drawing a 1080p60 video
    /// took 4.3 cores on top of the 0.5 for decoding it (Ryzen 5 5600H, 2027-01-01), so the picture is drawn by our own
    /// output for the processor instead (src/libvlc-cpudraw). VLC_REDESIGN_GPU=none|card overrides it in tests.
    /// </summary>
    public static bool GraphicsCard => Card.Value;
    private static readonly Lazy<bool> Card = new(() => Environment.GetEnvironmentVariable("VLC_REDESIGN_GPU") switch
    {
        "none" => false,
        "card" => true,
        _ => FindCard(),
    });

    [System.Runtime.InteropServices.DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);

    private static unsafe bool FindCard()
    {
        const int Size = 312, VendorAt = 256, DeviceAt = 260, FlagsAt = 304, SoftwareAdapter = 2; // DXGI_ADAPTER_DESC1, x64
        try
        {
            if (CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out var factory) < 0) return true;
            try
            {
                byte* desc = stackalloc byte[Size];
                for (uint i = 0; ; i++)
                {
                    IntPtr adapter;
                    // IDXGIFactory1::EnumAdapters1. Windows lists its imitation ("Microsoft Basic Render Driver", 1414:008c) last, marked
                    // as software, and when there is no card once more as the screen's own adapter, without that mark (seen on Windows Server 2022 and 2025).
                    if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(void***)factory)[12])(factory, i, &adapter) < 0) return false;
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)(*(void***)adapter)[10])(adapter, desc); // GetDesc1
                    System.Runtime.InteropServices.Marshal.Release(adapter);
                    bool imitation = (*(uint*)(desc + FlagsAt) & SoftwareAdapter) != 0 || *(uint*)(desc + VendorAt) == 0x1414 && *(uint*)(desc + DeviceAt) == 0x8c;
                    if (hr >= 0 && !imitation) return true;
                }
            }
            finally { System.Runtime.InteropServices.Marshal.Release(factory); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return true; }
    }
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
    /// <summary>Whether the app watches if the pictures arrive in time, and lets the decoder skip ahead unless a film is far behind.</summary>
    public const bool WatchesPace = false;
    /// <summary>What else libVLC must be told to decode without the graphics card.</summary>
    public const string? SoftwareDecoding = null;
}
