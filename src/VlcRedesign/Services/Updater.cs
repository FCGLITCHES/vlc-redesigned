using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace VlcRedesign.Services;

public enum UpdateState { Unknown, Checking, Newest, Available, Downloading, Ready, Installing, Failed }

/// <summary>
/// New versions from the project's GitHub releases: looks, downloads, checks the file against the SHA-256 GitHub gives
/// for it, and puts it in place once this app has closed. How depends on how the app got here (<see cref="Way"/>).
/// </summary>
public static class Updater
{
    public const string Project = "https://github.com/FCGLITCHES/vlc-redesigned";
    public const string Website = "https://vlc.youssefbenaida.com/";
    private const string Feed = "https://api.github.com/repos/FCGLITCHES/vlc-redesigned/releases/latest";
    private static readonly string? TestFeed = Environment.GetEnvironmentVariable("VLC_REDESIGN_UPDATES") is { Length: > 0 } url ? url : null;

    public static string DonatePage => Website + "donate?ref=app-" + Usage.Platform;
    public static string DownloadPage => Website + "?ref=app-" + Usage.Platform + "#download";

    /// <summary>How this copy was installed, which decides how it is replaced. ByHand: the download page.</summary>
    public enum Way { ByHand, Setup, Zip, MacApp, AppImage, Deb }

    public static Version Current { get; } = typeof(Updater).Assembly.GetName().Version is { } v ? new(v.Major, v.Minor, Math.Max(0, v.Build)) : new(1, 0, 0);
    public static Way Installed { get; } = FindWay();

    public static UpdateState State { get; private set; }
    public static Version? Latest { get; private set; }
    /// <summary>0 to 1 while downloading.</summary>
    public static double Progress { get; private set; }
    /// <summary>Why the last try failed, for the user.</summary>
    public static string Problem { get; private set; } = "";

    /// <summary>Raised on whichever thread changed the state.</summary>
    public static event Action? Changed;

    private sealed record Asset(string Name, string Url, long Size, string Sha256);
    private static Asset? _asset;
    private static string? _file;
    private static Task? _work;

    private static string Store => Path.Combine(AppSettings.Folder, "updates");

