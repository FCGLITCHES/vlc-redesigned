using System.Runtime.InteropServices;
using System.Text;

namespace VlcRedesign.Services;

/// <summary>Which app opens videos, music and playlists: Launch Services on macOS, the desktop's mimeapps.list on Linux.</summary>
internal static class DefaultPlayer
{
    public const string AppName = "VLC Redesigned";
    public static bool SetsItself => true;
    public static readonly string How = OperatingSystem.IsMacOS() ? Mac.AsksEach ? "macOS asks about each file type in turn. Choose Use “VLC Redesigned” each time." : "You can change this later in the Finder: Get Info, Open with."
        : "You can change this later in your desktop's own settings, under Default Apps.";

    public static string? Blocked => OperatingSystem.IsMacOS() ? Mac.Blocked : null;

    public static (string App, bool Ours) Opens(string ext) =>
        OperatingSystem.IsMacOS() ? Mac.Opens(ext) : OperatingSystem.IsLinux() ? Linux.Opens(ext) : ("", false);

    /// <summary>Makes the player the default for videos, or for music and playlists.</summary>
    public static async Task<bool> Choose(bool video)
    {
        try { return OperatingSystem.IsMacOS() ? await Mac.Set(video) : OperatingSystem.IsLinux() && Linux.Set(video); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Note("default player: " + ex.Message); return false; }
    }

