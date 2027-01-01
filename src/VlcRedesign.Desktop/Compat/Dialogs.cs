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
            return dir.Length > 0 && Directory.Exists(dir) ? await p.TryGetFolderFromPathAsync(dir) : null;
        }

        protected void Keep(string? path)
        {
            if (ClientGuid is { } g && path != null && Path.GetDirectoryName(path) is { Length: > 0 } dir) Last[g] = dir;
        }

        public bool? ShowDialog(TopLevel? owner = null)
        {
            var top = owner ?? Lifetime.Main;
            System.Windows.Controls.ContextMenu.CloseAll();
            return top != null && Wait.For(Ask(top.StorageProvider));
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
            FileNames = got.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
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
            Keep(FolderNames.FirstOrDefault());
            return FolderNames.Length > 0;
        }
    }
}
