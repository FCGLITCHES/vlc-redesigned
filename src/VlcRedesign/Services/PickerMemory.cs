namespace VlcRedesign.Services;

/// <summary>
/// ClientGuid per kind of file picker. Windows keeps the last folder (and view) per GUID, so picking a subtitle no
/// longer moves the next "Open Files" away from the media folder. Never change these: a new GUID forgets the folder.
/// </summary>
public static class PickerMemory
{
    /// <summary>Media to play, queue, convert or add to a playlist or library folder.</summary>
    public static readonly Guid Media = new("8eb0da2c-eff1-4e8a-88d5-22fb625c0e0a");
    /// <summary>Subtitle and extra audio track files.</summary>
    public static readonly Guid Tracks = new("cc5f3686-9b69-48e8-96dd-a0d25a53c1f6");
    public static readonly Guid PlaylistExport = new("e4939f5e-a64b-4cbc-8491-989a150d9839");
    public static readonly Guid ConvertOutput = new("a8f000fe-7d0e-4dd1-80aa-f2f32c1b66cc");
    public static readonly Guid Images = new("d32cc50f-4cca-411f-b45e-71dbff396b5a");
    public static readonly Guid DiscImage = new("b01641fe-be92-4456-90c1-1c3fcf116759");
    /// <summary>Folders added to the music / video library.</summary>
    public static readonly Guid LibraryFolders = new("f4c81227-d66d-427b-9ea6-de7cae672627");
    /// <summary>Paths in Settings (snapshot folder, record folder, files…).</summary>
    public static readonly Guid SettingsPaths = new("968c357f-8209-4627-b460-a5732403a46d");
}
