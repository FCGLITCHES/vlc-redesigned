using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Windows;
using System.Windows.Input;
using Interactive = Avalonia.Interactivity.Interactive;

namespace System.Windows.Input
{
    public enum MouseButtonState { Released, Pressed }
    public enum MouseButton { Left, Middle, Right, XButton1, XButton2 }

    public delegate void MouseEventHandler(object sender, MouseEventArgs e);
    public delegate void MouseButtonEventHandler(object sender, MouseButtonEventArgs e);
    public delegate void MouseWheelEventHandler(object sender, MouseWheelEventArgs e);
    public delegate void KeyEventHandler(object sender, KeyEventArgs e);
    public delegate void KeyboardFocusChangedEventHandler(object sender, FocusChangedEventArgs e);

    public sealed class InputHit;

    public class MouseEventArgs(PointerEventArgs inner) : EventArgs
    {
        public PointerEventArgs Inner { get; } = inner;
        public bool Handled { get => Inner.Handled; set => Inner.Handled = value; }
        public object? OriginalSource => Inner.Source;
        public object? Source => Inner.Source;
        public Point GetPosition(Avalonia.Visual? to) => Inner.GetPosition(to);
        public MouseButtonState LeftButton => Inner.Properties.IsLeftButtonPressed ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButtonState RightButton => Inner.Properties.IsRightButtonPressed ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButtonState MiddleButton => Inner.Properties.IsMiddleButtonPressed ? MouseButtonState.Pressed : MouseButtonState.Released;
    }

