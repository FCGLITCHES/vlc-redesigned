using System.Runtime.InteropServices;

namespace VlcRedesign.Services;

/// <summary>
/// Counts this process's kernel handles by object type (Event, Thread, Section, …) for leak hunting in test runs
/// (the "handles" script command). Reads the system handle table once, keeps this process's entries and asks each
/// handle's type, which is safe for every type (unlike its name, which can block on pipes).
/// </summary>
internal static class HandleCensus
{
    private const int SystemExtendedHandleInformation = 64, ObjectTypeInformation = 2;
    private const uint StatusInfoLengthMismatch = 0xC0000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleEntry
    {
        public IntPtr Object;
        public IntPtr ProcessId;
        public IntPtr Handle;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    [DllImport("ntdll.dll")] private static extern uint NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returned);
    [DllImport("ntdll.dll")] private static extern uint NtQueryObject(IntPtr handle, int infoClass, IntPtr info, int length, out int returned);

    public static SortedDictionary<string, int> Count()
    {
        var result = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int length = 1 << 20;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            while (true)
            {
                buffer = Marshal.AllocHGlobal(length);
                uint status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, length, out int needed);
                if (status == 0) break;
                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;
                if (status != StatusInfoLengthMismatch) return result;
                length = Math.Max(length * 2, needed + (1 << 16));
            }
            long count = Marshal.ReadIntPtr(buffer).ToInt64();
            IntPtr first = buffer + IntPtr.Size * 2;
            int size = Marshal.SizeOf<HandleEntry>();
            long self = Environment.ProcessId;
            var names = new Dictionary<ushort, string>();
            IntPtr typeInfo = Marshal.AllocHGlobal(4096);
            try
            {
                for (long i = 0; i < count; i++)
                {
                    var e = Marshal.PtrToStructure<HandleEntry>(first + (nint)(i * size));
                    if (e.ProcessId.ToInt64() != self) continue;
                    if (!names.TryGetValue(e.ObjectTypeIndex, out var name))
                    {
                        // OBJECT_TYPE_INFORMATION starts with the type name as a UNICODE_STRING.
                        name = NtQueryObject(e.Handle, ObjectTypeInformation, typeInfo, 4096, out _) == 0
                            ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(typeInfo + IntPtr.Size), Marshal.ReadInt16(typeInfo) / 2)
                            : "type " + e.ObjectTypeIndex;
                        names[e.ObjectTypeIndex] = name;
                    }
                    result[name] = result.GetValueOrDefault(name) + 1;
                }
            }
            finally { Marshal.FreeHGlobal(typeInfo); }
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        }
        return result;
    }
}
