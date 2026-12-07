namespace Markdowny.Services;

/// <summary>Writes errors to %LOCALAPPDATA%\markdowny\crash.log, so a failure can be looked into later.</summary>
public static class ErrorLog
{
    /// <summary>The log file; the self-test writes its own elsewhere.</summary>
    public static string FilePath { get; set; } = Path.Combine(App.DataDirectory, "crash.log");

    /// <summary>Appends an exception to the log. Never throws: it runs while handling another failure.</summary>
    public static void Write(Exception exception) => Write(exception.ToString());

    /// <summary>Appends a line about a failure to the log. Never throws.</summary>
    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, $"{DateTime.Now:O} {message}\r\n\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Nothing more we can do.
        }
    }
}