    /// <summary>An AppImage that was moved or replaced by a newer one: the desktop would look for it where it was. Called at each start.</summary>
    public static void Keep()
    {
        try { if (OperatingSystem.IsLinux()) Linux.Keep(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Note("menu entry: " + ex.Message); }
    }

    private static IEnumerable<string> Extensions(bool video) => video ? MediaFormats.Video : MediaFormats.Audio.Concat(MediaFormats.Playlists);

    private static class Linux
    {
        private const string Entry = "vlc-redesigned.desktop", Section = "[Default Applications]";

        // The same types as in installer/desktop/vlc-redesigned.desktop.
        private static readonly string[] Video =
        [
            "video/mp4", "video/x-matroska", "video/webm", "video/x-msvideo", "video/quicktime", "video/mpeg", "video/mp2t", "video/ogg", "video/x-ms-wmv",
            "video/x-flv", "video/3gpp", "video/3gpp2", "video/vnd.rn-realvideo", "video/x-m4v",
        ];
        private static readonly string[] Audio =
        [
            "audio/mpeg", "audio/flac", "audio/ogg", "audio/x-vorbis+ogg", "audio/opus", "audio/x-opus+ogg", "audio/mp4", "audio/x-m4b", "audio/aac", "audio/x-wav", "audio/wav", "audio/vnd.wave",
            "audio/x-aiff", "audio/x-ms-wma", "audio/x-matroska", "audio/midi", "audio/ac3", "audio/x-ape", "audio/x-wavpack",
            "application/vnd.apple.mpegurl", "audio/x-mpegurl", "audio/x-scpls", "application/xspf+xml", "application/ogg",
        ];
        private static string Type(string ext) => ext switch
        {
            ".mp4" => "video/mp4", ".mkv" => "video/x-matroska", ".webm" => "video/webm", ".avi" => "video/x-msvideo", ".mov" => "video/quicktime", ".wmv" => "video/x-ms-wmv",
            ".mp3" => "audio/mpeg", ".flac" => "audio/flac", ".m4a" => "audio/mp4", ".ogg" => "audio/x-vorbis+ogg", ".wav" => "audio/x-wav", ".opus" => "audio/x-opus+ogg",
            _ => "",
        };

        private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        private static string From(string variable, string otherwise) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } v ? v : otherwise;
        private static string Config => From("XDG_CONFIG_HOME", Path.Combine(Home, ".config"));
        private static string Data => From("XDG_DATA_HOME", Path.Combine(Home, ".local/share"));
        private static IEnumerable<string> DataDirs => From("XDG_DATA_DIRS", "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries).Prepend(Data);

        /// <summary>The order of the freedesktop.org specification: the user's lists, the system's, then whatever says it can open it.</summary>
        public static (string App, bool Ours) Opens(string ext)
        {
            string type = Type(ext);
            if (type.Length == 0) return ("", false);
            string[] desktops = From("XDG_CURRENT_DESKTOP", "").ToLowerInvariant().Split(':', StringSplitOptions.RemoveEmptyEntries);
            var folders = From("XDG_CONFIG_DIRS", "/etc/xdg").Split(':', StringSplitOptions.RemoveEmptyEntries).Prepend(Config).Concat(DataDirs.Select(d => Path.Combine(d, "applications")));
            foreach (var file in folders.SelectMany(f => desktops.Select(d => Path.Combine(f, d + "-mimeapps.list")).Append(Path.Combine(f, "mimeapps.list"))))
                if (Listed(file, Section, type) is { } found) return found;
            foreach (var folder in DataDirs)
                if (Listed(Path.Combine(folder, "applications/mimeinfo.cache"), "[MIME Cache]", type) is { } found) return found;
            return ("", false);
        }

        private static (string, bool)? Listed(string file, string section, string type)
        {
            if (!File.Exists(file)) return null;
            bool inside = false;
            foreach (var line in File.ReadLines(file))
            {
                if (line.StartsWith('[')) inside = line.Trim() == section;
                else if (inside && line.StartsWith(type + "=", StringComparison.Ordinal))
                    foreach (var entry in line[(type.Length + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (Find(entry) is { } at) return (NameOf(at), entry == Entry);
            }
            return null;
        }

        private static string? Find(string entry) => DataDirs.Select(d => Path.Combine(d, "applications", entry)).FirstOrDefault(File.Exists);
        private static string NameOf(string entry) => File.ReadLines(entry).FirstOrDefault(l => l.StartsWith("Name=", StringComparison.Ordinal))?[5..] ?? Path.GetFileNameWithoutExtension(entry);

        public static bool Set(bool video)
        {
            Describe();
            string file = Path.Combine(Config, "mimeapps.list");
            var lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : [];
            int at = lines.FindIndex(l => l.Trim() == Section);
            if (at < 0) { if (lines.Count > 0 && lines[^1].Length > 0) lines.Add(""); lines.Add(Section); at = lines.Count - 1; }
            var types = video ? Video : Audio;
            for (int i = at + 1; i < lines.Count && !lines[i].StartsWith('[');)
                if (types.Contains(lines[i].Split('=')[0].Trim())) lines.RemoveAt(i); else i++;
            lines.InsertRange(at + 1, types.Select(t => $"{t}={Entry}"));
            Write(file, string.Join('\n', lines) + "\n");
            return true;
        }

        public static void Keep()
        {
            // Only where this wrote one before: an AppImage that was never made the default leaves nothing behind.
            if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } && File.Exists(Path.Combine(Data, "applications", Entry))) Describe();
        }

        /// <summary>An AppImage, or a copy that wasn't installed, has no place in the menu yet, and only what is there can be a default.</summary>
        private static void Describe()
        {
            string? image = Environment.GetEnvironmentVariable("APPIMAGE");
            if (string.IsNullOrEmpty(image) && Find(Entry) != null) return;
            string program = string.IsNullOrEmpty(image) ? Environment.ProcessPath! : image, entry = Path.Combine(Data, "applications", Entry);
            // Quoted only where it must be: xdg-open without a desktop around it doesn't understand quotes.
            string quoted = program.All(c => char.IsLetterOrDigit(c) || c is '/' or '.' or '_' or '-' or '+') ? program : "\"" + program.Replace("\\", @"\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%") + "\"";
            string text = $"""
                [Desktop Entry]
                Type=Application
                Name={AppName}
                GenericName=Media player
                Comment=Play films, music and streams
                Exec={quoted.Replace("\\", @"\\")} %U
                Icon=vlc-redesigned
                Terminal=false
                Categories=AudioVideo;Player;Video;Audio;
                StartupWMClass=VlcRedesign
                MimeType={string.Join(';', Video.Concat(Audio))};

                """.ReplaceLineEndings("\n");
            if (File.Exists(entry) && File.ReadAllText(entry) == text) return;
            Write(entry, text);
            using var logo = Avalonia.Platform.AssetLoader.Open(new Uri("avares://VlcRedesign/Assets/Icons/logo.svg"));
            string icon = Path.Combine(Data, "icons/hicolor/scalable/apps/vlc-redesigned.svg");
            Directory.CreateDirectory(Path.GetDirectoryName(icon)!);
            using var to = File.Create(icon);
            logo.CopyTo(to);
        }

        // In one step: the file manager may be reading it, and it holds the user's other choices. A link (dotfiles) stays one.
        private static void Write(string file, string text)
        {
            if (File.Exists(file)) file = File.ResolveLinkTarget(file, true)?.FullName ?? file;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".vlc-redesigned", text);
            File.Move(file + ".vlc-redesigned", file, true);
        }
    }

    private static class Mac
    {
        private const string Id = "io.github.fcglitches.vlc-redesigned";
        private const string Services = "/System/Library/Frameworks/CoreServices.framework/CoreServices", Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private const string ObjC = "/usr/lib/libobjc.A.dylib";

        /// <summary>From 26.4 on macOS has the user confirm every single type that another app opens.</summary>
        public static readonly bool AsksEach = OperatingSystem.IsMacOSVersionAtLeast(26, 4);

        private const uint Utf8 = 0x08000100, AllRoles = 0xFFFFFFFF;

        /// <summary>The .app this runs from, or null.</summary>
        private static string? Bundle => Environment.ProcessPath is { } p && p.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal) is > 0 and var at ? p[..(at + 4)] : null;

        // From the disk image, or where macOS runs a download from until it is moved: both are gone later.
        public static string? Blocked => Bundle is not { } app || app.StartsWith("/Volumes/", StringComparison.Ordinal) || app.Contains("/AppTranslocation/", StringComparison.Ordinal)
            ? "Move VLC Redesigned to your Applications folder first, and open it from there." : null;

        public static (string App, bool Ours) Opens(string ext)
        {
            IntPtr type = TypeOf(ext), id = type == 0 ? 0 : LSCopyDefaultRoleHandlerForContentType(type, AllRoles);
            try
            {
                if (id == 0) return ("", false);
                if (string.Equals(Text(id), Id, StringComparison.OrdinalIgnoreCase)) return (AppName, true);
                IntPtr urls = LSCopyApplicationURLsForBundleIdentifier(id, 0);
                if (urls == 0) return (Text(id), false);
                IntPtr path = CFArrayGetCount(urls) > 0 ? CFURLCopyPath(CFArrayGetValueAtIndex(urls, 0)) : 0;
                string name = path == 0 ? Text(id) : Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(Text(path)).TrimEnd('/'));
                Release(path); Release(urls);
                return (name, false);
            }
            finally { Release(id); Release(type); }
        }

