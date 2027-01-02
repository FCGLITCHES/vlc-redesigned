using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// The test script commands that go through the toolkit here. Input is given to the window as the system would give it,
/// without moving the real pointer: click TARGET | rightclick TARGET | doubleclick TARGET | hover TARGET |
/// dragto FROM TO | wheelon TARGET NOTCHES | press GESTURE | type TEXT | where TARGET | dismiss (a click on the video).
/// A TARGET is a name from the XAML, an accessible name, a tooltip's first words, a text on screen, or X,Y in the window.
/// </summary>
public partial class MainWindow
{
    private async Task<bool> RunSystemCommand(string cmd, string arg)
    {
        switch (cmd)
        {
            case "window":
                Diagnostics.Note($"window {arg}: active={IsActive} state={WindowState} " + FormattableString.Invariant($"cpuMs={Environment.CpuUsage.TotalTime.TotalMilliseconds:0} tick={Environment.TickCount64}"));
                Diagnostics.Note("counts " + CountsText());
                Diagnostics.Trace?.Window(arg.Equals("start", StringComparison.OrdinalIgnoreCase));
                return true;
            case "click" or "rightclick" or "doubleclick" or "hover" or "where":
            {
                if (Find(arg) is not { } at) { Diagnostics.Note($"{cmd} {arg}: NOT FOUND"); return true; }
                if (cmd == "where") { Diagnostics.Note($"where {arg}: {at.Root.GetType().Name} {at.P}"); return true; }
                TestInput.Pointer(at.Root, "Move", at.P);
                await Task.Delay(40);
                string button = cmd == "rightclick" ? "Right" : "Left";
                for (int i = 0; i < (cmd == "hover" ? 0 : cmd == "doubleclick" ? 2 : 1); i++)
                {
                    TestInput.Pointer(at.Root, button + "ButtonDown", at.P, button);
                    await Task.Delay(40);
                    TestInput.Pointer(at.Root, button + "ButtonUp", at.P);
                    await Task.Delay(40);
                }
                Diagnostics.Note($"{cmd} {arg}: at {at.P.X:0},{at.P.Y:0} in {at.Root.GetType().Name} {OpenUiCounts()}");
                return true;
            }
            case "dragto":
            {
                var two = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (two.Length != 2 || Find(two[0]) is not { } from || Find(two[1]) is not { } to) { Diagnostics.Note($"dragto {arg}: NOT FOUND"); return true; }
                TestInput.Pointer(from.Root, "Move", from.P);
                TestInput.Pointer(from.Root, "LeftButtonDown", from.P, "Left");
                for (int i = 1; i <= 12; i++)
                {
                    await Task.Delay(16);
                    TestInput.Pointer(from.Root, "Move", from.P + (to.P - from.P) * (i / 12.0), "Left");
                }
                await Task.Delay(30);
                TestInput.Pointer(from.Root, "LeftButtonUp", to.P);
                Diagnostics.Note($"dragto {arg}: done");
                return true;
            }
            case "dropfiles":
            {
                // dropfiles X,Y PATH|PATH: files dragged in from another program and let go there
                var two = arg.Split(' ', 2);
                if (Find(two[0]) is not { } place) { Diagnostics.Note($"dropfiles {arg}: NOT FOUND"); return true; }
                var data = new DataTransfer();
                foreach (var path in two[1].Split('|'))
                {
                    Avalonia.Platform.Storage.IStorageItem? item = Directory.Exists(path)
                        ? await Avalonia.Platform.Storage.StorageProviderExtensions.TryGetFolderFromPathAsync(StorageProvider, path)
                        : await Avalonia.Platform.Storage.StorageProviderExtensions.TryGetFileFromPathAsync(StorageProvider, path);
                    if (item != null) data.Add(DataTransferItem.CreateFile(item));
                }
                TestInput.Drag(place.Root, "DragEnter", place.P, data);
                await Task.Delay(50);
                TestInput.Drag(place.Root, "DragOver", place.P, data);
                await Task.Delay(300);
                ScreenShot("drag");
                TestInput.Drag(place.Root, "Drop", place.P, data);
                await Task.Delay(50);
                Diagnostics.Note($"dropfiles {arg}: {data.Items.Count} given");
                return true;
            }
            case "wheelon":
            {
                int cut = arg.LastIndexOf(' ');
                if (cut < 0 || Find(arg[..cut]) is not { } at) { Diagnostics.Note($"wheelon {arg}: NOT FOUND"); return true; }
                TestInput.Pointer(at.Root, "Move", at.P);
                int n = int.Parse(arg[(cut + 1)..], CultureInfo.InvariantCulture);
                for (int i = 0; i < Math.Abs(n); i++) { TestInput.Wheel(at.Root, at.P, Math.Sign(n)); await Task.Delay(20); }
                return true;
            }
            case "press":
            {
                // press Ctrl+Shift+S, press Space: on the window (or popup) that has the keyboard.
                var (mods, key) = ParseGesture(arg);
                TestInput.Key(KeyTarget(), key, mods);
                await Task.Delay(60);
                Diagnostics.Note($"press {arg}: focus={Keyboard.FocusedElement?.GetType().Name ?? "none"} window={FocusManager?.GetFocusedElement()} popup={TestInput.Popups().FirstOrDefault()?.FocusManager?.GetFocusedElement()} {OpenUiCounts()}");
                return true;
            }
            case "type":
                TestInput.Text(KeyTarget(), arg);
                await Task.Delay(40);
                return true;
            case "dismiss":
                TestInput.Pointer(this, "Move", new Point(ClientSize.Width / 2, 12));
                TestInput.Pointer(this, "LeftButtonDown", new Point(ClientSize.Width / 2, 12), "Left");
                TestInput.Pointer(this, "LeftButtonUp", new Point(ClientSize.Width / 2, 12));
                await Task.Delay(60);
                return true;
            default:
                return false;
        }
    }

