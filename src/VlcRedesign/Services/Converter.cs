using System.IO;
using LibVLCSharp.Shared;

namespace VlcRedesign.Services;

/// <summary>
/// Output formats offered by Convert / Stream, as libVLC transcode chains. The bundled libVLC 3.0.24 encodes video only
/// with x26410b (H.264 High 10), avcodec (MPEG-2 / MPEG-4) and Theora: its x264, x265 and VP8 encoders are missing, so
/// those profiles used to write audio-only files (tmp/validation/rec).
/// </summary>
public sealed record ConvertProfile(string Name, string Extension, string Mux, string? Transcode)
{
    public static readonly ConvertProfile[] All =
    [
        new("Video – H.264 10-bit + AAC (MP4)", ".mp4", "mp4",
            "transcode{vcodec=h264,venc=x26410b{profile=high10,preset=medium,crf=21},acodec=mp4a,ab=192,channels=2,samplerate=48000,scodec=none}"),
        new("Video – MPEG-2 + AAC (MP4)", ".mp4", "mp4",
            "transcode{vcodec=mp2v,vb=12000,acodec=mp4a,ab=192,channels=2,samplerate=48000,scodec=none}"),
        new("Video – Theora + Vorbis (OGG)", ".ogv", "ogg",
            "transcode{vcodec=theo,vb=4000,acodec=vorb,ab=160,channels=2,samplerate=48000,scodec=none}"),
        new("Video – MPEG-2 + MPGA (TS)", ".ts", "ts",
            "transcode{vcodec=mp2v,vb=6000,acodec=mpga,ab=192,channels=2,samplerate=48000}"),
        new("Video – Keep original streams (MKV)", ".mkv", "mkv", null),
        new("Audio – MP3", ".mp3", "raw", "transcode{vcodec=none,acodec=mp3,ab=192,channels=2,samplerate=44100,scodec=none}"),
        new("Audio – FLAC", ".flac", "raw", "transcode{vcodec=none,acodec=flac,channels=2,samplerate=44100,scodec=none}"),
        new("Audio – Vorbis (OGG)", ".ogg", "ogg", "transcode{vcodec=none,acodec=vorb,ab=160,channels=2,samplerate=44100,scodec=none}"),
        new("Audio – CD (WAV)", ".wav", "wav", "transcode{vcodec=none,acodec=s16l,channels=2,samplerate=44100,scodec=none}"),
    ];

    /// <summary>
    /// Video encoder for live recording and streaming from Settings → Performance → Encoder: "Automatic" / "x264" give
    /// H.264 High 10 (x26410b; plays in VLC, mpv and ffmpeg players, not in browsers or hardware decoders), "FFmpeg"
    /// gives MPEG-2 (plays almost everywhere, bigger files).
    /// </summary>
    public static string VideoEncoder(string encoder, string preset, string? tune = null) => encoder == "FFmpeg"
        ? "vcodec=mp2v,vb=12000"
        : $"vcodec=h264,venc=x26410b{{profile=high10,preset={preset}{(tune != null ? ",tune=" + tune : "")}}}";

    /// <summary>Quotes a destination for a sout chain.</summary>
    public static string Quote(string path) => "'" + path.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    public string FileChain(string destination) =>
        (Transcode != null ? "#" + Transcode + ":" : "#") + $"std{{access=file,mux={Mux},dst={Quote(destination)}}}";
}

/// <summary>
/// Settings → Recording. Recording a local file never touches playback: the range played while recording is cut from
/// the source afterwards by <see cref="RecordingExport"/>. Streams that can't be read again (network, capture) are
/// copied live through a second #duplicate branch instead (<see cref="Destination"/>); libVLC 3 can only re-encode
/// cleanly from the start of a file, so those are always copied, without subtitles.
/// </summary>
public static class RecordingChain
{
    public static readonly string[] Formats = ["MP4", "MKV", "MPEG-TS"];

    public static (string Extension, string Mux) Container(string format) => format switch
    {
        "MKV" => (".mkv", "mkv"),
        "MPEG-TS" => (".ts", "ts"),
        _ => (".mp4", "mp4"),
    };

    /// <summary>The second #duplicate destination of a live copy, select included: <c>dst=...,select="..."</c>.</summary>
    public static string Destination(string file, string format) =>
        $"dst=std{{access=file,mux={Container(format).Mux},dst={ConvertProfile.Quote(file)}}},select=\"nospu\"";
}

/// <summary>
/// Saves the part of a local file played while recording, with its own libVLC instance (tmp/validation/rec/clip*).
/// A copy cuts the range straight into the chosen container: video and audio as they are, starting at the keyframe
/// before the range. libVLC 3 can't start a re-encode mid-file (MP4 and MKV drop the late video stream, TS leaves it out
/// of its program table), so a re-encode first copies the range to a temporary TS, which also keeps a text or bitmap
/// subtitle in step, and then encodes that file from its start with the subtitle burnt in. Other subtitle formats
/// (WebVTT, ASS) don't survive the TS and are left out; <see cref="Result.SubtitlesDropped"/> says so.
/// </summary>
public static class RecordingExport
{
    public sealed record Request(string Source, long FromMs, long ToMs, string File, string Format, bool Copy,
        int AudioIndex, int SubtitleIndex, IReadOnlyList<(bool Audio, string Path)> Slaves, string Encoder);

    public sealed record Result(bool Saved, bool SubtitlesDropped);

