using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;

namespace VlcRedesign.Platform
{
    /// <summary>The app's main window and whether it is on its way out.</summary>
    public static class Lifetime
    {
        private static Avalonia.Controls.Window? _main;
        public static bool Closing { get; set; }

        /// <summary>The main window, also while it is still being made.</summary>
        public static Avalonia.Controls.Window? Main
        {
            get => _main;
            set
            {
                _main = value;
                if (value != null) value.Closed += (_, _) => { if (ReferenceEquals(_main, value)) _main = null; Closing = true; };
            }
        }
    }

    public static class Wait
    {
        /// <summary>The result of a task, with the window kept alive meanwhile: what a modal call is in WPF.</summary>
        public static T For<T>(Task<T> task)
        {
            Pump(task);
            return task.GetAwaiter().GetResult();
        }

        public static void For(Task task)
        {
            Pump(task);
            task.GetAwaiter().GetResult();
        }

        private static void Pump(Task task)
        {
            if (task.IsCompleted) return;
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }
    }

    public static class Screens
    {
        public static IReadOnlyList<Screen> All => Lifetime.Main?.Screens.All ?? [];
        public static Screen? Primary => Lifetime.Main?.Screens.Primary ?? (All.Count > 0 ? All[0] : null);
    }
}

namespace VlcRedesign.Services
{
    public sealed record ScreenInfo(Avalonia.PixelRect Bounds);

    /// <summary>The screens, for how large a picture is worth drawing. Recording them is not part of this build.</summary>
    public static class ScreenCapture
    {
        public static List<ScreenInfo> Screens() => Platform.Screens.All.Select(s => new ScreenInfo(s.Bounds)).ToList();
    }

    internal static class Native
    {
        public static int DoubleClickMs => 500;

        private static System.Diagnostics.Process? _awake;
        private static bool _on;

        private static IntPtr _activity;

        /// <summary>
        /// macOS saves power by letting timers run late together, tens of milliseconds for a program it thinks is not urgent: libVLC
        /// then wakes up too late for its pictures and throws them away. While something plays this says that it is urgent, as
        /// players do there.
        /// </summary>
        public static void ExactTimers(bool on)
        {
            if (!OperatingSystem.IsMacOS() || on == (_activity != IntPtr.Zero)) return;
            var info = Send(Class("NSProcessInfo"), Selector("processInfo"));
            if (on)
            {
                // NSActivityUserInitiatedAllowingIdleSystemSleep and NSActivityLatencyCritical; staying awake is a setting of its own.
                var reason = Send(Class("NSString"), Selector("stringWithUTF8String:"), "Playing");
                _activity = Send(Send(info, Selector("beginActivityWithOptions:reason:"), 0xFF_00EF_FFFFul, reason), Selector("retain"));
            }
            else
            {
                Send(info, Selector("endActivity:"), _activity);
                Send(_activity, Selector("release"));
                _activity = IntPtr.Zero;
            }
        }

        private const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern IntPtr Class([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern IntPtr Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr to, IntPtr message);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr to, IntPtr message, IntPtr a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr to, IntPtr message, [MarshalAs(UnmanagedType.LPUTF8Str)] string a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr to, IntPtr message, ulong a, IntPtr b);

        /// <summary>Keeps the display awake while video plays, with the system's own helper for it.</summary>
        public static void KeepDisplayOn(bool on)
        {
            if (on == _on) return;
            _on = on;
            try
            {
                if (!on) { _awake?.Kill(true); _awake?.Dispose(); _awake = null; return; }
                // Both end with this process: caffeinate watches it, and the inhibited command waits for it.
                int pid = Environment.ProcessId;
                var start = OperatingSystem.IsMacOS() ? new System.Diagnostics.ProcessStartInfo("/usr/bin/caffeinate", ["-d", "-i", "-w", pid.ToString()])
                    : OperatingSystem.IsLinux() ? new System.Diagnostics.ProcessStartInfo("systemd-inhibit",
                        ["--what=idle:sleep", "--who=VLC Media Player", "--why=Playing video", "--mode=block", "tail", "--pid=" + pid, "-f", "/dev/null"])
                    : null;
                if (start == null) return;
                start.UseShellExecute = false;
                start.RedirectStandardOutput = start.RedirectStandardError = true;
                _awake = System.Diagnostics.Process.Start(start);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Diagnostics.Note("keep display on: " + ex.Message); }
        }
    }