    public sealed class MouseButtonEventArgs(PointerEventArgs inner) : MouseEventArgs(inner)
    {
        public int ClickCount => (Inner as PointerPressedEventArgs)?.ClickCount ?? 1;
        public MouseButtonState ButtonState => Inner is PointerPressedEventArgs ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButton ChangedButton => Inner.Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => MouseButton.Left,
            PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => MouseButton.Right,
            PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => MouseButton.Middle,
            PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => MouseButton.XButton1,
            _ => MouseButton.XButton2,
        };
    }

    public sealed class MouseWheelEventArgs(PointerWheelEventArgs inner) : MouseEventArgs(inner)
    {
        /// <summary>120 per notch, up is positive. A touchpad sends fractions of a notch.</summary>
        public int Delta => (int)Math.Round((inner.Delta.Y != 0 ? inner.Delta.Y : 0) * 120);
        public int HorizontalDelta => (int)Math.Round(inner.Delta.X * -120);
    }

    public static class Cursors
    {
        private static readonly Dictionary<StandardCursorType, Cursor> Made = new();
        private static Cursor Get(StandardCursorType t) => Made.TryGetValue(t, out var c) ? c : Made[t] = new Cursor(t);
        public static Cursor Hand => Get(StandardCursorType.Hand);
        public static Cursor Arrow => Get(StandardCursorType.Arrow);
        public static Cursor None => Get(StandardCursorType.None);
        public static Cursor SizeAll => Get(StandardCursorType.SizeAll);
        public static Cursor SizeWE => Get(StandardCursorType.SizeWestEast);
        public static Cursor SizeNS => Get(StandardCursorType.SizeNorthSouth);
        public static Cursor SizeNWSE => Get(StandardCursorType.BottomRightCorner);
        public static Cursor IBeam => Get(StandardCursorType.Ibeam);
        public static Cursor Cross => Get(StandardCursorType.Cross);
        public static Cursor Help => Get(StandardCursorType.Help);
        public static Cursor Wait => Get(StandardCursorType.Wait);
        public static Cursor No => Get(StandardCursorType.No);
    }

    /// <summary>The mouse as WPF shows it: its last place, its buttons and who holds it.</summary>
    public static class Mouse
    {
        private static PointerEventArgs? _last;
        internal static PointerPressedEventArgs? LastPress { get; private set; }
        internal static IPointer? Pointer { get; private set; }
        private static IInputElement? _taken;
        private static bool _left, _right;

        public static MouseButtonState LeftButton => _left ? MouseButtonState.Pressed : MouseButtonState.Released;
        public static MouseButtonState RightButton => _right ? MouseButtonState.Pressed : MouseButtonState.Released;
        public static IInputElement? Captured => Pointer?.Captured;
        public static Point GetPosition(Avalonia.Visual? to) => _last != null ? _last.GetPosition(to) : new Point(-1, -1);
        public static IInputElement? DirectlyOver => _last?.Source as IInputElement;

        internal static bool Capture(IInputElement? e)
        {
            _taken = e;
            Pointer?.Capture(e);
            return Pointer != null;
        }

        internal static bool Holds(IInputElement e) => ReferenceEquals(_taken, e) && ReferenceEquals(Pointer?.Captured, e);

        internal static void Start()
        {
            const RoutingStrategies tunnel = RoutingStrategies.Tunnel;
            InputElement.PointerMovedEvent.AddClassHandler<TopLevel>((_, e) => See(e), tunnel, true);
            InputElement.PointerWheelChangedEvent.AddClassHandler<TopLevel>((_, e) => See(e), tunnel, true);
            InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((_, e) => See(e), tunnel, true);
            InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, e) => { _taken = null; LastPress = e; See(e); }, tunnel, true);
            InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((_, e) =>
            {
                // Avalonia gives a pressed element the mouse until the release. Here only code that asks for it has it,
                // and the toolkit's own controls: elsewhere moves and the release go to what is under the pointer.
                if (_taken == null && e.Pointer.Type == PointerType.Mouse && !OwnsPress(e.Source as Avalonia.Visual)) e.Pointer.Capture(null);
            }, RoutingStrategies.Bubble, true);
        }

        private static bool OwnsPress(Avalonia.Visual? v)
        {
            for (; v != null; v = v.GetVisualParent())
                if (v is Avalonia.Controls.Button or TextBox or Thumb or ScrollBar or RangeBase or Avalonia.Controls.MenuItem or SelectableTextBlock) return true;
            return false;
        }

        private static void See(PointerEventArgs e)
        {
            _last = e;
            Pointer = e.Pointer;
            Keyboard.Modifiers = Keyboard.Map(e.KeyModifiers);
            (_left, _right) = (e.Properties.IsLeftButtonPressed, e.Properties.IsRightButtonPressed);
        }
    }

    public static class Keyboard
    {
        private static readonly HashSet<Key> Down = [];

        /// <summary>The keys held; on a Mac the Command key counts as Control, so the shortcuts are the usual ones there.</summary>
        public static KeyModifiers Modifiers { get; internal set; }
        public static IInputElement? FocusedElement { get; private set; }
        public static object? PrimaryDevice => null;
        internal static bool IsRepeat { get; private set; }
        public static bool IsKeyDown(Key k) => Down.Contains(k);

        internal static KeyModifiers Map(KeyModifiers m) =>
            OperatingSystem.IsMacOS() && m.HasFlag(KeyModifiers.Meta) ? m & ~KeyModifiers.Meta | KeyModifiers.Control : m;

        internal static void Start()
        {
            InputElement.KeyDownEvent.AddClassHandler<TopLevel>((_, e) =>
            {
                IsRepeat = !Down.Add(e.Key);
                Modifiers = Map(e.KeyModifiers) | Own(e.Key);
            }, RoutingStrategies.Tunnel, true);
            InputElement.KeyUpEvent.AddClassHandler<TopLevel>((_, e) =>
            {
                Down.Remove(e.Key);
                Modifiers = Map(e.KeyModifiers) & ~Own(e.Key);
            }, RoutingStrategies.Tunnel, true);
            InputElement.GotFocusEvent.AddClassHandler<TopLevel>((_, e) => FocusedElement = e.Source as IInputElement, RoutingStrategies.Bubble, true);
            InputElement.LostFocusEvent.AddClassHandler<TopLevel>((_, e) => { if (ReferenceEquals(FocusedElement, e.Source)) FocusedElement = null; }, RoutingStrategies.Bubble, true);
            // Keys released while another program had the keyboard are never reported.
            Avalonia.Controls.WindowBase.IsActiveProperty.Changed.AddClassHandler<WindowBase>((_, _) => { Down.Clear(); Modifiers = KeyModifiers.None; });
        }

        private static KeyModifiers Own(Key k) => k switch
        {
            Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
            Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
            Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
            Key.LWin or Key.RWin => Map(KeyModifiers.Meta),
            _ => KeyModifiers.None,
        };

        public static IInputElement? Focus(IInputElement? e)
        {
            if (e is TopLevel t) { ClearFocus(t); return t; }
            e?.Focus();
            return e;
        }

        public static void ClearFocus()
        {
            if ((FocusedElement as Avalonia.Visual) is { } v && TopLevel.GetTopLevel(v) is { } t) ClearFocus(t);
        }

        private static void ClearFocus(TopLevel t)
        {
            t.FocusManager?.Focus(null);
            FocusedElement = null;
        }
    }
}

