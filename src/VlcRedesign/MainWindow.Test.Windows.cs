using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>The test script commands that go through Windows: real pointer and key input, screen pixels, the tray and recordings.</summary>
public partial class MainWindow
{
    private async Task<bool> RunSystemCommand(string cmd, string arg)
    {
        switch (cmd)
        {
            case "nativecheck":
                CheckNativeWindow();
                break;
            case "nativeshot":
            {
                // nativeshot NAME: what libVLC's window shows, also when other windows cover it.
                var image = CaptureNativeVideo();
                if (image != null && Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") is { Length: > 0 } dir)
                {
                    var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                    using var to = System.IO.File.Create(System.IO.Path.Combine(dir, $"native-{arg}.png"));
                    png.Save(to);
                }
                Diagnostics.Note($"nativeshot {arg}: {(image == null ? "nothing" : $"{image.PixelWidth}x{image.PixelHeight}")}");
                break;
            }
            case "screencorner":
            {
                // The bottom-right of the primary screen, where notifications appear.
                int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
                ScreenArea(this, IntPtr.Zero, new NativeRect { Left = sw - 760, Top = sh - 420, Right = sw, Bottom = sh }, arg);
                break;
            }
            case "window":
            {
                AuditNativeWindow(arg);
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                Diagnostics.Note($"window {arg}: foreground={GetForegroundWindow() == new System.Windows.Interop.WindowInteropHelper(this).Handle} active={IsActive} state={WindowState} " +
                    FormattableString.Invariant($"cpuMs={self.TotalProcessorTime.TotalMilliseconds:0} tick={Environment.TickCount64}"));
                Diagnostics.Note("counts " + CountsText());
                Diagnostics.Trace?.Window(arg.Equals("start", StringComparison.OrdinalIgnoreCase));
                break;
            }
            case "handles":
                Diagnostics.Note($"handles {arg}: " + string.Join(" ", HandleCensus.Count().Select(kv => $"{kv.Key}={kv.Value}")));
                break;
            case "dispprobe":
            {
                // dispprobe NAME: how long the dispatcher takes to run work at each priority, and a 100 ms delay.
                var proc = System.Diagnostics.Process.GetCurrentProcess();
                var cpu0 = proc.TotalProcessorTime;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var queued = new TaskCompletionSource<double>();
                ThreadPool.QueueUserWorkItem(_ => queued.SetResult(sw.Elapsed.TotalMilliseconds));
                double poolMs = await queued.Task;
                // A timer on its own (no UI thread involved), then a post from another thread to the UI thread.
                var (timer, post) = await Task.Run(async () =>
                {
                    var w = System.Diagnostics.Stopwatch.StartNew();
                    await Task.Delay(100).ConfigureAwait(false);
                    double t = w.Elapsed.TotalMilliseconds;
                    w.Restart();
                    var ui = new TaskCompletionSource<double>();
                    Dispatcher.BeginInvoke(() => ui.SetResult(w.Elapsed.TotalMilliseconds));
                    return (t, await ui.Task.ConfigureAwait(false));
                });
                sw.Restart();
                // While the delay is pending: what the input queue says (Normal priority still runs).
                var queueStates = new Dictionary<string, int>();
                var delayTask = Task.Delay(100);
                var watch = Task.Run(async () =>
                {
                    var pt = typeof(Dispatcher).GetField("_postedProcessingType", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    while (!delayTask.IsCompleted || sw.ElapsedMilliseconds < 100)
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            string k = $"qs={GetQueueStatus(0x1CFF):X} pp={pt?.GetValue(Dispatcher)}";
                            queueStates[k] = queueStates.GetValueOrDefault(k) + 1;
                        }, DispatcherPriority.Normal);
                        await Task.Delay(40);
                        if (sw.ElapsedMilliseconds > 8000) break;
                    }
                });
                await delayTask;
                double delay = sw.Elapsed.TotalMilliseconds;
                await watch;
                proc.Refresh();
                var probe = new List<string> { "queue[" + string.Join(",", queueStates.Select(kv => kv.Key + "x" + kv.Value)) + "]", $"pool={poolMs:0} timer100={timer:0} post={post:0} delay100={delay:0} threads={ThreadPool.ThreadCount} pending={ThreadPool.PendingWorkItemCount} cpu={(proc.TotalProcessorTime - cpu0).TotalMilliseconds / Math.Max(1, sw.Elapsed.TotalMilliseconds) * 100:0}%" };
                foreach (var pr in new[] { DispatcherPriority.Normal, DispatcherPriority.Render, DispatcherPriority.Input, DispatcherPriority.Background, DispatcherPriority.ApplicationIdle })
                {
                    sw.Restart();
                    await Dispatcher.InvokeAsync(() => { }, pr);
                    probe.Add($"{pr}={sw.Elapsed.TotalMilliseconds:0}");
                }
                // What the dispatcher is asked to run over 300 ms, by priority and method.
                var posted = new Dictionary<string, int>();
                var field = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var argsField = typeof(DispatcherOperation).GetField("_args", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var tickField = typeof(DispatcherTimer).GetField("Tick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                DispatcherHookEventHandler hook = (_, e) =>
                {
                    string key = e.Operation.Priority + ":" + ((field?.GetValue(e.Operation) as Delegate)?.Method is { } m ? m.DeclaringType?.Name + "." + m.Name : "?");
                    // A timer re-arming: name it by its Tick handler.
                    if (argsField?.GetValue(e.Operation) is DispatcherTimer dt)
                        key += "(" + dt.Interval.TotalMilliseconds + "ms " + string.Join("+", ((tickField?.GetValue(dt) as Delegate)?.GetInvocationList() ?? []).Select(h => h.Method.DeclaringType?.Name + "." + h.Method.Name)) + ")";
                    lock (posted) posted[key] = posted.GetValueOrDefault(key) + 1;
                };
                Dispatcher.Hooks.OperationPosted += hook;
                await Task.Run(() => Thread.Sleep(300));
                Dispatcher.Hooks.OperationPosted -= hook;
                lock (posted) probe.Add("posted[" + string.Join(", ", posted.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key}={kv.Value}")) + "]");
                Diagnostics.Note($"dispprobe {arg}: " + string.Join(" ", probe));
                break;
            }
            case "sleepkey":
            {
                // Focus "Hide countdown" and press Enter or Space through the real input routing (window preview first).
                _sleepHideButton.Focus();
                var key = arg == "space" ? Key.Space : Key.Enter;
                var source = PresentationSource.FromVisual(_sleepHideButton)!;
                foreach (var ev in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
                    InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = ev });
                Diagnostics.Note($"sleepkey {arg}: " + SleepStateText());
                break;
            }
            case "statskey":
            {
                _statsCopy.Focus();
                var source = PresentationSource.FromVisual(_statsCopy)!;
                foreach (var ev in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
                    InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = ev });
                Diagnostics.Note($"statskey focused={_statsCopy.IsKeyboardFocused} copies={_statsCopies} state={_player.State}");
                break;
            }
            case "realclick":
                // realclick dropdown N | realclick speed: a real mouse click (SendInput) on that control, cursor put back after.
                await RealClick(arg);
                break;
            case "realhover":
                // realhover infodot N: rests the real pointer on Settings' Nth info dot and notes the tooltip that opens.
                await RealHoverInfo(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "realkey":
                // realkey GESTURE: real key presses (SendInput), only while one of this process's windows is in front.
                await RealKey(arg);
                break;
            case "screenshot":
            {
                // screenshot [N|all]: a picture of screen N, of all screens, or of the one chosen in Settings.
                var all = ScreenCapture.Screens();
                IReadOnlyList<ScreenInfo>? which = arg == "all" ? all : int.TryParse(arg, out var n) ? all.Where(s => s.Number == n).ToList() : null;
                var file = await ScreenshotAsync(which);
                Diagnostics.Note($"screenshot {arg}: {(file == null ? "none" : $"{new FileInfo(file).Length} bytes")}");
                break;
            }
            case "screenrecord":
            {
                // screenrecord N|all|default, screenrecord area X,Y,W,H, screenrecord window TITLE-PART to start (the
                // windows of the countdown are listed a second in); screenrecord stop to end it (waits for the file).
                if (arg == "stop") { await StopScreenRecording(); break; }
                var all = ScreenCapture.Screens();
                Task start;
                if (arg.StartsWith("area ", StringComparison.Ordinal))
                {
                    var v = arg[5..].Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                    start = StartScreenRecording(null, new Int32Rect(v[0], v[1], v[2], v[3]));
                }
                else if (arg.StartsWith("window ", StringComparison.Ordinal))
                {
                    var part = arg[7..];
                    var w = ScreenCapture.Windows(new System.Windows.Interop.WindowInteropHelper(this).Handle)
                        .FirstOrDefault(x => x.Title.Contains(part, StringComparison.OrdinalIgnoreCase));
                    Diagnostics.Note($"screenrecord window '{part}': {(w == null ? "not found" : $"{w.Title} at {w.Bounds.X},{w.Bounds.Y} {w.Bounds.Width}x{w.Bounds.Height}")}");
                    if (w == null) break;
                    start = StartScreenRecording(null, window: w);
                }
                else
                {
                    IReadOnlyList<ScreenInfo>? which = arg == "all" ? all : int.TryParse(arg, out var n) ? all.Where(s => s.Number == n).ToList() : null;
                    start = StartScreenRecording(which);
                }
                await Task.Delay(1100);
                if (_recBar is { } counting) Diagnostics.Note("screenrecord windows: " + BarWindows(counting));
                await start;
                Diagnostics.Note($"screenrecord {arg}: recording={_screenRec != null} pill={_livePill.Visibility} bar={_recBar != null} "
                    + $"panels={_recBar?.PanelCount} size={_screenRec?.Width}x{_screenRec?.Height} audio={_screenRec?.AudioSources} notice={_recNotice?.Notice}");
                break;
            }
            case "screenpause":
                // screenpause: Pause / Resume as the bar's button does it.
                _recBar?.PressPause();
                await Task.Delay(400);
                Diagnostics.Note($"screenpause: paused={_screenRec?.Paused} elapsed={_screenRec?.Elapsed.TotalSeconds:0.00}s tray={_tray?.ToolTip}");
                break;
            case "barshrink":
                // barshrink on|off: the bars become dots, or come back.
                _recBar?.SetShrunk(arg != "off");
                await Task.Delay(500);
                Diagnostics.Note($"barshrink {arg}: shrunk={_recBar?.Shrunk} " + (_recBar is { } shrunkBar ? BarWindows(shrunkBar) : ""));
                break;
            case "barwindows":
                Diagnostics.Note("barwindows: " + ((_recBar ?? _recNotice) is { } shown ? BarWindows(shown) : "none") + $" notice={_recNotice?.Notice}");
                break;
            case "barcheck":
                await RecordingBarCheck(arg);
                break;
            case "barstop":
                _recBar?.PressStop();
                await Task.Delay(1500);
                Diagnostics.Note($"barstop: recording={_screenRec != null} bar={_recBar != null} notice={_recNotice?.Notice}");
                break;
            case "barnotice":
            {
                // barnotice play|copy|close|folder: presses a button of the "Saved" notice (folder only reports what it would run).
                if (_recNotice is not { } notice) { Diagnostics.Note("barnotice: no notice"); break; }
                string? clip = arg == "copy" && Clipboard.ContainsText() ? Clipboard.GetText() : null;
                var result = notice.TestPress(arg);
                await Task.Delay(1200);
                string copied = arg == "copy" && Clipboard.ContainsFileDropList() ? string.Join(",", Clipboard.GetFileDropList().Cast<string>()) : "";
                // The user's clipboard text goes back.
                if (clip != null) Clipboard.SetText(clip);
                Diagnostics.Note($"barnotice {arg}: {result} copied={copied} current={_player.Current} noticeUp={notice.Notice != null}");
                break;
            }
            case "diskfree":
                // diskfree MB|off: pretend the recordings drive has this much space free.
                _testDiskFree = arg == "off" ? null : long.Parse(arg, CultureInfo.InvariantCulture) << 20;
                Diagnostics.Note($"diskfree {arg}");
                break;
            case "areapick":
                // areapick, then areadrag X,Y,W,H|esc: the area picker as the pointer would use it.
                _ = RecordAreaAsync();
                await Task.Delay(800);
                Diagnostics.Note("areapick: " + (AreaPicker.Current?.Describe() ?? "none"));
                // areapick shot: a screenshot with the sheets on it.
                if (AreaPicker.Current != null && arg == "shot") Diagnostics.Note("areapick shot: " + await ScreenshotAsync(null));
                break;
            case "areadrag":
            {
                if (AreaPicker.Current is not { } picker) { Diagnostics.Note("areadrag: no picker"); break; }
                Int32Rect? drag = arg == "esc" ? null : arg.Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray() is var d
                    ? new Int32Rect(d[0], d[1], d[2], d[3]) : null;
                Diagnostics.Note($"areadrag {arg}: {picker.TestDrag(drag)} pickerOpen={AreaPicker.Current != null}");
                break;
            }
            case "capturedialogwhat":
            {
                // capturedialogwhat WHAT [INDEX]: Record tab's screen / window / area choice (and which), or Show Desktop's screen.
                var p = arg.Split(' ');
                var dlg = OwnedWindows.OfType<CaptureDialog>().FirstOrDefault();
                Diagnostics.Note("capturedialogwhat " + arg + ": " + (dlg?.TestWhat(int.Parse(p[0], CultureInfo.InvariantCulture),
                    p.Length > 1 ? int.Parse(p[1], CultureInfo.InvariantCulture) : -1) ?? "no dialog"));
                await Task.Delay(300);
                if (dlg != null) Diagnostics.Note("capturedialogwhat texts: " + string.Join(" / ", Texts(dlg)));
                break;
            }
            case "capturedialog":
                // capturedialog MODE (0 camera, 1 desktop, 2 record): opens Open Capture Device on that tab.
                _ = Dispatcher.BeginInvoke(() => OpenCaptureDevice(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)));
                await Task.Delay(700);
                Diagnostics.Note("capturedialog " + arg + ": " + string.Join("; ", OwnedWindows.OfType<CaptureDialog>()
                    .Select(w => string.Join(" / ", Texts(w)))));
                break;
            case "capturedialogshot":
                if (OwnedWindows.OfType<CaptureDialog>().FirstOrDefault() is { } capDlg) ScreenShot(capDlg, arg);
                break;
            case "capturedialogsave":
                // capturedialogsave [SCREENINDEX]: presses the dialog's button with that screen picked (the last index is all).
                OwnedWindows.OfType<CaptureDialog>().FirstOrDefault()?.TestSave(arg.Length > 0 ? int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture) : -1);
                await Task.Delay(300);
                Diagnostics.Note($"capturedialogsave: current={_player.Current} options={string.Join(" ", _player.Current is { } cur && _player.ItemOptions.TryGetValue(cur, out var o) ? o : [])} starting={_screenRecStarting}");
                break;
            case "otheraudio":
                Diagnostics.Note(FormattableString.Invariant(
                    $"otheraudio {arg}: peak={OtherAudio.Peak():0.000} watching={_otherAudioTimer.IsEnabled} pausedForOthers={_pausedForOthers} ignoring={_ignoreOthersUntilQuiet} state={_player.State}"));
                break;
            case "trayclick":
                // The tray icon's own message, as a left click on it sends.
                if (_tray != null) SendMessage(_tray.Handle, 0x8000 + 0x42, IntPtr.Zero, (IntPtr)0x0202);
                break;
            case "assert":
                AuditAssert(arg);
                break;
            case "auditstate":
                AuditStateNote(arg);
                break;
            case "inventory":
                AuditInventory(arg);
                break;
            case "showbutton":
                AuditShowButton(arg);
                break;
            case "focuscontrol":
                await AuditFocus(arg);
                break;
            case "clickcontrol":
                await AuditClick(arg);
                break;
            default:
                return false;
        }
        return true;
    }


    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    // Copies the window's rectangle from the screen (what is really displayed, unlike PrintWindow, which asks DWM for
    // the window's own surface), saves it as PNG next to the trace and notes how many distinct colours a 32×32 sample
    // grid found: an unpainted window gives one or two.
    private void ScreenShot(string name) => ScreenShot(this, name);

    private void ScreenShot(System.Windows.Window window, string name)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) { Diagnostics.Note($"shot {name}: no window rectangle"); return; }
        ScreenArea(window, hwnd, r, name);
    }

    private void ScreenArea(System.Windows.Window window, IntPtr hwnd, NativeRect r, string name)
    {
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, w, h);
        try
        {
            var old = SelectObject(mem, bmp);
            BitBlt(mem, 0, 0, w, h, screen, r.Left, r.Top, 0x00CC0020 /* SRCCOPY */);
            SelectObject(mem, old);
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            var pixels = new int[w * h];
            new System.Windows.Media.Imaging.FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgr32, null, 0).CopyPixels(pixels, w * 4, 0);
            var colours = new HashSet<int>();
            for (int gy = 0; gy < 32; gy++)
                for (int gx = 0; gx < 32; gx++)
                    colours.Add(pixels[(gy * h / 32) * w + gx * w / 32] & 0xFFFFFF);
            string? dir = Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE");
            if (dir is { Length: > 0 })
            {
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
                using var file = File.Create(Path.Combine(dir, $"shot-{name}.png"));
                png.Save(file);
            }
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            Diagnostics.Note($"shot {name}: {w}x{h} state={window.WindowState} dpi={dpi.PixelsPerDip * 100:0}% colours={colours.Count} foreground={GetForegroundWindow() == hwnd}");
        }
        finally
        {
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr OpenThread(int access, bool inherit, int id);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern int SuspendThread(IntPtr thread);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern int ResumeThread(IntPtr thread);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "Sleep")] private static extern void NativeSleep(int ms);

    /// <summary>
    /// Test-only stall of everything but the UI thread (libVLC's demux, decoders, audio output, the converter), so
    /// pictures and audio buffers come out late and libVLC drops them. Between suspend and resume this thread only makes
    /// pre-bound native calls: no allocation or JIT that could wait on a lock a suspended thread holds.
    /// </summary>
    private static void StallProcess(int ms)
    {
        const int SuspendResume = 0x0002;
        int me = GetCurrentThreadId();
        // Bind every stub before anything is suspended.
        ResumeThread(IntPtr.Zero);
        SuspendThread(IntPtr.Zero);
        NativeSleep(0);
        CloseHandle(IntPtr.Zero);
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var handles = new IntPtr[self.Threads.Count + 16];
        int n = 0;
        foreach (System.Diagnostics.ProcessThread t in self.Threads)
            if (t.Id != me && n < handles.Length && OpenThread(SuspendResume, false, t.Id) is var h && h != IntPtr.Zero) handles[n++] = h;
        for (int i = 0; i < n; i++) SuspendThread(handles[i]);
        NativeSleep(ms);
        for (int i = 0; i < n; i++) ResumeThread(handles[i]);
        for (int i = 0; i < n; i++) CloseHandle(handles[i]);
    }

    private async Task RealClick(string arg)
    {
        FrameworkElement? target = null;
        if (arg.StartsWith("dropdown", StringComparison.Ordinal) && _settingsWindow != null)
        {
            int n = arg.Length > 9 ? int.Parse(arg[9..], System.Globalization.CultureInfo.InvariantCulture) : 0;
            target = Descendants(_settingsWindow).OfType<FrameworkElement>()
                .Where(e => e.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "Dropdown").Skip(n).FirstOrDefault();
        }
        else if (arg == "speed" && _czButtons.TryGetValue("speed", out var sp) && sp.IsVisible) target = sp;
        else if (arg == "more" && MoreButton.IsVisible) target = MoreButton;
        Point? spot = null;
        // dialogclose: the open shortcuts editor's X; videoarea: the left third of the picture (clear of any panel);
        // caption: the empty middle of the top bar, beside the title.
        if (arg == "dialogclose" && OpenShortcutsDialog() is { } dlg)
            target = Descendants(dlg).OfType<FrameworkElement>().FirstOrDefault(e => e.IsVisible && e.ToolTip as string == "Close");
        else if (arg == "videoarea" && Video.IsVisible) { target = Video; spot = new Point(Video.ActualWidth * 0.3, Video.ActualHeight * 0.5); }
        else if (arg == "outsidedialog" && Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.Owner == this) is { } owned
            && Video.IsVisible)
        {
            // The picture just left of the open dialog (the dimmed main window behind a modal one).
            var left = owned.PointToScreen(new Point(0, 0));
            var inVideo = Video.PointFromScreen(left);
            target = Video; spot = new Point(Math.Max(20, inVideo.X - 60), Math.Clamp(inVideo.Y + 40, 20, Video.ActualHeight - 20));
        }
        else if (arg == "settingsmargin" && _settingsWindow is { IsVisible: true } sw) { target = sw; spot = new Point(10, sw.ActualHeight / 2); }
        else if (arg == "caption" && TopBar.IsVisible) { target = TopBar; spot = new Point(TopBar.ActualWidth * 0.3, TopBar.ActualHeight * 0.5); }
        if (arg.StartsWith("queuerow", StringComparison.Ordinal) && _panelScroll?.Content is FrameworkElement rows && rows.IsVisible)
        {
            // queuerow N: the middle of row N in the queue tab (rows are 43 apart, the first centred at 133 under the header).
            target = rows;
            spot = new Point(200, 133 + 43 * int.Parse(arg[9..], System.Globalization.CultureInfo.InvariantCulture) - HeaderHeight);
        }
        if (target == null) { Diagnostics.Note($"realclick {arg}: not found {OpenUiCounts()}"); return; }
        var center = target.PointToScreen(spot ?? new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        var at = new ClickPoint { X = (int)center.X, Y = (int)center.Y };
        // Only click when the pixel belongs to this process (never into another app's window).
        GetWindowThreadProcessId(WindowFromPoint(at), out uint pid);
        if (pid != (uint)Environment.ProcessId) { Diagnostics.Note($"realclick {arg}: covered by another window"); return; }
        GetCursorPos(out var saved);
        try
        {
            SetCursorPos(at.X, at.Y);
            await Task.Delay(60);
            SendButton(0x0002);
            await Task.Delay(90);
            SendButton(0x0004);
        }
        finally
        {
            await Task.Delay(40);
            SetCursorPos(saved.X, saved.Y);
        }
        await Task.Delay(450);
        Diagnostics.Note($"realclick {arg}: open={Controls.Kit.IsPopupOpen(target)} panel={_panel} shortcutsdialog={(OpenShortcutsDialog() != null ? "open" : "closed")} {OpenUiCounts()}");
    }

    private async Task RealHoverInfo(int n)
    {
        var dots = _settingsWindow == null ? [] : Descendants(_settingsWindow).OfType<FrameworkElement>()
            .Where(e => e.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "InfoDot").ToList();
        int withTip = dots.Count(d => d.ToolTip is string { Length: > 0 });
        if (n >= dots.Count) { Diagnostics.Note($"realhover {n}: not found (dots={dots.Count})"); return; }
        var dot = dots[n];
        dot.BringIntoView();
        await Task.Delay(300);
        var c = dot.PointToScreen(new Point(dot.ActualWidth / 2, dot.ActualHeight / 2));
        var at = new ClickPoint { X = (int)c.X, Y = (int)c.Y };
        GetWindowThreadProcessId(WindowFromPoint(at), out uint pid);
        if (pid != (uint)Environment.ProcessId) { Diagnostics.Note($"realhover {n}: covered by another window"); return; }
        GetCursorPos(out var saved);
        bool open;
        try
        {
            SetCursorPos(at.X - 30, at.Y);
            await Task.Delay(80);
            SetCursorPos(at.X, at.Y);
            await Task.Delay(700);
            open = PresentationSource.CurrentSources.OfType<HwndSource>().Any(s => IsWindowVisible(s.Handle)
                && s.RootVisual is FrameworkElement { IsVisible: true } r && Descendants(r).OfType<System.Windows.Controls.ToolTip>().Any(t => t.IsOpen));
        }
        finally { SetCursorPos(saved.X, saved.Y); }
        await Task.Delay(200);
        Diagnostics.Note($"realhover {n}: dots={dots.Count} withTip={withTip} tooltipOpen={open} label=\"{System.Windows.Automation.AutomationProperties.GetHelpText(dot)}\"");
    }

    /// <summary>"popups=N dialogs=M": light-dismiss popups and menus showing, and dialogs (any window but this one,
    /// the video overlay and Settings) open.</summary>
    private string OpenUiCounts()
    {
        // Each showing popup is named by what it holds (ToolTip, ContextMenu, Border …) so a stray one can be told apart.
        var popups = PresentationSource.CurrentSources.OfType<HwndSource>()
            .Where(s => s.RootVisual?.GetType().Name == "PopupRoot" && IsWindowVisible(s.Handle) && s.RootVisual is FrameworkElement { IsVisible: true })
            .Select(s => Descendants(s.RootVisual).OfType<FrameworkElement>()
                .FirstOrDefault(e => e is System.Windows.Controls.Control || e.Name.Length > 0 || e is System.Windows.Controls.TextBlock) is { } c
                ? c.GetType().Name + (c is System.Windows.Controls.TextBlock t ? ":" + t.Text : c.Name.Length > 0 ? ":" + c.Name : "") : "?")
            .ToList();
        int dialogs = Application.Current.Windows.OfType<Window>()
            .Count(w => w.IsVisible && w != this && w != _videoOverlay && w != _settingsWindow);
        return $"popups={popups.Count}{(popups.Count > 0 ? "[" + string.Join(",", popups) + "]" : "")} dialogs={dialogs} settings={(_settingsWindow is { IsVisible: true } ? "open" : "closed")}";
    }

    private async Task RealKey(string arg)
    {
        // Keys only go out while this app is in front and focus is still where focuscontrol put it, so a stray key
        // can never reach another app or the main window. Another app taking the foreground briefly is waited out.
        uint pid = 0;
        for (int i = 0; i < 15; i++)
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            if (pid == (uint)Environment.ProcessId) break;
            await Task.Delay(200);
        }
        if (pid != (uint)Environment.ProcessId)
        {
            string other;
            try { other = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { other = "pid " + pid; }
            throw new InvalidDataException($"realkey {arg}: {other} stayed in front, key not sent");
        }
        var focused = Keyboard.FocusedElement as DependencyObject;
        string focusName = focused is FrameworkElement fe ? $"{fe.GetType().Name}:{System.Windows.Automation.AutomationProperties.GetName(fe)}" : focused?.GetType().Name ?? "none";
        if (_auditKeyTarget is { } want && !(focused != null && (ReferenceEquals(focused, want) || want.IsAncestorOf(focused))))
            throw new InvalidDataException($"realkey {arg}: keyboard focus moved off {System.Windows.Automation.AutomationProperties.GetName(want)} to {focusName}, key not sent");
        Diagnostics.Note($"realkey {arg}: focus={focusName}");
        var (mods, key) = ParseGesture(arg);
        var vks = new List<ushort>();
        if (mods.HasFlag(ModifierKeys.Control)) vks.Add(0x11);
        if (mods.HasFlag(ModifierKeys.Shift)) vks.Add(0x10);
        if (mods.HasFlag(ModifierKeys.Alt)) vks.Add(0x12);
        vks.Add((ushort)KeyInterop.VirtualKeyFromKey(key));
        try
        {
            foreach (var vk in vks) { SendKey(vk, 0); await Task.Delay(30); }
        }
        finally
        {
            for (int i = vks.Count - 1; i >= 0; i--) { SendKey(vks[i], 0x0002); await Task.Delay(30); }
        }
        await Task.Delay(200);
        Diagnostics.Note($"realkey {arg}: sent");
    }

    private static void SendKey(ushort vk, uint flags)
    {
        var input = new KeyInput { Type = 1, Vk = vk, Flags = flags };
        SendKeyInput(1, [input], System.Runtime.InteropServices.Marshal.SizeOf<KeyInput>());
    }

    // INPUT with the KEYBDINPUT union member (x64: 4-byte type, 4 padding, then wVk, wScan, dwFlags...).
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 40)]
    private struct KeyInput
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public uint Type;
        [System.Runtime.InteropServices.FieldOffset(8)] public ushort Vk;
        [System.Runtime.InteropServices.FieldOffset(12)] public uint Flags;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendInput")] private static extern uint SendKeyInput(uint count, KeyInput[] inputs, int size);

    private static void SendButton(uint flags)
    {
        var input = new MouseInput { Type = 0, Flags = flags };
        SendInput(1, [input], System.Runtime.InteropServices.Marshal.SizeOf<MouseInput>());
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ClickPoint { public int X, Y; }

    // INPUT with the MOUSEINPUT union member (x64 layout: 4-byte type, 4 padding, then 32 bytes of MOUSEINPUT).
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 40)]
    private struct MouseInput
    {
        [System.Runtime.InteropServices.FieldOffset(0)] public uint Type;
        [System.Runtime.InteropServices.FieldOffset(16)] public int MouseData;
        [System.Runtime.InteropServices.FieldOffset(20)] public uint Flags;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint SendInput(uint count, MouseInput[] inputs, int size);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out ClickPoint p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(ClickPoint p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private string TrayState() => $"tray={_tray?.Visible == true} trayShell={TrayInShell()}";

    /// <summary>Asks the shell where our icon is: it only answers for an icon that is really in the notification area.</summary>
    private bool TrayInShell()
    {
        if (_tray == null) return false;
        var id = new NotifyIconId { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NotifyIconId>(), hWnd = _tray.Handle, uID = 1 };
        return Shell_NotifyIconGetRect(ref id, out _) == 0;
    }

    /// <summary>
    /// barcheck NAME: is the recording bar on screen yet absent from a capture of its screen? Compares the captured pixels
    /// under the bar with the bar's own picture; saves both side by side as shot-NAME.png.
    /// </summary>
    private async Task RecordingBarCheck(string name)
    {
        if ((_recBar ?? _recNotice) is not { } bar) { Diagnostics.Note("barcheck: no bar"); return; }
        var b = bar.Bounds;
        int w = b.Width, h = b.Height;
        var own = new int[w * h];
        new System.Windows.Media.Imaging.FormatConvertedBitmap(bar.Snapshot(), System.Windows.Media.PixelFormats.Bgr32, null, 0).CopyPixels(own, w * 4, 0);
        var shot = await ScreenCapture.CaptureAsync([bar.Screen], cursor: false);
        if (shot == null) { Diagnostics.Note("barcheck: capture failed"); return; }
        var captured = new int[w * h];
        int x = b.X - bar.Screen.Bounds.X, y = b.Y - bar.Screen.Bounds.Y;
        shot.CopyPixels(new Int32Rect(x, y, w, h), captured, w * 4, 0);
        long diff = 0;
        int barColoured = 0, ownBarColoured = 0;
        static bool BarFill(int c) => Math.Abs((c & 0xFF) - 0x14) <= 3 && Math.Abs(((c >> 8) & 0xFF) - 0x14) <= 3 && Math.Abs(((c >> 16) & 0xFF) - 0x14) <= 3;
        for (int i = 0; i < w * h; i++)
        {
            int a = own[i], c = captured[i];
            diff += Math.Abs((a & 0xFF) - (c & 0xFF)) + Math.Abs(((a >> 8) & 0xFF) - ((c >> 8) & 0xFF)) + Math.Abs(((a >> 16) & 0xFF) - ((c >> 16) & 0xFF));
            if (BarFill(c)) barColoured++;
            if (BarFill(a)) ownBarColoured++;
        }
        Diagnostics.Note(FormattableString.Invariant(
            $"barcheck {name}: visible={IsWindowVisible(bar.Handle)} excluded={bar.Excluded} rect={b.X},{b.Y} {w}x{h} screen={bar.Screen.Number} ") +
            FormattableString.Invariant($"meanDiffToBar={diff / (3.0 * w * h):0.0} barFillOwn={100.0 * ownBarColoured / (w * h):0}% barFillInCapture={100.0 * barColoured / (w * h):0}%"));
        if (Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") is not { Length: > 0 } dir) return;
        // Top: the bar as it draws itself; bottom: the same rectangle of the captured screen.
        var pair = new int[w * h * 2];
        Array.Copy(own, pair, w * h);
        Array.Copy(captured, 0, pair, w * h, w * h);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(
            System.Windows.Media.Imaging.BitmapSource.Create(w, h * 2, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, pair, w * 4)));
        using var file = File.Create(Path.Combine(dir, $"shot-{name}.png"));
        png.Save(file);
    }

    private static string BarWindows(RecordingBar bar) => string.Join(" ", bar.Windows().Select(w =>
        $"{w.Kind}@{w.Screen}:{w.Rect.X},{w.Rect.Y},{w.Rect.Width}x{w.Rect.Height}{(w.Visible ? "" : "(hidden)")}"));

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NotifyIconId { public int cbSize; public IntPtr hWnd; public uint uID; public Guid guidItem; }
    [System.Runtime.InteropServices.DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NotifyIconId id, out NativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>wheel panel|library|settings N [up]: N real wheel notches, 45 ms apart, over that list (pointer put back after).</summary>
    private async Task RealWheel(string arg)
    {
        var parts = arg.Split(' ');
        int notches = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 10;
        int delta = parts.Length > 2 && parts[2] == "up" ? 120 : -120;
        FrameworkElement? target = parts[0] switch
        {
            "panel" => _panelScroll,
            "library" => _libScroll,
            "settings" => _settingsWindow == null ? null
                : Descendants(_settingsWindow).OfType<ScrollViewer>().Where(s => s.IsVisible).OrderByDescending(s => s.ActualWidth).FirstOrDefault(),
            _ => null,
        };
        if (target is not { IsVisible: true }) { Diagnostics.Note($"wheel {arg}: not found"); return; }
        var c = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        var at = new ClickPoint { X = (int)c.X, Y = (int)c.Y };
        GetWindowThreadProcessId(WindowFromPoint(at), out uint pid);
        if (pid != (uint)Environment.ProcessId) { Diagnostics.Note($"wheel {arg}: covered by another window"); return; }
        double before = (target as ScrollViewer)?.VerticalOffset ?? 0;
        GetCursorPos(out var saved);
        try
        {
            SetCursorPos(at.X, at.Y);
            await Task.Delay(80);
            for (int i = 0; i < notches; i++)
            {
                var input = new MouseInput { Type = 0, Flags = 0x0800, MouseData = delta };
                SendInput(1, [input], System.Runtime.InteropServices.Marshal.SizeOf<MouseInput>());
                await Task.Delay(45);
            }
            await Task.Delay(400);
        }
        finally { SetCursorPos(saved.X, saved.Y); }
        Diagnostics.Note(FormattableString.Invariant(
            $"wheel {arg}: offset {before:0} -> {(target as ScrollViewer)?.VerticalOffset ?? 0:0} of {(target as ScrollViewer)?.ScrollableHeight ?? 0:0}"));
    }
}
