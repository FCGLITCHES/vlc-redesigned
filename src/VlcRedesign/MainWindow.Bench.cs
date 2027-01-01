using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Test-script benchmarks for UI smoothness: frame intervals while real wheel input scrolls a list, and how long a
/// tab or library page switch keeps the UI thread from the next frame.
/// </summary>
public partial class MainWindow
{
    private readonly List<long> _frameStamps = [];
    private bool _frameWatch;

    private void FrameWatch(string arg)
    {
        var parts = arg.Split(' ', 2);
        if (parts[0] == "start")
        {
            _frameStamps.Clear();
            if (!_frameWatch) CompositionTarget.Rendering += OnFrameWatch;
            _frameWatch = true;
            return;
        }
        if (_frameWatch) CompositionTarget.Rendering -= OnFrameWatch;
        _frameWatch = false;
        Diagnostics.Note($"framewatch {(parts.Length > 1 ? parts[1] : "")}: {FrameSummary(_frameStamps)}");
    }

    private void OnFrameWatch(object? sender, EventArgs e) => _frameStamps.Add(Stopwatch.GetTimestamp());

    private static string FrameSummary(List<long> stamps)
    {
        if (stamps.Count < 3) return $"frames={stamps.Count}";
        var gaps = new List<double>();
        for (int i = 1; i < stamps.Count; i++) gaps.Add((stamps[i] - stamps[i - 1]) * 1000.0 / Stopwatch.Frequency);
        double span = (stamps[^1] - stamps[0]) * 1000.0 / Stopwatch.Frequency;
        var sorted = gaps.OrderBy(g => g).ToList();
        double P(double q) => sorted[Math.Min(sorted.Count - 1, (int)(q * sorted.Count))];
        return FormattableString.Invariant(
            $"frames={stamps.Count} fps={1000 * gaps.Count / span:0.0} p50={P(0.5):0.0} p95={P(0.95):0.0} p99={P(0.99):0.0} max={sorted[^1]:0.0} over25={gaps.Count(g => g > 25)} over50={gaps.Count(g => g > 50)}");
    }

    /// <summary>wheel panel|library|settings N [up]: N real wheel notches, 45 ms apart, over that list (pointer put back after).</summary>
    private async Task RealWheel(string arg)
    {
        var parts = arg.Split(' ');
        int notches = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 10;
        int delta = parts.Length > 2 && parts[2] == "up" ? 120 : -120;
        FrameworkElement? target = parts[0] switch
        {
            "panel" => _panelScroll,
            "library" => _libScroll,
            "settings" => _settingsWindow == null ? null
                : Descendants(_settingsWindow).OfType<ScrollViewer>().Where(s => s.IsVisible).OrderByDescending(s => s.ActualWidth).FirstOrDefault(),
            _ => null,
        };
        if (target is not { IsVisible: true }) { Diagnostics.Note($"wheel {arg}: not found"); return; }
        var c = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        var at = new ClickPoint { X = (int)c.X, Y = (int)c.Y };
        GetWindowThreadProcessId(WindowFromPoint(at), out uint pid);
        if (pid != (uint)Environment.ProcessId) { Diagnostics.Note($"wheel {arg}: covered by another window"); return; }
        double before = (target as ScrollViewer)?.VerticalOffset ?? 0;
        GetCursorPos(out var saved);
        try
        {
            SetCursorPos(at.X, at.Y);
            await Task.Delay(80);
            for (int i = 0; i < notches; i++)
            {
                var input = new MouseInput { Type = 0, Flags = 0x0800, MouseData = delta };
                SendInput(1, [input], System.Runtime.InteropServices.Marshal.SizeOf<MouseInput>());
                await Task.Delay(45);
            }
            await Task.Delay(400);
        }
        finally { SetCursorPos(saved.X, saved.Y); }
        Diagnostics.Note(FormattableString.Invariant(
            $"wheel {arg}: offset {before:0} -> {(target as ScrollViewer)?.VerticalOffset ?? 0:0} of {(target as ScrollViewer)?.ScrollableHeight ?? 0:0}"));
    }

