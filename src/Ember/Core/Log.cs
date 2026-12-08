using System.IO;
using System.Text;

namespace Ember.Core;

/// <summary>
/// Minimal file log in %LOCALAPPDATA%\Ember\Logs\ember-yyyyMMdd.log, one file per day, 7 days kept.
/// Thread-safe; failures to write are swallowed (logging must never crash the browser).
/// Never log URLs, page content or credentials: logs are for diagnosing Ember, not the user's browsing.
/// </summary>
public static class Log
{
    private const int KeepDays = 7;
    private static readonly object Gate = new();
    private static bool _pruned;

    public static string CurrentFile => Path.Combine(Paths.Logs, $"ember-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        var line = new StringBuilder()
            .Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ')
            .Append(level).Append(" [").Append(Environment.CurrentManagedThreadId).Append("] ")
            .Append(message);
        if (ex != null) line.AppendLine().Append(ex);
        line.AppendLine();
        try
        {
            lock (Gate)
            {
                if (!_pruned) Prune();
                File.AppendAllText(CurrentFile, line.ToString());
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Disk full / locked / read-only: drop the line rather than fail.
        }
    }

    private static void Prune()
    {
        _pruned = true;
        var cutoff = DateTime.Now.Date.AddDays(-KeepDays);
        foreach (var file in new DirectoryInfo(Paths.Logs).GetFiles("ember-*.log"))
            if (file.LastWriteTime < cutoff) file.Delete();
    }
}
