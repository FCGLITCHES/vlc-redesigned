using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Interface and privacy settings that change how the window behaves rather than what plays: bar visibility and
/// auto-hide, the fullscreen screen, fit-to-video resizing, compact start, taskbar progress, the tray icon and
/// track notifications, libVLC's error / question dialogs, and the history exclusion list.
/// </summary>
public partial class MainWindow
{
    private TrayIcon? _tray;
    private DispatcherTimer? _trayHide;
    private string? _resizedFor;
    private bool _resizedOnce, _compactDone;
    private Regex? _historyExclude;

    /// <summary>Windowed auto-hide "Always": the picture fills the window and the bars float over it.</summary>
    private bool OverlayChrome => !_fullscreen && !_pip && !_uiHidden && _libMode == LibMode.Closed
        && G.Get("interface.autohide") == "Always" && _player.Current != null && Video.HasVideo;

    /// <summary>The bars sit over the picture and go away when the pointer rests.</summary>
    private bool ChromeAutoHides => _fullscreen || OverlayChrome;

    /// <summary>"Show window decorations" off drops the title bar; the library needs its header, fullscreen shows it over the video.</summary>
    private bool TopBarWanted => _fullscreen || _libMode != LibMode.Closed || G.Bool("interface.decorations");

    private void InitBehaviour()
    {
        Video.VideoSizeChanged += (_, _) =>
        {
            PlaceVideo();
            FitWindowToVideo();
            // The first frame often lands after Playing: whichever comes second starts compact mode.
            if (_player.State == PlaybackState.Playing && Video.HasVideo) EnterCompactOnce();
        };
        _player.StateChanged += (_, s) =>
        {
            // Overlay bars start their hide timer once the video plays, and come back when it stops.
            if (!_pip) SyncChrome();
            if (s == PlaybackState.Playing && Video.HasVideo) EnterCompactOnce();
            UpdateTaskbarProgress();
        };
        _player.TimeChanged += (_, _) => UpdateTaskbarProgress();
        _player.CurrentChanged += (_, path) => NotifyTrack(path);
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized && _tray != null) _tray.ToolTip = TrayTip(); };
        Closed += (_, _) => { _tray?.Dispose(); _tray = null; };
        InitDialogs();
        InitRemote();
    }

    private void ApplyBehaviour(string? key)
    {
        bool All(string k) => key == null || key == k;

        if (key is "interface.autohide" or "interface.decorations" or "interface.fscontrols") PlaceVideo();
        if (All("interface.tray")) ApplyTray();
        if (All("interface.taskbar")) UpdateTaskbarProgress();
        if (All("privacy.exclude")) _historyExclude = ExcludePattern(G.Get("privacy.exclude"));
        ApplyRemote(key);
    }

    /// <summary>Puts the bars in the state the window's mode asks for.</summary>
    private void SyncChrome()
    {
        if (_pip) return;
        if (_uiHidden)
        {
            _idleTimer.Stop();
            TopBar.Visibility = ControlsBar.Visibility = Visibility.Collapsed;
            return;
        }
        if (ChromeAutoHides)
        {
            ShowFullscreenChrome();
            return;
        }
        _idleTimer.Stop();
        Cursor = null;
        ControlsBar.Visibility = Visibility.Visible;
        TopBar.Visibility = TopBarWanted ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- fullscreen screen

    /// <summary>The monitor "Open fullscreen on" picks; the window's own when that screen is missing.</summary>
    private Native.MONITORINFO? FullscreenMonitor()
    {
        var current = Native.MonitorFor(_hwnd);
        var choice = G.Get("interface.fullscreenscreen");
        if (!choice.StartsWith("Primary", StringComparison.Ordinal) && !choice.StartsWith("Secondary", StringComparison.Ordinal))
            return current;
        bool primary = choice.StartsWith("Primary", StringComparison.Ordinal);
        var all = Monitors();
        var pick = all.FirstOrDefault(m => (m.dwFlags & 1) != 0 == primary);
        // "Secondary" on a single screen, or the primary not found: stay where the window is.
        return pick.cbSize != 0 ? pick : current;
    }

    /// <summary>Another screen may use another scale: once Windows has moved the window there, size it in pixels.</summary>
    private void CoverMonitor(Native.MONITORINFO mon)
    {
        var r = mon.rcMonitor;
        if (Native.MonitorFor(_hwnd) is { } now && now.rcMonitor.Equals(r)) return;
        void Place()
        {
            if (!_fullscreen) return;
            SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        Place();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);
    }

    private static List<Native.MONITORINFO> Monitors()
    {
        var list = new List<Native.MONITORINFO>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (Native.GetMonitorInfo(monitor, ref info)) list.Add(info);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // ---------------------------------------------------------------- fit to video, compact start

    /// <summary>"Resize window to fit video": the picture at its own pixel size, kept within 85% of the screen.</summary>
    private void FitWindowToVideo()
    {
        var mode = G.Get("interface.resize");
        if (mode == "Never" || !Video.HasVideo || _player.Current is not { } cur) return;
        if (_fullscreen || _pip || WindowState != WindowState.Normal || _libMode == LibMode.Full) return;
        if (mode == "Always" ? _resizedFor == cur : _resizedOnce) return;
        var px = Video.VideoSize;
        if (px.IsEmpty || px.Width < 16 || px.Height < 16 || Video.ActualWidth < 1 || Native.MonitorFor(_hwnd) is not { } mon) return;
        _resizedFor = cur;
        _resizedOnce = true;

        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
        double extraW = ActualWidth - Video.ActualWidth, extraH = ActualHeight - Video.ActualHeight;
        double maxW = (mon.rcWork.Right - mon.rcWork.Left) / dpi.M11 * 0.85 - extraW;
        double maxH = (mon.rcWork.Bottom - mon.rcWork.Top) / dpi.M22 * 0.85 - extraH;
        double w = px.Width / dpi.M11, h = px.Height / dpi.M22;
        double scale = Math.Min(1, Math.Min(maxW / w, maxH / h));
        double newW = Math.Max(MinWidth, w * scale + extraW), newH = Math.Max(MinHeight, h * scale + extraH);

        // Keep the window centred where it was, inside the work area.
        double workL = mon.rcWork.Left / dpi.M11, workT = mon.rcWork.Top / dpi.M22;
        double workR = mon.rcWork.Right / dpi.M11, workB = mon.rcWork.Bottom / dpi.M22;
        double left = Math.Clamp(Left + (Width - newW) / 2, workL, Math.Max(workL, workR - newW));
        double top = Math.Clamp(Top + (Height - newH) / 2, workT, Math.Max(workT, workB - newH));
        Width = newW;
        Height = newH;
        Left = left;
        Top = top;
    }

    /// <summary>"Start in compact mode": the first video of the session plays with the interface hidden.</summary>
    private void EnterCompactOnce()
    {
        if (_compactDone) return;
        _compactDone = true;
        if (G.Bool("interface.compact") && !_uiHidden && !_fullscreen && !_pip) ToggleHideUi();
    }

    // ---------------------------------------------------------------- taskbar

    private void UpdateTaskbarProgress()
    {
        bool show = G.Bool("interface.taskbar") && _length > 0
            && _player.State is PlaybackState.Playing or PlaybackState.Paused;
        if (!show)
        {
            if (TaskbarItemInfo != null) TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
            return;
        }
        TaskbarItemInfo ??= new TaskbarItemInfo();
        TaskbarItemInfo.ProgressState = _player.State == PlaybackState.Paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
        TaskbarItemInfo.ProgressValue = Math.Clamp((double)_time / _length, 0, 1);
    }

    // ---------------------------------------------------------------- tray icon and notifications

    private void ApplyTray()
    {
        _trayHide?.Stop();
        if (G.Bool("interface.tray") || _screenRec != null)
        {
            EnsureTray().Visible = true;
            _tray!.ToolTip = TrayTip();
        }
        else if (_tray != null)
        {
            _tray.Visible = false;
            // The window may have been hidden to the tray: never leave it unreachable.
            if (!IsVisible) RestoreFromTray();
        }
    }

    private TrayIcon EnsureTray()
    {
        if (_tray != null) return _tray;
        _tray = new TrayIcon();
        _tray.Clicked += () =>
        {
            if (IsVisible && WindowState != WindowState.Minimized && IsActive) Hide();
            else RestoreFromTray();
        };
        _tray.MenuRequested += ShowTrayMenu;
        return _tray;
    }

    private void RestoreFromTray()
    {
        Show();
        BringToFront();
    }

    private string TrayTip() => _player.Current != null ? $"{TitleText.Text} - VLC Media Player" : "VLC Media Player";

    private void ShowTrayMenu()
    {
        if (_tray == null) return;
        var menu = NewMenu(this, PlacementMode.MousePoint, 200);
        // While the screen records, the tray icon is also a way to stop it.
        if (_screenRec is { } rec)
        {
            menu.Items.Add(Item("Stop Screen Recording", "menu-screen-record", null, () => _ = StopScreenRecording(), check: true));
            menu.Items.Add(Item(rec.Paused ? "Resume Recording" : "Pause Recording", rec.Paused ? "play" : "pause", null, ToggleScreenPause));
            if (_recBar?.Shrunk == true) menu.Items.Add(Item("Show Recording Controls", null, null, () => _recBar?.SetShrunk(false)));
            menu.Items.Add(new System.Windows.Controls.Separator());
        }
        bool playing = _player.State == PlaybackState.Playing;
        menu.Items.Add(Item(playing ? "Pause" : "Play", playing ? "pause" : "play", null, () =>
        {
            if (_player.Current == null) { RestoreFromTray(); OpenFiles(); }
            else _player.TogglePlay();
        }));
        menu.Items.Add(Item("Previous", "previous", null, _player.Previous));
        menu.Items.Add(Item("Next", "next", null, _player.Next));
        menu.Items.Add(new System.Windows.Controls.Separator());
        bool shown = IsVisible && WindowState != WindowState.Minimized;
        menu.Items.Add(Item(shown ? "Hide VLC" : "Show VLC", null, null, () => { if (shown) Hide(); else RestoreFromTray(); }));
        menu.Items.Add(Item("Quit", null, null, () => { if (!IsVisible) Show(); Close(); }));
        // The menu only closes on an outside click when the process owns the foreground.
        SetForegroundWindow(_tray.Handle);
        menu.IsOpen = true;
    }

    /// <summary>"Show a notification when the track changes", while the window is minimised or hidden in the tray.</summary>
    private void NotifyTrack(string? path)
    {
        if (_tray != null) _tray.ToolTip = TrayTip();
        // The file the app was started with is opened before the window is shown: decide once it is.
        if (path != null && PresentationSource.FromVisual(this) == null)
        {
            Dispatcher.BeginInvoke(() => { if (PresentationSource.FromVisual(this) != null && _player.Current == path) NotifyTrack(path); });
            return;
        }
        if (path == null || !G.Bool("interface.notify") || (IsVisible && WindowState != WindowState.Minimized)) return;
        if (_player.LastReason is not (PlayReason.Open or PlayReason.Advance)) return;
        var tray = EnsureTray();
        tray.Notify(TitleText.Text, FolderText.Text);
        if (G.Bool("interface.tray")) return;
        // Without the tray icon the notification borrows one; it goes again once the toast has had its time.
        _trayHide ??= new DispatcherTimer(TimeSpan.FromSeconds(10), DispatcherPriority.Background, (_, _) =>
        {
            _trayHide!.Stop();
            if (!G.Bool("interface.tray") && _screenRec == null && _tray != null) _tray.Visible = false;
        }, Dispatcher);
        _trayHide.Stop();
        _trayHide.Start();
    }

    // ---------------------------------------------------------------- libVLC dialogs

    /// <summary>
    /// libVLC asks through these for errors (unreadable file, codec missing), logins and questions such as the TLS
    /// "Insecure site" one. "Verify certificates" off accepts an unknown certificate for 24 hours; on, it is refused.
    /// "Show confirmation and error dialogs" decides whether the rest pop up or go to the on-screen message.
    /// </summary>
    private void InitDialogs()
    {
        _player.LibVlc.SetDialogHandlers(
            (title, text) =>
            {
                title ??= "";
                text ??= "";
                Dispatcher.BeginInvoke(() =>
                {
                    if (G.Bool("general.dialogs") && IsVisible) MessageDialog.Show(this, "VLC Media Player", title, text);
                    else ShowOsd(title.Length > 0 ? title : text);
                });
                return Task.CompletedTask;
            },
            (dialog, _, _, _, _, _) =>
            {
                // No password prompt: the item fails as it would with the login refused.
                dialog.Dismiss();
                return Task.CompletedTask;
            },
            (dialog, title, text, type, cancelText, firstAction, secondAction, token) =>
            {
                title ??= "";
                text ??= "";
                if (title.Contains("Insecure site", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("certificate", StringComparison.OrdinalIgnoreCase))
                {
                    // Both steps ("View certificate", then "Accept 24 hours") are the first action.
                    bool verify = G.Bool("network.verify");
                    Diagnostics.Note($"certificate question \"{title}\": {(verify ? "refused" : "accepted")}");
                    if (verify) dialog.Dismiss();
                    else dialog.PostAction(1);
                    return Task.CompletedTask;
                }
                Dispatcher.BeginInvoke(() => AskQuestion(dialog, title, text, cancelText, firstAction, secondAction, token));
                return Task.CompletedTask;
            },
            (_, _, _, _, _, _, _) => Task.CompletedTask,
            (_, _, _) => Task.CompletedTask);
    }

    private void AskQuestion(Dialog dialog, string title, string text, string? cancel, string? first, string? second,
        CancellationToken token)
    {
        if (!G.Bool("general.dialogs") || !IsVisible || token.IsCancellationRequested) { dialog.Dismiss(); return; }
        int action = !string.IsNullOrEmpty(first) ? 1 : 2;
        var ok = action == 1 ? first! : second ?? "OK";
        var dlg = MessageDialog.Create(this, "VLC Media Player", title, text, ok, string.IsNullOrEmpty(cancel) ? "Cancel" : cancel);
        using var reg = token.Register(() => Dispatcher.BeginInvoke(() => { if (dlg.IsVisible) dlg.Close(); }));
        if (dlg.ShowDialog() == true) dialog.PostAction(action);
        else dialog.Dismiss();
    }

    /// <summary>Asks before a destructive settings action when confirmations are on.</summary>
    private bool Confirm(string heading, string text, string ok)
    {
        if (!G.Bool("general.dialogs")) return true;
        Window owner = _settingsWindow is { IsVisible: true } s ? s : this;
        return MessageDialog.Show(owner, "VLC Media Player", heading, text, ok, "Cancel");
    }

    // ---------------------------------------------------------------- history exclusions

    /// <summary>"Never remember items matching": wildcards (* and ?) separated by ; or , against the path or file name.</summary>
    private static Regex? ExcludePattern(string value)
    {
        var parts = value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        var alternatives = parts.Select(p =>
        {
            var body = Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".");
            // A bare word ("private") matches anywhere; a pattern with wildcards or a slash matches the whole name / path.
            return p.IndexOfAny(['*', '?', '\\', '/']) < 0 ? body : "^" + body + "$";
        });
        return new Regex(string.Join("|", alternatives), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private bool ExcludedFromHistory(string path)
    {
        if (_historyExclude == null) return false;
        if (_historyExclude.IsMatch(path)) return true;
        try { return _historyExclude.IsMatch(Path.GetFileName(path)); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Clears Windows' recent list for the app (the jump list) too.</summary>
    private static void ClearJumpList()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("86c14003-4d6b-4ef3-a7b4-0506663b2e68"));
            if (type == null || Activator.CreateInstance(type) is not IApplicationDestinations dest) return;
            dest.RemoveAllDestinations();
            Marshal.ReleaseComObject(dest);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { }
    }

    [ComImport, Guid("12337d35-94c6-48a0-bce7-6a9c69d4d600"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationDestinations
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void RemoveDestination([MarshalAs(UnmanagedType.IUnknown)] object item);
        void RemoveAllDestinations();
    }

    // ---------------------------------------------------------------- native

    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