    private TopLevel KeyTarget() => OwnedWindows.LastOrDefault(w => w.IsVisible) ?? (TopLevel)this;

    private IEnumerable<TopLevel> Surfaces()
    {
        // Topmost first: open popups, then dialogs, then the window.
        foreach (var p in TestInput.Popups()) yield return p;
        foreach (var w in Application.Current!.Windows.Reverse()) if (w.IsVisible && w != this) yield return w;
        yield return this;
    }

    private (TopLevel Root, Point P)? Find(string target)
    {
        var xy = target.Split(',');
        if (xy.Length == 2 && double.TryParse(xy[0], CultureInfo.InvariantCulture, out var x) && double.TryParse(xy[1], CultureInfo.InvariantCulture, out var y)) return (this, new Point(x, y));
        // "Name#2": the second of several.
        int nth = 1;
        int hash = target.LastIndexOf('#');
        if (hash > 0 && int.TryParse(target[(hash + 1)..], out var n)) { nth = n; target = target[..hash]; }
        foreach (Func<Avalonia.Controls.Control, bool> match in new Func<Avalonia.Controls.Control, bool>[]
        {
            c => c.Name == target,
            c => AutomationProperties.GetName(c) == target,
            c => c is TextBlock t && string.Equals(t.Text, target, StringComparison.OrdinalIgnoreCase),
            c => Avalonia.Controls.ToolTip.GetTip(c) is string tip && tip.StartsWith(target, StringComparison.OrdinalIgnoreCase),
            c => c is TextBlock { Text: { } text } && text.StartsWith(target, StringComparison.OrdinalIgnoreCase),
        })
        {
            int left = nth;
            foreach (var root in Surfaces())
                foreach (var c in root.GetVisualDescendants().OfType<Avalonia.Controls.Control>())
                {
                    if (!c.IsEffectivelyVisible || c.Bounds.Width <= 0 || !match(c)) continue;
                    if (Avalonia.VisualExtensions.TranslatePoint(c, new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), root) is not { } p) continue;
                    if (p.X < 0 || p.Y < 0 || p.X > root.ClientSize.Width || p.Y > root.ClientSize.Height) continue;
                    if (--left == 0) return (root, p);
                }
        }
        return null;
    }

    private string OpenUiCounts() => $"popups={TestInput.Popups().Count()} dialogs={OwnedWindows.Count(w => w.IsVisible)} panel={_panel}";
    private static string TrayState() => "tray=none";
    private static void StallProcess(int ms) { }

    private async Task RealWheel(string arg)
    {
        int cut = arg.LastIndexOf(' ');
        await RunSystemCommand("wheelon", cut > 0 ? arg : "Video " + arg);
    }

    // ---------------------------------------------------------------- pictures

    private void ScreenShot(string name) => ScreenShot(this, name);

    /// <summary>
    /// The window with every popup and dialog over it, drawn by the toolkit into a PNG in the trace folder: the same on
    /// every system, also when other windows cover it. Notes how many colours a 32x32 sample grid found.
    /// </summary>
    private void ScreenShot(Avalonia.Controls.Window window, string name)
    {
        double scale = window.RenderScaling;
        var origin = Avalonia.VisualExtensions.PointToScreen(window, default);
        var size = PixelSize.FromSize(window.ClientSize, scale);
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        Controls.VideoSurface.Picturing++;
        using (var dc = bitmap.CreateDrawingContext())
        {
            foreach (var top in Surfaces().Reverse().OrderBy(t => t == window ? 0 : 1))
            {
                if (top == this && window != this) continue;
                var at = Avalonia.VisualExtensions.PointToScreen(top, default);
                if (top.GetVisualChildren().FirstOrDefault() is { } child)
                {
                    // A box shadow in a picture of another scale upsets what is drawn after it; a brush does not have that.
                    using (dc.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(at.X - origin.X, at.Y - origin.Y)))
                        dc.DrawRectangle(new VisualBrush(child) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(top.ClientSize));
                }
            }
        }
        Controls.VideoSurface.Picturing--;
        var pixels = new int[size.Width * size.Height];
        ((Bitmap)bitmap).CopyPixels(pixels, size.Width * 4, 0);
        var colours = new HashSet<int>();
        for (int gy = 0; gy < 32; gy++)
            for (int gx = 0; gx < 32; gx++) colours.Add(pixels[(gy * size.Height / 32) * size.Width + gx * size.Width / 32] & 0xFFFFFF);
        if (Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") is { Length: > 0 } dir)
            bitmap.Save(Path.Combine(dir, $"shot-{name}.png"), PngBitmapEncoderOptions.Default);
        Diagnostics.Note($"shot {name}: {size.Width}x{size.Height} state={window.WindowState} dpi={scale * 100:0}% colours={colours.Count} {OpenUiCounts()}");
    }
}

