using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

// Commands are reachable only through the opt-in test script; clicks use real input on this process's pixels.
public partial class MainWindow
{
    private LibVLCSharp.Shared.MediaStats? _auditNativeStart;
    private long _auditNativeTick, _auditNativeMediaTime;

    private void AuditNativeWindow(string action)
    {
        if (action.Equals("start", StringComparison.OrdinalIgnoreCase))
        {
            _auditNativeStart = _player.Statistics;
            _auditNativeTick = Environment.TickCount64;
            _auditNativeMediaTime = _player.Time;
        }
        else if (_auditNativeStart is { } before && _player.Statistics is { } after)
        {
            long wallMs = Environment.TickCount64 - _auditNativeTick;
            Diagnostics.Note("NATIVE_WINDOW " + JsonSerializer.Serialize(new
            {
                wallMs, mediaMs = _player.Time - _auditNativeMediaTime, requestedRate = _player.Rate,
                lostPictures = after.LostPictures - before.LostPictures,
                lostAudioBuffers = after.LostAudioBuffers - before.LostAudioBuffers,
                playedAudioBuffers = after.PlayedAudioBuffers - before.PlayedAudioBuffers,
                decodedVideo = after.DecodedVideo - before.DecodedVideo,
                displayedPictures = after.DisplayedPictures - before.DisplayedPictures,
                renderer = _player.NativeOutput ? "native" : "callback",
                startupLostPictures = before.LostPictures, startupLostAudioBuffers = before.LostAudioBuffers,
            }));
        }
    }

