using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using AvPlacement = Avalonia.Controls.PlacementMode;

namespace System.Windows
{
    /// <summary>A style: a control theme from Themes/, or setters put together in code.</summary>
    public sealed class Style
    {
        private ControlTheme? _theme;
        public Style(Type target, Style? basedOn = null) => (TargetType, BasedOn) = (target, basedOn);
        internal Style(ControlTheme theme) => (_theme, TargetType) = (theme, theme.TargetType!);
        public Type TargetType { get; }
        public Style? BasedOn { get; }
        public List<Setter> Setters { get; } = [];

        internal ControlTheme ToTheme()
        {
            if (_theme != null) return _theme;
            _theme = new ControlTheme(TargetType) { BasedOn = BasedOn?.ToTheme() };
            foreach (var s in Setters) _theme.Setters.Add(new Avalonia.Styling.Setter(s.Property, s.Value));
            return _theme;
        }

        /// <summary>For elements without a template (text): the setters as plain values.</summary>
        internal void ApplyTo(Avalonia.Controls.Control c)
        {
            foreach (var s in ToTheme().Setters.OfType<Avalonia.Styling.Setter>()) if (s.Property != null) c.SetValue(s.Property, s.Value, BindingPriority.Style);
        }
    }

    public sealed class Setter(AvaloniaProperty property, object? value) { public AvaloniaProperty Property => property; public object? Value => value; }

    /// <summary>One element of a template built in code.</summary>
    public sealed class FrameworkElementFactory(Type type, string? name = null)
    {
        private readonly List<(AvaloniaProperty P, object? V)> _set = [];
        private readonly List<FrameworkElementFactory> _children = [];
        public void SetValue(AvaloniaProperty p, object? v) => _set.Add((p, v));
        public void AppendChild(FrameworkElementFactory f) => _children.Add(f);

        internal Avalonia.Controls.Control Build(INameScope scope)
        {
            var c = (Avalonia.Controls.Control)Activator.CreateInstance(type)!;
            foreach (var (p, v) in _set) c.SetValue(p, v);
            if (name == "PART_ContentHost" && c is ScrollViewer host) TextHost(host, scope);
            else if (name != null) { c.Name = name; scope.Register(name, c); }
            foreach (var child in _children)
                switch (c)
                {
                    case Avalonia.Controls.Decorator d: d.Child = child.Build(scope); break;
                    case Avalonia.Controls.Panel p: p.Children.Add(child.Build(scope)); break;
                    case ContentControl cc: cc.Content = child.Build(scope); break;
                }
            return c;
        }

        /// <summary>WPF puts a text box's text in this scroll viewer by itself; Avalonia's text box looks for two named parts.</summary>
        private static void TextHost(ScrollViewer host, INameScope scope)
        {
            host.Name = "PART_ScrollViewer";
            scope.Register(host.Name, host);
            // WPF keeps the caret clear of the edge by two pixels.
            var text = new TextPresenter { Name = "PART_TextPresenter", Margin = new Thickness(2, 0) };
            scope.Register(text.Name, text);
            void Same(AvaloniaProperty to, AvaloniaProperty from, BindingMode mode = BindingMode.Default) => text.Bind(to, new TemplateBinding(from) { Mode = mode });
            Same(TextPresenter.TextProperty, TextBox.TextProperty, BindingMode.TwoWay);
            Same(TextPresenter.CaretIndexProperty, TextBox.CaretIndexProperty, BindingMode.TwoWay);
            Same(TextPresenter.SelectionStartProperty, TextBox.SelectionStartProperty, BindingMode.TwoWay);
            Same(TextPresenter.SelectionEndProperty, TextBox.SelectionEndProperty, BindingMode.TwoWay);
            Same(TextPresenter.TextAlignmentProperty, TextBox.TextAlignmentProperty);
            Same(TextPresenter.TextWrappingProperty, TextBox.TextWrappingProperty);
            Same(TextPresenter.LineHeightProperty, TextBox.LineHeightProperty);
            Same(TextPresenter.PasswordCharProperty, TextBox.PasswordCharProperty);
            Same(TextPresenter.RevealPasswordProperty, TextBox.RevealPasswordProperty);
            Same(TextPresenter.SelectionBrushProperty, TextBox.SelectionBrushProperty);
            Same(TextPresenter.SelectionForegroundBrushProperty, TextBox.SelectionForegroundBrushProperty);
            Same(TextPresenter.CaretBrushProperty, TextBox.CaretBrushProperty);
            Same(Avalonia.Layout.Layoutable.HorizontalAlignmentProperty, TextBox.HorizontalContentAlignmentProperty);
            Same(Avalonia.Layout.Layoutable.VerticalAlignmentProperty, TextBox.VerticalContentAlignmentProperty);
            host.Content = text;
        }
    }
}

