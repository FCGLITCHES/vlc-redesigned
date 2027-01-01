using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Statistics overlay (Ctrl+I). Samples twice a second while shown and not at all while hidden, so every count covers
/// an explicit window: from the start of the current item, or from when the overlay was opened if that was later.
/// Frame losses in the window are attributed by when they happened: within <see cref="StartupMs"/> of opening the item
/// (startup), within <see cref="SeekMs"/> of a seek (seek flush), otherwise unexpected; the same split applies to pictures
/// libVLC dropped as late (they never reach the player) and to audio buffers libVLC lost. Frames dropped because more
/// arrive than the screen can refresh (above 1×) are counted as sampling, never as loss. Decoder and renderer state
/// is what libVLC and WPF report, kept apart from what was requested.
/// </summary>
public partial class MainWindow
{
    private const int StartupMs = 3000, SeekMs = 2000, BitrateSlots = 60;

    private readonly DispatcherTimer _statsTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Grid _statsHost = null!;
    private StatsView _statsView = null!;
    private Button _statsCopy = null!;
    private bool _statsPlacePending;

    // The measurement window and its running totals.
    private long _statsItemTick = -1, _statsWindowTick;
    private string _statsWindowReason = "";
    private FrameCounts _statsLast;
    private long _statsStartup, _statsSeek, _statsUnexpected, _statsVlcUnexpected, _statsSampled, _statsDelivered, _statsConverted, _statsPresented;
    private long _statsAudioPlayed, _statsAudioExpected, _statsAudioUnexpected, _statsGaps, _statsGapsExpected, _gapsLast;
    // libVLC's own counters at the previous sample (late pictures, played and lost audio buffers); -1 = no sample yet.
    private long _vlcLastLate = -1, _vlcLastPlayed = -1, _vlcLastAudioLost = -1, _vlcDecodedBase = -1, _vlcDecoded = -1, _vlcLastDisplayed = -1;
    // Pictures that never reached the player (skipped inside the decoder): estimated from media time played, since
    // nothing counts them. Rebased at each seek; only a gap beyond the pictures in flight is counted.
    private long _gapTimeBase = -1, _gapSeekTick, _gapArrived, _gapCounted, _statsSkipped;
    private readonly double[] _bitrate = new double[BitrateSlots];
    private int _bitrateNext, _bitrateCount;
    private long _statsBitrateItem = -1;
    // Recent (tick, presented) pairs for the shown frame rate over about two seconds.
    private readonly Queue<(long Tick, long Presented)> _fpsSamples = new();
    private long _cpuLastTicks, _cpuLastWall;
    private double _cpu = double.NaN;
    // Overlay cost: sampling (building and handing over a snapshot) and drawing, in Stopwatch ticks.
    private readonly List<long> _statsSampleCost = [], _statsRenderCost = [];
    private int _statsCopies;

