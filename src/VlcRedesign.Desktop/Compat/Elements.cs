using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;
using System.Windows;
using System.Windows.Input;

namespace System.Windows
{
    public enum Visibility : byte { Visible, Hidden, Collapsed }
    public enum ResizeMode { NoResize, CanMinimize, CanResize, CanResizeWithGrip }
    public enum WindowStyle { None, SingleBorderWindow, ToolWindow }
    public enum MessageBoxResult { None, OK, Cancel, Yes = 6, No = 7 }

    [Flags]
    public enum FrameworkPropertyMetadataOptions { None = 0, AffectsMeasure = 1, AffectsArrange = 2, AffectsRender = 16, Inherits = 32, BindsTwoWayByDefault = 256 }

    public delegate void PropertyChangedCallback(AvaloniaObject d, AvaloniaPropertyChangedEventArgs e);
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);
    public delegate void SizeChangedEventHandler(object sender, SizeChangedEventArgs e);
    public delegate void DependencyPropertyChangedEventHandler(object sender, AvaloniaPropertyChangedEventArgs e);

    public class PropertyMetadata(object? defaultValue = null, PropertyChangedCallback? changed = null)
    {
        public object? DefaultValue { get; set; } = defaultValue;
        public PropertyChangedCallback? PropertyChangedCallback { get; set; } = changed;
    }

    public class FrameworkPropertyMetadata(object? defaultValue = null, FrameworkPropertyMetadataOptions flags = 0, PropertyChangedCallback? changed = null)
        : PropertyMetadata(defaultValue, changed)
    {
        public FrameworkPropertyMetadata(object? defaultValue, PropertyChangedCallback changed) : this(defaultValue, 0, changed) { }
        public FrameworkPropertyMetadataOptions Flags { get; } = flags;
    }

    public readonly record struct Int32Rect(int X, int Y, int Width, int Height)
    {
        public static Int32Rect Empty => default;
        public bool IsEmpty => Width == 0 && Height == 0;
    }

    public static class FontWeights
    {
        public static Avalonia.Media.FontWeight Light => Avalonia.Media.FontWeight.Light;
        public static Avalonia.Media.FontWeight Normal => Avalonia.Media.FontWeight.Normal;
        public static Avalonia.Media.FontWeight Regular => Avalonia.Media.FontWeight.Normal;
        public static Avalonia.Media.FontWeight Medium => Avalonia.Media.FontWeight.Medium;
        public static Avalonia.Media.FontWeight SemiBold => Avalonia.Media.FontWeight.SemiBold;
        public static Avalonia.Media.FontWeight Bold => Avalonia.Media.FontWeight.Bold;
    }

    public static class FontStyles
    {
        public static Avalonia.Media.FontStyle Normal => Avalonia.Media.FontStyle.Normal;
        public static Avalonia.Media.FontStyle Italic => Avalonia.Media.FontStyle.Italic;
    }

    public static class FontStretches
    {
        public static Avalonia.Media.FontStretch Normal => Avalonia.Media.FontStretch.Normal;
    }

    /// <summary>Screens in device-independent pixels, as WPF reports them.</summary>
    public static class SystemParameters
    {
        private static Rect Union()
        {
            var all = VlcRedesign.Platform.Screens.All;
            if (all.Count == 0) return new Rect(0, 0, 1920, 1080);
            var u = all[0].Bounds.ToRect(all[0].Scaling);
            foreach (var s in all.Skip(1)) u = u.Union(s.Bounds.ToRect(s.Scaling));
            return u;
        }

        public static double VirtualScreenLeft => Union().Left;
        public static double VirtualScreenTop => Union().Top;
        public static double VirtualScreenWidth => Union().Width;
        public static double VirtualScreenHeight => Union().Height;
        public static Rect WorkArea => VlcRedesign.Platform.Screens.Primary is { } p ? p.WorkingArea.ToRect(p.Scaling) : new Rect(0, 0, 1920, 1040);
        public static double PrimaryScreenWidth => VlcRedesign.Platform.Screens.Primary is { } p ? p.Bounds.Width / p.Scaling : 1920;
        public static double PrimaryScreenHeight => VlcRedesign.Platform.Screens.Primary is { } p ? p.Bounds.Height / p.Scaling : 1080;
        public static double MinimumHorizontalDragDistance => 4;
        public static double MinimumVerticalDragDistance => 4;
        public static int WheelScrollLines => 3;
        public static bool ClientAreaAnimation => true;
    }

    public static class LogicalTreeHelper
    {
        public static AvaloniaObject? GetParent(AvaloniaObject d) => (d as ILogical)?.GetLogicalParent() as AvaloniaObject;
        public static IEnumerable<object> GetChildren(AvaloniaObject d) => (d as ILogical)?.GetLogicalChildren() ?? [];
    }
}

