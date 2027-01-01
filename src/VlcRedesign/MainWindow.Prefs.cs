using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Settings window values (AppSettings.General, "page.option" keys) applied to the running player.
/// Window / player state is applied directly; options libVLC only reads when an item opens go through
/// <see cref="AddGeneralOptions"/> and re-open the current item in place.
/// </summary>
public partial class MainWindow
{
    private GeneralPrefs G => _settings.General;
    private DispatcherTimer? _clickTimer;
    private bool _autoFullscreenDone;

    /// <summary>Keys whose libVLC options are read only when an item opens.</summary>
    private static bool IsMediaOptionKey(string key) =>
        key.StartsWith("network.", StringComparison.Ordinal) || key.StartsWith("subtitles.", StringComparison.Ordinal) && key is not ("subtitles.online" or "subtitles.scale" or "subtitles.raise")
        || key is "video.enable" or "video.deinterlace" or "video.deintmode"
            or "audio.enable"
            or "performance.hw" or "performance.postproc" or "performance.loopfilter" or "performance.threads"
            or "performance.dropframes" or "performance.jitter" or "performance.clocksync" or "performance.clockavg"
            or "general.cmdline" or "playback.precise"
            or "playback.quality" or "playback.menulang" or "playback.audiotrack" or "playback.subtrack";

    private void InitPrefs()
    {
        // Startup volume: VLC remembers the last level unless a fixed one is chosen.
        if (!G.Get("audio.startup").Contains("remember", StringComparison.OrdinalIgnoreCase))
            _player.Volume = (int)Math.Clamp(G.Num("audio.startupvalue", 100), 0, 200);

        _player.QueueFinished += (_, _) =>
        {
            var finish = G.Get("playback.finish");
            if (finish.Contains("Quit", StringComparison.OrdinalIgnoreCase) || finish.Contains("Close", StringComparison.OrdinalIgnoreCase))
                Dispatcher.BeginInvoke(Close);
        };
        // "Start in fullscreen": once the item plays and has a picture, in whichever order those arrive.
        void AutoFullscreen()
        {
            if (_player.State == PlaybackState.Playing && !_autoFullscreenDone && G.Bool("video.fullscreen") && Video.HasVideo && !_fullscreen)
            {
                _autoFullscreenDone = true;
                ToggleFullscreen();
            }
        }
        _player.StateChanged += (_, _) => AutoFullscreen();
        Video.VideoSizeChanged += (_, _) => AutoFullscreen();
        _player.CurrentChanged += (_, _) => _autoFullscreenDone = false;
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(PrefsWndProc);

        if (G.Get("playback.repeat") is var repeat && repeat != "Off")
        {
            _player.Loop = _settings.Loop = repeat.Contains("All", StringComparison.OrdinalIgnoreCase);
            _player.RepeatOne = _settings.RepeatOne = repeat.Contains("One", StringComparison.OrdinalIgnoreCase);
        }
        InitBehaviour();
        ApplyGeneralSettings();
    }

    /// <summary>Applies one changed key, or everything when <paramref name="key"/> is null.</summary>
    private void ApplyGeneralSettings(string? key = null)
    {
        bool All(string k) => key == null || key == k;

        if (All("general.accent")) Kit.SetAccent(G.Get("general.accent"));
        if (All("interface.ontop")) ApplyTopmost();
        if (All("interface.hideafter"))
            _idleTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(G.Num("interface.hideafter", 3), 0.5, 60));
        if (All("interface.filetitle") && _player.Current != null) Title = G.Bool("interface.filetitle") ? $"{TitleText.Text} - VLC Media Player" : "VLC Media Player";

        if (All("audio.maxvolume"))
        {
            _player.MaxVolume = (int)Math.Clamp(G.Num("audio.maxvolume", 200), 100, 200);
            if (_player.Volume > _player.MaxVolume) _player.Volume = _player.MaxVolume;
        }
        if (All("audio.device") && G.Get("audio.device") is var device)
        {
            // "System default" at startup is what libVLC does anyway; switching back to it later clears the chosen device.
            if (device.StartsWith("System", StringComparison.Ordinal)) { if (key != null) _player.OutputDevice = ""; }
            else if (_player.OutputDevices.FirstOrDefault(d => d.Name == device || d.Id == device) is { Id: not null } match)
                _player.OutputDevice = match.Id;
        }

