using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LiveCore.Core;

public sealed record Device(string Name, bool IsVideo);

/// <summary>Finds and starts the bundled ffmpeg.exe (falls back to ffmpeg on PATH).</summary>
public static partial class Ffmpeg
{
    public static string ExePath { get; } = Locate();

    /// <summary>Raised for every ffmpeg process started (the app ties them to its lifetime).</summary>
    public static event Action<Process>? Started;

    static string Locate()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
        return File.Exists(bundled) ? bundled : "ffmpeg";
    }

    /// <summary>Starts ffmpeg with redirected pipes. stderr is drained into <paramref name="onError"/> so ffmpeg never blocks on it.</summary>
    public static Process Start(string args, Action<string>? onError = null, bool stdin = false)
    {
        var p = Process.Start(new ProcessStartInfo(ExePath, "-hide_banner -y " + (stdin ? "" : "-nostdin ") + args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = stdin,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) onError?.Invoke(e.Data); };
        p.BeginErrorReadLine();
        Started?.Invoke(p);
        return p;
    }

    /// <summary>Lists DirectShow cameras and microphones.</summary>
    public static async Task<IReadOnlyList<Device>> ListDevicesAsync()
    {
        var log = new System.Text.StringBuilder();
        using var p = Start("-list_devices true -f dshow -i dummy", line => { lock (log) log.AppendLine(line); });
        await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        lock (log) return ParseDevices(log.ToString());
    }

    public static IReadOnlyList<Device> ParseDevices(string log) =>
        DeviceLine().Matches(log).Select(m => new Device(m.Groups[1].Value, m.Groups[2].Value == "video")).ToList();

    [GeneratedRegex("\"([^\"]+)\" \\((video|audio)\\)")]
    private static partial Regex DeviceLine();

    /// <summary>True when the input (ffmpeg input arguments) has an audio stream. Waits at most 6 s.</summary>
    public static bool HasAudio(string input)
    {
        var log = new System.Text.StringBuilder();
        using var p = Start("-hide_banner " + input, line => { lock (log) log.AppendLine(line); });
        if (!p.WaitForExit(6000)) p.Kill();
        p.WaitForExit(1000);
        lock (log) return AudioStream().IsMatch(log.ToString());
    }

    [GeneratedRegex(@"Stream #\d+:\d+.*: Audio:")]
    private static partial Regex AudioStream();

    /// <summary>Quotes a value for an ffmpeg command line.</summary>
    public static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
}
