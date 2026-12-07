using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    /// <summary>Stream key, encrypted for the current Windows user (DPAPI) when saved.</summary>
    [JsonIgnore] public string StreamKey { get; set; } = "";
    public string StreamKeyProtected { get => Protect(StreamKey); set => StreamKey = Unprotect(value); }
    public string RecordFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    public string RecordFormat { get; set; } = "mp4";
    /// <summary>Extra stream destinations, one "url key" per line (key optional).</summary>
    public List<string> ExtraDestinations { get; set; } = [];
    public bool IsoRecording { get; set; }
    /// <summary>"en" or "id".</summary>
    public string Language { get; set; } = "en";

    /// <summary>The main destination plus the extra ones.</summary>
    public IEnumerable<(string Url, string Key)> Destinations =>
        new[] { (StreamUrl, StreamKey) }.Concat(ExtraDestinations
            .Select(l => l.Trim().Split(' ', 2, StringSplitOptions.TrimEntries))
            .Where(p => p[0].Length > 0)
            .Select(p => (p[0], p.Length > 1 ? p[1] : "")));

    public OutputFormat Format => new(Width, Height, Fps);
    public EncoderSettings Encoder => new(Codec, VideoKbps);

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveCore Studio", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    static string Protect(string s) => s.Length == 0 || !OperatingSystem.IsWindows() ? s :
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));

    static string Unprotect(string s)
    {
        if (s.Length == 0 || !OperatingSystem.IsWindows()) return s;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
