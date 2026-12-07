using System.Diagnostics;

namespace LiveCore.Core;

/// <summary>Runs one ffmpeg decoder and hands its raw stdout to the subclass in fixed-size chunks.</summary>
public abstract class FfmpegSource : IDisposable
{
    readonly Process _ffmpeg;

    public string Name { get; }
    public string? Error { get; private set; }
    public bool IsRunning => !_ffmpeg.HasExited;

    protected FfmpegSource(string name, string args, int chunkBytes)
    {
        Name = name;
        _ffmpeg = Ffmpeg.Start("-loglevel error " + args, e => Error = e);
        new Thread(() => ReadLoop(chunkBytes)) { IsBackground = true, Name = name }.Start();
    }

    void ReadLoop(int chunkBytes)
    {
        var stream = _ffmpeg.StandardOutput.BaseStream;
        try
        {
            while (true)
            {
                var chunk = NextBuffer(chunkBytes);
                stream.ReadExactly(chunk, 0, chunkBytes);
                OnChunk(chunk);
            }
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ObjectDisposedException) { }
    }

    protected abstract byte[] NextBuffer(int size);
    protected abstract void OnChunk(byte[] chunk);

    public static bool IsImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    /// <summary>ffmpeg input arguments for a media file, looped and played in real time.</summary>
    public static string FileInput(string path, int fps) =>
        IsImage(path) ? $"-re -loop 1 -framerate {fps} -i {Ffmpeg.Quote(path)}" : $"-re -hwaccel auto -stream_loop -1 -i {Ffmpeg.Quote(path)}";

    public void Dispose()
    {
        try { if (!_ffmpeg.HasExited) _ffmpeg.Kill(); } catch (InvalidOperationException) { }
        _ffmpeg.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>A camera or media file decoded to BGRA frames in the program format. Keeps only the newest frame.</summary>
public sealed class VideoSource : FfmpegSource
{
    readonly byte[][] _buffers = new byte[3][];
    int _next;
    volatile byte[]? _latest;

    public byte[]? Latest => _latest;

    VideoSource(string name, string input, OutputFormat f)
        : base(name, $"{input} -an -vf \"{f.ScaleFilter}\" -f rawvideo -", f.FrameBytes) { }

    public static VideoSource Camera(string device, OutputFormat f) =>
        new(device, $"-f dshow -rtbufsize 256M -i video={Ffmpeg.Quote(device)}", f);

    public static VideoSource File(string path, OutputFormat f) =>
        new(Path.GetFileName(path), FileInput(path, f.Fps), f);

    // Three rotating buffers: the one being filled is never the one readers hold as Latest.
    protected override byte[] NextBuffer(int size) => _buffers[_next] ??= new byte[size];

    protected override void OnChunk(byte[] chunk)
    {
        _latest = chunk;
        _next = (_next + 1) % _buffers.Length;
    }
}

/// <summary>A microphone or media file decoded to 48 kHz stereo s16le, buffered for the mixer.</summary>
public sealed class AudioSource : FfmpegSource, IAudioChannel
{
    public const int Rate = 48000, Channels = 2;
    const int ChunkBytes = Rate / 100 * Channels * 2; // 10 ms

    readonly SampleRing _ring = new(Rate * Channels / 5); // at most 200 ms latency
    readonly byte[] _chunk = new byte[ChunkBytes];

    public float Gain { get; set; } = 1;
    public bool Muted { get; set; }
    public float Level { get; set; }
    public FxChain Fx { get; set; } = new(new AudioFx());
    /// <summary>The same input's video, for audio-follow-video.</summary>
    public VideoSource? Partner { get; set; }
    internal float Follow { get; set; } = 1;

    AudioSource(string name, string input) : base(name, $"{input} -vn -ac {Channels} -ar {Rate} -f s16le -", ChunkBytes) { }

    public static AudioSource Microphone(string device) =>
        new(device, $"-f dshow -audio_buffer_size 20 -i audio={Ffmpeg.Quote(device)}");

    public static AudioSource File(string path) => new(Path.GetFileName(path), FileInput(path, 30));

    protected override byte[] NextBuffer(int size) => _chunk;

    protected override void OnChunk(byte[] chunk) =>
        _ring.Write(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(chunk));

    /// <summary>Fills <paramref name="dst"/> with buffered samples, silence on underrun.</summary>
    public void Read(Span<short> dst) => _ring.Read(dst);
}
