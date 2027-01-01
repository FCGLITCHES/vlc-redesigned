using System.Collections.Concurrent;
using System.IO;
using Sdcb.FFmpeg.Raw;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Services;

internal enum YuvStandard { Unknown, Bt601, Bt709, Bt2020 }

/// <summary>How a video stream's samples are meant to be turned into colours, as its container or bitstream says.</summary>
/// <param name="Deep">More than 8 bits a sample.</param>
/// <param name="DenseChroma">Colour stored finer than 4:2:0 (4:2:2, 4:4:4, RGB).</param>
/// <param name="Dovi5">Dolby Vision profile 5: its own colour system, with no ordinary HDR picture underneath.</param>
/// <param name="Kind">Codec, profile, sample format and size class: what decides whether a graphics card can decode it.</param>
internal readonly record struct VideoColorInfo(YuvStandard Standard, bool FullRange, bool Hdr, bool Deep = false, bool DenseChroma = false, bool Dovi5 = false, string Kind = "")
{
    /// <summary>
    /// HDR and wide-gamut pictures need tone and gamut mapping, which the GPU output does and the app's converter
    /// does not: there they would come out pale. Pictures with more than 8 bits or finer colour than 4:2:0 reach the
    /// converter already cut down to 8-bit 4:2:0 by libVLC; the GPU output takes them as they are.
    /// </summary>
    public bool NeedsGpu => !Dovi5 && (Hdr || Standard == YuvStandard.Bt2020 || Deep || DenseChroma);
}

/// <summary>
/// Reads the colour description of local video files. libVLC 3 does not pass it to the frame callbacks, and without
/// it every picture was converted as BT.709 limited range: SD (BT.601) files showed green at 161 instead of 191 and
/// full-range files lost their darkest and brightest 6% (2026-12-07). The file's headers are read once with FFmpeg on a
/// pool thread while libVLC opens the same file; no frame is decoded.
/// </summary>
internal static unsafe class VideoColor
{
    private static readonly ConcurrentDictionary<string, Task<VideoColorInfo?>> Reads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The colour description of <paramref name="path"/>, being read or already read; null for streams.</summary>
    public static Task<VideoColorInfo?>? Read(string? path)
    {
        if (!SystemFeatures.FFmpeg || string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return null;
        if (Reads.Count > 512) Reads.Clear();
        return Reads.GetOrAdd(path, p => Task.Run(() => ReadFile(p)));
    }

    /// <summary>What is known now, without waiting.</summary>
    public static VideoColorInfo? Known(string? path) =>
        path != null && Reads.TryGetValue(path, out var read) && read.IsCompletedSuccessfully ? read.Result : null;

    // libVLC 3 plays profile 5 as if it were ordinary video, in green and purple; the app's converter knows its colours.
    private static bool IsDovi5(AVCodecParameters* par)
    {
        for (int i = 0; i < par->nb_coded_side_data; i++)
        {
            var side = par->coded_side_data[i];
            // AVDOVIDecoderConfigurationRecord: version (two bytes), then the profile.
            if (side.type == AVPacketSideDataType.DoviConf && (int)side.size > 2) return side.data[2] == 5;
        }
        return false;
    }

    private static VideoColorInfo? ReadFile(string path)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        AVFormatContext* fmt = null;
        try
        {
            if (!File.Exists(path)) return null;
            av_log_set_level(-8); // AV_LOG_QUIET
            if (avformat_open_input(&fmt, path, null, null) < 0) return null;
            if (avformat_find_stream_info(fmt, null) < 0) return null;
            int stream = av_find_best_stream(fmt, AVMediaType.Video, -1, -1, null, 0);
            if (stream < 0) return null;
            var par = fmt->streams[stream]->codecpar;
            int space = (int)par->color_space, range = (int)par->color_range, transfer = (int)par->color_trc, format = par->format;
            var desc = format >= 0 ? av_pix_fmt_desc_get((AVPixelFormat)format) : null;
            bool deep = desc != null && desc->comp[0].depth > 8;
            bool dense = desc != null && desc->nb_components >= 3 && (desc->log2_chroma_w == 0 || desc->log2_chroma_h == 0);
            var info = new VideoColorInfo(
                space switch
                {
                    1 => YuvStandard.Bt709,                 // AVCOL_SPC_BT709
                    4 or 5 or 6 => YuvStandard.Bt601,       // FCC, BT470BG, SMPTE170M
                    9 or 10 => YuvStandard.Bt2020,          // BT2020 non-constant / constant luminance
                    _ => YuvStandard.Unknown,
                },
                // AVCOL_RANGE_JPEG, or one of the "J" pixel formats (yuvj420p, yuvj422p, yuvj444p, yuvj440p).
                range == 2 || format is 12 or 13 or 14 or 32,
                transfer is 16 or 18,                       // SMPTE 2084 (PQ), ARIB STD-B67 (HLG)
                deep, dense, IsDovi5(par),
                format < 0 ? "" : $"{(int)par->codec_id}.{par->profile}.{format}.{Math.Max(par->width, par->height) switch { <= 2048 => "2k", <= 4096 => "4k", _ => "8k" }}");
            Diagnostics.Note($"video colour: space={space} range={range} transfer={transfer} format={format} -> {info.Standard} full={info.FullRange} hdr={info.Hdr} deep={info.Deep} dense={info.DenseChroma} dovi5={info.Dovi5} in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:F0} ms");
            return info;
        }
        catch (Exception ex)
        {
            Diagnostics.Note("video colour unavailable: " + ex.Message);
            return null;
        }
        finally
        {
            if (fmt != null) avformat_close_input(&fmt);
        }
    }
}
