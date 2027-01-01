using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using VlcRedesign.Services;

namespace VlcRedesign.Controls
{
    /// <summary>XAML's name for <see cref="SmoothScroll"/>, whose property is declared the WPF way.</summary>
    public sealed class SmoothScrolling
    {
        public static readonly AttachedProperty<bool> IsEnabledProperty = AvaloniaProperty.RegisterAttached<SmoothScrolling, ScrollViewer, bool>("IsEnabled");
        static SmoothScrolling() => IsEnabledProperty.Changed.AddClassHandler<ScrollViewer>((s, e) => SmoothScroll.SetIsEnabled(s, (bool)e.NewValue!));
        public static bool GetIsEnabled(ScrollViewer s) => s.GetValue(IsEnabledProperty);
        public static void SetIsEnabled(ScrollViewer s, bool on) => s.SetValue(IsEnabledProperty, on);
    }
}

namespace VlcRedesign
{
    public partial class NetworkStreamDialog
    {
        private void Header_Pressed(object? sender, PointerPressedEventArgs e) { if (e.Properties.IsLeftButtonPressed) BeginMoveDrag(e); }
    }
}

namespace VlcRedesign.Services
{
    /// <summary>The desktop's media keys and media flyout.</summary>
    public sealed class MediaControls
    {
        public static MediaControls? TryCreate(Avalonia.Controls.Window window, PlayerService player) => null;
    }
}