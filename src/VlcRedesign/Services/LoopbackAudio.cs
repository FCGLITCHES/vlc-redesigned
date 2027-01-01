using System.Diagnostics;
using System.Runtime.InteropServices;
using Sdcb.FFmpeg.Raw;

namespace VlcRedesign.Services;

/// <summary>
/// What the default playback device is playing, through WASAPI shared-mode loopback, or what the default microphone
/// hears (records only; never plays, never changes a setting). Runs its own MTA thread that polls every 10 ms and hands
/// the device's mix format to a sink. Loopback goes quiet when nothing plays, so after <see cref="Begin"/> the stream is
/// padded with silence to follow the wall clock, keeping it in step with video timed the same way.
/// </summary>
internal sealed unsafe partial class LoopbackAudio : IDisposable
{
    /// <summary>Interleaved frames in the mix format (silence included); called on the capture thread.</summary>
    public delegate void Sink(byte* data, int frames);

    private static readonly Guid CLSID_MMDeviceEnumerator = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid IID_IMMDeviceEnumerator = new("a95664d2-9614-4f35-a746-de8db63617e6");
    private static readonly Guid IID_IAudioClient = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
    private static readonly Guid IID_IAudioCaptureClient = new("c8adbd64-e71e-48a0-a4de-185c395cd317");
    private const uint CLSCTX_ALL = 0x17, AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000, AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
    private const ushort WAVE_FORMAT_PCM = 1, WAVE_FORMAT_IEEE_FLOAT = 3, WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    private readonly Sink _sink;
    private readonly bool _mic;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly ManualResetEventSlim _stop = new();
    private string? _error;
    private long _origin, _delivered;
    private volatile bool _begun, _paused, _stopped;
    private byte[] _silence = [];

    public int SampleRate { get; private set; }
    public int Channels { get; private set; }
    public ulong ChannelMask { get; private set; }
    public AVSampleFormat SampleFormat { get; private set; } = AVSampleFormat.None;
    /// <summary>The capture thread has ended (device gone, or disposed).</summary>
    public bool Stopped => _stopped;
    private int BlockAlign => Channels * Math.Max(1, ffmpeg.av_get_bytes_per_sample(SampleFormat));

