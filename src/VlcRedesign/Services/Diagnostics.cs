using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace VlcRedesign.Services;

/// <summary>
/// Test and diagnostics switches, all off unless an environment variable turns them on:
/// <list type="bullet">
/// <item>VLC_REDESIGN_LOG=&lt;file&gt; — libVLC's verbose log through a bounded, buffered sink (overflow is counted and logged).</item>
/// <item>VLC_REDESIGN_TRACE=&lt;dir&gt; — frame-flow counters and stage timings: trace.log (one line a second) and trace-summary.json.</item>
/// <item>VLC_REDESIGN_FAULT=a,b=1 — fault injection for the frame pipeline (see <see cref="Faults"/>).</item>
/// <item>VLC_REDESIGN_VERIFY=1 — compares sampled fast-path frames against the scalar reference.</item>
/// </list>
/// </summary>
public static class Diagnostics
{
    public static readonly LogSink? Log = Environment.GetEnvironmentVariable("VLC_REDESIGN_LOG") is { Length: > 0 } f ? new LogSink(f) : null;
    public static readonly FrameTrace? Trace = Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") is { Length: > 0 } d ? new FrameTrace(d) : null;
    /// <summary>Active fault injection; a test script can swap it mid-run (the "fault" command) to show recovery.</summary>
    public static Faults Faults { get; set; } = Faults.Parse(Environment.GetEnvironmentVariable("VLC_REDESIGN_FAULT"));
    public static readonly bool Verify = Environment.GetEnvironmentVariable("VLC_REDESIGN_VERIFY") is "1" or "true";

    /// <summary>Counts a frame-flow event (no-op when tracing is off).</summary>
    public static void Count(Counter c, long n = 1) => Trace?.Add(c, n);
    public static void Time(Stage s, long ticks) => Trace?.Record(s, ticks);
    public static void Note(string text) => Trace?.Note(text);

    /// <summary>A start-up or open milestone, in milliseconds since the process started (no-op when tracing is off).</summary>
    public static void Mark(string text)
    {
        if (Trace == null) return;
        ProcessStart ??= Process.GetCurrentProcess().StartTime;
        Trace.Note($"MARK {(DateTime.Now - ProcessStart.Value).TotalMilliseconds:0} ms {text}");
    }
    private static DateTime? ProcessStart;

    /// <summary>Flushes and closes the log and trace files (application exit).</summary>
    public static void Shutdown()
    {
        Trace?.Dispose();
        Log?.Dispose();
    }
}

public enum Counter
{
    Locks, Displays, VlcDropped, Discarded, Superseded, DisplayMissed, Converted, Presented, UiReplaced, UiSampled, Refreshes, RenderTicks, Redisplays,
    LockWaits, LockTimeouts, SlotsGrown, FormatChanges, Cleanups, VerifyFrames, VerifyMismatches,
    FaultHolds, FaultDelayedUnlocks, FaultOmittedDisplays, Commands, CommandsSkipped, StaleBlocked, StalePresented, Count
}

public enum Stage { LockWait, Convert, Effects, ConvertTotal, UiCopy, PresentInterval, DisplayToPresent, Count }

/// <summary>Bounded, buffered line writer. Writers never block on disk; a full buffer drops lines and says so.</summary>
public sealed class LogSink : IDisposable
{
    private const int Capacity = 50_000;
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly string _path;
    private int _count;
    private long _dropped;
    private long _droppedReported;
    private volatile bool _closing;

    public LogSink(string path)
    {
        _path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        _thread = new Thread(Run) { IsBackground = true, Name = "LogSink", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public long Dropped => Interlocked.Read(ref _dropped);

    public void Write(string line)
    {
        if (_closing) return;
        if (Interlocked.Increment(ref _count) > Capacity)
        {
            Interlocked.Decrement(ref _count);
            Interlocked.Increment(ref _dropped);
            return;
        }
        _lines.Enqueue(line);
        if (_count > Capacity / 2) _wake.Set();
    }

    private void Run()
    {
        using var w = new StreamWriter(new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false), 1 << 16);
        while (true)
        {
            _wake.WaitOne(100);
            while (_lines.TryDequeue(out var line))
            {
                Interlocked.Decrement(ref _count);
                w.WriteLine(line);
            }
            long dropped = Dropped;
            if (dropped != _droppedReported)
            {
                w.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [logsink] OVERFLOW: {dropped - _droppedReported} lines dropped (total {dropped})");
                _droppedReported = dropped;
            }
            w.Flush();
            if (_closing && _lines.IsEmpty) return;
        }
    }

    public void Dispose()
    {
        if (_closing) return;
        _closing = true;
        _wake.Set();
        _thread.Join(3000);
    }
}

/// <summary>Lock-free counters and microsecond histograms for the frame pipeline, summarised once a second.</summary>
public sealed class FrameTrace : IDisposable
{
    // 0–100 ms in 25 µs buckets, plus one overflow bucket.
    private const int BucketUs = 25;
    private const int Buckets = 4000;
    private static readonly double TicksPerUs = Stopwatch.Frequency / 1_000_000.0;