    /// <summary>File-manager order ("Episode 2" before "Episode 10").</summary>
    public sealed class NaturalComparer : IComparer<string?>
    {
        public static readonly NaturalComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            x ??= "";
            y ??= "";
            int i = 0, j = 0;
            while (i < x.Length && j < y.Length)
            {
                if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
                {
                    int a = i, b = j;
                    while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                    while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                    var m = x.AsSpan(a, i - a).TrimStart('0');
                    var n = y.AsSpan(b, j - b).TrimStart('0');
                    int c = m.Length != n.Length ? m.Length - n.Length : m.SequenceCompareTo(n);
                    if (c != 0) return c;
                    continue;
                }
                int d = string.Compare(x, i, y, j, 1, StringComparison.CurrentCultureIgnoreCase);
                if (d != 0) return d;
                i++;
                j++;
            }
            int rest = (x.Length - i) - (y.Length - j);
            return rest != 0 ? rest : string.CompareOrdinal(x, y);
        }
    }

    internal static class SystemFeatures
    {
        public static bool ScreenCapture => false;
        public static bool Tray => false;
        public static bool OtherAudio => false;
        public static bool NativeVideo => false;
        public static bool FFmpeg => Platform.FFmpegLoader.Available;
        public static bool RaisePriority => false;

        /// <summary>The theme choice that follows the system. Stored under this name in settings.json.</summary>
        public const string SystemTheme = "Same as system";

        public static bool SystemIsLight() =>
            Avalonia.Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Light;

        public static FontFamily Inter() => new("avares://VlcRedesign/Assets/Fonts#Inter");
        public const string SystemFont = "$Default";

        /// <summary>The user's own Videos, Music or Pictures folder, to save in. A Linux desktop may not have one: the home folder then.</summary>
        public static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder) is { Length: > 0 } path ? path
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>Opens the file manager with this file selected.</summary>
        public static void Reveal(string file)
        {
            if (OperatingSystem.IsWindows()) Start("explorer.exe", $"/select,{file}");
            else if (OperatingSystem.IsMacOS()) Start("/usr/bin/open", "-R", file);
            // The file managers of GNOME, KDE, Xfce and Cinnamon answer this call; anything else gets the folder.
            else if (!Start("dbus-send", "--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "--type=method_call",
                         "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems", "array:string:" + new Uri(file).AbsoluteUri, "string:"))
                Open(System.IO.Path.GetDirectoryName(file) ?? file);
        }

        /// <summary>Opens a folder, file or link with what the system uses for it.</summary>
        public static void Open(string what)
        {
            if (OperatingSystem.IsWindows()) Start("explorer.exe", what);
            else Start(OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open", what);
        }

        private static bool Start(string program, params string[] args)
        {
            try
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, args) { UseShellExecute = false, CreateNoWindow = true });
                if (program != "dbus-send" || p == null) return p != null;
                return p.WaitForExit(1500) && p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception ex) { Diagnostics.Note($"{program}: {ex.Message}"); return false; }
        }

        private static readonly string Name = OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : "the system";

        /// <summary>A text that names parts of Windows, in this system's words.</summary>
        public static string Words(string text) => text
            .Replace("Same as Windows", SystemTheme)
            .Replace("Windows' own", "Your own")
            .Replace("Windows' Videos", "your Videos")
            .Replace("saved playback positions and the taskbar's recent list will", "and saved playback positions will")
            .Replace("item, saved playback position and the taskbar's recent list.", "item and saved playback position.")
            .Replace("items, and saved", "items and saved")
            .Replace("for your Windows account", "for your user account")
            .Replace("File Explorer", OperatingSystem.IsMacOS() ? "Finder" : "the file manager")
            .Replace("Explorer", OperatingSystem.IsMacOS() ? "Finder" : "the file manager")
            .Replace("Windows", Name);

        // Linux: a broken VA-API driver shows garbage or nothing, so it is a choice and not the default.
        public static readonly string HardwareDecoder = OperatingSystem.IsLinux() ? "none" : "any";
        public static readonly string[] HardwareChoices = OperatingSystem.IsLinux() ? ["Automatic", "VA-API", "VDPAU", "Off"] : ["Automatic", "Off"];
        public static string? HardwareChoice(string choice) => choice switch { "VA-API" => "vaapi", "VDPAU" => "vdpau_avcodec", _ => null };

        // macOS: VideoToolbox is a decoder of its own in libVLC, which comes first and never looks at avcodec-hw. "Off", and the
        // films that are decoded without it so that their subtitles can be drawn in, need FFmpeg's decoder asked for by name.
        public static readonly string? SoftwareDecoding = OperatingSystem.IsMacOS() ? ":codec=avcodec,any" : null;
    }

    /// <summary>Another app's sound is not known here (see <see cref="SystemFeatures.OtherAudio"/>).</summary>
    public static class OtherAudio { public static float Peak() => 0; }
}