namespace System.Windows.Interop { internal static class Nothing; }
namespace System.Windows.Threading { internal static class Nothing; }
namespace System.Windows.Media.Media3D { public abstract class Visual3D : Avalonia.AvaloniaObject; }
namespace Microsoft.Win32
{
    public enum PowerModes { Resume = 1, StatusChange, Suspend }
    public sealed class PowerModeChangedEventArgs(PowerModes mode) : EventArgs { public PowerModes Mode => mode; }
    public delegate void PowerModeChangedEventHandler(object sender, PowerModeChangedEventArgs e);
    /// <summary>Waking is not announced here; the sleep timer's own second tick notices the time that passed.</summary>
    public static class SystemEvents { public static event PowerModeChangedEventHandler? PowerModeChanged { add { } remove { } } }
}
namespace System.Windows.Shapes { public class Path : Avalonia.Controls.Shapes.Path { public PenLineJoin StrokeLineJoin { get => StrokeJoin; set => StrokeJoin = value; } } }
namespace System.Windows.Media.Effects { internal static class Nothing; }
namespace System.Windows.Media.Animation { internal static class Nothing; }
namespace System.Windows.Data
{
    public interface IValueConverter : Avalonia.Data.Converters.IValueConverter { }
    public sealed class Binding(string path) { public string Path => path; public object? Source { get; set; } }
}
namespace System.Windows.Markup
{
    public abstract class MarkupExtension { public abstract object ProvideValue(IServiceProvider services); }
}
namespace System.Windows.Documents
{
    public static class Typography { public static void SetNumeralAlignment(Avalonia.AvaloniaObject o, FontNumeralAlignment a) { if (o is TextBlock t) t.FontFeatures = Avalonia.Media.FontFeatureCollection.Parse("tnum"); } }
}
namespace System.Windows
{
    public enum FontNumeralAlignment { Normal, Proportional, Tabular }
    public enum LineStackingStrategy { MaxHeight, BlockLineHeight }
}
namespace System.Windows.Automation
{
    public static class AutomationProperties
    {
        public static void SetName(AvaloniaObject e, string v) => Avalonia.Automation.AutomationProperties.SetName((Avalonia.StyledElement)e, v);
        public static string GetName(AvaloniaObject e) => Avalonia.Automation.AutomationProperties.GetName((Avalonia.StyledElement)e) ?? "";
        public static void SetAutomationId(AvaloniaObject e, string v) => Avalonia.Automation.AutomationProperties.SetAutomationId((Avalonia.StyledElement)e, v);
        public static string GetAutomationId(AvaloniaObject e) => e is Avalonia.StyledElement s ? Avalonia.Automation.AutomationProperties.GetAutomationId(s) ?? "" : "";
        public static void SetHelpText(AvaloniaObject e, string v) => Avalonia.Automation.AutomationProperties.SetHelpText((Avalonia.StyledElement)e, v);
        public static string GetHelpText(AvaloniaObject e) => Avalonia.Automation.AutomationProperties.GetHelpText((Avalonia.StyledElement)e) ?? "";
    }
}

