using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Platform;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>What the window asks of Linux and macOS: coming to the front, covering a screen, its frame, its own numbers.</summary>
public partial class MainWindow
{
    /// <summary>A file window that didn't open used to look like a button that does nothing.</summary>
    internal void TellPickerFailed(string title, string body) => ShowToast("ui-info", title, body);

    public void TakeForeground()
    {
        if (!BackgroundRun) Activate();
    }

    public void BringToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = _stateBeforeMinimize;
        Topmost = true;
        ApplyTopmost();
        Activate();
        Focus();
    }

    private WindowState _stateBeforeMinimize = WindowState.Normal;

    private void ToggleFullscreen()
    {
        var chrome = WindowChrome.GetWindowChrome(this);
        if (!_fullscreen)
        {
            Usage.Count("fullscreen");
            _fullscreen = true;
            if (_pip) ExitPip();
            SuspendLibrary();
            _stateBeforeFullscreen = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState;
            _fullscreenRestore = default;
            chrome.ResizeBorderThickness = new Thickness(0);
            chrome.CaptionHeight = 0;
            if (FullscreenScreen() is { } screen && Screens.ScreenFromWindow(this) is { } now && !screen.Bounds.Equals(now.Bounds))
            {
                _fullscreenRestore = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                WindowState = WindowState.Normal;
                Position = new PixelPoint(screen.Bounds.X + 40, screen.Bounds.Y + 40);
            }
            WindowState = WindowState.FullScreen;
            PlaceVideo();
            PlacePanelHost();
            UpdateMiniCard();
            ShowFullscreenChrome();
        }
        else
        {
            _fullscreen = false;
            _uiHidden = false;
            _idleTimer.Stop();
            chrome.ResizeBorderThickness = new Thickness(6);
            chrome.CaptionHeight = 46;
            WindowState = _stateBeforeFullscreen == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            // The window manager puts the window back where it was. Asking for a place and a size before it has, GNOME took the
            // still screen-sized window for a fullscreen one again. Only a window that was sent to another screen is fetched back.
            if (_stateBeforeFullscreen != WindowState.Maximized && _fullscreenRestore.Width > 0) DispatcherTimer.RunOnce(() =>
            {
                if (_fullscreen || WindowState != WindowState.Normal) return;
                Left = _fullscreenRestore.Left;
                Top = _fullscreenRestore.Top;
                Width = _fullscreenRestore.Width;
                Height = _fullscreenRestore.Height;
            }, TimeSpan.FromMilliseconds(400));
            Cursor = null;
            PlaceVideo();
            ResumeLibrary();
        }
        UpdateWindowFrame();
    }

    /// <summary>The screen "Open fullscreen on" picks; null keeps the window's own.</summary>
    private Screen? FullscreenScreen()
    {
        var choice = G.Get("interface.fullscreenscreen");
        bool primary = choice.StartsWith("Primary", StringComparison.Ordinal);
        if (!primary && !choice.StartsWith("Secondary", StringComparison.Ordinal)) return null;
        return Screens.All.FirstOrDefault(s => s.IsPrimary == primary);
    }

    private void UpdateWindowFrame()
    {
        if (WindowState is not WindowState.Minimized and not WindowState.FullScreen) _stateBeforeMinimize = WindowState;
        // The window manager can enter and leave fullscreen on its own (a shortcut, macOS's green button): follow it.
        if (_fullscreen && WindowState is WindowState.Normal or WindowState.Maximized) Dispatcher.Post(() =>
        {
            if (_fullscreen && WindowState is WindowState.Normal or WindowState.Maximized) ToggleFullscreen();
        });
        // Not at once: on the way out it can still report the old state.
        else if (!_fullscreen && WindowState == WindowState.FullScreen) DispatcherTimer.RunOnce(() =>
        {
            if (!_fullscreen && WindowState == WindowState.FullScreen) ToggleFullscreen();
        }, TimeSpan.FromMilliseconds(600));
        UpdateMaximizedInset();
    }

    private void UpdateMaximizedInset() { }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (_settings.WindowMaximized && _settings.General.Bool("interface.remember")) WindowState = WindowState.Maximized;
        Dispatcher.Post(() => _mediaControls = MediaControls.TryCreate(this, _player), DispatcherPriority.ApplicationIdle);
        if (!SystemFeatures.FFmpeg) _player.CurrentChanged += TellOfMissingFFmpeg;
    }

    /// <summary>Said once, with the first song: the visualizer stays still when nothing can read the sound.</summary>
    private void TellOfMissingFFmpeg(object? sender, string? path)
    {
        if (path == null || !MediaFormats.IsAudio(path)) return;
        _player.CurrentChanged -= TellOfMissingFFmpeg;
        Dispatcher.Post(() => ShowOsd("No visualizer or waveform: FFmpeg 7 isn't installed"));
    }
    private MediaControls? _mediaControls;

    /// <summary>A press on the caption (the top bar's empty space) is a click away from an open panel or Settings too.</summary>
    protected override bool OnCaptionPressed()
    {
        if (_settingsWindow is { IsVisible: true } settings) Dispatcher.Post(settings.Close);
        else if (_panel != PanelKind.None) ClosePanel();
        return true;
    }

    private (int Left, int Top, int Right, int Bottom)? WorkPixels() =>
        Screens.ScreenFromWindow(this) is { } s ? (s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Right, s.WorkingArea.Bottom) : null;

    private static void ClearJumpList() { }

    /// <summary>The sideways wheel, and the handlers XAML can't name here.</summary>
    private void InitSideWheel()
    {
        CurrentTimeEditor.PreviewKeyDown += CurrentTimeEditor_PreviewKeyDown;
        CurrentTimeEditor.LostKeyboardFocus += CurrentTimeEditor_LostKeyboardFocus;
        Video.AddHandler(Avalonia.Input.InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            if (Math.Abs(e.Delta.X) <= Math.Abs(e.Delta.Y)) return;
            WheelAction(G.Get("controls.hwheel"), -Math.Sign(e.Delta.X));
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private static string RendererText() => "Avalonia " + typeof(Avalonia.Application).Assembly.GetName().Version?.ToString(3)
        + (Warmup.SoftwareRendering() ? " · software composition (forced in settings)" : "") + " · libVLC from " + LibVlcLoader.From;

    /// <summary>Share of all cores this process used since the previous sample.</summary>
    private void SampleCpu()
    {
        long busy = Environment.CpuUsage.TotalTime.Ticks, wall = Stopwatch.GetTimestamp();
        if (_cpuLastWall > 0 && wall > _cpuLastWall)
            _cpu = Math.Clamp((busy - _cpuLastTicks) / ((wall - _cpuLastWall) * 10_000_000.0 / Stopwatch.Frequency) / Environment.ProcessorCount * 100, 0, 100);
        _cpuLastTicks = busy;
        _cpuLastWall = wall;
    }

    private static long? PrivateBytes()
    {
        using var p = Process.GetCurrentProcess();
        return OperatingSystem.IsWindows() ? p.PrivateMemorySize64 : p.WorkingSet64;
    }

    private static void ShowInExplorer(string path)
    {
        if (File.Exists(path)) SystemFeatures.Reveal(path);
        else if (Directory.Exists(path)) SystemFeatures.Open(path);
    }

    // ---------------------------------------------------------------- the channel list

    private ListBox TvRows(List<TvChannel> shown)
    {
        var list = new ListBox
        {
            ItemsSource = shown, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TvChannel>((_, _) => new TvRow(), true),
            Theme = ((Style)FindResource("BareList")).ToTheme(),
            ItemContainerTheme = ((Style)FindResource("BareListItem")).ToTheme(),
        };
        return list;
    }

    private void RefreshTvRows()
    {
        if (_tvList == null) return;
        foreach (var row in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_tvList).OfType<TvRow>().ToList())
            row.Content = row.DataContext is TvChannel c ? TvRow.Build?.Invoke(c) : null;
    }

    // ---------------------------------------------------------------- not on these systems (SystemFeatures)

    private void InitTray() { }
    private void ApplyTray() { }
    private void NotifyTrack(string? path) { }

    private void TakeScreenshot() { }
    private void ToggleScreenRecord() { }
    private void FinishScreenRecording() { }
    private void OpenCaptureDevice() { }
    private void AddScreenItems(System.Windows.Controls.ContextMenu menu) { }
    public static List<string> ScreenChoices() => [];

    private bool _nativeClosing;
    private void InitNativeVideo() { }
    private void SyncVideoRoute() { }
    private void DisposeNativeVideo() { }
}
