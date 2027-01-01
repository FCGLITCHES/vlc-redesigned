using System.Windows.Threading;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Media;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Reverse playback. libVLC only plays forwards, so while reversing it stays paused and a <see cref="ReverseDecoder"/>
/// on a worker thread decodes the file backwards in chunks; the frames go through the same picture surface (colour,
/// effects, crop, rotation and zoom all apply). Each frame is shown in turn, never skipped: when decoding can't keep up
/// the reverse clock waits ("Buffering") instead. Sound stays off while reversing (there is no reversed audio).
/// Speed follows the playback speed, from 0.25x up to 1x (faster speeds reverse at 1x).
///
/// libVLC's time is only approximate while paused (it lags the picture by a frame or two) and its paused seeks land a
/// few frames off, so both hand-overs compare pictures (<see cref="PictureSignature"/>): reverse starts from the frame
/// libVLC is actually showing, and leaving reverse seeks libVLC a little early and steps it forwards until it shows the
/// last reversed frame, before playing on if it was playing. Speed, tracks and volume are never touched.
/// </summary>
public partial class MainWindow
{
    private const long NoPts = long.MinValue;
    // libVLC's time can trail its paused picture by 300 ms or more, so the search for that picture reaches further ahead.
    private const int MatchBehind = 6, MatchAhead = 24;  // frames (at least 200 / 800 ms) searched around libVLC's time
    private const double MatchLimit = 2;        // signature distance still counted as the same picture
    private const double RestoreLimitMs = 4000; // longest hand-back before settling for where libVLC is
    private const int MaxRestoreSeeks = 8;

    private readonly record struct KnownFrame(long Pts, double Ms, byte[] Sig);

    private sealed class ReverseSession(ReverseDecoder decoder, bool wasPlaying)
    {
        public readonly ReverseDecoder Decoder = decoder;
        public readonly bool WasPlaying = wasPlaying;
        public CancellationTokenSource Cancel = new();
        public Thread? Worker;
        public BlockingCollection<List<ReverseFrame>> Chunks = new(1);
        public readonly Queue<ReverseFrame> Frames = new();
        public ReverseFrame? Shown;
        public double ShownMs, NewerMs;   // the picture on screen, and the one before it (one frame forwards)
        public long ShownPts = NoPts, NewerPts = NoPts;
        public double Clock;              // media time, running backwards
        public long LastTick;
        public bool Paused, Ended;
        public bool StepMode;             // started with Shift+E: Space plays forwards from the picture
        public bool WaitCounted;
        public int Steps;                 // frames to show while paused (Shift+E)
        public long WaitSince;
        public int Rebases, Waits;
        public string? Failed;
        // Every frame decoded, by signature (lock it): how the hand-back recognises libVLC's picture.
        public readonly List<KnownFrame> Known = [];
        // The worker's verdict on which frame libVLC was showing at the start (under the Known lock).
        public bool HasMatch;
        public long MatchedPts;
        public double MatchedMs, MatchDistance = -1;
    }

    // Handing the picture back to libVLC after reverse.
    private sealed class Restore(ReverseSession session, long targetPts, double targetMs, byte[]? sig, bool play)
    {
        public readonly ReverseSession Session = session;
        public readonly long TargetPts = targetPts;
        public readonly double TargetMs = targetMs;
        public readonly byte[]? Sig = sig;
        public readonly bool Play = play;
        public double SeekMs, Offset;     // where the last seek was aimed, and how far past that it landed
        public bool AfterSeek, StepsOvershoot;
        public byte[]? BeforeSeek, Held;  // libVLC's picture before the last seek; a repeat of it held back
        // The closest seeks landing before and after the frame (where aimed, where landed); Final: the last seek, to
        // the nearer of them.
        public (double SeekMs, double LandedMs)? Low, High;
        public bool Final;
        public double LastMs;             // the last picture recognised
        public long Seen, Since, Started;
        public long Landed = NoPts;
        public int Steps, Seeks;
        // How long without a new picture means a seek landed on the one already shown: twice the slowest seek seen so
        // far, from 500 ms until one is seen.
        public double QuietMs = 500;
        public bool QuietKnown;
    }

