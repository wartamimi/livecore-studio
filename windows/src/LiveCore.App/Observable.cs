using System.ComponentModel;
using System.Runtime.CompilerServices;
using LiveCore.Core;

namespace LiveCore.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

/// <summary>One input tile: a camera or media file with its video and/or audio.</summary>
public sealed class InputItem(string name, VideoSource? video, AudioSource? audio) : Observable
{
    public string Name { get; } = name;
    public VideoSource? Video { get; } = video;
    public AudioSource? Audio { get; } = audio;
    public string Tally { get; private set; } = "Transparent";
    public string? Error => Video?.Error ?? Audio?.Error;

    public void Refresh(Switcher switcher)
    {
        var tally = Video is null ? "Transparent" : switcher.Program == Video ? "#D93A3A" : switcher.Preview == Video ? "#2FA84F" : "Transparent";
        if (tally != Tally) { Tally = tally; Changed(nameof(Tally)); }
        Changed(nameof(Error));
    }
}

/// <summary>Fader strip view model: dB fader, mute and a peak meter (−60..0 dBFS).</summary>
public sealed class ChannelStrip(IAudioChannel channel) : Observable
{
    public IAudioChannel Channel { get; } = channel;
    public string Name => Channel.Name;

    public double GainDb
    {
        get => 20 * Math.Log10(Math.Max(Channel.Gain, 1e-3));
        set { Channel.Gain = value <= -59.5 ? 0 : (float)Math.Pow(10, value / 20); Changed(); }
    }

    public bool Muted { get => Channel.Muted; set { Channel.Muted = value; Changed(); } }

    public double Meter => Math.Clamp((20 * Math.Log10(Math.Max(Channel.Level, 1e-6)) + 60) / 60, 0, 1);

    public void Refresh() => Changed(nameof(Meter));
}
