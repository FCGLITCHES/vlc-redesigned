using System.IO;
using System.Windows;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>The first start's welcome, the word about telemetry, restarts and new versions.</summary>
public partial class MainWindow
{
    private void InitWelcome()
    {
        FollowTelemetry();
        Task.Run(DefaultPlayer.Keep);
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            if (_settings.Reopen is { Length: > 0 } playing)
            {
                _settings.Reopen = "";
                _settings.Save();
                if (_player.Current == null && File.Exists(playing)) OpenPaths([playing]);
            }
            // A first start that came with a file is for watching that file; the welcome waits for the next one, and telemetry for the welcome.
            if (_settings.FirstRun && _player.Current == null) ShowWelcome();
            else if (!_settings.FirstRun && _player.Current == null) TellAboutTelemetry();
            Updater.Tidy();
            // A version fetched earlier is offered again at each start; GitHub is asked once a day.
            if (!G.Bool("general.updates") || (!Updater.Waiting && DateTime.UtcNow - _settings.UpdateAsked < TimeSpan.FromDays(1))) return;
            await Task.Delay(8000);
            _settings.UpdateAsked = DateTime.UtcNow;
            await Updater.Check(download: true);
            OfferUpdate();
        });
    }

    private void ShowWelcome()
    {
        // Closed before the step that says so, telemetry waits for the next start, which tells about it on its own.
        bool told = WelcomeDialog.Show(SettingsOrThis, _settings, AddWelcomeFolder, first: _settings.FirstRun);
        _settings.FirstRun = false;
        if (told) _settings.TelemetryShown = _settings.TelemetryDeviceShown = true;
        _settings.Save();
        FollowTelemetry();
        RenderLibrary();
        if (Tone.Wanted(G.Get("general.theme")) != Tone.Light) RestartApp();
    }

    private Window SettingsOrThis => _settingsWindow is { IsVisible: true } s ? s : this;

    private bool AddWelcomeFolder(bool video)
    {
        var folders = PickFolders(video ? "Add Video Folder" : "Add Music Folder");
        AddFoldersTo(video, folders);
        return folders.Length > 0;
    }

    /// <summary>Telemetry is on unless it was turned off, but nothing is counted or sent before the user was told about it.</summary>
    private void FollowTelemetry()
    {
        Usage.TellDevice = _settings.TelemetryDeviceShown;
        Usage.Follow(G.Bool(Usage.Key) && _settings.TelemetryShown);
    }

    /// <summary>For those who had the app before it had telemetry, or before that said what the computer is. Shown once.</summary>
    private void TellAboutTelemetry()
    {
        if (!Usage.Available || App.ReopenWith != null || (_settings.TelemetryShown && (_settings.TelemetryDeviceShown || !G.Bool(Usage.Key)))) return;
        if (UsageDialog.TurnedOff(this, again: _settings.TelemetryShown)) G.Set(Usage.Key, false);
        _settings.TelemetryShown = _settings.TelemetryDeviceShown = true;
        _settings.Save();
        FollowTelemetry();
    }

    /// <summary>Closes the window and opens it again with what was playing (the theme is read once, at the start).</summary>
    private void RestartApp()
    {
        App.ReopenWith = _player.Current is { } now && File.Exists(now) ? now : "";
        Close();
    }

    private async void RestartToUpdate()
    {
        if (!await Updater.Prepare()) return;
        Usage.Count("update");
        _settings.Reopen = _player.Current is { } now && File.Exists(now) ? now : "";
        App.UpdateOnExit = true;
        App.ReopenWith = "";
        Close();
    }

    private void OfferUpdate()
    {
        if (Updater.State == UpdateState.Ready)
            ShowToast("ui-info", $"Version {Updater.Latest} is ready", "It takes a moment, and opens what you're playing again.", "Restart to update", RestartToUpdate);
        else if (Updater.State == UpdateState.Available)
            ShowToast("ui-info", $"Version {Updater.Latest} is out", $"You have {Updater.Current}.", "Download", () => Links.Open(Updater.DownloadPage));
    }
}