    private ReverseSession? _rev;
    private Restore? _restore;

    /// <summary>Test runs: the frame number (fixture barcode) of every reversed picture shown, in order.</summary>
    internal List<int>? ReverseBarcodes;

    internal bool Reversing => _rev != null;
    internal bool Restoring => _restore != null;

    private void InitReverse()
    {
        Closing += (_, _) =>
        {
            StopReverse(restore: false);
            if (_restore is { } r) FinishRestore(r, "closing", play: false);
        };
    }

    private void SetReverse(bool on)
    {
        if (on) StartReverse(paused: false);
        else StopReverse(restore: true);
    }

    /// <summary>Shift+E: one frame back. Starts reverse paused, or steps it when already reversing.</summary>
    private void PreviousFrame()
    {
        Usage.Count("previous-frame");
        if (_rev is { } s)
        {
            s.Paused = true;
            s.Steps++;
            ArmReverseTick();
            return;
        }
        if (StartReverse(paused: true)) _rev!.Steps = 1;
    }

    /// <summary>Play in reverse, or back to forwards.</summary>
    private void ToggleReverse()
    {
        Usage.Count("reverse");
        if (_rev != null) StopReverse(restore: true);
        else StartReverse(paused: false);
    }

    private bool StartReverse(bool paused)
    {
        if (_player.NativeOutput) { ReverseAfterRouteChange(paused); return false; }
        if (_rev != null) return true;
        // Still handing the last reverse back: libVLC is paused on (or near) that frame; carry on from there.
        bool? resume = null;
        (double Ms, long Pts)? handing = null;
        if (_restore is { } r)
        {
            resume = r.Play;
            handing = (r.TargetMs, r.TargetPts);
            FinishRestore(r, "reversing again", play: false);
        }
        string? why = _player.Current == null ? "Open a video to play it in reverse"
            : !_player.IsSeekable ? "Reverse needs a seekable source (this one is live or streamed)"
            : !_player.Surface.HasVideo ? "Reverse needs a video"
            : null;
        ReverseDecoder? decoder = null;
        if (why == null)
        {
            decoder = ReverseDecoder.Open(_player.Current, out var reason);
            if (decoder == null) why = reason;
        }
        if (decoder == null)
        {
            ShowOsd(why ?? "Reverse isn't available here");
            RefreshReverseToggle();
            return false;
        }

        // Mid-restore the picture on screen is still the reversed one at the restore's target, whatever libVLC shows.
        double from = handing?.Ms ?? _player.Time;
        bool wasPlaying = resume ?? _player.State == PlaybackState.Playing;
        if (_player.State == PlaybackState.Playing) _player.SetPause(true);
        var s = new ReverseSession(decoder, wasPlaying) { Paused = paused, StepMode = paused };
        _rev = s;
        // What libVLC shows now; when it is still playing, its time and picture are a moment apart either way.
        var picture = handing == null ? _player.Surface.LibVlcSignature() : null;
        _player.Surface.BeginExternal();
        _player.ReverseTime = (long)Math.Floor(from);
        _player.Intercept = OnReverseCommand;
        Begin(s, from, handing?.Pts ?? decoder.PtsOf((long)from), picture);
        ArmReverseTick();
        Diagnostics.Note($"reverse start at {from:0.##} ms paused={paused} picture={(picture != null)} layout {decoder.Layout.Width}x{decoder.Layout.Height} pool {decoder.PoolFrames} chunk {decoder.ChunkFrames} frame {decoder.FrameMs:0.###} ms");
        if (!paused)
            ShowOsd($"Reverse {RateText((float)ReverseRate())} · sound off{(decoder.Preview ? " · 1080p preview" : "")}");
        else if (decoder.Preview) ShowOsd("Reverse · 1080p preview");
        RefreshReverseToggle();
        return true;
    }

    private DispatcherTimer? _reverseRoute;