namespace System.Windows.Controls
{
    public class ControlTemplate(Type? target = null) : IControlTemplate
    {
        public Type? TargetType => target;
        public FrameworkElementFactory? VisualTree { get; set; }
        public TemplateResult<Avalonia.Controls.Control>? Build(TemplatedControl param)
        {
            var scope = new NameScope();
            return new(VisualTree!.Build(scope), scope);
        }
    }

    /// <summary>What the text and password boxes share.</summary>
    public abstract class TextBoxBase : Avalonia.Controls.TextBox
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TextBox);
        protected TextBoxBase() => SelectionForegroundBrush = null;
        /// <summary>WPF fades the selection; the brush carries that here.</summary>
        public static readonly StyledProperty<double> SelectionOpacityProperty = AvaloniaProperty.Register<TextBoxBase, double>(nameof(SelectionOpacity), 1);
        public double SelectionOpacity { get => GetValue(SelectionOpacityProperty); set => SetValue(SelectionOpacityProperty, value); }
        private void Fade()
        {
            if (SelectionOpacity < 1 && SelectionBrush is ISolidColorBrush { Opacity: 1 } b) SelectionBrush = new SolidColorBrush(b.Color, SelectionOpacity);
        }
        public ScrollBarVisibility VerticalScrollBarVisibility { get => ScrollViewer.GetVerticalScrollBarVisibility(this); set => ScrollViewer.SetVerticalScrollBarVisibility(this, value); }
        public ScrollBarVisibility HorizontalScrollBarVisibility { get => ScrollViewer.GetHorizontalScrollBarVisibility(this); set => ScrollViewer.SetHorizontalScrollBarVisibility(this, value); }
        public void Select(int start, int length) { SelectionStart = start; SelectionEnd = start + length; }
        public void ScrollToEnd() => CaretIndex = Text.Length;
        /// <summary>Never null, as in WPF.</summary>
        public new string Text { get => base.Text ?? ""; set => base.Text = value; }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == SelectionBrushProperty || e.Property == SelectionOpacityProperty) Fade();
        }
    }

    public class TextBox : TextBoxBase;

    public sealed class PasswordBox : TextBoxBase
    {
        public PasswordBox()
        {
            PasswordChar = '\u2022';
            TextChanged += (_, _) => PasswordChanged?.Invoke(this, new RoutedEventArgs());
        }
        public string Password { get => Text; set => Text = value; }
        public event RoutedEventHandler? PasswordChanged;
    }

    public static class ToolTipService
    {
        public static void SetInitialShowDelay(Avalonia.Controls.Control c, int ms) => Avalonia.Controls.ToolTip.SetShowDelay(c, ms);
        public static void SetShowDuration(Avalonia.Controls.Control c, int ms) { }
        public static void SetPlacement(Avalonia.Controls.Control c, Primitives.PlacementMode p) => Avalonia.Controls.ToolTip.SetPlacement(c, Primitives.Places.Of(p));
        public static void SetShowOnDisabled(Avalonia.Controls.Control c, bool on) => Avalonia.Controls.ToolTip.SetShowOnDisabled(c, on);
    }

    /// <summary>A menu that opens by setting IsOpen, next to its target.</summary>
    public class ContextMenu : Avalonia.Controls.ContextMenu
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.ContextMenu);
        public static new readonly StyledProperty<bool> IsOpenProperty = AvaloniaProperty.Register<ContextMenu, bool>("IsShown");
        private Primitives.PlacementMode _place = Primitives.PlacementMode.Bottom;
        private bool _live;

        public ContextMenu()
        {
            WindowManagerAddShadowHint = false;
            Focusable = true;
            FocusAdorner = null;
            Opened += (_, _) => { _live = true; Shown.Add(this); };
            Closed += (_, _) => { _live = false; Shown.Remove(this); SetCurrentValue(IsOpenProperty, false); };
        }

        private static readonly List<ContextMenu> Shown = [];

        /// <summary>A menu item runs before its menu closes here. One that waits for a dialog would leave the menu standing behind it.</summary>
        internal static void CloseAll() { foreach (var menu in Shown.ToArray()) menu.Close(); }

        public new bool IsOpen { get => GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }
        public bool StaysOpen { get => false; set { } }
        public bool HasDropShadow { get => false; set { } }
        public new Primitives.PlacementMode Placement { get => _place; set { _place = value; base.Placement = Primitives.Places.Of(value); } }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property != IsOpenProperty) return;
            if (!IsOpen) { if (_live) Close(); return; }
            var target = PlacementTarget ?? VlcRedesign.Platform.Lifetime.Main;
            if (target != null && !_live) Open(target);
        }
    }
}

namespace System.Windows.Controls.Primitives
{
    public enum PlacementMode { Absolute, Relative, Bottom, Center, Right, AbsolutePoint, RelativePoint, Mouse, MousePoint, Left, Top, Custom }
    public enum PopupAnimation { None, Fade, Slide, Scroll }

