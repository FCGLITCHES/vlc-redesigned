using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Changes made while watching: a part that repeats (A-B), the size and height of the subtitles, their lines on the
/// seek bar, subtitles found online, and playing on a device of the network.
/// </summary>
public partial class MainWindow
{
    private void InitWatching()
    {
        _player.TimeChanged += (_, t) => KeepInLoop(t);
        _player.CurrentChanged += (_, _) =>
        {
            if (_player.LastReason is not PlayReason.Reload) ClearAbLoop();
            _online = [];
            _onlineNote = OnlineHint;
            _onlineStop?.Cancel();
            _cuesFor = null;
            Seek.Cues = [];
            Dispatcher.BeginInvoke(RefreshCues);
        };
        _player.LengthChanged += (_, _) => { _cuesFor = null; RefreshCues(); ShowLoopRange(); };
        _player.TracksChanged += (_, _) => Dispatcher.BeginInvoke(RefreshCues);
        _player.StateChanged += (_, s) =>
        {
            if (s != PlaybackState.Playing) return;
            ApplySubtitlePlace();
            RefreshCues();
            OfferOnlineSubtitles();
        };
        _player.RenderersChanged += (_, _) => UpdateCastButton();
        ApplySubtitlePlace();
    }

    // ---------------------------------------------------------------- A-B loop

    private const long ShortestLoop = 500;
    private long? _loopStart, _loopEnd;
    private long _loopJump;

    /// <summary>First press: the start. Second: the end, and the part repeats. Third: off.</summary>
    private void ToggleAbLoop()
    {
        Usage.Count("ab-loop");
        if (_player.Current == null || _length <= 0) return;
        if (!_player.IsSeekable) { ShowOsd("This media can't be looped"); return; }
        if (_loopStart is not { } a) { _loopStart = _time; ShowOsd($"Loop starts at {FormatTime(_time, _length)} · press again at the end"); }
        else if (_loopEnd != null) { ClearAbLoop(); ShowOsd("Loop off"); }
        else
        {
            long b = _time;
            if (b < a) (a, b) = (b, a);
            if (b - a < ShortestLoop) { ShowOsd("The loop needs at least half a second"); return; }
            _loopStart = a;
            // libVLC reports the time about four times a second: an end too close to the file's own would run past it.
            _loopEnd = Math.Min(b, Math.Max(a + ShortestLoop, _length - 700));
            ShowOsd($"Looping {FormatTime(a, _length)} – {FormatTime(b, _length)}");
            _player.SeekTo(a);
        }
        ShowLoopRange();
    }

    private void ClearAbLoop()
    {
        if (_loopStart == null) return;
        _loopStart = _loopEnd = null;
        ShowLoopRange();
    }

    private void KeepInLoop(long time)
    {
        if (_loopStart is not { } a || _loopEnd is not { } b || Reversing || Seek.IsDragging || _player.State != PlaybackState.Playing) return;
        // Seeking takes a moment; the old time keeps arriving until it is done.
        if (time < b || Environment.TickCount64 - _loopJump < 400) return;
        _loopJump = Environment.TickCount64;
        Diagnostics.Note($"loop back from {time} to {a}");
        _player.SeekTo(a);
    }

    private void ShowLoopRange()
    {
        Seek.Loop = _loopStart is { } a && _length > 0 ? ((double)a / _length, _loopEnd is { } b ? (double)b / _length : null) : null;
        if (_czButtons.TryGetValue("abloop", out var button) && button.Content is SvgIcon icon)
        {
            icon.Glyph = _loopStart != null ? "ui-ab-loop-active" : "ui-ab-loop";
            button.ToolTip = _loopEnd != null ? "Stop the loop" : _loopStart != null ? "End the loop here" : "A-B loop";
        }
    }

    // ---------------------------------------------------------------- subtitle size and height

    private static readonly int[] SubtitleSizes = [25, 50, 75, 80, 90, 100, 110, 120, 130, 150, 175, 200, 250, 300, 400, 500];

    private void ResizeSubtitles(int direction)
    {
        int now = (int)G.Num("subtitles.scale", 100);
        int next = direction == 0 ? 100
            : direction > 0 ? SubtitleSizes.FirstOrDefault(s => s > now, SubtitleSizes[^1])
            : SubtitleSizes.LastOrDefault(s => s < now, SubtitleSizes[0]);
        G.Set("subtitles.scale", next);
        ApplySubtitlePlace();
        ShowOsd($"Subtitle size {next}%");
    }