namespace VlcRedesign
{
    /// <summary>An event spelled as a property: += and -= reach the routed event behind it.</summary>
    public readonly struct Hook<T>(Interactive target, string name) where T : Delegate
    {
        public static Hook<T> operator +(Hook<T> h, T d) { h.Add(d); return h; }
        public static Hook<T> operator -(Hook<T> h, T d) { h.Remove(d); return h; }
        private void Add(T d) => Hooks.Add(target, name, d);
        private void Remove(T d) => Hooks.Remove(target, name, d);
    }

    public sealed class EventName(string name) { public string Name { get; } = name; }

    public static class Hooks
    {
        private static readonly ConditionalWeakTable<Interactive, List<(string Name, Delegate Handler, Action Off)>> Attached = new();

        public static void Remove(Interactive t, string name, Delegate d)
        {
            if (!Attached.TryGetValue(t, out var list)) return;
            int i = list.FindLastIndex(x => x.Name == name && x.Handler.Equals(d));
            if (i < 0) return;
            list[i].Off();
            list.RemoveAt(i);
        }

        public static void Add(Interactive t, string name, Delegate d, bool handledToo = false)
        {
            var off = Attach(t, name, d, handledToo);
            Attached.GetOrCreateValue(t).Add((name, d, off));
        }

        private static Action On<TArgs>(Interactive t, RoutedEvent<TArgs> ev, EventHandler<TArgs> h, bool preview, bool handledToo) where TArgs : RoutedEventArgs
        {
            t.AddHandler(ev, h, preview ? RoutingStrategies.Tunnel : RoutingStrategies.Bubble | RoutingStrategies.Direct, handledToo);
            return () => t.RemoveHandler(ev, h);
        }

