using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using VlcRedesign.Controls;
using VlcRedesign.Services;

namespace VlcRedesign;

/// <summary>Lyrics over the music view: the line being sung in the middle, a click on a line goes to it.</summary>
public partial class MainWindow
{
    private Grid? _lyricsView;
    private StackPanel? _lyricsLines;
    private TranslateTransform? _lyricsMove;
    private SongLyrics? _lyrics;
    private string? _lyricsFor;
    private int _lyricsAt = -1;

    private bool LyricsWanted => _settings.Playback.Lyrics;

    private void InitLyrics()
    {
        _player.CurrentChanged += (_, _) => Dispatcher.BeginInvoke(ShowLyrics);
        _player.TimeChanged += (_, t) => FollowLyrics(t);
        Video.IsVisibleChanged += (_, _) => Dispatcher.BeginInvoke(ShowLyrics);
    }

    private void ToggleLyrics()
    {
        Usage.Count("lyrics");
        if (_player.Current is not { } item || !MediaFormats.IsAudio(item)) { ShowOsd("Lyrics are for music"); return; }
        _settings.Playback.Lyrics = !LyricsWanted;
        ShowLyrics();
        if (!LyricsWanted) ShowOsd("Lyrics off");
    }

    private void ShowLyrics()
    {
        if (_czButtons.TryGetValue("lyrics", out var button) && button.Content is SvgIcon icon) icon.Glyph = LyricsWanted ? "ui-lyrics-active" : "ui-lyrics";
        var item = _player.Current;
        bool show = LyricsWanted && item != null && !IsUrl(item) && MediaFormats.IsAudio(item) && !MiniVideo;
        if (!show) { if (_lyricsView != null) _lyricsView.Visibility = Visibility.Collapsed; return; }
        BuildLyrics();
        _lyricsView!.Visibility = Visibility.Visible;
        if (_lyricsFor == item) return;
        _lyricsFor = item;
        FillLyrics(null, "Looking for lyrics…");
        Task.Run(() => Lyrics.Read(item!)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (_lyricsFor == item) FillLyrics(t.IsFaulted ? null : t.Result, "No lyrics with this song");
        }));
    }

    private void BuildLyrics()
    {
        if (_lyricsView != null) return;
        _lyricsMove = new TranslateTransform();
        _lyricsLines = new StackPanel { RenderTransform = _lyricsMove, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(40, 0, 40, 0) };
        _lyricsView = new Grid { Margin = Video.Margin, Background = Kit.Frozen("#0E0E0E"), ClipToBounds = true, Children = { _lyricsLines } };
        _lyricsView.MouseWheel += (_, e) => { if (_lyrics is { Timed: false }) { MoveLyrics(_lyricsMove.Y + e.Delta * 0.6, glide: false); e.Handled = true; } };
        _lyricsView.SizeChanged += (_, _) => { _lyricsAt = -1; FollowLyrics(_time); };
        Grid.SetRow(_lyricsView, 1);
        Root.Children.Insert(Root.Children.IndexOf(Visualizer) + 1, _lyricsView);
    }

    private void FillLyrics(SongLyrics? lyrics, string note)
    {
        _lyrics = lyrics;
        _lyricsAt = -1;
        _lyricsLines!.Children.Clear();
        if (lyrics == null)
        {
            var words = Kit.Text(note, 18, Kit.Fg2);
            words.HorizontalAlignment = HorizontalAlignment.Center;
            words.Margin = new Thickness(0, 0, 0, 14);
            _lyricsLines.Children.Add(words);
            if (!note.EndsWith('…') && _lyricsFor is { } item)
                _lyricsLines.Children.Add(new Border
                {
                    Background = Kit.AccentDim, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Center,
                    Child = Kit.Clickable(new Border { Padding = new Thickness(16, 9, 16, 10), Child = Kit.Text("Search LRCLIB", 14, Kit.Accent, FontWeights.SemiBold) },
                        () => FindLyrics(item), 8, tip: "Sends the song's artist and title to lrclib.net"),
                });
            _lyricsLines.UpdateLayout();
            MoveLyrics((_lyricsView!.ActualHeight - _lyricsLines.ActualHeight) / 2, glide: false);
            return;
        }
        foreach (var (time, text) in lyrics.Lines)
        {
            var at = time;
            var line = new TextBlock
            {
                Text = text.Length > 0 ? text : lyrics.Timed ? "♪" : " ", FontFamily = Kit.FontFor(text), FontSize = lyrics.Timed ? 24 : 18, FontWeight = FontWeights.SemiBold,
                Foreground = lyrics.Timed ? Kit.Fg3 : Kit.Fg1, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, lyrics.Timed ? 11 : 4, 0, lyrics.Timed ? 11 : 4), Background = Brushes.Transparent,
            };
            if (lyrics.Timed)
            {
                line.Cursor = Cursors.Hand;
                line.MouseLeftButtonUp += (_, e) => { e.Handled = true; _player.SeekTo(at); };
            }
            _lyricsLines.Children.Add(line);
        }
        _lyricsLines.UpdateLayout();
        MoveLyrics(lyrics.Timed ? _lyricsView!.ActualHeight / 2 : 40, glide: false);
        Diagnostics.Note($"lyrics: {lyrics.Lines.Count} lines, timed={lyrics.Timed}");
        FollowLyrics(_time);
    }

    private void FollowLyrics(long time)
    {
        if (_lyrics is not { Timed: true } lyrics || _lyricsView?.Visibility != Visibility.Visible) return;
        int at = -1;
        // The reported time trails the sound by up to a quarter of a second.
        for (int i = 0; i < lyrics.Lines.Count && lyrics.Lines[i].Time <= time + 200; i++) at = i;
        if (at == _lyricsAt) return;
        if (_lyricsAt >= 0) ((TextBlock)_lyricsLines!.Children[_lyricsAt]).Foreground = Kit.Fg3;
        bool first = _lyricsAt < 0;
        _lyricsAt = at;
        if (at < 0) return;
        var line = (TextBlock)_lyricsLines!.Children[at];
        line.Foreground = Kit.Accent;
        double y = line.TranslatePoint(new Point(0, line.ActualHeight / 2), _lyricsLines).Y;
        MoveLyrics(_lyricsView.ActualHeight / 2 - y, glide: !first);
    }

    private void MoveLyrics(double y, bool glide)
    {
        if (_lyrics is { Timed: false }) y = Math.Clamp(y, Math.Min(40, _lyricsView!.ActualHeight - _lyricsLines!.ActualHeight - 40), 40);
        _lyricsMove!.BeginAnimation(TranslateTransform.YProperty, glide
            ? new DoubleAnimation(y, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } } : null);
        if (!glide) _lyricsMove.Y = y;
    }

    private async void FindLyrics(string item)
    {
        FillLyrics(null, "Searching LRCLIB…");
        SongLyrics? found = null;
        var note = "LRCLIB has no lyrics for this song";
        try
        {
            var tag = MediaTags.Get(item);
            var title = tag?.Title is { Length: > 0 } t ? t : PlayerService.DisplayName(item);
            found = await Lyrics.Find(item, tag?.Artist ?? "", title, _length);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException or InvalidOperationException)
        {
            Diagnostics.Note("lyrics: " + ex.Message);
            note = "LRCLIB didn't answer";
        }
        if (_lyricsFor == item) FillLyrics(found, note);
    }
}
