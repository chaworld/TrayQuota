namespace OpenUsage.Core;

public enum LogLevel { Debug, Info, Warn, Error }

/// Minimal file logger at %APPDATA%\OpenUsage\logs\openusage.log. Never log credentials or response bodies.
public static class AppLog
{
    private static readonly object Gate = new();
    public static LogLevel Level { get; set; } = LogLevel.Info;
    public static string? FilePath { get; set; }

    public static void Debug(string m) => Write(LogLevel.Debug, m);
    public static void Info(string m) => Write(LogLevel.Info, m);
    public static void Warn(string m) => Write(LogLevel.Warn, m);
    public static void Error(string m) => Write(LogLevel.Error, m);

    private static void Write(LogLevel level, string message)
    {
        if (level < Level) return;
        var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        System.Diagnostics.Debug.WriteLine(line);
        if (FilePath == null) return;
        try
        {
            lock (Gate)
            {
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 2_000_000) fi.Delete();
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch (IOException) { }
    }
}
