using System.Text;

namespace ThixCleaner.Core.Infrastructure;

/// <summary>
/// A small daily log file in the data folder. Never write passwords or tokens into it: the log is
/// what a user sends along with a problem.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO ", message);

    public static void Warning(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception}");

    /// <summary>
    /// How a line is appended to the daily file (path, text). The elevated helper of macOS appends through the machine's checked descriptors
    /// instead (it runs as root in the data folder of the user: never through a link, never into a file with another name).
    /// </summary>
    internal static Action<string, string> Append { get; set; } = AppendToFile;

    private static void AppendToFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.AppendAllText(path, text, Encoding.UTF8);
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(AppPaths.LogDirectory, $"thixcleaner-{DateTime.Now:yyyyMMdd}.log");
                Append(path, $"{DateTime.Now:HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
            // logging must never break the application
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
