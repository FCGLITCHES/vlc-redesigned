using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Open Capture Device: a DirectShow camera / microphone, a live view of the desktop, or a recording of a screen, a
/// window or an area saved to a file (the same recording as the right-click menu's Record Screen).
/// </summary>
public sealed class CaptureDialog : ThemedDialog
{
    public enum Kind { Play, Record, StopRecord }

    private static readonly string[] Rates = ["15 fps", "24 fps", "30 fps", "60 fps"];
    private static readonly Brush Warning = Kit.Frozen("#E8A33C");
    private readonly List<string> _video = ["None", .. CaptureDevices.Video()];
    private readonly List<string> _audio = ["None", .. CaptureDevices.Audio()];
    private readonly IReadOnlyList<ScreenInfo> _screens = ScreenCapture.Screens();
    private readonly IReadOnlyList<WindowInfo> _windows;
    private readonly GeneralPrefs _g;
    private readonly string _recordFolder;
    private readonly bool _recordingNow;
    private readonly int _playerScreen;
    private readonly ContentControl _details = new();
    private TextBlock? _liveWarning;
    private int _mode, _videoIndex, _audioIndex, _rate = 2, _liveScreen, _recordScreen, _what, _window;

    public Kind Choice { get; private set; }
    public string Mrl { get; private set; } = "";
    public string DeviceTitle { get; private set; } = "";
    public List<string> Options { get; } = [];
    /// <summary>The screens to record (Record, a screen).</summary>
    public IReadOnlyList<ScreenInfo> RecordScreens { get; private set; } = [];
    /// <summary>The window to record (Record, a window).</summary>
    public WindowInfo? RecordWindow { get; private set; }
    /// <summary>Record an area, chosen by dragging once the dialog has gone.</summary>
    public bool RecordArea { get; private set; }

    private CaptureDialog(Window owner, GeneralPrefs g, int mode, IReadOnlyList<ScreenInfo> preferred, int playerScreen, string recordFolder, bool recordingNow)
        : base(owner, "Open Capture Device", 640, "Play")
    {
        _g = g;
        _recordFolder = recordFolder;
        _recordingNow = recordingNow;
        _playerScreen = playerScreen;
        _mode = mode;
        _windows = ScreenCapture.Windows(new System.Windows.Interop.WindowInteropHelper(owner).Handle);
        _videoIndex = _video.Count > 1 ? 1 : 0;
        _audioIndex = _audio.Count > 1 ? 1 : 0;
        // The screen chosen in Settings (or the player's) starts selected; "All screens" is the last segment.
        _recordScreen = preferred.Count > 1 ? _screens.Count
            : Math.Max(0, _screens.ToList().FindIndex(s => s.Number == preferred.FirstOrDefault()?.Number));
        // Showing the player's own screen in the player repeats it inside itself: another screen starts selected.
        _liveScreen = Math.Max(0, _screens.ToList().FindIndex(s => s.Number != playerScreen));
        var body = new StackPanel();
        body.Children.Add(Heading("Capture Mode"));
        var intro = Note("Play a camera or microphone, watch a screen live in the player, or record the screen to a video file.");
        intro.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(intro);
        var seg = Kit.Segmented(["Camera & Microphone", "Show Desktop", "Record Screen"], _mode, i => { _mode = i; Fill(); Validate(); });
        seg.Margin = new Thickness(0, 20, 0, 0);
        body.Children.Add(seg);
        body.Children.Add(_details);
        Fill();
        Body = body;
        Validate();
    }

    private List<string> ScreenLabels() =>
        [.. _screens.Select(s => s.Primary ? $"Screen {s.Number} (main)" : $"Screen {s.Number}"), MainWindow.AllScreens];

    private IReadOnlyList<ScreenInfo> Pick(int index) => index >= _screens.Count ? _screens : [_screens[index]];

    private static string Short(string title) => title.Length > 70 ? title[..69] + "…" : title;

