using System.Globalization;
using System.IO;
using System.Text;

namespace VlcRedesign.Services;

/// <summary>
/// ReplayGain tags of a FLAC file (its Vorbis comment block). libVLC 3's FLAC demuxer does not pass them to the audio
/// output, so a tagged FLAC played at the untagged default (-7 dB) whatever its tags said; they are read here instead.
/// </summary>
public sealed record FlacReplayGain(float? TrackGain, float? TrackPeak, float? AlbumGain, float? AlbumPeak)
{
    /// <summary>
    /// The linear gain libVLC would apply for this mode ("track" / "album") and preamp (dB), chosen as libVLC chooses
    /// (the other mode's gain when this one is missing) and limited by the peak; null when off or untagged.
    /// </summary>
    public float? Multiplier(string mode, float preamp)
    {
        if (mode is not ("track" or "album")) return null;
        bool album = mode == "album";
        if ((album ? AlbumGain : TrackGain) == null) album = !album;
        if ((album ? AlbumGain : TrackGain) is not float gain) return null;
        float m = MathF.Pow(10, (gain + preamp) / 20);
        // libVLC's peak protection (on by default): never past full scale at the tagged peak.
        return (album ? AlbumPeak : TrackPeak) is float peak and > 0 ? MathF.Min(m, 1 / peak) : m;
    }

    /// <summary>The tags of a local FLAC file, or null when it is not one, has none or cannot be read.</summary>
    public static FlacReplayGain? Read(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
            using var r = new BinaryReader(f);
            var magic = r.ReadBytes(4);
            if (magic.Length == 4 && magic[0] == 'I' && magic[1] == 'D' && magic[2] == '3')
            {
                // An ID3v2 tag in front: skip it (syncsafe size, plus a footer when flagged).
                var h = r.ReadBytes(6);
                long size = (h[2] & 0x7F) << 21 | (h[3] & 0x7F) << 14 | (h[4] & 0x7F) << 7 | (h[5] & 0x7F);
                f.Position = 10 + size + ((h[1] & 0x10) != 0 ? 10 : 0);
                magic = r.ReadBytes(4);
            }
            if (Encoding.ASCII.GetString(magic) != "fLaC") return null;
            while (true)
            {
                var head = r.ReadBytes(4);
                if (head.Length < 4) return null;
                int length = head[1] << 16 | head[2] << 8 | head[3];
                if ((head[0] & 0x7F) == 4) return Parse(r.ReadBytes(length));
                if ((head[0] & 0x80) != 0) return null;
                f.Position += length;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or EndOfStreamException)
        {
            return null;
        }
    }

    private static FlacReplayGain? Parse(byte[] block)
    {
        // Little-endian: vendor length + vendor, comment count, then length-prefixed "KEY=value" UTF-8 comments.
        float? trackGain = null, trackPeak = null, albumGain = null, albumPeak = null;
        int at = 4 + BitConverter.ToInt32(block, 0);
        int count = BitConverter.ToInt32(block, at);
        at += 4;
        for (int i = 0; i < count && at + 4 <= block.Length; i++)
        {
            int length = BitConverter.ToInt32(block, at);
            at += 4;
            if (length < 0 || at + length > block.Length) break;
            var comment = Encoding.UTF8.GetString(block, at, length);
            at += length;
            int eq = comment.IndexOf('=');
            if (eq < 0) continue;
            float? value = Number(comment[(eq + 1)..]);
            switch (comment[..eq].ToUpperInvariant())
            {
                case "REPLAYGAIN_TRACK_GAIN": trackGain = value; break;
                case "REPLAYGAIN_TRACK_PEAK": trackPeak = value; break;
                case "REPLAYGAIN_ALBUM_GAIN": albumGain = value; break;
                case "REPLAYGAIN_ALBUM_PEAK": albumPeak = value; break;
            }
        }
        return trackGain == null && albumGain == null ? null : new(trackGain, trackPeak, albumGain, albumPeak);
    }

    // "-10.00 dB", "+3.2 dB" or a bare number.
    private static float? Number(string text)
    {
        var t = text.Trim();
        if (t.EndsWith("dB", StringComparison.OrdinalIgnoreCase)) t = t[..^2].TrimEnd();
        return float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : null;
    }
}
