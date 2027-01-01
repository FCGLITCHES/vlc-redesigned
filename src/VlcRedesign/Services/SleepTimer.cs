namespace VlcRedesign.Services;

public enum SleepMode { Off, Timed, EndOfMedia }

/// <summary>
/// Sleep timer state: Off, Timed (a deadline) or End of Media. Time comes from a monotonic millisecond clock —
/// <see cref="Environment.TickCount64"/> by default, which keeps counting through pause and system sleep and is not
/// moved by wall-clock changes — so the length chosen is the real time until expiry. Nothing here counts UI ticks:
/// the owner schedules a wake-up (<see cref="MsUntilDeadline"/>, <see cref="MsUntilNextSecond"/>) and asks
/// <see cref="Poll"/>, which is also what reconciles a long system sleep on resume.
/// </summary>
public sealed class SleepTimer
{
    private readonly Func<long> _clock;
    private long _deadline;

    public SleepTimer(Func<long>? clock = null) => _clock = clock ?? (() => Environment.TickCount64);

    public SleepMode Mode { get; private set; }

    /// <summary>Length of the running timed countdown, for the ring.</summary>
    public long DurationMs { get; private set; }

    /// <summary>Changes on every start, cancel, expiry and end; a scheduled callback from an older timer can tell it was replaced.</summary>
    public int Generation { get; private set; }

    public void StartTimed(TimeSpan length)
    {
        Mode = SleepMode.Timed;
        DurationMs = Math.Max(1, (long)length.TotalMilliseconds);
        _deadline = _clock() + DurationMs;
        Generation++;
    }

    public void StartEndOfMedia()
    {
        Mode = SleepMode.EndOfMedia;
        DurationMs = 0;
        Generation++;
    }

    public void Cancel()
    {
        if (Mode == SleepMode.Off) return;
        Mode = SleepMode.Off;
        Generation++;
    }

    public long RemainingMs => Mode == SleepMode.Timed ? Math.Max(0, _deadline - _clock()) : 0;

    /// <summary>Share of a timed countdown still to run (1 → 0); 1 for End of Media.</summary>
    public double Fraction => Mode == SleepMode.Timed ? RemainingMs / (double)DurationMs : 1;

    /// <summary>Whole seconds shown, rounded up, so "0:00" appears only at expiry.</summary>
    public long DisplaySeconds => (RemainingMs + 999) / 1000;

    public long MsUntilDeadline => RemainingMs;

    /// <summary>Delay until <see cref="DisplaySeconds"/> changes (the readout updates once per shown second, no more).</summary>
    public long MsUntilNextSecond => Mode == SleepMode.Timed && RemainingMs > 0 ? (RemainingMs - 1) % 1000 + 1 : 1000;

    /// <summary>True once, when a timed countdown has reached its deadline; the timer is then Off.</summary>
    public bool Poll()
    {
        if (Mode != SleepMode.Timed || _clock() < _deadline) return false;
        Mode = SleepMode.Off;
        Generation++;
        return true;
    }

    /// <summary>The item ended with End of Media set: the timer is consumed. True if it was End of Media.</summary>
    public bool EndReached()
    {
        if (Mode != SleepMode.EndOfMedia) return false;
        Mode = SleepMode.Off;
        Generation++;
        return true;
    }
}