        public static async Task<bool> Set(bool video)
        {
            if (Blocked != null) return false;
            byte[] at = Encoding.UTF8.GetBytes(Bundle!);
            IntPtr url = CFURLCreateFromFileSystemRepresentation(0, at, at.Length, true);
            LSRegisterURL(url, true);
            NativeLibrary.Load("/System/Library/Frameworks/UniformTypeIdentifiers.framework/UniformTypeIdentifiers");
            IntPtr workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
            var common = video ? MediaFormats.CommonVideo : MediaFormats.CommonAudio;
            bool all = true;
            foreach (var ext in common.Concat(Extensions(video).Except(common)))
            {
                var (app, ours) = Opens(ext);
                // The rarer types only where that takes no question: nobody wants thirty of them.
                if (ours || (AsksEach && app.Length > 0 && !common.Contains(ext))) continue;
                IntPtr id = TypeOf(ext), type = id == 0 ? 0 : Send(objc_getClass("UTType"), sel_registerName("typeWithIdentifier:"), id);
                Release(id);
                if (type == 0) continue;
                // One after the other: asked all at once, the questions pile up on the screen.
                _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                SetDefault(workspace, sel_registerName("setDefaultApplicationAtURL:toOpenContentType:completionHandler:"), url, type, Block);
                bool done = await _answer.Task;
                Diagnostics.Note($"default for {ext}: {done}");
                if (common.Contains(ext)) all &= done;
            }
            Release(url);
            return all;
        }

