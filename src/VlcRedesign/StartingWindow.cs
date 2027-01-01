using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VlcRedesign.Controls;

namespace VlcRedesign;

/// <summary>
/// Shown while libVLC opens each of its ~300 plugins for the first time: several seconds on some computers, with
/// nothing else on screen. The installer does that work itself (<see cref="Services.Warmup.Prepare"/>), so this is for
/// the zip, and after "Rescan plugins".
/// </summary>
internal sealed class StartingWindow : Window
{
    private StartingWindow()
    {
        Title = "VLC Redesigned";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        ShowActivated = !MainWindow.BackgroundRun;
        FontFamily = Kit.Inter;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

        const double width = 220, bar = 72;
        var slide = new TranslateTransform(-bar, 0);
        slide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-bar, width, TimeSpan.FromSeconds(1.3)) { RepeatBehavior = RepeatBehavior.Forever });
        var track = new Border
        {
            Width = width, Height = 4, Margin = new Thickness(0, 22, 0, 0),
            Background = (Brush)Application.Current.FindResource("Brush.Divider.Dim"),
            Clip = new RectangleGeometry(new Rect(0, 0, width, 4), 2, 2),
            Child = new Border
            {
                Width = bar, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2),
                Background = Kit.Accent, RenderTransform = slide,
            },
        };

        var icon = BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/app.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
            .Frames.MaxBy(f => f.PixelWidth);
        var stack = new StackPanel { Margin = new Thickness(48, 36, 48, 40) };
        stack.Children.Add(new Image { Source = icon, Width = 64, Height = 64, Margin = new Thickness(0, 0, 0, 18) });
        foreach (var (text, size, brush) in new[]
                 {
                     ("Getting ready", 16.0, (Brush)Application.Current.FindResource("Brush.FG.Bright")),
                     ("This only takes a moment, the first time.", 13.0, Kit.Fg2),
                 })
        {
            stack.Children.Add(new TextBlock
            {
                Text = text, FontSize = size, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }
        stack.Children.Add(track);
        Content = new Border
        {
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Child = stack,
            BorderBrush = (Brush)Application.Current.FindResource("Brush.Divider.Dim"),
            Background = (Brush)Application.Current.FindResource("Brush.BG.A4"),
        };
    }

    /// <summary>Keeps the window up until <paramref name="work"/> ends; null when it ended too soon to be worth showing.</summary>
    public static StartingWindow? WaitFor(Task work)
    {
        if (((IAsyncResult)work).AsyncWaitHandle.WaitOne(400)) return null;
        var window = new StartingWindow();
        window.Show();
        Services.Diagnostics.Mark("getting ready: shown");
        var frame = new DispatcherFrame();
        work.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        return window;
    }
}
