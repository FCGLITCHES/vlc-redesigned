using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VlcRedesign.Services;

/// <summary>
/// Telemetry: anonymous usage and errors, on until the user turns it off ("privacy.usage"). Counts which parts of the app are used,
/// keeps the kind and place of errors, and says what kind of computer it runs on (<see cref="Device"/>). Names come from the code, never from the user's files, links or texts; an
/// error's message is left out because it can hold a path. What is sent is listed on <see cref="PrivacyPage"/>.
/// </summary>
public static partial class Usage
{
    public const string Key = "privacy.usage";
    private static readonly string Site = Environment.GetEnvironmentVariable("VLC_REDESIGN_SITE") is { Length: > 0 } test ? test : "https://vlc.youssefbenaida.com";
    public const string PrivacyPage = "https://vlc.youssefbenaida.com/privacy";

    /// <summary>Test runs (an isolated settings folder) neither tell nor send, unless they name a server of their own.</summary>
    public static readonly bool Available = Environment.GetEnvironmentVariable("VLC_REDESIGN_SITE") is { Length: > 0 }
        || Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS_DIR") is not { Length: > 0 };

    public static string Platform => OperatingSystem.IsMacOS() ? "mac" : OperatingSystem.IsLinux() ? "linux" : "windows";

    private sealed class Report
    {
        public string Id { get; set; } = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        public Dictionary<string, int> Events { get; set; } = new();
        public List<Problem> Errors { get; set; } = [];
        /// <summary>The part used last, kept for when the app ends without a chance to say so.</summary>
        public string? Last { get; set; }
    }

    private sealed class Problem
    {
        public string Type { get; set; } = "";
        public List<string> At { get; set; } = [];
        public bool Fatal { get; set; }
        public int N { get; set; }
    }

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string FilePath = Path.Combine(AppSettings.Folder, "usage.json");
    private static Report? _report; // null while telemetry is off, or the user hasn't been told yet
    private static Timer? _timer;
    private static bool _watching;
    private static Dictionary<string, object>? _device;
    private static bool _saving;
    private static readonly Stopwatch Open = new();

    /// <summary>The user has been told that it says what the computer is, which 1.2.0 didn't do. Until then that is left out.</summary>
    public static bool TellDevice { get; set; }

    /// <summary>Follows the setting: starts counting, or stops and forgets everything not yet sent and the random number.</summary>
    public static void Follow(bool allowed)
    {
        if (!Available) return;
        lock (Gate)
        {
            if (allowed == (_report != null)) return;
            _timer?.Dispose();
            _timer = null;
            if (!allowed)
            {
                _report = null;
                try { File.Delete(FilePath); File.Delete(Marker(Environment.ProcessId)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return;
            }
            _report = Load() ?? new Report();
            Open.Start();
            LookForBadEnds();
            _timer = new Timer(_ => _ = Send(), null, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(30));
        }
        if (_watching) return;
        _watching = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) { Error(ex, fatal: e.IsTerminating); Save(); } };
        TaskScheduler.UnobservedTaskException += (_, e) => Error(e.Exception, fatal: false);
    }

    /// <summary>One more use of a part of the app. <paramref name="name"/> is always a fixed name from the code.</summary>
    public static void Count(string name)
    {
        lock (Gate)
        {
            if (_report == null || _report.Events.Count >= 200 || !Name().IsMatch(name)) return;
            _report.Events[name] = Math.Min(10000, _report.Events.GetValueOrDefault(name) + 1);
            _report.Last = name;
            SaveSoon();
        }
    }

    // An app that ends in a driver doesn't get to save: what led to it has to be on the disk by then.
    private static void SaveSoon()
    {
        if (_saving) return;
        _saving = true;
        Task.Delay(3000).ContinueWith(_ => { lock (Gate) { _saving = false; Save(); } }, TaskScheduler.Default);
    }

    // A file that is there while the app runs. One left behind by an app that is gone means it never closed properly, which is
    // the only trace of a fault in a driver or in libVLC: those end the process before .NET hears of it.
    private static string Marker(int process) => Path.Combine(AppSettings.Folder, $"running-{process}");

