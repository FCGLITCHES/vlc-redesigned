using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.CompilerServices;
using System.ComponentModel;
using System.Windows.Threading;
using System.Windows.Media.Effects;

namespace VlcRedesign.Controls;

/// <summary>
/// Building blocks of the Figma side panels (frame 061 "Controls" and the setting components 063/064/072/091/092),
/// built in code so each panel can be assembled from live player state.
/// </summary>
public static class Kit
{
    public static readonly Brush PanelFill = Frozen("#F20E0E0E");   // #0E0E0E @ 95%
    public static readonly Brush HeaderFill = Frozen("#090909");
    public static readonly Brush Field = Frozen("#090909");
    public static readonly Brush FieldStroke = Frozen("#191919");
    public static readonly Brush Raised = Frozen("#191919");
    public static readonly Brush RowHover = Frozen("#1F1F1F");
    public static readonly Brush Divider = Frozen("#191919");
    // The accent follows Settings > Accent color (SetAccent), so these stay unfrozen and change in place. Never freeze
    // them or anything holding them (a frozen Pen freezes its brush).
    public static readonly SolidColorBrush AccentDim = new(Color.FromRgb(0x37, 0x1F, 0x06));
    public static readonly SolidColorBrush AccentKnob = new(Color.FromRgb(0xAB, 0x63, 0x14));
    public static readonly SolidColorBrush Accent = new(Color.FromRgb(0xD3, 0x79, 0x18));
    public static readonly SolidColorBrush AccentWash = new(Color.FromArgb(0x40, 0xD3, 0x79, 0x18));
    public static readonly Brush KnobOff = Frozen("#404040");
    public static readonly Brush TestFill = Frozen("#1A1611");
    public static readonly Brush Tick = Frozen("#2A2A2A");
    public static readonly Brush Fg1 = Frozen("#969696");
    public static readonly Brush Fg2 = Frozen("#8F8F8F");
    public static readonly Brush Fg3 = Frozen("#6B6B6B");
    public static readonly Brush Hover = Frozen("#0FFFFFFF");
    public static readonly FontFamily Inter = Services.SystemFeatures.Inter();
    private static readonly FontFamily SystemUi = new(Services.SystemFeatures.SystemFont);

    /// <summary>
    /// Inter for text it covers. Hebrew and Arabic names (common in the library) go straight to Segoe UI: Inter has no
    /// glyphs for them, and WPF's per-character fallback out of an embedded font made each such row label cost 10-14 ms
    /// to lay out instead of ~1 ms. The fallback drew those glyphs from the system fonts anyway.
    /// </summary>
    public static FontFamily FontFor(string? text)
    {
        if (text != null)
            foreach (char c in text)
                if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF') return SystemUi;
        return Inter;
    }