    private void InitStats()
    {
        _statsView = new StatsView();
        _statsCopy = new Button
        {
            Style = (Style)FindResource("FocusIconButton"), Content = Kit.Text("Copy diagnostics", 11.5, Kit.Fg1),
            Padding = new Thickness(12, 4, 12, 4), Height = 28, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 12, 9),
            ToolTip = "Copy build, run and playback diagnostics; a copy is also saved to the diagnostics folder",
        };
        AutomationProperties.SetName(_statsCopy, "Copy diagnostics");
        _statsCopy.Click += (_, _) => CopyDiagnostics();
        // No background on the host: only the copy button takes clicks, the rest of the overlay lets them reach the video.
        _statsHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed,
        };
        _statsHost.Children.Add(_statsView);
        _statsHost.Children.Add(_statsCopy);
        AutomationProperties.SetName(_statsHost, "Statistics");
        Grid.SetRowSpan(_statsHost, 3);
        Panel.SetZIndex(_statsHost, 5);
        Root.Children.Add(_statsHost);

        _statsTimer.Tick += (_, _) => SampleStatistics();
        // Placement follows the picture: coalesced on size, picture-size and DPI changes (and checked at each sample).
        Video.SizeChanged += (_, _) => QueueStatsPlacement();
        Video.VideoSizeChanged += (_, _) => QueueStatsPlacement();
        Root.SizeChanged += (_, _) => QueueStatsPlacement();
        DpiChanged += (_, _) => QueueStatsPlacement();
        Closed += (_, _) => _statsTimer.Stop();
    }

    private void SetStatisticsVisible(bool on)
    {
        if (on == _statsTimer.IsEnabled && on == (_statsHost.Visibility == Visibility.Visible)) return;
        if (on)
        {
            // Nothing was sampled while hidden, so the window starts now (or at the item start, if that is later).
            _player.WatchAudio = true;
            ResetStatsWindow("overlay opened");
            _statsHost.Visibility = Visibility.Visible;
            SampleStatistics();
            _statsTimer.Start();
        }
        else
        {
            _statsTimer.Stop();
            _player.WatchAudio = false;
            if (_statsHost.IsKeyboardFocusWithin) System.Windows.Input.Keyboard.Focus(this);
            _statsHost.Visibility = Visibility.Collapsed;
        }
    }

    private void ResetStatsWindow(string reason)
    {
        _statsItemTick = _player.ItemOpenedTick;
        _statsWindowTick = Environment.TickCount64;
        _statsWindowReason = reason;
        _statsLast = Video.Counts;
        _statsStartup = _statsSeek = _statsUnexpected = _statsVlcUnexpected = _statsSampled = _statsDelivered = _statsConverted = _statsPresented = 0;
        _statsAudioPlayed = _statsAudioExpected = _statsAudioUnexpected = _statsGaps = _statsGapsExpected = 0;
        _gapsLast = _player.AudioGaps;
        var vlc = _player.Current == null ? null : _player.Statistics;
        _vlcLastLate = vlc?.LostPictures ?? -1;
        _vlcLastDisplayed = vlc?.DisplayedPictures ?? -1;
        _vlcLastPlayed = vlc?.PlayedAudioBuffers ?? -1;
        _vlcLastAudioLost = vlc?.LostAudioBuffers ?? -1;
        _vlcDecodedBase = vlc?.DecodedVideo ?? -1;
        _vlcDecoded = -1;
        _gapTimeBase = -1;
        _statsSkipped = 0;
        _fpsSamples.Clear();
        // The bitrate history belongs to one item: cleared when the item changed, even while the overlay was hidden.
        if (reason == "item start" || _player.ItemOpenedTick != _statsBitrateItem) { _bitrateNext = _bitrateCount = 0; }
        _statsBitrateItem = _player.ItemOpenedTick;
    }

    private void SampleStatistics()
    {
        long start = Stopwatch.GetTimestamp();
        if (_statsView.LastRenderTicks > 0) Record(_statsRenderCost, _statsView.LastRenderTicks);
        long now = Environment.TickCount64;
        if (_player.ItemOpenedTick != _statsItemTick) ResetStatsWindow("item start");

        // Frame flow since the last sample, attributed to its cause.
        int cause = now - _player.ItemOpenedTick < StartupMs ? 0 : _player.LastSeekTick > 0 && now - _player.LastSeekTick < SeekMs ? 1 : 2;
        var c = Video.Counts;
        long lost = c.Lost - _statsLast.Lost;
        if (lost > 0)
        {
            if (cause == 0) _statsStartup += lost;
            else if (cause == 1) _statsSeek += lost;
            else _statsUnexpected += lost;
        }
        _statsSampled += c.UiSampled - _statsLast.UiSampled;
        long deliveredBefore = _statsLast.Delivered;
        _statsDelivered += c.Delivered - deliveredBefore;
        _statsConverted += c.Converted - _statsLast.Converted;
        _statsPresented += c.Presented - _statsLast.Presented;
        _statsLast = c;

        // libVLC's counters: pictures its video output dropped as late never reach the player, so they are losses too.
        var vlc = _player.Current == null ? null : _player.Statistics;
        if (vlc is { } st)
        {
            long late = Since(ref _vlcLastLate, st.LostPictures);
            if (cause == 0) _statsStartup += late;
            else if (cause == 1) _statsSeek += late;
            else _statsVlcUnexpected += late;
            _statsAudioPlayed += Since(ref _vlcLastPlayed, st.PlayedAudioBuffers);
            long audioLost = Since(ref _vlcLastAudioLost, st.LostAudioBuffers);
            if (cause == 2) _statsAudioUnexpected += audioLost;
            else _statsAudioExpected += audioLost;
            long gaps = _player.AudioGaps - _gapsLast;
            _gapsLast += gaps;
            if (cause == 2) _statsGaps += gaps;
            else _statsGapsExpected += gaps;
            if (_vlcDecodedBase < 0) _vlcDecodedBase = st.DecodedVideo;
            _vlcDecoded = st.DecodedVideo - _vlcDecodedBase;
            if (_player.NativeOutput)
            {
                long displayed = Since(ref _vlcLastDisplayed, st.DisplayedPictures);
                _statsDelivered += displayed;
                _statsPresented += displayed;
                CountSkipped(displayed + late, cause);
            }
            else CountSkipped(c.Delivered - deliveredBefore + late, cause);
        }
        double kbps = vlc is { } v ? v.InputBitrate * 8000 : double.NaN;
        _bitrate[_bitrateNext] = kbps;
        _bitrateNext = (_bitrateNext + 1) % BitrateSlots;
        _bitrateCount = Math.Min(BitrateSlots, _bitrateCount + 1);

        _fpsSamples.Enqueue((now, _player.NativeOutput ? vlc?.DisplayedPictures ?? 0 : c.Presented));
        while (_fpsSamples.Count > 5) _fpsSamples.Dequeue();
        SampleCpu();

        _statsView.Snapshot = BuildSnapshot(vlc, kbps, now);
        if (!_statsPlacePending) PlaceStats();
        Record(_statsSampleCost, Stopwatch.GetTimestamp() - start);
    }

    /// <summary>
    /// Media time played × the declared frame rate, less the pictures that arrived (delivered, or dropped late by libVLC):
    /// what is left was never decoded or never handed over. Only judged while playing a track with a declared rate.
    /// </summary>
    private void CountSkipped(long arrived, int cause)
    {
        if (_player.VideoTrackInfo is not { FrameRate: > 0 } track || !Video.HasVideo || _player.State != PlaybackState.Playing) return;
        long time = _player.Time;
        if (_gapTimeBase < 0 || _player.LastSeekTick != _gapSeekTick || time < _gapTimeBase)
        {
            _gapTimeBase = time;
            _gapSeekTick = _player.LastSeekTick;
            _gapArrived = _gapCounted = 0;
            return;
        }
        _gapArrived += arrived;
        // Pictures in flight (decoder output queue, the converter, our queue) and the coarse media clock.
        long tolerance = Math.Max(12, (long)(track.FrameRate / 4));
        long gap = (long)((time - _gapTimeBase) * track.FrameRate / 1000) - _gapArrived - tolerance;
        if (gap <= _gapCounted) return;
        long add = gap - _gapCounted;
        _gapCounted = gap;
        if (cause == 0) _statsStartup += add;
        else if (cause == 1) _statsSeek += add;
        else _statsSkipped += add;
    }

    /// <summary>Growth of a libVLC counter since the last sample; the first reading only sets the base.</summary>
    private static long Since(ref long last, long value)
    {
        long d = last < 0 ? 0 : Math.Max(0, value - last);
        last = value;
        return d;
    }

    private static void Record(List<long> list, long ticks)
    {
        if (list.Count >= 600) list.RemoveAt(0);
        list.Add(ticks);
    }

    private StatsSnapshot BuildSnapshot(MediaStats? vlc, double kbps, long now)
    {
        var state = _player.State;
        string stateText = _player.Current == null ? "Nothing playing" : state switch
        {
            PlaybackState.Playing => "Playing", PlaybackState.Paused => "Paused", PlaybackState.Opening => "Opening",
            PlaybackState.Ended => "Ended", PlaybackState.Error => "Error", _ => "Stopped",
        };
        var g = Video.Geometry;
        var track = _player.VideoTrackInfo;
        bool hasVideo = Video.HasVideo && g.SourceWidth > 0;
        var audio = _player.AudioTrackInfo;
        bool hasAudio = vlc is { DecodedAudio: > 0 } && audio != null;

        string? shownFps = null;
        if (state == PlaybackState.Playing && _fpsSamples.Count >= 3)
        {
            var (t0, p0) = _fpsSamples.Peek();
            var (t1, p1) = _fpsSamples.Last();
            if (t1 > t0) shownFps = ((p1 - p0) * 1000.0 / (t1 - t0)).ToString("0.0", Inv);
        }

        var history = new double[BitrateSlots];
        for (int i = 0; i < BitrateSlots; i++)
        {
            int age = BitrateSlots - 1 - i;   // newest on the right
            history[i] = age < _bitrateCount ? _bitrate[((_bitrateNext - 1 - age) % BitrateSlots + BitrateSlots) % BitrateSlots] : double.NaN;
        }

        var (decoder, detail, kind) = DecoderState(hasVideo);
        double rate = _player.Rate;
        return new StatsSnapshot
        {
            State = stateText,
            HasVideo = hasVideo,
            Resolution = hasVideo ? $"{g.SourceWidth} × {g.SourceHeight}" : null,
            Codec = track?.Codec,
            Output = _player.NativeOutput ? "Native output · no CPU frame conversion" : hasVideo ? (g.OutputWidth != g.SourceWidth || g.OutputHeight != g.SourceHeight
                ? $"converted at {g.OutputWidth} × {g.OutputHeight} for display" : "converted at full size") : null,
            SourceFps = track is { FrameRate: > 0 } t ? t.FrameRate.ToString(t.FrameRate % 1 == 0 ? "0" : "0.##", Inv) : null,
            ShownFps = shownFps,
            Rate = rate.ToString("0.##", Inv) + "×",
            BitrateKbps = kbps,
            BitrateHistory = history,
            Delivered = _statsDelivered,
            Converted = _statsConverted,
            Presented = _statsPresented,
            Startup = _statsStartup,
            Seek = _statsSeek,
            Unexpected = _statsUnexpected,
            Sampled = _statsSampled,
            LibVlcLate = _statsVlcUnexpected,
            Skipped = _statsSkipped,
            Decoder = decoder,
            DecoderDetail = detail,
            DecoderKind = kind,
            Renderer = _player.NativeOutput ? "VLC native · Direct3D 11" : RendererText(),
            CpuPercent = _cpu,
            Memory = PrivateBytes() is long bytes and > 0 ? $"{bytes / 1048576.0:0} MB" : null,
            HasAudio = hasAudio,
            AudioFormat = audio == null ? null
                : $"{audio.Codec} · {audio.Rate / 1000.0:0.#} kHz · {(audio.Channels == 1 ? "mono" : audio.Channels == 2 ? "stereo" : audio.Channels + " ch")}",
            AudioPlayed = _statsAudioPlayed,
            AudioLost = _statsAudioUnexpected,
            AudioLostExpected = _statsAudioExpected,
            AudioGaps = _statsGaps,
            AudioGapsExpected = _statsGapsExpected,
            Window = $"Since {_statsWindowReason} · {ShortDuration(now - _statsWindowTick)}",
        };
    }

    /// <summary>The decoder libVLC reported for this item; requested state is labelled as such, never as observed.</summary>
    private (string Title, string? Detail, DecoderKind Kind) DecoderState(bool hasVideo)
    {
        if (_player.Current == null || !hasVideo && _player.State != PlaybackState.Opening) return ("Decoder: no video", null, DecoderKind.Unknown);
        if (_player.ObservedHardwareDecoder is { } hw)
        {
            // "D3D11VA (NVIDIA GeForce RTX 3060 Laptop GPU, vendor 10de(NVIDIA), device 2560, revision a1)"
            int open = hw.IndexOf(" (", StringComparison.Ordinal);
            string api = open > 0 ? hw[..open] : hw;
            string adapter = open > 0 ? hw[(open + 2)..].Split(',')[0].TrimEnd(')') : "adapter not reported";
            return ($"Hardware decode · {api}", $"{adapter} · reported by libVLC", DecoderKind.Hardware);
        }
        if (!_player.HardwareRequested) return ("Software decode", "hardware decoding is off for this item", DecoderKind.Software);
        // libVLC names the hardware decoder before the first picture; pictures without that report were decoded in software.
        if (hasVideo) return ("Software decode", "hardware was requested; libVLC reported no hardware decoder", DecoderKind.Software);
        return ("Decoder: checking", "waiting for libVLC's report", DecoderKind.Unknown);
    }

    private static string RendererText()
    {
        int tier = RenderCapability.Tier >> 16;
        bool forcedSoftware = RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly;
        string mode = forcedSoftware ? "software (forced in settings)" : tier switch { 2 => "hardware", 1 => "partly hardware", _ => "software" };
        return $"WPF {mode} composition · render tier {tier}";
    }

    // ------------------------------------------------------------------ placement

    private void QueueStatsPlacement()
    {
        if (_statsPlacePending || _statsHost == null || !_statsTimer.IsEnabled) return;
        _statsPlacePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _statsPlacePending = false;
            PlaceStats();
        });
    }

    /// <summary>
    /// Top-left of the picture itself (inside letterbox bars), clear of the subtitles at the bottom. When the picture is
    /// too small for the full overlay (the mini player, a small window) only the compact strip is shown.
    /// </summary>
    private void PlaceStats()
    {
        if (!_statsTimer.IsEnabled) return;
        bool area = Video.IsVisible && Video.ActualWidth > 1 && Video.ActualHeight > 1;
        var target = area ? Visibility.Visible : Visibility.Collapsed;
        if (_statsHost.Visibility != target) _statsHost.Visibility = target;
        if (!area) return;
        var whole = new Rect(0, 0, Video.ActualWidth, Video.ActualHeight);
        var picture = Video.HasVideo ? Video.PictureBounds : whole;
        picture.Intersect(whole);
        if (picture.IsEmpty || picture.Width < 1 || picture.Height < 1) picture = whole;
        // Keep a band at the bottom free for subtitles (about a fifth of the picture).
        bool compact = picture.Width < StatsView.FullWidth + 32 || picture.Height * 0.8 < _statsView.FullHeight + 16;
        _statsView.Compact = compact;
        _statsCopy.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        var origin = Video.TranslatePoint(picture.TopLeft, Root);
        double inset = compact ? 8 : 16;
        var margin = new Thickness(Math.Round(origin.X + inset), Math.Round(origin.Y + inset), 0, 0);
        if (_statsHost.Margin != margin) _statsHost.Margin = margin;
        int z = MiniVideo ? 24 : 5;
        if (Panel.GetZIndex(_statsHost) != z) Panel.SetZIndex(_statsHost, z);
    }

    // ------------------------------------------------------------------ process measurements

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

    // ------------------------------------------------------------------ diagnostics text

    private void CopyDiagnostics()
    {
        if (_statsTimer.IsEnabled) SampleStatistics();
        string text = DiagnosticsText();
        _statsCopies++;
        // The detailed copy outlives the clipboard: also saved under the settings folder (newest 20 kept) and traced.
        string? saved = null;
        try
        {
            var dir = Path.Combine(AppSettings.Folder, "diagnostics");
            Directory.CreateDirectory(dir);
            saved = Path.Combine(dir, $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
            File.WriteAllText(saved, text);
            foreach (var old in new DirectoryInfo(dir).GetFiles("diagnostics-*.txt").OrderByDescending(f => f.Name).Skip(20)) old.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { saved = null; }
        Diagnostics.Note("diagnostics copied" + (saved != null ? " saved=" + saved : "") + Environment.NewLine + text);
        try
        {
            Clipboard.SetText(text);
            ShowOsd(saved != null ? "Diagnostics copied (also saved to file)" : "Diagnostics copied");
        }
        catch (ExternalException)
        {
            ShowOsd(saved != null ? "Clipboard busy: diagnostics saved to file" : "Couldn't copy diagnostics");
        }
    }

    private string DiagnosticsText()
    {
        var sb = new StringBuilder();
        void Line(string s) => sb.AppendLine(s);
        var asm = Assembly.GetEntryAssembly();
        string version = asm?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? asm?.GetName().Version?.ToString() ?? "?";
        string exe = Environment.ProcessPath ?? "?";
        using var self = Process.GetCurrentProcess();
        Line("VLC Redesign diagnostics");
        Line(FormattableString.Invariant($"Build: {version} · {exe} · written {(File.Exists(exe) ? File.GetLastWriteTimeUtc(exe).ToString("yyyy-MM-dd HH:mm:ss") + " UTC" : "?")}"));
        Line(FormattableString.Invariant($"Run: pid {Environment.ProcessId} · started {self.StartTime:yyyy-MM-dd HH:mm:ss} · copied {DateTime.Now:yyyy-MM-dd HH:mm:ss}"));
        Line($"Logs: trace {Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") ?? "off"} · libVLC log {Environment.GetEnvironmentVariable("VLC_REDESIGN_LOG") ?? "off"} · settings {AppSettings.Folder}");
        Line($"Runtime: libVLC {_player.LibVlcVersion} · {RuntimeInformation.FrameworkDescription} · {RuntimeInformation.OSDescription} · {Environment.ProcessorCount} logical CPUs");
        var dpi = VisualTreeHelper.GetDpi(this);
        Line(FormattableString.Invariant($"Display: {RendererText()} · DPI scale {dpi.DpiScaleX:0.##} · window {ActualWidth:0} × {ActualHeight:0} · fullscreen {_fullscreen}"));

        var s = _statsView.Snapshot;
        Line($"Media: {(_player.Current is { } cur ? Path.GetFileName(cur) : "none")} · {s.State} at {s.Rate} · {Clock(_time)} / {Clock(_length)}");
        if (s.HasVideo)
        {
            var g = Video.Geometry;
            Line($"Video: {s.Codec ?? "codec unavailable"} {g.SourceWidth} × {g.SourceHeight} · source {s.SourceFps ?? "Unavailable"} fps · shown {s.ShownFps ?? "Unavailable"} fps (presented frames over ~2 s) · converted {g.OutputWidth} × {g.OutputHeight}");
        }
        else Line("Video: none shown");
        Line($"Decoder (observed): {s.Decoder}{(s.DecoderDetail != null ? " · " + s.DecoderDetail : "")}");
        Line($"Decoder (requested): {(_player.HardwareRequested ? "hardware (d3d11va)" : "software")}");
        Line($"Window: {s.Window} (resets on a new item and when the overlay opens; startup = first {StartupMs / 1000} s of an item, seek flush = {SeekMs / 1000} s after a seek)");
        Line($"Frames in window: delivered by libVLC {s.Delivered} · converted {s.Converted} · presented {s.Presented} (handed to WPF; the screen refresh itself is not observed)");
        Line($"libVLC decoded counter in window: {(_vlcDecoded < 0 ? "Unavailable" : _vlcDecoded)} (libVLC's own count; in testing it ran at about twice the delivered pictures, so it is not shown as a frame count)");
        Line($"Frame losses in window: dropped in the player {s.Unexpected} · late in libVLC {s.LibVlcLate} · never delivered (estimated from media time × frame rate) {s.Skipped} · seek flush {s.Seek} · startup {s.Startup} (all sources) · sampled to refresh (not loss) {s.Sampled}");
        var c = Video.Counts;
        Line($"Pipeline totals since start: converted {c.Converted} presented {c.Presented} vlcDropped {c.VlcDropped} discarded {c.Discarded} superseded {c.Superseded} missed {c.Missed} uiReplaced {c.UiReplaced} uiSampled {c.UiSampled}");
        if (_player.Current != null && _player.Statistics is { } st)
            Line(FormattableString.Invariant($"Bitrate: input {st.InputBitrate * 8000:0} kb/s · demux {st.DemuxBitrate * 8000:0} kb/s · read {st.ReadBytes / 1048576.0:0.0} MB"));
        else Line("Bitrate: Unavailable");
        Line(s.HasAudio ? $"Audio: {s.AudioFormat} · buffers played {s.AudioPlayed} · lost {s.AudioLost} unexpected, {s.AudioLostExpected} at startup or seek · gaps (silence played or buffers flushed, from libVLC's log) {s.AudioGaps} unexpected, {s.AudioGapsExpected} at startup or seek (window)" : "Audio: none decoded");
        Line(FormattableString.Invariant($"Process: CPU {(double.IsFinite(s.CpuPercent) ? s.CpuPercent.ToString("0.0") + "%" : "Unavailable")} of all cores · {s.Memory ?? "Unavailable"} private · {GC.GetTotalMemory(false) >> 20} MB managed"));
        Line("Overlay cost: " + StatsCostText());
        return sb.ToString();
    }

    private string StatsCostText()
    {
        static string P(List<long> l)
        {
            if (l.Count == 0) return "n/a";
            var a = l.OrderBy(x => x).ToArray();
            double Ms(long t) => t * 1000.0 / Stopwatch.Frequency;
            return FormattableString.Invariant($"p50 {Ms(a[a.Length / 2]):0.000} p95 {Ms(a[(int)(a.Length * 0.95)]):0.000} max {Ms(a[^1]):0.000} ms (n={a.Length})");
        }
        return $"sample {P(_statsSampleCost)} · render {P(_statsRenderCost)}";
    }

    /// <summary>One-line state for test scripts.</summary>
    private string StatsStateText()
    {
        var s = _statsView.Snapshot;
        return $"shown={_statsHost.Visibility == Visibility.Visible} timer={_statsTimer.IsEnabled} compact={_statsView.Compact} margin={_statsHost.Margin} " +
               $"state={s.State} video={s.HasVideo} res=\"{s.Resolution}\" codec={s.Codec} srcFps={s.SourceFps} shownFps={s.ShownFps} rate={s.Rate} " +
               FormattableString.Invariant($"kbps={s.BitrateKbps:0} delivered={s.Delivered} converted={s.Converted} presented={s.Presented} vlcDecoded={_vlcDecoded} ") +
               $"startup={s.Startup} seek={s.Seek} unexpected={s.Unexpected} sampled={s.Sampled} vlcLate={s.LibVlcLate} skipped={s.Skipped} " +
               $"decoder=\"{s.Decoder}\" detail=\"{s.DecoderDetail}\" requestedHw={_player.HardwareRequested} " +
               FormattableString.Invariant($"cpu={s.CpuPercent:0.0} mem=\"{s.Memory}\" ") +
               $"audio={s.HasAudio} fmt=\"{s.AudioFormat}\" played={s.AudioPlayed} lost={s.AudioLost} lostExpected={s.AudioLostExpected} gaps={s.AudioGaps} gapsExpected={s.AudioGapsExpected} window=\"{s.Window}\" copies={_statsCopies} cost=[{StatsCostText()}]";
    }
}
