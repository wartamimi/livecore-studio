using System.Text.Json;

namespace LiveCore.Core;

/// <summary>User settings, stored as JSON in %AppData%\LiveCore Studio\settings.json.</summary>
public sealed class AppSettings
{
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public int Fps { get; set; } = 30;
    public string Codec { get; set; } = "libx264";
    public int VideoKbps { get; set; } = 4500;
    public string StreamUrl { get; set; } = "rtmp://a.rtmp.youtube.com/live2";
    public string StreamKey { get; set; } = "";
    public string RecordFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    public string RecordFormat { get; set; } = "mp4";

    public OutputFormat Format => new(Width, Height, Fps);
    public EncoderSettings Encoder => new(Codec, VideoKbps);

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveCore Studio", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
