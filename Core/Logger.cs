using System.IO;
using System.Text;

namespace GlassDock.Core;

/// <summary>
/// Lightweight, crash-safe file logger writing to %AppData%\GlassDock\log.txt.
/// Never throws back into callers.
/// </summary>
public static class Logger
{
    private const long MaxLogBytes = 2 * 1024 * 1024; // 2 MB cap
    private static readonly object SyncRoot = new();

    public static string AppDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GlassDock");

    public static string LogFilePath { get; } = Path.Combine(AppDataDirectory, "log.txt");

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message) => Write("WARN", message, null);

    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder(256);
            sb.Append('[')
              .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
              .Append("] [")
              .Append(level)
              .Append("] ")
              .AppendLine(message);

            if (ex is not null)
            {
                sb.AppendLine(ex.ToString());
            }

            lock (SyncRoot)
            {
                Directory.CreateDirectory(AppDataDirectory);

                if (File.Exists(LogFilePath))
                {
                    var info = new FileInfo(LogFilePath);
                    if (info.Length > MaxLogBytes)
                    {
                        var backupPath = LogFilePath + ".old";
                        File.Move(LogFilePath, backupPath, overwrite: true);
                    }
                }

                File.AppendAllText(LogFilePath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash the dock.
        }
    }
}
