using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace VlcRedesign.Services;

/// <summary>
/// The notification-area icon (Settings → Interface → "Show VLC in the system tray") and its track-change balloon,
/// through Shell_NotifyIcon on a hidden message window of its own.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP_TRAY = 0x8000 + 0x42;
    private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, NIN_BALLOONUSERCLICK = 0x0405;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    private const uint NIIF_USER = 4, NIIF_NOSOUND = 0x10, NIIF_LARGE_ICON = 0x20;
    private static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource _window;
    private readonly IntPtr _icon, _largeIcon;
    private bool _added, _disposed;
    private string _tip = "VLC Media Player";

    /// <summary>Left click on the icon (or on its balloon).</summary>
    public event Action? Clicked;

    /// <summary>Right click on the icon; the menu is the caller's.</summary>
    public event Action? MenuRequested;

    public TrayIcon()
    {
        _window = new HwndSource(new HwndSourceParameters("VlcRedesignTray") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(WndProc);
        var exe = Environment.ProcessPath ?? "";
        ExtractIconEx(exe, 0, out _largeIcon, out _icon, 1);
    }

    /// <summary>The message window; a menu shown from the tray must activate it so it closes on outside clicks.</summary>
    public IntPtr Handle => _window.Handle;

    public bool Visible
    {
        get => _added;
        set
        {
            if (_disposed || value == _added) return;
            if (value) Add();
            else Remove();
        }
    }

    public string ToolTip
    {
        get => _tip;
        set
        {
            _tip = value.Length > 127 ? value[..127] : value;
            if (!_added) return;
            var data = Data(NIF_TIP);
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
    }

    /// <summary>Shows a notification; the icon is added for it when it is not already shown.</summary>
    public void Notify(string title, string text)
    {
        if (_disposed) return;
        if (!_added) Add();
        var data = Data(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NIIF_NOSOUND | (_largeIcon != IntPtr.Zero ? NIIF_USER | NIIF_LARGE_ICON : 0);
        data.hBalloonIcon = _largeIcon;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void Add()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        data.uTimeoutOrVersion = 4; // NOTIFYICON_VERSION_4
        if (_added) Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    private void Remove()
    {
        var data = Data(0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = false;
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _window.Handle, uID = 1, uFlags = flags,
        uCallbackMessage = WM_APP_TRAY, hIcon = _icon, szTip = _tip, szInfo = "", szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APP_TRAY)
        {
            // Version 4: the event is in the low word of lParam.
            switch ((int)(lParam.ToInt64() & 0xFFFF))
            {
                case WM_LBUTTONUP: case NIN_BALLOONUSERCLICK: Clicked?.Invoke(); break;
                case WM_RBUTTONUP: MenuRequested?.Invoke(); break;
            }
            handled = true;
        }
        else if (msg == TaskbarCreated && _added)
        {
            // Explorer restarted: the icon has to be added again.
            _added = false;
            Add();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_added) Remove();
        _disposed = true;
        _window.Dispose();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        if (_largeIcon != IntPtr.Zero) DestroyIcon(_largeIcon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);
}
