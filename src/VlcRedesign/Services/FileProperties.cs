using System.IO;

namespace VlcRedesign.Services;

/// <summary>
/// What Windows' own property handlers know about a media file (length, tags, formats), by property name. One per
/// thread, and the thread is an STA. The Linux and macOS build has a class of the same name that reads the files itself.
/// </summary>
internal sealed class FileProperties
{
    private readonly dynamic _shell;
    private FileProperties(object shell) => _shell = shell;

    /// <summary>Null where the shell can't be asked.</summary>
    public static FileProperties? Open()
    {
        var type = Type.GetTypeFromProgID("Shell.Application");
        return type == null ? null : new FileProperties(Activator.CreateInstance(type)!);
    }

    /// <summary>Reads one property after another of a file; null for a file the shell doesn't find.</summary>
    public Func<string, object?>? Of(string path)
    {
        dynamic? folder = _shell.NameSpace(Path.GetDirectoryName(path));
        dynamic? item = folder?.ParseName(Path.GetFileName(path));
        if (item == null) return null;
        return key => (object?)item.ExtendedProperty(key);
    }
}
