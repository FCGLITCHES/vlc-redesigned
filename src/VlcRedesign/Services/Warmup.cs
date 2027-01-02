using System.IO;
using LibVLCSharp.Shared;

namespace VlcRedesign.Services;

/// <summary>
/// Work the first frame needs that does not need the UI thread, started the moment the process does: libVLC (its DLLs
/// and plugin cache), the size of the video being opened, the settings file, the icons the last start drew and WPF's
/// own render thread and fonts. WPF
/// spends the same time loading itself, so the two overlap instead of adding up (measured 2026-12-07: about 2.8 s
/// from process start to the first picture when all of it ran in a row on the UI thread).
/// </summary>
internal static class Warmup
{
    private static Task<LibVLC>? _libVlc;
    private static Task<AppSettings>? _settings;
    private static Task<(int Width, int Height)?>? _probe;
    private static string? _probePath;

    /// <summary>The libVLC instance on its way, when this start has to list the plugins first; null on every other start.</summary>
    public static Task? FirstRun { get; private set; }

    /// <summary>
    /// What the installer runs (<c>--prepare</c>): the slow part of a first start, without a window. libVLC opens each
    /// plugin, which is also when an antivirus reads it, and writes down what they do for every start after this.
    /// </summary>
    public static int Prepare()
    {
        try
        {
            Core.Initialize();
            PlayerService.CreateLibVlc().Dispose();
            return PlayerService.PluginCacheMissing ? 1 : 0;
        }
        catch (Exception) { return 1; } // the first start does it instead
    }

    public static void Begin(string[] args)
    {
        bool firstRun = PlayerService.PluginCacheMissing;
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
        if (firstRun) FirstRun = vlc.Task;
        _probePath = path;
        _probe = path == null ? null : probe.Task;
        if (path != null) VideoColor.Read(path);
        new Thread(() =>
        {
            LibVLC lib;
            try
            {
                Core.Initialize();
                lib = PlayerService.CreateLibVlc();
            }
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
            Diagnostics.Mark("warm-up: probed");
        }) { IsBackground = true, Name = "Warm-up" }.Start();

        new Thread(Controls.SvgIcon.Preload) { IsBackground = true, Name = "Icons" }.Start();
        new Thread(() => Diagnostics.Mark(SystemFeatures.GraphicsCard ? "warm-up: graphics card" : "warm-up: no graphics card")) { IsBackground = true, Name = "Graphics card" }.Start();
        _primeGpu = path != null && Environment.GetEnvironmentVariable("VLC_REDESIGN_NO_GPU_PRIME") != "1";

        var wpf = new Thread(WarmWpf) { IsBackground = true, Name = "WPF warm-up" };
        wpf.SetApartmentState(ApartmentState.STA);
        wpf.Start();
    }

    [System.Runtime.InteropServices.DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels,
        uint levelCount, uint sdkVersion, out IntPtr device, IntPtr level, out IntPtr context);

    /// <summary>
    /// libVLC's video output makes a Direct3D 11 device when the first picture is due, and the first device in a
    /// process loads the graphics driver: 285 ms of the 480 ms between "playing" and the first picture
    /// (libVLC log, 2026-12-07). A device of the same kind is made here while the window is still loading and held
    /// until libVLC has its own, so the driver is already in the process when libVLC asks. It starts once WPF has
    /// made its own device: made at the same time, the two held each other up and the window came 150 ms later.
    /// </summary>
    private static void StartGpuPrime()
    {
        if (Interlocked.Exchange(ref _primeGpu, false) && SystemFeatures.GraphicsCard)
            new Thread(PrimeGpu) { IsBackground = true, Name = "GPU warm-up" }.Start();
    }

    private static bool _primeGpu;

