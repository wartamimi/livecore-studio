using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiveCore.Core;

public enum InputKind { Camera, Microphone, File }

public enum LayerKind { Image, Title, Pip }

/// <summary>What an input is, enough to open it again.</summary>
public sealed record InputSpec(InputKind Kind, string Source)
{
    public float Gain { get; init; } = 1;
    public bool Muted { get; init; }
    public AudioFx? Fx { get; init; }
}

/// <summary>What an overlay is. Title: Source = first line, Line2 = second line. Pip: Source = input name.</summary>
public sealed record LayerSpec(LayerKind Kind, string Source, Box Dest, string Line2 = "");

/// <summary>A saved show: inputs and overlays, as a .lcproj JSON file.</summary>
public sealed record Project(List<InputSpec> Inputs, List<LayerSpec> Layers)
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));

    public static Project Load(string path) =>
        JsonSerializer.Deserialize<Project>(File.ReadAllText(path), Options) ?? new([], []);
}
