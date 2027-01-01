using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using VlcRedesign.Services;

namespace VlcRedesign.Platform;

/// <summary>
/// Finds libVLC. In order: the folder in VLC_REDESIGNED_LIBVLC, one bundled with the app, the system's. The folder may
/// be a VLC.app, its MacOS folder, or any folder with the libraries; the plugins next to them are used with them.
/// </summary>
internal static class LibVlcLoader
{
    private static IntPtr _vlc, _core;
    private static string _from = "";

    /// <summary>Where libVLC was loaded from, for the statistics and error texts.</summary>
    public static string From => _from;

    public static void Attach()
    {
        NativeLibrary.SetDllImportResolver(typeof(LibVlcLoader).Assembly, Resolve);
        if (!OperatingSystem.IsWindows()) NativeLibrary.SetDllImportResolver(typeof(LibVLC).Assembly, Resolve);
        FFmpegLoader.Attach();
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? paths)
    {
        string plain = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        if (plain is not ("libvlc" or "libvlccore")) return IntPtr.Zero;
        Load();
        return plain == "libvlc" ? _vlc : _core;
    }

    /// <summary>Loads the libraries once; safe on any thread.</summary>
    public static void Load()
    {
        lock (typeof(LibVlcLoader))
        {
            if (_vlc != IntPtr.Zero) return;
            string wanted = Environment.GetEnvironmentVariable("VLC_REDESIGNED_LIBVLC") ?? "";
            if (OperatingSystem.IsWindows())
            {
                if (wanted.Length > 0) Core.Initialize(wanted);
                else Core.Initialize();
                NativeLibrary.TryLoad("libvlccore", out _core);
                NativeLibrary.TryLoad("libvlc", out _vlc);
                _from = wanted.Length > 0 ? wanted : Path.Combine(AppContext.BaseDirectory, "libvlc");
                return;
            }
            foreach (var folder in Folders(wanted))
                if (TryFolder(folder)) return;
            if (OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libvlccore.so.9", out _core) && NativeLibrary.TryLoad("libvlc.so.5", out _vlc))
            {
                _from = "the system";
                return;
            }
            throw new DllNotFoundException(OperatingSystem.IsMacOS()
                ? "libVLC was not found. Install VLC in Applications, or set VLC_REDESIGNED_LIBVLC to a VLC.app."
                : "libVLC was not found. Install the package vlc (or libvlc5 and vlc-plugin-base), or set VLC_REDESIGNED_LIBVLC to its folder.");
        }
    }

    private static IEnumerable<string> Folders(string wanted)
    {
        if (wanted.Length > 0) { yield return wanted; yield break; }
        yield return Path.Combine(AppContext.BaseDirectory, "libvlc");
        if (!OperatingSystem.IsMacOS()) yield break;
        // Inside an app bundle the libraries sit in Contents/Frameworks.
        yield return Path.Combine(AppContext.BaseDirectory, "..", "Frameworks", "libvlc");
        yield return "/Applications/VLC.app";
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications", "VLC.app");
    }

    private static bool TryFolder(string root)
    {
        root = Path.GetFullPath(root);
        string vlc = OperatingSystem.IsMacOS() ? "libvlc.dylib" : "libvlc.so.5", core = OperatingSystem.IsMacOS() ? "libvlccore.dylib" : "libvlccore.so.9";
        foreach (var sub in new[] { "", "lib", "Contents/MacOS/lib" })
        {
            var lib = Path.Combine(root, sub);
            if (!File.Exists(Path.Combine(lib, vlc))) continue;
            foreach (var plugins in new[] { Path.Combine(lib, "plugins"), Path.Combine(lib, "..", "plugins"), Path.Combine(lib, "vlc", "plugins") })
                if (Directory.Exists(plugins)) { SetEnvironment("VLC_PLUGIN_PATH", Path.GetFullPath(plugins)); break; }
            if (!NativeLibrary.TryLoad(Path.Combine(lib, core), out _core) || !NativeLibrary.TryLoad(Path.Combine(lib, vlc), out _vlc)) continue;
            _from = lib;
            // On macOS LibVLCSharp looks for the libraries itself, in places of its own, unless it is given the folder.
            if (OperatingSystem.IsMacOS()) Core.Initialize(lib);
            return true;
        }
        return false;
    }

    // Environment.SetEnvironmentVariable changes .NET's own copy on these systems; libVLC reads the process's.
    private static void SetEnvironment(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        if (!OperatingSystem.IsWindows()) setenv(name, value, 1);
    }

    [DllImport("libc", EntryPoint = "setenv")]
    private static extern int setenv([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int overwrite);
}

/// <summary>
/// FFmpeg, for reverse playback, the waveform, the visualizers and reading a video's colours: copies beside the app, or the
/// system's when it is version 7. Without it those parts stay off and the rest of the player works. The binding finds
/// the libraries in the same places by itself; this only asks whether they are there.
/// </summary>
internal static class FFmpegLoader
{
    /// <summary>FFmpeg 7's libraries are here.</summary>
    public static bool Available { get; private set; }

    public static void Attach()
    {
        if (OperatingSystem.IsWindows()) { Available = true; return; }
        // In the order they need each other.
        Available = new[] { ("avutil", 59), ("swresample", 5), ("swscale", 8), ("avcodec", 61), ("avformat", 61) }.All(l =>
        {
            string file = OperatingSystem.IsMacOS() ? $"lib{l.Item1}.{l.Item2}.dylib" : $"lib{l.Item1}.so.{l.Item2}";
            return NativeLibrary.TryLoad(Path.Combine(AppContext.BaseDirectory, file), out _) || NativeLibrary.TryLoad(file, out _);
        });
        if (!Available) Diagnostics.Note("FFmpeg 7 not found: reverse playback, waveform and visualizer are off");
    }
}