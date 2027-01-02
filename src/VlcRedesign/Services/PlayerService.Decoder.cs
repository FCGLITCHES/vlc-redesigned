using System.Windows.Threading;
using LibVLCSharp.Shared;

namespace VlcRedesign.Services;

// Automatic choice between the processor and the graphics card for a film's decoding, on systems where the card's
// pictures have to be copied back (Linux). Up to about 1080p the processor does it with ease and every driver agrees with
// it; above that the card is asked first. What counts in the end is whether the pictures arrive in time: when they don't,
// the other one gets a turn, and the better of the two stays.
public sealed partial class PlayerService
{
    private const int LargePicture = 1920 * 1200;
    private const double InTime = 0.93;

    private sealed class Trial { public bool Card; public double First = -1; public bool Done; }

    private readonly Dictionary<string, Trial> _trials = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _judge = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _cardTooSlow; // this session, for films whose own trial has not been made
    private string? _judged;
    private long _judgeTick, _judgeTime, _judgePictures;

    private static bool ChoosesDecoder(IEnumerable<string> options) => options.Any(o => o.StartsWith(":avcodec-hw=", StringComparison.Ordinal));

    // UI thread, before the item plays: its size is known by now if the file could tell.
    private void ChooseDecoder(Media media, string path, int width, int height)
    {
        if (!_trials.TryGetValue(path, out var trial))
            _trials[path] = trial = new Trial { Card = !_cardTooSlow && (long)width * height > LargePicture };
        _hardwareActive = trial.Card;
        media.AddOption(":avcodec-hw=" + (trial.Card ? SystemFeatures.CopyBackDecoder : "none"));
        WatchDecoder(trial.Card);
        Diagnostics.Note($"decoder: {(trial.Card ? SystemFeatures.CopyBackDecoder : "processor")} for {width}x{height}");
        _judged = trial.Done ? null : path;
        _judgeTick = 0;
        if (_judged != null) _judge.Start();
    }

    private void OnJudge()
    {
        if (_judged is not { } path || Current != path || NativeOutput || !_trials.TryGetValue(path, out var trial)) { _judge.Stop(); return; }
        long now = Environment.TickCount64;
        double fps = FrameRates.GetValueOrDefault(path);
        // Only plain playing says something about the decoder.
        if (State != PlaybackState.Playing || _settling || fps < 10 || Math.Abs(Rate - 1) > 0.01 || !IsSeekable
            || now - ItemOpenedTick < 2000 || now - LastSeekTick < 2000)
        {
            _judgeTick = 0;
            return;
        }
        var c = Surface.Counts;
        long pictures = c.Converted + c.VlcDropped + c.Discarded + c.Superseded, time = Time;
        if (_judgeTick == 0) { (_judgeTick, _judgeTime, _judgePictures) = (now, time, pictures); return; }
        double seconds = (now - _judgeTick) / 1000.0, played = (time - _judgeTime) / 1000.0;
        if (seconds < 3) return;
        _judgeTick = 0;
        if (played < seconds * 0.8 || played > seconds * 1.2) return; // it waited for data, or jumped
        double share = (pictures - _judgePictures) / (fps * seconds);
        if (share >= InTime)
        {
            // Good enough at the second try: that settles it. At the first, it is watched on: the heavy part may be to come.
            if (trial.First >= 0) Settle(trial);
            return;
        }
        Diagnostics.Note($"decoder: {(trial.Card ? "card" : "processor")} gave {share:P0} of the pictures in time");
        if (trial.First < 0)
        {
            trial.First = share;
            trial.Card = !trial.Card;
        }
        else
        {
            bool better = share > trial.First;
            if (!better) trial.Card = !trial.Card;
            Settle(trial);
            if (better) return;
        }
        Reload();
    }

    private void Settle(Trial trial)
    {
        trial.Done = true;
        _judge.Stop();
        if (!trial.Card) _cardTooSlow = true;
    }
}