        if (All("playback.speed") && key != null) _player.Rate = (float)Math.Clamp(G.Num("playback.speed", 1), 0.25, 4);
        else if (key == null && Math.Abs(G.Num("playback.speed", 1) - 1) > 0.001) _player.Rate = (float)Math.Clamp(G.Num("playback.speed", 1), 0.25, 4);
        if (All("playback.autoplay")) _player.StartPaused = !G.Bool("playback.autoplay");
        if (All("playback.stopeach")) _player.StopAfterEach = G.Bool("playback.stopeach");
        if (key == "playback.repeat")
        {
            var repeat = G.Get("playback.repeat");
            _player.Loop = _settings.Loop = repeat.Contains("All", StringComparison.OrdinalIgnoreCase);
            _player.RepeatOne = _settings.RepeatOne = repeat.Contains("One", StringComparison.OrdinalIgnoreCase);
        }
        if (All("playback.shuffle")) _player.ShuffleMode = G.Bool("playback.shuffle");
        if (key == "playback.shuffle" && G.Bool("playback.shuffle")) _player.Shuffle();
        if (All("playback.repeat") || All("playback.shuffle")) UpdateModeButtons();

        if (All("video.aspect") && key != null) { _settings.Video.Aspect = RatioIndex(G.Get("video.aspect")); ApplyVideoView(); }
        if (All("video.crop") && key != null) { _settings.Video.Crop = RatioIndex(G.Get("video.crop")); ApplyVideoView(); }
        if (All("video.screensaver")) Native.KeepDisplayOn(_player.State == PlaybackState.Playing && Video.HasVideo && G.Bool("video.screensaver"));

