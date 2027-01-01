using Avalonia;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Windows.Input;
using VlcRedesign;
using AvWindow = Avalonia.Controls.Window;

namespace System.Windows
{
    /// <summary>A window with WPF's ways: Left and Top, an owner, modal dialogs that return an answer, a caption of its own.</summary>
    public class Window : AvWindow
    {
        private bool _sourceUp, _rendered;
        private bool? _answer;
        private DispatcherFrame? _modal;
        private WindowState _lastState;
        private PixelPoint _normalAt;
        private Size _normalSize;
        private AvWindow? _owner;

        protected override Type StyleKeyOverride => typeof(AvWindow);

        public Window()
        {
            VlcRedesign.Platform.Lifetime.Main ??= this;
            PositionChanged += (_, _) => { Remember(); LocationChanged?.Invoke(this, EventArgs.Empty); };
            SizeChanged += (_, _) => Remember();
            AddHandler(PointerPressedEvent, OnFramePress, RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, (_, e) => OnPreviewKeyDown(e), RoutingStrategies.Tunnel);
            AddHandler(PointerMovedEvent, OnFrameMove, RoutingStrategies.Tunnel);
            AddHandler(PointerPressedEvent, OnCaptionPress, RoutingStrategies.Bubble);
        }

        // ---- events WPF names differently

        public event EventHandler? SourceInitialized;
        public event EventHandler? ContentRendered;
        public event EventHandler? LocationChanged;
        public event EventHandler? StateChanged;
        public Hook<MouseEventHandler> MouseMove { get => new(this, nameof(MouseMove)); set { } }
        public Hook<MouseButtonEventHandler> MouseLeftButtonDown { get => new(this, nameof(MouseLeftButtonDown)); set { } }
        public Hook<MouseButtonEventHandler> MouseLeftButtonUp { get => new(this, nameof(MouseLeftButtonUp)); set { } }
        public Hook<MouseButtonEventHandler> PreviewMouseDown { get => new(this, nameof(PreviewMouseDown)); set { } }
        public Hook<MouseButtonEventHandler> PreviewMouseLeftButtonDown { get => new(this, nameof(PreviewMouseLeftButtonDown)); set { } }
        public Hook<MouseButtonEventHandler> PreviewMouseLeftButtonUp { get => new(this, nameof(PreviewMouseLeftButtonUp)); set { } }
        public Hook<MouseWheelEventHandler> MouseWheel { get => new(this, nameof(MouseWheel)); set { } }
        public Hook<KeyEventHandler> PreviewKeyDown { get => new(this, nameof(PreviewKeyDown)); set { } }
        public Hook<KeyEventHandler> PreviewKeyUp { get => new(this, nameof(PreviewKeyUp)); set { } }
        public Hook<DragEventHandler> Drop { get => new(this, nameof(Drop)); set { } }
        public Hook<DragEventHandler> DragOver { get => new(this, nameof(DragOver)); set { } }
        public Hook<DragEventHandler> DragEnter { get => new(this, nameof(DragEnter)); set { } }
        public Hook<DragEventHandler> DragLeave { get => new(this, nameof(DragLeave)); set { } }
        public Hook<DragEventHandler> PreviewDragEnter { get => new(this, nameof(PreviewDragEnter)); set { } }
        public Hook<DragEventHandler> PreviewDragLeave { get => new(this, nameof(PreviewDragLeave)); set { } }
        public Hook<DragEventHandler> PreviewDrop { get => new(this, nameof(PreviewDrop)); set { } }
        public new Hook<DependencyPropertyChangedEventHandler> IsVisibleChanged { get => new(this, nameof(IsVisibleChanged)); set { } }

        public event EventHandler? DpiChanged { add => ScalingChanged += value; remove => ScalingChanged -= value; }
        public static readonly AvaloniaProperty VisibilityProperty = IsVisibleProperty;

        // ---- properties