    /// <summary>
    /// Reverse draws its frames through the app's converter, and the picture is normally on the GPU route:
    /// the item moves to the converter's route (it reopens at the same spot), and reverse starts once libVLC shows its
    /// picture there. The item stays on that route until it plays forwards again (or another one opens).
    /// </summary>
    private void ReverseAfterRouteChange(bool paused)
    {
        if (_reverseRoute != null) return;
        if (_player.Current is not { } item) { ShowOsd("Open a video to play it in reverse"); return; }
        if (!_player.IsSeekable) { ShowOsd("Reverse needs a seekable source (this one is live or streamed)"); return; }
        long at = _player.Time;
        if (!_player.HoldCallbackRoute()) return;
        ShowOsd("Preparing reverse…");
        long started = Stopwatch.GetTimestamp(), settled = 0, frames = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _reverseRoute = timer;
        timer.Tick += (_, _) =>
        {
            long now = Stopwatch.GetTimestamp();
            bool gone = _player.Current != item || _player.State is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error;
            if (gone || MsBetween(started, now) > 8000)
            {
                timer.Stop();
                _reverseRoute = null;
                if (!gone) ShowOsd("Reverse isn't available here");
                return;
            }
            // Reopened, playing or paused again, its picture on the surface and back where it was (the reopen seeks).
            bool there = !_player.NativeOutput && !_player.Settling && _player.State is PlaybackState.Playing or PlaybackState.Paused
                && _player.Surface.HasVideo && Math.Abs(_player.Time - at) < 3000;
            if (!there) { settled = 0; return; }
            if (settled == 0) { settled = now; frames = _player.Surface.FramesShown; return; }
            // A few pictures past the seek (or, paused, the one it shows), so reverse starts from what is on screen.
            if (_player.Surface.FramesShown - frames < 3 && MsBetween(settled, now) < 500) return;
            timer.Stop();
            _reverseRoute = null;
            if (StartReverse(paused) && paused) _rev!.Steps = 1;
        };
        timer.Start();
    }