        private static Action Attach(Interactive t, string name, Delegate d, bool all)
        {
            bool preview = name.StartsWith("Preview", StringComparison.Ordinal);
            string n = preview ? name[7..] : name;
            switch (n)
            {
                case "MouseLeftButtonDown" or "MouseRightButtonDown" or "MouseDown":
                {
                    var h = (MouseButtonEventHandler)d;
                    return On(t, InputElement.PointerPressedEvent, (_, e) =>
                    {
                        var k = e.Properties.PointerUpdateKind;
                        if (n == "MouseDown" || k == (n == "MouseLeftButtonDown" ? PointerUpdateKind.LeftButtonPressed : PointerUpdateKind.RightButtonPressed)) h(t, new MouseButtonEventArgs(e));
                    }, preview, all);
                }
                case "MouseLeftButtonUp" or "MouseRightButtonUp" or "MouseUp":
                {
                    var h = (MouseButtonEventHandler)d;
                    return On(t, InputElement.PointerReleasedEvent, (_, e) =>
                    {
                        var k = e.Properties.PointerUpdateKind;
                        if (n == "MouseUp" || k == (n == "MouseLeftButtonUp" ? PointerUpdateKind.LeftButtonReleased : PointerUpdateKind.RightButtonReleased)) h(t, new MouseButtonEventArgs(e));
                    }, preview, all);
                }
                case "MouseMove": return On(t, InputElement.PointerMovedEvent, (_, e) => ((MouseEventHandler)d)(t, new MouseEventArgs(e)), preview, all);
                case "MouseEnter": return On(t, InputElement.PointerEnteredEvent, (_, e) => ((MouseEventHandler)d)(t, new MouseEventArgs(e)), false, all);
                case "MouseLeave": return On(t, InputElement.PointerExitedEvent, (_, e) => ((MouseEventHandler)d)(t, new MouseEventArgs(e)), false, all);
                case "MouseWheel": return On(t, InputElement.PointerWheelChangedEvent, (_, e) => { if (e.Delta.Y != 0) ((MouseWheelEventHandler)d)(t, new MouseWheelEventArgs(e)); }, preview, all);
                case "LostMouseCapture": return On(t, InputElement.PointerCaptureLostEvent, (_, _) => ((RoutedEventHandler)d)(t, new RoutedEventArgs()), false, all);
                case "KeyDown": return On(t, InputElement.KeyDownEvent, (_, e) => ((KeyEventHandler)d)(t, e), preview, all);
                case "KeyUp": return On(t, InputElement.KeyUpEvent, (_, e) => ((KeyEventHandler)d)(t, e), preview, all);
                case "GotKeyboardFocus": return On(t, InputElement.GotFocusEvent, (_, e) => ((KeyboardFocusChangedEventHandler)d)(t, e), preview, all);
                case "LostKeyboardFocus": return On(t, InputElement.LostFocusEvent, (_, e) => ((KeyboardFocusChangedEventHandler)d)(t, e), preview, all);
                case "DragEnter": return Drag(t, Avalonia.Input.DragDrop.DragEnterEvent, (DragEventHandler)d, preview, all);
                case "DragOver": return Drag(t, Avalonia.Input.DragDrop.DragOverEvent, (DragEventHandler)d, preview, all);
                case "DragLeave": return Drag(t, Avalonia.Input.DragDrop.DragLeaveEvent, (DragEventHandler)d, preview, all);
                case "Drop": return Drag(t, Avalonia.Input.DragDrop.DropEvent, (DragEventHandler)d, preview, all);
                case "IsVisibleChanged": return Changed(t, Avalonia.Visual.IsVisibleProperty, d);
                case "IsEnabledChanged": return Changed(t, InputElement.IsEffectivelyEnabledProperty, d);
                case "IsKeyboardFocusWithinChanged": return Changed(t, InputElement.IsKeyboardFocusWithinProperty, d);
                case "IsKeyboardFocusedChanged": return Changed(t, InputElement.IsFocusedProperty, d);
                case "IsMouseOverChanged": return Changed(t, InputElement.IsPointerOverProperty, d);
                case "ToolTipOpening": return () => { };
                default: throw new NotSupportedException("event " + name);
            }
        }

        private static Action Drag(Interactive t, RoutedEvent<Avalonia.Input.DragEventArgs> ev, DragEventHandler d, bool preview, bool all) =>
            On(t, ev, (_, e) => d(t, new System.Windows.DragEventArgs(e)), preview, all);

        private static Action Changed(Avalonia.AvaloniaObject t, Avalonia.AvaloniaProperty p, Delegate d)
        {
            EventHandler<Avalonia.AvaloniaPropertyChangedEventArgs> h = (_, e) => { if (e.Property == p) ((DependencyPropertyChangedEventHandler)d)(t, e); };
            t.PropertyChanged += h;
            return () => t.PropertyChanged -= h;
        }
    }