    private IEnumerable<FrameworkElement> AuditControls()
    {
        foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>())
        {
            GetWindowThreadProcessId(source.Handle, out uint pid);
            if (pid != (uint)Environment.ProcessId || source.RootVisual is not DependencyObject root) continue;
            foreach (var e in new[] { root }.Concat(Descendants(root)).OfType<FrameworkElement>())
                if (e.IsVisible && (e is ButtonBase or MenuItem
                    || e is Border && (AutomationProperties.GetAutomationId(e) is "Action" or "Dropdown"
                        || e.ReadLocalValue(CursorProperty) == Cursors.Hand))) yield return e;
        }
    }

    private static string AuditCaption(FrameworkElement e)
    {
        var accessibleName = AutomationProperties.GetName(e);
        if (accessibleName.Length > 0) return accessibleName;
        if (e is MenuItem menu)
            return menu.Header is FrameworkElement head ? string.Join(" ", Texts(head)) : menu.Header?.ToString()?.Replace("_", "") ?? "";
        if (e.ToolTip is string tip && tip.Length > 0) return tip;
        var text = string.Join(" ", Texts(e));
        if (text is "ON" or "OFF" && VisualTreeHelper.GetParent(e) is DependencyObject parent)
            return Texts(parent).FirstOrDefault(t => t is not ("ON" or "OFF")) ?? text;
        return text.Length > 0 ? text : e.Name;
    }

    private FrameworkElement AuditFind(string selector)
    {
        var match = Regex.Match(selector, @"^(.*?)(?:#(\d+))?$");
        string name = match.Groups[1].Value;
        int index = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        var controls = AuditControls().ToArray();
        var named = controls.Where(e => e.Name.Length > 0 && e.Name == name).ToArray();
        var items = named.Length > 0 ? named.AsEnumerable() : controls
            .Where(e => AuditCaption(e).Equals(name, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => PresentationSource.FromVisual(e)?.RootVisual is not Window)
            .ThenByDescending(e => (PresentationSource.FromVisual(e) as HwndSource)?.Handle == GetForegroundWindow());
        return items.ElementAtOrDefault(index) ?? throw new InvalidDataException("button not found: " + selector);
    }

    private async Task AuditClick(string selector)
    {
        var target = AuditFind(selector);
        if (!target.IsEnabled || !target.IsHitTestVisible) throw new InvalidDataException("button disabled: " + selector);
        target.BringIntoView();
        target.UpdateLayout();
        await Task.Delay(120);
        var point = target.PointToScreen(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        var at = new ClickPoint { X = (int)point.X, Y = (int)point.Y };
        GetWindowThreadProcessId(WindowFromPoint(at), out uint pid);
        if (pid != (uint)Environment.ProcessId) throw new InvalidDataException($"button covered: {selector} point={at.X},{at.Y} pid={pid} hwnd={WindowFromPoint(at)}");
        if (PresentationSource.FromVisual(target) is HwndSource owner
            && GetAncestor(WindowFromPoint(at), 2) != owner.Handle)
            throw new InvalidDataException("button covered by another owned window: " + selector);
        if (PresentationSource.FromVisual(target)?.RootVisual is UIElement root)
        {
            var hit = root.InputHitTest(root.PointFromScreen(point)) as DependencyObject;
            while (hit != null && hit != target) hit = VisualTreeHelper.GetParent(hit);
            if (hit == null) throw new InvalidDataException("button hit test missed: " + selector);
        }
        GetCursorPos(out var saved);
        Diagnostics.Note("AUDIT_CLICK_BEGIN " + selector);
        _auditKeyTarget = null;
        bool Over() => Mouse.DirectlyOver is DependencyObject d && (d == target || target.IsAncestorOf(d));
        bool Still() => GetCursorPos(out var p) && p.X == at.X && p.Y == at.Y;
        string Where() => GetCursorPos(out var p) ? $"{p.X},{p.Y}" : "unknown";
        bool pressed = false;
        IntPtr hook = IntPtr.Zero, keyHook = IntPtr.Zero;
        try
        {
            // The pointer is shared with whoever sits at the machine: press only once WPF itself sees it over the
            // target. A press is never repeated (a second click would undo a toggle); if the pointer moved during
            // it, that is logged and the script's next assertion decides.
            for (int attempt = 1; ; attempt++)
            {
                SetCursorPos(at.X, at.Y);
                for (int i = 0; i < 25 && !(Still() && Over()); i++) { await Task.Delay(20); if (!Still()) SetCursorPos(at.X, at.Y); }
                Diagnostics.Note($"AUDIT_INPUT {selector} at={at.X},{at.Y} over={Mouse.DirectlyOver?.GetType().Name} captured={Mouse.Captured?.GetType().Name} attempt={attempt}");
                if (Still() && Over()) break;
                if (attempt == 3) throw new InvalidDataException($"input interrupted (pointer at {Where()}, not on the target): {selector}");
                await Task.Delay(300);
            }
            // Count physical (non-injected) mouse events from the press until WPF has routed the release: if anyone
            // touches the mouse meanwhile, the run is reported as interrupted instead of passing or failing the app.
            _auditHumanInput = 0;
            _auditMouseHook ??= AuditMouseHook;
            _auditKeyHook ??= AuditKeyHook;
            hook = SetWindowsHookEx(14, _auditMouseHook, GetModuleHandle(null), 0);
            keyHook = SetWindowsHookEx(13, _auditKeyHook, GetModuleHandle(null), 0);
            SendButton(0x0002);
            pressed = true;
            await Task.Delay(50);
            string down = Where();
            SendButton(0x0004);
            pressed = false;
            if (down != $"{at.X},{at.Y}") Diagnostics.Note($"AUDIT_INPUT_MOVED {selector} pointer={down} during the press");
        }
        finally
        {
            if (pressed) SendButton(0x0004);
            // Let WPF route the release before restoring the pointer; custom surfaces do not capture it.
            await Task.Delay(100);
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            SetCursorPos(saved.X, saved.Y);
            // Keys typed for another app land here once the click has activated this window (Space toggles play).
            if (keyHook != IntPtr.Zero) { await Task.Delay(250); UnhookWindowsHookEx(keyHook); }
        }
        if (_auditHumanInput > 0)
        {
            Diagnostics.Note($"AUDIT_INPUT_HUMAN {selector} events={_auditHumanInput} first: {_auditHumanFirst}");
            throw new InvalidDataException($"input interrupted by physical mouse/keyboard use ({_auditHumanInput} events): {selector}");
        }
        Diagnostics.Note("AUDIT_CLICK " + selector);
    }

    /// <summary>Where the last focuscontrol put keyboard focus; realkey refuses to send if focus has left it.</summary>
    private FrameworkElement? _auditKeyTarget;

    private async Task AuditFocus(string selector)
    {
        var target = AuditFind(selector);
        target.BringIntoView();
        target.UpdateLayout();
        await Task.Delay(100);
        Keyboard.Focus(target);
        await Task.Delay(100);
        bool focused = ReferenceEquals(Keyboard.FocusedElement, target);
        _auditKeyTarget = focused ? target : null;
        Diagnostics.Note($"AUDIT_FOCUS {selector} success={focused} id={AutomationProperties.GetAutomationId(target)}");
        if (!focused) throw new InvalidDataException("button could not take keyboard focus: " + selector);
    }

    private Dictionary<string, string> AuditState()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        string Value(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        string Spectrum(string key) => Regex.Match(Visualizer.Describe(), key + @"=(\d+)").Groups[1].Value;
        var snapshots = Path.Combine(Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") ?? "", "snapshots");
        return new()
        {
            ["state"] = _player.State.ToString(), ["index"] = Value(_player.Index), ["queue"] = Value(_player.Queue.Count),
            ["renderer"] = _player.NativeOutput ? "native" : "callback",
            ["nativeVisible"] = Value(_nativeActive && _nativeVideo != IntPtr.Zero && WindowState != WindowState.Minimized),
            ["overlayVisible"] = Value(_videoOverlay?.IsVisible == true), ["routeChanges"] = Value(_nativeChanges),
            ["converted"] = Value(Video.FramesShown), ["nativeDisplayed"] = Value(_player.Statistics?.DisplayedPictures),
            ["nativeLost"] = Value(_player.Statistics?.LostPictures),
            ["time"] = Value(_player.Time), ["rate"] = Value(_player.Rate), ["mute"] = Value(_player.Muted),
            ["volume"] = Value(_player.Volume), ["panel"] = _panel.ToString(), ["settingsTab"] = Value(_settingsTab),
            ["remainingTime"] = Value(_settings.ShowRemainingTime), ["timeEditor"] = Value(CurrentTimeEditor.IsVisible),
            ["tracksTab"] = Value(_tracksTab), ["playlistTab"] = Value(_playlistTab), ["library"] = _libMode.ToString(),
            ["fullscreen"] = Value(_fullscreen), ["pip"] = Value(_pip), ["window"] = WindowState.ToString(),
            ["settings"] = Value(_settingsWindow?.IsVisible == true), ["profile"] = _settings.Profile,
            ["settingsPage"] = _settingsWindow?.ActivePage ?? "",
            ["topmost"] = Value(Topmost),
            ["stats"] = Value(_settings.Playback.ShowStatistics), ["sleep"] = _sleep.Mode.ToString(),
            ["sleepHidden"] = Value(_settings.Playback.HideSleepCountdown), ["recording"] = Value(_recording),
            ["brightness"] = Value(_settings.Video.Brightness), ["gamma"] = Value(_settings.Video.Gamma),
            ["sharpen"] = Value(_settings.Video.Sharpen), ["banding"] = Value(_settings.Video.Banding),
            ["grain"] = Value(_settings.Video.FilmGrain), ["flip"] = Value(_settings.Video.Flip),
            ["rotation"] = Value(_settings.Video.Rotation), ["zoom"] = Value(_settings.Video.Zoom),
            ["repeatOne"] = Value(_player.RepeatOne), ["loop"] = Value(_player.Loop),
            ["subtitleTimeline"] = Value(_settings.Playback.SubtitleLines),
            ["bookmarks"] = Value(_settings.Bookmarks.Values.Sum(v => v.Count)),
            ["snapshots"] = Value(Directory.Exists(snapshots) ? Directory.GetFiles(snapshots, "*.png").Length : 0),
            ["menuOpen"] = Value(VlcRedesign.Controls.Kit.IsPopupOpen(MoreButton)),
            ["spectrumChunks"] = Spectrum("cacheChunks"), ["spectrumBytes"] = Spectrum("cacheBytes"),
            ["privateBytes"] = Value(process.PrivateMemorySize64), ["allocatedBytes"] = Value(GC.GetTotalAllocatedBytes()),
            ["cpuSeconds"] = Value(process.TotalProcessorTime.TotalSeconds), ["threads"] = Value(process.Threads.Count),
            ["visualizer"] = Visualizer.Describe(), ["lastOsd"] = _osd?.Text ?? "",
            ["queueHighlight"] = Value(_queueNames == null ? "none" : _queueNames.FindIndex(n => ReferenceEquals(n.Foreground, VlcRedesign.Controls.Kit.Accent)) == _player.Index ? "ok" : "wrong"),
            ["libHighlight"] = LibHighlightState(),
        };
    }

    /// <summary>"ok" when the library rows on show highlight exactly the playing item (or none when it is not listed).</summary>
    private string LibHighlightState()
    {
        if (_libListHost?.Content is not DependencyObject top) return "none";
        var lit = new List<string>();
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Walk(DependencyObject d)
        {
            if (d is Border { ToolTip: string path, Child: Grid g })
            {
                listed.Add(path);
                if (g.Children.OfType<TextBlock>().Any(t => ReferenceEquals(t.Foreground, VlcRedesign.Controls.Kit.Accent))) lit.Add(path);
            }
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Walk(c);
        }
        Walk(top);
        var cur = _player.Current;
        bool ok = cur != null && listed.Contains(cur) ? lit.Count == 1 && string.Equals(lit[0], cur, StringComparison.OrdinalIgnoreCase) : lit.Count == 0;
        return ok ? "ok" : $"wrong lit={lit.Count} listed={listed.Count}";
    }

    private void AuditAssert(string expression)
    {
        var m = Regex.Match(expression, @"^([\w.-]+)\s*(==|!=|<=|>=|<|>|contains)\s*(.*)$");
        string? actual = null;
        if (m.Success && m.Groups[1].Value.StartsWith("general.", StringComparison.Ordinal)) actual = G.Get(m.Groups[1].Value[8..]);
        else if (m.Success) AuditState().TryGetValue(m.Groups[1].Value, out actual);
        if (!m.Success || actual == null)
            throw new InvalidDataException("invalid assertion: " + expression);
        string op = m.Groups[2].Value, expected = m.Groups[3].Value;
        bool success;
        if (op is "==" or "!=") success = actual.Equals(expected, StringComparison.OrdinalIgnoreCase) == (op == "==");
        else if (op == "contains") success = actual.Contains(expected, StringComparison.OrdinalIgnoreCase);
        else
        {
            double a = double.Parse(actual, CultureInfo.InvariantCulture), b = double.Parse(expected, CultureInfo.InvariantCulture);
            success = op switch { "<" => a < b, ">" => a > b, "<=" => a <= b, ">=" => a >= b, _ => false };
        }
        Diagnostics.Note($"AUDIT_ASSERT {(success ? "PASS" : "FAIL")} {expression}; actual={actual}");
        if (!success)
        {
            AuditStateNote("assertion-failure");
            throw new InvalidDataException("assertion failed: " + expression + "; actual=" + actual);
        }
    }

    private void AuditStateNote(string label) => Diagnostics.Note("AUDIT_STATE " + label + " " + JsonSerializer.Serialize(AuditState()));

    private void AuditInventory(string label)
    {
        var rows = AuditControls().Select(e => new
        {
            name = e.Name, label = AuditCaption(e), type = e.GetType().Name, enabled = e.IsEnabled,
            focusable = e.Focusable, id = AutomationProperties.GetAutomationId(e), width = e.ActualWidth, height = e.ActualHeight,
            iconOffset = IconOffset(e),
        }).ToArray();
        var dir = Environment.GetEnvironmentVariable("VLC_REDESIGN_TRACE") ?? throw new InvalidDataException("inventory requires a trace directory");
        string file = "buttons-" + Regex.Replace(label, @"[^\w.-]", "_") + ".json";
        File.WriteAllText(Path.Combine(dir, file), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        Diagnostics.Note($"AUDIT_INVENTORY {label} count={rows.Length}");
    }

    /// <summary>How far the first icon's centre sits from its control's centre, "dx,dy" in DIPs; null without an icon.</summary>
    private static string? IconOffset(FrameworkElement e)
    {
        if (Descendants(e).OfType<SvgIcon>().FirstOrDefault(i => i.IsVisible) is not { } icon) return null;
        var c = icon.TransformToAncestor(e).Transform(new Point(icon.ActualWidth / 2, icon.ActualHeight / 2));
        return FormattableString.Invariant($"{c.X - e.ActualWidth / 2:0.#},{c.Y - e.ActualHeight / 2:0.#}");
    }

    private void AuditShowButton(string id)
    {
        if (!_czSlots.ContainsKey(id)) throw new InvalidDataException("unknown toolbar item: " + id);
        var layout = _layout.Clone();
        foreach (var zone in layout.Zones)
            zone.RemoveAll(item => item == id || CzPalette.Any(p => p.Id == item && !CzRepeatable.Contains(item) && item != "pip"));
        layout.TopLeft.Add(id);
        _layout = layout;
        ApplyLayout(layout);
    }

    private int _auditHumanInput;
    private string _auditHumanFirst = "";
    private MouseHookProc? _auditMouseHook;

    private IntPtr AuditMouseHook(int code, IntPtr message, IntPtr data)
    {
        // MSLLHOOKSTRUCT.flags: LLMHF_INJECTED (1) marks SendInput events, including the audit's own.
        if (code >= 0 && (System.Runtime.InteropServices.Marshal.ReadInt32(data, 12) & 1) == 0 && _auditHumanInput++ == 0)
            _auditHumanFirst = $"msg=0x{message.ToInt64():X} flags={System.Runtime.InteropServices.Marshal.ReadInt32(data, 12)} at={System.Runtime.InteropServices.Marshal.ReadInt32(data, 0)},{System.Runtime.InteropServices.Marshal.ReadInt32(data, 4)}";
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private MouseHookProc? _auditKeyHook;

    private IntPtr AuditKeyHook(int code, IntPtr message, IntPtr data)
    {
        // KBDLLHOOKSTRUCT.flags: LLKHF_INJECTED (0x10).
        if (code >= 0 && (System.Runtime.InteropServices.Marshal.ReadInt32(data, 8) & 0x10) == 0 && _auditHumanInput++ == 0)
            _auditHumanFirst = $"key vk=0x{System.Runtime.InteropServices.Marshal.ReadInt32(data, 0):X} msg=0x{message.ToInt64():X}";
        return CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private delegate IntPtr MouseHookProc(int code, IntPtr message, IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetWindowsHookEx(int type, MouseHookProc proc, IntPtr module, uint thread);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
