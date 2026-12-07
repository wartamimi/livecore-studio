using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiveCore.App;

/// <summary>Finds a newer Windows installer among the project's GitHub releases and runs it.</summary>
static partial class Updater
{
    const string Releases = "https://api.github.com/repos/wartamimi/livecore-studio/releases?per_page=50";

    public static Version Current { get; } = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>The newest installer that is newer than this app, or null.</summary>
    public static async Task<(Version Version, string Url)?> FindNewerAsync()
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LiveCoreStudio-Updater");
        using var doc = JsonDocument.Parse(await http.GetStringAsync(Releases));
        (Version Version, string Url)? best = null;
        foreach (var asset in doc.RootElement.EnumerateArray().SelectMany(r => r.GetProperty("assets").EnumerateArray()))
        {
            var m = Installer().Match(asset.GetProperty("name").GetString() ?? "");
            if (!m.Success || !Version.TryParse(m.Groups[1].Value, out var v)) continue;
            if (v > (best?.Version ?? Current)) best = (v, asset.GetProperty("browser_download_url").GetString()!);
        }
        return best;
    }

    /// <summary>Downloads the installer, starts it, and closes LiveCore so it can be replaced.</summary>
    public static async Task InstallAsync(string url)
    {
        using var http = new HttpClient();
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetFileName(new Uri(url).LocalPath));
        await System.IO.File.WriteAllBytesAsync(path, await http.GetByteArrayAsync(url));
        Process.Start(new ProcessStartInfo(path, "/SILENT /CLOSEAPPLICATIONS") { UseShellExecute = true });
        System.Windows.Application.Current.Shutdown();
    }

    [GeneratedRegex(@"^LiveCoreStudio-(\d+\.\d+\.\d+)-Setup\.exe$")]
    private static partial Regex Installer();
}