    private readonly long[] _counters = new long[(int)Counter.Count];
    private readonly long[] _lastCounters = new long[(int)Counter.Count];
    private readonly long[][] _total = new long[(int)Stage.Count][];
    private readonly long[][] _window = new long[(int)Stage.Count][];
    private readonly long[] _max = new long[(int)Stage.Count];
    private readonly ConcurrentQueue<string> _notes = new();
    private readonly StreamWriter _log;
    private readonly Timer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private bool _disposed;

    public string Directory { get; }

    public FrameTrace(string dir)
    {
        Directory = Path.GetFullPath(dir);
        System.IO.Directory.CreateDirectory(Directory);
        for (int i = 0; i < (int)Stage.Count; i++) { _total[i] = new long[Buckets + 1]; _window[i] = new long[Buckets + 1]; }
        _log = new StreamWriter(Path.Combine(Directory, "trace.log"), append: false, new UTF8Encoding(false));
        _log.WriteLine($"# trace start {DateTime.Now:O} pid={Environment.ProcessId} cpus={Environment.ProcessorCount}");
        _timer = new Timer(_ => Tick(), null, 1000, 1000);
    }

    public void Add(Counter c, long n) => Interlocked.Add(ref _counters[(int)c], n);

    public void Record(Stage s, long ticks)
    {
        long us = (long)(ticks / TicksPerUs);
        int b = (int)Math.Min(Buckets, us / BucketUs);
        Interlocked.Increment(ref _total[(int)s][b]);
        Interlocked.Increment(ref _window[(int)s][b]);
        long max;
        while (us > (max = Interlocked.Read(ref _max[(int)s])) && Interlocked.CompareExchange(ref _max[(int)s], us, max) != max) { }
    }

    public void Note(string text) => _notes.Enqueue($"{_clock.Elapsed.TotalSeconds:0.000} {text}");

    public long Get(Counter c) => Interlocked.Read(ref _counters[(int)c]);

    // Measurement window: counters and histograms snapshotted at "start" and "end" (the test script's marks), so
    // start-up and shutdown don't count against the steady-state numbers.
    private (long[] Counters, long[][] Hist)? _windowStart, _windowEnd;

    public void Window(bool start)
    {
        var counters = new long[(int)Counter.Count];
        for (int i = 0; i < counters.Length; i++) counters[i] = Interlocked.Read(ref _counters[i]);
        var hist = new long[(int)Stage.Count][];
        for (int s = 0; s < hist.Length; s++)
        {
            hist[s] = new long[Buckets + 1];
            for (int b = 0; b <= Buckets; b++) hist[s][b] = Interlocked.Read(ref _total[s][b]);
        }
        if (start) { _windowStart = (counters, hist); _windowEnd = null; }
        else _windowEnd = (counters, hist);
        Note(start ? "window start" : "window end");
    }

    private Dictionary<string, object>? WindowSummary()
    {
        if (_windowStart is not { } a) return null;
        var b = _windowEnd;
        var counters = new Dictionary<string, long>();
        for (int i = 0; i < (int)Counter.Count; i++)
            counters[((Counter)i).ToString()] = (b?.Counters[i] ?? Interlocked.Read(ref _counters[i])) - a.Counters[i];
        var stages = new Dictionary<string, object>();
        for (int s = 0; s < (int)Stage.Count; s++)
        {
            var delta = new long[Buckets + 1];
            for (int k = 0; k <= Buckets; k++) delta[k] = (b?.Hist[s][k] ?? Interlocked.Read(ref _total[s][k])) - a.Hist[s][k];
            var st = Stats(delta, reset: false);
            if (st.n == 0) continue;
            stages[((Stage)s).ToString()] = new Dictionary<string, double> { ["n"] = st.n, ["p50"] = st.p50, ["p95"] = st.p95, ["p99"] = st.p99, ["max"] = st.max };
        }
        return new Dictionary<string, object> { ["closed"] = b != null, ["counters"] = counters, ["stagesMs"] = stages };
    }

