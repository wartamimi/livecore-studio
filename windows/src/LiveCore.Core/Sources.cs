using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace LiveCore.Core;

/// <summary>BGRA frames of one input in the program format. Keeps only the newest frame.</summary>
public sealed class VideoSource(string name)
{
    readonly byte[][] _buffers = new byte[3][];
    int _next;
    volatile byte[]? _latest;

    public string Name { get; } = name;
    public string? Error { get; set; }
    public byte[]? Latest => _latest;

    // Three rotating buffers: the one being filled is never the one readers hold as Latest.
    public byte[] NextBuffer(int size) => _buffers[_next] ??= new byte[size];

    public void Publish(byte[] frame)
    {
        _latest = frame;
        _next = (_next + 1) % _buffers.Length;
        Error = null;
    }
}

/// <summary>48 kHz stereo s16le of one input, buffered for the mixer, with its fader and effects.</summary>
public sealed class AudioSource(string name) : IAudioChannel
{
    public const int Rate = 48000, Channels = 2;
    public const int BlockBytes = Rate / 100 * Channels * 2; // 10 ms

    readonly SampleRing _ring = new(Rate * Channels / 5); // at most 200 ms latency

    public string Name { get; } = name;
    public string? Error { get; set; }
    public float Gain { get; set; } = 1;
    public bool Muted { get; set; }
    public float Level { get; set; }
    public FxChain Fx { get; set; } = new(new AudioFx());
    /// <summary>The same input's video, for audio-follow-video.</summary>
    public VideoSource? Partner { get; set; }
    internal float Follow { get; set; } = 1;

    public void Write(ReadOnlySpan<byte> pcm) => _ring.Write(MemoryMarshal.Cast<byte, short>(pcm));

    /// <summary>Fills <paramref name="dst"/> with buffered samples, silence on underrun.</summary>
    public void Read(Span<short> dst) => _ring.Read(dst);
}

/// <summary>One ffmpeg process per input: video frames on stdout, audio on a named pipe (one connection, so A/V stay
/// together). Restarts 2 s after it stops, so an unplugged camera or a dropped stream comes back by itself.</summary>
public sealed class Decoder : IDisposable
{
    readonly string _input;
    readonly OutputFormat _format;
    readonly VideoSource? _video;
    readonly AudioSource? _audio;
    readonly CancellationTokenSource _stop = new();
    Process? _process;

    public Decoder(string input, OutputFormat format, VideoSource? video, AudioSource? audio)
    {
        (_input, _format, _video, _audio) = (input, format, video, audio);
        new Thread(Run) { IsBackground = true, Name = video?.Name ?? audio?.Name }.Start();
    }

    void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { RunOnce(); }
            catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { Report(e.Message); }
            _stop.Token.WaitHandle.WaitOne(2000);
        }
    }

    void RunOnce()
    {
        var pipeName = "livecore_in_" + Guid.NewGuid().ToString("N");
        using var pipe = _audio is null ? null : new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var args = "-loglevel error " + _input;
        if (_video is not null) args += $" -map 0:v:0 -vf \"{_format.ScaleFilter}\" -f rawvideo pipe:1";
        if (_audio is not null) args += $" -map 0:a:0 -ac {AudioSource.Channels} -ar {AudioSource.Rate} -f s16le -truncate 0 {Ffmpeg.Quote(@"\\.\pipe\" + pipeName)}";
        using var p = Ffmpeg.Start(args, Report);
        _process = p;
        if (_stop.IsCancellationRequested) return;
        var audio = pipe is null ? Task.CompletedTask : Task.Run(() => ReadAudio(pipe));
        if (_video is not null) ReadVideo(p.StandardOutput.BaseStream);
        else p.WaitForExit();
        if (!p.HasExited) p.Kill();
        pipe?.Dispose();
        audio.Wait(1000);
    }

    void ReadVideo(Stream stdout)
    {
        try
        {
            while (true)
            {
                var frame = _video!.NextBuffer(_format.FrameBytes);
                stdout.ReadExactly(frame, 0, frame.Length);
                _video.Publish(frame);
            }
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ObjectDisposedException) { }
    }

    void ReadAudio(NamedPipeServerStream pipe)
    {
        var block = new byte[AudioSource.BlockBytes];
        try
        {
            pipe.WaitForConnection();
            while (true)
            {
                pipe.ReadExactly(block);
                _audio!.Write(block);
            }
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    void Report(string error)
    {
        Log.Write($"Input {_video?.Name ?? _audio?.Name}: {error}");
        if (_video is not null) _video.Error = error;
        if (_audio is not null) _audio.Error = error;
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { if (_process is { HasExited: false } p) p.Kill(); } catch (InvalidOperationException) { }
    }
}