    private LoopbackAudio(Sink sink, bool microphone)
    {
        _sink = sink;
        _mic = microphone;
        _thread = new Thread(Run) { IsBackground = true, Name = microphone ? "Microphone" : "LoopbackAudio", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>
    /// Starts capture of the default playback device (loopback) or, with <paramref name="microphone"/>, of the default
    /// recording device; returns null with the reason when it can't.
    /// </summary>
    public static LoopbackAudio? Open(Sink sink, bool microphone, out string error)
    {
        var a = new LoopbackAudio(sink, microphone);
        a._thread.Start();
        if (!a._ready.Wait(TimeSpan.FromSeconds(5))) a._error ??= "the audio device didn't answer";
        if (a._error != null)
        {
            error = a._error;
            a.Dispose();
            return null;
        }
        error = "";
        return a;
    }

    /// <summary>From now on (a Stopwatch timestamp), audio goes to the sink; everything captured before is dropped.</summary>
    public void Begin(long origin)
    {
        Interlocked.Exchange(ref _origin, origin);
        Interlocked.Exchange(ref _delivered, 0);
        _begun = true;
    }

    /// <summary>Nothing reaches the sink until <see cref="Resume"/> (no silence either).</summary>
    public void Pause() => _paused = true;

    /// <summary>Carries on after a pause of <paramref name="paused"/> Stopwatch ticks, which the clock skips.</summary>
    public void Resume(long paused)
    {
        Interlocked.Add(ref _origin, paused);
        _paused = false;
    }

    private void Run()
    {
        IntPtr enumerator = 0, device = 0, client = 0, capture = 0;
        WaveFormat* mix = null;
        bool com = CoInitializeEx(0, 0) >= 0; // COINIT_MULTITHREADED
        bool started = false;
        try
        {
            var clsid = CLSID_MMDeviceEnumerator;
            var iid = IID_IMMDeviceEnumerator;
            Com.Check(CoCreateInstance(&clsid, 0, CLSCTX_ALL, &iid, &enumerator), "MMDeviceEnumerator");
            // GetDefaultAudioEndpoint(eRender or eCapture, eConsole)
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, int, IntPtr*, int>)Com.Slot(enumerator, 4))(enumerator, _mic ? 1 : 0, 0, &device) < 0 || device == 0)
                throw new InvalidOperationException(_mic ? "no microphone" : "no playback device");
            iid = IID_IAudioClient;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, void*, IntPtr*, int>)Com.Slot(device, 3))(device, &iid, CLSCTX_ALL, null, &client), "Activate");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, WaveFormat**, int>)Com.Slot(client, 8))(client, &mix), "GetMixFormat");
            ReadFormat(mix);
            // Initialize(shared, loopback or plain capture, 200 ms buffer)
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int, uint, long, long, WaveFormat*, Guid*, int>)Com.Slot(client, 3))(
                client, 0, _mic ? 0 : AUDCLNT_STREAMFLAGS_LOOPBACK, 2_000_000, 0, mix, null), "IAudioClient.Initialize");
            iid = IID_IAudioCaptureClient;
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Slot(client, 14))(client, &iid, &capture), "GetService");
            Com.Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(client, 10))(client), "IAudioClient.Start");
            started = true;
            _silence = new byte[SampleRate / 50 * BlockAlign]; // 20 ms
            if (SampleFormat == AVSampleFormat.U8) _silence.AsSpan().Fill(0x80);
            _ready.Set();

            while (!_stop.Wait(10))
            {
                bool got = false;
                uint next;
                while (((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Com.Slot(capture, 5))(capture, &next) >= 0 && next > 0)
                {
                    byte* data;
                    uint frames, flags;
                    ulong devicePos, qpc;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, ulong*, ulong*, int>)Com.Slot(capture, 3))(
                        capture, &data, &frames, &flags, &devicePos, &qpc) < 0) break;
                    try
                    {
                        if (_begun && !_paused && frames > 0)
                        {
                            got = true;
                            // Far ahead of the clock (silence was padded in, then late packets came): drop rather than drift.
                            if (_delivered - Expected() <= SampleRate / 5)
                            {
                                if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0) Silence((int)frames);
                                else Deliver(data, (int)frames);
                            }
                        }
                    }
                    finally
                    {
                        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Slot(capture, 4))(capture, frames);
                    }
                }
                // Nothing playing: no packets at all. Pad with silence once more than 100 ms behind the clock,
                // keeping 20 ms in hand for packets still on their way. A microphone always sends packets, but its
                // clock can run slow: it is pulled back into step once 200 ms behind.
                if (_begun && !_paused && (!got || _mic))
                {
                    long behind = Expected() - _delivered;
                    if (behind > SampleRate / (got ? 5 : 10)) Silence((int)(behind - SampleRate / 50));
                }
            }
        }
        catch (Exception e)
        {
            _error ??= e.Message;
            if (_ready.IsSet) Diagnostics.Note((_mic ? "microphone" : "loopback audio") + " stopped: " + e.Message);
        }
        finally
        {
            if (started) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Slot(client, 11))(client); // Stop
            if (mix != null) CoTaskMemFree(mix);
            Com.Release(capture);
            Com.Release(client);
            Com.Release(device);
            Com.Release(enumerator);
            if (com) CoUninitialize();
            _stopped = true;
            _ready.Set();
        }
    }

    private long Expected() => (Stopwatch.GetTimestamp() - Interlocked.Read(ref _origin)) * SampleRate / Stopwatch.Frequency;

    private void Deliver(byte* data, int frames)
    {
        _sink(data, frames);
        _delivered += frames;
    }

    private void Silence(int frames)
    {
        int chunk = _silence.Length / BlockAlign;
        fixed (byte* s = _silence)
            while (frames > 0)
            {
                int n = Math.Min(frames, chunk);
                Deliver(s, n);
                frames -= n;
            }
    }

    private void ReadFormat(WaveFormat* f)
    {
        SampleRate = (int)f->SamplesPerSec;
        Channels = f->Channels;
        ushort tag = f->FormatTag;
        if (tag == WAVE_FORMAT_EXTENSIBLE && f->Size >= 22)
        {
            var ext = (WaveFormatExtensible*)f;
            ChannelMask = ext->ChannelMask;
            tag = (ushort)ext->SubFormat.ToByteArray()[0]; // KSDATAFORMAT_SUBTYPE_PCM / _IEEE_FLOAT: Data1 is the format tag
        }
        SampleFormat = (tag, f->BitsPerSample) switch
        {
            (WAVE_FORMAT_IEEE_FLOAT, 32) => AVSampleFormat.Flt,
            (WAVE_FORMAT_IEEE_FLOAT, 64) => AVSampleFormat.Dbl,
            (WAVE_FORMAT_PCM, 16) => AVSampleFormat.S16,
            (WAVE_FORMAT_PCM, 32) => AVSampleFormat.S32,
            (WAVE_FORMAT_PCM, 8) => AVSampleFormat.U8,
            _ => throw new NotSupportedException($"unsupported mix format (tag {tag}, {f->BitsPerSample} bits)"),
        };
    }

    public void Dispose()
    {
        _stop.Set();
        if (_thread.IsAlive && Thread.CurrentThread != _thread) _thread.Join(3000);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatExtensible
    {
        public WaveFormat Format;
        public ushort ValidBitsPerSample;
        public uint ChannelMask;
        public Guid SubFormat;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(IntPtr reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, IntPtr outer, uint context, Guid* iid, IntPtr* result);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(void* p);
}