    /// <summary>Moves the subtitles by 1% of the picture's height (up for a positive step).</summary>
    private void MoveSubtitles(int step)
    {
        int next = step == 0 ? 0 : Math.Clamp((int)G.Num("subtitles.raise") + step, -10, 90);
        G.Set("subtitles.raise", next);
        ApplySubtitlePlace();
        ShowOsd(next == 0 ? "Subtitles in their normal place" : $"Subtitles {(next > 0 ? "raised" : "lowered")} {Math.Abs(next)}%");
    }

    private void ApplySubtitlePlace()
    {
        int scale = (int)Math.Clamp(G.Num("subtitles.scale", 100), 25, 500);
        if (_player.SubtitleScale != scale) _player.SubtitleScale = scale;
        // The margin is measured in lines of the video output: the window's on the GPU route, the video's on the other.
        double height = _player.NativeOutput ? Video.ActualHeight * Dpi() : _player.VideoTrackInfo is { Height: > 0 } t ? t.Height : Video.ActualHeight * Dpi();
        int margin = (int)Math.Round(G.Num("subtitles.raise") / 100 * height);
        if (_player.SubtitleMargin != margin) _player.SubtitleMargin = margin;
    }

    private double Dpi() => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1;

    private void CycleSubtitles()
    {
        var tracks = _player.SubtitleTracks;
        if (tracks.Count < 2) { ShowOsd("No subtitles"); return; }
        int at = tracks.ToList().FindIndex(t => t.Id == _player.SubtitleTrack);
        var next = tracks[(at + 1) % tracks.Count];
        PickSubtitle(next.Id);
        ShowOsd(next.Id < 0 ? "Subtitles off" : "Subtitles: " + next.Name);
    }

    private void CycleAudio()
    {
        var tracks = _player.AudioTracks.Where(t => t.Id >= 0).ToList();
        if (tracks.Count < 2) { ShowOsd("Only one audio track"); return; }
        var next = tracks[(tracks.FindIndex(t => t.Id == _player.AudioTrack) + 1) % tracks.Count];
        _player.AudioTrack = next.Id;
        ShowOsd("Audio: " + next.Name);
    }

    private void NudgeDelay(bool audio, int ms)
    {
        if (_player.Current == null) return;
        long now = audio ? _player.AudioDelay += ms : _player.SubtitleDelay += ms;
        ShowOsd($"{(audio ? "Audio" : "Subtitle")} delay {now:+0;-0;0} ms");
        if (!audio) { _cuesFor = null; RefreshCues(); }
    }

    private void CycleView(bool crop)
    {
        int next = ((crop ? _settings.Video.Crop : _settings.Video.Aspect) + 1) % RatioNames.Length;
        if (crop) _settings.Video.Crop = next;
        else _settings.Video.Aspect = next;
        ApplyVideoView();
        ShowOsd($"{(crop ? "Crop" : "Aspect ratio")}: {RatioNames[next]}");
    }

    // ---------------------------------------------------------------- the language the user picks

    /// <summary>
    /// A subtitle chosen by hand. Its language counts once per video, and every pick fades the earlier ones, so a few
    /// films watched in one language make it the one that shows by itself (see <see cref="LearnedSubtitleLanguage"/>).
    /// </summary>
    private void PickSubtitle(int id)
    {
        _player.SubtitleTrack = id;
        _cuesFor = null;
        Dispatcher.BeginInvoke(RefreshCues);
        if (id >= 0 && _player.Current is { } item && _pickedFor != item && _player.SubtitleLanguages.TryGetValue(id, out var language))
        {
            _pickedFor = item;
            var picks = _settings.SubtitlePicks;
            foreach (var key in picks.Keys.ToList()) picks[key] *= 0.9;
            picks[language] = picks.GetValueOrDefault(language) + 1;
            UpdateMediaOptions(); // the next video opens with what was learned
            Diagnostics.Note(FormattableString.Invariant($"subtitle language picked {language}: {picks[language]:0.00}"));
        }
    }

    private string? _pickedFor;

    /// <summary>The language picked by hand in about three videos lately; null until then.</summary>
    private string? LearnedSubtitleLanguage()
    {
        var best = _settings.SubtitlePicks.OrderByDescending(p => p.Value).FirstOrDefault();
        return best.Value >= 2.5 ? best.Key : null;
    }

