namespace VlcRedesign.Services;

/// <summary>
/// Which video route a picture takes. Every picture whose size is known is drawn by libVLC straight on the GPU (decode,
/// scale and present in Direct3D 11, every source pixel and bit kept). Converting frames in the app and handing them to
/// WPF cost 2.5 to 6 times the processor time (1080p30 47% of a core against 19%, 1080p60 83% against 13%, 4K60 122%
/// against 23%), 100 to 250 MB more memory, and lost 1 to 4% of the frames at 60 a second where the GPU route lost none
/// (2026-12-07). The converter stays for what only it does: rotation, flip, sharpen, deband, grain and reverse play.
/// </summary>
internal static class VideoRoute
{
    // VLC_REDESIGN_ROUTE=callback|native pins every picture to one route (test runs).
    private static readonly string? Forced = Environment.GetEnvironmentVariable("VLC_REDESIGN_ROUTE");

    public static bool Native(int width, int height, bool needsGpu = false) => Forced switch
    {
        "callback" => false,
        _ => SystemFeatures.NativeVideo && width > 0 && height > 0,
    };

    /// <summary>
    /// Above the 1080p class (1920x1200 pixels, either way up): 1440p, 4K, ultrawide. The converter holds those to
    /// 1920x1080 when their own size would not keep up (see VideoSurface.OutputLimit).
    /// </summary>
    public static bool AboveFullHd(int width, int height) => width > 0 && height > 0 && (long)width * height > 1920L * 1200;
}