    internal static class Places
    {
        // WPF lines a popup up with its target's left (or top) edge.
        public static AvPlacement Of(PlacementMode p) => p switch
        {
            PlacementMode.Top => AvPlacement.TopEdgeAlignedLeft,
            PlacementMode.Left => AvPlacement.LeftEdgeAlignedTop,
            PlacementMode.Right => AvPlacement.RightEdgeAlignedTop,
            PlacementMode.Center => AvPlacement.Center,
            PlacementMode.Mouse or PlacementMode.MousePoint or PlacementMode.AbsolutePoint => AvPlacement.Pointer,
            _ => AvPlacement.BottomEdgeAlignedLeft,
        };
    }

    public class Popup : Avalonia.Controls.Primitives.Popup
    {
        private PlacementMode _place = PlacementMode.Bottom;
        private bool _lent;

        public Popup()
        {
            WindowManagerAddShadowHint = false;
            OverlayDismissEventPassThrough = true;
            base.Placement = AvPlacement.BottomEdgeAlignedLeft;
        }
        public bool AllowsTransparency { get; set; }
        public PopupAnimation PopupAnimation { get; set; }
        public bool StaysOpen { get => !IsLightDismissEnabled; set => IsLightDismissEnabled = !value; }
        public new PlacementMode Placement
        {
            get => _place;
            set
            {
                _place = value;
                if (value == PlacementMode.Relative)
                {
                    // From the target's top left corner.
                    base.Placement = AvPlacement.AnchorAndGravity;
                    PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
                    PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
                }
                else base.Placement = Places.Of(value);
            }
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
        {
            // A popup made in code hangs in no tree; its target lends it one, for styles and fonts.
            if (e.Property == IsOpenProperty && IsOpen && Parent == null && PlacementTarget is { } t) { ((ISetLogicalParent)this).SetParent(t); _lent = true; }
            base.OnPropertyChanged(e);
            if (e.Property == IsOpenProperty && !IsOpen && _lent)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!IsOpen && _lent) { _lent = false; ((ISetLogicalParent)this).SetParent(null); } });
        }
    }
}

namespace System.Windows.Documents
{
    /// <summary>A link inside a run of text.</summary>
    public sealed class Hyperlink : Avalonia.Controls.Documents.InlineUIContainer
    {
        private readonly TextBlock _text;
        public Hyperlink(Avalonia.Controls.Documents.Run run)
        {
            _text = new TextBlock { Text = run.Text, TextDecorations = Avalonia.Media.TextDecorations.Underline };
            _text.PointerReleased += (_, e) => { e.Handled = true; Click?.Invoke(this, new RoutedEventArgs()); };
            Child = _text;
            // On the line's own baseline: Inter's letters stand 0.97 of their size below the top of the line.
            void Stand() => _text.SetValue(TextBlock.BaselineOffsetProperty, _text.FontSize * 0.96875);
            _text.PropertyChanged += (_, e) => { if (e.Property == TextBlock.FontSizeProperty) Stand(); };
            Stand();
        }
        public event RoutedEventHandler? Click;
        public new IBrush? Foreground { get => _text.Foreground; set => _text.Foreground = value; }
        public Avalonia.Input.Cursor? Cursor { get => _text.Cursor; set => _text.Cursor = value; }
        public object? ToolTip { get => Avalonia.Controls.ToolTip.GetTip(_text); set => Avalonia.Controls.ToolTip.SetTip(_text, value); }
    }
}

namespace System.ComponentModel
{
    /// <summary>Watches one property of one object.</summary>
    public sealed class DependencyPropertyDescriptor
    {
        private readonly AvaloniaProperty _property;
        private static readonly List<(WeakReference<AvaloniaObject> O, AvaloniaProperty P, EventHandler H, EventHandler<AvaloniaPropertyChangedEventArgs> Real)> On = [];
        private DependencyPropertyDescriptor(AvaloniaProperty p) => _property = p;
        public static DependencyPropertyDescriptor FromProperty(AvaloniaProperty p, Type t) => new(p);
        public void AddValueChanged(object o, EventHandler h)
        {
            var on = (AvaloniaObject)o;
            EventHandler<AvaloniaPropertyChangedEventArgs> real = (s, e) => { if (e.Property == _property) h(s, EventArgs.Empty); };
            on.PropertyChanged += real;
            On.RemoveAll(x => !x.O.TryGetTarget(out _));
            On.Add((new(on), _property, h, real));
        }
        public void RemoveValueChanged(object o, EventHandler h)
        {
            int i = On.FindIndex(x => x.O.TryGetTarget(out var t) && ReferenceEquals(t, o) && x.P == _property && x.H == h);
            if (i < 0) return;
            ((AvaloniaObject)o).PropertyChanged -= On[i].Real;
            On.RemoveAt(i);
        }
    }
}
