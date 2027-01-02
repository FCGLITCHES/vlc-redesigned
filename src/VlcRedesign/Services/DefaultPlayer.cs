using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace VlcRedesign.Services;

/// <summary>
/// Which app opens videos, music and playlists. Windows lets no app make itself the default, so this tells Windows what the
/// player can open and then shows the page where it is chosen. The Linux and macOS build has a class of the same name.
/// </summary>
internal static class DefaultPlayer
{
    public const string AppName = "VLC Redesigned";
    /// <summary>One press makes the player the default, without the system asking.</summary>
    public static bool SetsItself => false;
    public const string How = "Windows wants you to confirm this. On the page that opens, pick a file type and choose VLC Redesigned.";
    /// <summary>Why it can't be done from here, or null.</summary>
    public static string? Blocked => null;

    private const string Prefix = "VLCRedesigned";
    private const string Classes = @"Software\Classes\", Own = @"Software\VLC Redesigned\Capabilities", Registered = @"Software\RegisteredApplications";

    private static IEnumerable<(string Ext, string Name)> Types =>
        MediaFormats.Video.Select(e => (e, "video")).Concat(MediaFormats.Audio.Select(e => (e, "audio"))).Concat(MediaFormats.Playlists.Select(e => (e, "playlist")));

    /// <summary>The types on the page in Windows' settings, where each is chosen on its own: only what people have. The rest is under "Open with".</summary>
    private static readonly string[] OnPage =
    [
        ".3gp", ".avi", ".flv", ".m2ts", ".m4v", ".mkv", ".mov", ".mp4", ".mpeg", ".mpg", ".ts", ".webm", ".wmv",
        ".aac", ".flac", ".m4a", ".mp3", ".ogg", ".opus", ".wav", ".wma", ".m3u", ".m3u8",
    ];

    /// <summary>The app that opens this kind of file now, and whether that is this one. An empty name: none yet.</summary>
    public static (string App, bool Ours) Opens(string ext)
    {
        // By its program: someone may have picked it by hand with "Open with".
        if (string.Equals(Path.GetFileName(Ask(ext, 2 /* ASSOCSTR_EXECUTABLE */)), Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase)) return (AppName, true);
        return (Ask(ext, 4 /* ASSOCSTR_FRIENDLYAPPNAME */) ?? "", false);
    }

    /// <summary>Opens the page of Windows' settings where the player is chosen.</summary>
    public static Task<bool> Choose(bool video)
    {
        Register();
        // Windows 11 opens the player's own page; Windows 10 doesn't know the last part and shows the general one.
        try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(AppName)) { UseShellExecute = true }); return Task.FromResult(true); }
        catch (System.ComponentModel.Win32Exception ex) { Diagnostics.Note("default apps page: " + ex.Message); return Task.FromResult(false); }
    }

    /// <summary>Tells Windows which files the player opens, for this user only. Changes nobody's default.</summary>
    public static void Register()
    {
        if (Environment.ProcessPath is not { } exe) return;
        Registry.CurrentUser.DeleteSubKeyTree(Own, false);
        using (var app = Registry.CurrentUser.CreateSubKey(Own))
        {
            app.SetValue("ApplicationName", AppName);
            app.SetValue("ApplicationDescription", "Plays films, music and streams");
            app.SetValue("ApplicationIcon", $"{exe},0");
            using var files = app.CreateSubKey("FileAssociations");
            foreach (var ext in OnPage) files.SetValue(ext, Prefix + ext);
        }
        foreach (var (ext, name) in Types)
        {
            using var type = Registry.CurrentUser.CreateSubKey(Classes + Prefix + ext);
            type.SetValue("", $"{ext[1..].ToUpperInvariant()} {name}");
            using (var info = type.CreateSubKey("Application")) { info.SetValue("ApplicationName", AppName); info.SetValue("ApplicationIcon", $"{exe},0"); }
            using (var icon = type.CreateSubKey("DefaultIcon")) icon.SetValue("", $"{exe},0");
            using (var open = type.CreateSubKey(@"shell\open")) open.SetValue("FriendlyAppName", AppName);
            using (var command = type.CreateSubKey(@"shell\open\command")) command.SetValue("", $"\"{exe}\" \"%1\"");
            using var with = Registry.CurrentUser.CreateSubKey($@"{Classes}{ext}\OpenWithProgids");
            with.SetValue(Prefix + ext, Array.Empty<byte>(), RegistryValueKind.None);
        }
        using (var list = Registry.CurrentUser.CreateSubKey(Registered)) list.SetValue(AppName, Own);
        Changed();
    }

    /// <summary>Takes back what <see cref="Register"/> wrote, when the player is uninstalled.</summary>
    public static void Unregister()
    {
        foreach (var (ext, _) in Types)
        {
            Registry.CurrentUser.DeleteSubKeyTree(Classes + Prefix + ext, false);
            using var with = Registry.CurrentUser.OpenSubKey($@"{Classes}{ext}\OpenWithProgids", true);
            with?.DeleteValue(Prefix + ext, false);
        }
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\VLC Redesigned", false);
        using (var list = Registry.CurrentUser.OpenSubKey(Registered, true)) list?.DeleteValue(AppName, false);
        Changed();
    }

    /// <summary>A portable copy that was moved: Windows would look for it where it was. Called at each start.</summary>
    public static void Keep()
    {
        try
        {
            using var command = Registry.CurrentUser.OpenSubKey($@"{Classes}{Prefix}.mp4\shell\open\command");
            if (command?.GetValue("") is not string line || line.Split('"') is not [_, var exe, ..] || File.Exists(exe)) return;
            Register();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Diagnostics.Note("file types: " + ex.Message); }
    }

    private static void Changed() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    private static string? Ask(string ext, int what)
    {
        uint size = 512;
        var text = new StringBuilder((int)size);
        // ASSOCF_INIT_IGNOREUNKNOWN: a type nobody opens has no answer, instead of the window that asks.
        return AssocQueryString(0x400, what, ext, null, text, ref size) == 0 && text.Length > 0 ? text.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(uint flags, int what, string assoc, string? extra, StringBuilder text, ref uint size);
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int what, uint flags, IntPtr a, IntPtr b);
}