    /// <summary>tabbench N: cycles the open panel's tabs N times; notes the UI thread time per switch (build + layout + render).</summary>
    private async Task TabBench(int rounds)
    {
        if (_panel == PanelKind.None) { Diagnostics.Note("tabbench: no panel open"); return; }
        int count = _panel switch { PanelKind.Tracks => 3, PanelKind.Settings => 4, _ => 3 };
        List<double> times = [], build = [], layout = [];
        var video = VideoLoss();
        for (int r = 0; r < rounds; r++)
            for (int t = 0; t < count; t++)
            {
                long t0 = Stopwatch.GetTimestamp();
                OpenPanel(_panel, t);
                long t1 = Stopwatch.GetTimestamp();
                UpdateLayout();
                long t2 = Stopwatch.GetTimestamp();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                times.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                build.Add(Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds);
                layout.Add(Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds);
                await Task.Delay(120);
            }
        Diagnostics.Note(FormattableString.Invariant(
            $"tabbench {_panel}: switches={times.Count} avg={times.Average():0.0} max={times.Max():0.0} ms (build {build.Average():0.0}, layout {layout.Average():0.0} max {layout.Max():0.0}) {video()}"));
    }

    /// <summary>libbench N: moves the docked library between its top pages N times; notes the time per page.</summary>
    private async Task LibBench(int rounds)
    {
        if (_libMode == LibMode.Closed) { Diagnostics.Note("libbench: library closed"); return; }
        string[] pages = ["home", "videos", "music", "network", "playlists"];
        List<double> times = [], build = [], layout = [];
        var video = VideoLoss();
        for (int r = 0; r < rounds; r++)
            foreach (var p in pages)
            {
                long t0 = Stopwatch.GetTimestamp();
                Navigate(new LibLoc(p));
                long t1 = Stopwatch.GetTimestamp();
                UpdateLayout();
                long t2 = Stopwatch.GetTimestamp();
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                times.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                build.Add(Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds);
                layout.Add(Stopwatch.GetElapsedTime(t1, t2).TotalMilliseconds);
                Diagnostics.Note(FormattableString.Invariant($"libbench {p}: build {build[^1]:0.0} layout {layout[^1]:0.0} total {times[^1]:0.0}"));
                await Task.Delay(120);
            }
        Diagnostics.Note(FormattableString.Invariant(
            $"libbench: pages={times.Count} avg={times.Average():0.0} max={times.Max():0.0} ms (build {build.Average():0.0}, layout {layout.Average():0.0} max {layout.Max():0.0}) {video()}"));
    }

