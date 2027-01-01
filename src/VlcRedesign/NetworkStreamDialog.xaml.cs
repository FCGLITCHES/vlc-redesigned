using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;

namespace VlcRedesign;

/// <summary>Figma "Open network stream" (6216:13614).</summary>
public partial class NetworkStreamDialog : Window
{
    private NetworkStreamDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => UrlBox.Focus();
        LightDismiss.Attach(this, () => DialogResult = false);
    }

    public string? PlaylistName => string.IsNullOrWhiteSpace(NameBox.Text) ? null : NameBox.Text.Trim();

    /// <summary>Shows the dialog; returns the entered links (one per line), or an empty list when cancelled.</summary>
    public static IReadOnlyList<string> Ask(Window owner)
    {
        var dlg = new NetworkStreamDialog { Owner = owner };
        // Hand activation back before the dialog goes away, or Windows may bring another app forward.
        dlg.Closing += (_, _) => owner.Activate();
        if (dlg.ShowDialog() != true) return [];
        return dlg.UrlBox.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool any = !string.IsNullOrWhiteSpace(UrlBox.Text);
        SaveButton.IsEnabled = any;
        SaveButton.Opacity = any ? 1 : 0.5;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
