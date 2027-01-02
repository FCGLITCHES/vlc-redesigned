using System.IO;
using System.IO.Pipes;
using VlcRedesign.Services;

namespace VlcRedesign;

internal static class Program
{
    /// <summary>
    /// The name instances find each other by. Tests: VLC_REDESIGN_INSTANCE=name makes a private group of instances
    /// that hand files to each other and never to the user's own player.
    /// </summary>
    public static readonly string InstanceName = "VlcRedesign.SingleInstance"
        + (Environment.GetEnvironmentVariable("VLC_REDESIGN_INSTANCE") is { Length: > 0 } group ? "." + group : "");

    /// <summary>Held for the life of the process by the instance that answers the single-instance pipe.</summary>
    public static Mutex? InstanceMutex { get; private set; }
    public static bool IsFirstInstance { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--prepare"]) return Warmup.Prepare();
        if (args is ["--register"]) { DefaultPlayer.Register(); return 0; }
        if (args is ["--unregister"]) { DefaultPlayer.Unregister(); return 0; }
        if (args is [Updater.ReplaceArg, var folder, var oldProcess]) return Updater.Replace(folder, oldProcess);
        Diagnostics.Mark("Main");
        // A test instance (isolated settings folder) neither takes nor answers the single-instance pipe, so it can
        // never capture files the user opens in their own player; one in a named group answers only that group.
        bool isolated = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR"))
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VLC_REDESIGN_INSTANCE"));

        // One window, like VLC's "one instance" default: opening a file from Explorer while the player is running
        // hands the file to the running window. Decided here, before WPF is loaded, so the hand-over costs a fraction
        // of a start. Settings → Library → "Only allow one VLC window" turns this off.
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

        // Explorer (or the shortcut's shell) lets this launch take the foreground, but that right is gone by the time the
        // window shows: claimed here, at once, it lasts until the window asks (MainWindow.TakeForeground).
        LaunchForeground = GetForegroundWindow();
        AllowSetForegroundWindow((uint)Environment.ProcessId);

        Warmup.Begin(args);
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    /// <summary>
    /// Offers this launch's files to the running window, which answers whether it takes them (see
    /// <see cref="TakesOtherLaunches"/>): asking it costs about 3 ms, where reading the settings file to decide here
    /// cost about 100 ms of every hand-over (measured 2026-12-07). False: this launch opens its own window.
    /// </summary>
    private static bool ForwardToRunningInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", InstanceName, PipeDirection.InOut);
            client.Connect(1500);
            // Explorer gave this launch the right to come to the front; the running window needs it to come out of the
            // taskbar in front of Explorer, since Windows stops a background process from taking the foreground.
            if (GetNamedPipeServerProcessId(client.SafePipeHandle, out uint serverPid))
                Diagnostics.Mark($"second instance: foreground handed over={AllowSetForegroundWindow(serverPid)}");
            var writer = new StreamWriter(client);
            foreach (var a in args) writer.WriteLine(a);
            writer.WriteLine(); // empty line = activate only / end of message
            writer.Flush();
            Diagnostics.Mark("second instance: files offered");
            var answer = new byte[1];
            var read = client.ReadAsync(answer, 0, 1);
            if (read.Wait(2000))
            {
                Diagnostics.Mark("second instance: answered");
                return read.Result == 1 && answer[0] == Taken;
            }
            // The running window is too busy to answer. It still reads the files when it gets to them, and decides
            // by the same settings as here.
            AppSettings? settings = null;
            try { settings = AppSettings.Load(); } catch (Exception) { }
            return TakesOtherLaunches(settings, args.Length > 0);
        }
        catch
        {
            return false;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>The window in front when this launch started (Explorer, a shortcut's desktop, a terminal).</summary>
    public static IntPtr LaunchForeground { get; private set; }

    /// <summary>The running window's answer to a launch it takes the files of; anything else declines.</summary>
    public const byte Taken = (byte)'1';

    /// <summary>
    /// Whether the running window takes another launch: "Only allow one VLC window", or with that off, "Still use
    /// one window for files opened from the file manager" for a launch that carries files (Explorer's Open).
    /// </summary>
    public static bool TakesOtherLaunches(AppSettings? settings, bool withFiles) =>
        (settings?.General.Bool("library.single") ?? true) || (withFiles && settings?.General.Bool("library.singlefm") == true);
}
