namespace Markdowny.Core.Documents;

/// <summary>
/// Saves a file so that a crash, power loss, or full disk leaves either the old contents or the new
/// ones, never a truncated file. The bytes go to a temporary file in the same folder, which then
/// replaces the original; <see cref="File.Replace(string, string, string?, bool)"/> keeps the original's
/// attributes and permissions. Where that isn't possible (a symbolic link, a folder that doesn't allow
/// new files, or a file another program holds open), it writes in place as editors usually do.
/// </summary>
public static class SafeFileWriter
{
    public static async Task WriteAsync(string path, byte[] bytes, CancellationToken cancellationToken = default)
    {
        path = Path.GetFullPath(path);
        var existing = new FileInfo(path);
        // Replacing a symbolic link would replace the link itself with a plain file.
        if (existing.Exists && existing.LinkTarget is not null)
        {
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return;
        }

        var temp = Path.Combine(Path.GetDirectoryName(path)!, $"~{Path.GetFileName(path)}.{Guid.NewGuid().ToString("N")[..8]}.tmp");
        try
        {
            await using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
            await stream.WriteAsync(bytes, cancellationToken);
            stream.Flush(flushToDisk: true);
        }
        catch (UnauthorizedAccessException)
        {
            // The folder doesn't allow new files, but the file itself may be writable.
            TryDelete(temp);
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            return;
        }
        catch
        {
            // For example a full disk: the original is untouched, so report the error.
            TryDelete(temp);
            throw;
        }

        try
        {
            if (existing.Exists)
            {
                File.Replace(temp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Some programs and file systems prevent a replace; the new contents are safely on disk, so
            // fall back to writing in place. Keep the temporary file only if the original is gone and
            // that write failed too, so the new contents survive somewhere.
            try
            {
                await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            }
            finally
            {
                if (File.Exists(path)) TryDelete(temp);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind in the folder; harmless.
        }
    }
}
