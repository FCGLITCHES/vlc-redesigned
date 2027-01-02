using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>
/// Sleep timer: the <see cref="SleepTimer"/> model (monotonic deadline, Off / Timed / End of Media), its expiry action
/// and the countdown pill at the top-right of the video. Timed mode counts real time, through pause, and pauses playback
/// at expiry; End of Media stops the queue from advancing or repeating after the current item. The countdown itself is
/// session-only; only "Hide countdown" is saved, and hiding never cancels the timer.
/// </summary>
public partial class MainWindow
{
    private readonly SleepTimer _sleep = new();
    // Fires once at the deadline (re-armed if early); independent of the pill so a hidden countdown still expires.
    private readonly DispatcherTimer _sleepExpiry = new(DispatcherPriority.Normal);
    // Wakes the pill when the shown second changes; runs only while a timed countdown is on screen.
    private readonly DispatcherTimer _sleepTick = new(DispatcherPriority.Background);
    private Border _sleepPill = null!;
    private SleepRing _sleepRing = null!;
    private TextBlock _sleepTime = null!;
    private Button _sleepHideButton = null!;

    private bool SleepPillShown => _sleep.Mode != SleepMode.Off && !_settings.Playback.HideSleepCountdown;

    private void InitSleep()
    {
        // Compact: ring, time and the two buttons. What the time means ("until playback pauses", "media left …") is
        // the pill's tooltip and automation help text rather than a caption.
        _sleepRing = new SleepRing { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        _sleepTime = Kit.Text("", 14, Kit.Frozen("#EAEAEA"), FontWeights.SemiBold);
        _sleepTime.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        _sleepTime.Margin = new Thickness(7, 0, 3, 0);
        _sleepTime.VerticalAlignment = VerticalAlignment.Center;

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_sleepRing);
        row.Children.Add(_sleepTime);
        row.Children.Add(_sleepHideButton = SleepButton("ui-eye-off", "Hide countdown", () => SetSleepCountdownHidden(true)));
        row.Children.Add(SleepButton("ui-close", "Cancel sleep timer", () => { CancelSleep(); ShowOsd("Sleep timer cancelled"); }));

        _sleepPill = new Border
        {
            Child = row, Background = Kit.PanelFill, CornerRadius = new CornerRadius(16), Padding = new Thickness(8, 2, 2, 2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 20, 20, 0), Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(_sleepPill, "Sleep timer");
        Grid.SetRow(_sleepPill, 1);
        Panel.SetZIndex(_sleepPill, 6);
        Root.Children.Add(_sleepPill);

        _sleepExpiry.Tick += (_, _) => CheckSleepExpiry();
        _sleepTick.Tick += (_, _) => RefreshSleepPill();
        // PlayerService raises Ended before it reads StopAfterCurrent (and clears it itself), so only the model is cleared here.
        _player.StateChanged += (_, s) => { if (s == PlaybackState.Ended && _sleep.EndReached()) SleepFinished("Sleep timer: end of media"); };
        // End of Media counts media time, so it follows the playback clock; the text changes only when its second does.
        _player.TimeChanged += (_, _) => { if (_sleep.Mode == SleepMode.EndOfMedia && SleepPillShown) RefreshSleepPill(); };
        _player.LengthChanged += (_, _) => { if (_sleep.Mode == SleepMode.EndOfMedia && SleepPillShown) RefreshSleepPill(); };
        SystemEvents.PowerModeChanged += OnSleepPowerModeChanged;
        Closed += (_, _) =>
        {
            SystemEvents.PowerModeChanged -= OnSleepPowerModeChanged;
            _sleepExpiry.Stop();
            _sleepTick.Stop();
        };
    }

    private Button SleepButton(string glyph, string name, Action click)
    {
        var b = new Button
        {
            // Glyph fills the button: 28 px less the 1.5 px focus border and 1 px padding leaves 22 px for the icon.
            Style = (Style)FindResource("FocusIconButton"), Content = Kit.Icon(glyph, 22), Width = 28, Height = 28,
            Padding = new Thickness(1), ToolTip = name, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Dropdown choice from the Playback panel (index into <see cref="SleepNames"/>).</summary>
    private void SetSleepTimer(int choice)
    {
        int minutes = SleepMinutes[Math.Clamp(choice, 0, SleepMinutes.Length - 1)];
        if (minutes == 0) { CancelSleep(); return; }
        _sleepChoice = choice;
        if (minutes > 0) StartSleep(TimeSpan.FromMinutes(minutes));
        else StartSleepEndOfMedia();
    }

    /// <summary>Starts (or replaces) a timed countdown of real time.</summary>
    private void StartSleep(TimeSpan length)
    {
        Usage.Count("sleep-timer");
        _player.StopAfterCurrent = false;
        _sleep.StartTimed(length);
        ArmSleepExpiry();
        RefreshSleepPill();
    }

    private void StartSleepEndOfMedia()
    {
        _sleepExpiry.Stop();
        _sleep.StartEndOfMedia();
        _player.StopAfterCurrent = true;
        RefreshSleepPill();
    }

    private void CancelSleep()
    {
        _sleepExpiry.Stop();
        if (_sleep.Mode == SleepMode.EndOfMedia) _player.StopAfterCurrent = false;
        _sleep.Cancel();
        SleepFinished(null);
    }

    private void ArmSleepExpiry()
    {
        _sleepExpiry.Stop();
        if (_sleep.Mode != SleepMode.Timed) return;
        // One wake-up at the deadline; a few ms late so the clock has passed it, never early by a timer rounding.
        _sleepExpiry.Interval = TimeSpan.FromMilliseconds(_sleep.MsUntilDeadline + 5);
        _sleepExpiry.Start();
    }

    private void CheckSleepExpiry()
    {
        _sleepExpiry.Stop();
        if (_sleep.Poll())
        {
            if (_player.State == PlaybackState.Playing) _player.TogglePlay();
            SleepFinished("Sleep timer: paused");
        }
        else ArmSleepExpiry();
    }

    /// <summary>
    /// After system sleep the monotonic clock has moved on by the time spent asleep: expire now if the deadline passed,
    /// otherwise re-arm for what is left and redraw.
    /// </summary>
    private void OnSleepPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_sleep.Mode != SleepMode.Timed) return;
            Diagnostics.Note($"sleep resume remaining={_sleep.RemainingMs}ms");
            CheckSleepExpiry();
            RefreshSleepPill();
        });
    }

    /// <summary>The timer was consumed or cancelled: clear the choice, the pill and an open Playback panel.</summary>
    private void SleepFinished(string? osd)
    {
        _sleepChoice = 0;
        RefreshSleepPill();
        if (_panel == PanelKind.Settings && _settingsTab == 0) BuildPanel(keepScroll: true);
        if (osd != null) ShowOsd(osd);
    }

    private void SetSleepCountdownHidden(bool hidden)
    {
        _settings.Playback.HideSleepCountdown = hidden;
        _settings.Save();
        if (hidden && _sleepPill.IsKeyboardFocusWithin) Keyboard.Focus(this);
        RefreshSleepPill();
        if (_panel == PanelKind.Settings && _settingsTab == 0) BuildPanel(keepScroll: true);
        if (hidden && _sleep.Mode != SleepMode.Off) ShowOsd("Countdown hidden; the sleep timer is still on");
    }

    private void RefreshSleepPill()
    {
        _sleepTick.Stop();
        if (!SleepPillShown)
        {
            _sleepPill.Visibility = Visibility.Collapsed;
            return;
        }
        _sleepPill.Visibility = Visibility.Visible;
        PlaceSleepPill();

        if (_sleep.Mode == SleepMode.Timed)
        {
            _sleepRing.EndOfMedia = false;
            _sleepRing.Fraction = _sleep.Fraction;
            SetSleepText(SleepClock(_sleep.DisplaySeconds), "Until playback pauses");
            _sleepTick.Interval = TimeSpan.FromMilliseconds(_sleep.MsUntilNextSecond + 15);
            _sleepTick.Start();
            return;
        }

        // End of Media: the time shown is media time left in this item; at other speeds the real time differs.
        _sleepRing.EndOfMedia = true;
        if (_length <= 0)
        {
            _sleepRing.Fraction = 1;
            SetSleepText("End", "Pauses when this item ends");
            return;
        }
        long left = Math.Max(0, _length - _time);
        _sleepRing.Fraction = left / (double)_length;
        double rate = _player.Rate;
        string caption = Math.Abs(rate - 1) < 0.01 || rate <= 0
            ? "Media left; pauses at the end of this item"
            : $"Media left; about {SleepClock((long)Math.Ceiling(left / rate / 1000))} at {rate.ToString("0.##", Inv)}×, then pauses";
        SetSleepText(SleepClock((left + 999) / 1000), caption);
    }

    /// <summary>Top-right of the video normally; on the mini player card (PiP or the full library) its bottom-right info row.</summary>
    private void PlaceSleepPill()
    {
        bool mini = _miniCard is { Visibility: Visibility.Visible };
        Grid.SetRowSpan(_sleepPill, mini ? 2 : 1);
        Panel.SetZIndex(_sleepPill, mini ? 22 : 6);
        _sleepPill.VerticalAlignment = mini ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        _sleepPill.Margin = mini ? new Thickness(0, 0, 19, 13) : new Thickness(0, 20, 20, 0);
        _sleepPill.Background = mini ? Kit.Raised : Kit.PanelFill;
    }

    private void SetSleepText(string time, string meaning)
    {
        if (_sleepTime.Text != time) _sleepTime.Text = time;
        if (_sleepPill.ToolTip as string == meaning) return;
        _sleepPill.ToolTip = meaning;
        AutomationProperties.SetHelpText(_sleepPill, meaning);
    }

    private static string SleepClock(long seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private string SleepStateText() =>
        $"mode={_sleep.Mode} remainingMs={_sleep.RemainingMs} shown={SleepPillShown} hidden={_settings.Playback.HideSleepCountdown} " +
        $"text=\"{_sleepTime.Text}\" caption=\"{_sleepPill.ToolTip}\" fraction={_sleepRing.Fraction:0.000} " +
        $"tick={_sleepTick.IsEnabled} expiry={_sleepExpiry.IsEnabled} stopAfterCurrent={_player.StopAfterCurrent} " +
        $"choice={_sleepChoice} state={_player.State} index={_player.Index}";
}
