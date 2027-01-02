namespace VlcRedesign.Services;

/// <summary>
/// The picture settings on the GPU route, where libVLC draws and its "adjust" filter changes the colours. Two filters have that
/// name. The one for pictures on the graphics card (d3d11_filters) leaves the work to the driver: on a Radeon every 10-bit film
/// turned solid green, 8-bit ones got other colours than the converter gives, hue turned the other way, and gamma does nothing
/// on any card (2027-01-02). Ours (src/libvlc-cardadjust) comes before it. The one for the processor is right, but reads the
/// numbers in its own way.
/// </summary>
internal static class PictureAdjust
{
    /// <summary>
    /// Our filter for the graphics card is there and loads. Without it libVLC would take the driver's, so the processor decodes then.
    /// VLC_REDESIGN_ADJUST=processor goes without it in tests; =fail makes the filter say it can't work, =later after 100
    /// pictures, and =nopicture makes it get no more pictures to draw to by then.
    /// </summary>
    public static bool CardPlugin => Plugin.Value;
    private static readonly Lazy<bool> Plugin = new(() => Environment.Is64BitProcess
        && Environment.GetEnvironmentVariable("VLC_REDESIGN_ADJUST") != "processor"
        && System.Runtime.InteropServices.NativeLibrary.TryLoad(System.IO.Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64", "plugins", "video_filter", "libcardadjust_plugin.dll"), out _));

    /// <summary>
    /// What the processor's filter must be told to give the colours of <see cref="Controls.ColorTransform"/>. It stretches the coded
    /// values from 0 to 255 and ends with gamma, where ours start at the video's black (16) and end at its white (235), and it
    /// turns hue the other way. Without gamma both are straight lines, so they are the same line; with it black, white and
    /// the middle are exact, and in between it is up to 4 steps of 255 off at gamma 1.5 and 7 at 0.5 or 3 (24 to 85 before).
    /// </summary>
    public static (float Hue, float Brightness, float Contrast, float Gamma) ForProcessor(
        double hue, double brightness, double contrast, double gamma, bool fullRange)
    {
        double black = fullRange ? 0 : 16, span = fullRange ? 255 : 219;
        gamma = double.IsFinite(gamma) && gamma > 0 ? Math.Clamp(gamma, VideoPrefs.MinGamma, VideoPrefs.MaxGamma) : 1;
        double power = gamma;
        if (!fullRange && gamma != 1)
        {
            double middle = (black + span * Math.Pow(.5, 1 / gamma)) / 255, low = .01, high = 20;
            for (int i = 0; i < 50; i++)
            {
                power = (low + high) / 2;
                double at = Math.Pow((Math.Pow(black / 255, power) + Math.Pow((black + span) / 255, power)) / 2, 1 / power);
                if (at < middle) low = power; else high = power;
            }
        }
        double bottom = Math.Pow(black / 255, power), top = Math.Pow((black + span) / 255, power);
        double slope = (top - bottom) * brightness * contrast * 255 / span;
        double start = bottom + (top - bottom) * (.5 * (1 - contrast) - brightness * contrast * black / span);
        // The filter's own line is contrast * value + brightness - 1 + (1 - contrast) / 2.
        return ((float)(0 - hue), (float)(start + .5 + slope / 2), (float)slope, (float)power);
    }
}
