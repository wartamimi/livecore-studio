using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Threading.Channels;

namespace LiveCore.Core;

public sealed record EncoderSettings(string Codec = "libx264", int VideoKbps = 4500, int AudioKbps = 160)
{
    public static readonly IReadOnlyDictionary<string, string> Codecs = new Dictionary<string, string>
    {
        ["libx264"] = "-preset veryfast -profile:v high",   // CPU, always available
        ["h264_nvenc"] = "-preset p4",                      // NVIDIA
        ["h264_qsv"] = "-preset veryfast",                  // Intel Quick Sync
        ["h264_amf"] = "-quality speed",                    // AMD
    };
}

/// <summary>One output (stream or recording): program video on stdin, master audio on a named pipe, one ffmpeg process.</summary>
public sealed class Encoder : IDisposable
{
    readonly OutputFormat _format;
    readonly EncoderSettings _settings;
    readonly string _target, _muxer;
    readonly bool _reconnect;
    readonly CancellationTokenSource _stop = new();
    readonly Stopwatch _uptime = Stopwatch.StartNew();
    Channel<byte[]> _video = null!;
    Channel<byte[]> _audio = null!;

    public string Status { get; private set; } = "Starting";
    public string? LastError { get; private set; }
    public double Kbps { get; private set; }
    public long DroppedFrames { get; private set; }
    public int Reconnects { get; private set; }
    public TimeSpan Uptime => _uptime.Elapsed;

    Encoder(string target, string muxer, OutputFormat format, EncoderSettings settings, bool reconnect)
    {
        (_target, _muxer, _format, _settings, _reconnect) = (target, muxer, format, settings, reconnect);
        _ = Task.Run(RunAsync);
    }

    /// <summary>RTMP/RTMPS (flv) or SRT (MPEG-TS) destination, reconnecting on failure.</summary>
    public static Encoder Stream(string url, string key, OutputFormat f, EncoderSettings s) =>
        new(StreamTarget(url, key), url.TrimStart().StartsWith("srt://", StringComparison.OrdinalIgnoreCase) ? "mpegts" : "flv", f, s, reconnect: true);

    public static Encoder Record(string path, OutputFormat f, EncoderSettings s) =>
        new(path, Muxer(path), f, s, reconnect: false);

    /// <summary>The target without stream key or query, safe for logs.</summary>
    string LogName => Uri.TryCreate(_target, UriKind.Absolute, out var u) && !u.IsFile ? $"{u.Scheme}://{u.Host}" : _target;

    public static string StreamTarget(string url, string key) =>
        string.IsNullOrWhiteSpace(key) || url.TrimStart().StartsWith("srt://", StringComparison.OrdinalIgnoreCase)
            ? url.Trim() : url.Trim().TrimEnd('/') + "/" + key.Trim();

    public static string Muxer(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mkv" => "matroska",
        ".mov" => "mov",
        ".flv" => "flv",
        _ => "mp4",
    };

    public static string Arguments(OutputFormat f, EncoderSettings s, string audioPipe, string target, string muxer)
    {
        var mux = muxer == "mp4" ? "-movflags +frag_keyframe+empty_moov+default_base_moof " : ""; // playable even after a crash
        return $"-loglevel error -progress pipe:1 -stats_period 1 " +
               $"-f rawvideo -pix_fmt bgra -s {f.Width}x{f.Height} -framerate {f.Fps} -i - " +
               $"-f s16le -ar {AudioSource.Rate} -ac {AudioSource.Channels} -i {Ffmpeg.Quote(audioPipe)} " +
               $"-map 0:v -map 1:a -c:v {s.Codec} {EncoderSettings.Codecs.GetValueOrDefault(s.Codec, "")} " +
               $"-b:v {s.VideoKbps}k -maxrate {s.VideoKbps}k -bufsize {s.VideoKbps * 2}k -g {f.Fps * 2} -pix_fmt yuv420p " +
               $"-c:a aac -b:a {s.AudioKbps}k {mux}-f {muxer} {Ffmpeg.Quote(target)}";
    }

    /// <summary>Queues a copy of a program frame; drops it if the encoder is behind.</summary>
    public void PushVideo(byte[] frame) => Push(_video, frame, counts: true);

    /// <summary>Queues a copy of a mixer block.</summary>
    public void PushAudio(byte[] pcm) => Push(_audio, pcm, counts: false);

    void Push(Channel<byte[]>? channel, byte[] data, bool counts)
    {
        if (channel is null || Status != "Live") return;
        var copy = ArrayPool<byte>.Shared.Rent(data.Length);
        data.CopyTo(copy, 0);
        if (!channel.Writer.TryWrite(copy))
        {
            ArrayPool<byte>.Shared.Return(copy);
            if (counts) DroppedFrames++;
        }
    }

    async Task RunAsync()
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!_stop.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            await RunOnceAsync();
            if (!_reconnect || _stop.IsCancellationRequested) break;
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(30)) delay = TimeSpan.FromSeconds(2);
            Status = "Reconnecting";
            Log.Write($"Output {LogName}: reconnecting in {delay.TotalSeconds} s");
            Reconnects++;
            try { await Task.Delay(delay, _stop.Token); } catch (OperationCanceledException) { break; }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
        }
        Status = _stop.IsCancellationRequested ? "Stopped" : "Failed";
    }

    async Task RunOnceAsync()
    {
        var pipeName = "livecore_audio_" + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var ffmpeg = Ffmpeg.Start(Arguments(_format, _settings, @"\\.\pipe\" + pipeName, _target, _muxer), e => { LastError = e.Replace(_target, LogName); Log.Write($"Output {LogName}: {LastError}"); }, stdin: true);
        _video = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(_format.Fps / 2) { SingleReader = true });
        _audio = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(100) { SingleReader = true });
        Status = "Live";
        var progress = ReadProgressAsync(ffmpeg.StandardOutput);
        var video = DrainAsync(_video.Reader, ffmpeg.StandardInput.BaseStream, _format.FrameBytes);
        var audio = Task.Run(async () =>
        {
            try { await pipe.WaitForConnectionAsync(_stop.Token); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { return; }
            await DrainAsync(_audio.Reader, pipe, AudioMixerBlockBytes);
        });
        var exited = ffmpeg.WaitForExitAsync();
        await Task.WhenAny(exited, Task.Delay(Timeout.Infinite, _stop.Token).ContinueWith(_ => { }));
        _video.Writer.TryComplete();
        _audio.Writer.TryComplete();
        if (!exited.IsCompleted)
        {
            // Graceful stop: close both inputs so ffmpeg finalizes the file.
            await Task.WhenAny(Task.WhenAll(video, audio), Task.Delay(3000));
            ffmpeg.StandardInput.Close();
            pipe.Dispose();
            if (await Task.WhenAny(exited, Task.Delay(8000)) != exited) ffmpeg.Kill();
        }
        await Task.WhenAny(progress, Task.Delay(1000));
        Kbps = 0;
    }

    const int AudioMixerBlockBytes = AudioSource.Rate / 100 * AudioSource.Channels * 2;

    async Task DrainAsync(ChannelReader<byte[]> reader, Stream output, int length)
    {
        try
        {
            await foreach (var buffer in reader.ReadAllAsync())
            {
                try { await output.WriteAsync(buffer.AsMemory(0, length)); }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    async Task ReadProgressAsync(StreamReader progress)
    {
        while (await progress.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("bitrate=") && double.TryParse(line[8..].Replace("kbits/s", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var kbps))
                Kbps = kbps;
        }
    }

    public void Dispose() => _stop.Cancel();
}
