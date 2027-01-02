using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VlcRedesign.Services;

/// <summary>What the computer is, for the telemetry: many faults happen with one graphics card or driver only. Nothing that
/// belongs to this one computer alone, so no name, serial number or identifier.</summary>
public static partial class Device
{
    public static Dictionary<string, object> Describe()
    {
        var d = Common();
        if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) is string cpu) d["cpu"] = cpu.Trim();
        d["kind"] = Updater.Installed switch { Updater.Way.Setup => "installer", Updater.Way.Zip => "portable zip", _ => "other" };

        // Every card in use, the one with the main screen first.
        var cards = new List<(string Name, string Driver)>();
        var found = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref found, 0); i++)
        {
            bool main = (found.StateFlags & 4) != 0;
            var name = found.DeviceString.Trim();
            if (main)
            {
                var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(found.DeviceName, -1, ref mode))
                {
                    d["screen"] = $"{mode.dmPelsWidth}x{mode.dmPelsHeight}";
                    if (mode.dmDisplayFrequency > 1) d["hz"] = (int)mode.dmDisplayFrequency;
                }
            }
            if (name.Length == 0 || (found.StateFlags & 8) != 0 || cards.Any(c => c.Name == name)) continue; // 8: a mirror, not a card
            var key = found.DeviceKey.Replace(@"\Registry\Machine\", @"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase);
            cards.Insert(main ? 0 : cards.Count, (name, Registry.GetValue(key, "DriverVersion", null) as string ?? ""));
        }
        Cards(d, cards);
        d["scale"] = (int)Math.Round(GetDpiForSystem() / 96.0 * 100);
        return d;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE found, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE found);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
}
