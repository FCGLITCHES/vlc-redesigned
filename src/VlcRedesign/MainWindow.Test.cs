using System.Windows.Controls;
using System.Windows.Media;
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
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, bitmap.Width, bitmap.Height));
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

    private static int VisualCount(DependencyObject d)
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
                    WindowState = arg.ToLowerInvariant() switch { "max" => WindowState.Maximized, "min" => WindowState.Minimized, _ => WindowState.Normal };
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
                    _settingsWindow?.PictureKey(lk[0], Enum.Parse<Key>(lk[1], true));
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
                case "framewatch":
                    FrameWatch(arg);
                    break;
                case "meterat":
                    // meterat X: what pressing the volume meter X pixels from its left edge does.
                    Volume.SetFromX(Num());
                    Diagnostics.Note($"meterat {arg}: volume={_player.Volume} meter={Volume.Volume} limit={Volume.Maximum}");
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
                case "key":
                {
                    // key GESTURE: the main window's key handling for "Ctrl+Shift+K" style text (as OnPreviewKeyDown runs it).
                    var (mods, key) = ParseGesture(arg);
                    bool handled = RunKey(mods, key);
                    Diagnostics.Note($"key {arg}: handled={handled} recording={_recording}");
                    break;
                }
                case "rightmenu":
                {
                    // rightmenu [SHOTNAME]: opens the video's right-click menu and lists its capture rows.
                    ShowRightClickMenu();
                    await Task.Delay(400);
                    static string Header(MenuItem m) => (m.Header as TextBlock)?.Text ?? m.Header?.ToString() ?? "";
                    foreach (var m in _rightMenu!.Items.OfType<MenuItem>().Where(m => Header(m).Contains("Screen")))
                        Diagnostics.Note($"rightmenu {Header(m)} [{m.InputGestureText}] -> " + string.Join(" | ",
                            m.Items.OfType<MenuItem>().Select(c => $"{Header(c)} [{c.InputGestureText}]")));
                    if (arg.Length > 0) RenderShot(_rightMenu, arg);
                    _rightMenu.IsOpen = false;
                    break;
                }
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
                case "uistate":
                    Diagnostics.Note(UiState(arg));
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
                case "welcome":
                    // welcome | welcome default: the steps of the first start, or only the one about the default player.
                    _ = Dispatcher.BeginInvoke(() => { if (arg == "default") WelcomeDialog.ShowDefaultPlayer(this, _settings); else ShowWelcome(); });
                    await Task.Delay(600);
                    break;
                case "welcomestep":
                    OwnedWindows.OfType<WelcomeDialog>().First().Go((int)Num());
                    await Task.Delay(400);
                    break;
                case "makedefault":
                    // makedefault video | music: what the step's button does. Changes the system it runs on.
                    Diagnostics.Note($"makedefault {arg}: {await DefaultPlayer.Choose(arg == "video")}");
                    break;
                case "defaults":
                    Diagnostics.Note("defaults: " + string.Join(", ", MediaFormats.Video.Concat(MediaFormats.Audio).Select(e => $"{e}={DefaultPlayer.Opens(e)}")));
                    break;
                case "usagedialog":
                    _ = Dispatcher.BeginInvoke(() => { Diagnostics.Note("telemetry turned off: " + UsageDialog.TurnedOff(this, again: _settings.TelemetryShown)); });
                    await Task.Delay(600);
                    break;
                case "updatecheck":
                    // updatecheck [download]: what About's buttons do, waited for.
                    await Updater.Check(arg == "download");
                    Diagnostics.Note($"updatecheck {arg}: {Updater.State} {Updater.Current} -> {Updater.Latest} as {Updater.Installed} {Updater.Problem}");
                    break;
                case "updaterestart":
                    // The new version starts with the same script and has nothing newer to go to.
                    if (Updater.State != UpdateState.Ready) break;
                    RestartToUpdate();
                    await Task.Delay(90000);
                    break;
                case "closedialogs":
                    foreach (var w in OwnedWindows.OfType<ThemedDialog>().ToList()) w.Close();
                    break;
                case "quit":
                    return;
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
                    CzRun(arg, _czButtons.GetValueOrDefault(arg) ?? new Button());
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
                    if (!await RunSystemCommand(cmd, arg)) throw new InvalidDataException("unknown script command " + cmd);
                    break;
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

    private string UiState(string label)
    {
        var cur = _player.Current;
        var bar = TaskbarItemInfo;
        return FormattableString.Invariant(
            $"uistate {label}: visible={IsVisible} state={WindowState} size={ActualWidth:0}x{ActualHeight:0} topmost={Topmost} title=\"{Title}\" ") +
            $"topbar={TopBar.Visibility} controls={ControlsBar.Visibility} uiHidden={_uiHidden} {TrayState()} " +
            FormattableString.Invariant($"taskbar={bar?.ProgressState}:{bar?.ProgressValue:0.00} queue={_player.Queue.Count} current={Path.GetFileName(cur)} ") +
            $"recent0={Path.GetFileName(_settings.Recent.FirstOrDefault())} recentCount={_settings.Recent.Count} resume={_settings.ResumePositions.Count} " +
            $"excluded={(cur != null && ExcludedFromHistory(cur))} lastOsd=\"{_osd?.Text}\"";
    }

    private static IEnumerable<string> Texts(DependencyObject root)
    {
        if (root is TextBlock { Text.Length: > 0 } t) yield return t.Text;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var s in Texts(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return s;
    }

}
