using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VlcRedesign.Services;

namespace VlcRedesign;

public partial class MainWindow
{
    private Window? _videoOverlay;
    private IntPtr _nativeVideo;
    private bool _nativeActive, _nativeSyncQueued, _nativeClosing, _nativeActivate;
    private Rect _nativeBounds = Rect.Empty;
    private Brush? _rootBackground, _videoBackground;
    private Grid? _nativeBacking;
    private int _nativeChanges;
    private Rect _nativeMiniHole = Rect.Empty;
    private Geometry? _nativeFullClip, _nativeCardClip;

    // A change of look settles (a slider drag, a few clicks) before the picture moves to the route it now needs.
    private readonly DispatcherTimer _routeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    /// <summary>
    /// Pictures are drawn by libVLC straight on the GPU. Aspect, crop and zoom it places itself
    /// (told here); rotation, flip, sharpen, deband and grain exist only in the app's converter, so while any of them
    /// is on the picture goes through that instead and returns to the GPU route when they are off again. libVLC 3's own
    /// transform filter was measured as the alternative and rejected: it runs on one CPU core after a copy back from the
    /// GPU (4K60 turned 90 degrees showed 12 frames a second, flipped 25) and squeezes a sideways picture back into the
    /// original frame (2026-12-07).
    /// </summary>
    private void SyncVideoRoute()
    {
        _player.SetNativeTurn(Video.Rotation, Video.FlipHorizontal, Video.FlipVertical);
        _player.SetNativeView(Video.AspectRatio, Video.CropRatio, Video.Zoom * VisualTreeHelper.GetDpi(this).DpiScaleX);
        if (_player.Current == null) return;
        _routeTimer.Stop();
        _routeTimer.Start();
    }

    private void OnRouteTimer(object? sender, EventArgs e)
    {
        // Switching route moves the interface between two windows: not under a pressed mouse (a slider being dragged),
        // not while the item is still opening, and not in the middle of reverse play.
        if (Mouse.Captured != null || Reversing || Restoring) return;
        if (_player.RefreshRoute()) _routeTimer.Stop();
    }

    // The picture stays on screen while it moves between routes (1 to 1.5 s of black before, 2026-12-07).
    private readonly DispatcherTimer _holdTimer = new() { Interval = TimeSpan.FromMilliseconds(15) };
    private long _holdStarted, _holdShown;

    private FrameworkElement? _holdMirror;
    private bool _nativeShowDeferred;