    private static void PrimeGpu()
    {
        try
        {
            // The hardware device on the default adapter with video support: what libVLC's direct3d11 output asks for.
            int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x800, IntPtr.Zero, 0, 7, out var device, IntPtr.Zero, out var context);
            Diagnostics.Mark(hr >= 0 ? "warm-up: GPU device ready" : "warm-up: no GPU device");
            // The compiler libVLC builds its shaders with.
            System.Runtime.InteropServices.NativeLibrary.TryLoad("d3dcompiler_47.dll", out _);
            if (hr < 0) return;
            Thread.Sleep(10000);
            System.Runtime.InteropServices.Marshal.Release(context);
            System.Runtime.InteropServices.Marshal.Release(device);
        }
        catch (Exception ex) { Diagnostics.Note("GPU warm-up: " + ex.Message); }
    }

    private static System.Windows.Threading.Dispatcher? _wpf;

    /// <summary>
    /// The parts of WPF that start once per process and that the first window otherwise waits for on the UI thread:
    /// the render thread with its graphics device (about 200 ms when the first visual asked for it) and the text
    /// stack with the app's font (about 100 ms in the first layout; both measured 2026-12-07). This thread keeps its
    /// own connection to the render thread open until the window has one, so that nothing started here stops again.
    /// </summary>
    private static void WarmWpf()
    {
        try
        {
            _wpf = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            _ = System.Windows.Media.RenderCapability.Tier;
            Diagnostics.Mark("warm-up: render thread ready");
            var inter = new System.Windows.Media.FontFamily("pack://application:,,,/Assets/Fonts/#Inter");
            foreach (var weight in new[] { System.Windows.FontWeights.Normal, System.Windows.FontWeights.Medium, System.Windows.FontWeights.SemiBold })
            {
                var face = new System.Windows.Media.Typeface(inter, System.Windows.FontStyles.Normal, weight, System.Windows.FontStretches.Normal);
                _ = new System.Windows.Media.FormattedText("VLC Media Player 0:00 / 12:34", System.Globalization.CultureInfo.CurrentUICulture,
                    System.Windows.FlowDirection.LeftToRight, face, 13, System.Windows.Media.Brushes.White, null,
                    System.Windows.Media.TextFormattingMode.Ideal, 1.0).Width;
            }
            Diagnostics.Mark("warm-up: text ready");
            // The compatibility switch is for machines whose graphics driver fails: no device is created there.
            if (SoftwareRendering()) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            WarmFirstFrame(inter);
            System.Windows.Threading.Dispatcher.Run();
        }
        catch (Exception ex)
        {
            Diagnostics.Note("WPF warm-up: " + ex.Message);
            StartGpuPrime();
        }
    }

    private static System.Windows.Interop.HwndSource? _warmFrame;

    /// <summary>
    /// Draws one small frame of text into a window far off screen, so that the render thread's first frame (creating
    /// its drawing device, about 230 ms of work, and its glyph cache) is behind it when the real window asks for its
    /// own: about 50 ms less between showing the window and the first picture (measured 2026-12-07). The window never
    /// takes focus or a taskbar button, and goes when the real window has drawn.
    /// </summary>
    private static void WarmFirstFrame(System.Windows.Media.FontFamily inter)
    {
        const int WS_POPUP = unchecked((int)0x80000000), WS_VISIBLE = 0x10000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        var text = new System.Windows.Controls.TextBlock
        {
            Text = "VLC Media Player 00:00:00", FontFamily = inter, FontSize = 13, Foreground = System.Windows.Media.Brushes.White,
        };
        System.Windows.Media.TextOptions.SetTextFormattingMode(text, System.Windows.Media.TextFormattingMode.Ideal);
        System.Windows.Media.TextOptions.SetTextRenderingMode(text, System.Windows.Media.TextRenderingMode.ClearType);
        var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("VlcRedesign.Warm")
        {
            PositionX = -32000, PositionY = -32000, Width = 200, Height = 32,
            WindowStyle = WS_POPUP | WS_VISIBLE, ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
        });
        source.ContentRendered += (_, _) =>
        {
            Diagnostics.Mark("warm-up: frame drawn");
            StartGpuPrime();
        };
        source.RootVisual = new System.Windows.Controls.Border { Background = System.Windows.Media.Brushes.Black, Child = text };
        _warmFrame = source;
    }

    /// <summary>The window is on screen: the warm-up thread lets go of WPF and ends.</summary>
    public static void ReleaseWpf()
    {
        var wpf = Interlocked.Exchange(ref _wpf, null);
        if (wpf == null) return;
        wpf.BeginInvoke(() => { _warmFrame?.Dispose(); _warmFrame = null; });
        wpf.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Whether WPF composes in software: Settings → Performance → "Software rendering", or VLC_REDESIGN_RENDER=hw|sw
    /// in tests, which overrides it.
    /// </summary>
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

    /// <summary>The settings read during start-up (waits for the read), for start-up choices made before the window exists.</summary>
    public static AppSettings Settings() => _settings?.GetAwaiter().GetResult() ?? AppSettings.Load();

    /// <summary>The same settings object, handed over once to the window that owns it; later callers read the file.</summary>
    public static AppSettings TakeSettings()
    {
        var task = Interlocked.Exchange(ref _settings, null);
        return task == null ? AppSettings.Load() : task.GetAwaiter().GetResult();
    }

    /// <summary>The libVLC instance created during start-up (waits for it), or a new one when there is none.</summary>
    public static LibVLC TakeLibVlc()
    {
        var task = Interlocked.Exchange(ref _libVlc, null);
        if (task != null) return task.GetAwaiter().GetResult();
        Core.Initialize();
        return PlayerService.CreateLibVlc();
    }

    /// <summary>
    /// The video size read during start-up for <paramref name="path"/>: (0, 0) for media without video, null when it
    /// was not read (another file, or the read failed). Waits for a read that is still running.
    /// </summary>
    public static (int Width, int Height)? VideoSize(string path, bool wait)
    {
        var task = _probe;
        if (task == null || !string.Equals(path, _probePath, StringComparison.OrdinalIgnoreCase)) return null;
        if (!wait && !task.IsCompleted) return null;
        return task.GetAwaiter().GetResult();
    }
}
