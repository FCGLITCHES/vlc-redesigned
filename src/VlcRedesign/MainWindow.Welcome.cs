using System.IO;
using System.Windows;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>The first start's welcome, the question about usage, restarts and new versions.</summary>
public partial class MainWindow
{
    private void InitWelcome()
    {
        Usage.Follow(G.Get(Usage.Key) == "true");
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            if (_settings.Reopen is { Length: > 0 } playing)
            {
                _settings.Reopen = "";
                _settings.Save();
                if (_player.Current == null && File.Exists(playing)) OpenPaths([playing]);
            }
            // A first start that came with a file is for watching that file; the welcome and the question wait for the next one.
            if (_settings.FirstRun && _player.Current == null) ShowWelcome();
            else if (!_settings.FirstRun && _player.Current == null) AskAboutUsage();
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
        WelcomeDialog.Show(this, _settings, video => { if (video) AddVideoFolder(); else AddMusicFolder(); });
        _settings.FirstRun = false;
        _settings.Save();
        RenderLibrary();
        if (Tone.Wanted(G.Get("general.theme")) != Tone.Light) RestartApp();
        else AskAboutUsage();
    }

    /// <summary>Asked once. Closing the question is a no.</summary>
    private void AskAboutUsage()
    {
        if (!Usage.Available || App.ReopenWith != null || G.Get(Usage.Key) != Usage.Unasked) return;
        bool yes = UsageDialog.Ask(this);
        G.Set(Usage.Key, yes);
        _settings.Save();
        Usage.Follow(yes);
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