namespace VlcRedesign
{
    /// <summary>What WPF elements have and Avalonia's spell differently.</summary>
    public static class ElementExtensions
    {
        private sealed class State
        {
            public Visibility Visibility;
            public double Opacity = 1;
            public bool HitTest = true;
            public Style? Style;
            public Dictionary<object, object?> Resources = new();
        }

        private static readonly ConditionalWeakTable<AvaloniaObject, State> States = new();
        private static State Of(AvaloniaObject o) => States.GetOrCreateValue(o);

        private static void SetVisibility(Avalonia.Controls.Control c, Visibility v)
        {
            var s = Of(c);
            var was = c.IsVisible ? s.Visibility : Visibility.Collapsed;
            if (was == v) return;
            // Hidden keeps its place in the layout: drawn and hit by nothing, but still measured.
            if (was == Visibility.Hidden) { c.Opacity = s.Opacity; c.IsHitTestVisible = s.HitTest; }
            s.Visibility = v;
            if (v == Visibility.Hidden)
            {
                (s.Opacity, s.HitTest) = (c.Opacity, c.IsHitTestVisible);
                c.Opacity = 0;
                c.IsHitTestVisible = false;
            }
            c.IsVisible = v != Visibility.Collapsed;
        }

        extension(Avalonia.Controls.Control c)
        {
            public Visibility Visibility
            {
                get => !c.IsVisible ? Visibility.Collapsed : States.TryGetValue(c, out var s) && s.Visibility == Visibility.Hidden ? Visibility.Hidden : Visibility.Visible;
                set => SetVisibility(c, value);
            }

            public object? ToolTip { get => Avalonia.Controls.ToolTip.GetTip(c); set => Avalonia.Controls.ToolTip.SetTip(c, value); }
            public double ActualWidth => c.Bounds.Width;
            public double ActualHeight => c.Bounds.Height;
            public Size RenderSize => c.Bounds.Size;
            public bool IsMouseOver => c.IsPointerOver;
            public bool IsKeyboardFocused => c.IsFocused;
            public bool AllowDrop { get => Avalonia.Input.DragDrop.GetAllowDrop(c); set => Avalonia.Input.DragDrop.SetAllowDrop(c, value); }
            public bool SnapsToDevicePixels { get => c.UseLayoutRounding; set { } }
            public bool OverridesDefaultStyle { get => true; set { } }
            public bool ForceCursor { get => false; set { } }

            public Style? Style
            {
                get => Of(c).Style;
                set { Of(c).Style = value; if (c is TemplatedControl or ContentControl) c.Theme = value?.ToTheme(); else if (value != null) value.ApplyTo(c); }
            }

            /// <summary>The ring around a control reached with the keyboard.</summary>
            public Style? FocusVisualStyle
            {
                get => null;
                set => c.FocusAdorner = value == null ? null : new Avalonia.Controls.Templates.FuncTemplate<Avalonia.Controls.Control>(FocusRing);
            }

            public object? TryFindResource(object key) => Lookup(c, key);
            public object FindResource(object key) => Lookup(c, key) ?? throw new KeyNotFoundException("No resource " + key);

            public Point TranslatePoint(Point p, Avalonia.Visual to) => Avalonia.VisualExtensions.TranslatePoint(c, p, to) ?? p;
            public Avalonia.Media.Transform TransformToAncestor(Avalonia.Visual a) => new MatrixTransform(c.TransformToVisual(a) ?? Avalonia.Matrix.Identity);
            public Point PointToScreen(Point p) { var s = Avalonia.VisualExtensions.PointToScreen(c, p); return new Point(s.X, s.Y); }
            public Point PointFromScreen(Point p) => Avalonia.VisualExtensions.PointToClient(c, new Avalonia.PixelPoint((int)p.X, (int)p.Y));
            public void BringIntoView() => ControlExtensions.BringIntoView(c);
            public void Focus() => c.Focus(Avalonia.Input.NavigationMethod.Unspecified);
            public bool IsAncestorOf(AvaloniaObject d) => d is Avalonia.Visual v && c.IsVisualAncestorOf(v);
            public bool IsDescendantOf(AvaloniaObject d) => d is Avalonia.Visual v && v.IsVisualAncestorOf(c);
            public System.Windows.Input.InputHit? InputHitTest(Point p) => null;
            public void SetResourceReference(AvaloniaProperty property, object key) => c.Bind(property, c.GetResourceObservable(key));
        }

