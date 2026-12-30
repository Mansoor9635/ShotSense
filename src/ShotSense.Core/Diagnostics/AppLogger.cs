using System.Text;

namespace ShotSense.Core.Diagnostics;

/// <summary>
/// Lightweight, zero-dependency rolling local diagnostic log stored under %LocalAppData%\ShotSense\Logs.
/// Never transmits data off-device; silently drops writes if storage is unavailable.
/// </summary>
public static class AppLogger
{
    private const long DefaultMaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string DefaultLogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ShotSense",
        "Logs");

    public static string DefaultLogPath => Path.Combine(DefaultLogDirectory, "shotsense.log");

    public static void Info(string category, string message) => Write("INFO", category, message, null, DefaultLogPath, DefaultMaxBytes);
    public static void Warn(string category, string message) => Write("WARN", category, message, null, DefaultLogPath, DefaultMaxBytes);
    public static void Error(string category, string message, Exception? ex = null) => Write("ERROR", category, message, ex, DefaultLogPath, DefaultMaxBytes);

    public static void Write(string level, string category, string message, Exception? ex, string logPath, long maxBytes = DefaultMaxBytes)
    {
        try
        {
            lock (Gate)
            {
                string? dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                if (File.Exists(logPath) && new FileInfo(logPath).Length >= maxBytes)
                {
                    string rotated = logPath + ".1";
                    if (File.Exists(rotated)) File.Delete(rotated);
                    File.Move(logPath, rotated);
                }

                var sb = new StringBuilder();
                sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"));
                sb.Append(" [").Append(level).Append("] [").Append(category).Append("] ").Append(message);
                if (ex is not null)
                    sb.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);
                sb.AppendLine();

                File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash capture or UI workflows.
        }
    }
}