/// <summary>
/// Mouse and keys for the test script, given to a window where the system's own arrive. The toolkit keeps that entrance to
/// itself, so it is reached by reflection; nothing but the test script uses it.
/// </summary>
internal static class TestInput
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Assembly Base = typeof(InputElement).Assembly;
    private static Type T(string name) => Base.GetType("Avalonia.Input." + name) ?? throw new InvalidOperationException("No type " + name);
    private static readonly object MouseDevice = Activator.CreateInstance(T("MouseDevice"), All, null, [null], null)!;
    private static object? _keyboard;

    private static object Impl(TopLevel t) => typeof(TopLevel).GetProperty("PlatformImpl", All)!.GetValue(t)!;

    private static object Root(TopLevel t)
    {
        foreach (var name in new[] { "InputRoot", "PresentationSource" })
            if (typeof(TopLevel).GetProperty(name, All)?.GetValue(t) is { } root && T("IInputRoot").IsInstanceOfType(root)) return root;
        foreach (var f in typeof(TopLevel).GetFields(All))
            if (f.GetValue(t) is { } v && T("IInputRoot").IsInstanceOfType(v)) return v;
        return t;
    }

    private static void Send(TopLevel t, object args)
    {
        var impl = Impl(t);
        var input = impl.GetType().GetInterfaces().First(i => i.Name == "ITopLevelImpl").GetProperty("Input")!;
        // Queued, as the system's input is: a drag or a dialog it starts runs a loop of its own, and the script goes on in it.
        Dispatcher.UIThread.Post(() => ((Delegate?)input.GetValue(impl))?.DynamicInvoke(args), DispatcherPriority.Input);
    }

    private static object Flags(string type, string names) => Enum.Parse(T(type), names.Length == 0 ? "None" : names);

    public static void Pointer(TopLevel t, string what, Point at, string held = "")
    {
        var args = Activator.CreateInstance(T("Raw.RawPointerEventArgs"), All, null,
            [MouseDevice, (ulong)Environment.TickCount64, Root(t), Flags("Raw.RawPointerEventType", what), at, Flags("RawInputModifiers", held.Length > 0 ? held + "MouseButton" : "")], null)!;
        Send(t, args);
    }

    public static void Wheel(TopLevel t, Point at, double notches)
    {
        var args = Activator.CreateInstance(T("Raw.RawMouseWheelEventArgs"), All, null,
            [MouseDevice, (ulong)Environment.TickCount64, Root(t), at, new Vector(0, notches), Flags("RawInputModifiers", "")], null)!;
        Send(t, args);
    }

    /// <summary>A drag from another program, as the system reports it.</summary>
    public static void Drag(TopLevel t, string what, Point at, IDataTransfer data)
    {
        var device = T("DragDropDevice").GetField("Instance", All)!.GetValue(null);
        Send(t, Activator.CreateInstance(T("Raw.RawDragEvent"), All, null,
            [device, Flags("Raw.RawDragEventType", what), Root(t), at, data, DragDropEffects.Copy | DragDropEffects.Link, Flags("RawInputModifiers", "")], null)!);
    }

    private static object KeyboardDevice()
    {
        if (_keyboard != null) return _keyboard;
        var locator = typeof(AvaloniaLocator);
        var current = locator.GetProperty("Current", All)!.GetValue(null)!;
        return _keyboard = current.GetType().GetMethod("GetService", All)!.Invoke(current, [T("IKeyboardDevice")]) ?? throw new InvalidOperationException("No keyboard device");
    }

    public static void Key(TopLevel t, Key key, KeyModifiers mods)
    {
        var names = string.Join(", ", new[] { (KeyModifiers.Control, "Control"), (KeyModifiers.Shift, "Shift"), (KeyModifiers.Alt, "Alt"), (KeyModifiers.Meta, "Meta") }.Where(m => mods.HasFlag(m.Item1)).Select(m => m.Item2));
        foreach (var type in new[] { "KeyDown", "KeyUp" })
        {
            var ctor = T("Raw.RawKeyEventArgs").GetConstructors(All).OrderByDescending(c => c.GetParameters().Length).First();
            object?[] given = [KeyboardDevice(), (ulong)Environment.TickCount64, Root(t), Flags("Raw.RawKeyEventType", type), key, Flags("RawInputModifiers", names), PhysicalKey.None, null, KeyDeviceType.Keyboard];
            Send(t, ctor.Invoke(given[..ctor.GetParameters().Length]));
        }
    }

    public static void Text(TopLevel t, string text) =>
        Send(t, Activator.CreateInstance(T("Raw.RawTextInputEventArgs"), All, null, [KeyboardDevice(), (ulong)Environment.TickCount64, Root(t), text], null)!);

    // ---- popups

    private static readonly List<WeakReference<Avalonia.Controls.Primitives.Popup>> Seen = [];

    public static void Start() => Avalonia.Controls.Primitives.Popup.IsOpenProperty.Changed.AddClassHandler<Avalonia.Controls.Primitives.Popup>((p, _) =>
    {
        Seen.RemoveAll(w => !w.TryGetTarget(out var t) || ReferenceEquals(t, p));
        if (p.IsOpen) Seen.Add(new(p));
    });

    /// <summary>The open popups, the latest first.</summary>
    public static IEnumerable<TopLevel> Popups()
    {
        foreach (var w in Enumerable.Reverse(Seen).ToList())
            if (w.TryGetTarget(out var p) && p.IsOpen && p.Child is { } child && TopLevel.GetTopLevel(child) is PopupRoot { IsVisible: true } root) yield return root;
    }
}
