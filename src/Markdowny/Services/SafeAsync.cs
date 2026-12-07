namespace Markdowny.Services;

/// <summary>
/// Runs the work of an event handler that awaits something. An exception that escapes an
/// <c>async void</c> handler ends the app, so every such handler goes through <see cref="Run"/>:
/// a failure is written to the error log and reported (see <see cref="Failed"/>) instead.
/// </summary>
public static class SafeAsync
{
    private static int s_failures;

    /// <summary>Failures caught since the app started (used by the self-test).</summary>
    internal static int FailureCount => Volatile.Read(ref s_failures);

    /// <summary>A handler failed; raised on the thread the handler ran on, unless it asked only to log.</summary>
    public static event EventHandler<Exception>? Failed;

    /// <summary>
    /// Starts <paramref name="work"/> at once: it runs up to its first await before this returns, so
    /// it can still set an event's arguments (cancel a close, take a deferral). Never throws.
    /// </summary>
    /// <param name="logOnly">Write a failure to the log without raising <see cref="Failed"/>.</param>
    public static async void Run(Func<Task> work, bool logOnly = false)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref s_failures);
            ErrorLog.Write(ex);
            if (logOnly) return;
            try
            {
                Failed?.Invoke(null, ex);
            }
            catch (Exception reportFailure)
            {
                ErrorLog.Write(reportFailure);
            }
        }
    }
}