    private static string Here => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    private static Way FindWay()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (File.Exists(Path.Combine(Here, "unins000.exe"))) return Way.Setup;
                // The zip carries the licences; a build from the source does not, and is not ours to overwrite.
                return File.Exists(Path.Combine(Here, "THIRD-PARTY.md")) && CanWrite(Here) ? Way.Zip : Way.ByHand;
            }
            if (OperatingSystem.IsMacOS())
                // Opened from the disk image or from Downloads, macOS runs a hidden read-only copy, which can't be replaced.
                return MacBundle is { } app && !app.Contains("/AppTranslocation/", StringComparison.Ordinal) && !app.StartsWith("/Volumes/", StringComparison.Ordinal)
                    && CanWrite(Path.GetDirectoryName(app)!) ? Way.MacApp : Way.ByHand;
            if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image && File.Exists(image))
                return CanWrite(Path.GetDirectoryName(image)!) ? Way.AppImage : Way.ByHand;
            return Here == "/usr/lib/vlc-redesigned" && File.Exists("/usr/bin/apt-get") && File.Exists("/usr/bin/pkexec") ? Way.Deb : Way.ByHand;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return Way.ByHand; }
    }

    private static string? MacBundle => Here.EndsWith(".app/Contents/MacOS", StringComparison.Ordinal) ? Here[..^"/Contents/MacOS".Length] : null;

    private static bool CanWrite(string folder)
    {
        var probe = Path.Combine(folder, ".vlc-redesigned-" + Guid.NewGuid().ToString("N")[..8]);
        try { File.WriteAllText(probe, ""); File.Delete(probe); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Ending => Installed switch
    {
        Way.Setup => "-win64-setup.exe",
        Way.Zip => "-win64.zip",
        Way.MacApp => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "-macos-arm64.dmg" : "-macos-x86_64.dmg",
        Way.AppImage => "-x86_64.AppImage",
        Way.Deb => "_amd64.deb",
        _ => "",
    };

    private static void Set(UpdateState state, string problem = "")
    {
        State = state;
        Problem = problem;
        Diagnostics.Note($"update {state} {Latest} {Installed} {problem}");
        Changed?.Invoke();
    }

    /// <summary>Looks for a new version, and fetches it too with <paramref name="download"/>. Joins a look that is under way.</summary>
    public static Task Check(bool download)
    {
        if (_work is { IsCompleted: false }) return _work;
        return _work = Task.Run(async () =>
        {
            if (State == UpdateState.Ready && Ready) return;
            Set(UpdateState.Checking);
            try
            {
                if (!await Look().ConfigureAwait(false)) { Set(UpdateState.Newest); CleanUp(); return; }
                Set(UpdateState.Available);
                if (download && Installed != Way.ByHand) await Fetch().ConfigureAwait(false);
            }
            catch (Exception ex) when (IsNetwork(ex)) { Set(UpdateState.Failed, "GitHub didn't answer. Try again later."); }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { Set(UpdateState.Failed, "GitHub's answer made no sense. Try again later."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Set(UpdateState.Failed, "The new version couldn't be saved. Is the disk full?"); }
        });
    }

    private static bool IsNetwork(Exception ex) => ex is HttpRequestException or OperationCanceledException or HttpIOException;

    private static HttpClient Client(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VLC-Redesign/" + Current);
        return http;
    }

    private static async Task<bool> Look()
    {
        using var http = Client(TimeSpan.FromSeconds(15));
        using var doc = JsonDocument.Parse(await http.GetStringAsync(TestFeed ?? Feed).ConfigureAwait(false));
        var root = doc.RootElement;
        if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v', 'V'), out var v)) throw new JsonException("tag");
        v = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        if (v <= Current) return false;
        Latest = v;
        _asset = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (Ending.Length == 0 || !name.EndsWith(Ending, StringComparison.Ordinal) || name != Path.GetFileName(name)) continue;
            var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
            var url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (digest?.StartsWith("sha256:", StringComparison.Ordinal) == true && (TestFeed != null || url.StartsWith(Project + "/releases/download/", StringComparison.Ordinal)))
                _asset = new Asset(name, url, a.GetProperty("size").GetInt64(), digest["sha256:".Length..]);
        }
        return true;
    }

    private static async Task Fetch()
    {
        if (_asset is not { } asset) { Set(UpdateState.Failed, $"Version {Latest} isn't out for this system yet."); return; }
        var folder = Path.Combine(Store, Latest!.ToString(3));
        CleanUp(keep: folder);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, asset.Name);
        if (!Matches(file, asset))
        {
            Progress = 0;
            Set(UpdateState.Downloading);
            var part = file + ".part";
            using (var http = Client(TimeSpan.FromMinutes(60)))
            using (var answer = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                answer.EnsureSuccessStatusCode();
                await using var from = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var to = File.Create(part);
                var buffer = new byte[1 << 17];
                long done = 0;
                int shown = 0;
                while (true)
                {
                    // The long limit above is for a slow line; a dead one is given up after a minute of silence.
                    using var silence = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                    int n = await from.ReadAsync(buffer, silence.Token).ConfigureAwait(false);
                    if (n == 0) break;
                    await to.WriteAsync(buffer.AsMemory(0, n)).ConfigureAwait(false);
                    done += n;
                    if (done > asset.Size) break; // not the file that was announced
                    Progress = (double)done / asset.Size;
                    if ((int)(Progress * 100) == shown) continue;
                    shown = (int)(Progress * 100);
                    Changed?.Invoke();
                }
            }
            if (!Matches(part, asset))
            {
                File.Delete(part);
                Set(UpdateState.Failed, "The download was damaged. Try again.");
                return;
            }
            File.Move(part, file, overwrite: true);
        }
        _file = file;
        Set(UpdateState.Ready);
    }

    private static bool Matches(string file, Asset asset)
    {
        if (!File.Exists(file) || new FileInfo(file).Length != asset.Size) return false;
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Ready => _file != null && _asset != null && File.Exists(_file);

    private static IEnumerable<Version> Stored()
    {
        try { return Directory.Exists(Store) ? Directory.GetDirectories(Store).Select(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version(0, 0)).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>A newer version lies downloaded from an earlier day.</summary>
    public static bool Waiting => Stored().Any(v => v > Current);

    /// <summary>After an update: throws away the downloads it came from.</summary>
    public static void Tidy()
    {
        if (Stored().ToList() is { Count: > 0 } all && all.All(v => v <= Current)) Task.Run(() => CleanUp());
    }

    private static void CleanUp(string? keep = null)
    {
        try
        {
            if (!Directory.Exists(Store)) return;
            foreach (var d in Directory.GetDirectories(Store)) if (d != keep) Directory.Delete(d, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---------------------------------------------------------------- putting it in place

    /// <summary>
    /// The .deb: the system asks for the password and installs while the app is open. True when the app should now restart.
    /// Every other way waits for the app to close (<see cref="Launch"/>), so the answer is true at once.
    /// </summary>
    public static async Task<bool> Prepare()
    {
        if (State != UpdateState.Ready || _asset is not { } asset || !Ready) return false;
        // Checked again: the file has been lying in the user's folder since.
        if (!await Task.Run(() => Matches(_file!, asset))) { _file = null; Set(UpdateState.Failed, "The download was damaged. Try again."); return false; }
        if (Installed != Way.Deb) return true;
        Set(UpdateState.Installing);
        try
        {
            using var p = Process.Start(new ProcessStartInfo("/usr/bin/pkexec", ["/usr/bin/apt-get", "install", "-y", "--no-install-recommends", _file!]) { UseShellExecute = false });
            await p!.WaitForExitAsync();
            if (p.ExitCode == 0) return true;
            // 126: the password window was closed. 127: there is nothing on this desktop to ask for one.
            Set(UpdateState.Ready, p.ExitCode == 126 ? "" : $"Install it yourself: sudo apt install \"{_file}\"");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Set(UpdateState.Ready, $"Install it yourself: sudo apt install \"{_file}\""); }
        return false;
    }

    /// <summary>Called as the last thing this process does. True when the new version will be started from here.</summary>
    public static bool Launch()
    {
        if (_file is not { } file || Installed is Way.Deb or Way.ByHand) return false;
        try
        {
            switch (Installed)
            {
                case Way.Setup:
                    // Shows its progress window and no questions; UPDATE makes it open the app at the end (setup.iss).
                    Start(file, ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/UPDATE=1"]);
                    return true;
                case Way.Zip:
                    var fresh = Path.Combine(Path.GetDirectoryName(file)!, "app");
                    if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
                    ZipFile.ExtractToDirectory(file, fresh);
                    Start(Path.Combine(fresh, "VlcRedesign.exe"), [ReplaceArg, Here, Environment.ProcessId.ToString()]);
                    return true;
                case Way.AppImage:
                    var image = Environment.GetEnvironmentVariable("APPIMAGE")!;
                    var next = image + ".new";
                    File.Copy(file, next, overwrite: true);
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(next, (UnixFileMode)0b111_101_101);
                    File.Move(next, image, overwrite: true);
                    return false; // the usual restart opens the image again
                case Way.MacApp:
                    Start("/bin/sh", ["-c", MacScript, "update", Environment.ProcessId.ToString(), file, MacBundle!]);
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception) { Diagnostics.Note("update failed: " + ex.Message); }
        return false;
    }

    private static void Start(string program, string[] args) =>
        Process.Start(new ProcessStartInfo(program, args) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() })?.Dispose();

    // The old app is only moved aside once the new one is complete, and comes back if the last step fails.
    private const string MacScript = """
        while kill -0 "$1" 2>/dev/null; do sleep 0.2; done
        m=$(mktemp -d) && hdiutil attach "$2" -readonly -nobrowse -noautoopen -mountpoint "$m" -quiet || { open "$3"; exit 1; }
        new="$3.new"; old="$3.old"; rm -rf "$new" "$old"
        ditto "$m/VLC Redesigned.app" "$new" && codesign --verify "$new" && mv "$3" "$old" && { mv "$new" "$3" || mv "$old" "$3"; }
        rm -rf "$new" "$old"; hdiutil detach "$m" -quiet; rmdir "$m"; open "$3"
        """;

    public const string ReplaceArg = "--replace";

    /// <summary>The new version from the zip, run from where it was unpacked: takes the old one's place and opens it.</summary>
    public static int Replace(string folder, string oldProcess)
    {
        var exe = Path.Combine(folder, "VlcRedesign.exe");
        if (!File.Exists(exe)) return 1;
        try { using var old = Process.GetProcessById(int.Parse(oldProcess)); old.WaitForExit(20000); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException) { } // already gone
        int code = 0;
        var staged = Path.Combine(folder, ".update");
        try
        {
            // First everything next to the old files, which takes a while and can fail; then the quick renames.
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            var files = Directory.GetFiles(Here, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Here, f)).ToList();
            foreach (var f in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(staged, f))!);
                File.Copy(Path.Combine(Here, f), Path.Combine(staged, f));
            }
            // Plugins of an older libVLC must not stay behind.
            var libvlc = Path.Combine(folder, "libvlc");
            if (Directory.Exists(libvlc)) Retry(() => Directory.Delete(libvlc, true));
            foreach (var f in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, f))!);
                Retry(() => File.Move(Path.Combine(staged, f), Path.Combine(folder, f), overwrite: true));
            }
            Directory.Delete(staged, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Note("replace failed: " + ex.Message); code = 1; }
        Start(exe, []);
        return code;
    }

    private static void Retry(Action step)
    {
        for (int i = 0; ; i++)
        {
            try { step(); return; }
            catch (Exception ex) when (i < 20 && (ex is IOException or UnauthorizedAccessException)) { Thread.Sleep(250); }
        }
    }
}
