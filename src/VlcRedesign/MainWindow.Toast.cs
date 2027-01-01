using System.Windows.Media.Effects;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// A toast for things that change the library somewhere out of sight (a folder added, files copied): what happened,
/// where it went, and a button that goes there. Bottom centre, above the bars and the full-window library.
/// </summary>
public partial class MainWindow
{
    private Border? _toast;
    private SvgIcon? _toastIcon;
    private TextBlock? _toastTitle, _toastBody, _toastActionText;
    private Border? _toastAction;
    private Action? _toastRun;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(7) };

    private void ShowToast(string glyph, string title, string body, string? action = null, Action? run = null)
    {
        Diagnostics.Note("toast " + title + " · " + body);
        if (_toast == null) BuildToast();
        _toastIcon!.Glyph = glyph;
        _toastTitle!.Text = title;
        _toastBody!.Text = body;
        _toastBody.FontFamily = Kit.FontFor(body);
        _toastRun = run;
        _toastAction!.Visibility = action != null && run != null ? Visibility.Visible : Visibility.Collapsed;
        _toastActionText!.Text = action ?? "";
        _toast!.Visibility = Visibility.Visible;
        var t = (TranslateTransform)_toast.RenderTransform;
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase() });
        _toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>Updates the body of the toast on screen (e.g. once a scan has counted what was added) and gives it the full time again.</summary>
    private void UpdateToast(string body)
    {
        if (_toast?.Visibility != Visibility.Visible || _toastBody == null) return;
        _toastBody.Text = body;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        if (_toast == null || _toast.Visibility != Visibility.Visible) return;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => { if (_toast.Opacity == 0) _toast.Visibility = Visibility.Collapsed; };
        _toast.BeginAnimation(OpacityProperty, fade);
    }

    private void BuildToast()
    {
        _toastTimer.Tick += (_, _) => HideToast();
        _toastIcon = Kit.Icon("ui-folder", 20);
        var badge = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Background = Kit.AccentDim, Child = _toastIcon,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
        };
        _toastTitle = Kit.Text("", 14, Kit.Fg1, FontWeights.SemiBold);
        _toastBody = Kit.Text("", 13, Kit.Fg2);
        _toastBody.TextWrapping = TextWrapping.Wrap;
        _toastBody.MaxWidth = 340;
        _toastBody.Margin = new Thickness(0, 3, 0, 0);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _toastTitle, _toastBody } };

        _toastActionText = Kit.Text("", 13, Kit.Accent, FontWeights.SemiBold);
        _toastActionText.VerticalAlignment = VerticalAlignment.Center;
        _toastAction = new Border
        {
            Child = _toastActionText, Background = Kit.AccentWash, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 6, 14, 7),
            Cursor = System.Windows.Input.Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0),
        };
        AutomationProperties.SetName(_toastAction, "Toast action");
        _toastAction.MouseLeftButtonUp += (_, e) => { e.Handled = true; var run = _toastRun; HideToast(); run?.Invoke(); };

        var close = Kit.IconButton("close", HideToast, "Dismiss");
        close.VerticalAlignment = VerticalAlignment.Center;
        close.Margin = new Thickness(8, 0, 0, 0);

        var row = new DockPanel();
        DockPanel.SetDock(badge, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(_toastAction, Dock.Right);
        row.Children.Add(badge);
        row.Children.Add(close);
        row.Children.Add(_toastAction);
        row.Children.Add(words);

        _toast = new Border
        {
            Child = row, Background = Kit.PanelFill, CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 10, 12),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 28), MinWidth = 380, Visibility = Visibility.Collapsed,
            RenderTransform = new TranslateTransform(),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5, Color = Colors.Black },
        };
        AutomationProperties.SetName(_toast, "Toast");
        Grid.SetRow(_toast, 1);
        Panel.SetZIndex(_toast, 40);
        Root.Children.Add(_toast);
    }
}
