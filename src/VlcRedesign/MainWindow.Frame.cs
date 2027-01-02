using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// What the window asks of Windows itself: coming to the front, covering a screen, the frame and the snap layouts
/// of the maximise button, the sideways wheel and this process's own numbers.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// The first window of a launch comes up in front. Showing it only activated it within the app, and the right to
    /// take the foreground that Explorer gives a launch had lapsed by then, so it opened behind the window it was
    /// started from (measured 2026-12-08). Program.Main claims that right as the launch starts; it is used here only
    /// while the window the launch started from is still in front, so a user who moved on to another app keeps it.
    /// Test runs (their own settings folder) stay in the background unless VLC_REDESIGN_FOREGROUND=1, so they never
    /// take the keyboard from whoever is at the machine.
    /// </summary>
    public void TakeForeground()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (BackgroundRun) return;
        var front = GetForegroundWindow();
        GetWindowThreadProcessId(front, out uint owner);
        if (owner == (uint)Environment.ProcessId) return;
        if (front != Program.LaunchForeground && front != IntPtr.Zero)
        {
            Diagnostics.Mark("take foreground: left alone (the user moved to another window)");
            return;
        }
        bool taken = SetForegroundWindow(_hwnd);
        Diagnostics.Mark($"take foreground: {(taken ? "taken" : "refused")}");
    }

    /// <summary>
    /// Another launch (a file opened from Explorer) brings the window into view: out of the tray, out of the taskbar
    /// (back to maximized if it was), and in front. The launch hands over its right to take the foreground first
    /// (<see cref="Program"/>); without it Windows leaves the window behind and flashes its taskbar button.
    /// </summary>
    public void BringToFront()
    {
        if (!IsVisible) Show();
        // SW_RESTORE returns a minimized window to the state it had before, maximized included.
        if (WindowState == WindowState.Minimized && _hwnd != IntPtr.Zero) ShowWindow(_hwnd, 9);
        else if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Topmost = true;
        ApplyTopmost();
        bool front = Activate();
        Focus();
        Diagnostics.Note($"bring to front: activated={front} state={WindowState}");
    }

    private void ToggleFullscreen()
    {
        var chrome = WindowChrome.GetWindowChrome(this);
        if (!_fullscreen)
        {
            Usage.Count("fullscreen");
            _fullscreen = true;
            if (_pip) ExitPip();
            SuspendLibrary();
            _stateBeforeFullscreen = WindowState;
            _fullscreenRestore = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            chrome.ResizeBorderThickness = new Thickness(0);
            chrome.CaptionHeight = 0;
            // A maximised window is kept inside the work area (so the taskbar shows) and padded by an invisible resize
            // frame. A normal window with no resize frame can cover the whole monitor exactly, taskbar included.
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.NoResize;
            if (FullscreenMonitor() is { } mon)
            {
                var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
                Left = mon.rcMonitor.Left / dpi.M11;
                Top = mon.rcMonitor.Top / dpi.M22;
                Width = (mon.rcMonitor.Right - mon.rcMonitor.Left) / dpi.M11;
                Height = (mon.rcMonitor.Bottom - mon.rcMonitor.Top) / dpi.M22;
                // Another screen may have another scale: place it in pixels once Windows has moved it there.
                CoverMonitor(mon);
            }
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
            ResizeMode = ResizeMode.CanResize;
            WindowState = WindowState.Normal;
            if (!_fullscreenRestore.IsEmpty)
            {
                Left = _fullscreenRestore.Left;
                Top = _fullscreenRestore.Top;
                Width = _fullscreenRestore.Width;
                Height = _fullscreenRestore.Height;
            }
            if (_stateBeforeFullscreen == WindowState.Maximized) WindowState = WindowState.Maximized;
            Cursor = null;
            PlaceVideo();
            ResumeLibrary();
        }
        UpdateWindowFrame();
    }

    private void UpdateWindowFrame()
    {
        if (_hwnd == IntPtr.Zero) return;
        // Square corners when maximised or fullscreen (both fill their edge), Windows 11 rounded corners otherwise.
        Native.SetAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE,
            _fullscreen || WindowState == WindowState.Maximized ? Native.DWMWCP_DONOTROUND : Native.DWMWCP_ROUND);
        UpdateMaximizedInset();
    }

    /// <summary>
    /// Windows places a maximised window its resize frame (8px at 100%) past every edge of the work area, and with
    /// WindowChrome that frame is client area: the top bar lost 8 of its 46px off-screen and the controls 8 of their
    /// 54px under the taskbar, so the bars looked unevenly padded. Inset the layout by exactly the overhang.
    /// </summary>
    private void UpdateMaximizedInset()
    {
        var inset = new Thickness();
        if (_hwnd != IntPtr.Zero && !_fullscreen && WindowState == WindowState.Maximized
            && GetWindowRect(_hwnd, out var r) && Native.MonitorFor(_hwnd) is { } mon)
        {
            var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
            var work = mon.rcWork;
            inset = new Thickness(Math.Max(0, work.Left - r.Left) * dpi.M11, Math.Max(0, work.Top - r.Top) * dpi.M22,
                Math.Max(0, r.Right - work.Right) * dpi.M11, Math.Max(0, r.Bottom - work.Bottom) * dpi.M22);
        }
        if (Root.Margin != inset) Root.Margin = inset;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.SetAttribute(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, Tone.Light ? 0 : 1);
        Native.SetAttribute(_hwnd, Native.DWMWA_BORDER_COLOR, Tone.Light ? 0x00C8C8C8 : 0x001B1B1B);
        UpdateWindowFrame();
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        if (_settings.WindowMaximized && _settings.General.Bool("interface.remember")) WindowState = WindowState.Maximized;
        // After the first paint: the WinRT projection it loads is not needed to show the window.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _mediaControls = MediaControls.TryCreate(_hwnd, _player, Dispatcher));
    }
    private MediaControls? _mediaControls;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_GETMINMAXINFO:
                // Maximise to the work area rather than past the screen edge.
                if (Native.MonitorFor(hwnd) is { } mon)
                {
                    var mmi = Marshal.PtrToStructure<Native.MINMAXINFO>(lParam);
                    var area = mon.rcWork;
                    mmi.ptMaxPosition.X = area.Left - mon.rcMonitor.Left;
                    mmi.ptMaxPosition.Y = area.Top - mon.rcMonitor.Top;
                    mmi.ptMaxSize.X = area.Right - area.Left;
                    mmi.ptMaxSize.Y = area.Bottom - area.Top;
                    Marshal.StructureToPtr(mmi, lParam, false);
                }
                break;

            case Native.WM_NCHITTEST:
                // Report the maximise button as HTMAXBUTTON so Windows 11 shows Snap Layouts on hover.
                if (!_fullscreen && IsOverMaximizeButton(lParam))
                {
                    SetMaxButtonHot(true);
                    handled = true;
                    return Native.HTMAXBUTTON;
                }
                SetMaxButtonHot(false);
                break;

            case Native.WM_NCMOUSELEAVE:
                SetMaxButtonHot(false);
                break;

            case Native.WM_NCLBUTTONDOWN when wParam == Native.HTMAXBUTTON:
                handled = true;
                break;

            case Native.WM_NCLBUTTONDOWN:
                // A press on the caption (the top bar's empty space) is a click away from an open panel or Settings too.
                if (_settingsWindow is { IsVisible: true } settings) Dispatcher.BeginInvoke(settings.Close);
                else if (_panel != PanelKind.None) ClosePanel();
                break;

            case Native.WM_NCLBUTTONUP when wParam == Native.HTMAXBUTTON:
                handled = true;
                ToggleMaximize();
                break;
        }
        return IntPtr.Zero;
    }

    private bool IsOverMaximizeButton(IntPtr lParam)
    {
        if (!MaximizeButton.IsVisible) return false;
        int x = unchecked((short)(long)lParam), y = unchecked((short)((long)lParam >> 16));
        try
        {
            var p = MaximizeButton.PointFromScreen(new Point(x, y));
            return p.X >= 0 && p.Y >= 0 && p.X < MaximizeButton.ActualWidth && p.Y < MaximizeButton.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void SetMaxButtonHot(bool hot)
    {
        if (_maxButtonHot == hot) return;
        _maxButtonHot = hot;
        if (hot) MaximizeButton.Background = (System.Windows.Media.Brush)FindResource("Brush.Hover");
        else MaximizeButton.ClearValue(BackgroundProperty);
    }

    /// <summary>The monitor "Open fullscreen on" picks; the window's own when that screen is missing.</summary>
    private Native.MONITORINFO? FullscreenMonitor()
    {
        var current = Native.MonitorFor(_hwnd);
        var choice = G.Get("interface.fullscreenscreen");
        if (!choice.StartsWith("Primary", StringComparison.Ordinal) && !choice.StartsWith("Secondary", StringComparison.Ordinal))
            return current;
        bool primary = choice.StartsWith("Primary", StringComparison.Ordinal);
        var all = Monitors();
        var pick = all.FirstOrDefault(m => (m.dwFlags & 1) != 0 == primary);
        // "Secondary" on a single screen, or the primary not found: stay where the window is.
        return pick.cbSize != 0 ? pick : current;
    }

    /// <summary>Another screen may use another scale: once Windows has moved the window there, size it in pixels.</summary>
    private void CoverMonitor(Native.MONITORINFO mon)
    {
        var r = mon.rcMonitor;
        if (Native.MonitorFor(_hwnd) is { } now && now.rcMonitor.Equals(r)) return;
        void Place()
        {
            if (!_fullscreen) return;
            SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        Place();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
    }

    private static List<Native.MONITORINFO> Monitors()
    {
        var list = new List<Native.MONITORINFO>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (Native.GetMonitorInfo(monitor, ref info)) list.Add(info);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>The part of the window's screen that windows may cover, in pixels.</summary>
    private (int Left, int Top, int Right, int Bottom)? WorkPixels() =>
        Native.MonitorFor(_hwnd) is { } mon ? (mon.rcWork.Left, mon.rcWork.Top, mon.rcWork.Right, mon.rcWork.Bottom) : null;

    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    /// <summary>Clears Windows' recent list for the app (the jump list) too.</summary>
    private static void ClearJumpList()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("86c14003-4d6b-4ef3-a7b4-0506663b2e68"));
            if (type == null || Activator.CreateInstance(type) is not IApplicationDestinations dest) return;
            dest.RemoveAllDestinations();
            Marshal.ReleaseComObject(dest);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { }
    }

    [ComImport, Guid("12337d35-94c6-48a0-bce7-6a9c69d4d600"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDestinations
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void RemoveDestination([MarshalAs(UnmanagedType.IUnknown)] object item);
        void RemoveAllDestinations();
    }

    private void InitSideWheel() => SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(PrefsWndProc);

    private const int WM_MOUSEHWHEEL = 0x020E;

    private IntPtr PrefsWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEHWHEEL && Video.IsMouseOver)
        {
            int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            WheelAction(G.Get("controls.hwheel"), Math.Sign(delta));
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static string RendererText()
    {
        int tier = RenderCapability.Tier >> 16;
        bool forcedSoftware = RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly;
        string mode = forcedSoftware ? "software (forced in settings)" : tier switch { 2 => "hardware", 1 => "partly hardware", _ => "software" };
        return $"WPF {mode} composition · render tier {tier}";
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSet, WorkingSet, QuotaPeakPagedPool, QuotaPagedPool, QuotaPeakNonPagedPool, QuotaNonPagedPool, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref ProcessMemoryCounters counters, uint size);

    /// <summary>Share of all cores this process used since the previous sample (Process.* would snapshot every process).</summary>
    private void SampleCpu()
    {
        if (!GetProcessTimes(GetCurrentProcess(), out _, out _, out long kernel, out long user)) { _cpu = double.NaN; return; }
        long busy = kernel + user, wall = Stopwatch.GetTimestamp();
        if (_cpuLastWall > 0 && wall > _cpuLastWall)
        {
            double wall100ns = (wall - _cpuLastWall) * 10_000_000.0 / Stopwatch.Frequency;
            _cpu = Math.Clamp((busy - _cpuLastTicks) / wall100ns / Environment.ProcessorCount * 100, 0, 100);
        }
        _cpuLastTicks = busy;
        _cpuLastWall = wall;
    }

    private static long? PrivateBytes()
    {
        var pmc = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
        return GetProcessMemoryInfo(GetCurrentProcess(), ref pmc, pmc.Size) ? (long)pmc.PrivateUsage : null;
    }

    private static void ShowInExplorer(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- the channel list

    /// <summary>The list of channels: rows are made as they scroll into view.</summary>
    private ListBox TvRows(List<TvChannel> shown)
    {
        var list = new ListBox
        {
            ItemsSource = shown, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false,
            ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(TvRow)) },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        list.Resources.Add(typeof(ScrollViewer), new Style(typeof(ScrollViewer), (Style)FindResource("PanelScroll")));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
        // The rows draw themselves; the list's own selection and hover colours stay out of it.
        var plain = new Style(typeof(ListBoxItem));
        var bare = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        plain.Setters.Add(new Setter(TemplateProperty, bare));
        plain.Setters.Add(new Setter(FocusableProperty, false));
        list.ItemContainerStyle = plain;
        return list;
    }

    /// <summary>Draws the rows again: another channel plays, or a programme ended.</summary>
    private void RefreshTvRows() => _tvList?.Items.Refresh();
}
