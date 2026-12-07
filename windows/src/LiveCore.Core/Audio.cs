using System.Diagnostics;

namespace LiveCore.Core;

/// <summary>A fader strip: a source or the master bus.</summary>
public interface IAudioChannel
{
    string Name { get; }
    float Gain { get; set; }
    bool Muted { get; set; }
    /// <summary>Peak of the last block, 0..1 linear.</summary>
    float Level { get; }
}

/// <summary>Fixed-capacity sample FIFO. Overflow drops the oldest samples so latency stays bounded.</summary>
public sealed class SampleRing(int capacity)
{
    readonly short[] _data = new short[capacity];
    int _read, _count;

    public int Count { get { lock (_data) return _count; } }

    public void Write(ReadOnlySpan<short> src)
    {
        lock (_data)
        {
            foreach (var s in src)
            {
                _data[(_read + _count) % _data.Length] = s;
                if (_count < _data.Length) _count++;
                else _read = (_read + 1) % _data.Length;
            }
        }
    }

    public void Read(Span<short> dst)
    {
        lock (_data)
        {
            var n = Math.Min(dst.Length, _count);
            for (var i = 0; i < n; i++) dst[i] = _data[(_read + i) % _data.Length];
            dst[n..].Clear();
            _read = (_read + n) % _data.Length;
            _count -= n;
        }
    }
}

/// <summary>Mixes all sources every 10 ms into one 48 kHz stereo s16le stream (the master bus).</summary>
public sealed class AudioMixer : IAudioChannel, IDisposable
{
    const int BlockSamples = AudioSource.Rate / 100 * AudioSource.Channels;

    readonly List<AudioSource> _sources = [];
    readonly float[] _mix = new float[BlockSamples];
    readonly float[] _buf = new float[BlockSamples];
    readonly short[] _block = new short[BlockSamples];
    readonly Limiter _limiter = new();
    readonly LoudnessMeter _loudness = new();
    readonly byte[] _pcm = new byte[BlockSamples * 2];
    volatile bool _stopped;

    public string Name => "Master";
    public float Gain { get; set; } = 1;
    public bool Muted { get; set; }
    public float Level { get; private set; }
    public double MomentaryLufs => _loudness.Momentary;
    public double ShortTermLufs => _loudness.ShortTerm;

    /// <summary>Tells whether a video source is on Program (for audio-follow-video).</summary>
    public Func<VideoSource, bool> OnProgram { get; set; } = _ => true;

    /// <summary>Raised on the mixer thread with 10 ms of PCM; the buffer is reused, copy it.</summary>
    public event Action<byte[]>? Output;

    public AudioMixer() => new Thread(Loop) { IsBackground = true, Name = "AudioMixer", Priority = ThreadPriority.Highest }.Start();

    public void Add(AudioSource s) { lock (_sources) _sources.Add(s); }
    public void Remove(AudioSource s) { lock (_sources) _sources.Remove(s); }

    void Loop() => Pacer.Run(100, () => _stopped, MixBlock);

    void MixBlock()
    {
        Array.Clear(_mix);
        lock (_sources)
        {
            foreach (var s in _sources)
            {
                s.Read(_block);
                for (var i = 0; i < _block.Length; i++) _buf[i] = _block[i] / 32768f;
                s.Fx.Process(_buf);
                var live = !s.Fx.Settings.FollowVideo || s.Partner is not { } v || OnProgram(v);
                s.Follow = Math.Clamp(s.Follow + (live ? 0.04f : -0.04f), 0, 1); // 250 ms ramp
                s.Level = Accumulate(_mix, _buf, s.Muted ? 0 : s.Gain * s.Follow);
            }
        }
        var master = Muted ? 0 : Gain;
        for (var i = 0; i < _mix.Length; i++) _mix[i] *= master;
        _limiter.Process(_mix);
        _loudness.Process(_mix);
        Level = ToPcm16(_mix, 1, _pcm);
        Output?.Invoke(_pcm);
    }

    /// <summary>Adds <paramref name="src"/> × gain into <paramref name="mix"/>; returns the post-fader peak.</summary>
    public static float Accumulate(Span<float> mix, ReadOnlySpan<float> src, float gain)
    {
        var peak = 0f;
        for (var i = 0; i < src.Length; i++)
        {
            var v = src[i] * gain;
            mix[i] += v;
            peak = Math.Max(peak, Math.Abs(v));
        }
        return peak;
    }

    /// <summary>Applies master gain, clips, writes little-endian s16; returns the peak.</summary>
    public static float ToPcm16(ReadOnlySpan<float> mix, float gain, Span<byte> dst)
    {
        var peak = 0f;
        for (var i = 0; i < mix.Length; i++)
        {
            var v = Math.Clamp(mix[i] * gain, -1f, 1f);
            peak = Math.Max(peak, Math.Abs(v));
            BitConverter.TryWriteBytes(dst[(i * 2)..], (short)(v * 32767));
        }
        return peak;
    }

    public void Dispose() => _stopped = true;
}

/// <summary>Calls a tick at a fixed rate on the current thread. Ticks are counted from start, so the average rate is exact even with coarse sleeps.</summary>
public static class Pacer
{
    public static void Run(int ticksPerSecond, Func<bool> stop, Action tick)
    {
        var period = Stopwatch.Frequency / ticksPerSecond;
        var next = Stopwatch.GetTimestamp();
        while (!stop())
        {
            tick();
            next += period;
            var wait = next - Stopwatch.GetTimestamp();
            if (wait > 0) Thread.Sleep(TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency));
            else if (wait < -period * 10) next = Stopwatch.GetTimestamp(); // fell far behind: resync, don't burst
        }
    }
}