    private static (long n, double p50, double p95, double p99, double max) Stats(long[] h, bool reset)
    {
        long n = 0;
        var copy = new long[h.Length];
        for (int i = 0; i < h.Length; i++) { copy[i] = reset ? Interlocked.Exchange(ref h[i], 0) : Interlocked.Read(ref h[i]); n += copy[i]; }
        if (n == 0) return (0, 0, 0, 0, 0);
        double At(double q)
        {
            long target = (long)Math.Ceiling(q * n), seen = 0;
            for (int i = 0; i < copy.Length; i++) { seen += copy[i]; if (seen >= target) return (i + 1) * BucketUs / 1000.0; }
            return Buckets * BucketUs / 1000.0;
        }
        double max = 0;
        for (int i = copy.Length - 1; i >= 0; i--) if (copy[i] > 0) { max = (i + 1) * BucketUs / 1000.0; break; }
        return (n, At(0.50), At(0.95), At(0.99), max);
    }

    private void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"{_clock.Elapsed.TotalSeconds:0.0}s");
            for (int i = 0; i < (int)Counter.Count; i++)
            {
                long v = Interlocked.Read(ref _counters[i]);
                long d = v - _lastCounters[i];
                _lastCounters[i] = v;
                if (d != 0) sb.Append(' ').Append((Counter)i).Append('=').Append(d);
            }
            for (int i = 0; i < (int)Stage.Count; i++)
            {
                var s = Stats(_window[i], reset: true);
                if (s.n > 0) sb.Append(CultureInfo.InvariantCulture, $" {(Stage)i}[n={s.n} p50={s.p50:0.00} p99={s.p99:0.00} max={s.max:0.00}]");
            }
            while (_notes.TryDequeue(out var note)) _log.WriteLine("# " + note);
            _log.WriteLine(sb.ToString());
            _log.Flush();
        }
    }

    /// <summary>Whole-run summary as a plain dictionary (also written to trace-summary.json on dispose).</summary>
    public Dictionary<string, object> Summary()
    {
        var counters = new Dictionary<string, long>();
        for (int i = 0; i < (int)Counter.Count; i++) counters[((Counter)i).ToString()] = Interlocked.Read(ref _counters[i]);
        var stages = new Dictionary<string, object>();
        for (int i = 0; i < (int)Stage.Count; i++)
        {
            var s = Stats(_total[i], reset: false);
            if (s.n == 0) continue;
            stages[((Stage)i).ToString()] = new Dictionary<string, double>
            {
                ["n"] = s.n, ["p50"] = s.p50, ["p95"] = s.p95, ["p99"] = s.p99,
                ["max"] = Interlocked.Read(ref _max[i]) / 1000.0,
            };
        }
        var summary = new Dictionary<string, object>
        {
            ["seconds"] = Math.Round(_clock.Elapsed.TotalSeconds, 2),
            ["logDropped"] = Diagnostics.Log?.Dropped ?? 0,
            ["counters"] = counters,
            ["stagesMs"] = stages,
        };
        if (WindowSummary() is { } window) summary["window"] = window;
        return summary;
    }

    public void Dispose()
    {
        _timer.Dispose();
        Tick();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _log.WriteLine("# SUMMARY " + JsonSerializer.Serialize(Summary()));
            _log.Dispose();
            File.WriteAllText(Path.Combine(Directory, "trace-summary.json"),
                JsonSerializer.Serialize(Summary(), new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}

/// <summary>
/// Fault injection for the frame pipeline (tests only). VLC_REDESIGN_FAULT is a comma list:
/// holdconvert=MS (converter sleeps per frame), delayunlock=MS, nodisplay=N (skip every Nth display),
/// maxslots=N (cap decode slots), lockwait=MS (lock wait budget), stalerace=MS (an open re-enables frames at once, as a
/// late ESAdded of the previous item would, and its stop waits MS, so the previous item's vout keeps delivering).
/// Format changes are tested by opening a different clip.
/// </summary>
public sealed class Faults
{
    public int HoldConvertMs { get; private init; }
    public int DelayUnlockMs { get; private init; }
    public int OmitDisplayEvery { get; private init; }
    public int MaxSlots { get; private init; }
    public int LockWaitMs { get; private init; } = 250;
    public int StaleRaceMs { get; private init; }
    public bool Any { get; private init; }

    public static Faults Parse(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return new Faults();
        var map = spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2)).ToDictionary(p => p[0].ToLowerInvariant(), p => p.Length > 1 ? p[1] : "1");
        int I(string k, int def) => map.TryGetValue(k, out var v) && int.TryParse(v, out var n) ? n : def;
        return new Faults
        {
            HoldConvertMs = I("holdconvert", 0),
            DelayUnlockMs = I("delayunlock", 0),
            OmitDisplayEvery = I("nodisplay", 0),
            MaxSlots = I("maxslots", 0),
            LockWaitMs = I("lockwait", 250),
            StaleRaceMs = I("stalerace", 0),
            Any = true,
        };
    }
}