    private void Fill()
    {
        var stack = new StackPanel();
        bool several = _screens.Count > 1;
        _liveWarning = null;
        if (_mode == 0)
        {
            stack.Children.Add(DialogParts.Labeled("Video Device",
                Kit.Dropdown(_video, _videoIndex, i => { _videoIndex = i; Validate(); }, double.NaN, 40), 28));
            stack.Children.Add(DialogParts.Labeled("Audio Device",
                Kit.Dropdown(_audio, _audioIndex, i => { _audioIndex = i; Validate(); }, double.NaN, 40)));
            if (_video.Count == 1 && _audio.Count == 1)
                stack.Children.Add(Note("No capture devices were found. Connect a camera or microphone and open this dialog again."));
        }
        else if (_mode == 1)
        {
            if (several) stack.Children.Add(DialogParts.Labeled("Screen", Kit.Segmented(ScreenLabels(), _liveScreen, i => { _liveScreen = i; LiveWarning(); }, 40), 28));
            stack.Children.Add(DialogParts.Labeled("Frame Rate", Kit.Dropdown(Rates, _rate, i => _rate = i, double.NaN, 40), several ? 24 : 28));
            var note = Note("Shows the screen live in the player; nothing is saved. To save a video of the screen, use Record Screen.");
            note.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(note);
            _liveWarning = Note("", 12);
            _liveWarning.TextWrapping = TextWrapping.Wrap;
            _liveWarning.Foreground = Warning;
            stack.Children.Add(_liveWarning);
            LiveWarning();
        }
        else if (_recordingNow)
        {
            var note = Note("The screen is being recorded now. Stop it here or with the Stop bar at the top of the screen.", 28);
            note.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(note);
        }
        else
        {
            stack.Children.Add(DialogParts.Labeled("Record", Kit.Segmented(["A screen", "A window", "An area"], _what, i => { _what = i; Fill(); Validate(); }, 40), 28));
            if (_what == 0 && several)
                stack.Children.Add(DialogParts.Labeled("Screen", Kit.Segmented(ScreenLabels(), _recordScreen, i => _recordScreen = i, 40)));
            else if (_what == 1)
            {
                if (_windows.Count == 0) stack.Children.Add(Note("There are no open windows to record. Minimised windows aren't listed."));
                else
                {
                    _window = Math.Clamp(_window, 0, _windows.Count - 1);
                    stack.Children.Add(DialogParts.Labeled("Window",
                        Kit.Dropdown(_windows.Select(w => Short(w.Title)).ToList(), _window, i => _window = i, double.NaN, 40)));
                }
            }
            else if (_what == 2)
            {
                var how = Note("After Record, drag across the screen to choose the area. Esc cancels.");
                how.TextWrapping = TextWrapping.Wrap;
                stack.Children.Add(how);
            }
            stack.Children.Add(DialogParts.Labeled("Frame Rate",
                Kit.Segmented(["30 fps", "60 fps"], _g.Get("capture.fps") == "60" ? 1 : 0, i => _g.Set("capture.fps", i == 1 ? "60" : "30"), 40)));
            stack.Children.Add(DialogParts.ToggleLine("Record the computer's sound", _g.Bool("capture.audio"), v => _g.Set("capture.audio", v), 26));
            stack.Children.Add(DialogParts.ToggleLine("Record the microphone", _g.Bool("capture.mic"), v => _g.Set("capture.mic", v), 16));
            stack.Children.Add(DialogParts.ToggleLine("Show the mouse pointer", _g.Bool("capture.cursor"), v => _g.Set("capture.cursor", v), 16));
            stack.Children.Add(DialogParts.ToggleLine("Count down 3-2-1 before recording", _g.Bool("capture.countdown"), v => _g.Set("capture.countdown", v), 16));
            var note = Note($"Saves a video to {_recordFolder}. A small bar with Pause and Stop stays on top of the screen while it "
                + "records; it is left out of the video.", 24);
            note.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(note);
        }
        _details.Content = stack;
        SaveLabel = _mode < 2 ? "Play" : _recordingNow ? "Stop Recording" : "Record";
    }