        private static TaskCompletionSource<bool>? _answer;

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
        private static void Answered(IntPtr block, IntPtr error) => _answer?.TrySetResult(error == 0);

        /// <summary>The completion handler as Objective-C wants it: a block that holds nothing, so one serves every call.</summary>
        private static readonly unsafe IntPtr Block = MakeBlock();
        private static unsafe IntPtr MakeBlock()
        {
            var memory = (nint*)NativeMemory.AllocZeroed(7, (nuint)sizeof(nint));
            memory[0] = NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libSystem.B.dylib"), "_NSConcreteGlobalBlock");
            memory[1] = 1 << 28; // BLOCK_IS_GLOBAL, and four bytes that are reserved
            memory[2] = (nint)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&Answered;
            memory[3] = (nint)(memory + 5); // its description: nothing, and the size of the four fields and a spare
            memory[6] = 5 * sizeof(nint);
            return (IntPtr)memory;
        }

        private static IntPtr TypeOf(string ext)
        {
            IntPtr tag = CFString(ext[1..]), tags = CFString("public.filename-extension");
            IntPtr type = UTTypeCreatePreferredIdentifierForTag(tags, tag, 0);
            Release(tag); Release(tags);
            return type;
        }

        private static IntPtr CFString(string s) => CFStringCreateWithCString(0, Encoding.UTF8.GetBytes(s + "\0"), Utf8);
        private static string Text(IntPtr s)
        {
            var bytes = new byte[2048];
            return CFStringGetCString(s, bytes, bytes.Length, Utf8) ? Encoding.UTF8.GetString(bytes, 0, Array.IndexOf(bytes, (byte)0)) : "";
        }
        private static void Release(IntPtr o) { if (o != 0) CFRelease(o); }

        [DllImport(Services)] private static extern int LSRegisterURL(IntPtr url, [MarshalAs(UnmanagedType.I1)] bool update);
        [DllImport(Services)] private static extern IntPtr LSCopyDefaultRoleHandlerForContentType(IntPtr type, uint role);
        [DllImport(Services)] private static extern IntPtr LSCopyApplicationURLsForBundleIdentifier(IntPtr bundle, IntPtr error);
        [DllImport(Services)] private static extern IntPtr UTTypeCreatePreferredIdentifierForTag(IntPtr tagClass, IntPtr tag, IntPtr conformsTo);
        [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr to, IntPtr message);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr to, IntPtr message, IntPtr a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SetDefault(IntPtr to, IntPtr message, IntPtr app, IntPtr type, IntPtr block);
        [DllImport(Foundation)] private static extern IntPtr CFStringCreateWithCString(IntPtr allocator, byte[] text, uint encoding);
        [DllImport(Foundation)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
        [DllImport(Foundation)] private static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] path, nint length, [MarshalAs(UnmanagedType.I1)] bool folder);
        [DllImport(Foundation)] private static extern IntPtr CFURLCopyPath(IntPtr url);
        [DllImport(Foundation)] private static extern nint CFArrayGetCount(IntPtr array);
        [DllImport(Foundation)] private static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);
        [DllImport(Foundation)] private static extern void CFRelease(IntPtr o);
    }
}