    public static class InputExtensions
    {
        extension(Avalonia.Controls.Control c)
        {
            public Hook<MouseButtonEventHandler> MouseLeftButtonDown { get => new(c, "MouseLeftButtonDown"); set { } }
            public Hook<MouseButtonEventHandler> MouseLeftButtonUp { get => new(c, "MouseLeftButtonUp"); set { } }
            public Hook<MouseButtonEventHandler> MouseRightButtonDown { get => new(c, "MouseRightButtonDown"); set { } }
            public Hook<MouseButtonEventHandler> MouseRightButtonUp { get => new(c, "MouseRightButtonUp"); set { } }
            public Hook<MouseButtonEventHandler> MouseDown { get => new(c, "MouseDown"); set { } }
            public Hook<MouseButtonEventHandler> MouseUp { get => new(c, "MouseUp"); set { } }
            public Hook<MouseButtonEventHandler> PreviewMouseLeftButtonDown { get => new(c, "PreviewMouseLeftButtonDown"); set { } }
            public Hook<MouseButtonEventHandler> PreviewMouseLeftButtonUp { get => new(c, "PreviewMouseLeftButtonUp"); set { } }
            public Hook<MouseButtonEventHandler> PreviewMouseDown { get => new(c, "PreviewMouseDown"); set { } }
            public Hook<MouseEventHandler> MouseMove { get => new(c, "MouseMove"); set { } }
            public Hook<MouseEventHandler> PreviewMouseMove { get => new(c, "PreviewMouseMove"); set { } }
            public Hook<MouseEventHandler> MouseEnter { get => new(c, "MouseEnter"); set { } }
            public Hook<MouseEventHandler> MouseLeave { get => new(c, "MouseLeave"); set { } }
            public Hook<MouseWheelEventHandler> MouseWheel { get => new(c, "MouseWheel"); set { } }
            public Hook<MouseWheelEventHandler> PreviewMouseWheel { get => new(c, "PreviewMouseWheel"); set { } }
            public Hook<RoutedEventHandler> LostMouseCapture { get => new(c, "LostMouseCapture"); set { } }
            public Hook<KeyEventHandler> PreviewKeyDown { get => new(c, "PreviewKeyDown"); set { } }
            public Hook<KeyEventHandler> PreviewKeyUp { get => new(c, "PreviewKeyUp"); set { } }
            public Hook<KeyboardFocusChangedEventHandler> GotKeyboardFocus { get => new(c, "GotKeyboardFocus"); set { } }
            public Hook<KeyboardFocusChangedEventHandler> LostKeyboardFocus { get => new(c, "LostKeyboardFocus"); set { } }
            public Hook<DragEventHandler> DragEnter { get => new(c, "DragEnter"); set { } }
            public Hook<DragEventHandler> DragOver { get => new(c, "DragOver"); set { } }
            public Hook<DragEventHandler> DragLeave { get => new(c, "DragLeave"); set { } }
            public Hook<DragEventHandler> Drop { get => new(c, "Drop"); set { } }
            public Hook<DragEventHandler> PreviewDragEnter { get => new(c, "PreviewDragEnter"); set { } }
            public Hook<DragEventHandler> PreviewDragOver { get => new(c, "PreviewDragOver"); set { } }
            public Hook<DragEventHandler> PreviewDragLeave { get => new(c, "PreviewDragLeave"); set { } }
            public Hook<DragEventHandler> PreviewDrop { get => new(c, "PreviewDrop"); set { } }
            public Hook<DependencyPropertyChangedEventHandler> IsVisibleChanged { get => new(c, "IsVisibleChanged"); set { } }
            public Hook<DependencyPropertyChangedEventHandler> IsEnabledChanged { get => new(c, "IsEnabledChanged"); set { } }
            public Hook<DependencyPropertyChangedEventHandler> IsKeyboardFocusWithinChanged { get => new(c, "IsKeyboardFocusWithinChanged"); set { } }
            public Hook<DependencyPropertyChangedEventHandler> IsKeyboardFocusedChanged { get => new(c, "IsKeyboardFocusedChanged"); set { } }

            public bool CaptureMouse() => Mouse.Capture(c);
            public void ReleaseMouseCapture() { if (Mouse.Holds(c)) Mouse.Capture(null); }
            public bool IsMouseCaptured => Mouse.Holds(c);

            public void AddHandler(EventName name, Delegate d, bool handledEventsToo = false) => Hooks.Add(c, name.Name, d, handledEventsToo);
            public void RemoveHandler(EventName name, Delegate d) => Hooks.Remove(c, name.Name, d);
        }

        extension(Avalonia.Controls.Control)
        {
            public static EventName PreviewMouseLeftButtonUpEvent => new("PreviewMouseLeftButtonUp");
            public static EventName PreviewMouseLeftButtonDownEvent => new("PreviewMouseLeftButtonDown");
            public static EventName MouseLeftButtonUpEvent => new("MouseLeftButtonUp");
            public static EventName MouseLeftButtonDownEvent => new("MouseLeftButtonDown");
            public static EventName PreviewMouseDownEvent => new("PreviewMouseDown");
            public static EventName MouseWheelEvent => new("MouseWheel");
            public static EventName PreviewMouseWheelEvent => new("PreviewMouseWheel");
        }
    }
}
