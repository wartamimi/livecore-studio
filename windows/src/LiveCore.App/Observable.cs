using System.ComponentModel;
using System.Runtime.CompilerServices;
using LiveCore.Core;

namespace LiveCore.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

/// <summary>One input tile with its number (shortcut key) and tally.</summary>
public sealed class InputItem(Input input, int number) : Observable
{
    public Input Input { get; } = input;
    public string Title => $"{number}  {Input.Name}";
    public string Tally { get; private set; } = "Transparent";
    public string? Error => Input.Video?.Error ?? Input.Audio?.Error;

    public void Refresh(Switcher switcher)
    {
        var v = Input.Video;
        var tally = v is null ? "Transparent" : switcher.Program == v ? "#D93A3A" : switcher.Preview == v ? "#2FA84F" : "Transparent";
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

    /// <summary>Master: momentary / short-term loudness. Inputs: nothing.</summary>
    public string Loudness => Channel is AudioMixer m ? $"M {Lufs(m.MomentaryLufs)}  S {Lufs(m.ShortTermLufs)}" : "";

    public AudioSource? Source => Channel as AudioSource;

    static string Lufs(double v) => double.IsFinite(v) && v > -70 ? v.ToString("0.0") : "–";

    public void Refresh()
    {
        Changed(nameof(Meter));
        if (Channel is AudioMixer) Changed(nameof(Loudness));
    }
}
