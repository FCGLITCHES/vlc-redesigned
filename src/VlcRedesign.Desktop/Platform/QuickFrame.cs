using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Sdcb.FFmpeg.Raw;
using VlcRedesign.Services;
using static Sdcb.FFmpeg.Raw.ffmpeg;

namespace VlcRedesign.Platform;

/// <summary>
/// One picture from a video file, by FFmpeg: the key frame nearest to a fifth of the way in. Much quicker than playing it with
/// libVLC; what it can't do right (a turned phone video, Dolby Vision's own colours) it leaves to libVLC.
/// </summary>
internal static unsafe class QuickFrame
{
    public static Bitmap? Grab(string path, int width)
    {
        if (!FFmpegLoader.Available) return null;
        AVFormatContext* fmt = null;
        AVCodecContext* codec = null;
        AVPacket* packet = null;
        AVFrame* frame = null;
        SwsContext* sws = null;
        try
        {
            av_log_set_level(-8); // AV_LOG_QUIET
            if (avformat_open_input(&fmt, path, null, null) < 0 || avformat_find_stream_info(fmt, null) < 0) return null;
            AVCodec* decoder = null;
            int stream = av_find_best_stream(fmt, AVMediaType.Video, -1, -1, &decoder, 0);
            if (stream < 0 || decoder == null) return null;
            var st = fmt->streams[stream];
            var par = st->codecpar;
            for (int i = 0; i < par->nb_coded_side_data; i++)
                if (par->coded_side_data[i].type is AVPacketSideDataType.Displaymatrix or AVPacketSideDataType.DoviConf) return null;
            codec = avcodec_alloc_context3(decoder);
            if (avcodec_parameters_to_context(codec, par) < 0) return null;
            codec->thread_count = 2;
            if (avcodec_open2(codec, decoder, null) < 0) return null;
            if (fmt->duration > 4_000_000) // in microseconds
            {
                long start = fmt->start_time > 0 ? fmt->start_time : 0;
                av_seek_frame(fmt, -1, start + fmt->duration / 5, 1 /* AVSEEK_FLAG_BACKWARD */);
            }
            packet = av_packet_alloc();
            frame = av_frame_alloc();
            bool got = false, ended = false;
            for (int reads = 0; !got && reads < 4000; reads++)
            {
                if (!ended && av_read_frame(fmt, packet) < 0) { ended = true; avcodec_send_packet(codec, null); }
                else if (!ended)
                {
                    if (packet->stream_index == stream) avcodec_send_packet(codec, packet);
                    av_packet_unref(packet);
                }
                got = avcodec_receive_frame(codec, frame) >= 0;
                if (ended && !got) break;
            }
            if (!got || frame->width <= 0) return null;

            double shape = frame->sample_aspect_ratio is { Num: > 0, Den: > 0 } s ? (double)s.Num / s.Den : 1;
            double scale = Math.Min(1, width / (frame->width * shape));
            int w = Math.Max(2, (int)(frame->width * shape * scale) & ~1), h = Math.Max(2, (int)(frame->height * scale) & ~1);
            sws = sws_getContext(frame->width, frame->height, (AVPixelFormat)frame->format, w, h, AVPixelFormat.Bgra, 4 /* SWS_BICUBIC */, null, null, null);
            if (sws == null) return null;
            bool hd = frame->colorspace == AVColorSpace.Bt709 || (frame->colorspace == AVColorSpace.Unspecified && frame->height >= 720);
            int* table = sws_getCoefficients(hd ? 1 : 5);
            sws_setColorspaceDetails(sws, table, frame->color_range == AVColorRange.Jpeg ? 1 : 0, table, 1, 0, 1 << 16, 1 << 16);
            var pixels = new byte[w * h * 4];
            fixed (byte* p = pixels)
            {
                var from = new byte*[] { (byte*)frame->data[0], (byte*)frame->data[1], (byte*)frame->data[2], (byte*)frame->data[3] };
                var fromStride = new[] { frame->linesize[0], frame->linesize[1], frame->linesize[2], frame->linesize[3] };
                if (sws_scale(sws, from, fromStride, 0, frame->height, new byte*[] { p, null, null, null }, [w * 4, 0, 0, 0]) <= 0) return null;
                return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, (IntPtr)p, new PixelSize(w, h), new Vector(96, 96), w * 4);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Diagnostics.Note("thumbnail by FFmpeg: " + ex.Message);
            return null;
        }
        finally
        {
            if (sws != null) sws_freeContext(sws);
            if (frame != null) av_frame_free(&frame);
            if (packet != null) av_packet_free(&packet);
            if (codec != null) avcodec_free_context(&codec);
            if (fmt != null) avformat_close_input(&fmt);
        }
    }
}