using System.Security.Cryptography;

namespace Markdowny.Core.Documents;

/// <summary>What to do after looking at an open document's file on disk.</summary>
public enum DiskResponse
{
    /// <summary>Nothing: the file is as it was last loaded or saved, or can't be looked at now.</summary>
    None,

    /// <summary>The file was deleted or moved: say so, and keep the text.</summary>
    ShowDeleted,

    /// <summary>Another program changed the file while the user has unsaved edits: ask which version to keep.</summary>
    ShowChanged,

    /// <summary>Another program changed the file and there are no unsaved edits: load it again.</summary>
    Reload,

    /// <summary>The file is busy (another program is still writing it): look again shortly.</summary>
    CheckAgain,
}

/// <summary>
/// The rules for noticing that another program changed or deleted an open document's file. The
/// file's SHA-256 is compared with the one from the last load or save, so a change that leaves the
/// bytes as they were (a "touch", or the same text saved again) isn't one.
/// </summary>
public static class DiskCheck
{
    /// <summary>The SHA-256 of <paramref name="bytes"/>.</summary>
    public static byte[] Hash(ReadOnlySpan<byte> bytes) => SHA256.HashData(bytes);

    /// <summary>
    /// The SHA-256 of the file's contents, or null if it doesn't exist. Reads off the calling
    /// thread, and hashes as it reads, so a large file isn't held in memory as one array.
    /// </summary>
    public static Task<byte[]?> HashFileAsync(string path) =>
        Task.Run(() =>
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
            return (byte[]?)SHA256.HashData(stream);
        });

    /// <summary>
    /// Whether an automatic save may write the file: what is on disk is what was last loaded or
    /// saved. A file that doesn't exist counts, since saving creates it again, and so does a
    /// document with no known hash.
    /// </summary>
    public static bool MatchesSaved(byte[]? onDisk, byte[]? saved) =>
        onDisk is null || saved is null || onDisk.AsSpan().SequenceEqual(saved);

    /// <summary>
    /// After the file changed on disk (and things have settled for a moment, so a program that saves
    /// by deleting and writing the file again isn't taken for a deletion).
    /// </summary>
    /// <param name="exists">Whether the file exists now.</param>
    /// <param name="onDisk">The hash of the file now; null if it couldn't be read.</param>
    /// <param name="saved">The hash from the last load or save.</param>
    /// <param name="pending">The hash of a save that is being written, whose change on disk is our own.</param>
    /// <param name="isDirty">Whether the editor has unsaved edits.</param>
    public static DiskResponse AfterChange(bool exists, byte[]? onDisk, byte[]? saved, byte[]? pending, bool isDirty)
    {
        if (!exists) return DiskResponse.ShowDeleted;
        if (onDisk is null) return DiskResponse.None;
        if (saved is not null && onDisk.AsSpan().SequenceEqual(saved)) return DiskResponse.None;
        if (pending is not null && onDisk.AsSpan().SequenceEqual(pending)) return DiskResponse.None;
        return isDirty ? DiskResponse.ShowChanged : DiskResponse.Reload;
    }

    /// <summary>
    /// After an automatic reload (see <see cref="DiskResponse.Reload"/>) failed with
    /// <paramref name="error"/>. Text that can't be decoded won't decode next time either, so the
    /// user is told why the editor still has the old text; a file another program has open is tried
    /// again; a file that is gone or can't be read leaves the editor as it is.
    /// </summary>
    public static DiskResponse AfterReloadFailed(Exception? error) => error switch
    {
        null => DiskResponse.None,
        UndecodableTextException => DiskResponse.ShowChanged,
        FileNotFoundException or DirectoryNotFoundException => DiskResponse.None,
        IOException => DiskResponse.CheckAgain,
        _ => DiskResponse.None,
    };

    /// <summary>
    /// After the user asked to reload and it failed with <paramref name="error"/>: a file that is
    /// gone is reported as deleted; any other failure is reported with its reason.
    /// </summary>
    public static DiskResponse AfterReloadClicked(Exception? error) => error switch
    {
        null => DiskResponse.None,
        FileNotFoundException or DirectoryNotFoundException => DiskResponse.ShowDeleted,
        _ => DiskResponse.ShowChanged,
    };
}
