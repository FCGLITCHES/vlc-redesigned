using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// "Record an area": every screen dims and the pointer drags out a rectangle on one of them, like Snipping Tool. The
/// area keeps to the screen the drag started on. Esc or a right-click cancels.
/// </summary>
public sealed class AreaPicker
{
    private const int Minimum = 32;
    private const uint SWP_NOACTIVATE = 0x10;
    private static readonly Brush Dim = Kit.Frozen("#8C000000"), Hole = Kit.Frozen("#01000000");

    private sealed class Sheet
    {
        public required ScreenInfo Screen;
        public required Window Window;
        public required Canvas Canvas;
        public required Path Shade;
        public required Rectangle Edge;
        public required Border Size;
        public required Border Hint;
    }

    private readonly List<Sheet> _sheets = [];
    private readonly TaskCompletionSource<Int32Rect?> _done = new();
    private readonly Brush _accent;
    private Sheet? _dragging;
    private Point _from;

    /// <summary>The picker that is open (tests).</summary>
    internal static AreaPicker? Current { get; private set; }

    private AreaPicker(Brush accent) => _accent = accent;

    /// <summary>Lets the user drag out an area; its rectangle in physical pixels, or null when cancelled.</summary>
    public static Task<Int32Rect?> Pick()
    {
        Current?.Finish(null);
        var picker = new AreaPicker(Kit.Accent);
        Current = picker;
        foreach (var screen in ScreenCapture.Screens()) picker.Open(screen);
        // Keyboard focus for Esc: the sheet under the pointer.
        GetCursorPos(out var p);
        (picker._sheets.FirstOrDefault(s => Contains(s.Screen.Bounds, p.X, p.Y)) ?? picker._sheets.FirstOrDefault())?.Window.Activate();
        return picker._done.Task;
    }

