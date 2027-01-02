using System.IO;
using System.IO.Pipes;
using Avalonia;
using VlcRedesign.Platform;
using VlcRedesign.Services;

namespace VlcRedesign;

internal static class Program
{
    /// <summary>
    /// The name instances find each other by, one per user. Tests: VLC_REDESIGN_INSTANCE=name makes a private group of
    /// instances that hand files to each other and never to the user's own player.
    /// </summary>
    public static readonly string InstanceName = "VlcRedesign.Desktop." + Environment.UserName
        + (Environment.GetEnvironmentVariable("VLC_REDESIGN_INSTANCE") is { Length: > 0 } group ? "." + group : "");

    public static Mutex? InstanceMutex { get; private set; }
    public static bool IsFirstInstance { get; private set; }

    /// <summary>The running window's answer to a launch it takes the files of; anything else declines.</summary>
    public const byte Taken = (byte)'1';

    [STAThread]
    private static int Main(string[] args)
    {
        Diagnostics.Mark("Main");
        // A test instance (isolated settings folder) neither takes nor answers the single-instance pipe.
        bool isolated = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_REDESIGN_INSTANCE"));
        // File managers hand over file:// links or paths relative to the folder they were started in.
        args = args.Select(LocalPath).ToArray();
        if (!isolated)
        {
            InstanceMutex = new Mutex(true, InstanceName, out bool first);
            IsFirstInstance = first;
            if (!first && ForwardToRunningInstance(args))
            {
                Diagnostics.Shutdown();
                return 0;
            }
        }

        if (OperatingSystem.IsLinux())
        {
            // Avalonia paces itself. A driver that also waits for the screen on every window (NVIDIA's under Wayland) holds all of them up.
            LibVlcLoader.SetNative("__GL_SYNC_TO_VBLANK", "0");
            LibVlcLoader.SetNative("vblank_mode", "0");
            LibVlcLoader.LoadWindowSpares();
        }
        LibVlcLoader.Attach();
        Warmup.Begin(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnMainWindowClose);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        bool software = Warmup.SoftwareRendering();
        // Without a graphics card the toolkit takes new memory for every picture of the window, eight megabytes in full screen, and
        // that alone cost a 60 fps film a third of its pictures. Kept, the same memory serves them all.
        var x11 = new X11PlatformOptions { UseRetainedFramebuffer = true };
        if (software) x11.RenderingMode = [X11RenderingMode.Software];
        var app = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace().With(x11);
        if (!software) return app;
        return app
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .With(new AvaloniaNativePlatformOptions { RenderingMode = [AvaloniaNativeRenderingMode.Software] });
    }

    private static string LocalPath(string arg)
    {
        if (arg.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(arg, UriKind.Absolute, out var uri)) return uri.LocalPath;
        try { return !arg.Contains("://", StringComparison.Ordinal) && (File.Exists(arg) || Directory.Exists(arg)) ? Path.GetFullPath(arg) : arg; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return arg; }
    }

    private static bool ForwardToRunningInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", InstanceName, PipeDirection.InOut);
            client.Connect(1500);
            var writer = new StreamWriter(client);
            foreach (var a in args) writer.WriteLine(a);
            writer.WriteLine(); // empty line = activate only / end of message
            writer.Flush();
            var answer = new byte[1];
            var read = client.ReadAsync(answer, 0, 1);
            if (read.Wait(2000)) return read.Result == 1 && answer[0] == Taken;
            AppSettings? settings = null;
            try { settings = AppSettings.Load(); } catch (Exception) { }
            return TakesOtherLaunches(settings, args.Length > 0);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the running window takes another launch: "Only allow one VLC window", or with that off, "Still use
    /// one window for files opened from the file manager" for a launch that carries files.
    /// </summary>
    public static bool TakesOtherLaunches(AppSettings? settings, bool withFiles) =>
        (settings?.General.Bool("library.single") ?? true) || (withFiles && settings?.General.Bool("library.singlefm") == true);
}
