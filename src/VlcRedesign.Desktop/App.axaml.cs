using System.IO;
using System.IO.Pipes;
using System.Windows.Input;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using VlcRedesign.Controls;
using VlcRedesign.Platform;

namespace VlcRedesign;

public partial class App : Avalonia.Application
{
    private CancellationTokenSource? _pipeCts;

    /// <summary>Set to open the app again once this one has closed: the file to play, or "" for none.</summary>
    internal static string? ReopenWith;

    /// <summary>Set with <see cref="ReopenWith"/> to put the new version in place before opening again.</summary>
    internal static bool UpdateOnExit;

    public override void Initialize()
    {
        Services.Diagnostics.Mark("OnStartup");
        Name = "VLC Media Player";
        RequestedThemeVariant = Tone.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Modal.Start();
        Mouse.Start();
        Keyboard.Start();
        TestInput.Start();
        if (Services.Diagnostics.Trace != null)
        {
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, ex) => Services.Diagnostics.Note("unhandled (UI): " + ex.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, ex) => Services.Diagnostics.Note("unhandled: " + ex.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (_, ex) => Services.Diagnostics.Note("unobserved task: " + ex.Exception);
        }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            desktop.Exit += (_, _) => OnExit();
            desktop.ShutdownRequested += (_, _) => Lifetime.Closing = true;
            MainWindow window;
            try { window = new MainWindow(); }
            catch (Exception ex) when (ex.GetBaseException() is DllNotFoundException or LibVLCSharp.Shared.VLCException)
            {
                Services.Diagnostics.Note("no libVLC: " + ex.GetBaseException().Message);
                Console.Error.WriteLine(ex.GetBaseException().Message);
                desktop.MainWindow = NoLibVlc(ex.GetBaseException().Message);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            Services.Diagnostics.Mark("MainWindow constructed");
            desktop.MainWindow = window;
            Microsoft.Win32.CommonDialog.Failed += window.TellPickerFailed;
            if (args.Length > 0) window.OpenPaths(args);
            window.Show();
            Services.Diagnostics.Mark("window shown");
            window.TakeForeground();
            window.WatchRendering();
            if (Program.IsFirstInstance)
            {
                _pipeCts = new CancellationTokenSource();
                _ = ListenForOtherInstancesAsync(window, _pipeCts.Token);
            }
            // macOS hands files opened from Finder to the running app this way.
            if (this.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e is FileActivatedEventArgs files)
                        window.OpenForwarded(files.Files.Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>());
                    else if (e.Kind == ActivationKind.Reopen) window.BringToFront();
                };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>All there is to show without libVLC: what to install.</summary>
    private static Avalonia.Controls.Window NoLibVlc(string message)
    {
        var close = new Avalonia.Controls.Button { Content = "Close", Width = 120, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var window = new Avalonia.Controls.Window
        {
            Title = "VLC Media Player", Width = 520, SizeToContent = Avalonia.Controls.SizeToContent.Height, CanResize = false,
            WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterScreen, Background = Kit.Frozen("#1A1A1A"),
            Content = new Avalonia.Controls.StackPanel
            {
                Margin = new Avalonia.Thickness(24), Spacing = 20,
                Children = { new Avalonia.Controls.TextBlock { Text = message, FontSize = 16, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Foreground = Kit.Frozen("#C4C4C4") }, close },
            },
        };
        close.Click += (_, _) => window.Close();
        return window;
    }

    private void OnExit()
    {
        Lifetime.Closing = true;
        _pipeCts?.Cancel();
        Program.InstanceMutex?.Dispose();
        Services.Usage.Finish();
        if (UpdateOnExit && Services.Updater.Launch()) return;
        if (ReopenWith == null) return;
        // After the package was upgraded the running program's own file is gone, and .NET has no path for it: the new one has its place.
        var exe = Environment.ProcessPath is { } own && File.Exists(own) ? own : Path.Combine(AppContext.BaseDirectory, "VlcRedesign");
        // An AppImage runs from a mount that goes when it ends: start the image itself.
        if (Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image) exe = image;
        var start = new System.Diagnostics.ProcessStartInfo(exe);
        if (ReopenWith.Length > 0) start.ArgumentList.Add(ReopenWith);
        try { System.Diagnostics.Process.Start(start)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { Services.Diagnostics.Note("could not open again: " + ex.Message); }
    }

    private static async Task ListenForOtherInstancesAsync(MainWindow window, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Program.InstanceName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server);
                var paths = new List<string>();
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(ct))) paths.Add(line);
                bool taken = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!window.TakesOtherLaunches(paths.Count > 0)) return false;
                    window.BringToFront();
                    if (paths.Count > 0) window.OpenForwarded(paths);
                    return true;
                });
                await server.WriteAsync(new[] { taken ? Program.Taken : (byte)'0' }, ct);
                using var answered = CancellationTokenSource.CreateLinkedTokenSource(ct);
                answered.CancelAfter(1000);
                try { await server.ReadAsync(new byte[1], answered.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // Client vanished mid-message; keep listening.
            }
        }
    }
}
