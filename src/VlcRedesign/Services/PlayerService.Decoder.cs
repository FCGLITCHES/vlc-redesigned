using System.IO;
using System.Runtime.InteropServices;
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

    // A film of which less than half the pictures arrive, with either decoder, until it is opened anew. With libVLC's
    // hurry-up an overloaded laptop showed 1 picture of 10-bit 4K in six seconds, without it 104 (2027-01-02).
    private const double FarBehind = 0.5;
    private string? _overloaded;
    private int _farBehind;
    private bool _choosing; // the app picks the decoder of the current item

    // A graphics driver can take the whole app down with it. This file exists while the card decodes, by the app's own
    // choice, and goes when the app ends properly: found at the start, it says the card is better left alone. A new
    // version tries again, and the setting still allows it.
    private static readonly string CardFile = Path.Combine(AppSettings.Folder, "card-decoder");
    private static readonly List<PosixSignalRegistration> EndSignals = [];
    private static bool _cardInUse;
    private static readonly Lazy<bool> CardCrashed = new(() =>
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CardInUse(false);
        // Logging out with a film open is no crash either.
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGINT })
            EndSignals.Add(PosixSignalRegistration.Create(signal, _ => CardInUse(false)));
        try
        {
            if (!File.Exists(CardFile)) return false;
            if (File.ReadAllText(CardFile) == Updater.Current.ToString()) return true;
            File.Delete(CardFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Note("card decoder file: " + ex.Message); }
        return false;
    });

    private static void CardInUse(bool inUse)
    {
        if (inUse == _cardInUse) return;
        _cardInUse = inUse;
        try
        {
            if (inUse) Directory.CreateDirectory(AppSettings.Folder);
            if (inUse) File.WriteAllText(CardFile, Updater.Current.ToString());
            else File.Delete(CardFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Note("card decoder file: " + ex.Message); }
    }

    private static bool ChoosesDecoder(IEnumerable<string> options) => options.Any(o => o.StartsWith(":avcodec-hw=", StringComparison.Ordinal));

    // UI thread, before the item plays: its size is known by now if the file could tell.
    private void ChooseDecoder(Media media, string path, int width, int height)
    {
        if (!_trials.TryGetValue(path, out var trial))
            _trials[path] = trial = new Trial { Card = !_cardTooSlow && !CardCrashed.Value && (long)width * height > LargePicture };
        _hardwareActive = trial.Card;
        media.AddOption(":avcodec-hw=" + (trial.Card ? SystemFeatures.CopyBackDecoder : "none"));
        WatchDecoder(trial.Card);
        Diagnostics.Note($"decoder: {(trial.Card ? SystemFeatures.CopyBackDecoder : "processor")} for {width}x{height}");
        _judged = trial.Done || _overloaded == path ? null : path;
        _judgeTick = _farBehind = 0;
        if (_judged != null) _judge.Start();
    }

    private void OnJudge()
    {
        if (_judged is not { } path || Current != path || NativeOutput) { _judge.Stop(); return; }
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
        if (!_choosing || !_trials.TryGetValue(path, out var trial))
        {
            // There is no other decoder to try. Twice in a row: the computer may just have been busy for a moment.
            _farBehind = share < FarBehind ? _farBehind + 1 : 0;
            if (_farBehind >= 2) Overloaded(path, share);
            return;
        }
        if (share >= InTime)
        {
            // Good enough at the second try: that settles it. At the first, it is watched on: the heavy part may be to come.
            _farBehind = 0;
            if (trial.First >= 0) Settle(trial);
            return;
        }
        Diagnostics.Note($"decoder: {(trial.Card ? "card" : "processor")} gave {share:P0} of the pictures in time");
        if (trial.First < 0)
        {
            if (!trial.Card && CardCrashed.Value)
            {
                _farBehind = share < FarBehind ? _farBehind + 1 : 0;
                if (_farBehind >= 2) Overloaded(path, share);
                return;
            }
            trial.First = share;
            trial.Card = !trial.Card;
        }
        else
        {
            bool better = share > trial.First;
            if (!better) trial.Card = !trial.Card;
            Settle(trial);
            if (Math.Max(share, trial.First) < FarBehind) { Overloaded(path, share); return; }
            if (better) return;
        }
        Reload();
    }

    private void Overloaded(string path, double share)
    {
        Diagnostics.Note($"decoder: far behind ({share:P0} of the pictures), so none are skipped to catch up");
        _overloaded = path;
        _judged = null;
        _judge.Stop();
        Reload();
    }

    private void Settle(Trial trial)
    {
        trial.Done = true;
        _judge.Stop();
        if (!trial.Card) _cardTooSlow = true;
    }
}