    private void Open(ScreenInfo screen)
    {
        var canvas = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Cross, ClipToBounds = true };
        var shade = new Path { Fill = Dim, IsHitTestVisible = false };
        var edge = new Rectangle { Stroke = _accent, StrokeThickness = 2, Fill = Hole, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var size = new Border
        {
            Background = Kit.Frozen("#E6141414"), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 4, 8, 4),
            Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Child = new TextBlock { FontFamily = Kit.Inter, FontSize = 12.5, Foreground = Kit.Frozen("#E6E6E6") },
        };
        var hint = new Border
        {
            Background = Kit.Frozen("#F0141414"), CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 10, 18, 10),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                FontFamily = Kit.Inter, FontSize = 14, Foreground = Kit.Frozen("#E6E6E6"),
                Inlines =
                {
                    new System.Windows.Documents.Run("Drag across the area to record") { FontWeight = FontWeights.SemiBold },
                    new System.Windows.Documents.Run("   Esc cancels") { Foreground = Kit.Fg3 },
                },
            },
        };
        canvas.Children.Add(shade);
        canvas.Children.Add(edge);
        canvas.Children.Add(size);
        canvas.Children.Add(hint);
        var window = new Window
        {
            Title = "Choose the area to record", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
            Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, Content = canvas,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, Width = 100, Height = 100,
        };
        var sheet = new Sheet { Screen = screen, Window = window, Canvas = canvas, Shade = shade, Edge = edge, Size = size, Hint = hint };
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            // Twice: the first move may cross into a screen of another DPI, which resizes the window on the way.
            for (int i = 0; i < 2; i++)
                SetWindowPos(hwnd, -1, screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height, SWP_NOACTIVATE);
        };
        canvas.SizeChanged += (_, _) =>
        {
            Shade(sheet, null);
            hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(hint, (canvas.ActualWidth - hint.DesiredSize.Width) / 2);
            Canvas.SetTop(hint, 28);
        };
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            _dragging = sheet;
            _from = Clamp(sheet, e.GetPosition(canvas));
            canvas.CaptureMouse();
            hint.Visibility = Visibility.Collapsed;
            Draw(sheet, _from);
        };
        canvas.MouseMove += (_, e) =>
        {
            if (_dragging == sheet) Draw(sheet, Clamp(sheet, e.GetPosition(canvas)));
        };
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (_dragging != sheet) return;
            canvas.ReleaseMouseCapture();
            Release(sheet, Clamp(sheet, e.GetPosition(canvas)));
        };
        canvas.MouseRightButtonUp += (_, _) => Finish(null);
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Finish(null);
        };
        window.Deactivated += (_, _) =>
        {
            // Another app came forward (Alt+Tab): give up rather than leave the screens dimmed.
            if (!_done.Task.IsCompleted && !_sheets.Any(s => s.Window.IsActive))
                window.Dispatcher.BeginInvoke(() => { if (!_sheets.Any(s => s.Window.IsActive)) Finish(null); },
                    System.Windows.Threading.DispatcherPriority.Background);
        };
        window.Show();
        _sheets.Add(sheet);
    }

    private static Point Clamp(Sheet s, Point p) =>
        new(Math.Clamp(p.X, 0, s.Canvas.ActualWidth), Math.Clamp(p.Y, 0, s.Canvas.ActualHeight));

    private void Draw(Sheet s, Point to)
    {
        var r = new Rect(_from, to);
        Shade(s, r);
        Canvas.SetLeft(s.Edge, r.X - 1);
        Canvas.SetTop(s.Edge, r.Y - 1);
        s.Edge.Width = r.Width + 2;
        s.Edge.Height = r.Height + 2;
        s.Edge.Visibility = Visibility.Visible;
        var px = ToScreen(s, r);
        ((TextBlock)s.Size.Child).Text = $"{px.Width} × {px.Height}";
        s.Size.Visibility = r.Width > 0 || r.Height > 0 ? Visibility.Visible : Visibility.Collapsed;
        s.Size.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double below = r.Bottom + 8 + s.Size.DesiredSize.Height <= s.Canvas.ActualHeight ? r.Bottom + 8 : r.Y - 8 - s.Size.DesiredSize.Height;
        Canvas.SetLeft(s.Size, Math.Clamp(r.X, 0, Math.Max(0, s.Canvas.ActualWidth - s.Size.DesiredSize.Width)));
        Canvas.SetTop(s.Size, Math.Max(0, below));
    }

    private static void Shade(Sheet s, Rect? hole)
    {
        var all = new RectangleGeometry(new Rect(0, 0, s.Canvas.ActualWidth, s.Canvas.ActualHeight));
        s.Shade.Data = hole is { } h ? new CombinedGeometry(GeometryCombineMode.Exclude, all, new RectangleGeometry(h)) : all;
    }

    // The rectangle in physical screen pixels, inside the sheet's screen.
    private static Int32Rect ToScreen(Sheet s, Rect r)
    {
        var a = s.Canvas.PointToScreen(r.TopLeft);
        var b = s.Canvas.PointToScreen(r.BottomRight);
        var bounds = s.Screen.Bounds;
        int x0 = Math.Clamp((int)Math.Round(a.X), bounds.X, bounds.X + bounds.Width), y0 = Math.Clamp((int)Math.Round(a.Y), bounds.Y, bounds.Y + bounds.Height);
        int x1 = Math.Clamp((int)Math.Round(b.X), bounds.X, bounds.X + bounds.Width), y1 = Math.Clamp((int)Math.Round(b.Y), bounds.Y, bounds.Y + bounds.Height);
        return new Int32Rect(x0, y0, x1 - x0, y1 - y0);
    }

    private void Release(Sheet s, Point to)
    {
        _dragging = null;
        var px = ToScreen(s, new Rect(_from, to));
        // A click or a tiny drag: try again.
        if (px.Width < Minimum || px.Height < Minimum)
        {
            s.Edge.Visibility = s.Size.Visibility = Visibility.Collapsed;
            s.Hint.Visibility = Visibility.Visible;
            Shade(s, null);
            return;
        }
        Finish(px);
    }

    private void Finish(Int32Rect? area)
    {
        if (!_done.TrySetResult(area)) return;
        foreach (var s in _sheets) s.Window.Close();
        _sheets.Clear();
        if (Current == this) Current = null;
    }

    /// <summary>Tests: a drag from one physical point to another, as the pointer would make it, or Esc for null.</summary>
    internal string TestDrag(Int32Rect? drag)
    {
        if (drag is not { } d) { Finish(null); return "cancelled"; }
        var sheet = _sheets.FirstOrDefault(s => Contains(s.Screen.Bounds, d.X, d.Y));
        if (sheet == null) return "no screen there";
        _from = Clamp(sheet, sheet.Canvas.PointFromScreen(new Point(d.X, d.Y)));
        var to = Clamp(sheet, sheet.Canvas.PointFromScreen(new Point(d.X + d.Width, d.Y + d.Height)));
        Draw(sheet, to);
        string size = ((TextBlock)sheet.Size.Child).Text;
        Release(sheet, to);
        return $"sheets={_sheets.Count} screen={sheet.Screen.Number} size={size} done={_done.Task.IsCompleted}";
    }

    /// <summary>Tests: the sheets that are up.</summary>
    internal string Describe() => string.Join("; ", _sheets.Select(s =>
    {
        GetWindowRect(new WindowInteropHelper(s.Window).Handle, out var r);
        return $"screen {s.Screen.Number} at {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top} active={s.Window.IsActive}";
    }));

    private static bool Contains(Int32Rect b, int x, int y) => x >= b.X && y >= b.Y && x < b.X + b.Width && y < b.Y + b.Height;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