    // ---------------------------------------------------------------- subtitle lines on the seek bar

    private IReadOnlyList<SubtitleCue> _cues = [];
    private string? _cuesFor;

    private void RefreshCues()
    {
        var file = _settings.Playback.SubtitleLines && _length > 0 ? ShownSubtitleFile() : null;
        if (file == null)
        {
            _cuesFor = null;
            _cues = [];
            if (Seek.Cues.Count > 0) Seek.Cues = [];
            return;
        }
        if (_cuesFor == file) return;
        _cuesFor = file;
        long length = _length, delay = _player.SubtitleDelay;
        Task.Run(() => SubtitleCues.Read(file)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (_cuesFor != file || t.IsFaulted) return;
            _cues = delay == 0 ? t.Result : t.Result.Select(c => c with { Start = c.Start + delay, End = c.End + delay }).ToList();
            Seek.Cues = _cues.Select(c => ((double)c.Start / length, (double)c.End / length)).ToList();
            Diagnostics.Note($"subtitle lines on the bar: {_cues.Count} from {Path.GetFileName(file)}");
        }));
    }

    /// <summary>
    /// The file behind the subtitle on screen; null for one inside the video. libVLC lists the video's own tracks first,
    /// then the files: those it found beside the video, then those attached or added.
    /// </summary>
    private string? ShownSubtitleFile()
    {
        int shown = _player.SubtitleTrack;
        if (shown < 0 || _player.Current is not { } item) return null;
        var tracks = _player.SubtitleTracks.Where(t => t.Id >= 0).ToList();
        int at = tracks.FindIndex(t => t.Id == shown);
        var files = new List<string>();
        if (!IsUrl(item) && G.Bool("subtitles.autoload") && Path.GetDirectoryName(item) is { } folder && Directory.Exists(folder))
        {
            try
            {
                var stem = Path.GetFileNameWithoutExtension(item);
                files.AddRange(Directory.EnumerateFiles(folder).Where(f => Path.GetFileName(f).StartsWith(stem, StringComparison.OrdinalIgnoreCase)
                    && MediaFormats.IsSubtitle(f) && !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (_settings.ExtraSubtitles.TryGetValue(item, out var extra)) files.AddRange(extra.Where(File.Exists));
        files.AddRange(_player.ExternalSubtitles);
        files = files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int own = tracks.Count - files.Count;
        return at >= own && at - own < files.Count && own >= 0 ? files[at - own] : null;
    }

    private string? LineAt(long ms)
    {
        foreach (var cue in _cues)
            if (cue.Start <= ms && ms < cue.End) return cue.Text;
        return null;
    }

    // ---------------------------------------------------------------- subtitles found online

    private const string OnlineHint = "Search OpenSubtitles for this video";
    private IReadOnlyList<FoundSubtitle> _online = [];
    private string _onlineNote = OnlineHint;
    private CancellationTokenSource? _onlineStop;
    private string? _onlineOffered;

    private List<string> SubtitleSearchLanguages()
    {
        var wanted = new List<string>();
        void Add(string? code) { if (code is { Length: >= 2 } && !wanted.Contains(code[..2].ToLowerInvariant())) wanted.Add(code[..2].ToLowerInvariant()); }
        foreach (var typed in _settings.Subtitles.Language.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) Add(typed.Length == 2 ? typed : null);
        Add(LanguageCode(G.Get("subtitles.language")));
        Add(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        Add("en");
        return wanted;
    }

    private async void FindSubtitles(string? title = null, bool quiet = false)
    {
        if (_player.Current is not { } item) return;
        Usage.Count(quiet ? "online-subtitles.automatic" : "online-subtitles");
        _onlineStop?.Cancel();
        var stop = (_onlineStop = new CancellationTokenSource()).Token;
        _online = [];
        _onlineNote = "Searching OpenSubtitles…";
        RefreshTracksPanel();
        try
        {
            var found = await OnlineSubtitles.Search(item, title, SubtitleSearchLanguages(), stop);
            if (stop.IsCancellationRequested) return;
            _online = found;
            _onlineNote = "Nothing found. Try another title";
            Diagnostics.Note($"online subtitles: {found.Count} found, {found.Count(f => f.ThisFile)} for this file");
            // Loaded by itself only when it was made for this very file; a guess by title is the user's to make.
            if (quiet && found.FirstOrDefault(f => f.ThisFile) is { } sure) await UseSubtitle(sure, item);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            Diagnostics.Note("online subtitles: " + ex.Message);
            _onlineNote = "OpenSubtitles didn't answer. Try again later";
        }
        RefreshTracksPanel();
    }

    private void FindSubtitlesByTitle()
    {
        if (_player.Current is not { } item) return;
        var about = OnlineSubtitles.Identify(TitleText.Text is { Length: > 0 } shown ? shown : item);
        if (InputDialog.Ask(this, "Find Subtitles", "Which film or episode is this?", "For an episode, add its number: Show Name S01E02",
                "Title", about.Season is { } s ? $"{about.Title} S{s:00}E{about.Episode:00}" : about.Title, "Search") is { Length: > 0 } title) FindSubtitles(title);
    }

    private async Task UseSubtitle(FoundSubtitle found, string item)
    {
        try
        {
            var file = await OnlineSubtitles.Download(found, item, CancellationToken.None);
            // Kept with the video, so it is there the next time too.
            if (!_settings.ExtraSubtitles.TryGetValue(item, out var kept)) _settings.ExtraSubtitles[item] = kept = [];
            if (!kept.Contains(file, StringComparer.OrdinalIgnoreCase)) kept.Add(file);
            _settings.Save();
            if (_player.Current != item) return;
            _player.AddSubtitle(file);
            ShowOsd($"{found.Language} subtitles added");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Diagnostics.Note("subtitle download: " + ex.Message);
            ShowOsd("The subtitle could not be downloaded");
        }
        RefreshTracksPanel();
    }

    /// <summary>With "Find subtitles online" on: a local video that has none is looked up once it plays.</summary>
    private void OfferOnlineSubtitles()
    {
        if (!G.Bool("subtitles.online") || _player.Current is not { } item || IsUrl(item) || _onlineOffered == item || MediaFormats.IsAudio(item)) return;
        _onlineOffered = item;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            if (_player.Current == item && _player.SubtitleTracks.All(t => t.Id < 0) && Video.HasVideo) FindSubtitles(quiet: true);
        };
        wait.Start();
    }

    private void RefreshTracksPanel()
    {
        if (_panel == PanelKind.Tracks && _tracksTab == 2) Rebuild();
    }

    private List<(string Text, bool On, Action Click)> OnlineRows() =>
        _online.Take(12).Select(f => ($"{f.Language}{(f.ThisFile ? " · for this file" : "")}{(f.HearingImpaired ? " · HI" : "")} · {Path.GetFileNameWithoutExtension(f.Name)}",
            _player.ExternalSubtitles.Any(s => s.Contains($".{f.Id}.", StringComparison.Ordinal)),
            (Action)(() => { if (_player.Current is { } item) _ = UseSubtitle(f, item); }))).ToList();

    // ---------------------------------------------------------------- casting

    private void ShowCastMenu(UIElement target, PlacementMode placement)
    {
        Usage.Count("cast");
        bool looking = _player.StartDiscovery();
        Kit.ToggleMenu(target, () =>
        {
            var menu = NewMenu(target, placement, 260);
            void Fill(object? sender, EventArgs e)
            {
                menu.Items.Clear();
                menu.Items.Add(Item("This Computer", null, null, () => CastTo(null), check: _player.Renderer == null));
                menu.Items.Add(new Separator());
                foreach (var device in _player.Renderers)
                {
                    var d = device;
                    menu.Items.Add(Item(d.Name, null, null, () => CastTo(d), check: _player.Renderer?.Name == d.Name));
                }
                if (_player.Renderers.Count == 0)
                    menu.Items.Add(Placeholder(looking ? "Looking for devices…" : "Casting isn't available here"));
            }
            Fill(null, EventArgs.Empty);
            _player.RenderersChanged += Fill;
            menu.Closed += (_, _) => _player.RenderersChanged -= Fill;
            return menu;
        });
    }

    private void CastTo(LibVLCSharp.Shared.RendererItem? device)
    {
        if (device != null && !device.CanRenderVideo && Video.HasVideo) { ShowOsd($"{device.Name} plays sound only"); return; }
        _player.CastTo(device);
        ShowOsd(device == null ? "Playing on this computer" : $"Playing on {device.Name}");
    }

    private void UpdateCastButton()
    {
        if (_czButtons.TryGetValue("cast", out var button) && button.Content is SvgIcon icon)
            icon.Glyph = _player.Renderer != null ? "ui-cast-active" : "ui-cast";
    }
}