    /// <summary>
    /// Recolours the accent everywhere: the Kit brushes change in place and the XAML accent resources (used through
    /// DynamicResource) are replaced. The knob and the dim fill keep the Figma ratios to the accent (#AB6314 and #371F06
    /// are #D37918 at 81% and 26%).
    /// </summary>
    public static void SetAccent(string? hex)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex ?? "")!; }
        catch (Exception e) when (e is FormatException or NotSupportedException or NullReferenceException) { return; }
        c = Color.FromRgb(c.R, c.G, c.B);
        // On light surfaces the accent is just as bright: the knob has no darker shade and the dim fill is a pale one.
        var dim = Tone.Light ? Tint(c, 0.2) : Scale(c, 0.26);
        Accent.Color = c;
        AccentKnob.Color = Tone.Light ? c : Scale(c, 0.81);
        AccentDim.Color = dim;
        AccentWash.Color = Color.FromArgb(0x40, c.R, c.G, c.B);
        if (Application.Current is { } app)
        {
            app.Resources["Brush.Accent.Main"] = Frozen(c);
            app.Resources["Brush.BG.AccentBright"] = Frozen(dim);
        }
    }

    private static Color Tint(Color c, double f) =>
        Color.FromRgb((byte)(255 - (255 - c.R) * f), (byte)(255 - (255 - c.G) * f), (byte)(255 - (255 - c.B) * f));

    private static Color Scale(Color c, double f) =>
        Color.FromRgb((byte)Math.Round(c.R * f), (byte)Math.Round(c.G * f), (byte)Math.Round(c.B * f));

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>A colour of the dark design, turned for the light theme when that is on.</summary>
    public static Brush Frozen(string hex) => Frozen(Tone.Of(hex));

    /// <summary>Exactly this colour in any theme (a swatch).</summary>
    public static Brush Exact(string hex) => Frozen((Color)ColorConverter.ConvertFromString(hex)!);

    public static TextBlock Text(string text, double size = 14, Brush? fg = null, FontWeight? weight = null)
    {
        var t = new TextBlock
        {
            Text = text,
            FontFamily = FontFor(text),
            FontSize = size,
            Foreground = fg ?? Fg3,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = weight ?? FontWeights.Normal,
        };
        TextOptions.SetTextFormattingMode(t, TextFormattingMode.Ideal);
        return t;
    }

    public static SvgIcon Icon(string glyph, double size = 24) => new() { Glyph = glyph, Width = size, Height = size };

    /// <summary>A clickable area with the Figma "Icon Wrapper" hover (rgba(255,255,255,.06), radius 4).</summary>
    public static Border Clickable(UIElement content, Action? click, double radius = 4, Brush? hover = null, string? tip = null)
    {
        var b = new Border { Child = content, Background = Brushes.Transparent, CornerRadius = new CornerRadius(radius), ToolTip = tip };
        if (click == null) return b;
        b.Cursor = Cursors.Hand;
        KeyboardAction(b, click);
        var fill = hover ?? Hover;
        b.MouseEnter += (_, _) => b.Background = fill;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    public static Border IconButton(string glyph, Action click, string? tip = null) =>
        Clickable(Icon(glyph), click, tip: tip);

    internal static void KeyboardAction(Border control, Action click)
    {
        control.Focusable = true;
        control.FocusVisualStyle = (Style)Application.Current.FindResource("ActionFocusCue");
        System.Windows.Automation.AutomationProperties.SetAutomationId(control, "Action");
        control.KeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            if (!e.IsRepeat && control.IsEnabled) click();
        };
    }

    /// <summary>Section title ("Defaults", "Synchronization"…): Inter 16, #969696.</summary>
    public static TextBlock Title(string text) => Text(text, 16, Fg1);

    public static Border Rule() => new() { Height = 1, Background = Divider };

    /// <summary>Label on the left, control right-aligned at the panel's 20px inset.</summary>
    public static Grid Row(string label, FrameworkElement? control, double height)
    {
        var g = new Grid { Height = height };
        g.Children.Add(Text(label));
        if (control != null)
        {
            control.HorizontalAlignment = HorizontalAlignment.Right;
            control.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(control);
        }
        return g;
    }

    // ------------------------------------------------------------------ toggle (064)

    /// <summary>Figma "Toggle": 68x32 #090909 r6; off = #404040 knob left + "OFF"; on = #AB6314 knob right on #371F06.</summary>
    public static FrameworkElement Toggle(bool value, Action<bool> changed)
    {
        var knob = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(3) };
        var pad = new Border { Width = 33, Height = 26, CornerRadius = new CornerRadius(3) };
        var label = Text("", 12);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        pad.Child = label;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(knob);
        row.Children.Add(pad);
        var root = new Border
        {
            Width = 68, Height = 32, CornerRadius = new CornerRadius(6), Background = Field, Padding = new Thickness(3),
            Child = row, Cursor = Cursors.Hand,
        };

        void Apply()
        {
            Grid.SetColumn(knob, value ? 2 : 0);
            Grid.SetColumn(pad, value ? 0 : 2);
            knob.Background = value ? AccentKnob : KnobOff;
            pad.Background = value ? AccentDim : Raised;
            label.Text = value ? "ON" : "OFF";
            label.Foreground = value ? AccentKnob : Fg3;
        }

        Apply();
        void Flip()
        {
            value = !value;
            VlcRedesign.Services.Diagnostics.Note("toggle " + System.Windows.Automation.AutomationProperties.GetName(root) + "=" + value);
            Apply();
            changed(value);
        }
        root.MouseLeftButtonUp += (_, e) => { e.Handled = true; Flip(); };
        KeyboardAction(root, Flip);
        return root;
    }

    // ------------------------------------------------------------------ value box

    /// <summary>Figma "text input": 134.5x30.5, #090909, 1px #191919, r5, Inter 14 #8F8F8F. Enter / focus loss commits.</summary>
    public static TextBox ValueBox(string text, Action<string>? commit, double width = 135, double height = 31, bool stroke = true)
    {
        var box = new TextBox
        {
            Text = text,
            Width = width,
            Height = height,
            FontFamily = Inter,
            FontSize = 14,
            Foreground = Fg2,
            CaretBrush = Accent,
            SelectionBrush = Accent,
            SelectionOpacity = 0.35,
            IsReadOnly = commit == null,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var template = new ControlTemplate(typeof(TextBox));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Field);
        border.SetValue(Border.BorderBrushProperty, stroke ? FieldStroke : Field);
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetValue(Border.PaddingProperty, new Thickness(10, 0, 8, 0));
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        border.AppendChild(host);
        template.VisualTree = border;
        box.Template = template;
        if (commit != null)
        {
            string last = text;
            void Commit()
            {
                if (box.Text == last) return;
                last = box.Text;
                commit(box.Text);
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { box.Text = last; Keyboard.ClearFocus(); e.Handled = true; }
            };
            box.LostKeyboardFocus += (_, _) => Commit();
        }
        return box;
    }

    // ------------------------------------------------------------------ segmented (072)

    /// <summary>Figma "Values": #090909 r6 tray, 2px inset, #191919 r4 segments, selected #371F06 with accent text.</summary>
    public static FrameworkElement Segmented(IReadOnlyList<string> options, int selected, Action<int> changed, double height = 44)
    {
        var grid = new UniformGrid { Rows = 1 };
        var items = new List<(Border B, TextBlock T)>();
        for (int i = 0; i < options.Count; i++)
        {
            int index = i;
            var t = Text(options[i]);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new Border
            {
                CornerRadius = new CornerRadius(4), Child = t, Cursor = Cursors.Hand,
                Margin = new Thickness(i == 0 ? 0 : 1, 0, i == options.Count - 1 ? 0 : 1, 0),
            };
            void Pick()
            {
                selected = index;
                Apply();
                changed(index);
            }
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Pick(); };
            KeyboardAction(b, Pick);
            items.Add((b, t));
            grid.Children.Add(b);
        }

        void Apply()
        {
            for (int i = 0; i < items.Count; i++)
            {
                items[i].B.Background = i == selected ? AccentDim : Raised;
                items[i].T.Foreground = i == selected ? Accent : Fg3;
            }
        }

        Apply();
        return new Border { Height = height, Background = Field, CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Child = grid };
    }

    // ------------------------------------------------------------------ dropdown (091)

    /// <summary>Figma "Dropdown": #090909 r6 frame around a #191919 r4 option with a chevron; opens an option list.</summary>
    public static FrameworkElement Dropdown(IReadOnlyList<string> options, int selected, Action<int> changed, double width = 220,
        double height = 48)
    {
        var label = Text(selected >= 0 && selected < options.Count ? options[selected] : "", 14, Fg2);
        var chevron = Icon("ui-chevron-down");
        chevron.HorizontalAlignment = HorizontalAlignment.Right;
        var inner = new Grid();
        inner.Children.Add(label);
        inner.Children.Add(chevron);
        label.Margin = new Thickness(0, 0, 30, 0);
        var face = new Border
        {
            Background = Raised, CornerRadius = new CornerRadius(4), Padding = new Thickness(14, 0, 12, 0), Child = inner,
        };
        var root = new Border
        {
            Width = width, Height = height, Background = Field, CornerRadius = new CornerRadius(6), Padding = new Thickness(2),
            Child = face, Cursor = Cursors.Hand,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(root, "Dropdown");
        if (double.IsNaN(width)) root.ClearValue(FrameworkElement.WidthProperty);
        root.MouseEnter += (_, _) => face.Background = RowHover;
        root.MouseLeave += (_, _) => face.Background = Raised;
        void Open() => TogglePopup(root, () =>
            {
                var list = OptionList(options.Select((o, i) => (o, i == selected)).ToList(), root.ActualWidth, i =>
                {
                    selected = i;
                    label.Text = options[i];
                    changed(i);
                });
                list.PlacementTarget = root;
                list.Placement = PlacementMode.Bottom;
                list.HorizontalOffset = -16;
                list.VerticalOffset = -6 + 4;
                return list;
            });
        root.MouseLeftButtonUp += (_, e) => { e.Handled = true; Open(); };
        KeyboardAction(root, Open);
        System.Windows.Automation.AutomationProperties.SetAutomationId(root, "Dropdown");
        return root;
    }

    private sealed class PopupState
    {
        public Func<bool>? IsOpen;
        public Action? Close;
        public DateTime ClosedAt;
        /// <summary>The list closed on a press over its own anchor: the release that follows must not reopen it.</summary>
        public bool ClosedByAnchor;
    }

    private static readonly ConditionalWeakTable<object, PopupState> PopupStates = new();

    /// <summary>
    /// Opens the popup built by <paramref name="open"/> from <paramref name="anchor"/>, or closes it if it is already open.
    /// Light-dismiss popups close on the mouse-down of the very click that targets their anchor, before the anchor sees
    /// the click; that close is remembered (by where the pointer was, however long the button is held) so the release
    /// on the anchor doesn't reopen it.
    /// </summary>
    public static void TogglePopup(object anchor, Func<Popup> open) => Toggle(anchor, () =>
    {
        var popup = open();
        return (popup, Popup.IsOpenProperty);
    });

    /// <inheritdoc cref="TogglePopup(object, Func{Popup})"/>
    public static void ToggleMenu(object anchor, Func<ContextMenu> open) => Toggle(anchor, () =>
    {
        var menu = open();
        return (menu, ContextMenu.IsOpenProperty);
    });

    /// <summary>Whether the popup or menu last opened from <paramref name="anchor"/> is showing.</summary>
    public static bool IsPopupOpen(object anchor) => PopupStates.TryGetValue(anchor, out var st) && st.IsOpen?.Invoke() == true;

    private static void Toggle(object anchor, Func<(DependencyObject Popup, DependencyProperty IsOpen)> open)
    {
        if (!PopupStates.TryGetValue(anchor, out var st))
        {
            st = new PopupState();
            PopupStates.Add(anchor, st);
            // After the release has been handled (whether or not the anchor acted on it), the remembered close is spent.
            if (anchor is UIElement el)
                el.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) =>
                    el.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => st.ClosedByAnchor = false)), true);
        }
        if (st.IsOpen?.Invoke() == true) { st.Close?.Invoke(); return; }
        if (st.ClosedByAnchor || (DateTime.UtcNow - st.ClosedAt).TotalMilliseconds < 300)
        {
            st.ClosedByAnchor = false;
            st.ClosedAt = default;
            return;
        }
        var (popup, isOpen) = open();
        st.IsOpen = () => (bool)popup.GetValue(isOpen);
        st.Close = () => popup.SetValue(isOpen, false);
        // IsOpen changes synchronously on the closing press; the Closed event can come later than the release.
        var descriptor = DependencyPropertyDescriptor.FromProperty(isOpen, popup.GetType());
        EventHandler? changed = null;
        changed = (_, _) =>
        {
            if ((bool)popup.GetValue(isOpen)) return;
            descriptor.RemoveValueChanged(popup, changed);
            st.ClosedAt = DateTime.UtcNow;
            st.ClosedByAnchor = Mouse.LeftButton == MouseButtonState.Pressed && anchor is UIElement { IsVisible: true } a
                && new Rect(a.RenderSize).Contains(Mouse.GetPosition(a));
        };
        descriptor.AddValueChanged(popup, changed);
        popup.SetValue(isOpen, true);
    }

    /// <summary>Open Figma "Dropdown" list: #191919 r6 panel, 44px rows, selected row #1F1F1F with an accent check.</summary>
    public static Popup OptionList(IReadOnlyList<(string Text, bool Selected)> options, double width, Action<int> picked,
        IReadOnlyList<string?>? glyphs = null, double rowHeight = 44)
    {
        var stack = new StackPanel();
        var popup = new Popup { AllowsTransparency = true, StaysOpen = false, PopupAnimation = PopupAnimation.Fade };
        for (int i = 0; i < options.Count; i++)
        {
            int index = i;
            var row = new Grid { Height = rowHeight };
            var t = Text(options[i].Text, 14, Fg2);
            t.Margin = new Thickness(14, 0, 40, 0);
            if (glyphs != null && i < glyphs.Count && glyphs[i] is { } g)
            {
                var icon = Icon(g, 20);
                icon.HorizontalAlignment = HorizontalAlignment.Left;
                icon.Margin = new Thickness(14, 0, 0, 0);
                row.Children.Add(icon);
                t.Margin = new Thickness(44, 0, 40, 0);
                t.Foreground = options[i].Selected ? Fg2 : Fg3;
            }
            row.Children.Add(t);
            if (options[i].Selected)
            {
                var check = Icon("ui-check-active");
                check.HorizontalAlignment = HorizontalAlignment.Right;
                check.Margin = new Thickness(0, 0, 14, 0);
                row.Children.Add(check);
            }
            var b = new Border { CornerRadius = new CornerRadius(4), Child = row, Cursor = Cursors.Hand };
            b.Background = options[i].Selected ? RowHover : Brushes.Transparent;
            bool sel = options[i].Selected;
            b.MouseEnter += (_, _) => b.Background = RowHover;
            b.MouseLeave += (_, _) => b.Background = sel ? RowHover : Brushes.Transparent;
            b.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                popup.IsOpen = false;
                picked(index);
            };
            stack.Children.Add(b);
        }
        var scroll = new ScrollViewer
        {
            Content = stack, MaxHeight = 44 * 8 + 4, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Style = (Style)Application.Current.FindResource("PanelScroll"),
        };
        popup.Child = new Border
        {
            Margin = new Thickness(16, 6, 16, 26), Width = Math.Max(120, width), Background = Raised,
            CornerRadius = new CornerRadius(6), Padding = new Thickness(2), Child = scroll,
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 8, Direction = 270, Opacity = 0.46 },
        };
        return popup;
    }

    // ------------------------------------------------------------------ buttons

    /// <summary>Figma "Button" (063): full-width 32px #090909 r4 bar, optional 24px icon, Inter 14 #6B6B6B.</summary>
    public static Border WideButton(string text, string? glyph, Action click, double height = 32)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (glyph != null)
        {
            var icon = Icon(glyph);
            icon.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(icon);
        }
        row.Children.Add(Text(text));
        var b = Clickable(row, click, 4, Raised);
        b.Height = height;
        b.Background = Field;
        b.MouseLeave += (_, _) => b.Background = Field;
        return b;
    }

    /// <summary>A 48px #090909 r6 bar with a label and a trailing chevron ("Expand Settings", "Default Preset").</summary>
    public static Border ChevronBar(string text, string chevron, Action click, double height = 48, Brush? fg = null)
    {
        var g = new Grid();
        var t = Text(text, 14, fg ?? Fg3);
        g.Children.Add(t);
        var c = Icon(chevron);
        c.HorizontalAlignment = HorizontalAlignment.Right;
        g.Children.Add(c);
        var b = Clickable(g, click, 6, Raised);
        b.Height = height;
        b.Padding = new Thickness(16, 0, 14, 0);
        b.Background = Field;
        b.MouseLeave += (_, _) => b.Background = Field;
        return b;
    }

    /// <summary>Colour field: value box with a 22px swatch.</summary>
    public static FrameworkElement ColorBox(string hex, Action<string> commit)
    {
        var swatch = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 4, 0), BorderBrush = Tone.Light ? Fg3 : Brushes.White, BorderThickness = new Thickness(1),
        };
        void Paint(string h)
        {
            try { swatch.Background = Exact(h); } catch (FormatException) { }
        }
        Paint(hex);
        var box = ValueBox(hex, v =>
        {
            var h = v.Trim().StartsWith('#') ? v.Trim() : "#" + v.Trim();
            if (h.Length == 7 && int.TryParse(h[1..], System.Globalization.NumberStyles.HexNumber, null, out _))
            {
                Paint(h);
                commit(h.ToUpperInvariant());
            }
        });
        var g = new Grid { Width = box.Width, HorizontalAlignment = HorizontalAlignment.Right };
        g.Children.Add(box);
        g.Children.Add(swatch);
        return g;
    }
}
