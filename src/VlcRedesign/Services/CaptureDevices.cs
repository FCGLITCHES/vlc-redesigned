using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace VlcRedesign.Services;

/// <summary>
/// DirectShow capture devices by friendly name — the names libVLC's dshow module expects in :dshow-vdev / :dshow-adev.
/// </summary>
public static class CaptureDevices
{
    private static readonly Guid SystemDeviceEnum = new("62BE5D10-60EB-11d0-BD3B-00A0C911CE86");
    private static readonly Guid VideoInputCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");
    private static readonly Guid AudioInputCategory = new("33D9A762-90C8-11d0-BD43-00A0C911CE86");

    public static IReadOnlyList<string> Video() => Enumerate(VideoInputCategory);

    public static IReadOnlyList<string> Audio() => Enumerate(AudioInputCategory);

    private static List<string> Enumerate(Guid category)
    {
        var names = new List<string>();
        try
        {
            var type = Type.GetTypeFromCLSID(SystemDeviceEnum);
            if (type == null || Activator.CreateInstance(type) is not ICreateDevEnum devEnum) return names;
            // S_FALSE with a null enumerator means the category is empty.
            if (devEnum.CreateClassEnumerator(ref category, out var monikers, 0) != 0 || monikers == null) return names;
            var one = new IMoniker[1];
            var bagId = typeof(IPropertyBag).GUID;
            while (monikers.Next(1, one, IntPtr.Zero) == 0)
            {
                try
                {
                    one[0].BindToStorage(null!, null, ref bagId, out var bagObject);
                    if (bagObject is IPropertyBag bag)
                    {
                        object? value = null;
                        if (bag.Read("FriendlyName", ref value, IntPtr.Zero) == 0 && value is string name && name.Length > 0)
                            names.Add(name);
                        Marshal.ReleaseComObject(bag);
                    }
                }
                catch (COMException) { }
                finally { Marshal.ReleaseComObject(one[0]); }
            }
            Marshal.ReleaseComObject(monikers);
            Marshal.ReleaseComObject(devEnum);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { }
        return names;
    }

    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator(ref Guid category, out IEnumMoniker? enumerator, int flags);
    }

    [ComImport, Guid("55272A00-42CB-11CE-8135-00AA004BB851"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object? value, IntPtr errorLog);

        [PreserveSig]
        int Write([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object value);
    }
}
