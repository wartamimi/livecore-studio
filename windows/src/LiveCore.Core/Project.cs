using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiveCore.Core;

/// <summary>Stream: a URL (SRT, RTMP, RTSP, HLS…). Color: #RRGGBB or "bars". Playlist: file paths joined by |. Ndi: source name.</summary>
public enum InputKind { Camera, Microphone, File, Stream, Color, Playlist, Ndi }

/// <summary>Browser: Source = URL of a page drawn over Program (transparent background).</summary>
public enum LayerKind { Image, Title, Pip, Browser }

/// <summary>What an input is, enough to open it again.</summary>
public sealed record InputSpec(InputKind Kind, string Source)
{
    public float Gain { get; init; } = 1;
    public bool Muted { get; init; }
    public AudioFx? Fx { get; init; }
}

/// <summary>What an overlay is. Title: Source = first line, Line2 = second line. Pip: Source = input name.</summary>
public sealed record LayerSpec(LayerKind Kind, string Source, Box Dest, string Line2 = "")
{
    /// <summary>Shown on Program when the project was saved.</summary>
    public bool Visible { get; init; }
    /// <summary>Pip only: chroma key the input before drawing it.</summary>
    public ChromaKey? Key { get; init; }
}

/// <summary>A named list of show commands with an optional hotkey (e.g. Ctrl+1). See <see cref="Macro"/>.</summary>
public sealed record MacroSpec(string Name, string Hotkey, string Script);

/// <summary>A saved show: inputs and overlays, as a .lcproj JSON file.</summary>
public sealed record Project(List<InputSpec> Inputs, List<LayerSpec> Layers)
{
    public List<MacroSpec> Macros { get; init; } = [];

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));

    public static Project Load(string path) =>
        JsonSerializer.Deserialize<Project>(File.ReadAllText(path), Options) ?? new([], []);
}
