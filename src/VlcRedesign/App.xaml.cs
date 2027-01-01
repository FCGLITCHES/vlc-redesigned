using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace VlcRedesign;

public partial class App : Application
{
    private CancellationTokenSource? _pipeCts;

    /// <summary>Set to open the app again once this one has closed: the file to play, or "" for none.</summary>
    internal static string? ReopenWith;

    /// <summary>Set with <see cref="ReopenWith"/> to put the new version in place before opening again.</summary>
    internal static bool UpdateOnExit;

    public App() => Services.Diagnostics.Mark("App constructed");

    protected override void OnStartup(StartupEventArgs e)
    {
        Services.Diagnostics.Mark("OnStartup");
        // Hardware composition by default: software composition ticks at about 30 Hz, so 60 fps video loses about half
        // its frames (measured 2026-10-13, tmp/validation/smoke3). Settings → Performance → "Software rendering" is the
        // compatibility switch for machines where the hardware path leaves the window blank; VLC_REDESIGN_RENDER=hw|sw
        // overrides both for tests.
        if (Services.Warmup.SoftwareRendering()) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        if (int.TryParse(Environment.GetEnvironmentVariable("VLC_REDESIGN_FPS"), out int fps) && fps > 0)
            System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(System.Windows.Media.Animation.Timeline), new FrameworkPropertyMetadata { DefaultValue = fps });
        // Once one tooltip has shown, the next button along the bar shows its tooltip straight away instead of waiting
        // for the hover delay again (WPF's default window for that is 100 ms).
        System.Windows.Controls.ToolTipService.BetweenShowDelayProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata(700));
        string timer = Environment.GetEnvironmentVariable("VLC_REDESIGN_TIMER") ?? "";
        if (int.TryParse(timer, out int period) && period > 0) timeBeginPeriod((uint)period);
        if (Services.Diagnostics.Trace != null)
        {
            // Only when tracing: asking for the render tier starts WPF's render thread and waits for it (about 250 ms
            // of the UI thread, measured 2026-12-07), which otherwise happens while the window is being built.
            Services.Diagnostics.Note($"render mode={RenderOptions.ProcessRenderMode} tier={RenderCapability.Tier >> 16} fps={(fps > 0 ? fps.ToString() : "default")} timer={(period > 0 ? period + " ms" : "default")}");
            // Traced runs record failures they would otherwise only show as an exit code (observed, not handled).
            DispatcherUnhandledException += (_, ex) => Services.Diagnostics.Note("unhandled (UI): " + ex.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, ex) => Services.Diagnostics.Note("unhandled: " + ex.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (_, ex) => Services.Diagnostics.Note("unobserved task: " + ex.Exception);
        }

        base.OnStartup(e);
        Services.Diagnostics.Mark("base.OnStartup done");

        var starting = Services.Warmup.FirstRun is { } firstRun ? StartingWindow.WaitFor(firstRun) : null;
        var window = new MainWindow();
        Services.Diagnostics.Mark("MainWindow constructed");
        MainWindow = window;
        // Opened before the window is shown: libVLC opens the file and decodes the first picture on its own threads
        // while this one creates, lays out and paints the window (about 350 ms), so the window arrives with it.
        if (e.Args.Length > 0) window.OpenPaths(e.Args);
        Services.Diagnostics.Mark("OpenPaths returned");
        window.Show();
        Services.Diagnostics.Mark("window shown");
        window.TakeForeground();
        starting?.Close();

        // Program.Main decided which instance this is (and handed the files to a running one) before WPF loaded.
        if (Program.IsFirstInstance)
        {
            _pipeCts = new CancellationTokenSource();
            _ = ListenForOtherInstancesAsync(window, _pipeCts.Token);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeCts?.Cancel();
        Program.InstanceMutex?.Dispose();
        base.OnExit(e);
        Services.Usage.Finish();
        if (UpdateOnExit && Services.Updater.Launch()) return;
        if (ReopenWith == null || Environment.ProcessPath is not { } exe) return;
        var start = new System.Diagnostics.ProcessStartInfo(exe);
        if (ReopenWith.Length > 0) start.ArgumentList.Add(ReopenWith);
        try { System.Diagnostics.Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    private async Task ListenForOtherInstancesAsync(MainWindow window, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Program.InstanceName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server);
                var paths = new List<string>();
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(ct))) paths.Add(line);
                Services.Diagnostics.Mark("files from another instance");

                // This window decides whether it takes the launch (its settings are the live ones), and says so:
                // a launch that is declined opens its own window.
                bool taken = await Dispatcher.InvokeAsync(() =>
                {
                    if (!window.TakesOtherLaunches(paths.Count > 0)) return false;
                    window.BringToFront();
                    if (paths.Count > 0) window.OpenForwarded(paths);
                    return true;
                });
                await server.WriteAsync(new[] { taken ? Program.Taken : (byte)'0' }, ct);
                // The answer is the other launch's to read before this end closes: it closes its end when it has.
                using var answered = CancellationTokenSource.CreateLinkedTokenSource(ct);
                answered.CancelAfter(1000);
                try { await server.ReadAsync(new byte[1], answered.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // Client vanished mid-message; keep listening.
            }
        }
    }
}