        public double ActualWidth => ClientSize.Width;
        public double ActualHeight => ClientSize.Height;
        public Size RenderSize => ClientSize;
        public bool IsMouseOver => IsPointerOver;
        public bool AllowDrop { get => Avalonia.Input.DragDrop.GetAllowDrop(this); set => Avalonia.Input.DragDrop.SetAllowDrop(this, value); }
        public bool AllowsTransparency { get => false; set => TransparencyLevelHint = value ? [WindowTransparencyLevel.Transparent] : [WindowTransparencyLevel.None]; }
        public WindowStyle WindowStyle { get; set { field = value; if (value == WindowStyle.None) WindowDecorations = Avalonia.Controls.WindowDecorations.None; } } = WindowStyle.SingleBorderWindow;
        public ResizeMode ResizeMode { get; set { field = value; CanResize = value is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip; } } = ResizeMode.CanResize;
        public System.Windows.Shell.TaskbarItemInfo? TaskbarItemInfo { get; set; }
        public new AvWindow? Owner { get => _owner ?? base.Owner as AvWindow; set => _owner = value; }

        private double Scale => DesktopScaling > 0 ? DesktopScaling : 1;

        public double Left { get => Position.X / Scale; set => Position = Position.WithX((int)Math.Round(value * Scale)); }
        public double Top { get => Position.Y / Scale; set => Position = Position.WithY((int)Math.Round(value * Scale)); }

        /// <summary>Where the window sits when it is neither maximized nor fullscreen.</summary>
        public Rect RestoreBounds => _normalSize.Width <= 0 ? default : new Rect(_normalAt.X / Scale, _normalAt.Y / Scale, _normalSize.Width, _normalSize.Height);

        private void Remember()
        {
            if (WindowState != WindowState.Normal || !IsVisible) return;
            _normalAt = Position;
            _normalSize = ClientSize;
        }

        public object FindResource(object key) => ElementExtensions.FindResource(this, key);
        public object? TryFindResource(object key) => ElementExtensions.TryFindResource(this, key);
        public void Focus() => base.Focus();
        public new bool Activate() { base.Activate(); return IsActive; }
        public bool CaptureMouse() => Mouse.Capture(this);
        public void ReleaseMouseCapture() { if (Mouse.Holds(this)) Mouse.Capture(null); }

        public void DragMove() { if (Mouse.LastPress is { } press && Mouse.LeftButton == MouseButtonState.Pressed) BeginMoveDrag(press); }

        // ---- life

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property != WindowStateProperty || WindowState == _lastState) return;
            _lastState = WindowState;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        private void RaiseSource()
        {
            if (_sourceUp) return;
            _sourceUp = true;
            SourceInitialized?.Invoke(this, EventArgs.Empty);
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            if (_owner != null) KeepOnScreen();
            Remember();
            if (_rendered) return;
            _rendered = true;
            RequestAnimationFrame(_ => Dispatcher.Post(() => ContentRendered?.Invoke(this, EventArgs.Empty), DispatcherPriority.Background));
        }

        /// <summary>A dialog centred on a small window near the edge would stick out of the screen: moved back onto it.</summary>
        private void KeepOnScreen()
        {
            if (Screens.ScreenFromWindow(this) is not { } screen) return;
            var area = screen.WorkingArea;
            var size = PixelSize.FromSize(ClientSize, RenderScaling);
            var at = Position;
            var to = new PixelPoint(Math.Max(area.X, Math.Min(at.X, area.Right - size.Width)), Math.Max(area.Y, Math.Min(at.Y, area.Bottom - size.Height)));
            if (to != at) Position = to;
        }

        public override void Show()
        {
            RaiseSource();
            if (_owner is { IsVisible: true } o) base.Show(o);
            else base.Show();
        }

        /// <summary>The dialog's answer; setting it closes the dialog.</summary>
        public bool? DialogResult
        {
            get => _answer;
            set { _answer = value; if (_modal != null) Close(); }
        }

        public bool? ShowDialog()
        {
            System.Windows.Controls.ContextMenu.CloseAll();
            _answer = null;
            _modal = new DispatcherFrame();
            var owner = Owner is { IsVisible: true } o ? o : VlcRedesign.Platform.Lifetime.Main;
            RaiseSource();
            void Done(object? s, EventArgs e) => _modal.Continue = false;
            Closed += Done;
            Modal.Enter(this);
            try
            {
                if (owner != null && !ReferenceEquals(owner, this)) base.Show(owner);
                else base.Show();
                Dispatcher.PushFrame(_modal);
            }
            finally
            {
                Modal.Leave(this);
                Closed -= Done;
                _modal = null;
            }
            return _answer ?? false;
        }

