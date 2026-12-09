namespace Markdowny.Core.Preview;

/// <summary>What following a link does.</summary>
public enum LinkActionKind
{
    /// <summary>Nothing: the link is empty, malformed, or points at this document without a heading.</summary>
    None,

    /// <summary>Scroll to the heading <see cref="LinkAction.Target"/> in this document.</summary>
    Heading,

    /// <summary>Open <see cref="LinkAction.Uri"/> in the browser (which decides which schemes it opens).</summary>
    Web,

    /// <summary>Open the local file <see cref="LinkAction.Target"/>: Markdown in a tab, anything else in File Explorer.</summary>
    File,

    /// <summary>The local file <see cref="LinkAction.Target"/> is somewhere a link may not reach (see <see cref="PreviewPaths.IsAllowedPath"/>).</summary>
    BlockedFile,
}

/// <summary>What following a link does, and to what.</summary>
public readonly record struct LinkAction(LinkActionKind Kind, string? Target = null, Uri? Uri = null)
{
    public static LinkAction None => default;

    /// <summary>
    /// A link target from the editor (Ctrl+click), as written in the Markdown. "#id" scrolls to a
    /// heading; absolute non-file URLs open in the browser; anything else is a file, relative to the
    /// document's folder, and only when the document has been saved.
    /// </summary>
    public static LinkAction ForEditor(string target, string? documentPath)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.StartsWith('#')) return new(LinkActionKind.Heading, Uri.UnescapeDataString(target[1..]));
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile) return new(LinkActionKind.Web, Uri: uri);
        return LocalPathFor(target, uri, documentPath) is { } path ? ToFile(path, documentPath) : None;
    }

    /// <summary>
    /// A link clicked in the preview, already resolved by the page against its base URL. Links to
    /// <see cref="PreviewPaths.DocumentHost"/> are files (or this document); anything else opens in the browser.
    /// </summary>
    public static LinkAction ForPreview(string link, string? documentPath)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return None;
        if (!uri.Host.Equals(PreviewPaths.DocumentHost, StringComparison.OrdinalIgnoreCase)) return new(LinkActionKind.Web, Uri: uri);

        var fragment = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : null;
        var path = PreviewPaths.FilePathFor(uri);
        var target = path is null ? null : Path.TrimEndingDirectorySeparator(path);
        var folder = documentPath is null ? null : Path.GetDirectoryName(documentPath);
        var samePage = target is null
            ? uri.AbsolutePath == "/"
            : string.Equals(target, documentPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(target, folder, StringComparison.OrdinalIgnoreCase);
        if (samePage) return fragment is null ? None : new(LinkActionKind.Heading, fragment);
        return path is null ? None : ToFile(path, documentPath);
    }

    private static LinkAction ToFile(string path, string? documentPath) =>
        new(PreviewPaths.IsAllowedPath(path, documentPath) ? LinkActionKind.File : LinkActionKind.BlockedFile, path);

    /// <summary>
    /// A file link as a full path: relative links resolve against the document's folder (and need a
    /// saved document). Whether it may be followed is checked separately.
    /// </summary>
    private static string? LocalPathFor(string target, Uri? absolute, string? documentPath)
    {
        try
        {
            if (absolute is { IsFile: true }) return absolute.LocalPath;
            var relative = Uri.UnescapeDataString(target.Split('#', '?')[0]).Replace('/', Path.DirectorySeparatorChar);
            if (relative.Length == 0 || documentPath is null) return null;
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(documentPath)!, relative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
