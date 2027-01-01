using System.IO;
using LibVLCSharp.Shared;
using VlcRedesign.Platform;

namespace VlcRedesign.Services;

/// <summary>Work the first picture needs that does not need the UI thread, started the moment the process does.</summary>
internal static class Warmup
{
    private static Task<LibVLC>? _libVlc;
    private static Task<AppSettings>? _settings;
    private static Task<(int Width, int Height)?>? _probe;
    private static string? _probePath;

    public static void Begin(string[] args)
    {
        _settings = Task.Run(AppSettings.Load);
        string? path = null;
        try
        {
            if (args.Length > 0 && File.Exists(args[0]) && MediaFormats.IsMedia(args[0])) path = Path.GetFullPath(args[0]);
        }
        catch (Exception) { }
        var vlc = new TaskCompletionSource<LibVLC>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new TaskCompletionSource<(int, int)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _libVlc = vlc.Task;
        _probePath = path;
        _probe = path == null ? null : probe.Task;
        if (path != null && FFmpegLoader.Available) VideoColor.Read(path);
        new Thread(() =>
        {
            LibVLC lib;
            try { lib = Create(); }
            catch (Exception ex)
            {
                vlc.SetException(ex);
                probe.SetResult(null);
                return;
            }
            vlc.SetResult(lib);
            Diagnostics.Mark("warm-up: libVLC ready");
            (int, int)? size = null;
            try { if (path != null) size = PlayerService.ProbeVideoSize(lib, path); }
            catch (Exception ex) { Diagnostics.Note("warm-up probe: " + ex.Message); }
            probe.SetResult(size);
        }) { IsBackground = true, Name = "Warm-up" }.Start();
    }

    private static LibVLC Create()
    {
        LibVlcLoader.Load();
        return PlayerService.CreateLibVlc();
    }

    public static void ReleaseWpf() { }

    public static bool SoftwareRendering()
    {
        AppSettings? settings = null;
        try { settings = Settings(); } catch (Exception) { }
        return Environment.GetEnvironmentVariable("VLC_REDESIGN_RENDER") switch
        {
            "sw" or "software" => true,
            "hw" => false,
            _ => settings?.General.Bool("performance.softwarerender") == true,
        };
    }

    public static AppSettings Settings() => _settings?.GetAwaiter().GetResult() ?? AppSettings.Load();

    public static AppSettings TakeSettings()
    {
        var task = Interlocked.Exchange(ref _settings, null);
        return task == null ? AppSettings.Load() : task.GetAwaiter().GetResult();
    }

    public static LibVLC TakeLibVlc()
    {
        var task = Interlocked.Exchange(ref _libVlc, null);
        return task != null ? task.GetAwaiter().GetResult() : Create();
    }

    public static (int Width, int Height)? VideoSize(string path, bool wait)
    {
        var task = _probe;
        if (task == null || !string.Equals(path, _probePath, StringComparison.OrdinalIgnoreCase)) return null;
        if (!wait && !task.IsCompleted) return null;
        return task.GetAwaiter().GetResult();
    }
}