    public static async Task<Result> RunAsync(Request r)
    {
        var mux = RecordingChain.Container(r.Format).Mux;
        var range = new List<string>
        {
            FormattableString.Invariant($":start-time={r.FromMs / 1000.0:0.###}"),
            FormattableString.Invariant($":stop-time={r.ToMs / 1000.0:0.###}"),
        };
        if (r.AudioIndex >= 0) range.Add($":audio-track={r.AudioIndex}");
        bool subtitles = !r.Copy && r.SubtitleIndex >= 0;
        if (subtitles) range.Add($":sub-track={r.SubtitleIndex}");
        else range.Add(":no-sub-autodetect-file");
        var slaves = subtitles ? r.Slaves : r.Slaves.Where(s => s.Audio).ToList();

        if (r.Copy)
        {
            using var copy = new Converter();
            return new(await copy.RunAsync(r.Source, r.File, new ConvertProfile("", "", mux, null), range, slaves), false);
        }

        var temp = r.File + ".part.ts";
        try
        {
            using (var cut = new Converter())
                if (!await cut.RunAsync(r.Source, temp, new ConvertProfile("", "", "ts", null), range, slaves)) return new(false, false);
            bool burn = subtitles && HasSubtitle(temp);
            var video = ConvertProfile.VideoEncoder(r.Encoder, "veryfast");
            var transcode = $"transcode{{{video},maxwidth=1920,maxheight=1080,{(burn ? "soverlay" : "scodec=none")},acodec=mp4a,ab=192,channels=2,samplerate=48000}}";
            using var encode = new Converter();
            bool saved = await encode.RunAsync(temp, r.File, new ConvertProfile("", "", mux, transcode),
                [burn ? ":sub-track=0" : ":no-sub-autodetect-file"]);
            return new(saved, subtitles && !burn);
        }
        finally { Converter.TryDelete(temp); }
    }

    private static bool HasSubtitle(string file)
    {
        using var vlc = new LibVLC("--quiet");
        using var media = new Media(vlc, file, FromType.FromPath);
        media.Parse(MediaParseOptions.ParseLocal, 8000).GetAwaiter().GetResult();
        return media.Tracks.Any(t => t.TrackType == TrackType.Text);
    }
}

/// <summary>Converts one file at a time with its own libVLC instance, reporting progress (0..1) on the caller's thread pool.</summary>
public sealed class Converter : IDisposable
{
    private readonly LibVLC _libVlc = new("--quiet", "--no-video-title-show");
    private MediaPlayer? _player;
    private bool _cancelled;

    public event Action<double>? Progress;

    /// <summary>Runs the conversion; true when it finished, false if it failed or was cancelled.</summary>
    public Task<bool> RunAsync(string source, string destination, ConvertProfile profile,
        IEnumerable<string>? options = null, IEnumerable<(bool Audio, string Path)>? slaves = null)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var media = new Media(_libVlc, source, FromType.FromPath);
        media.AddOption(":sout=" + profile.FileChain(destination));
        media.AddOption(":no-sout-all");
        media.AddOption(":sout-keep");
        foreach (var option in options ?? []) media.AddOption(option);
        foreach (var (audio, path) in slaves ?? [])
            if (File.Exists(path)) media.AddSlave(audio ? MediaSlaveType.Audio : MediaSlaveType.Subtitle, 4, new Uri(path).AbsoluteUri);
        var player = new MediaPlayer(_libVlc);
        _player = player;
        player.PositionChanged += (_, e) => Progress?.Invoke(e.Position);
        player.EndReached += (_, _) => done.TrySetResult(!_cancelled);
        player.EncounteredError += (_, _) => done.TrySetResult(false);
        player.Stopped += (_, _) => done.TrySetResult(!_cancelled && player.Position > 0.98f);
        player.Play(media);
        return done.Task.ContinueWith(t =>
        {
            // Released off the player's event thread, and before reporting: stopping is what finishes the file (an MP4's
            // index is written then), so the result is only known once it has returned.
            player.Stop();
            player.Dispose();
            media.Dispose();
            if (!t.Result) TryDelete(destination);
            return t.Result;
        }, TaskScheduler.Default);
    }

    public void Cancel()
    {
        _cancelled = true;
        var p = _player;
        if (p != null) ThreadPool.QueueUserWorkItem(_ => p.Stop());
    }

    internal static void TryDelete(string path)
    {
        // The muxer may still hold the file for a moment after stopping.
        for (int i = 0; i < 10; i++)
        {
            try { if (File.Exists(path)) File.Delete(path); return; }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { return; }
        }
    }

    public void Dispose() => ThreadPool.QueueUserWorkItem(_ => _libVlc.Dispose());

    /// <summary>A destination next to the source (or in <paramref name="folder"/>) that doesn't overwrite anything.</summary>
    public static string Destination(string source, string? folder, ConvertProfile profile)
    {
        var dir = string.IsNullOrWhiteSpace(folder) ? Path.GetDirectoryName(source)! : folder;
        var stem = Path.GetFileNameWithoutExtension(source);
        var path = Path.Combine(dir, stem + profile.Extension);
        for (int n = 1; File.Exists(path) || string.Equals(path, source, StringComparison.OrdinalIgnoreCase); n++)
            path = Path.Combine(dir, $"{stem} (converted{(n > 1 ? " " + n : "")}){profile.Extension}");
        return path;
    }
}