        protected virtual void OnPreviewKeyDown(KeyEventArgs e) { }

        protected override void OnClosing(WindowClosingEventArgs e) => OnClosing((CancelEventArgs)e);
        protected virtual void OnClosing(CancelEventArgs e) => base.OnClosing((WindowClosingEventArgs)e);

        // ---- a caption and edges drawn by the app

        private static WindowEdge? EdgeAt(Point p, Size s, Thickness t)
        {
            bool l = p.X < t.Left, r = p.X >= s.Width - t.Right, u = p.Y < t.Top, d = p.Y >= s.Height - t.Bottom;
            return (l, r, u, d) switch
            {
                (true, _, true, _) => WindowEdge.NorthWest, (_, true, true, _) => WindowEdge.NorthEast,
                (true, _, _, true) => WindowEdge.SouthWest, (_, true, _, true) => WindowEdge.SouthEast,
                (true, _, _, _) => WindowEdge.West, (_, true, _, _) => WindowEdge.East,
                (_, _, true, _) => WindowEdge.North, (_, _, _, true) => WindowEdge.South, _ => null,
            };
        }

        private Shell.WindowChrome? _chrome;
        private bool _edgeCursor;
        private Cursor? _cursorBefore;
        public Shell.WindowChrome? Chrome { get => _chrome; set { _chrome = value; if (value != null && WindowStyle != WindowStyle.None) WindowDecorations = Borders; } }
        // Windows and macOS draw a shadow and give the edges; on Linux a border would bring the window manager's title bar along.
        private static Avalonia.Controls.WindowDecorations Borders => OperatingSystem.IsLinux() ? Avalonia.Controls.WindowDecorations.None : Avalonia.Controls.WindowDecorations.BorderOnly;
        // Where the system draws the frame it also handles the edges.
        private bool OwnEdges => _chrome != null && WindowDecorations == Avalonia.Controls.WindowDecorations.None && CanResize && WindowState == WindowState.Normal;

        private void OnFrameMove(object? sender, PointerEventArgs e)
        {
            var edge = OwnEdges && !e.Properties.IsLeftButtonPressed ? EdgeAt(e.GetPosition(this), ClientSize, _chrome!.ResizeBorderThickness) : null;
            if (edge == null)
            {
                if (_edgeCursor) { _edgeCursor = false; Cursor = _cursorBefore; }
                return;
            }
            if (!_edgeCursor) { _cursorBefore = Cursor; _edgeCursor = true; }
            Cursor = new Cursor(edge.Value switch
            {
                WindowEdge.North or WindowEdge.South => StandardCursorType.SizeNorthSouth,
                WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
                WindowEdge.NorthWest => StandardCursorType.TopLeftCorner, WindowEdge.SouthEast => StandardCursorType.BottomRightCorner,
                WindowEdge.NorthEast => StandardCursorType.TopRightCorner, _ => StandardCursorType.BottomLeftCorner,
            });
        }

        private void OnFramePress(object? sender, PointerPressedEventArgs e)
        {
            if (!OwnEdges || !e.Properties.IsLeftButtonPressed || EdgeAt(e.GetPosition(this), ClientSize, _chrome!.ResizeBorderThickness) is not { } edge) return;
            e.Handled = true;
            BeginResizeDrag(edge, e);
        }

        /// <summary>A press on the caption: false keeps the window where it is.</summary>
        protected virtual bool OnCaptionPressed() => true;

        private void OnCaptionPress(object? sender, PointerPressedEventArgs e)
        {
            if (_chrome is not { CaptionHeight: > 0 } chrome || !e.Properties.IsLeftButtonPressed || e.GetPosition(this).Y >= chrome.CaptionHeight) return;
            for (var v = e.Source as Avalonia.Visual; v != null; v = v.GetVisualParent())
                if (v is Avalonia.AvaloniaObject o && Shell.WindowChrome.GetIsHitTestVisibleInChrome(o)) return;
            e.Handled = true;
            if (!OnCaptionPressed()) return;
            if (e.ClickCount == 2 && CanResize) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else BeginMoveDrag(e);
        }
    }
}