    // Starts decoding backwards with the picture at `fromMs`. With `picture`, first finds which frame near `at` that is
    // and continues from the one before it; otherwise from the frames before `at` (exclusive).
    private void Begin(ReverseSession s, double fromMs, long at, byte[]? picture)
    {
        s.ShownMs = s.NewerMs = s.Clock = fromMs;
        s.ShownPts = s.NewerPts = NoPts;
        s.LastTick = Stopwatch.GetTimestamp();
        s.Ended = false;
        s.WaitSince = 0;
        var cancel = s.Cancel.Token;
        var chunks = s.Chunks;
        var decoder = s.Decoder;
        s.Worker = new Thread(() =>
        {
            bool Hand(List<ReverseFrame> chunk)
            {
                lock (s.Known)
                {
                    foreach (var f in chunk) s.Known.Add(new KnownFrame(f.Pts, f.Ms, f.Sig));
                    if (s.Known.Count > 4000) s.Known.RemoveRange(0, 1000); // the oldest entries: furthest from here
                }
                try { chunks.Add(chunk, cancel); return true; }
                catch (OperationCanceledException) { decoder.Release(chunk); return false; }
            }
            try
            {
                long before = at;
                if (picture != null)
                {
                    double atMs = decoder.MsOf(at);
                    var seen = decoder.Signatures(decoder.PtsOf(atMs - Math.Max(MatchBehind * decoder.FrameMs, 200)),
                        decoder.PtsOf(atMs + Math.Max(MatchAhead * decoder.FrameMs, 800)), cancel);
                    if (seen == null) return;
                    var known = seen.Select(f => new KnownFrame(f.Pts, f.Ms, f.Sig)).ToList();
                    int m = Match(known, picture, at, out double distance);
                    if (m >= 0)
                    {
                        lock (s.Known)
                        {
                            s.Known.AddRange(known.Skip(m));
                            s.HasMatch = true;
                            s.MatchedPts = known[m].Pts;
                            s.MatchedMs = known[m].Ms;
                            s.MatchDistance = distance;
                        }
                        Diagnostics.Note($"reverse start: libVLC shows {known[m].Pts} ({known[m].Ms:0.##} ms, distance {distance:0.##}), {m} of {known.Count} searched pictures before it");
                        before = known[m].Pts;
                    }
                    else
                    {
                        before = at - decoder.HalfFrame;
                        lock (s.Known) s.MatchDistance = distance;
                        Diagnostics.Note($"reverse start: libVLC's picture not found among {known.Count} near {atMs:0} ms (best distance {distance:0.##}); starting from its time");
                    }
                }
                else before = at - decoder.HalfFrame;
                while (true)
                {
                    var chunk = decoder.DecodeBefore(before, cancel);
                    if (chunk == null) return;
                    if (!Hand(chunk)) return;
                    if (chunk.Count == 0) return;
                    before = chunk[^1].Pts;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                s.Failed = ex.Message;
                Diagnostics.Note("reverse decode failed: " + ex);
                Dispatcher.BeginInvoke(ArmReverseTick);
                try { chunks.Add([], CancellationToken.None); } catch (InvalidOperationException) { }
            }
        }) { IsBackground = true, Name = "Reverse decode" };
        s.Worker.Start();
    }

    // The known picture closest to `sig` (ties: the one nearest `nearPts`), or -1 when none is close enough.
    private static int Match(List<KnownFrame> known, byte[] sig, long nearPts, out double distance)
    {
        int best = -1;
        distance = double.MaxValue;
        for (int i = 0; i < known.Count; i++)
        {
            double d = PictureSignature.Distance(known[i].Sig, sig);
            bool closer = d < distance - 0.05
                || (d <= distance + 0.05 && best >= 0 && Math.Abs(known[i].Pts - nearPts) < Math.Abs(known[best].Pts - nearPts));
            if (closer)
            {
                best = i;
                distance = Math.Min(d, distance);
            }
        }
        return distance <= MatchLimit ? best : -1;
    }

    // Stops the worker and drops every decoded frame except the one on screen. UI thread; waits at most for the packet
    // being decoded.
    private static void Halt(ReverseSession s)
    {
        s.Cancel.Cancel();
        s.Worker?.Join();
        while (s.Chunks.TryTake(out var chunk)) s.Decoder.Release(chunk);
        s.Decoder.Release(s.Frames);
        s.Frames.Clear();
        s.Cancel.Dispose();
        s.Cancel = new CancellationTokenSource();
        s.Chunks = new BlockingCollection<List<ReverseFrame>>(1);
    }

    /// <summary>
    /// Leaves reverse. With restore, libVLC takes over at the picture on screen (or the one after it, `newer`) and
    /// plays on if it was playing (or `play`).
    /// </summary>
    private void StopReverse(bool restore, bool newer = false, bool? play = null)
    {
        var s = _rev;
        if (s == null) return;
        _rev = null;
        DisarmReverseTick();
        _player.Intercept = null;
        s.Cancel.Cancel();
        bool useNewer = newer && s.NewerPts != NoPts;
        long pts = useNewer ? s.NewerPts : s.ShownPts;
        double ms = useNewer ? s.NewerMs : s.ShownMs;
        Diagnostics.Note($"reverse stop restore={restore} at {ms:0.##} ms pts {pts} shown={s.Decoder.Kept} decoded={s.Decoder.Decoded} seeks={s.Decoder.Seeks} rebases={s.Rebases} waits={s.Waits} cache={s.Decoder.CacheBytes >> 20} MiB match={s.MatchDistance:0.##}");
        RefreshReverseToggle();
        if (!restore)
        {
            _player.ReverseTime = null;
            _player.Surface.EndExternal();
            Dispose(s);
            return;
        }

        byte[]? sig = null;
        if (pts != NoPts)
            lock (s.Known)
                foreach (var k in s.Known)
                    if (k.Pts == pts) { sig = k.Sig; break; }
        var r = new Restore(s, pts, ms, sig, play ?? s.WasPlaying);
        _restore = r;
        _player.ReverseTime = (long)Math.Floor(ms);
        _player.AnnounceTime((long)Math.Floor(ms));
        r.Started = r.Since = Stopwatch.GetTimestamp();
        _player.Intercept = OnRestoreCommand;
        if (sig == null)
        {
            // Nothing to compare with (no frame shown yet): libVLC's seek, as close as it gets.
            _player.SeekDirect((long)Math.Floor(ms));
            FinishRestore(r, "unverified");
            return;
        }
        // libVLC hasn't moved since reverse started: it may already show this picture (reverse stopped at once).
        if (_player.Surface.LibVlcSignature() is { } now && Recognise(r, now, ms, 400)?.Pts == pts)
        {
            r.Landed = pts;
            FinishRestore(r, "already there");
            return;
        }
        // Paused seeks land a few frames either side; a little early, then frame steps forwards up to the picture.
        r.Seen = _player.Surface.FramesShown;
        SeekRestore(r, ms - 3 * s.Decoder.FrameMs);
        CompositionTarget.Rendering += RestoreTick;
    }

    // Which known frame libVLC's picture is, among those within `windowMs` of `nearMs` (libVLC can't be further off
    // than that, and a picture reverse never decoded could otherwise pass for a similar one).
    private static KnownFrame? Recognise(Restore r, byte[] picture, double nearMs, double windowMs)
    {
        lock (r.Session.Known)
        {
            var near = r.Session.Known.Where(k => Math.Abs(k.Ms - nearMs) <= windowMs).ToList();
            int i = Match(near, picture, r.TargetPts, out _);
            return i >= 0 ? near[i] : null;
        }
    }

    private void RestoreTick(object? sender, EventArgs e)
    {
        var r = _restore;
        if (r == null) return;
        long now = Stopwatch.GetTimestamp();
        if (MsBetween(r.Started, now) > RestoreLimitMs)
        {
            FinishRestore(r, "approximate (time limit)");
            return;
        }
        long frames = _player.Surface.FramesShown;
        if (frames == r.Seen)
        {
            if (MsBetween(r.Since, now) <= r.QuietMs) return;
            // The seek showed the same picture as before after all; or libVLC showed nothing (it sometimes doesn't after
            // a paused seek), and a frame step makes it.
            if (r.Held is { } held)
            {
                r.Held = null;
                Decide(r, held, now);
            }
            else Step(r, now);
            return;
        }
        r.Seen = frames;
        if (_player.Surface.LibVlcSignature() is not { } picture) return;
        // Right after a seek libVLC can show its previous picture once more; the seek's own comes next.
        if (r.AfterSeek && r.BeforeSeek != null && PictureSignature.Distance(picture, r.BeforeSeek) < 0.25 && MsBetween(r.Since, now) < 350)
        {
            r.Held = picture;
            return;
        }
        r.Held = null;
        if (r.AfterSeek)
        {
            double took = 2 * MsBetween(r.Since, now) + 50;
            r.QuietMs = Math.Clamp(r.QuietKnown ? Math.Max(r.QuietMs, took) : took, 150, 1000);
            r.QuietKnown = true;
        }
        Decide(r, picture, now);
    }

    // What libVLC shows after a seek or a frame step decides the next move: done, one more step, or another seek. Steps
    // are tried first (cheap); libVLC drops some pictures when stepping and seeking (non-reference frames, seen with
    // open-GOP H.264 and HEVC), so seeks then close in on the frame from both sides, and when it can't be shown at all
    // the nearest one that can is taken.
    private void Decide(Restore r, byte[] picture, long now)
    {
        bool afterSeek = r.AfterSeek;
        r.AfterSeek = false;
        double fm = r.Session.Decoder.FrameMs;
        var landed = afterSeek ? Recognise(r, picture, r.SeekMs, 400) : Recognise(r, picture, r.LastMs + 150, 150 + fm);
        r.Landed = landed?.Pts ?? NoPts;
        if (landed is { } l) r.LastMs = l.Ms;
        Diagnostics.Note($"reverse restore sees {(landed == null ? "?" : landed.Value.Pts.ToString())} (libVLC {_player.EngineTime} ms) {(afterSeek ? "after seeking " + r.SeekMs.ToString("0") : "after a step")} in {MsBetween(r.Since, now):0} ms");
        if (r.Landed == r.TargetPts)
        {
            FinishRestore(r, "exact");
            return;
        }
        if (landed is not { } at)
        {
            // A picture reverse never decoded: try again from a little earlier.
            Reseek(r, r.TargetMs - 2 * fm, now);
            return;
        }
        if (r.Final)
        {
            FinishRestore(r, $"nearest ({(at.Ms - r.TargetMs) / fm:+0;-0} frame)");
            return;
        }
        bool early = at.Pts < r.TargetPts;
        if (afterSeek)
        {
            if (early && (r.Low is not { } lo || r.SeekMs > lo.SeekMs)) r.Low = (r.SeekMs, at.Ms);
            if (!early && (r.High is not { } hi || r.SeekMs < hi.SeekMs)) r.High = (r.SeekMs, at.Ms);
        }
        else if (!early) r.StepsOvershoot = true; // frame steps skipped pictures
        if (early && !r.StepsOvershoot && r.Steps < 30)
        {
            Step(r, now);
            return;
        }
        double next;
        if (r.Low is { } low && r.High is { } high)
        {
            // Steps already skipped the frame: seeks rarely show it either, so they get fewer tries.
            if (high.SeekMs - low.SeekMs <= 2 || r.Seeks >= (r.StepsOvershoot ? 3 : MaxRestoreSeeks - 1))
            {
                // The frame is never shown: settle for the nearer neighbour libVLC does show.
                bool takeLow = r.TargetMs - low.LandedMs <= high.LandedMs - r.TargetMs;
                var pick = takeLow ? low : high;
                if (Math.Abs(at.Ms - pick.LandedMs) < 1)
                {
                    FinishRestore(r, $"nearest ({(at.Ms - r.TargetMs) / fm:+0;-0} frame)");
                    return;
                }
                r.Final = true;
                Reseek(r, pick.SeekMs, now, force: true);
                return;
            }
            next = (low.SeekMs + high.SeekMs) / 2;
        }
        else if (r.Low is { } onlyLow) next = onlyLow.SeekMs + (r.TargetMs - onlyLow.LandedMs);
        else next = r.High!.Value.SeekMs - (r.High.Value.LandedMs - r.TargetMs) - fm / 2;
        Reseek(r, next, now);
    }

    private void Reseek(Restore r, double ms, long now, bool force = false)
    {
        if (r.Seeks >= MaxRestoreSeeks && !force)
        {
            FinishRestore(r, "approximate");
            return;
        }
        r.Seeks++;
        SeekRestore(r, ms);
        r.Since = now;
    }

    private void SeekRestore(Restore r, double ms)
    {
        r.SeekMs = Math.Max(0, ms);
        r.AfterSeek = true;
        r.Held = null;
        r.BeforeSeek = _player.Surface.LibVlcSignature();
        _player.SeekDirect((long)r.SeekMs);
    }

    private void Step(Restore r, long now)
    {
        r.Steps++;
        r.Since = now;
        _player.NextFrameDirect();
    }

    private static double MsBetween(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    // A command during the hand-back: libVLC is where it is, and the command applies from there.
    private bool OnRestoreCommand(string command, long arg)
    {
        if (_restore is { } r) FinishRestore(r, "interrupted by " + command, play: false);
        return false;
    }

    private void FinishRestore(Restore r, string outcome, bool? play = null)
    {
        if (_restore != r) return;
        _restore = null;
        CompositionTarget.Rendering -= RestoreTick;
        _player.Intercept = null;
        _player.ReverseTime = null;
        _player.Surface.EndExternal();
        // libVLC's own clock can trail a paused picture by several frames: report the picture's time while it stays.
        if (r.Landed != NoPts) _player.PinTime((long)Math.Floor(r.Session.Decoder.MsOf(r.Landed)));
        else _player.AnnounceTime((long)Math.Floor(r.TargetMs));
        if (play ?? r.Play) _player.SetPause(false);
        Diagnostics.Note($"reverse restore {outcome}: target pts {r.TargetPts} ({r.TargetMs:0.##} ms) landed {(r.Landed == NoPts ? "?" : r.Landed.ToString())} steps={r.Steps} seeks={r.Seeks} in {MsBetween(r.Started, Stopwatch.GetTimestamp()):0} ms");
        Dispose(r.Session);
    }

    // The decoder's memory goes once its worker has seen the cancel.
    private static void Dispose(ReverseSession s)
    {
        s.Cancel.Cancel();
        Task.Run(() =>
        {
            s.Worker?.Join();
            while (s.Chunks.TryTake(out var chunk)) s.Decoder.Release(chunk);
            s.Decoder.Dispose();
            s.Cancel.Dispose();
        });
    }

    // Transport commands while reversing. Returns true for the ones handled here.
    private bool OnReverseCommand(string command, long arg)
    {
        var s = _rev;
        if (s == null) return false;
        switch (command)
        {
            case "play":
                // Reverse playing: pause it. Paused after stepping back with Shift+E: play forwards from this picture.
                // Paused reverse started from the toggle: carry on reversing.
                if (!s.Paused) s.Paused = true;
                else if (s.StepMode) StopReverse(restore: true, play: true);
                else s.Paused = false;
                ArmReverseTick();
                return true;
            case "frame":
                // E: one frame forwards from the reversed picture, back in libVLC's hands, paused.
                StopReverse(restore: true, newer: true, play: false);
                return true;
            case "seek":
                Halt(s);
                var d = s.Decoder;
                // The picture at the target first: the frames before the next one.
                Begin(s, arg + d.FrameMs, d.PtsOf(arg + d.FrameMs), null);
                if (s.Paused) s.Steps = 1;
                ArmReverseTick();
                _player.ReverseTime = arg;
                _player.AnnounceTime(arg);
                return true;
            default:
                StopReverse(restore: false);
                return false;
        }
    }

    private bool _reverseTickOn;

    private void ArmReverseTick()
    {
        if (_reverseTickOn || _rev == null) return;
        _reverseTickOn = true;
        _rev.LastTick = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += ReverseTick;
    }

    private void DisarmReverseTick()
    {
        if (!_reverseTickOn) return;
        _reverseTickOn = false;
        CompositionTarget.Rendering -= ReverseTick;
    }

    private double ReverseRate() => Math.Clamp(_player.Rate, 0.25, 1);

    private void ReverseTick(object? sender, EventArgs e)
    {
        var s = _rev;
        if (s == null) return;
        long now = Stopwatch.GetTimestamp();
        double dt = (now - s.LastTick) * 1000.0 / Stopwatch.Frequency;
        s.LastTick = now;
        if (s.Frames.Count == 0 && !s.Ended && s.Chunks.TryTake(out var chunk))
        {
            if (chunk.Count == 0) s.Ended = true;
            foreach (var f in chunk) s.Frames.Enqueue(f);
        }
        if (s.Shown == null)
            lock (s.Known)
                if (s.HasMatch)
                {
                    // The frame libVLC was really showing: reverse continues from the one before it.
                    s.HasMatch = false;
                    s.ShownMs = s.NewerMs = s.Clock = s.MatchedMs;
                    s.ShownPts = s.NewerPts = s.MatchedPts;
                    _player.ReverseTime = (long)Math.Floor(s.MatchedMs);
                    _player.AnnounceTime((long)Math.Floor(s.MatchedMs));
                }
        if (s.Failed != null)
        {
            ShowOsd("Reverse stopped: the video couldn't be decoded");
            StopReverse(restore: true, play: false);
            return;
        }
        if (s.Paused)
        {
            s.Clock = s.ShownMs;
            if (s.Steps > 0 && s.Frames.Count > 0)
            {
                s.Steps--;
                Show(s, s.Frames.Dequeue());
            }
            else if (s.Steps > 0 && s.Ended)
            {
                s.Steps = 0;
                ShowOsd("Start of the video");
            }
            // Nothing to do until a key: with a handler on every frame and nothing changing, WPF renders flat out and
            // Background-priority work waits seconds.
            if (s.Steps == 0 && s.Shown != null && s.Failed == null) DisarmReverseTick();
            return;
        }

        s.Clock -= dt * ReverseRate();
        if (s.Frames.Count == 0)
        {
            if (s.Ended)
            {
                ShowOsd("Reverse reached the start");
                StopReverse(restore: true, play: false);
                return;
            }
            // Waiting for the decoder: the clock waits with the picture.
            s.Clock = Math.Max(s.Clock, s.ShownMs);
            if (s.WaitSince == 0) s.WaitSince = now;
            else if (!s.WaitCounted && (now - s.WaitSince) * 1000 / Stopwatch.Frequency > 300)
            {
                s.Waits++;
                s.WaitCounted = true;
                ShowOsd("Reverse: buffering…");
            }
            return;
        }
        s.WaitSince = 0;
        s.WaitCounted = false;
        // The picture on screen covers the time back to its own timestamp; then the one before it.
        if (s.Clock > s.ShownMs) return;
        double due = s.ShownMs;
        Show(s, s.Frames.Dequeue());
        // Far behind (a slow tick, or waiting just ended): continue from this frame rather than rushing through frames.
        if (s.Clock < s.ShownMs - 100)
        {
            s.Clock = Math.Min(due, s.ShownMs + s.Decoder.FrameMs);
            s.Rebases++;
        }
    }

    private void Show(ReverseSession s, ReverseFrame f)
    {
        var d = s.Decoder;
        _player.Surface.PresentExternal(f.Data, d.Layout, d.SourceWidth, d.SourceHeight);
        ReverseBarcodes?.Add(ReverseDecoder.Barcode(f.Data, d.Layout));
        var old = s.Shown;
        s.Shown = f;
        s.NewerMs = s.ShownMs;
        s.NewerPts = s.ShownPts;
        s.ShownMs = f.Ms;
        s.ShownPts = f.Pts;
        d.Release(old);
        long t = (long)Math.Floor(f.Ms);
        _player.ReverseTime = t;
        _player.AnnounceTime(t);
    }

    private void RefreshReverseToggle()
    {
        if (_panel == PanelKind.Settings && _settingsTab == 0) BuildPanel(true);
    }

    /// <summary>Test summary: state, the picture, memory, and the order of the barcodes shown.</summary>
    internal string ReverseState()
    {
        var s = _rev;
        string head = s == null ? $"reversing=False restoring={Restoring}"
            : $"reversing=True paused={s.Paused} shownMs={s.ShownMs:0.##} queued={s.Frames.Count} ended={s.Ended} cache={s.Decoder.CacheBytes} budget={ReverseDecoder.CacheBudget} pool={s.Decoder.PoolFrames} chunk={s.Decoder.ChunkFrames} preview={s.Decoder.Preview} out={s.Decoder.Layout.Width}x{s.Decoder.Layout.Height} decoded={s.Decoder.Decoded} kept={s.Decoder.Kept} corrupt={s.Decoder.Corrupt} seeks={s.Decoder.Seeks} rebases={s.Rebases} waits={s.Waits} match={s.MatchDistance:0.##}";
        var b = ReverseBarcodes;
        if (b == null || b.Count == 0) return head + " barcodes=0";
        int gaps = 0, repeats = 0, rises = 0;
        for (int i = 1; i < b.Count; i++)
        {
            int step = b[i - 1] - b[i];
            if (step == 1) continue;
            if (step == 0) repeats++;
            else if (step < 0) rises++;
            else gaps++;
        }
        return head + $" barcodes={b.Count} first={b[0]} last={b[^1]} gaps={gaps} repeats={repeats} rises={rises}";
    }
}