        private static Avalonia.Controls.Control FocusRing()
        {
            var ring = new Border { BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(5), Margin = new Thickness(-2), IsHitTestVisible = false };
            ring.BorderBrush = (Application.Current?.TryFindResource("Brush.Accent.Main", out var b) == true ? b : null) as IBrush;
            return ring;
        }

        private static object? Lookup(Avalonia.Controls.Control c, object key) =>
            Convert(c.TryFindResource(key, out var v) || Application.Current!.TryFindResource(key, out v) ? v : null);

        private static object? Convert(object? v) => v is Avalonia.Styling.ControlTheme t ? new Style(t) : v;

        extension(Application app)
        {
            public object FindResource(object key) => Convert(app.TryFindResource(key, out var v) ? v : null) ?? throw new KeyNotFoundException("No resource " + key);
            public object? TryFindResource(object key) => Convert(app.TryFindResource(key, out var v) ? v : null);
            public IReadOnlyList<Avalonia.Controls.Window> Windows => (app.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows ?? [];
            public Avalonia.Controls.Window? MainWindow => (app.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            public void Shutdown() => (app.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        }

        extension(Avalonia.Visual v)
        {
            public bool IsLoadedVisual => v.IsAttachedToVisualTree();
        }

        extension(Avalonia.Controls.Panel p)
        {
            public Avalonia.Controls.Controls InternalChildren => p.Children;
            public static void SetZIndex(Avalonia.Controls.Control c, int z) => c.ZIndex = z;
            public static int GetZIndex(Avalonia.Controls.Control c) => c.ZIndex;
        }

        extension(TextBlock t)
        {
            public Numerals Typography => new(t);
            public LineStackingStrategy LineStackingStrategy { get => LineStackingStrategy.BlockLineHeight; set { } }
        }

        /// <summary>Digits of one width, for times that count.</summary>
        public sealed class Numerals(TextBlock text)
        {
            public FontNumeralAlignment NumeralAlignment { get => FontNumeralAlignment.Normal; set => System.Windows.Documents.Typography.SetNumeralAlignment(text, value); }
        }

        extension(Avalonia.Controls.Primitives.TemplatedControl t)
        {
            public VerticalAlignment VerticalContentAlignment
            {
                get => t.GetValue(ContentControl.VerticalContentAlignmentProperty);
                set { if (t is Avalonia.Controls.TextBox) t.SetValue(Avalonia.Controls.TextBox.VerticalContentAlignmentProperty, value); else t.SetValue(ContentControl.VerticalContentAlignmentProperty, value); }
            }
        }

        extension(Point p) { public double Length => Math.Sqrt(p.X * p.X + p.Y * p.Y); }

        extension(Avalonia.Controls.Control c)
        {
            /// <summary>Follows another object's property. Visibility is spelled IsVisible here.</summary>
            public void SetBinding(AvaloniaProperty property, System.Windows.Data.Binding b) =>
                c.Bind(property, new Avalonia.Data.Binding(b.Path == nameof(Visibility) ? nameof(Avalonia.Visual.IsVisible) : b.Path) { Source = b.Source });
        }

        extension(Avalonia.Input.Platform.IClipboard? c)
        {
            public void SetText(string text) { if (c != null) _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, text); }
            public bool ContainsText() => c != null && !string.IsNullOrEmpty(c.GetText());
            public string GetText() => c == null ? "" : VlcRedesign.Platform.Wait.For(Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(c)) ?? "";
        }

        extension(ScrollViewer s)
        {
            public double VerticalOffset => s.Offset.Y;
            public double HorizontalOffset => s.Offset.X;
            public double ScrollableHeight => Math.Max(0, s.Extent.Height - s.Viewport.Height);
            public double ScrollableWidth => Math.Max(0, s.Extent.Width - s.Viewport.Width);
            public double ViewportHeight => s.Viewport.Height;
            public double ViewportWidth => s.Viewport.Width;
            public double ExtentHeight => s.Extent.Height;
            public bool CanContentScroll { get => false; set { } }
            public void ScrollToVerticalOffset(double y) => s.Offset = s.Offset.WithY(Math.Clamp(y, 0, Math.Max(0, s.Extent.Height - s.Viewport.Height)));
            public void ScrollToHorizontalOffset(double x) => s.Offset = s.Offset.WithX(Math.Clamp(x, 0, Math.Max(0, s.Extent.Width - s.Viewport.Width)));
            public void ScrollToTop() => s.ScrollToHome();
            public void ScrollToBottom() => s.ScrollToEnd();
        }

        extension(MenuItem m)
        {
            public string InputGestureText { get => GetGesture(m); set => SetGesture(m, value); }
            public bool IsSubmenuOpen { get => m.IsSubMenuOpen; set => m.IsSubMenuOpen = value; }
            public bool IsCheckable { get => false; set { } }
            public bool StaysOpenOnClickCompat { get => m.StaysOpenOnClick; set => m.StaysOpenOnClick = value; }
        }

        /// <summary>The shortcut shown at a menu row's right edge: plain text, so any wording works.</summary>
        public static readonly AttachedProperty<string> GestureProperty = AvaloniaProperty.RegisterAttached<MenuItem, MenuItem, string>("Gesture", "");
        public static string GetGesture(MenuItem m) => m.GetValue(GestureProperty);
        public static void SetGesture(MenuItem m, string v) => m.SetValue(GestureProperty, v);

        extension(Rect)
        {
            public static Rect Empty => default;
            public static Rect Intersect(Rect a, Rect b) => a.Intersect(b);
        }


        extension(Rect r)
        {
            public bool IsEmpty => r.Width <= 0 || r.Height <= 0;
        }

        extension(Size s)
        {
            public bool IsEmpty => s.Width <= 0 && s.Height <= 0;
        }

        extension(Avalonia.Matrix m)
        {
            public double OffsetX => m.M31;
            public double OffsetY => m.M32;
        }

        /// <summary>WPF's Transform.Transform(point).</summary>
        public static Point Transform(this Avalonia.Media.Transform t, Point p) => p * t.Value;

        // Nothing to freeze here: these objects are only changed where the code means to.
        extension(Avalonia.Media.IBrush b) { public void Freeze() { } public bool IsFrozen => false; public bool CanFreeze => true; }
        extension(Pen p)
        {
            public void Freeze() { }
            public PenLineCap StartLineCap { get => p.LineCap; set => p.LineCap = value; }
            public PenLineCap EndLineCap { get => p.LineCap; set => p.LineCap = value; }
            public PenLineCap DashCap { get => p.LineCap; set { } }
        }
        extension(IPen p) { public Pen CloneCurrentValue() => new(p.Brush, p.Thickness, p.DashStyle, p.LineCap, p.LineJoin, p.MiterLimit); }
        extension(Geometry g) { public void Freeze() { } }
        extension(Drawing d) { public void Freeze() { } }
        extension(Avalonia.Media.IImage i) { public void Freeze() { } public bool IsFrozen => true; public bool CanFreeze => true; public double WidthOf => i.Size.Width; }
        extension(Avalonia.Media.Transform t) { public void Freeze() { } public bool IsFrozen => false; }
        extension(Avalonia.Media.Effect e) { public void Freeze() { } }

        extension(Avalonia.Controls.Shapes.Shape s)
        {
            public PenLineCap StrokeStartLineCap { get => s.StrokeLineCap; set => s.StrokeLineCap = value; }
            public PenLineCap StrokeEndLineCap { get => s.StrokeLineCap; set => s.StrokeLineCap = value; }
            public PenLineJoin StrokeLineJoinCompat { get => s.StrokeJoin; set => s.StrokeJoin = value; }
        }

        extension(Avalonia.Interactivity.RoutedEventArgs e) { public object? OriginalSource => e.Source; }
        extension(KeyEventArgs e)
        {
            public bool IsRepeat => Keyboard.IsRepeat;
            public Key SystemKey => e.Key;
        }

        // ------------------------------------------------ properties

        extension(AvaloniaProperty)
        {
            public static AvaloniaProperty Register(string name, Type type, Type owner, PropertyMetadata? meta = null) => Make(name, type, owner, meta, false);
            public static AvaloniaProperty RegisterAttached(string name, Type type, Type owner, PropertyMetadata? meta = null) => Make(name, type, owner, meta, true);
        }

        private static AvaloniaProperty Make(string name, Type type, Type owner, PropertyMetadata? meta, bool attached) =>
            (AvaloniaProperty)typeof(ElementExtensions).GetMethod(nameof(MakeT), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                .MakeGenericMethod(typeof(AvaloniaObject).IsAssignableFrom(owner) ? owner : typeof(Avalonia.Controls.Control), type).Invoke(null, [name, owner, meta, attached])!;

        private static AvaloniaProperty MakeT<TOwner, T>(string name, Type owner, PropertyMetadata? meta, bool attached) where TOwner : AvaloniaObject
        {
            T def = meta?.DefaultValue is T v ? v : default!;
#pragma warning disable AVP1001 // called from static fields only, through Make
            StyledProperty<T> p = attached
                ? AvaloniaProperty.RegisterAttached<TOwner, T>(name, owner, def)
                : AvaloniaProperty.Register<TOwner, T>(name, def);
#pragma warning restore AVP1001
            if (meta?.PropertyChangedCallback is { } changed) p.Changed.AddClassHandler<AvaloniaObject>((o, e) => changed(o, e));
            if (meta is FrameworkPropertyMetadata { Flags: var f } && f != 0)
                p.Changed.AddClassHandler<AvaloniaObject>((o, _) =>
                {
                    if (o is not Avalonia.Controls.Control c) return;
                    if (f.HasFlag(FrameworkPropertyMetadataOptions.AffectsMeasure)) c.InvalidateMeasure();
                    if (f.HasFlag(FrameworkPropertyMetadataOptions.AffectsArrange)) c.InvalidateArrange();
                    if (f.HasFlag(FrameworkPropertyMetadataOptions.AffectsRender)) c.InvalidateVisual();
                });
            return p;
        }

        // ------------------------------------------------ dispatcher

        extension(DispatcherOperation o) { public Task Task => o.GetTask(); }
        extension<T>(Avalonia.Threading.DispatcherOperation<T> o) { public Task<T> Task => o.GetTask(); }

        extension(Dispatcher d)
        {
            public object? BeginInvoke(Action a) { d.Post(a, DispatcherPriority.Normal); return null; }
            public object? BeginInvoke(DispatcherPriority p, Action a) { d.Post(a, p); return null; }
            public object? BeginInvoke(Action a, DispatcherPriority p) { d.Post(a, p); return null; }
            public bool HasShutdownStarted => VlcRedesign.Platform.Lifetime.Closing;
        }
    }
}

namespace VlcRedesign
{
    public static class SizeExtensions
    {
        extension(Size) { public static Size Empty => default; }
    }
}