namespace VlcRedesign
{
    /// <summary>
    /// Modal dialogs: while one is open, the app's other windows see no mouse and no keys. A press on them is told to the
    /// dialog, which may take it as its dismissal (<see cref="LightDismiss"/>).
    /// </summary>
    internal static class Modal
    {
        private static readonly List<AvWindow> Open = [];
        public static event Action<AvWindow>? PressedOutside;

        public static void Enter(AvWindow w) => Open.Add(w);
        public static void Leave(AvWindow w) => Open.Remove(w);

        internal static void Start()
        {
            InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((t, e) => { if (Blocks(t)) { e.Handled = true; PressedOutside?.Invoke(Open[^1]); } }, RoutingStrategies.Tunnel);
            InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((t, e) => e.Handled |= Blocks(t), RoutingStrategies.Tunnel);
            InputElement.PointerWheelChangedEvent.AddClassHandler<TopLevel>((t, e) => e.Handled |= Blocks(t), RoutingStrategies.Tunnel);
            InputElement.KeyDownEvent.AddClassHandler<TopLevel>((t, e) => e.Handled |= Blocks(t), RoutingStrategies.Tunnel);
            InputElement.KeyUpEvent.AddClassHandler<TopLevel>((t, e) => e.Handled |= Blocks(t), RoutingStrategies.Tunnel);
        }

        private static bool Blocks(TopLevel t)
        {
            if (Open.Count == 0) return false;
            while (t is Avalonia.Controls.Primitives.PopupRoot p && p.ParentTopLevel is { } parent) t = parent;
            // Windows opened by the dialog itself are its own.
            for (var w = t as AvWindow; w != null; w = w.Owner as AvWindow) if (ReferenceEquals(w, Open[^1])) return false;
            return true;
        }
    }

    /// <summary>Cancels a modal dialog when the user clicks anywhere else in the app.</summary>
    public static class LightDismiss
    {
        public static void Attach(System.Windows.Window dialog, Action dismiss)
        {
            void Press(AvWindow top) { if (ReferenceEquals(top, dialog)) Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dismiss(); }); }
            dialog.SourceInitialized += (_, _) => Modal.PressedOutside += Press;
            dialog.Closed += (_, _) => Modal.PressedOutside -= Press;
        }
    }
}

namespace System.Windows.Shell
{
    public sealed class WindowChrome
    {
        public double CaptionHeight { get; set; }
        public Thickness ResizeBorderThickness { get; set; }

        public static readonly AttachedProperty<bool> IsHitTestVisibleInChromeProperty =
            AvaloniaProperty.RegisterAttached<WindowChrome, AvaloniaObject, bool>("IsHitTestVisibleInChrome");
        public static bool GetIsHitTestVisibleInChrome(AvaloniaObject o) => o.GetValue(IsHitTestVisibleInChromeProperty);
        public static void SetIsHitTestVisibleInChrome(AvaloniaObject o, bool v) => o.SetValue(IsHitTestVisibleInChromeProperty, v);
        public static WindowChrome GetWindowChrome(Window w) => w.Chrome!;
        public static void SetWindowChrome(Window w, WindowChrome c) => w.Chrome = c;
    }

    /// <summary>The system's list of recent files: Windows only.</summary>
    internal static class JumpList { public static void AddToRecentCategory(string path) { } }

    public enum TaskbarItemProgressState { None, Indeterminate, Normal, Error, Paused }

    public sealed class TaskbarItemInfo
    {
        public TaskbarItemProgressState ProgressState { get; set; }
        public double ProgressValue { get; set; }
    }
}

namespace System.Windows
{
    /// <summary>The scale of the screen a visual is on.</summary>
    public sealed class PresentationSource(TopLevel root)
    {
        public sealed class Target(double scale)
        {
            public Avalonia.Matrix TransformToDevice => Avalonia.Matrix.CreateScale(scale, scale);
            public Avalonia.Matrix TransformFromDevice => Avalonia.Matrix.CreateScale(1 / scale, 1 / scale);
        }
        public Target CompositionTarget => new(root.RenderScaling);
        public Avalonia.Visual RootVisual => root;
        public static PresentationSource? FromVisual(Avalonia.Visual v) => TopLevel.GetTopLevel(v) is { } t && (t is not AvWindow w || w.IsVisible) ? new PresentationSource(t) : null;
    }
}
