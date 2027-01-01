using System.Windows;
using System.Windows.Interop;

namespace VlcRedesign;

/// <summary>
/// Cancels a modal dialog when the user clicks anywhere else in the app. While a dialog is modal every other window of
/// the app is disabled, so such a click only reaches them as WM_SETCURSOR with HTERROR and the button in the high word.
/// Clicks in other apps leave it open: switching away to copy a link must not lose what was typed.
/// </summary>
public static class LightDismiss
{
    private const int WM_SETCURSOR = 0x0020, HTERROR = -2;

    public static void Attach(Window dialog, Action dismiss)
    {
        var hooked = new List<HwndSource>();
        bool pending = false;
        IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != WM_SETCURSOR || (short)(l.ToInt64() & 0xFFFF) != HTERROR) return IntPtr.Zero;
            int button = (int)((l.ToInt64() >> 16) & 0xFFFF);
            // Only the topmost dialog answers: one under a nested dialog is disabled itself.
            if (button is not (0x0201 or 0x0204 or 0x0207) || pending
                || new WindowInteropHelper(dialog).Handle is var own && (own == IntPtr.Zero || !IsWindowEnabled(own))) return IntPtr.Zero;
            pending = true;
            handled = true; // no beep or flash: the click is the answer
            dialog.Dispatcher.BeginInvoke(() =>
            {
                pending = false;
                if (dialog.IsVisible) dismiss();
            });
            return (IntPtr)1;
        }
        dialog.SourceInitialized += (_, _) =>
        {
            foreach (var other in Application.Current.Windows.OfType<Window>())
                if (other != dialog && other.IsVisible && PresentationSource.FromVisual(other) is HwndSource src)
                {
                    src.AddHook(Hook);
                    hooked.Add(src);
                }
        };
        dialog.Closed += (_, _) =>
        {
            foreach (var src in hooked) if (!src.IsDisposed) src.RemoveHook(Hook);
            hooked.Clear();
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);
}
