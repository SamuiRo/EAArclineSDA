using System.Text;

namespace Arcline.SDA.Desktop.Services;

/// <summary>
/// Appends unexpected errors to a daily log next to the vault's parent folder:
/// %APPDATA%\ArclineSDA\logs on Windows, ~/.config/ArclineSDA/logs on Linux.
/// Only exception types, messages and stack traces are written; never secrets or tokens.
/// </summary>
public static class CrashLog
{
    private static readonly Lock Sync = new();

    public static string Directory => SteamGuard.Platform.AppPaths.Logs;

    public static string CurrentFile => Path.Combine(Directory, $"arcline-{DateTime.Now:yyyy-MM-dd}.log");

    /// <summary>One line of diagnostics (Steam status codes, which step was reached). Never secrets.</summary>
    public static void Info(string message)
    {
        try
        {
            lock (Sync)
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.AppendAllText(CurrentFile, $"{DateTimeOffset.Now:O} [info] {message}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Write(string source, Exception ex)
    {
        try
        {
            lock (Sync)
            {
                System.IO.Directory.CreateDirectory(Directory);
                var sb = new StringBuilder()
                    .Append(DateTimeOffset.Now.ToString("O")).Append(" [").Append(source).Append("] ")
                    .Append(typeof(CrashLog).Assembly.GetName().Version).AppendLine()
                    .AppendLine(ex.ToString())
                    .AppendLine();
                File.AppendAllText(CurrentFile, sb.ToString());
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
