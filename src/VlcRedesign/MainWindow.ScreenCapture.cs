using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

// Screenshots and recordings of whole screens (one, or all of them side by side), an area or a window, as opposed to
// the video's own snapshot and recording. Nothing runs between captures: the recorder exists only while it records.
public partial class MainWindow
{
    public const string PlayerScreen = "Screen with the player", AllScreens = "All screens";

    private ScreenRecorder? _screenRec;
    // The bar while recording; afterwards, the same bar showing the "Saved" notice.
    private RecordingBar? _recBar, _recNotice;
    private string? _screenRecFile, _recFolder;
    private bool _screenRecStarting, _screenRecCancel, _screenshotBusy, _diskWarned;
    private DispatcherTimer? _recWatch;
    private int _recWatchTicks;
    private IntPtr _recWindow;
    // Tests: pretend the disk has this many bytes free.
    private long? _testDiskFree;

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    /// <summary>The choices for the "Screen to capture" setting, by display number.</summary>
    public static List<string> ScreenChoices() =>
        [PlayerScreen, .. ScreenCapture.Screens().Select(s => $"Screen {s.Number}"), AllScreens];

    /// <summary>The screens a choice stands for; the player's screen for its own choice and for a screen that's gone.</summary>
    private IReadOnlyList<ScreenInfo> ScreensFor(string choice)
    {
        var all = ScreenCapture.Screens();
        if (choice == AllScreens) return all;
        if (choice.StartsWith("Screen ", StringComparison.Ordinal) && int.TryParse(choice.AsSpan(7), out var n)
            && all.FirstOrDefault(s => s.Number == n) is { } chosen) return [chosen];
        var monitor = MonitorFromWindow(new WindowInteropHelper(this).Handle, 2 /* MONITOR_DEFAULTTONEAREST */);
        return all.FirstOrDefault(s => s.Monitor == monitor) is { } here ? [here] : all.Where(s => s.Primary).Take(1).ToList();
    }

    /// <summary>"Record Screen" / "Screenshot": one row per screen and one for all of them, or a plain item with one screen.</summary>
    private MenuItem ScreenMenu(string header, string icon, string gesture, Action<IReadOnlyList<ScreenInfo>> run)
    {
        var screens = ScreenCapture.Screens();
        if (screens.Count < 2) return Item(header, icon, gesture, () => run(screens));
        var menu = Item(header, icon, null, null);
        // The shortcut takes the screen chosen in Settings: its row shows the key.
        var preferred = ScreensFor(G.Get("capture.screen"));
        bool all = preferred.Count > 1;
        foreach (var s in screens)
        {
            var label = s.Primary ? $"Screen {s.Number} (main)" : $"Screen {s.Number}";
            menu.Items.Add(Item(label, null, !all && preferred[0].Number == s.Number ? gesture : null, () => run([s])));
        }
        menu.Items.Add(Item(AllScreens, null, all ? gesture : null, () => run(screens)));
        return menu;
    }

    private static string CaptureFolder(string? setting, Environment.SpecialFolder fallback) =>
        Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR") != null
        && Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") is { Length: > 0 } trace
        && string.IsNullOrWhiteSpace(setting)
            ? Path.Combine(trace, "captures")
            : string.IsNullOrWhiteSpace(setting) ? Environment.GetFolderPath(fallback) : setting;

    private static string ScreensTag(IReadOnlyList<ScreenInfo> screens) =>
        screens.Count == 1 ? $"screen{screens[0].Number}" : "all-screens";

    // ---------------------------------------------------------------- screenshot

    private void TakeScreenshot() => _ = ScreenshotAsync(null);

