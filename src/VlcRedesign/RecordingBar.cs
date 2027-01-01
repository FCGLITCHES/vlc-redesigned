using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// The floating bar shown while the screen records: time, Pause and Stop, on top of everything but left out of the
/// recording itself (WDA_EXCLUDEFROMCAPTURE), like Snipping Tool's and OBS's controls. There is one on each recorded
/// screen; each can shrink to a small red dot. It also shows the 3-2-1 countdown, the frame around a recorded area and,
/// after Stop, the "Saved" notice. It runs on its own UI thread so it keeps working while the player shows a modal
/// dialog or is busy, and never takes focus from what's being recorded.
/// </summary>
public sealed class RecordingBar
{
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_DONOTROUND = 1, DWMWCP_ROUND = 2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10;
    private static readonly Brush BarFill = Kit.Frozen("#141414"), Raised = Kit.Frozen("#262626"), Red = Kit.Frozen("#E0473A");
    private static readonly Brush Amber = Kit.Frozen("#E8A33C"), Green = Kit.Frozen("#4CC38A"), Bright = Kit.Frozen("#E6E6E6");

    /// <summary>What the bar does when its buttons are pressed; all run on the bar's thread.</summary>
    public sealed record Actions(Func<TimeSpan> Elapsed, Func<bool> Paused, Action Stop, Action TogglePause);

    private sealed class Panel
    {
        public required ScreenInfo Screen;
        public required Window Window;
        public required TextBlock Time, Label, PauseText, StopText;
        public required Ellipse Dot;
        public required Border PauseButton;
        public required Path PauseIcon;
        public Window? Mini;
        public Window? Count;
        public TextBlock? CountText;
    }

    private readonly Dispatcher _dispatcher;
    private readonly List<Panel> _panels = [];
    private readonly List<Window> _frame = [];
    private readonly Actions _actions;
    private readonly string _label;
    private readonly Brush _accent, _accentFill;
    private DispatcherTimer? _timer, _dismiss;
    private bool _stopping, _shrunk, _lastPaused, _closed;
    private int _count;
    // The notice's buttons, by name (tests).
    private readonly Dictionary<string, Action> _buttons = [];
    private string? _folderCommand;
    private string? _warning;

    /// <summary>Whether Windows agreed to leave the bar out of captures (Windows 10 2004 and later).</summary>
    public bool Excluded { get; private set; }
    /// <summary>The first bar's rectangle in physical pixels, once shown.</summary>
    public Int32Rect Bounds { get; private set; }
    public IntPtr Handle { get; private set; }
    public ScreenInfo Screen => _panels[0].Screen;
    public int PanelCount => _panels.Count;
    public bool Shrunk => _shrunk;
    /// <summary>The "Saved" notice's words, while it is shown.</summary>
    public string? Notice { get; private set; }

    private RecordingBar(Dispatcher dispatcher, Actions actions, string label, Color accent)
    {
        _dispatcher = dispatcher;
        _actions = actions;
        _label = label;
        _accent = new SolidColorBrush(accent);
        _accent.Freeze();
        _accentFill = new SolidColorBrush(Color.FromArgb(0x42, accent.R, accent.G, accent.B));
        _accentFill.Freeze();
    }

