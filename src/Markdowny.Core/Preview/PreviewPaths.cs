namespace Markdowny.Core.Preview;

/// <summary>
/// Maps between local paths and the preview's https://doc.markdowny/ URLs, and decides which local
/// paths a document may make the app look at.
/// </summary>
public static class PreviewPaths
{
    /// <summary>Serves files referenced by the document: https://doc.markdowny/C:/path/to/image.png.</summary>
    public const string DocumentHost = "doc.markdowny";

    /// <summary>https://doc.markdowny/C:/docs/ for C:\docs; UNC paths become /UNC/server/share/.</summary>
    public static string BaseHrefFor(string? folder)
    {
        if (folder is null) return $"https://{DocumentHost}/";
        var uri = new Uri(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar);
        var absolute = uri.AbsolutePath.TrimStart('/');
        var path = uri.IsUnc ? $"/UNC/{uri.Host}/{absolute}" : $"/{absolute}";
        return $"https://{DocumentHost}{path}";
    }

    /// <summary>Maps a doc.markdowny URL back to a full local or UNC path, or null.</summary>
    public static string? FilePathFor(Uri uri)
    {
        try
        {
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            if (path.StartsWith("/UNC/", StringComparison.OrdinalIgnoreCase))
            {
                path = @"\\" + path[5..].Replace('/', '\\');
            }
            else
            {
                path = path.TrimStart('/');
                if (path.Length < 2 || path[1] != ':') return null;
                path = path.Replace('/', '\\');
            }
            return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a document at <paramref name="documentPath"/> (null if unsaved) may make the app read
    /// or check <paramref name="path"/>. Local drives are allowed. A network (UNC) path is allowed
    /// only on the share the document itself is on: looking up a path on another computer connects
    /// to it and signs in with the user's Windows account. Device paths (\\?\, \\.\) are never allowed.
    /// </summary>
    public static bool IsAllowedPath(string path, string? documentPath)
    {
        if (IsDevicePath(path) || !Path.IsPathFullyQualified(path)) return false;
        if (!IsUnc(path)) return true;
        if (documentPath is null || IsDevicePath(documentPath) || !IsUnc(documentPath)) return false;
        string? root, documentRoot;
        try
        {
            root = Path.GetPathRoot(Path.GetFullPath(path));
            documentRoot = Path.GetPathRoot(Path.GetFullPath(documentPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
        return !string.IsNullOrEmpty(root) && string.Equals(
            Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(documentRoot ?? string.Empty), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsUnc(string path) =>
        path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/';

    private static bool IsDevicePath(string path) =>
        path.Length >= 4 && IsUnc(path) && path[2] is '?' or '.' && path[3] is '\\' or '/';
}
