using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using LiveCore.Core;

namespace LiveCore.App;

/// <summary>A small live-editing window of sliders, checkboxes and text fields bound to one settings object.</summary>
sealed class SettingsWindow : Window
{
    readonly StackPanel _rows = new() { Margin = new Thickness(12) };
    readonly object _source;

    SettingsWindow(string title, object source)
    {
        _source = source;
        Title = title;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Content = _rows;
    }

    /// <summary>Shows the window owned by <paramref name="owner"/>.</summary>
    public void ShowFor(Window owner)
    {
        Owner = owner;
        Show();
    }

    public static SettingsWindow ForAudio(string name, AudioFx fx) => new SettingsWindow($"Audio — {name}", fx)
        .Slider("Delay (ms)", nameof(AudioFx.DelayMs), 0, 1000)
        .Check("Noise gate", nameof(AudioFx.GateOn))
        .Slider("Gate threshold (dB)", nameof(AudioFx.GateDb), -80, 0)
        .Slider("EQ low 120 Hz (dB)", nameof(AudioFx.LowDb), -15, 15)
        .Slider("EQ mid 1 kHz (dB)", nameof(AudioFx.MidDb), -15, 15)
        .Slider("EQ high 8 kHz (dB)", nameof(AudioFx.HighDb), -15, 15)
        .Check("Compressor", nameof(AudioFx.CompOn))
        .Slider("Threshold (dB)", nameof(AudioFx.CompThresholdDb), -60, 0)
        .Slider("Ratio", nameof(AudioFx.CompRatio), 1, 20)
        .Slider("Makeup (dB)", nameof(AudioFx.CompMakeupDb), 0, 24)
        .Check("Audio follows video (audible only on Program)", nameof(AudioFx.FollowVideo));

    public static SettingsWindow ForKey(string name, ChromaKey key) => new SettingsWindow($"Chroma key — {name}", key)
        .Text("Key colour (#RRGGBB)", nameof(ChromaKey.Color))
        .Slider("Similarity", nameof(ChromaKey.Similarity), 0, 1)
        .Slider("Smoothness", nameof(ChromaKey.Smoothness), 0, 1)
        .Slider("Spill removal", nameof(ChromaKey.Spill), 0, 1);

    SettingsWindow Slider(string label, string property, double min, double max)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Width = 170, Margin = new Thickness(6, 0, 6, 0) };
        slider.SetBinding(RangeBase.ValueProperty, new Binding(property) { Source = _source, Mode = BindingMode.TwoWay });
        var value = new TextBlock { Width = 50, TextAlignment = TextAlignment.Right };
        value.SetBinding(TextBlock.TextProperty, new Binding(nameof(slider.Value)) { Source = slider, StringFormat = "0.##" });
        return Row(label, slider, value);
    }

    SettingsWindow Text(string label, string property)
    {
        var box = new TextBox { Width = 120, Margin = new Thickness(6, 0, 6, 0) };
        box.SetBinding(TextBox.TextProperty, new Binding(property) { Source = _source, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, ValidatesOnExceptions = true });
        return Row(label, box);
    }

    SettingsWindow Check(string label, string property)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(0, 10, 0, 2), FontWeight = FontWeights.SemiBold, Foreground = SystemColors.ControlTextBrush };
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(property) { Source = _source, Mode = BindingMode.TwoWay });
        _rows.Children.Add(box);
        return this;
    }

    SettingsWindow Row(string label, params UIElement[] controls)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        row.Children.Add(new TextBlock { Text = label, Width = 130, Foreground = SystemColors.ControlTextBrush });
        foreach (var c in controls) row.Children.Add(c);
        _rows.Children.Add(row);
        return this;
    }
}

/// <summary>A multi-line text editor dialog with a help line; returns the text, or null when cancelled.</summary>
static class TextEditor
{
    public static string? Edit(Window owner, string title, string help, string text, Func<string, string?> validate)
    {
        var box = new TextBox { Text = text, AcceptsReturn = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Height = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 6) };
        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        var ok = new Button { Content = "Save", Width = 90, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = title, Owner = owner, Width = 640, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(12), Children = { new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap }, box, error, ok } },
        };
        ok.Click += (_, _) =>
        {
            error.Text = validate(box.Text) ?? "";
            if (error.Text.Length == 0) dialog.DialogResult = true;
        };
        return dialog.ShowDialog() == true ? box.Text : null;
    }
}
