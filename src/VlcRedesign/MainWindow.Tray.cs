using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>The icon next to the clock: playback while the window is hidden, and the notification of a new track.</summary>
public partial class MainWindow
{
    private TrayIcon? _tray;
    private DispatcherTimer? _trayHide;

    private void InitTray()
    {
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized && _tray != null) _tray.ToolTip = TrayTip(); };
        Closed += (_, _) => { _tray?.Dispose(); _tray = null; };
    }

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
}
