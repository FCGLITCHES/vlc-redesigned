using Avalonia.Controls;
using Avalonia.Platform.Storage;
using VlcRedesign.Platform;

namespace Microsoft.Win32
{
    /// <summary>The system's own file pickers behind WPF's dialog classes. The last folder is kept per kind of picker.</summary>
    public abstract class CommonDialog
    {
        private static readonly Dictionary<Guid, string> Last = new();
        public string Title { get; set; } = "";
        public Guid? ClientGuid { get; set; }
        public string InitialDirectory { get; set; } = "";
        public string DefaultDirectory { get; set; } = "";

        protected async Task<IStorageFolder?> Start(IStorageProvider p)
        {
            var dir = InitialDirectory.Length > 0 ? InitialDirectory : ClientGuid is { } g && Last.TryGetValue(g, out var l) ? l : DefaultDirectory;
            if (dir.Length == 0 || !Directory.Exists(dir)) dir = OperatingSystem.IsLinux() ? FirstPlace() : "";
            return dir.Length > 0 ? await p.TryGetFolderFromPathAsync(dir) : null;
        }

        /// <summary>Left to itself GTK starts at "Recent", which is often empty and, for a folder, leaves nothing to choose: the videos, or home when there are none.</summary>
        private static string FirstPlace()
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            try { if (videos.Length > 0 && Directory.EnumerateFileSystemEntries(videos).Any()) return videos; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        protected void Keep(string? path)
        {
            if (ClientGuid is { } g && path != null && Path.GetDirectoryName(path) is { Length: > 0 } dir) Last[g] = dir;
        }

        /// <summary>The picker didn't come up, or what was picked can't be reached: a title and what to do about it.</summary>
        public static event Action<string, string>? Failed;

        protected static void Fail(string title, string body) => Failed?.Invoke(title, body);

        /// <returns>False when the user closed it, null when it failed.</returns>
        public bool? ShowDialog(TopLevel? owner = null)
        {
            var top = owner ?? Lifetime.Main;
            System.Windows.Controls.ContextMenu.CloseAll();
            if (top == null) return false;
            try { return Wait.For(Ask(top.StorageProvider)); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A desktop without a file picker of its own (no xdg-desktop-portal and no GTK), or one that answers wrongly.
                VlcRedesign.Services.Usage.Error(ex, fatal: false);
                Fail("The file window didn't open", OperatingSystem.IsLinux()
                    ? "Your desktop has no file picker for apps. Install xdg-desktop-portal-gtk, or drop files on this window."
                    : "Drop files or folders on this window instead.");
                return null;
            }
        }

        protected abstract Task<bool> Ask(IStorageProvider p);

        // "Media files|*.mp4;*.mkv|All files|*.*"
        protected static List<FilePickerFileType> Types(string filter)
        {
            var parts = filter.Split('|');
            var types = new List<FilePickerFileType>();
            for (int i = 0; i + 1 < parts.Length; i += 2)
            {
                var patterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                // Linux pickers match case: a camera's .MP4 is a video too.
                if (OperatingSystem.IsLinux()) patterns = patterns.Concat(patterns.Select(p => p.ToUpperInvariant())).Distinct().ToArray();
                types.Add(patterns.Contains("*.*")
                    ? new FilePickerFileType(parts[i]) { Patterns = ["*"], AppleUniformTypeIdentifiers = ["public.item"], MimeTypes = ["*/*"] }
                    : new FilePickerFileType(parts[i]) { Patterns = patterns });
            }
            return types;
        }
    }

    public sealed class OpenFileDialog : CommonDialog
    {
        public bool Multiselect { get; set; }
        public string Filter { get; set; } = "";
        public bool CheckFileExists { get; set; } = true;
        public string[] FileNames { get; private set; } = [];
        public string FileName { get => FileNames.FirstOrDefault() ?? ""; set { } }

        protected override async Task<bool> Ask(IStorageProvider p)
        {
            var got = await p.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Title, AllowMultiple = Multiselect, FileTypeFilter = Types(Filter), SuggestedStartLocation = await Start(p) });
            // A file on a server the desktop has opened (smb://, sftp://) has no path here, and libVLC takes its address.
            FileNames = got.Select(f => f.TryGetLocalPath() ?? (f.Path is { IsAbsoluteUri: true, IsFile: false } at ? at.ToString() : null)).OfType<string>().ToArray();
            if (got.Count > 0 && FileNames.Length == 0) Fail("These files can't be reached", "Copy them to this computer first, or open them from your file manager.");
            Keep(FileNames.FirstOrDefault());
            return FileNames.Length > 0;
        }
    }

    public sealed class SaveFileDialog : CommonDialog
    {
        public string Filter { get; set; } = "";
        public string FileName { get; set; } = "";
        public string DefaultExt { get; set; } = "";
        public bool AddExtension { get; set; } = true;
        public bool OverwritePrompt { get; set; } = true;
        public int FilterIndex { get; set; } = 1;

        protected override async Task<bool> Ask(IStorageProvider p)
        {
            var got = await p.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Title, FileTypeChoices = Types(Filter), SuggestedFileName = Path.GetFileName(FileName), DefaultExtension = DefaultExt.TrimStart('.'),
                ShowOverwritePrompt = OverwritePrompt, SuggestedStartLocation = await Start(p),
            });
            if (got?.TryGetLocalPath() is not { } path) return false;
            FileName = path;
            Keep(path);
            return true;
        }
    }

    public sealed class OpenFolderDialog : CommonDialog
    {
        public bool Multiselect { get; set; }
        public string[] FolderNames { get; private set; } = [];
        public string FolderName { get => FolderNames.FirstOrDefault() ?? ""; set { } }

        protected override async Task<bool> Ask(IStorageProvider p)
        {
            var got = await p.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Title, AllowMultiple = Multiselect, SuggestedStartLocation = await Start(p) });
            FolderNames = got.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            if (got.Count > 0 && FolderNames.Length == 0) Fail("This folder can't be reached", "VLC opens folders on this computer, or ones that are mounted in it.");
            Keep(FolderNames.FirstOrDefault());
            return FolderNames.Length > 0;
        }
    }
}
