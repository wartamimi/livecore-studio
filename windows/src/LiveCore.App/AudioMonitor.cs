using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LiveCore.App;

/// <summary>Plays the master bus on a chosen output device (headphones) through WASAPI.</summary>
public sealed class AudioMonitor : IDisposable
{
    readonly BufferedWaveProvider _buffer = new(new WaveFormat(48000, 16, 2))
    {
        BufferDuration = TimeSpan.FromMilliseconds(300),
        DiscardOnBufferOverflow = true,
    };
    WasapiOut? _out;

    public static IReadOnlyList<MMDevice> Devices() =>
        [.. new MMDeviceEnumerator().EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)];

    public void Start(MMDevice device)
    {
        Stop();
        _buffer.ClearBuffer();
        _out = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);
        _out.Init(_buffer);
        _out.Play();
    }

    public void Stop()
    {
        _out?.Dispose();
        _out = null;
    }

    /// <summary>Called on the mixer thread with each 10 ms block.</summary>
    public void Push(byte[] pcm)
    {
        if (_out is not null) _buffer.AddSamples(pcm, 0, pcm.Length);
    }

    public void Dispose() => Stop();
}
