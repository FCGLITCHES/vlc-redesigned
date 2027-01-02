using System.Diagnostics;
using Avalonia.Controls;
using VlcRedesign.Controls;
using VlcRedesign.Platform;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Some Linux graphics drivers show a picture every few seconds instead of sixty a second. Shortly after the window is up
/// its real speed is measured, and when it is hopeless the app turns on "Software rendering" and opens again, once.
/// </summary>
public partial class MainWindow
{
    private const string AutoSoftware = "performance.softwareauto";
    private const double Hopeless = 8; // pictures a second

    public async void WatchRendering()
    {
        if (G.Get(AutoSoftware) == "told")
        {
            G.Set(AutoSoftware, "done");
            _settings.Save();
            ShowToast("ui-performance", "Drawing without the graphics card", "Your graphics driver was showing only a few pictures a second. You can change this in Settings → Performance.");
            return;
        }
        if (!OperatingSystem.IsLinux() || Warmup.SoftwareRendering() || G.Get(AutoSoftware) == "done") return;
        await Task.Delay(2500);
        double first = await PicturesPerSecond(1200);
        Diagnostics.Note($"drawing: {first:0} pictures a second");
        if (first is < 0 or >= Hopeless) return;
        // Once more, as the first seconds are also when the library is read.
        await Task.Delay(2000);
        double second = await PicturesPerSecond(3000);
        Diagnostics.Note($"drawing: {second:0.0} pictures a second");
        if (second is < 0 or >= Hopeless) return;
        G.Set("performance.softwarerender", true);
        G.Set(AutoSoftware, "told");
        _settings.Save();
        RestartApp();
    }

    /// <summary>How often the window is really drawn when asked all the time; -1 when it isn't in front, as a covered window may rest.</summary>
    private async Task<double> PicturesPerSecond(int ms)
    {
        if (!IsActive || WindowState == WindowState.Minimized) return -1;
        int drawn = 0;
        bool on = true, front = true;
        var time = Stopwatch.StartNew();
        void Next(TimeSpan _)
        {
            drawn++;
            front &= IsActive;
            if (!on) return;
            InvalidateVisual();
            RequestAnimationFrame(Next);
        }
        InvalidateVisual();
        RequestAnimationFrame(Next);
        await Task.Delay(ms);
        on = false;
        return front && IsActive ? drawn / time.Elapsed.TotalSeconds : -1;
    }
}