    // Runs the action once WPF has rendered this many frames (CompositionTarget.Rendering comes before each one).
    private static void AfterFrames(int frames, Action action)
    {
        int seen = 0;
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            if (++seen <= frames) return;
            CompositionTarget.Rendering -= tick;
            action();
        };
        CompositionTarget.Rendering += tick;
    }

    private void EndHoldMirror()
    {
        FinishCallbackMove();
        if (_holdMirror?.Parent is Panel panel) panel.Children.Remove(_holdMirror);
        _holdMirror = null;
        if (_nativeShowDeferred) { _nativeShowDeferred = false; QueueNativeBounds(); }
    }

    private void HoldVideoPicture(bool toNative)
    {
        long t0 = Environment.TickCount64;
        ImageSource? still = _nativeActive ? CaptureNativeVideo() : null;
        // VLC_REDESIGN_HOLD_TEST=1: a grey stand-in when the capture comes back black (a screen that is off), so test
        // runs still take the held path.
        if (_nativeActive && still == null && Environment.GetEnvironmentVariable("VLC_REDESIGN_HOLD_TEST") == "1")
        {
            var grey = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Gray8, null, new byte[] { 128, 128, 128, 128 }, 2);
            grey.Freeze();
            still = grey;
        }
        Video.HoldPicture(still);
        Diagnostics.Note($"picture hold: {(_nativeActive ? still != null ? $"GPU window captured {still.Width}x{still.Height}" : "GPU window capture failed" : "converter frame kept")} in {Environment.TickCount64 - t0} ms, to {(toNative ? "native" : "callback")}");
        _holdStarted = Environment.TickCount64;
        _holdShown = 0;
        _holdTimer.Start();
    }

    // The converter ends a hold itself with its first frame; the GPU route's first picture is watched for here, and
    // the hold goes one refresh after it, once the window has composed it.
    private void OnHoldTick(object? sender, EventArgs e)
    {
        long now = Environment.TickCount64;
        bool done = !Video.Holding || now - _holdStarted > 4000
            || _player.State is PlaybackState.Idle or PlaybackState.Ended or PlaybackState.Error;
        if (!done && _player.NativePictureShown)
        {
            if (_holdShown == 0) _holdShown = now;
            else if (now - _holdShown >= 30) done = true;
        }
        if (!done) return;
        _holdTimer.Stop();
        if (Video.Holding) Diagnostics.Note($"picture hold ends after {now - _holdStarted} ms ({(_player.NativePictureShown ? "GPU picture shown" : "timeout or stop")})");
        Video.ReleaseHold();
        EndHoldMirror();
    }

    // The GPU route's window as it looks now, through DWM (PW_RENDERFULLCONTENT reads Direct3D content); null if it
    // cannot be read or comes back black.
    private BitmapSource? CaptureNativeVideo()
    {
        if (_nativeVideo == IntPtr.Zero || !IsWindowVisible(_nativeVideo) || !GetWindowRect(_nativeVideo, out var r)) return null;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return null;
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, w, h);
        ReleaseDC(IntPtr.Zero, screen);
        if (dc == IntPtr.Zero || bmp == IntPtr.Zero) { if (dc != IntPtr.Zero) DeleteDC(dc); if (bmp != IntPtr.Zero) DeleteObject(bmp); return null; }
        IntPtr old = SelectObject(dc, bmp);
        try
        {
            if (SystemFeatures.GraphicsCard)
            {
                if (!PrintWindow(_nativeVideo, dc, 2)) return null;
            }
            else
            {
                // Drawn with GDI: it is in the window itself, where DWM has nothing separate to give.
                IntPtr from = GetDC(_nativeVideo);
                bool copied = from != IntPtr.Zero && BitBlt(dc, 0, 0, w, h, from, 0, 0, 0x00CC0020);
                if (from != IntPtr.Zero) ReleaseDC(_nativeVideo, from);
                if (!copied) return null;
            }
            SelectObject(dc, old);
            old = IntPtr.Zero;
            var image = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            // A black capture (the output not composed yet) would only show what the swap shows anyway.
            var probe = new byte[4 * 64];
            bool any = false;
            for (int y = 1; y < 8 && !any; y++)
            {
                var src = new CroppedBitmap(image, new Int32Rect(0, h * y / 8, Math.Min(64, w), 1));
                src.CopyPixels(probe, 4 * 64, 0);
                for (int i = 0; i < Math.Min(64, w) * 4 && !any; i++) any = (i & 3) != 3 && probe[i] > 8;
            }
            if (!any)
            {
                // Letterboxed pictures are black at the left edge: look down the middle too.
                var src = new CroppedBitmap(image, new Int32Rect(w / 2, 0, 1, Math.Min(64, h)));
                src.CopyPixels(probe, 4, 0);
                for (int i = 0; i < Math.Min(64, h) * 4 && !any; i++) any = (i & 3) != 3 && probe[i] > 8;
            }
            if (!any) return null;
            // GDI leaves the alpha at zero where it painted.
            var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            opaque.Freeze();
            return opaque;
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(dc, old);
            DeleteDC(dc);
            DeleteObject(bmp);
        }
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags); // GDI helpers: MainWindow.Test.cs

    private void InitNativeVideo()
    {
        _player.ConfigureVideoOutput = ConfigureNativeVideo;
        _player.NativeVideoWindow = NativeVideoWindow;
        _player.CallbackRequired = () =>
        {
            var v = _settings.Video;
            // Without a graphics card the output is our own and turns the picture itself.
            return (v.Rotation != 0 || v.Flip != 0) && SystemFeatures.GraphicsCard || v.Sharpen > 0 || v.Banding > 0 || v.FilmGrain > 0;
        };
        _routeTimer.Tick += OnRouteTimer;
        _player.RouteChanging = HoldVideoPicture;
        _holdTimer.Tick += OnHoldTick;
        LocationChanged += (_, _) => QueueNativeBounds();
        SizeChanged += (_, _) => QueueNativeBounds();
        StateChanged += (_, _) => QueueNativeBounds();
        IsVisibleChanged += (_, _) => QueueNativeBounds();
        DependencyPropertyDescriptor.FromProperty(TopmostProperty, typeof(Window)).AddValueChanged(this, (_, _) => QueueNativeBounds());
        IsEnabledChanged += (_, _) => { if (_videoOverlay != null) _videoOverlay.IsEnabled = IsEnabled; };
        Root.LayoutUpdated += (_, _) => { if (_nativeActive) QueueNativeBounds(); };
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(NativeVideoHook);
    }

    // The child window libVLC draws into, made on first use; zero when there cannot be one.
    private IntPtr NativeVideoWindow()
    {
        if (_nativeClosing || Environment.GetEnvironmentVariable("VLC_REDESIGN_NATIVE_FAIL") == "1") return IntPtr.Zero;
        if (_nativeVideo != IntPtr.Zero) return _nativeVideo;
        // A file opened as the app starts gets here before the window has been shown: the handle is made now, so
        // libVLC starts its output while the window is laid out and painted.
        IntPtr owner;
        try { owner = new WindowInteropHelper(this).EnsureHandle(); }
        catch (InvalidOperationException) { return IntPtr.Zero; }
        if (owner == IntPtr.Zero) return IntPtr.Zero;
        // Painted with the stock black brush, so any area libVLC leaves (letterbox, startup, resize) is true black.
        // A "static" SS_BLACKRECT was used before, but that paints COLOR_WINDOWFRAME, which is grey on Windows 11.
        // Hidden until it has been placed over the picture area.
        _nativeVideo = CreateWindowEx(0, NativeVideoClass(), "VLC native video", 0x40000000 | 0x04000000,
            0, 0, 1, 1, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_nativeVideo == IntPtr.Zero) Diagnostics.Note("native window creation failed: " + Marshal.GetLastWin32Error());
        return _nativeVideo;
    }

    // UI thread. The old output may still be stopping: it draws into a window that is hidden here, or into a surface
    // that was cleared when the open began.
    private IntPtr ConfigureNativeVideo(bool native, int width, int height)
    {
        if (_nativeClosing) return IntPtr.Zero;
        if (native && NativeVideoWindow() == IntPtr.Zero) native = false;
        if (_nativeActive != native)
        {
            _nativeChanges++;
            // Keyboard focus follows the interface between the two windows only when this app has it.
            bool active = IsActive || _videoOverlay?.IsActive == true;
            if (native)
            {
                _rootBackground = Root.Background;
                _videoBackground = Video.Background;
                _nativeBacking = new Grid { Background = _rootBackground };
                // A held picture is drawn in this window too, where the interface was, and the GPU window (black until
                // libVLC draws) is shown only once the interface window above it has drawn the held picture.
                if (Video.Holding && Video.ActualWidth > 0 && Video.ActualHeight > 0)
                {
                    var at = Video.TranslatePoint(new Point(), Root);
                    _holdMirror = new System.Windows.Shapes.Rectangle
                    {
                        Width = Video.ActualWidth, Height = Video.ActualHeight, IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(at.X, at.Y, 0, 0),
                        Fill = new VisualBrush(Video)
                        {
                            Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute,
                            Viewbox = new Rect(0, 0, Video.ActualWidth, Video.ActualHeight),
                        },
                    };
                    _nativeBacking.Children.Add(_holdMirror);
                    _nativeShowDeferred = true;
                    AfterFrames(4, () => { _nativeShowDeferred = false; QueueNativeBounds(); });
                }
                Content = null;
                Root.Background = Brushes.Transparent;
                // A minimally nonzero alpha keeps Windows' layered-window hit testing on the video surface.
                // Pixel-perfect native colour and transform parity is qualified separately in Step 15.
                Video.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                _videoOverlay ??= CreateVideoOverlay();
                _videoOverlay.Content = Root;
                Content = _nativeBacking;
                _nativeBacking.UpdateLayout();
                _nativeActive = true;
                AlignNativeVideo();
                // Before the window itself is on screen (a file opened as the app starts) the overlay waits for it:
                // AlignNativeVideo shows it once there is a place to put it.
                if (IsVisible && WindowState != WindowState.Minimized)
                {
                    _videoOverlay.Show();
                    if (active) _videoOverlay.Activate();
                }
                else _nativeActivate = true;
            }
            else if (Video.Holding && _nativeBacking != null && _videoOverlay != null && IsVisible && WindowState != WindowState.Minimized)
            {
                // A held picture: the interface stays in its window over the GPU window (which keeps showing its
                // last picture) until the converter's first frame. Meanwhile this window draws a copy of the interface,
                // so that when the two windows go, what is under them already looks the same (see FinishCallbackMove).
                if (!_callbackMoveDeferred)
                {
                    _callbackMoveDeferred = true;
                    _rootMirror = new System.Windows.Shapes.Rectangle
                    {
                        Width = Root.ActualWidth, Height = Root.ActualHeight, IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                        Fill = new VisualBrush(Root)
                        {
                            Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute,
                            Viewbox = new Rect(0, 0, Root.ActualWidth, Root.ActualHeight),
                        },
                    };
                    _nativeBacking.Children.Add(_rootMirror);
                }
            }
            else MoveToCallbackLayout(active);
        }
        else if (native && _callbackMoveDeferred)
        {
            // Back to the GPU route before the move happened: the interface is still where it belongs.
            _callbackMoveDeferred = false;
            if (_rootMirror?.Parent is Panel mirrorParent) mirrorParent.Children.Remove(_rootMirror);
            _rootMirror = null;
        }
        Video.SetNativeSize(native ? width : 0, native ? height : 0);
        QueueNativeBounds();
        Diagnostics.Note($"VIDEO_ROUTE {(native ? "native" : "callback")} {width}x{height} hwnd={_nativeVideo} changes={_nativeChanges}");
        return native ? _nativeVideo : IntPtr.Zero;
    }

    private bool _callbackMoveDeferred;
    private FrameworkElement? _rootMirror;

    // The interface back into this window, the GPU window and the interface window hidden.
    private void MoveToCallbackLayout(bool active)
    {
        _callbackMoveDeferred = false;
        _rootMirror = null; // goes with the backing
        ShowWindow(_nativeVideo, 0);
        _videoOverlay!.Hide();
        _videoOverlay.Content = null;
        RestoreNativeMiniClip();
        Content = Root;
        Root.Background = _rootBackground;
        Video.Background = _videoBackground!;
        _nativeActive = false;
        _nativeActivate = false;
        _nativeBounds = Rect.Empty;
        if (active) Activate();
    }

    // After the held picture: the copy of the interface in this window has had frames to draw, so the move shows no gap.
    private void FinishCallbackMove()
    {
        if (!_callbackMoveDeferred) return;
        AfterFrames(3, () =>
        {
            if (!_callbackMoveDeferred || _player.NativeOutput) return;
            MoveToCallbackLayout(IsActive || _videoOverlay?.IsActive == true);
            Diagnostics.Note("VIDEO_ROUTE callback layout (after hold)");
        });
    }

    private Window CreateVideoOverlay()
    {
        var overlay = new Window
        {
            Title = Title, Icon = Icon, Owner = this, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, ShowActivated = false, AllowDrop = true,
            UseLayoutRounding = true, FontFamily = FontFamily,
        };
        overlay.PreviewKeyDown += OnPreviewKeyDown;
        overlay.PreviewMouseDown += PanelClickAway;
        overlay.DragOver += OnDragOver;
        overlay.Drop += OnDrop;
        overlay.MouseMove += (_, _) => { if (ChromeAutoHides && !_uiHidden) ShowFullscreenChrome(); };
        TopBar.MouseLeftButtonDown += (_, e) =>
        {
            if (!_nativeActive || e.Handled) return;
            var node = e.OriginalSource as DependencyObject;
            while (node != null && node != TopBar)
            {
                if (node is System.Windows.Controls.Primitives.ButtonBase) return;
                node = VisualTreeHelper.GetParent(node);
            }
            e.Handled = true;
            if (e.ClickCount == 2) ToggleMaximize();
            else SendMessage(new WindowInteropHelper(this).Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)2, IntPtr.Zero);
        };
        overlay.SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(overlay).Handle)?.AddHook(OverlayVideoHook);
        overlay.Closing += (_, e) => { if (!_nativeClosing) { e.Cancel = true; Close(); } };
        return overlay;
    }

    private void QueueNativeBounds()
    {
        if (!_nativeActive || _nativeSyncQueued || _nativeClosing) return;
        _nativeSyncQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            _nativeSyncQueued = false;
            if (_nativeActive && !_nativeClosing) AlignNativeVideo();
        }));
    }

    private void AlignNativeVideo()
    {
        if (_videoOverlay == null || _nativeBacking == null) return;
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            _videoOverlay.Hide();
            ShowWindow(_nativeVideo, 0);
            return;
        }
        var origin = _nativeBacking.PointToScreen(new Point());
        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var logical = dpi.Transform(origin);
        if (_videoOverlay.Left != logical.X) _videoOverlay.Left = logical.X;
        if (_videoOverlay.Top != logical.Y) _videoOverlay.Top = logical.Y;
        if (_videoOverlay.Width != _nativeBacking.ActualWidth) _videoOverlay.Width = _nativeBacking.ActualWidth;
        if (_videoOverlay.Height != _nativeBacking.ActualHeight) _videoOverlay.Height = _nativeBacking.ActualHeight;
        if (_videoOverlay.Topmost != Topmost) _videoOverlay.Topmost = Topmost;
        if (_videoOverlay.Title != Title) _videoOverlay.Title = Title;
        if (!_videoOverlay.IsVisible)
        {
            _videoOverlay.Show();
            // The interface was moved before the window was on screen: it takes the keyboard now, if the app has it.
            if (_nativeActivate && IsActive) _videoOverlay.Activate();
            _nativeActivate = false;
        }
        if (!Video.IsVisible || Video.ActualWidth <= 0 || Video.ActualHeight <= 0) { ShowWindow(_nativeVideo, 0); return; }
        var a = Video.PointToScreen(new Point());
        var b = Video.PointToScreen(new Point(Video.ActualWidth, Video.ActualHeight));
        var bounds = new Rect(Math.Round(a.X - origin.X), Math.Round(a.Y - origin.Y),
            Math.Max(1, Math.Round(b.X - a.X)), Math.Max(1, Math.Round(b.Y - a.Y)));
        if (MiniVideo && _nativeMiniHole != bounds)
        {
            if (_nativeMiniHole.IsEmpty) { _nativeFullClip = _libFull.Clip; _nativeCardClip = _miniCard.Clip; }
            void Cut(FrameworkElement backdrop, Geometry? original)
            {
                var local = backdrop.PointFromScreen(a);
                var outer = original ?? new RectangleGeometry(new Rect(0, 0, backdrop.ActualWidth, backdrop.ActualHeight));
                var hole = new RectangleGeometry(new Rect(local.X, local.Y, Video.ActualWidth, Video.ActualHeight), Video.CornerRadius, Video.CornerRadius);
                var clip = new CombinedGeometry(GeometryCombineMode.Exclude, outer, hole);
                clip.Freeze();
                backdrop.Clip = clip;
            }
            Cut(_libFull, _nativeFullClip);
            Cut(_miniCard, _nativeCardClip);
            _nativeMiniHole = bounds;
        }
        else if (!MiniVideo) RestoreNativeMiniClip();
        if (bounds != _nativeBounds)
        {
            MoveWindow(_nativeVideo, (int)bounds.X, (int)bounds.Y, (int)bounds.Width, (int)bounds.Height, true);
            int radius = (int)Math.Round(Video.CornerRadius / Math.Max(0.01, dpi.M11) * 2);
            var region = CreateRoundRectRgn(0, 0, (int)bounds.Width + 1, (int)bounds.Height + 1, radius, radius);
            if (region != IntPtr.Zero && SetWindowRgn(_nativeVideo, region, true) == 0) DeleteObject(region);
            _nativeBounds = bounds;
            Diagnostics.Note($"NATIVE_BOUNDS {bounds} radius={radius}");
        }
        // Runs on every layout pass while native video is up; only cross into user32 when it is actually hidden.
        if (!IsWindowVisible(_nativeVideo) && !_nativeShowDeferred) ShowWindow(_nativeVideo, 5);
    }

    private IntPtr NativeVideoHook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg is 0x02E0 or 0x007E) // DPI / display change
        {
            QueueNativeBounds();
            Dispatcher.BeginInvoke(SyncVideoRoute);
        }
        return IntPtr.Zero;
    }

    // Resize and caption drag apply to the taskbar window, never to the overlay.
    private IntPtr OverlayVideoHook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == Native.WM_NCHITTEST && !_fullscreen && !_pip)
        {
            var result = SendMessage(new WindowInteropHelper(this).Handle, msg, w, l);
            int hit = result.ToInt32();
            if (hit is >= 10 and <= 17) { handled = true; return result; }
        }
        if (msg == Native.WM_NCLBUTTONDOWN)
        {
            handled = true;
            SendMessage(new WindowInteropHelper(this).Handle, msg, w, l);
        }
        return IntPtr.Zero;
    }

    private void DisposeNativeVideo()
    {
        _nativeClosing = true;
        if (_videoOverlay != null) { _videoOverlay.Content = null; _videoOverlay.Close(); }
        if (_nativeVideo != IntPtr.Zero) DestroyWindow(_nativeVideo);
        _nativeVideo = IntPtr.Zero;
    }

    private void RestoreNativeMiniClip()
    {
        if (_nativeMiniHole.IsEmpty) return;
        _libFull.Clip = _nativeFullClip;
        _miniCard.Clip = _nativeCardClip;
        _nativeMiniHole = Rect.Empty;
    }

    private void CheckNativeWindow()
    {
        if (_nativeActive != _player.NativeOutput && !_callbackMoveDeferred) throw new InvalidOperationException("renderer/window route mismatch");
        if (!_nativeActive)
        {
            if (_videoOverlay?.IsVisible == true || _nativeVideo != IntPtr.Zero && IsWindowVisible(_nativeVideo))
                throw new InvalidOperationException("native window survived callback handover");
        }
        else
        {
            if (_videoOverlay?.Owner != this || _videoOverlay.ShowInTaskbar) throw new InvalidOperationException("overlay ownership/taskbar mismatch");
            bool visible = IsVisible && WindowState != WindowState.Minimized && Video.IsVisible;
            // The GPU window waits while the interface window draws a held picture over it (_nativeShowDeferred).
            if (_videoOverlay.IsVisible != (IsVisible && WindowState != WindowState.Minimized) || IsWindowVisible(_nativeVideo) != (visible && !_nativeShowDeferred))
                throw new InvalidOperationException("native minimise/visibility mismatch");
            if (_videoOverlay.Topmost != Topmost) throw new InvalidOperationException("native topmost mismatch");
            if (visible)
            {
                if (!GetWindowRect(_nativeVideo, out var rect)) throw new InvalidOperationException("native window missing");
                var a = Video.PointToScreen(new Point());
                var b = Video.PointToScreen(new Point(Video.ActualWidth, Video.ActualHeight));
                if (Math.Abs(rect.Left - a.X) > 2 || Math.Abs(rect.Top - a.Y) > 2 || Math.Abs(rect.Right - b.X) > 2 || Math.Abs(rect.Bottom - b.Y) > 2)
                    throw new InvalidOperationException($"native physical bounds mismatch: {rect.Left},{rect.Top},{rect.Right},{rect.Bottom} versus {a},{b}");
            }
        }
        Diagnostics.Note("ASSERT PASS native window ownership, visibility and physical bounds");
    }

    private static string? _nativeVideoClass;

    private static string NativeVideoClass()
    {
        if (_nativeVideoClass != null) return _nativeVideoClass;
        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            // DefWindowProcW itself is the window procedure: no managed callback for libVLC's thread to reach.
            lpfnWndProc = GetProcAddress(GetModuleHandle("user32.dll"), "DefWindowProcW"),
            hInstance = GetModuleHandle(null),
            hbrBackground = GetStockObject(4), // BLACK_BRUSH
            lpszClassName = "VlcRedesignNativeVideo",
        };
        if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410) // ERROR_CLASS_ALREADY_EXISTS
        {
            Diagnostics.Note("native window class registration failed: " + Marshal.GetLastWin32Error());
            return _nativeVideoClass = "static";
        }
        return _nativeVideoClass = wc.lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WndClassEx wc);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint ex, string cls, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
}
