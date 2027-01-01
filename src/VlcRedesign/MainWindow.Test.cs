using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// VLC_REDESIGN_SCRIPT=&lt;file&gt; drives the player from a plain-text script (benchmarks and stress tests), so runs
/// set rate, filters and transport directly instead of through key presses. One command per line, run on the UI thread:
/// open PATH | wait MS | waitplaying MS | seek MS | seekfrac F | pause | play | stop | rate X | reload | next | prev |
/// setvideo k=v... (hue brightness contrast saturation gamma sharpen banding grain) | resetfilters |
/// loop N ... endloop | mark TEXT | counts | front | winstate normal|max|min | resize W H | fullscreen | pip |
/// shot NAME (the window as it is on screen, to the trace folder, with a colour count proving it painted) | window start|end (trace measurement window) | quit.
/// Settings checks: settings [PAGE] | settingsclose | settingsshot NAME | picture (notes model and Settings slider values) |
/// picturekey LABEL KEY | panel video|audio|subtitles|close | profile NAME | general KEY=VALUE | save.
/// Lifecycle checks: fault SPEC|off (swap VLC_REDESIGN_FAULT mid-run) | threads (threads, handles and memory) |
/// handles NAME (this process's handles by kernel object type).
/// Statistics checks: stats (one-line overlay state) | statsshow on|off | statscopy | statskey (Enter on the focused
/// copy button) | stall ui MS (block the UI thread) | stall process MS (suspend every other thread: decoder, audio and
/// vout stall together, so frames and audio buffers arrive late) | audiodelay MS (a sudden negative delay makes queued audio late).
/// Audio checks: audio k=v... (through the panel's own handlers: stereo eq preamp band0..band9 twopass compressor spatializer
/// widener and their parameters, volume, mute) | audiostate LABEL (what the player and libVLC report) |
/// copyfile SRC DST (keep a recording, e.g. afile's output after stop).
/// Blank lines and lines starting with # are ignored.
/// </summary>
public partial class MainWindow
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetQueueStatus(uint flags);

    private void InitTestScript()
    {
        if (Environment.GetEnvironmentVariable("VLC_REDESIGN_SCRIPT") is not { Length: > 0 } file) return;
        Loaded += async (_, _) =>
        {
            try
            {
                var lines = File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
                await RunScript(lines, 0, lines.Count);
            }
            catch (Exception ex)
            {
                Diagnostics.Note("script failed: " + ex.Message);
                Environment.ExitCode = 1;
            }
            Diagnostics.Note("script done " + CountsText());
            Close();
        };
    }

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

    // The fixtures' 16-bit frame number from the picture on screen (BGRA): bit i is block i of 16 across row 12.
    private int ScreenBarcode()
    {
        if (_player.Surface.CaptureFrame() is not { } frame) return -1;
        int w = frame.PixelWidth, stride = w * 4;
        var row = new byte[stride];
        frame.CopyPixels(new Int32Rect(0, Math.Min(12, frame.PixelHeight - 1), w, 1), row, stride, 0);
        int n = 0;
        for (int bit = 0; bit < 16; bit++)
            if (row[(int)((bit + 0.5) * w / 16) * 4 + 1] > 128) n |= 1 << bit;
        return n;
    }

    private static void RenderShot(FrameworkElement element, string name, double scale = 1)
    {
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling((element.ActualWidth + element.Margin.Left + element.Margin.Right) * scale),
            (int)Math.Ceiling((element.ActualHeight + element.Margin.Top + element.Margin.Bottom) * scale), 96 * scale, 96 * scale, System.Windows.Media.PixelFormats.Pbgra32);
        var backdrop = new System.Windows.Media.DrawingVisual();
        using (var dc = backdrop.RenderOpen())
            dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(0, 0, bitmap.Width, bitmap.Height));
        bitmap.Render(backdrop);
        bitmap.Render(element);
        string? dir = Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE");
        if (dir is not { Length: > 0 }) return;
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(dir, $"shot-{name}.png"));
        png.Save(file);
        Diagnostics.Note($"rendershot {name}: {bitmap.PixelWidth}x{bitmap.PixelHeight}");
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

    private static int VisualCount(System.Windows.DependencyObject d)
    {
        int n = d is TvRow ? 1 : 0;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++) n += VisualCount(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        return n;
    }

    private string CountsText()
    {
        var c = Video.Counts;
        return $"converted={c.Converted} presented={c.Presented} vlcDropped={c.VlcDropped} discarded={c.Discarded} superseded={c.Superseded} missed={c.Missed} uiReplaced={c.UiReplaced} uiSampled={c.UiSampled}";
    }

    private async Task RunScript(List<string> lines, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            var parts = lines[i].Split(' ', 2, StringSplitOptions.TrimEntries);
            string cmd = parts[0].ToLowerInvariant(), arg = parts.Length > 1 ? parts[1] : "";
            double Num() => double.Parse(arg, CultureInfo.InvariantCulture);
            switch (cmd)
            {
                case "nativecheck":
                    CheckNativeWindow();
                    break;
                case "nativefault":
                    Environment.SetEnvironmentVariable("VLC_REDESIGN_NATIVE_FAIL", arg == "on" ? "1" : null);
                    break;
                case "routeprobe":
                    Environment.SetEnvironmentVariable("VLC_REDESIGN_SKIP_VIDEO_PROBE", arg == "late" ? "1" : null);
                    break;
                case "routecheck":
                    foreach (var (width, height, expected) in new[] { (0, 0, false), (1280, 720, false), (1920, 1080, false), (1080, 1920, false), (1920, 1200, false), (2560, 1080, true), (2560, 1440, true), (1440, 2560, true), (3840, 2160, true), (7680, 4320, true) })
                        if (VideoRoute.AboveFullHd(width, height) != expected) throw new InvalidDataException($"size class boundary failed: {width}x{height}");
                    Diagnostics.Note("ASSERT PASS size class boundary 10 cases");
                    break;
                case "open":
                    _player.OpenAt([IsUrl(arg) ? arg : Path.GetFullPath(arg)], 0);
                    break;
                case "openqueue":
                    // Several items, "|"-separated, played from the first.
                    _player.OpenAt(arg.Split('|').Select(Path.GetFullPath).ToList(), 0);
                    break;
                case "wait":
                    await Task.Delay(TimeSpan.FromMilliseconds(Num()));
                    break;
                case "waitplaying":
                {
                    var until = DateTime.UtcNow.AddMilliseconds(Num());
                    while (_player.State != PlaybackState.Playing && DateTime.UtcNow < until) await Task.Delay(20);
                    if (_player.State != PlaybackState.Playing) Diagnostics.Note("waitplaying timed out in state " + _player.State);
                    break;
                }
                case "seek":
                    _player.SeekTo((long)Num());
                    break;
                case "seekfrac":
                    _player.SeekTo(Num());
                    break;
                case "pause":
                    _player.SetPause(true);
                    break;
                case "play":
                    _player.SetPause(false);
                    break;
                case "stop":
                    _player.Stop();
                    break;
                case "audiodelay":
                    _player.AudioDelay = (long)Num();
                    break;
                case "rate":
                    _player.Rate = (float)Num();
                    break;
                case "reload":
                    _player.Reload();
                    break;
                case "next":
                    _player.Next();
                    break;
                case "prev":
                    _player.Previous();
                    break;
                case "setvideo":
                    foreach (var pair in arg.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var kv = pair.Split('=', 2);
                        double v = double.Parse(kv[1], CultureInfo.InvariantCulture);
                        var p = _settings.Video;
                        switch (kv[0].ToLowerInvariant())
                        {
                            case "hue": p.Hue = v; break;
                            case "brightness": p.Brightness = v; break;
                            case "contrast": p.Contrast = v; break;
                            case "saturation": p.Saturation = v; break;
                            case "gamma": p.Gamma = v; break;
                            case "sharpen": p.Sharpen = v; break;
                            case "banding": p.Banding = v; break;
                            case "grain": p.FilmGrain = v; break;
                            case "rotation": p.Rotation = (int)v; break;
                            case "flip": p.Flip = (int)v; break;
                            case "zoom": p.Zoom = (int)v; break;
                            case "aspect": p.Aspect = (int)v; break;
                            case "crop": p.Crop = (int)v; break;
                            default: throw new InvalidDataException("unknown video setting " + kv[0]);
                        }
                    }
                    ApplyVideoView();
                    ApplyAdjust();
                    break;
                case "resetfilters":
                    ResetFilters();
                    break;
                case "loop":
                {
                    int n = (int)Num(), depth = 0, end = i + 1;
                    for (; end < to; end++)
                    {
                        if (lines[end].StartsWith("loop ", StringComparison.OrdinalIgnoreCase)) depth++;
                        else if (lines[end].Equals("endloop", StringComparison.OrdinalIgnoreCase) && depth-- == 0) break;
                    }
                    for (int k = 0; k < n; k++) await RunScript(lines, i + 1, end);
                    i = end;
                    break;
                }
                case "mark":
                    Diagnostics.Note("mark " + arg);
                    break;
                case "front":
                    // Bring the test window to the foreground (WPF's render rate drops when it is in the background).
                    Topmost = true;
                    Activate();
                    Topmost = false;
                    break;
                case "winstate":
                    WindowState = arg.ToLowerInvariant() switch { "max" => System.Windows.WindowState.Maximized, "min" => System.Windows.WindowState.Minimized, _ => System.Windows.WindowState.Normal };
                    break;
                case "resize":
                {
                    var wh = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    Width = double.Parse(wh[0], CultureInfo.InvariantCulture);
                    Height = double.Parse(wh[1], CultureInfo.InvariantCulture);
                    break;
                }
                case "move":
                {
                    var xy = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    Left = double.Parse(xy[0], CultureInfo.InvariantCulture);
                    Top = double.Parse(xy[1], CultureInfo.InvariantCulture);
                    break;
                }
                case "fullscreen":
                    ToggleFullscreen();
                    break;
                case "pip":
                    TogglePip();
                    break;
                case "shot":
                    ScreenShot(arg);
                    break;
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
                case "hdr":
                    // hdr 0-2: what choosing that entry of the HDR menu does.
                    SetHdr(int.Parse(arg, CultureInfo.InvariantCulture));
                    Diagnostics.Note($"hdr {HdrNames[_settings.Video.HdrOutput]}: mode={_player.HdrMode} native={_player.NativeOutput}");
                    break;
                case "counts":
                    Diagnostics.Note("counts " + CountsText());
                    break;
                case "settings":
                    ShowSettingsPage(arg.Length > 0 ? arg : null);
                    break;
                case "settingsclose":
                    _settingsWindow?.Close();
                    break;
                case "settingsshot":
                    if (_settingsWindow != null) ScreenShot(_settingsWindow, arg);
                    else Diagnostics.Note("settingsshot: Settings is not open");
                    break;
                case "picture":
                {
                    var v = _settings.Video;
                    Diagnostics.Note(FormattableString.Invariant(
                        $"picture model: Hue={v.Hue} Brightness={v.Brightness} Contrast={v.Contrast} Saturation={v.Saturation} Gamma={v.Gamma} Sharpen={v.Sharpen} Banding={v.Banding} Grain={v.FilmGrain}"));
                    Diagnostics.Note("picture settings: " + (_settingsWindow?.PictureText() ?? "(closed)"));
                    break;
                }
                case "picturekey":
                {
                    var lk = arg.Split(' ', 2);
                    _settingsWindow?.PictureKey(lk[0], Enum.Parse<System.Windows.Input.Key>(lk[1], true));
                    break;
                }
                case "panel":
                    if (arg == "close") ClosePanel();
                    else if (arg == "playlist") OpenPanel(PanelKind.Playlist, 0);
                    else
                    {
                        _videoExpanded = true;
                        OpenPanel(PanelKind.Settings, arg switch { "video" => 1, "audio" => 2, "subtitles" => 3, _ => 0 });
                    }
                    break;
                case "library":
                    // library docked|full|close, or library folder:<path> (docked, opened at that folder).
                    if (arg.StartsWith("folder:", StringComparison.Ordinal))
                    {
                        SetLibraryMode(LibMode.Docked, persist: false);
                        Navigate(new LibLoc("folder", Path.GetFullPath(arg[7..])));
                    }
                    else SetLibraryMode(arg switch { "docked" => LibMode.Docked, "full" => LibMode.Full, _ => LibMode.Closed }, persist: false);
                    break;
                case "libgrid":
                    // libgrid on|off: the view menu's Grid View / List View, without persisting.
                    _settings.Library.Grid = arg == "on";
                    RenderLibrary();
                    break;
                case "skip":
                    SkipBy(long.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "libloc":
                    // libloc <kind>[:<arg>] in the open library (e.g. libloc music, libloc home).
                {
                    var where = arg.Split(':', 2);
                    Navigate(new LibLoc(where[0], where.Length > 1 ? where[1] : null));
                    break;
                }
                case "addfolder":
                    // addfolder video|music <path>: what the Add Folder buttons do after the folder picker.
                {
                    var parts2 = arg.Split(' ', 2);
                    AddFoldersTo(parts2[0] == "video", [Path.GetFullPath(parts2[1])]);
                    break;
                }
                case "copyinto":
                    // copyinto <folder>|<file>|...: what a folder's Add button does after the file picker.
                {
                    var paths = arg.Split('|', StringSplitOptions.TrimEntries);
                    CopyIntoFolder(Path.GetFullPath(paths[0]), paths.Skip(1).Select(Path.GetFullPath).ToList());
                    break;
                }
                case "subtrack":
                    _player.SubtitleTrack = (int)Num();
                    break;
                case "profile":
                    ApplyProfile(arg);
                    break;
                case "profilestate":
                    // What a profile carries (volume, EQ, normalize, repeat, on top, visualizer) and what it must leave alone.
                    Diagnostics.Note(FormattableString.Invariant(
                        $"profilestate {arg}: profile={_settings.Profile} volume={_player.Volume} eq={_settings.Audio.Equalizer} normalize={G.Get("audio.normalize")} night={G.Get("audio.night")} repeat={G.Get("playback.repeat")} loop={_player.Loop} ontop={G.Get("interface.ontop")} topmost={Topmost} vis={_settings.Playback.Visualizer} brightness={_settings.Video.Brightness} | hotkey.snapshot={G.Get("hotkeys.snapshot")} webpass={G.Get("controls.webpass")} autohide={G.Get("interface.autohide")} lib.single={G.Get("library.single")}"));
                    break;
                case "general":
                {
                    var kv = arg.Split('=', 2);
                    _settings.General.Set(kv[0], kv[1]);
                    ApplyGeneralSettings(kv[0]);
                    break;
                }
                case "save":
                    _settings.Save();
                    break;
                case "fault":
                    Diagnostics.Faults = Faults.Parse(arg.Equals("off", StringComparison.OrdinalIgnoreCase) ? null : arg);
                    Diagnostics.Note("fault " + arg + " | " + CountsText());
                    break;
                case "threads":
                {
                    using var self = System.Diagnostics.Process.GetCurrentProcess();
                    Diagnostics.Note(FormattableString.Invariant(
                        $"threads {arg}: threads={self.Threads.Count} handles={self.HandleCount} privateMB={self.PrivateMemorySize64 >> 20} managedMB={GC.GetTotalMemory(false) >> 20}"));
                    break;
                }
                case "handles":
                    Diagnostics.Note($"handles {arg}: " + string.Join(" ", HandleCensus.Count().Select(kv => $"{kv.Key}={kv.Value}")));
                    break;
                case "sleep":
                    // Accelerated timed sleep: arg is seconds (the real menu offers minutes).
                    StartSleep(TimeSpan.FromSeconds(Num()));
                    break;
                case "sleepeom":
                    _sleepChoice = SleepMinutes.Length - 1;
                    StartSleepEndOfMedia();
                    break;
                case "sleepcancel":
                    CancelSleep();
                    break;
                case "sleephide":
                    SetSleepCountdownHidden(arg != "off");
                    break;
                case "sleepstate":
                    Diagnostics.Note("sleep " + SleepStateText());
                    break;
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
                case "stats":
                    Diagnostics.Note($"stats {arg}: " + StatsStateText());
                    break;
                case "vlcstats":
                    Diagnostics.Note(_player.Statistics is { } vs
                        ? $"vlcstats {arg}: decoded={vs.DecodedVideo} displayed={vs.DisplayedPictures} lost={vs.LostPictures} time={_player.Time} native={_player.NativeOutput}"
                        : $"vlcstats {arg}: none");
                    break;
                case "statsshow":
                    _settings.Playback.ShowStatistics = arg != "off";
                    SetStatisticsVisible(_settings.Playback.ShowStatistics);
                    break;
                case "statscopy":
                {
                    CopyDiagnostics();
                    string clip = Clipboard.ContainsText() ? Clipboard.GetText() : "";
                    var clipLines = clip.Split('\n');
                    Diagnostics.Note($"statscopy copies={_statsCopies} clipboardLines={clipLines.Length} first=\"{clipLines[0].Trim()}\"");
                    break;
                }
                // Only the preview events are raised: the keyboard promotes each to its bubbling event (sending both pressed twice).
                case "statskey":
                {
                    _statsCopy.Focus();
                    var source = PresentationSource.FromVisual(_statsCopy)!;
                    foreach (var ev in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
                        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = ev });
                    Diagnostics.Note($"statskey focused={_statsCopy.IsKeyboardFocused} copies={_statsCopies} state={_player.State}");
                    break;
                }
                case "stall":
                {
                    var stallArgs = arg.Split(" ", 2);
                    int ms = int.Parse(stallArgs[1], CultureInfo.InvariantCulture);
                    if (stallArgs[0] == "process") StallProcess(ms);
                    else System.Threading.Thread.Sleep(ms);
                    Diagnostics.Note($"stall {arg} | " + CountsText());
                    break;
                }
                case "audio":
                    ScriptAudio(arg);
                    Diagnostics.Note($"audio {arg}: " + AudioStateText());
                    break;
                case "copyfile":
                {
                    var paths = arg.Split('|', 2, StringSplitOptions.TrimEntries);
                    try
                    {
                        File.Copy(paths[0], paths[1], true);
                        Diagnostics.Note($"copyfile {paths[1]} ({new FileInfo(paths[1]).Length} bytes)");
                    }
                    catch (IOException ex) { Diagnostics.Note($"copyfile failed: {ex.Message}"); }
                    break;
                }
                case "scrub":
                {
                    // scrub PATH|MS: the seek-bar preview decodes that frame (as hovering the bar does).
                    var scrubArgs = arg.Split('|', 2, StringSplitOptions.TrimEntries);
                    if (_scrubPopup == null) BuildScrubPopup();
                    _scrub!.Request(scrubArgs[0], long.Parse(scrubArgs[1], CultureInfo.InvariantCulture));
                    break;
                }
                case "audiostate":
                    Diagnostics.Note($"audiostate {arg}: " + AudioStateText());
                    break;
                case "visstate":
                    Diagnostics.Note($"visstate {arg}: " + Visualizer.Describe());
                    break;
                case "visualizer":
                    // visualizer 0..3: the style, as Settings sets it
                    _settings.Playback.Visualizer = int.Parse(arg);
                    ApplyVisualizer();
                    break;
                case "repeat":
                    // repeat one | all | off
                    _player.RepeatOne = arg == "one";
                    _player.Loop = arg == "all";
                    UpdateModeButtons();
                    break;
                case "realclick":
                    // realclick dropdown N | realclick speed: a real mouse click (SendInput) on that control, cursor put back after.
                    await RealClick(arg);
                    break;
                case "framewatch":
                    FrameWatch(arg);
                    break;
                case "wheel":
                    await RealWheel(arg);
                    break;
                case "tabbench":
                    await TabBench(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "libbench":
                    await LibBench(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "textprobe":
                    TextProbe();
                    break;
                case "layoutprobe":
                    await LayoutProbe(arg);
                    break;
                case "realhover":
                    // realhover infodot N: rests the real pointer on Settings' Nth info dot and notes the tooltip that opens.
                    await RealHoverInfo(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "key":
                {
                    // key GESTURE: the main window's key handling for "Ctrl+Shift+K" style text (as OnPreviewKeyDown runs it).
                    var (mods, key) = ParseGesture(arg);
                    bool handled = RunKey(mods, key);
                    Diagnostics.Note($"key {arg}: handled={handled} recording={_recording}");
                    break;
                }
                case "realkey":
                    // realkey GESTURE: real key presses (SendInput), only while one of this process's windows is in front.
                    await RealKey(arg);
                    break;
                case "rightmenu":
                {
                    // rightmenu [SHOTNAME]: opens the video's right-click menu and lists its capture rows.
                    ShowRightClickMenu();
                    await Task.Delay(400);
                    static string Header(System.Windows.Controls.MenuItem m) => (m.Header as System.Windows.Controls.TextBlock)?.Text ?? m.Header?.ToString() ?? "";
                    foreach (var m in _rightMenu!.Items.OfType<System.Windows.Controls.MenuItem>().Where(m => Header(m).Contains("Screen")))
                        Diagnostics.Note($"rightmenu {Header(m)} [{m.InputGestureText}] -> " + string.Join(" | ",
                            m.Items.OfType<System.Windows.Controls.MenuItem>().Select(c => $"{Header(c)} [{c.InputGestureText}]")));
                    if (arg.Length > 0) RenderShot(_rightMenu, arg);
                    _rightMenu.IsOpen = false;
                    break;
                }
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
                case "record":
                    ToggleRecord();
                    Diagnostics.Note($"record: recording={_recording} file={_recordFile}");
                    break;
                case "hotkeys":
                    Diagnostics.Note("hotkeys " + string.Join(" ", G.Values.Where(kv => kv.Key.StartsWith("hotkeys.", StringComparison.Ordinal))
                        .OrderBy(kv => kv.Key).Select(kv => $"{kv.Key[8..]}={kv.Value}")));
                    break;
                case "shortcutsdialog":
                    // Opens the editor (modal: the script keeps running inside its loop); "shortcutslisten ID" picks a key to record.
                    _ = Dispatcher.BeginInvoke(EditShortcuts);
                    await Task.Delay(600);
                    Diagnostics.Note($"shortcutsdialog: open={OpenShortcutsDialog() != null}");
                    break;
                case "shortcutslisten":
                    OpenShortcutsDialog()?.TestListen(arg);
                    break;
                case "shortcutskey":
                {
                    // shortcutskey GESTURE: the key the editor records, without needing the window in front.
                    var (mods, key) = ParseGesture(arg);
                    OpenShortcutsDialog()?.TestKey(mods, key);
                    break;
                }
                case "shortcutssave":
                    OpenShortcutsDialog()?.TestSave();
                    await Task.Delay(300);
                    break;
                case "shortcutsshot":
                    // Draws the editor itself (not the screen), so a window covering it doesn't spoil the picture.
                    if (OpenShortcutsDialog() is { Content: FrameworkElement card }) RenderShot(card, arg);
                    break;
                case "shortcutssearch":
                    // "shortcutssearch TEXT|FIELD" (FIELD 0 all, 1 action, 2 hotkey); the visible count shows in shortcutsstate.
                    var search = arg.Split('|');
                    OpenShortcutsDialog()?.TestSearch(search[0], search.Length > 1 ? int.Parse(search[1], CultureInfo.InvariantCulture) : 0);
                    break;
                case "shortcutsstate":
                    Diagnostics.Note($"shortcutsstate {arg}: " + (OpenShortcutsDialog()?.TestState() ?? "closed"));
                    break;
                case "reverse":
                    // reverse on | off | key (Shift+Space's toggle); revrecord first to collect the frame numbers shown.
                    if (arg == "key") ToggleReverse();
                    else SetReverse(arg == "on");
                    Diagnostics.Note($"reverse {arg}: " + ReverseState());
                    break;
                case "prevframe":
                    PreviousFrame();
                    await Task.Delay(400);
                    Diagnostics.Note("prevframe: " + ReverseState());
                    break;
                case "revhalt":
                    // Diagnostic: stops the paused reverse's decoder (the picture stays).
                    if (_rev is { } hs) Halt(hs);
                    Diagnostics.Note("revhalt: " + ReverseState());
                    break;
                case "revdiag":
                    // Diagnostic: undo one piece of paused reverse's state (ext: libVLC's picture; intercept; time).
                    if (arg == "ext") _player.Surface.EndExternal();
                    else if (arg == "conv") _player.Surface.DropExternalConverter();
                    else if (arg == "intercept") _player.Intercept = null;
                    else if (arg == "time") _player.ReverseTime = null;
                    Diagnostics.Note("revdiag " + arg);
                    break;
                case "revrecord":
                    ReverseBarcodes = [];
                    break;
                case "revstate":
                    Diagnostics.Note($"revstate {arg}: " + ReverseState() + $" time={_player.Time} state={_player.State} private={System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 >> 20}MiB");
                    break;
                case "revwaitend":
                {
                    // Waits (up to ARG seconds) for reverse to end by itself (reaching the start) and hand back to libVLC.
                    var until = DateTime.UtcNow.AddSeconds(double.Parse(arg, CultureInfo.InvariantCulture));
                    while ((Reversing || Restoring) && DateTime.UtcNow < until) await Task.Delay(100);
                    Diagnostics.Note("revwaitend: " + ReverseState());
                    break;
                }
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
                case "barcode":
                    // The frame number of the picture on screen (fixtures), read from what the surface shows.
                    Diagnostics.Note($"barcode {arg}: n={ScreenBarcode()} vlc={_player.Surface.ReadLibVlcFrame((p, l) => (object)ReverseDecoder.Barcode(p, l)) ?? -1} time={_player.Time} reversing={Reversing} external={_player.Surface.External} state={_player.State}");
                    break;
                case "continuestate":
                    Diagnostics.Note($"continuestate {arg}: visible={_continuePill?.IsVisible == true} text={_continueText?.Text} time={_player.Time}");
                    break;
                case "continuenow":
                    ContinueNow();
                    break;
                case "remotestate":
                    Diagnostics.Note($"remotestate {arg}: on={_remote != null} port={_remote?.Port}");
                    break;
                case "otheraudio":
                    Diagnostics.Note(FormattableString.Invariant(
                        $"otheraudio {arg}: peak={OtherAudio.Peak():0.000} watching={_otherAudioTimer.IsEnabled} pausedForOthers={_pausedForOthers} ignoring={_ignoreOthersUntilQuiet} state={_player.State}"));
                    break;
                case "uistate":
                    Diagnostics.Note(UiState(arg));
                    break;
                case "trayclick":
                    // The tray icon's own message, as a left click on it sends.
                    if (_tray != null) SendMessage(_tray.Handle, 0x8000 + 0x42, IntPtr.Zero, (IntPtr)0x0202);
                    break;
                case "hide":
                    Hide();
                    break;
                case "openpaths":
                    // As Open File / a drop: folders expand, a single file queues its folder. "|"-separated.
                    OpenPaths(arg.Split('|').Select(Path.GetFullPath).ToList());
                    break;
                case "forward":
                    // As a second launch from Explorer handing its files to this window (Settings → Library → enqueue).
                    OpenForwarded(arg.Split('|').Select(Path.GetFullPath).ToList());
                    break;
                case "dialogs":
                    Diagnostics.Note($"dialogs {arg}: " + string.Join("; ", OwnedWindows.OfType<Window>().Where(w => w.IsVisible)
                        .Select(w => $"{w.GetType().Name} \"{string.Join(" / ", Texts(w))}\"")));
                    break;
                case "opendialog":
                    // opendialog about | network: a modal dialog opened as the menu would (the script keeps running).
                    _ = Dispatcher.BeginInvoke(arg == "network" ? OpenNetworkStream : ShowAbout);
                    await Task.Delay(600);
                    Diagnostics.Note($"opendialog {arg}: {OpenUiCounts()}");
                    break;
                case "closedialogs":
                    foreach (var w in OwnedWindows.OfType<ThemedDialog>().ToList()) w.Close();
                    foreach (var w in OwnedWindows.OfType<CaptureDialog>().ToList()) w.Close();
                    break;
                case "quit":
                    return;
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
                case "pressbar":
                {
                    // pressbar FRACTION: the seek bar's hover card at that place (no pointer moved).
                    ShowScrub(Num());
                    break;
                }
                case "tracks":
                    OpenPanel(PanelKind.Tracks, (int)Num());
                    break;
                case "findsubs":
                    FindSubtitles(arg.Length > 0 ? arg : null);
                    break;
                case "usesub":
                    if (_player.Current is { } subFor && _online.Count > (int)Num()) await UseSubtitle(_online[(int)Num()], subFor);
                    break;
                case "tvadd":
                {
                    // tvadd LIST[|GUIDE]: what the Add TV dialog does.
                    var tv = arg.Split('|');
                    _settings.Library.TvSources.Add(TvSource.Create("Demo TV", tv[0], tv.Length > 1 ? tv[1] : ""));
                    LoadTv();
                    break;
                }
                case "tvwatch":
                    WatchChannel(_tv.First(c => c.Number == (int)Num()));
                    break;
                case "tvgroup":
                    _tvGroup = arg;
                    RenderLibraryList();
                    break;
                case "tvstate":
                    Diagnostics.Note($"tvstate {arg}: channels={_tv.Count} guided={_tv.Count(c => c.Guide.Count > 0)} now={CurrentChannel?.Name} group={_tvGroup} shown={ShownChannels().Count} drawn={(_tvList == null ? 0 : VisualCount(_tvList))} recent={_settings.Recent.Count(_tvByUrl.ContainsKey)} state={_player.State}");
                    break;
                case "lyricsstate":
                    Diagnostics.Note($"lyricsstate {arg}: on={LyricsWanted} lines={_lyrics?.Lines.Count} timed={_lyrics?.Timed} at={_lyricsAt} text={(_lyrics is { } ly && _lyricsAt >= 0 ? ly.Lines[_lyricsAt].Text : "")} time={_time}");
                    break;
                case "lyricsfind":
                    if (_lyricsFor is { } lyricsItem) FindLyrics(lyricsItem);
                    break;
                case "vshot":
                {
                    // vshot NAME[|SCALE]: the front window's own drawing (a dialog when one is open), display on or off.
                    var shotOf = arg.Split('|');
                    var front = Application.Current.Windows.OfType<System.Windows.Window>().LastOrDefault(w => w.IsVisible && w != this && w.Content is FrameworkElement { ActualWidth: > 50 }) ?? this;
                    RenderShot(shotOf.Length > 2 ? Root : (FrameworkElement)front.Content, shotOf[0], shotOf.Length > 1 ? double.Parse(shotOf[1], Inv) : 1);
                    break;
                }
                case "welcome":
                    Dispatcher.BeginInvoke(ShowWelcome);
                    break;
                case "tvdialog":
                    Dispatcher.BeginInvoke(AddTvSource);
                    break;
                case "about":
                    Dispatcher.BeginInvoke(ShowAbout);
                    break;
                case "setpref":
                {
                    var (prefKey, prefValue) = (arg.Split(' ', 2)[0], arg.Split(' ', 2)[1]);
                    G.Set(prefKey, prefValue);
                    break;
                }
                case "bar":
                    CzRun(arg, _czButtons.GetValueOrDefault(arg) ?? new System.Windows.Controls.Button());
                    break;
                case "lineat":
                    Diagnostics.Note($"lineat {arg}: {LineAt((long)Num())} learned={LearnedSubtitleLanguage()}");
                    break;
                case "castlist":
                    Diagnostics.Note($"cast: looking={_player.StartDiscovery()} found={string.Join(" | ", _player.Renderers.Select(r => $"{r.Type} video={r.CanRenderVideo}"))}");
                    break;
                case "picksub":
                    PickSubtitle((int)Num());
                    break;
                case "watchstate":
                    Diagnostics.Note(FormattableString.Invariant(
                        $"watchstate {arg}: time={_time} loop={_loopStart}-{_loopEnd} scale={_player.SubtitleScale} margin={_player.SubtitleMargin} cues={_cues.Count} track={_player.SubtitleTrack} tracks={string.Join("/", _player.SubtitleTracks.Select(t => $"{t.Id}:{t.Name}"))} langs={string.Join("/", _player.SubtitleLanguages.Select(l => $"{l.Key}:{l.Value}"))} online={_online.Count} learned={LearnedSubtitleLanguage()} native={_player.NativeOutput}"));
                    break;
                case "czpress":
                {
                    // czpress ID: what a click on that Customize Player bar item does, without moving the pointer.
                    if (!_czButtons.TryGetValue(arg, out var czb)) throw new InvalidDataException("no bar item " + arg);
                    CzRun(arg, czb);
                    Diagnostics.Note($"czpress {arg}: glyph={(czb.Content as Controls.SvgIcon)?.Glyph} tip={czb.ToolTip} loop={_player.Loop} one={_player.RepeatOne} shuffle={_player.ShuffleMode} pref={G.Get("playback.shuffle")}");
                    break;
                }
                default:
                    throw new InvalidDataException("unknown script command " + cmd);
            }
            // Let queued UI work (events, renders) run between commands.
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
    }

    /// <summary>Sets audio controls as the panel does: each key goes through the same handler as its control.</summary>
    private void ScriptAudio(string arg)
    {
        var au = _settings.Audio;
        foreach (var pair in arg.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            string key = kv[0].ToLowerInvariant(), value = kv.Length > 1 ? kv[1] : "1";
            float f = float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            bool on = value is "1" or "on" or "true";
            bool effect = true;
            switch (key)
            {
                case "stereo": au.StereoMode = (int)f; ApplyStereo(); effect = false; break;
                case "eq":
                    au.Equalizer = (int)f;
                    if (au.Equalizer >= 0) (au.Preamp, au.Bands) = PlayerService.EqualizerValues(au.Equalizer);
                    else au.Bands = null;
                    ApplyEqualizer();
                    effect = false;
                    break;
                case "preamp":
                    au.Bands ??= PlayerService.EqualizerValues(-1).Bands;
                    au.Preamp = f;
                    ApplyEqualizer();
                    effect = false;
                    break;
                case var b when b.StartsWith("band", StringComparison.Ordinal):
                {
                    if (au.Bands == null) (au.Preamp, au.Bands) = PlayerService.EqualizerValues(-1);
                    au.Bands![int.Parse(b[4..], CultureInfo.InvariantCulture)] = f;
                    ApplyEqualizer();
                    effect = false;
                    break;
                }
                case "volume": _player.Volume = (int)f; effect = false; break;
                case "mute": _player.Muted = on; effect = false; break;
                case "twopass": au.TwoPass = on; break;
                case "compressor": au.Compressor = on; break;
                case "spatializer": au.Spatializer = on; break;
                case "widener": au.Widener = on; break;
                case "rmspeak": au.RmsPeak = f; break;
                case "attack": au.Attack = f; break;
                case "release": au.Release = f; break;
                case "threshold": au.Threshold = f; break;
                case "ratio": au.Ratio = f; break;
                case "knee": au.Knee = f; break;
                case "makeup": au.MakeupGain = f; break;
                case "roomsize": au.RoomSize = f; break;
                case "roomwidth": au.RoomWidth = f; break;
                case "wet": au.Wet = f; break;
                case "dry": au.Dry = f; break;
                case "damp": au.Damp = f; break;
                case "widendelay": au.WidenDelay = f; break;
                case "feedback": au.Feedback = f; break;
                case "crossfeed": au.Crossfeed = f; break;
                case "drymix": au.DryMix = f; break;
                default: throw new InvalidDataException("unknown audio setting " + key);
            }
            if (effect) AudioEffectsChanged();
        }
    }

    private string AudioStateText()
    {
        var au = _settings.Audio;
        return FormattableString.Invariant(
            $"channel={(int)_player.Channel} volume={_player.Volume} muted={_player.Muted} outputMuted={_player.OutputMuted} eq={au.Equalizer} preamp={au.Preamp} bands=[{(au.Bands == null ? "" : string.Join(",", au.Bands))}] ") +
            $"twopass={au.TwoPass} compressor={au.Compressor} spatializer={au.Spatializer} widener={au.Widener} state={_player.State} time={_player.Time} " +
            $"stereoWanted={_player.StereoMode} chain=\"{_player.AudioFilterChain}\"";
    }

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

    private ShortcutsDialog? OpenShortcutsDialog() => Application.Current.Windows.OfType<ShortcutsDialog>().FirstOrDefault();

    private static (ModifierKeys Mods, Key Key) ParseGesture(string gesture)
    {
        var parts = gesture.Split('+');
        var mods = ModifierKeys.None;
        foreach (var m in parts[..^1])
            mods |= m switch { "Ctrl" => ModifierKeys.Control, "Shift" => ModifierKeys.Shift, "Alt" => ModifierKeys.Alt, _ => ModifierKeys.None };
        var name = parts[^1];
        // The symbols GestureText writes for OEM keys, back to their keys.
        var key = name switch
        {
            "\\" => Key.Oem5, "[" => Key.OemOpenBrackets, "]" => Key.OemCloseBrackets, "=" => Key.OemPlus, "-" => Key.OemMinus,
            "," => Key.OemComma, "." => Key.OemPeriod, "/" => Key.Oem2, ";" => Key.Oem1, "'" => Key.Oem7, "`" => Key.Oem3,
            "Enter" => Key.Return,
            _ when name.Length == 1 && char.IsDigit(name[0]) => Key.D0 + (name[0] - '0'),
            _ => Enum.Parse<Key>(name, true),
        };
        return (mods, key);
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

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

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
    private string UiState(string label)
    {
        var cur = _player.Current;
        var bar = TaskbarItemInfo;
        return FormattableString.Invariant(
            $"uistate {label}: visible={IsVisible} state={WindowState} size={ActualWidth:0}x{ActualHeight:0} topmost={Topmost} title=\"{Title}\" ") +
            $"topbar={TopBar.Visibility} controls={ControlsBar.Visibility} uiHidden={_uiHidden} tray={_tray?.Visible == true} trayShell={TrayInShell()} " +
            FormattableString.Invariant($"taskbar={bar?.ProgressState}:{bar?.ProgressValue:0.00} queue={_player.Queue.Count} current={Path.GetFileName(cur)} ") +
            $"recent0={Path.GetFileName(_settings.Recent.FirstOrDefault())} recentCount={_settings.Recent.Count} resume={_settings.ResumePositions.Count} " +
            $"excluded={(cur != null && ExcludedFromHistory(cur))} lastOsd=\"{_osd?.Text}\"";
    }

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

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        if (root is System.Windows.Controls.TextBlock { Text.Length: > 0 } t) yield return t.Text;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var s in Texts(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return s;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NotifyIconId { public int cbSize; public IntPtr hWnd; public uint uID; public Guid guidItem; }

    [System.Runtime.InteropServices.DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NotifyIconId id, out NativeRect rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
}
