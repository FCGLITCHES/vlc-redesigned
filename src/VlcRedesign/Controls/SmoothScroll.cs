using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VlcRedesign.Controls;

/// <summary>
/// Wheel scrolling that glides to where the notches point instead of jumping 48 px per notch. The same distance per
/// notch as before; each frame moves a time-based share of the way left, so a slow frame never makes it lurch. The
/// per-frame hook is on only while some list is still moving.
/// </summary>
public static class SmoothScroll
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SmoothScroll), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private const double PixelsPerNotch = 48;   // WPF's own step: 3 lines of 16 px
    private const double TimeConstantMs = 55;   // ~95% of the way in 3 time constants

    private sealed class Glide
    {
        public double Target, LastSet;
        public TimeSpan LastTick;
    }

    private static readonly ConditionalWeakTable<ScrollViewer, Glide> Glides = new();
    private static readonly List<ScrollViewer> Moving = [];
    private static bool _hooked;

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;
        sv.PreviewMouseWheel -= OnWheel;
        if ((bool)e.NewValue) sv.PreviewMouseWheel += OnWheel;
    }

    private static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var sv = (ScrollViewer)sender;
        if (e.Handled || sv.CanContentScroll || sv.ScrollableHeight <= 0 || Keyboard.Modifiers != ModifierKeys.None) return;
        if (HandledInside(e.OriginalSource as DependencyObject, sv)) return;
        e.Handled = true;

        var g = Glides.GetOrCreateValue(sv);
        bool moving = Moving.Contains(sv);
        double from = moving ? g.Target : sv.VerticalOffset;
        g.Target = Math.Clamp(from - e.Delta / 120.0 * PixelsPerNotch, 0, sv.ScrollableHeight);
        if (moving) return;
        if (Math.Abs(g.Target - sv.VerticalOffset) < 0.5) return;
        g.LastSet = sv.VerticalOffset;
        g.LastTick = TimeSpan.Zero;
        Moving.Add(sv);
        if (!_hooked) { CompositionTarget.Rendering += OnFrame; _hooked = true; }
    }

    // Something under the pointer scrolls or takes the wheel itself (a nested list, the volume meter): leave it be.
    private static bool HandledInside(DependencyObject? d, ScrollViewer outer)
    {
        while (d != null && d != outer)
        {
            if (d is VolumeMeter) return true;
            if (d is ScrollViewer inner && (inner.ScrollableHeight > 0 || GetIsEnabled(inner))) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private static void OnFrame(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        for (int i = Moving.Count - 1; i >= 0; i--)
        {
            var sv = Moving[i];
            var g = Glides.GetOrCreateValue(sv);
            // Gone, or moved by something else (thumb drag, keys, a page jump): that wins.
            if (!sv.IsLoaded || Math.Abs(sv.VerticalOffset - g.LastSet) > 1) { Moving.RemoveAt(i); continue; }
            g.Target = Math.Min(g.Target, sv.ScrollableHeight);
            double dt = g.LastTick == TimeSpan.Zero ? 16.7 : Math.Clamp((now - g.LastTick).TotalMilliseconds, 1, 100);
            g.LastTick = now;
            double cur = sv.VerticalOffset;
            double next = cur + (g.Target - cur) * (1 - Math.Exp(-dt / TimeConstantMs));
            // Whole device pixels keep text sharp while it moves.
            double scale = VisualTreeHelper.GetDpi(sv).DpiScaleY;
            next = Math.Round(next * scale) / scale;
            if (Math.Abs(g.Target - next) < 1 / scale || next == cur) next = g.Target;
            sv.ScrollToVerticalOffset(next);
            g.LastSet = next;
            if (next == g.Target) Moving.RemoveAt(i);
        }
        if (Moving.Count == 0 && _hooked) { CompositionTarget.Rendering -= OnFrame; _hooked = false; }
    }
}
