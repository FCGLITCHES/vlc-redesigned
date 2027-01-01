using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VlcRedesign.Services;

namespace VlcRedesign.Controls;

/// <summary>Where the update stands, and the one button that goes with it. About and Settings show the same one.</summary>
internal static class UpdateLine
{
    public static FrameworkElement Build(Action restart)
    {
        var title = Kit.Text("", 14, Kit.Fg1, FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        var note = Kit.Text("", 12.5, Kit.Fg3);
        note.Margin = new Thickness(0, 3, 0, 0);
        note.TextWrapping = TextWrapping.Wrap;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), Children = { title, note } };

        var label = Kit.Text("", 13, Kit.Accent, FontWeights.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(14, 0, 14, 0);
        Action act = () => { };
        var button = new Border
        {
            Background = Kit.AccentDim, CornerRadius = new CornerRadius(6), Height = 32, MinWidth = 100, VerticalAlignment = VerticalAlignment.Center,
            Child = Kit.Clickable(label, () => act(), 6),
        };
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(words);
        var box = new Border { Background = Kit.Frozen("#131313"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 12, 12), Child = row };

        void Say(string text, string below, string? does = null, Action? how = null)
        {
            title.Text = text;
            note.Text = below;
            note.Visibility = below.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            button.Visibility = does != null ? Visibility.Visible : Visibility.Collapsed;
            label.Text = does ?? "";
            System.Windows.Automation.AutomationProperties.SetName((FrameworkElement)button.Child!, does ?? "");
            act = how ?? (() => { });
        }
        void Show()
        {
            string latest = $"Version {Updater.Latest}", have = $"You have {Updater.Current}";
            switch (Updater.State)
            {
                case UpdateState.Checking: Say("Looking for a new version…", have); break;
                case UpdateState.Newest: Say("You have the newest version", $"Version {Updater.Current}", "Check again", () => _ = Updater.Check(download: false)); break;
                case UpdateState.Available when Updater.Installed == Updater.Way.ByHand: Say(latest + " is out", have, "Download", () => Links.Open(Updater.DownloadPage)); break;
                case UpdateState.Available: Say(latest + " is out", have, "Update", () => _ = Updater.Check(download: true)); break;
                case UpdateState.Downloading: Say("Downloading " + latest.ToLowerInvariant(), $"{Updater.Progress * 100:0}%"); break;
                case UpdateState.Ready: Say(latest + " is ready", Updater.Problem.Length > 0 ? Updater.Problem : "The app closes, updates and opens again.", "Restart to update", restart); break;
                case UpdateState.Installing: Say("Installing " + latest.ToLowerInvariant(), "Your system may ask for your password."); break;
                case UpdateState.Failed: Say(Updater.Problem, have, "Try again", () => _ = Updater.Check(download: Updater.Latest != null)); break;
                default: Say($"Version {Updater.Current}", "", "Check for updates", () => _ = Updater.Check(download: false)); break;
            }
        }
        void Later() => box.Dispatcher.BeginInvoke(Show);
        box.Loaded += (_, _) => { Updater.Changed -= Later; Updater.Changed += Later; Show(); };
        box.Unloaded += (_, _) => Updater.Changed -= Later;
        Show();
        return box;
    }
}

internal static class Links
{
    public static void Open(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Diagnostics.Note("link: " + ex.Message); }
    }

    public static void Donate()
    {
        Usage.Count("donate");
        Open(Updater.DonatePage);
    }
}