    /// <summary>Saves a PNG of the screens; returns its path, or null when it couldn't be taken.</summary>
    private async Task<string?> ScreenshotAsync(IReadOnlyList<ScreenInfo>? screens)
    {
        if (!ScreenCapture.IsSupported) { ShowOsd("Screenshots need Windows 10 version 1903 or later"); return null; }
        if (_screenshotBusy) return null;
        _screenshotBusy = true;
        try
        {
            screens ??= ScreensFor(G.Get("capture.screen"));
            // Let the menu that asked for it fade out first.
            await Task.Delay(200);
            var shot = await ScreenCapture.CaptureAsync(screens, G.Bool("capture.cursor"));
            if (shot == null) { ShowOsd("The screenshot couldn't be taken"); return null; }
            var folder = CaptureFolder(null, Environment.SpecialFolder.MyPictures);
            var file = Path.Combine(folder, $"vlc-screenshot-{DateTime.Now:yyyy-MM-dd-HHmmss}-{ScreensTag(screens)}-{Guid.NewGuid().ToString("N")[..6]}.png");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(shot));
                using var stream = new FileStream(file, FileMode.CreateNew);
                encoder.Save(stream);
            });
            Diagnostics.Note($"screenshot {ScreensTag(screens)} {shot.PixelWidth}x{shot.PixelHeight} -> {file}");
            ShowOsd($"Screenshot saved to {Path.GetFileName(folder)}");
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowOsd("The screenshot couldn't be saved: " + ex.Message);
            return null;
        }
        finally { _screenshotBusy = false; }
    }

    // ---------------------------------------------------------------- recording

    private const long WarnBelow = 2L << 30, StopBelow = 500L << 20;

    private void ToggleScreenRecord()
    {
        Usage.Count("screen-recording");
        if (_screenRec != null || _screenRecStarting) _ = StopScreenRecording();
        else _ = StartScreenRecording(null);
    }

    /// <summary>Record an area: the screens dim and the pointer drags it out; Esc cancels.</summary>
    private async Task RecordAreaAsync()
    {
        if (_screenRec != null || _screenRecStarting || AreaPicker.Current != null) return;
        if (!ScreenCapture.IsSupported) { ShowOsd("Screen recording needs Windows 10 version 1903 or later"); return; }
        // Let the menu or dialog that asked for it fade out first.
        await Task.Delay(150);
        if (await AreaPicker.Pick() is { } area) await StartScreenRecording(null, area);
    }

    /// <summary>"Record Window": the open windows, front to back.</summary>
    private MenuItem WindowMenu()
    {
        var menu = Item("Record Window", "menu-screen-record", null, null);
        foreach (var w in ScreenCapture.Windows(new WindowInteropHelper(this).Handle).Take(12))
            menu.Items.Add(Item(w.Title.Length > 44 ? w.Title[..43] + "…" : w.Title, null, null, () => _ = StartScreenRecording(null, window: w)));
        if (menu.Items.Count == 0) menu.IsEnabled = false;
        return menu;
    }

    private static ScreenInfo ScreenAt(IReadOnlyList<ScreenInfo> all, Int32Rect r)
    {
        int x = r.X + r.Width / 2, y = r.Y + r.Height / 2;
        return all.FirstOrDefault(s => x >= s.Bounds.X && y >= s.Bounds.Y && x < s.Bounds.X + s.Bounds.Width && y < s.Bounds.Y + s.Bounds.Height)
            ?? all.FirstOrDefault(s => s.Primary) ?? all[0];
    }

    /// <summary>Records <paramref name="screens"/> (null: the one chosen in Settings), or an area of one screen, or one window.</summary>
    private async Task StartScreenRecording(IReadOnlyList<ScreenInfo>? screens, Int32Rect? area = null, WindowInfo? window = null)
    {
        if (_screenRec != null || _screenRecStarting) return;
        if (!ScreenCapture.IsSupported) { ShowOsd("Screen recording needs Windows 10 version 1903 or later"); return; }
        var all = ScreenCapture.Screens();
        if (window != null && ScreenCapture.WindowBounds(window.Handle) is { } now) window = window with { Bounds = now };
        screens = window != null ? [ScreenAt(all, window.Bounds)] : area is { } a ? [ScreenAt(all, a)] : screens ?? ScreensFor(G.Get("capture.screen"));
        var g = _settings.General;
        var folder = CaptureFolder(g.Get("recording.folder"), Environment.SpecialFolder.MyVideos);
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowOsd("Can't write to the recordings folder");
            return;
        }
        if (FreeSpace(folder) is { } free && free < StopBelow)
        {
            ShowOsd($"Not enough disk space to record: {Gb(free)} left");
            return;
        }
        var format = RecordingChain.Formats.Contains(g.Get("recording.format")) ? g.Get("recording.format") : "MP4";
        var prefix = string.Concat(g.Get("recording.prefix").Trim().Split(Path.GetInvalidFileNameChars()));
        if (prefix.Length == 0) prefix = "vlc-record";
        var tag = window != null ? "window" : area != null ? "area" : ScreensTag(screens);
        var file = Path.Combine(folder, $"{prefix}-{DateTime.Now:yyyy-MM-dd-HH'h'mm'm'ss's'}-{tag}{RecordingChain.Container(format).Extension}");
        var options = new ScreenRecorder.Options(screens, file, format, g.Get("capture.fps") == "60" ? 60 : 30,
            g.Bool("capture.audio"), g.Bool("capture.cursor"), g.Get("performance.encoder") == "x264" ? "x264" : "Automatic")
        {
            Microphone = g.Bool("capture.mic"), Area = area, Window = window?.Handle ?? 0,
        };
        var label = window != null ? window.Title : area is { } r ? $"Area {r.Width} × {r.Height}"
            : screens.Count == 1 ? $"Screen {screens[0].Number}" : AllScreens;

        _recNotice?.Close();
        _recNotice = null;
        _screenRecStarting = true;
        _screenRecCancel = false;
        // The bars go up first (they are left out of captures) and count from 0 once the recorder runs; nothing is shown
        // in the player, which may well be on the recorded screen.
        ScreenRecorder? started = null;
        // The accent brush belongs to this thread: its colour is read here.
        var accent = Kit.Accent.Color;
        var actions = new RecordingBar.Actions(
            () => started?.Elapsed ?? TimeSpan.Zero,
            () => started?.Paused ?? false,
            () => Dispatcher.BeginInvoke(() => _ = StopScreenRecording()),
            // Pause and Resume are safe from the bar's thread, so the button answers at once.
            () =>
            {
                if (started is not { } rec) return;
                if (rec.Paused) rec.Resume(); else rec.Pause();
                Diagnostics.Note($"screen recording {(rec.Paused ? "paused" : "resumed")} at {rec.Elapsed.TotalSeconds:0.0}s");
            });
        RecordingBar bar;
        try { bar = await Task.Run(() => RecordingBar.Show(screens, label, accent, actions)); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _screenRecStarting = false;
            Diagnostics.Note("recording bar failed: " + ex.Message);
            ShowOsd("Screen recording couldn't start");
            return;
        }
        _recBar = bar;
        if (area is { } frame) bar.ShowFrame(frame);
        Diagnostics.Note($"recording bar on {string.Join(",", screens.Select(s => s.Number))} excluded={bar.Excluded} at {bar.Bounds.X},{bar.Bounds.Y} {bar.Bounds.Width}x{bar.Bounds.Height}");

        // Capture and the encoders open during the countdown (off the UI thread: it takes a moment).
        var prepare = Task.Run(() => ScreenRecorder.Prepare(options));
        if (g.Bool("capture.countdown"))
        {
            IReadOnlyList<Int32Rect> targets = window != null ? [window.Bounds] : area is { } t ? [t] : [.. screens.Select(s => s.Bounds)];
            for (int n = 3; n > 0 && !_screenRecCancel && !_nativeClosing; n--)
            {
                bar.Countdown(n, targets);
                await Task.Delay(1000);
            }
            bar.Countdown(0, targets);
        }
        ScreenRecorder recorder;
        try { recorder = await prepare; }
        catch (InvalidOperationException ex)
        {
            _screenRecStarting = false;
            _recBar = null;
            Diagnostics.Note("screen recording failed to start: " + ex.Message);
            if (_screenRecCancel || _nativeClosing) bar.Close();
            else
            {
                bar.ShowMessage(ex.Message);
                _recNotice = bar;
            }
            return;
        }

        // Stopped while it was starting, or the player is closing: nothing was recorded, no file is left behind.
        if (_nativeClosing || _screenRecCancel)
        {
            _screenRecStarting = false;
            CloseRecordingBar();
            await recorder.DiscardAsync();
            Diagnostics.Note($"screen recording stopped while starting; file kept={File.Exists(file)}");
            return;
        }
        recorder.Go();
        _screenRecStarting = false;
        recorder.Failed += message => Dispatcher.BeginInvoke(() =>
        {
            if (_screenRec != recorder) return;
            _screenRec = null;
            StopRecordWatch();
            Diagnostics.Note("screen recording failed: " + message);
            if (_recBar is { } failed)
            {
                _recBar = null;
                _recNotice = failed;
                failed.ShowMessage(message);
            }
            else ShowOsd(message);
        });
        recorder.SourceClosed += () => Dispatcher.BeginInvoke(() =>
        {
            if (_screenRec == recorder)
                _ = StopScreenRecording(window != null ? "Saved · the window was closed" : "Saved · a recorded screen went away");
        });
        _screenRec = recorder;
        started = recorder;
        _screenRecFile = file;
        _recWindow = window?.Handle ?? 0;
        StartRecordWatch(folder);
        Diagnostics.Note($"screen recording {tag} {recorder.Width}x{recorder.Height} {options.Fps} fps encoder={recorder.EncoderName} "
            + $"audio={(recorder.HasAudio ? recorder.AudioSources : "none")} -> {file}");
    }

    private void CloseRecordingBar()
    {
        _recBar?.Close();
        _recBar = null;
    }

    private void ToggleScreenPause()
    {
        if (_screenRec is not { } rec) return;
        if (rec.Paused) rec.Resume(); else rec.Pause();
        Diagnostics.Note($"screen recording {(rec.Paused ? "paused" : "resumed")} at {rec.Elapsed.TotalSeconds:0.0}s");
        WatchRecording();
    }

    /// <summary>Stops and saves; the bar becomes the "Saved" notice. <paramref name="note"/> says why, when it wasn't Stop.</summary>
    private async Task StopScreenRecording(string? note = null)
    {
        if (_screenRec is not { } rec)
        {
            if (_screenRecStarting) _screenRecCancel = true;
            return;
        }
        _screenRec = null;
        var bar = _recBar;
        _recBar = null;
        var file = _screenRecFile;
        StopRecordWatch();
        bool saved = await rec.StopAsync();
        Diagnostics.Note($"screen recording stopped: saved={saved} elapsed={rec.Elapsed.TotalSeconds:0.0}s dropped={rec.DroppedFrames} note={note} file={file}");
        if (bar == null)
        {
            ShowOsd(saved ? $"Screen recording saved to {Path.GetFileName(Path.GetDirectoryName(file))}" : "The screen recording couldn't be saved");
            return;
        }
        _recNotice = bar;
        if (saved && file != null)
            bar.ShowSaved(file, rec.Elapsed, note, () => Dispatcher.BeginInvoke(() =>
            {
                RestoreFromTray();
                OpenPaths([file]);
            }));
        else bar.ShowMessage("The screen recording couldn't be saved");
    }

    /// <summary>The window is closing: the file gets its ending before the process goes.</summary>
    private void FinishScreenRecording()
    {
        CloseRecordingBar();
        _recNotice?.Close();
        _recNotice = null;
        StopRecordWatch();
        if (_screenRec is not { } rec) return;
        _screenRec = null;
        // StopAsync runs on the thread pool, so waiting here can't deadlock the dispatcher.
        rec.StopAsync().Wait(TimeSpan.FromSeconds(5));
    }

    // ---------------------------------------------------------------- while recording: tray icon and disk space

    private void StartRecordWatch(string folder)
    {
        _recFolder = folder;
        _recWatchTicks = 0;
        _diskWarned = false;
        // The tray icon is a way to stop even when the bar is shrunk or covered; it goes again afterwards unless wanted.
        _trayHide?.Stop();
        EnsureTray().Visible = true;
        _recWatch ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => WatchRecording(), Dispatcher);
        _recWatch.Start();
        WatchRecording();
    }

    private void StopRecordWatch()
    {
        _recWatch?.Stop();
        if (_tray != null) ApplyTray();
    }

    private void WatchRecording()
    {
        if (_screenRec is not { } rec) return;
        // Windows doesn't always say when a recorded window goes: it is looked for every second too.
        if (_recWindow != 0 && !IsWindow(_recWindow))
        {
            _ = StopScreenRecording("Saved · the window was closed");
            return;
        }
        var t = rec.Elapsed;
        if (_tray != null)
            _tray.ToolTip = $"Recording the screen · {(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}{(rec.Paused ? " (paused)" : "")}";
        // The disk is looked at every 5 seconds.
        if (_recWatchTicks++ % 5 != 0 || _recFolder == null || FreeSpace(_recFolder) is not { } free) return;
        if (free < StopBelow)
        {
            Diagnostics.Note($"screen recording: disk almost full ({free >> 20} MB), stopping");
            _ = StopScreenRecording("Saved · the disk is almost full");
            return;
        }
        if (free < WarnBelow)
        {
            _diskWarned = true;
            _recBar?.Warn($"Low disk space · {Gb(free)} left");
        }
        else if (_diskWarned)
        {
            _diskWarned = false;
            _recBar?.Warn(null);
        }
    }

    /// <summary>Free bytes for the user on the drive (or share) holding <paramref name="folder"/>; null when unknown.</summary>
    private long? FreeSpace(string folder)
    {
        if (_testDiskFree is { } test) return test;
        return GetDiskFreeSpaceExW(folder, out var available, out _, out _) ? (long)available : null;
    }

    private static string Gb(long bytes) => bytes >= 1L << 30
        ? string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{bytes / (double)(1L << 30):0.0} GB")
        : $"{bytes >> 20} MB";

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceExW(string folder, out ulong available, out ulong total, out ulong free);

    private void OpenCaptureDevice() => OpenCaptureDevice(_screenRec != null ? 2 : 0);

    private void OpenCaptureDevice(int mode)
    {
        Usage.Count("capture-device");
        var folder = CaptureFolder(G.Get("recording.folder"), Environment.SpecialFolder.MyVideos);
        int playerScreen = ScreensFor(PlayerScreen)[0].Number;
        if (CaptureDialog.Ask(this, G, mode, ScreensFor(G.Get("capture.screen")), playerScreen, folder, _screenRec != null) is not { } capture) return;
        if (capture.Choice == CaptureDialog.Kind.Record)
        {
            if (capture.RecordWindow is { } window) _ = StartScreenRecording(null, window: window);
            else if (capture.RecordArea) _ = RecordAreaAsync();
            else _ = StartScreenRecording(capture.RecordScreens);
            return;
        }
        if (capture.Choice == CaptureDialog.Kind.StopRecord) { _ = StopScreenRecording(); return; }
        PlayerService.ItemTitles[capture.Mrl] = capture.DeviceTitle;
        _player.ItemOptions[capture.Mrl] = [.. capture.Options];
        OpenPaths([capture.Mrl]);
    }

    /// <summary>The right-click menu's recording and screenshot rows.</summary>
    private void AddScreenItems(ContextMenu menu)
    {
        menu.Items.Add(_screenRec != null
            ? Item("Stop Screen Recording", "menu-screen-record", "Ctrl + Shift + R", () => _ = StopScreenRecording(), check: true)
            : ScreenMenu("Record Screen", "menu-screen-record", "Ctrl + Shift + R", s => _ = StartScreenRecording(s)));
        if (_screenRec == null)
        {
            menu.Items.Add(Item("Record Area…", "menu-screen-record", null, () => _ = RecordAreaAsync()));
            menu.Items.Add(WindowMenu());
        }
        menu.Items.Add(ScreenMenu("Screenshot", "menu-screenshot", "Ctrl + Shift + S", s => _ = ScreenshotAsync(s)));
    }
}
