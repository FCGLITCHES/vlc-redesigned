using System.Windows.Media;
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
        InitTray();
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

    // ---------------------------------------------------------------- fit to video, compact start

    /// <summary>"Resize window to fit video": the picture at its own pixel size, kept within 85% of the screen.</summary>
    private void FitWindowToVideo()
    {
        var mode = G.Get("interface.resize");
        if (mode == "Never" || !Video.HasVideo || _player.Current is not { } cur) return;
        if (_fullscreen || _pip || WindowState != WindowState.Normal || _libMode == LibMode.Full) return;
        if (mode == "Always" ? _resizedFor == cur : _resizedOnce) return;
        var px = Video.VideoSize;
        if (px.IsEmpty || px.Width < 16 || px.Height < 16 || Video.ActualWidth < 1 || WorkPixels() is not { } work) return;
        _resizedFor = cur;
        _resizedOnce = true;

        var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        double extraW = ActualWidth - Video.ActualWidth, extraH = ActualHeight - Video.ActualHeight;
        double maxW = (work.Right - work.Left) / dpi.M11 * 0.85 - extraW;
        double maxH = (work.Bottom - work.Top) / dpi.M22 * 0.85 - extraH;
        double w = px.Width / dpi.M11, h = px.Height / dpi.M22;
        double scale = Math.Min(1, Math.Min(maxW / w, maxH / h));
        double newW = Math.Max(MinWidth, w * scale + extraW), newH = Math.Max(MinHeight, h * scale + extraH);

        // Keep the window centred where it was, inside the work area.
        double workL = work.Left / dpi.M11, workT = work.Top / dpi.M22;
        double workR = work.Right / dpi.M11, workB = work.Bottom / dpi.M22;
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

    // ---------------------------------------------------------------- libVLC dialogs

    /// <summary>
    /// libVLC asks through these for errors (unreadable file, codec missing), logins and questions such as the TLS
    /// "Insecure site" one. "Verify certificates" off accepts an unknown certificate for 24 hours; on, it is refused.
    /// "Show confirmation and error dialogs" decides whether the rest pop up or go to the on-screen message.
    /// </summary>
    private readonly Dictionary<string, long> _vlcErrors = new();   // when each was last said

    private void InitDialogs()
    {
        _player.LibVlc.SetDialogHandlers(
            (title, text) =>
            {
                title ??= "";
                text ??= "";
                // Without a working sound output libVLC says so for every piece of sound, a hundred times a second.
                lock (_vlcErrors)
                {
                    long now = Environment.TickCount64;
                    bool again = _vlcErrors.TryGetValue(title + text, out long last) && now - last < 10_000;
                    _vlcErrors[title + text] = now;
                    if (again) return Task.CompletedTask;
                }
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
#if DESKTOP_PORT
        Platform.LibVlcLoader.RepairDialogs(_player.LibVlc);
#endif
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

    // ---------------------------------------------------------------- native

}