    // Show Desktop on the screen the player is on (or on all of them) shows the player inside itself, again and again.
    private void LiveWarning()
    {
        if (_liveWarning == null) return;
        bool own = Pick(_liveScreen).Any(s => s.Number == _playerScreen);
        _liveWarning.Text = !own ? ""
            : _screens.Count > 1 ? "The player is on this screen, so the picture will repeat inside itself. Pick another screen, or move the player there first."
            : "The player is on this screen, so the picture will repeat inside itself.";
        _liveWarning.Visibility = own ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Validate() => CanSave = _mode switch
    {
        0 => _videoIndex > 0 || _audioIndex > 0,
        2 => _recordingNow || _what != 1 || _windows.Count > 0,
        _ => true,
    };

    protected override void OnSave()
    {
        Options.Clear();
        if (_mode == 2)
        {
            Choice = _recordingNow ? Kind.StopRecord : Kind.Record;
            if (_what == 1 && _windows.Count > 0) RecordWindow = _windows[Math.Clamp(_window, 0, _windows.Count - 1)];
            else if (_what == 2) RecordArea = true;
            else RecordScreens = Pick(_recordScreen);
            // The screen chosen becomes the one the shortcut records too.
            if (!_recordingNow && _what == 0 && _screens.Count > 1)
                _g.Set("capture.screen", _recordScreen >= _screens.Count ? MainWindow.AllScreens : $"Screen {_screens[_recordScreen].Number}");
        }
        else if (_mode == 1)
        {
            Choice = Kind.Play;
            Mrl = "screen://";
            var screens = Pick(_liveScreen);
            DeviceTitle = _screens.Count > 1 && screens.Count == 1 ? $"Desktop · Screen {screens[0].Number}" : "Desktop";
            Options.Add(":screen-fps=" + Rates[_rate].Split(' ')[0]);
            Options.Add(":live-caching=300");
            Options.AddRange(DesktopRegion(screens, _screens));
        }
        else
        {
            Choice = Kind.Play;
            Mrl = "dshow://";
            // "none" keeps dshow from opening a default device for the side the user left empty.
            Options.Add(":dshow-vdev=" + (_videoIndex > 0 ? _video[_videoIndex] : "none"));
            Options.Add(":dshow-adev=" + (_audioIndex > 0 ? _audio[_audioIndex] : "none"));
            Options.Add(":live-caching=300");
            DeviceTitle = _videoIndex > 0 ? _video[_videoIndex] : _audio[_audioIndex];
        }
        DialogResult = true;
    }

    /// <summary>
    /// libVLC's screen access captures the whole virtual desktop; one screen of several is a sub-region of it, counted
    /// from the virtual desktop's top-left corner.
    /// </summary>
    public static IEnumerable<string> DesktopRegion(IReadOnlyList<ScreenInfo> screens, IReadOnlyList<ScreenInfo> all)
    {
        if (screens.Count != 1 || all.Count < 2) yield break;
        int left = all.Min(s => s.Bounds.X), top = all.Min(s => s.Bounds.Y);
        var b = screens[0].Bounds;
        yield return ":screen-left=" + (b.X - left);
        yield return ":screen-top=" + (b.Y - top);
        yield return ":screen-width=" + b.Width;
        yield return ":screen-height=" + b.Height;
    }

    /// <summary>Tests: picks screen <paramref name="index"/> (the last is all screens) on the open tab and presses its button.</summary>
    internal void TestSave(int index)
    {
        if (index >= 0) _liveScreen = _recordScreen = Math.Min(index, _screens.Count);
        OnSave();
    }

    /// <summary>Tests: what to record (0 screen, 1 window, 2 area) and which screen / window; redraws the tab.</summary>
    internal string TestWhat(int what, int index)
    {
        _what = what;
        if (index >= 0) { _window = index; _liveScreen = _recordScreen = Math.Min(index, _screens.Count); }
        Fill();
        Validate();
        return $"what={_what} live={_liveScreen} windows={_windows.Count} [{string.Join(" | ", _windows.Take(6).Select(w => Short(w.Title)))}] "
            + $"liveWarning={_liveWarning?.Visibility}:{_liveWarning?.Text} canSave={CanSave}";
    }

    public static CaptureDialog? Ask(Window owner, GeneralPrefs g, int mode, IReadOnlyList<ScreenInfo> preferred, int playerScreen, string recordFolder, bool recordingNow)
    {
        var dlg = new CaptureDialog(owner, g, mode, preferred, playerScreen, recordFolder, recordingNow);
        return dlg.ShowDialog() == true ? dlg : null;
    }
}
