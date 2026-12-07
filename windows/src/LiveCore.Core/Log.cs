namespace LiveCore.Core;

/// <summary>Plain-text log, one file per day in %LocalAppData%\LiveCore Studio\logs (kept 14 days).</summary>
public static class Log
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveCore Studio", "logs");

    static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, $"livecore-{DateTime.Now:yyyy-MM-dd}.log"), $"{DateTime.Now:HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // logging must never break the show
    }

    public static void Prune()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Folder, "*.log").Where(f => File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14))) File.Delete(f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
