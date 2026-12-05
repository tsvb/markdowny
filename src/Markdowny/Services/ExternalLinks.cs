using Windows.System;

namespace Markdowny.Services;

/// <summary>
/// Opens web and mail links in the user's default apps. Other schemes are ignored, so a document
/// can't start a protocol handler. The self-test counts requests instead of opening anything.
/// </summary>
internal static class ExternalLinks
{
    private static int s_requests;

    /// <summary>Set by the self-test: count requests but never open a browser.</summary>
    public static bool Suppress { get; set; }

    /// <summary>How many links were asked to open (used by the self-test).</summary>
    public static int RequestCount => Volatile.Read(ref s_requests);

    public static void Open(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https" or "mailto")) return;
        Interlocked.Increment(ref s_requests);
        if (!Suppress) _ = Launcher.LaunchUriAsync(uri);
    }
}
