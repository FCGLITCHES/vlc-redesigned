using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VlcRedesign.Services;

/// <summary>
/// Explorer's own thumbnails (IShellItemImageFactory), extracted on background STA threads and cached, so the
/// library shows the same frames Windows does without decoding video itself.
/// </summary>
public static class ShellThumbnails
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<(string Key, string Path, int Size, Action<ImageSource?> Done, Dispatcher Ui)> Requests = new();
    private static int _started;

    private static string Key(string path, int size) => size + "|" + path;

    /// <summary>Calls <paramref name="done"/> on the calling thread with the thumbnail, or null if Windows has none.</summary>
    public static void Request(string path, int size, Action<ImageSource?> done)
    {
        var key = Key(path, size);
        if (Cache.TryGetValue(key, out var hit))
        {
            done(hit);
            return;
        }
        if (!File.Exists(path)) return;
        Requests.Add((key, path, size, done, Dispatcher.CurrentDispatcher));
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            for (int i = 0; i < 2; i++)
            {
                var t = new Thread(Work) { IsBackground = true, Name = "Thumbnails", Priority = ThreadPriority.BelowNormal };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        }
    }

    /// <summary>Forgets cached thumbnails (library "Resync").</summary>
    public static void Clear() => Cache.Clear();

    private static void Work()
    {
        foreach (var r in Requests.GetConsumingEnumerable())
        {
            if (!Cache.TryGetValue(r.Key, out var img))
            {
                img = Load(r.Path, r.Size);
                Cache[r.Key] = img;
            }
            var image = img;
            r.Ui.BeginInvoke(() => r.Done(image), DispatcherPriority.Background);
        }
    }

    private static ImageSource? Load(string path, int size)
    {
        IntPtr hbm = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
            try
            {
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hbm) != 0
                    || hbm == IntPtr.Zero)
                    return null;
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
            var src = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            // Copy into a plain frozen bitmap so it can cross to the UI thread.
            var copy = new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0);
            var pixels = new byte[copy.PixelWidth * copy.PixelHeight * 4];
            copy.CopyPixels(pixels, copy.PixelWidth * 4, 0);
            var bmp = BitmapSource.Create(copy.PixelWidth, copy.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, copy.PixelWidth * 4);
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or FileNotFoundException or UnauthorizedAccessException
                                       or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (hbm != IntPtr.Zero) DeleteObject(hbm);
        }
    }

    private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
