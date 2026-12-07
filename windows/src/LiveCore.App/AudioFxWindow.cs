using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using LiveCore.Core;

namespace LiveCore.App;

/// <summary>Delay, gate, 3-band EQ, compressor and audio-follow-video for one input.</summary>
sealed class AudioFxWindow : Window
{
    readonly StackPanel _rows = new() { Margin = new Thickness(12) };
    readonly AudioFx _fx;

    public AudioFxWindow(string name, AudioFx fx)
    {
        _fx = fx;
        Title = $"Audio — {name}";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Content = _rows;
        Slider("Delay (ms)", nameof(AudioFx.DelayMs), 0, 1000);
        Check("Noise gate", nameof(AudioFx.GateOn));
        Slider("Gate threshold (dB)", nameof(AudioFx.GateDb), -80, 0);
        Slider("EQ low 120 Hz (dB)", nameof(AudioFx.LowDb), -15, 15);
        Slider("EQ mid 1 kHz (dB)", nameof(AudioFx.MidDb), -15, 15);
        Slider("EQ high 8 kHz (dB)", nameof(AudioFx.HighDb), -15, 15);
        Check("Compressor", nameof(AudioFx.CompOn));
        Slider("Threshold (dB)", nameof(AudioFx.CompThresholdDb), -60, 0);
        Slider("Ratio", nameof(AudioFx.CompRatio), 1, 20);
        Slider("Makeup (dB)", nameof(AudioFx.CompMakeupDb), 0, 24);
        Check("Audio follows video (audible only on Program)", nameof(AudioFx.FollowVideo));
    }

    void Slider(string label, string property, double min, double max)
    {
        var value = new TextBlock { Width = 50, TextAlignment = TextAlignment.Right, Foreground = SystemColors.ControlTextBrush };
        var slider = new System.Windows.Controls.Slider { Minimum = min, Maximum = max, Width = 170, Margin = new Thickness(6, 0, 6, 0) };
        slider.SetBinding(RangeBase.ValueProperty, new Binding(property) { Source = _fx, Mode = BindingMode.TwoWay });
        value.SetBinding(TextBlock.TextProperty, new Binding(nameof(slider.Value)) { Source = slider, StringFormat = "0.#" });
        _rows.Children.Add(new DockPanel
        {
            Margin = new Thickness(0, 3, 0, 3),
            Children = { new TextBlock { Text = label, Width = 120, Foreground = SystemColors.ControlTextBrush }, slider, value },
        });
    }

    void Check(string label, string property)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(0, 10, 0, 2), FontWeight = FontWeights.SemiBold, Foreground = SystemColors.ControlTextBrush };
        box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(property) { Source = _fx, Mode = BindingMode.TwoWay });
        _rows.Children.Add(box);
    }
}