    /// <summary>Video frames shown and lost from now until the returned function is called (either output route).</summary>
    private Func<string> VideoLoss()
    {
        static long Dropped() => (Diagnostics.Trace?.Get(Counter.VlcDropped) ?? 0) + (Diagnostics.Trace?.Get(Counter.Discarded) ?? 0);
        var before = _player.Statistics;
        long shown0 = Video.FramesShown, dropped0 = Dropped();
        return () =>
        {
            var after = _player.Statistics;
            if (_player.NativeOutput && before is { } b && after is { } a)
                return $"video: displayed {a.DisplayedPictures - b.DisplayedPictures} lost {a.LostPictures - b.LostPictures} (native)";
            long dropped = Dropped() - dropped0;
            return $"video: shown {Video.FramesShown - shown0} dropped {dropped} lostvlc {(after?.LostPictures ?? 0) - (before?.LostPictures ?? 0)}";
        };
    }
    /// <summary>
    /// layoutprobe lib PAGE | panel TAB: rebuilds that page, then lays its rows out one at a time and notes what each
    /// costs, to find the elements that make a page switch slow.
    /// </summary>
    private async Task LayoutProbe(string arg)
    {
        var parts = arg.Split(' ');
        Panel? list = null;
        long t0 = Stopwatch.GetTimestamp();
        if (parts[0] == "lib") { Navigate(new LibLoc(parts[1])); list = _libListHost?.Content as Panel; }
        else if (_panel != PanelKind.None) { OpenPanel(_panel, int.Parse(parts[1], CultureInfo.InvariantCulture)); list = _panelScroll?.Content as Panel; }
        if (list == null) { Diagnostics.Note($"layoutprobe {arg}: no list"); return; }
        var rows = list.Children.Cast<UIElement>().ToList();
        list.Children.Clear();
        double build = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        long t1 = Stopwatch.GetTimestamp();
        UpdateLayout();
        double shell = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
        var notes = new List<string>();
        foreach (var row in rows)
        {
            list.Children.Add(row);
            long t = Stopwatch.GetTimestamp();
            UpdateLayout();
            double ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            int visuals = Descendants(row).Count();
            string kind = string.Join("/", Descendants(row).Select(d => d.GetType().Name).GroupBy(n => n)
                .OrderByDescending(g => g.Count()).Take(4).Select(g => $"{g.Key}{g.Count()}"));
            notes.Add(FormattableString.Invariant($"{ms:0.0}ms {row.GetType().Name} v={visuals} [{kind}]"));
        }
        long t2 = Stopwatch.GetTimestamp();
        UpdateLayout();
        double again = Stopwatch.GetElapsedTime(t2).TotalMilliseconds;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        Diagnostics.Note(FormattableString.Invariant($"layoutprobe {arg}: build {build:0.0} shell {shell:0.0} again {again:0.0} rows {rows.Count}"));
        foreach (var n in notes) Diagnostics.Note($"  probe {n}");
    }
    /// <summary>textprobe: what one row label costs to measure for a few kinds of name and text settings.</summary>
    private void TextProbe()
    {
        string[] names =
        [
            "The Psychology of a Child who grew up Too Fast.mp4",
            "أخ مريض اتصل على أخته يخبرها أنه مريض فطلب منها هذا الطلب العجيب! علي التميمي (1).mp3",
            "8K Cinematic Video • S23 Ultra 🤯.mp4",
            "(إذا الله وقاك اسجد مع اللي سجد لله) أبيات كتبها علي التميمي بعد ما شاف كيف نجا هذا الشاب من الموت 🥺.mp3",
        ];
        var fallback = new FontFamily(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Inter, Segoe UI, Segoe UI Emoji");
        var variants = new (string Name, Func<string, TextBlock> Make)[]
        {
            ("kit", n => Kit.Text(n, 14)),
            ("notrim", n => { var t = Kit.Text(n, 14); t.TextTrimming = TextTrimming.None; return t; }),
            ("fallback", n => { var t = Kit.Text(n, 14); t.FontFamily = fallback; return t; }),
            ("display", n => { var t = Kit.Text(n, 14); TextOptions.SetTextFormattingMode(t, TextFormattingMode.Display); return t; }),
            ("segoe", n => { var t = Kit.Text(n, 14); t.FontFamily = new FontFamily("Segoe UI"); return t; }),
        };
        if (_panelScroll?.Content is Panel host)
        {
            long c0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < 200; i++) Kit.Text("Hardware decoding", 14);
            double create = Stopwatch.GetElapsedTime(c0).TotalMilliseconds / 200;
            double Batch(Func<FrameworkElement> make)
            {
                var made = Enumerable.Range(0, 40).Select(_ => make()).ToList();
                long m0 = Stopwatch.GetTimestamp();
                foreach (var t in made) host.Children.Add(t);
                UpdateLayout();
                double ms = Stopwatch.GetElapsedTime(m0).TotalMilliseconds / 40;
                foreach (var t in made) host.Children.Remove(t);
                UpdateLayout();
                return ms;
            }
            double kit = Batch(() => Kit.Text("Hardware decoding", 14));
            double bare = Batch(() => new TextBlock { Text = "Hardware decoding", FontSize = 14 });
            double notrim = Batch(() => { var t = Kit.Text("Hardware decoding", 14); t.TextTrimming = TextTrimming.None; return t; });
            double border = Batch(() => new Border { Height = 20 });
            double icon = Batch(() => Kit.Icon("ui-video"));
            SvgIcon.FastLayout = false;
            double iconSlow = Batch(() => Kit.Icon("ui-video"));
            SvgIcon.FastLayout = true;
            Diagnostics.Note(FormattableString.Invariant($"textprobe icon fast {icon:0.000} slow {iconSlow:0.000}"));
            Diagnostics.Note(FormattableString.Invariant(
                $"textprobe create {create:0.000} ms, in panel per element: kit {kit:0.000} bare {bare:0.000} kit-notrim {notrim:0.000} border {border:0.000}"));
        }
        foreach (var n in names)
            foreach (var (vn, make) in variants)
            {
                make(n).Measure(new Size(280, double.PositiveInfinity));
                long t0 = Stopwatch.GetTimestamp();
                for (int i = 0; i < 20; i++)
                {
                    var t = make(n);
                    t.Measure(new Size(280, double.PositiveInfinity));
                    t.Arrange(new Rect(t.DesiredSize));
                }
                Diagnostics.Note(FormattableString.Invariant($"textprobe {vn,-8} {Stopwatch.GetElapsedTime(t0).TotalMilliseconds / 20:0.00} ms  {n[..Math.Min(20, n.Length)]}"));
            }
    }
}