    /// <summary>
    /// Shows a bar at the top centre of each of <paramref name="screens"/> on a thread of its own. Returns once they are up.
    /// </summary>
    public static RecordingBar Show(IReadOnlyList<ScreenInfo> screens, string label, Color accent, Actions actions)
    {
        var ready = new TaskCompletionSource<RecordingBar>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var bar = new RecordingBar(Dispatcher.CurrentDispatcher, actions, label, accent);
                foreach (var screen in screens) bar.AddPanel(screen);
                bar.UpdateBounds();
                bar._timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
                bar._timer.Tick += (_, _) => bar.Tick();
                bar._timer.Start();
                ready.SetResult(bar);
                Dispatcher.Run();
            }
            catch (Exception e) { ready.TrySetException(e); }
        }) { IsBackground = true, Name = "Recording bar" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    // ---------------------------------------------------------------- the bar

    private void AddPanel(ScreenInfo screen)
    {
        // A slowly breathing red dot: the one moving thing, so the bar reads as "live" at a glance.
        var dot = new Ellipse { Width = 10, Height = 10, Fill = Red, VerticalAlignment = VerticalAlignment.Center };
        Breathe(dot);
        var time = new TextBlock
        {
            Text = "00:00:00", FontFamily = Kit.Inter, FontSize = 15, FontWeight = FontWeights.SemiBold,
            Foreground = Bright, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Documents.Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        var label = new TextBlock
        {
            Text = _label, FontFamily = Kit.Inter, FontSize = 12.5, Foreground = Kit.Fg3, MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };

        var pauseIcon = new Path { Data = PauseGeometry, Fill = Bright, Width = 11, Height = 12, Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Center };
        var pauseText = Caption("Pause", Bright);
        var pauseButton = Button(Raised, "Pause the recording; nothing is recorded until you resume", pauseIcon, pauseText);
        pauseButton.Margin = new Thickness(16, 0, 0, 0);
        pauseButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; TogglePause(); };

        var square = new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = _accent, VerticalAlignment = VerticalAlignment.Center };
        var stopText = Caption("Stop", _accent);
        var stopButton = Button(_accentFill, "Stop recording and save the video", square, stopText);
        stopButton.Margin = new Thickness(6, 0, 0, 0);
        stopButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; Stop(); };

        var shrink = IconButton(new Rectangle { Width = 12, Height = 2, RadiusX = 1, RadiusY = 1, Fill = Kit.Fg3 },
            "Shrink to a small dot (click the dot to bring the bar back)");
        shrink.Margin = new Thickness(4, 0, 0, 0);
        shrink.MouseLeftButtonUp += (_, e) => { e.Handled = true; Shrink(true); };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, time, label, pauseButton, stopButton, shrink } };
        var root = new Border { Background = BarFill, Padding = new Thickness(16, 6, 6, 6), Child = row, Cursor = Cursors.SizeAll };
        var window = NewWindow("Screen recording", root, round: true);
        var panel = new Panel
        {
            Screen = screen, Window = window, Time = time, Label = label, Dot = dot, PauseButton = pauseButton,
            PauseIcon = pauseIcon, PauseText = pauseText, StopText = stopText,
        };
        root.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            window.DragMove();
            UpdateBounds();
        };
        window.Show();
        // Top centre of the screen, just below its edge, in the screen's own pixels (the bar's DPI may differ from the player's).
        var size = SizeOf(window);
        int x = screen.Bounds.X + (screen.Bounds.Width - size.Width) / 2, y = screen.Bounds.Y + (int)Math.Round(14 * Scale(window));
        Place(window, x, y);
        _panels.Add(panel);
    }

    private static TextBlock Caption(string text, Brush fg) => new()
    {
        Text = text, FontFamily = Kit.Inter, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = fg,
        Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Border Button(Brush fill, string tip, params UIElement[] content)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in content) stack.Children.Add(c);
        var b = new Border
        {
            Background = fill, CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 0, 14, 0), Height = 30,
            Cursor = Cursors.Hand, ToolTip = tip, Child = stack,
        };
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseEnter += (_, _) => b.Opacity = 0.85;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        return b;
    }

    private static Border IconButton(UIElement icon, string tip)
    {
        var b = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(7), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            ToolTip = tip, Child = icon,
        };
        if (icon is FrameworkElement f) f.HorizontalAlignment = f.VerticalAlignment == VerticalAlignment.Stretch ? HorizontalAlignment.Center : HorizontalAlignment.Center;
        if (icon is FrameworkElement g) g.VerticalAlignment = VerticalAlignment.Center;
        b.MouseLeftButtonDown += (_, e) => e.Handled = true;
        b.MouseEnter += (_, _) => b.Background = Raised;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        return b;
    }

    private static readonly Geometry PauseGeometry = Geometry.Parse("M0,0 H4 V12 H0 Z M7,0 H11 V12 H7 Z");
    private static readonly Geometry PlayGeometry = Geometry.Parse("M0,0 L11,6 L0,12 Z");

    private static void Breathe(UIElement e) => e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.35, TimeSpan.FromSeconds(0.9))
    {
        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase(),
    });

    private void Stop()
    {
        if (_stopping) return;
        _stopping = true;
        foreach (var p in _panels) p.StopText.Text = "Saving…";
        _actions.Stop();
    }

    private void TogglePause()
    {
        if (_stopping) return;
        _actions.TogglePause();
        Tick();
    }

    private void Tick()
    {
        if (_closed || Notice != null) return;
        var t = _actions.Elapsed();
        string text = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        bool paused = _actions.Paused();
        foreach (var p in _panels)
        {
            p.Time.Text = _count > 0 ? $"Starting in {_count}" : text;
            if (paused != _lastPaused)
            {
                p.PauseIcon.Data = paused ? PlayGeometry : PauseGeometry;
                p.PauseText.Text = paused ? "Resume" : "Pause";
                p.Time.Foreground = paused ? Kit.Fg3 : Bright;
                if (paused) { p.Dot.BeginAnimation(UIElement.OpacityProperty, null); p.Dot.Opacity = 1; p.Dot.Fill = Amber; }
                else { p.Dot.Fill = Red; Breathe(p.Dot); }
            }
            p.Label.Text = _warning ?? (paused ? "Paused" : _label);
            p.Label.Foreground = _warning != null ? Amber : Kit.Fg3;
            if (p.Mini?.Content is FrameworkElement mini) mini.ToolTip = $"Recording {text}{(paused ? " (paused)" : "")} · click to show the controls";
        }
        _lastPaused = paused;
    }

    // ---------------------------------------------------------------- shrink to a dot

    private void Shrink(bool shrink)
    {
        if (_shrunk == shrink || Notice != null) return;
        _shrunk = shrink;
        foreach (var p in _panels)
        {
            if (shrink)
            {
                var r = RectOf(p.Window);
                p.Mini ??= MakeMini(p);
                p.Mini.Show();
                // Where the bar's centre was.
                var m = SizeOf(p.Mini);
                Place(p.Mini, r.X + (r.Width - m.Width) / 2, r.Y + (r.Height - m.Height) / 2);
                p.Window.Hide();
            }
            else
            {
                var m = RectOf(p.Mini!);
                p.Window.Show();
                var r = SizeOf(p.Window);
                Place(p.Window, m.X + (m.Width - r.Width) / 2, m.Y + (m.Height - r.Height) / 2);
                p.Mini!.Hide();
            }
        }
        UpdateBounds();
        Tick();
    }

    private Window MakeMini(Panel p)
    {
        var dot = new Ellipse { Width = 14, Height = 14, Fill = Red, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Breathe(dot);
        var root = new Grid { Width = 40, Height = 40, Background = BarFill, Cursor = Cursors.Hand, Children = { dot } };
        var mini = NewWindow("Screen recording", root, round: true);
        // A click brings the bar back; a drag moves the dot.
        root.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            var before = RectOf(mini);
            mini.DragMove();
            var after = RectOf(mini);
            if (Math.Abs(after.X - before.X) + Math.Abs(after.Y - before.Y) < 4) Shrink(false);
        };
        return mini;
    }

    // ---------------------------------------------------------------- countdown and area frame

    /// <summary>Shows <paramref name="n"/> big in the middle of each of <paramref name="targets"/> (physical pixels); 0 takes it down.</summary>
    public void Countdown(int n, IReadOnlyList<Int32Rect> targets) => Post(() =>
    {
        _count = n;
        foreach (var p in _panels) p.Time.Text = n > 0 ? $"Starting in {n}" : "00:00:00";
        foreach (var p in _panels) p.PauseButton.Visibility = n > 0 ? Visibility.Collapsed : Visibility.Visible;
        for (int i = 0; i < Math.Max(targets.Count, _panels.Count); i++)
        {
            var p = _panels[Math.Min(i, _panels.Count - 1)];
            if (i >= targets.Count) continue;
            if (n <= 0) { p.Count?.Close(); p.Count = null; continue; }
            if (p.Count == null)
            {
                p.CountText = new TextBlock
                {
                    FontFamily = Kit.Inter, FontSize = 72, FontWeight = FontWeights.Bold, Foreground = Bright,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -6, 0, 0),
                };
                var caption = new TextBlock
                {
                    Text = "Recording starts in", FontFamily = Kit.Inter, FontSize = 12.5, Foreground = Kit.Fg3,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var ring = new Ellipse { Width = 10, Height = 10, Fill = Red, Margin = new Thickness(0, 0, 0, 10) };
                var stack = new StackPanel { Children = { ring, caption, p.CountText }, VerticalAlignment = VerticalAlignment.Center };
                var root = new Border { Width = 168, Height = 168, Background = BarFill, Child = stack };
                p.Count = NewWindow("Recording starts", root, round: true, clickThrough: true);
                p.Count.Show();
                var size = SizeOf(p.Count);
                var t = targets[i];
                Place(p.Count, t.X + (t.Width - size.Width) / 2, t.Y + (t.Height - size.Height) / 2);
            }
            p.CountText!.Text = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // Each number lands with a small settle.
            var scale = new ScaleTransform(1.25, 1.25);
            p.CountText.RenderTransformOrigin = new Point(0.5, 0.5);
            p.CountText.RenderTransform = scale;
            var settle = new DoubleAnimation(1.25, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
        }
    });

    /// <summary>A thin accent frame just outside <paramref name="area"/> (physical pixels), so it is never in the recording.</summary>
    public void ShowFrame(Int32Rect area) => Post(() =>
    {
        int t = Math.Max(2, (int)Math.Round(2 * Scale(_panels[0].Window)));
        Int32Rect[] sides =
        [
            new(area.X - t, area.Y - t, area.Width + 2 * t, t),
            new(area.X - t, area.Y + area.Height, area.Width + 2 * t, t),
            new(area.X - t, area.Y, t, area.Height),
            new(area.X + area.Width, area.Y, t, area.Height),
        ];
        foreach (var s in sides)
        {
            var w = NewWindow("Recorded area", new Border { Background = _accent }, round: false, clickThrough: true);
            w.SizeToContent = SizeToContent.Manual;
            w.MinWidth = w.MinHeight = 0;
            w.Width = w.Height = 1;
            w.Show();
            SetWindowPos(Hwnd(w), -1, s.X, s.Y, s.Width, s.Height, SWP_NOACTIVATE);
            _frame.Add(w);
        }
    });

    /// <summary>A warning in place of the label (low disk space); null takes it away.</summary>
    public void Warn(string? text) => Post(() =>
    {
        _warning = text;
        Tick();
    });

    // ---------------------------------------------------------------- after Stop

    /// <summary>
    /// The bar turns into the "Saved" notice: Play, Show in folder, Copy. It goes after 8 seconds (not while the
    /// pointer is on it). <paramref name="play"/> runs on the bar's thread.
    /// </summary>
    public void ShowSaved(string file, TimeSpan duration, string? note, Action play) => Post(() =>
    {
        string length = duration.TotalHours >= 1 ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}" : $"{duration.Minutes}:{duration.Seconds:00}";
        var title = new TextBlock { Text = note ?? "Recording saved", FontFamily = Kit.Inter, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Bright };
        var detail = new TextBlock
        {
            Text = $"{length} · {System.IO.Path.GetFileName(file)}", FontFamily = Kit.Inter, FontSize = 12, Foreground = Kit.Fg3,
            MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), ToolTip = file,
        };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { title, detail } };

        var playIcon = new Path { Data = PlayGeometry, Fill = _accent, Width = 10, Height = 12, Stretch = Stretch.Fill, VerticalAlignment = VerticalAlignment.Center };
        var playButton = Button(_accentFill, "Play the recording in VLC", playIcon, Caption("Play", _accent));
        playButton.Margin = new Thickness(18, 0, 0, 0);
        _buttons["play"] = () => { play(); CloseAll(); };
        playButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; _buttons["play"](); };
        var folder = Button(Raised, "Open the folder with the recording selected", Caption("Show in folder", Bright));
        folder.Margin = new Thickness(6, 0, 0, 0);
        ((TextBlock)((StackPanel)folder.Child).Children[0]).Margin = new Thickness(2, 0, 0, 0);
        _folderCommand = $"/select,\"{file}\"";
        folder.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { Process.Start(new ProcessStartInfo("explorer.exe", _folderCommand) { UseShellExecute = false }); }
            catch (System.ComponentModel.Win32Exception) { }
            CloseAll();
        };
        var copyText = Caption("Copy", Bright);
        copyText.Margin = new Thickness(2, 0, 0, 0);
        var copy = Button(Raised, "Copy the video file, to paste into a chat, an email or a folder", copyText);
        copy.Margin = new Thickness(6, 0, 0, 0);
        _buttons["copy"] = () =>
        {
            try
            {
                Clipboard.SetFileDropList([file]);
                copyText.Text = "Copied";
            }
            catch (COMException) { copyText.Text = "Couldn't copy"; }
        };
        copy.MouseLeftButtonUp += (_, e) => { e.Handled = true; _buttons["copy"](); };
        var close = IconButton(new Path { Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10"), Stroke = Kit.Fg3, StrokeThickness = 1.6, Width = 10, Height = 10 }, "Close");
        close.Margin = new Thickness(4, 0, 0, 0);
        _buttons["close"] = CloseAll;
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseAll(); };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { Badge(Green, "M0,5 L4,9 L11,1", stroke: true), words, playButton, folder, copy, close } };
        Notice = $"{title.Text} · {detail.Text}";
        Become(row);
    });

    /// <summary>The bar turns into a short message (the recording failed, or was stopped for a reason), gone after 6 seconds.</summary>
    public void ShowMessage(string text) => Post(() =>
    {
        var words = new TextBlock
        {
            Text = text, FontFamily = Kit.Inter, FontSize = 13.5, Foreground = Bright, MaxWidth = 420, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
        };
        var close = IconButton(new Path { Data = Geometry.Parse("M0,0 L10,10 M10,0 L0,10"), Stroke = Kit.Fg3, StrokeThickness = 1.6, Width = 10, Height = 10 }, "Close");
        close.Margin = new Thickness(14, 0, 0, 0);
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseAll(); };
        Notice = text;
        Become(new StackPanel { Orientation = Orientation.Horizontal, Children = { Badge(Amber, "M5,0 V7 M5,10 V11", stroke: true), words, close } }, seconds: 6);
    });

    private static FrameworkElement Badge(Brush colour, string glyph, bool stroke)
    {
        var mark = new Path { Data = Geometry.Parse(glyph), Stroke = colour, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var tint = ((SolidColorBrush)colour).Color;
        var fill = new SolidColorBrush(Color.FromArgb(0x30, tint.R, tint.G, tint.B));
        fill.Freeze();
        return new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = fill, Child = mark, VerticalAlignment = VerticalAlignment.Center };
    }

    // The first bar (or its dot) becomes the notice; the others, the dots, the countdown and the frame go.
    private void Become(UIElement content, double seconds = 8)
    {
        _timer?.Stop();
        foreach (var w in _frame) w.Close();
        _frame.Clear();
        var first = _panels[0];
        var anchor = _shrunk && first.Mini != null ? RectOf(first.Mini) : RectOf(first.Window);
        foreach (var p in _panels)
        {
            p.Mini?.Close();
            p.Count?.Close();
            if (p != first) p.Window.Close();
        }
        _panels.RemoveRange(1, _panels.Count - 1);
        var root = new Border { Background = BarFill, Padding = new Thickness(10, 7, 7, 7), Child = content, Cursor = Cursors.Arrow };
        root.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) first.Window.DragMove();
        };
        first.Window.Content = root;
        first.Window.Show();
        first.Window.UpdateLayout();
        // Keep the notice where the bar was, centred on it; inside the screen.
        _dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var size = SizeOf(first.Window);
            var b = first.Screen.Bounds;
            int x = Math.Clamp(anchor.X + (anchor.Width - size.Width) / 2, b.X, Math.Max(b.X, b.X + b.Width - size.Width));
            Place(first.Window, x, anchor.Y);
            UpdateBounds();
        });
        _dismiss = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(seconds) };
        _dismiss.Tick += (_, _) => CloseAll();
        _dismiss.Start();
        root.MouseEnter += (_, _) => _dismiss.Stop();
        root.MouseLeave += (_, _) => { _dismiss.Stop(); _dismiss.Start(); };
    }

    // ---------------------------------------------------------------- windows

    private Window NewWindow(string title, UIElement content, bool round, bool clickThrough = false)
    {
        var window = new Window
        {
            Title = title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
            Background = BarFill, Content = content, UseLayoutRounding = true,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000,
        };
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = Hwnd(window);
            SetWindowLongPtrW(hwnd, GWL_EXSTYLE, GetWindowLongPtrW(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | (clickThrough ? WS_EX_TRANSPARENT : 0));
            int corner = round ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            bool excluded = SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
            if (_panels.Count == 0 && title == "Screen recording") Excluded = excluded;
        };
        return window;
    }

    private static IntPtr Hwnd(Window w) => new WindowInteropHelper(w).Handle;
    private static double Scale(Window w) => GetDpiForWindow(Hwnd(w)) / 96.0;

    private static Int32Rect RectOf(Window w)
    {
        GetWindowRect(Hwnd(w), out var r);
        return new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static (int Width, int Height) SizeOf(Window w)
    {
        var r = RectOf(w);
        return (r.Width, r.Height);
    }

    private static void Place(Window w, int x, int y) => SetWindowPos(Hwnd(w), -1 /* HWND_TOPMOST */, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

    private void UpdateBounds()
    {
        if (_panels.Count == 0) return;
        var p = _panels[0];
        var w = _shrunk && p.Mini != null ? p.Mini : p.Window;
        Handle = Hwnd(w);
        Bounds = RectOf(w);
    }

    private void Post(Action a)
    {
        if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(() => { if (!_closed) a(); });
    }

    private void CloseAll()
    {
        if (_closed) return;
        _closed = true;
        _timer?.Stop();
        _dismiss?.Stop();
        foreach (var w in _frame) w.Close();
        foreach (var p in _panels)
        {
            p.Mini?.Close();
            p.Count?.Close();
            p.Window.Close();
        }
        Notice = null;
        _dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
    }

    // ---------------------------------------------------------------- tests and the owner

    /// <summary>
    /// The bar as it draws itself, at its physical size (tests). PrintWindow can't be used: Windows blanks it like any
    /// other capture of an excluded window.
    /// </summary>
    public System.Windows.Media.Imaging.BitmapSource Snapshot() => _dispatcher.Invoke(() =>
    {
        var p = _panels[0];
        var window = _shrunk && p.Mini != null ? p.Mini : p.Window;
        double scale = Scale(window);
        var root = (FrameworkElement)window.Content;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(Bounds.Width, Bounds.Height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var fill = new DrawingVisual();
        using (var dc = fill.RenderOpen())
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, Bounds.Width / scale, Bounds.Height / scale));
        rtb.Render(fill);
        rtb.Render(root);
        rtb.Freeze();
        return (System.Windows.Media.Imaging.BitmapSource)rtb;
    });

    /// <summary>Every bar window and dot that is up, with its rectangle (tests).</summary>
    public IReadOnlyList<(string Kind, int Screen, Int32Rect Rect, bool Visible)> Windows() => _dispatcher.Invoke(() =>
    {
        var list = new List<(string, int, Int32Rect, bool)>();
        foreach (var p in _panels)
        {
            list.Add(("bar", p.Screen.Number, RectOf(p.Window), p.Window.IsVisible));
            if (p.Mini != null) list.Add(("dot", p.Screen.Number, RectOf(p.Mini), p.Mini.IsVisible));
            if (p.Count != null) list.Add(("count", p.Screen.Number, RectOf(p.Count), p.Count.IsVisible));
        }
        foreach (var w in _frame) list.Add(("frame", 0, RectOf(w), w.IsVisible));
        return (IReadOnlyList<(string, int, Int32Rect, bool)>)list;
    });

    /// <summary>Tests: presses a button of the notice (play, copy, close); folder only says what it would run.</summary>
    internal string TestPress(string button) => _dispatcher.HasShutdownStarted ? "closed" : _dispatcher.Invoke(() =>
    {
        if (button == "folder") return "explorer.exe " + _folderCommand;
        if (!_buttons.TryGetValue(button, out var press)) return "no such button";
        press();
        return "pressed " + button;
    });

    /// <summary>What pressing Stop does (tests and the tray menu).</summary>
    public void PressStop() => Post(Stop);

    /// <summary>What pressing Pause / Resume does (tests and the tray menu).</summary>
    public void PressPause() => Post(TogglePause);

    /// <summary>Shrinks the bars to dots, or brings them back.</summary>
    public void SetShrunk(bool shrunk) => Post(() => Shrink(shrunk));

    /// <summary>Takes everything down; safe from any thread, more than once.</summary>
    public void Close() => Post(CloseAll);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