    private static void LookForBadEnds()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            var last = _report!.Last;
            var started = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
            foreach (var file in Directory.GetFiles(AppSettings.Folder, "running-*"))
            {
                if (!int.TryParse(Path.GetFileName(file).AsSpan(8), out int id) || id == Environment.ProcessId || Runs(id)) continue;
                // Older than the computer's last start: it was switched off with the app open.
                if (File.GetLastWriteTimeUtc(file) > started)
                {
                    Count("ended.badly");
                    if (last != null) Count("last." + last);
                    last = null;
                }
                File.Delete(file);
            }
            File.WriteAllText(Marker(Environment.ProcessId), "");
            _report.Last = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        static bool Runs(int id)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                using var own = Process.GetCurrentProcess();
                return p.ProcessName == own.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        }
    }

    /// <summary>A file or stream that would not play: only its type, and only a type the app knows.</summary>
    public static void CantPlay(string path) =>
        Count("cant-play." + (path.Contains("://", StringComparison.Ordinal) ? "stream" : MediaFormats.IsMedia(path) ? Path.GetExtension(path).TrimStart('.').ToLowerInvariant() : "other"));

    public static void Error(Exception error, bool fatal)
    {
        var ex = error.GetBaseException();
        var at = new StackTrace(ex, false).GetFrames().Select(Place).Where(p => p.Length > 0).Take(12).ToList();
        var type = (ex.GetType().FullName ?? "Exception").Split('`', '[')[0].Replace('+', '.');
        lock (Gate)
        {
            if (_report == null) return;
            if (_report.Errors.FirstOrDefault(p => p.Type == type && p.Fatal == fatal && p.At.SequenceEqual(at)) is { } known) { known.N = Math.Min(10000, known.N + 1); return; }
            if (_report.Errors.Count < 20) _report.Errors.Add(new Problem { Type = type, At = at, Fatal = fatal, N = 1 });
            SaveSoon();
        }
    }

    private static string Place(StackFrame frame)
    {
        if (DiagnosticMethodInfo.Create(frame) is not { } m) return "";
        var place = $"{m.DeclaringTypeName?.Split('[')[0]}.{m.Name}:{Math.Clamp(frame.GetILOffset(), 0, 999999)}";
        return place.Length <= 160 ? place : place[^160..];
    }

    public static void Save()
    {
        lock (Gate)
        {
            if (_report == null) return;
            try
            {
                Directory.CreateDirectory(AppSettings.Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_report, Json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static Report? Load()
    {
        try
        {
            return File.Exists(FilePath) && JsonSerializer.Deserialize<Report>(File.ReadAllText(FilePath), Json) is { Id.Length: 32, Events: not null, Errors: not null } r ? r : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The last counts of a session, as the app closes. Gives up quickly; what wasn't sent goes with the next start.</summary>
    public static void Finish()
    {
        try { File.Delete(Marker(Environment.ProcessId)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        lock (Gate)
        {
            if (_report == null) return;
            var last = _report.Last;
            Count("session." + Open.Elapsed.TotalMinutes switch { < 1 => "under-1m", < 10 => "1-10m", < 60 => "10-60m", _ => "over-1h" });
            if (last != null) Count("last." + last);
            _report.Last = null;
        }
        Save();
        try { Task.Run(Send).Wait(1500); } catch (AggregateException) { }
    }

    private static async Task Send()
    {
        Report sent;
        lock (Gate)
        {
            if (_report == null) return;
            sent = _report;
            _report = new Report { Id = sent.Id, Last = sent.Last };
        }
        bool ok = false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("VLC-Redesign/" + Updater.Current);
            var body = JsonSerializer.Serialize(new { sent.Id, Platform, Version = Updater.Current.ToString(3), Os = OsName, sent.Events, sent.Errors, Device = TellDevice ? _device ??= Describe() : null }, Json);
            using var answer = await http.PostAsync(Site + "/api/app", new StringContent(body, Encoding.UTF8, "application/json")).ConfigureAwait(false);
            // A report the server calls wrong would be wrong again next time.
            ok = answer.IsSuccessStatusCode || (int)answer.StatusCode is 400 or 413;
            Diagnostics.Note($"usage sent: {(int)answer.StatusCode}, {sent.Events.Count} names, {sent.Errors.Count} errors");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException) { Diagnostics.Note("usage not sent: " + ex.GetType().Name); }
        lock (Gate)
        {
            if (_report == null) return; // turned off meanwhile
            if (!ok)
            {
                foreach (var (name, n) in sent.Events) _report.Events[name] = Math.Min(10000, _report.Events.GetValueOrDefault(name) + n);
                _report.Errors.InsertRange(0, sent.Errors);
                if (_report.Errors.Count > 20) _report.Errors.RemoveRange(20, _report.Errors.Count - 20);
            }
        }
        Save();
    }

    private static Dictionary<string, object> Describe()
    {
        try { return Device.Describe(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Diagnostics.Note("device not described: " + ex.Message); return []; }
    }

    private static readonly string OsName = ReadOsName();

    private static string ReadOsName()
    {
        var v = Environment.OSVersion.Version;
        if (!OperatingSystem.IsLinux()) return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        try
        {
            var lines = File.ReadAllLines("/etc/os-release").Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1].Trim('"'));
            var name = $"{lines.GetValueOrDefault("ID", "linux")} {lines.GetValueOrDefault("VERSION_ID")}".Trim();
            return Os().IsMatch(name) ? name : "linux";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return "linux"; }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,39}$")] private static partial Regex Name();
    [GeneratedRegex("^[A-Za-z0-9 ._-]{1,40}$")] private static partial Regex Os();
}