        if (All("library.folder")) PlayerService.RecurseFolders = !G.Get("library.folder").Contains("only", StringComparison.OrdinalIgnoreCase)
            && !G.Get("library.folder").StartsWith("This", StringComparison.OrdinalIgnoreCase);
        if (All("library.hidden")) PlayerService.IncludeHidden = G.Bool("library.hidden");
        if (All("library.metadata"))
        {
            MediaTags.Enabled = G.Get("library.metadata") != "Never";
            if (key != null && _libMode != LibMode.Closed) RenderLibrary();
        }
        if (key == "library.medialib")
            SetLibraryMode(G.Bool("library.medialib") && _settings.Library.Open ? LibMode.Docked : LibMode.Closed, persist: false);
        // "Scan library folders on startup": the music folders are read once the window is idle, not on first visit.
        if (key == null && G.Bool("library.scanstartup") && _settings.Library.MusicFolders.Count > 0)
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => MusicFiles());

        if (key is null or "general.log" or "general.logfile" or "general.logdetail" or "general.minorwarnings" or "general.logformat")
        {
            var detail = G.Get("general.logdetail");
            var level = detail.StartsWith("Everything", StringComparison.Ordinal) ? LibVLCSharp.Shared.LogLevel.Debug
                : detail.Contains("warnings", StringComparison.Ordinal) ? LibVLCSharp.Shared.LogLevel.Warning
                : LibVLCSharp.Shared.LogLevel.Error;
            // Minor warnings: one level more (errors gain warnings, warnings gain notices).
            if (G.Bool("general.minorwarnings") && level != LibVLCSharp.Shared.LogLevel.Debug) level--;
            _player.SetLogFile(G.Bool("general.log") ? LogPath() : null, level, G.Get("general.logformat") == "HTML");
        }
        if (All("general.stats") && key != null && !G.Bool("general.stats") && _settings.Playback.ShowStatistics)
        {
            _settings.Playback.ShowStatistics = false;
            SetStatisticsVisible(false);
        }

        if (All("performance.priority") || All("performance.realtime")) ApplyPriority();

        if (key is "audio.normalize" or "audio.target" or "audio.night" or "audio.spatial" or "audio.spatialmode"
            or "audio.widen" or "audio.replaygain" or "audio.replaypreamp") ApplyAudioChain();
        if (key is "audio.speakers" or "audio.spatial" or "audio.spatialmode") ApplyStereo();
        ApplyBehaviour(key);
        if (key != null && IsMediaOptionKey(key)) ScheduleReload();
    }

    private static int RatioIndex(string value) => Math.Max(0, Array.IndexOf(RatioNames, value));

    private string LogPath()
    {
        var path = G.Get("general.logfile");
        if (!string.IsNullOrWhiteSpace(path)) return path;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VlcRedesign");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, G.Get("general.logformat") == "HTML" ? "vlc-log.html" : "vlc-log.txt");
    }

    private void ApplyPriority()
    {
        try
        {
            var level = G.Num("performance.priority");
            Process.GetCurrentProcess().PriorityClass = G.Bool("performance.realtime") ? ProcessPriorityClass.High
                : level >= 2 ? ProcessPriorityClass.High : level >= 1 ? ProcessPriorityClass.AboveNormal
                : level <= -1 ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>
    /// The audio effect chain after the equalizer, from the panel (compressor, spatializer, stereo widener, 2 Pass) and
    /// Settings (normalize, night mode, spatial audio, widen, ReplayGain). Applied straight to libVLC's audio output and
    /// live: libVLC 3 never passes per-item audio options to its output. Order: widener, spatializer, headphone,
    /// compressor, then volume normalization last so it levels what the others produce.
    /// </summary>
    private void ApplyAudioChain()
    {
        var au = _settings.Audio;
        var filters = new List<string>();
        var v = new List<(string Name, object Value)> { ("equalizer-2pass", au.TwoPass) };
        if (au.Widener || G.Bool("audio.widen"))
        {
            filters.Add("stereo_widen");
            v.Add(("stereowiden-delay", au.WidenDelay));
            v.Add(("stereowiden-feedback", au.Feedback));
            v.Add(("stereowiden-crossfeed", au.Crossfeed));
            v.Add(("stereowiden-dry-mix", au.DryMix));
        }
        // Spatial audio forces stereo output (see ApplyStereo). Binaural / Ambisonics leave the rendering to libVLC's
        // binauralizer; Headphone virtualization runs the headphone filter, which places each source channel (stereo
        // or surround) as a virtual speaker.
        bool headphone = G.Bool("audio.spatial") && G.Get("audio.spatialmode").Contains("Headphone", StringComparison.OrdinalIgnoreCase);
        if (au.Spatializer)
        {
            filters.Add("spatializer");
            v.Add(("spatializer-roomsize", au.RoomSize / 10));
            v.Add(("spatializer-width", au.RoomWidth / 10));
            v.Add(("spatializer-wet", au.Wet / 10));
            v.Add(("spatializer-dry", au.Dry / 10));
            v.Add(("spatializer-damp", au.Damp / 10));
        }
        if (headphone) filters.Add("headphone");
        if (au.Compressor || G.Bool("audio.night"))
        {
            filters.Add("compressor");
            // Night mode: strong compression with make-up gain so quiet dialogue and loud effects meet. The fast attack
            // keeps transients under full scale: 10 ms let them through at +3 dBFS, 1.5 ms peaks at -5.6 (step08/trial1).
            bool night = !au.Compressor;
            v.Add(("compressor-rms-peak", night ? 0.2f : au.RmsPeak));
            v.Add(("compressor-attack", night ? 1.5f : au.Attack));
            v.Add(("compressor-release", night ? 200f : au.Release));
            v.Add(("compressor-threshold", night ? -24f : au.Threshold));
            v.Add(("compressor-ratio", night ? 8f : au.Ratio));
            v.Add(("compressor-knee", night ? 6f : au.Knee));
            v.Add(("compressor-makeup-gain", night ? 12f : au.MakeupGain));
        }
        if (G.Bool("audio.normalize"))
        {
            filters.Add("normvol");
            v.Add(("norm-max-level", (float)Math.Clamp(G.Num("audio.target", 1) * 2, 0.5, 10)));
        }
        // ReplayGain: the preamp and the output gain first, since setting the mode makes the output recompute its gain.
        // libVLC's spatializer scales its input by 0.3 (-10.5 dB) and outputs only the reverb (its Dry control has no
        // effect in 3.0.24): measured -10.4 dB on pink noise at the default Wet 4. The output gain undoes the 0.3, which
        // brings Wet 4 back to the source's level (step08/trial1, fix2).
        float makeup = au.Spatializer ? 1 / 0.3f : 1;
        var gain = G.Get("audio.replaygain");
        v.Add(("gain", makeup));
        v.Add(("audio-replay-gain-preamp", (float)G.Num("audio.replaypreamp")));
        v.Add(("audio-replay-gain-mode", gain is "Track" or "Album" ? gain.ToLowerInvariant() : "none"));
        _player.SetAudioChain(filters, v);
    }
    /// <summary>Per-item libVLC options from the Settings window, appended after the panel's own options.</summary>
    private void AddGeneralOptions(List<string> o)
    {
        var au = _settings.Audio;
        if (!G.Bool("video.enable")) o.Add(":no-video");
        if (!G.Bool("audio.enable")) o.Add(":no-audio");

        var deint = G.Get("video.deinterlace");
        if (deint is "Off" or "Disabled") o.Add(":deinterlace=0");
        else if (deint is "On" or "Enabled") o.Add(":deinterlace=1");
        var mode = G.Get("video.deintmode");
        if (!string.IsNullOrEmpty(mode) && mode != "Automatic")
            o.Add(":deinterlace-mode=" + mode.ToLowerInvariant().Replace(" (2x)", "2x").Replace("film ntsc (ivtc)", "ivtc"));

        if (!G.Bool("subtitles.enable")) o.Add(":no-spu");
        var enc = G.Get("subtitles.encoding");
        if (!string.IsNullOrEmpty(enc) && enc != "Automatic") o.Add(":subsdec-encoding=" + enc.Split(' ')[0]);
        o.Add(G.Bool("subtitles.autoload") ? ":sub-autodetect-file" : ":no-sub-autodetect-file");
        var matching = G.Get("subtitles.matching");
        int fuzzy = matching.StartsWith("Exact", StringComparison.OrdinalIgnoreCase) ? 4
            : matching.Contains("contain", StringComparison.OrdinalIgnoreCase) ? 2
            : matching.Contains("Any", StringComparison.OrdinalIgnoreCase) ? 1 : 3;
        o.Add(":sub-autodetect-fuzzy=" + fuzzy.ToString(Inv));
        var size = G.Get("subtitles.size");
        int rel = size switch { "Smaller" => 20, "Small" => 18, "Large" => 12, "Larger" => 6, "Normal" => 16, _ => 0 };
        if (rel == 0 && double.TryParse(size, System.Globalization.NumberStyles.Float, Inv, out var px) && px > 0)
            o.Add(":freetype-fontsize=" + ((int)px).ToString(Inv));
        else if (rel > 0) o.Add(":freetype-rel-fontsize=" + rel.ToString(Inv));
        if (G.Bool("subtitles.bold")) o.Add(":freetype-bold");
        o.Add(":freetype-opacity=" + ((int)Math.Round(Math.Clamp(G.Num("subtitles.opacity", 100), 0, 100) * 2.55)).ToString(Inv));
        o.Add(":freetype-outline-thickness=" + (G.Get("subtitles.outline") switch
        {
            "None" => 0, "Thin" => 2, "Thick" => 6, "Thicker" => 8, _ => 4,
        }).ToString(Inv));
        o.Add(":freetype-shadow-opacity=" + (G.Bool("subtitles.shadow") ? "128" : "0"));

        // Buffering: Normal keeps libVLC's defaults, Low halves and High triples them, Custom takes the four fields.
        var buffering = G.Get("network.buffering");
        if (buffering != "Normal")
        {
            bool custom = buffering == "Custom";
            double scale = buffering switch { "Low" => 0.5, "High" => 3, _ => 1 };
            string Cache(string k, double normal) => ((int)Math.Max(0, (custom ? G.Num(k, normal) : normal) * scale)).ToString(Inv);
            o.Add(":file-caching=" + Cache("network.local", 300));
            o.Add(":disc-caching=" + Cache("network.disc", 300));
            o.Add(":network-caching=" + Cache("network.stream", 1000));
            o.Add(":live-caching=" + Cache("network.live", 300));
        }
        if (!G.Bool("network.ipv6")) o.Add(":ipv4");
        if (G.Get("network.useragent") is { Length: > 0 } agent && !string.IsNullOrWhiteSpace(agent)) o.Add(":http-user-agent=" + agent.Trim());

        // Tracks: a quality or language chosen in the side panel wins over these defaults.
        if (_settings.Video.Resolution == 0 && G.Get("playback.quality") is var quality && quality.EndsWith('p')
            && int.TryParse(quality[..^1], NumberStyles.Integer, Inv, out var lines)) o.Add(":preferred-resolution=" + lines.ToString(Inv));
        if (LanguageCode(G.Get("playback.menulang")) is { } menu) o.Add(":menu-language=" + menu);
        var subPref = G.Get("subtitles.language");
        var subLang = subPref == "System language" ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : LanguageCode(subPref);
        if (string.IsNullOrWhiteSpace(_settings.Subtitles.Language) && subLang is { Length: 2 })
            o.Add(":sub-language=" + subLang);
        else if (string.IsNullOrWhiteSpace(_settings.Subtitles.Language) && LearnedSubtitleLanguage() is { } learned)
            o.Add(":sub-language=" + learned);
        // Track 1 is libVLC's own choice (the file's default track); 2 and up pick that track.
        if (G.Num("playback.audiotrack", 1) >= 2) o.Add(":audio-track=" + ((int)G.Num("playback.audiotrack") - 1).ToString(Inv));
        if (G.Num("playback.subtrack", 1) >= 2) o.Add(":sub-track=" + ((int)G.Num("playback.subtrack") - 1).ToString(Inv));
        if (!G.Bool("playback.precise")) o.Add(":input-fast-seek");
        var proxy = G.Get("network.proxy");
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            o.Add(":http-proxy=" + proxy.Trim());
            if (G.Get("network.proxypass") is { Length: > 0 } pass) o.Add(":http-proxy-pwd=" + pass);
        }

        var hw = G.Get("performance.hw");
        if (hw.StartsWith("Disable", StringComparison.OrdinalIgnoreCase) || hw == "Off") o.Add(":avcodec-hw=none");
        else if (hw.Contains("D3D11", StringComparison.OrdinalIgnoreCase) || hw.Contains("Direct3D 11", StringComparison.OrdinalIgnoreCase)
            || hw.Contains("Direct3D11", StringComparison.OrdinalIgnoreCase)) o.Add(":avcodec-hw=d3d11va");
        else if (hw.Contains("DXVA", StringComparison.OrdinalIgnoreCase)) o.Add(":avcodec-hw=dxva2");
        var post = G.Get("performance.postproc");
        int q = post switch { "Low" => 2, "Medium" => 4, "High" => 6, _ => int.TryParse(new string(post.Where(char.IsDigit).ToArray()), out var n) ? n : 0 };
        if (q > 0) o.Add(":postproc-q=" + Math.Clamp(q, 0, 6));
        var lf = G.Get("performance.loopfilter");
        int skip = lf.StartsWith("Non-ref", StringComparison.OrdinalIgnoreCase) ? 1 : lf.StartsWith("Bidir", StringComparison.OrdinalIgnoreCase) ? 2
            : lf.StartsWith("Non-key", StringComparison.OrdinalIgnoreCase) ? 3 : lf is "All" or "Always" ? 4 : 0;
        if (skip > 0) o.Add(":avcodec-skiploopfilter=" + skip);
        if (G.Num("performance.threads") > 0) o.Add(":avcodec-threads=" + (int)G.Num("performance.threads"));
        if (!G.Bool("performance.dropframes")) { o.Add(":no-drop-late-frames"); o.Add(":no-skip-frames"); }
        if (G.Values.ContainsKey("performance.jitter")) o.Add(":clock-jitter=" + (int)G.Num("performance.jitter", 5000));
        if (G.Get("performance.clocksync") is "Enabled" or "Disabled") o.Add(":clock-synchro=" + (G.Get("performance.clocksync") == "Enabled" ? "1" : "0"));
        if (G.Values.ContainsKey("performance.clockavg") && G.Num("performance.clockavg", 40) >= 1)
            o.Add(":cr-average=" + ((int)G.Num("performance.clockavg", 40)).ToString(Inv));

        // Advanced → extra command-line options: "--option=value" or ":option=value" become per-item options.
        foreach (var part in G.Get("general.cmdline").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (part.StartsWith("--", StringComparison.Ordinal) && part.Length > 2) o.Add(":" + part[2..]);
            else if (part.StartsWith(':') && part.Length > 1) o.Add(part);
    }

    private static readonly Dictionary<string, string> LanguageCodes = new()
    {
        ["English"] = "en", ["Deutsch"] = "de", ["Español"] = "es", ["Français"] = "fr", ["Italiano"] = "it", ["Nederlands"] = "nl",
        ["Polski"] = "pl", ["Português"] = "pt", ["Русский"] = "ru", ["Türkçe"] = "tr", ["中文"] = "zh", ["日本語"] = "ja", ["한국어"] = "ko",
    };

    /// <summary>ISO 639-1 code of a language from the Settings lists; null for "Automatic" (the file decides).</summary>
    private static string? LanguageCode(string name) => LanguageCodes.GetValueOrDefault(name);

    // ---------------------------------------------------------------- controls

    /// <summary>Skip lengths from Settings → Controls: very short (Shift), short (plain / Alt), medium (Ctrl), long (Ctrl+Alt).</summary>
    private long SkipMs(bool ctrl, bool shift, bool alt)
    {
        var key = ctrl && alt ? "controls.long" : ctrl ? "controls.medium" : shift ? "controls.veryshort" : "controls.short";
        double fallback = key switch { "controls.long" => 300, "controls.medium" => 60, "controls.veryshort" => 3, _ => 10 };
        return (long)(Math.Max(1, G.Num(key, fallback)) * 1000);
    }

    private int VolumeStep => (int)Math.Clamp(G.Num("audio.step", 5), 1, 50);

    private void WheelAction(string action, int direction)
    {
        if (G.Bool("controls.reversewheel")) direction = -direction;
        if (action.StartsWith("Volume", StringComparison.OrdinalIgnoreCase)) _player.Volume += direction * VolumeStep;
        else if (action.StartsWith("Seek", StringComparison.OrdinalIgnoreCase)) SkipBy(direction * SkipMs(false, false, false));
        else if (action.StartsWith("Zoom", StringComparison.OrdinalIgnoreCase)) { }
    }

    private void OnVideoWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control) ResizeSubtitles(Math.Sign(e.Delta));
        else WheelAction(G.Get("controls.wheel"), Math.Sign(e.Delta));
        e.Handled = true;
    }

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

    private void RunMouseAction(string action)
    {
        if (action.Contains("Play", StringComparison.OrdinalIgnoreCase)) _player.TogglePlay();
        else if (action.Contains("fullscreen", StringComparison.OrdinalIgnoreCase)) ToggleFullscreen();
        else if (action.Contains("Mute", StringComparison.OrdinalIgnoreCase)) _player.Muted = !_player.Muted;
        else if (action.Contains("controls", StringComparison.OrdinalIgnoreCase)) { if (_uiHidden) ToggleHideUi(); }
        else if (action.Contains("interface", StringComparison.OrdinalIgnoreCase) || action.Contains("Hide", StringComparison.OrdinalIgnoreCase)) ToggleHideUi();
        else if (action.Contains("Snapshot", StringComparison.OrdinalIgnoreCase)) TakeSnapshot();
    }

    private void OnVideoMouseDown(object sender, MouseButtonEventArgs e)
    {
        // A single click waits out the double-click time so a double click never also fires the single action.
        _clickTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(Native.DoubleClickMs), DispatcherPriority.Input, (_, _) =>
        {
            _clickTimer!.Stop();
            RunMouseAction(G.Get("controls.click"));
        }, Dispatcher) { IsEnabled = false };
        if (e.ClickCount >= 2)
        {
            _clickTimer.Stop();
            RunMouseAction(G.Get("controls.dblclick"));
            e.Handled = true;
        }
        else if (_player.Current != null && _panel == PanelKind.None && (!_uiHidden || G.Get("controls.click").Contains("controls", StringComparison.OrdinalIgnoreCase)))
        {
            _clickTimer.Stop();
            _clickTimer.Start();
        }
    }
}
