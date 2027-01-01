using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>The first start's welcome, the theme's restart and the daily look for a new version.</summary>
public partial class MainWindow
{
    private void InitWelcome()
    {
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            // A first start that came with a file is for watching that file; the welcome waits for the next one.
            if (_settings.FirstRun && _player.Current == null) ShowWelcome();
            if (!G.Bool("general.updates") || DateTime.UtcNow - _settings.UpdateAsked < TimeSpan.FromDays(1)) return;
            await Task.Delay(8000);
            _settings.UpdateAsked = DateTime.UtcNow;
            await CheckForUpdates(quiet: true);
        });
    }

    private void ShowWelcome()
    {
        WelcomeDialog.Show(this, _settings, video => { if (video) AddVideoFolder(); else AddMusicFolder(); });
        _settings.FirstRun = false;
        _settings.Save();
        RenderLibrary();
        if (Tone.Wanted(G.Get("general.theme")) != Tone.Light) RestartApp();
    }

    /// <summary>Closes the window and opens it again with what was playing (the theme is read once, at the start).</summary>
    private void RestartApp()
    {
        App.ReopenWith = _player.Current is { } now && File.Exists(now) ? now : "";
        Close();
    }

    private async Task CheckForUpdates(bool quiet)
    {
        try
        {
            if (await UpdateCheck.Newer() is { } found)
                ShowToast("ui-info", $"Version {found.Version} is out", $"You have {UpdateCheck.Current}.", "See what's new", () =>
                {
                    try { Process.Start(new ProcessStartInfo(found.Page) { UseShellExecute = true }); }
                    catch (System.ComponentModel.Win32Exception) { }
                });
            else if (!quiet) ShowToast("ui-info", "You have the newest version", $"VLC Redesign {UpdateCheck.Current}");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Diagnostics.Note("update check: " + ex.Message);
            if (!quiet) ShowToast("ui-info", "Couldn't check for a new version", "GitHub didn't answer. Try again later.");
        }
    }
}
