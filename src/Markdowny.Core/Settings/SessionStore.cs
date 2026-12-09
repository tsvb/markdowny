using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Markdowny.Core.Documents;

namespace Markdowny.Core.Settings;

/// <summary>
/// A tab that was open when markdowny last closed (or when the session was last saved, if it
/// didn't close normally). A tab with a file has <see cref="Path"/>; an Untitled tab has
/// <see cref="UntitledName"/> instead. <see cref="Copy"/> names the copy of the file's saved text,
/// <see cref="Unsaved"/> the tab's text with changes that weren't saved, if any.
/// </summary>
public sealed record SessionFile(string? Path, string? Copy)
{
    /// <summary>The Untitled tab's name ("Untitled 2"); null for a tab with a file.</summary>
    public string? UntitledName { get; init; }

    /// <summary>The name of the tab's unsaved text in the session folder; null if it had no unsaved changes.</summary>
    public string? Unsaved { get; init; }

    /// <summary>
    /// The SHA-256 (hex) of the file as markdowny last loaded or saved it, so a file changed by another
    /// program while markdowny was closed can be told apart from the one the unsaved changes were made to.
    /// </summary>
    public string? SavedHash { get; init; }

    /// <summary>The line endings the unsaved text is saved with.</summary>
    public LineEndingKind LineEnding { get; init; } = LineEndingKind.LF;
}

/// <summary>The tabs open when markdowny last closed, in order, and the index of the selected one (-1 for none).</summary>
public sealed record Session(IReadOnlyList<SessionFile> Files, int Selected)
{
    public static Session Empty { get; } = new([], -1);
}

/// <summary>A tab to remember (see <see cref="SessionStore.Save"/>). Either <see cref="Path"/> or <see cref="UntitledName"/> is set.</summary>
public sealed record SessionEntry(string? Path, byte[]? Copy)
{
    public string? UntitledName { get; init; }
    /// <summary>The tab's text, if it has changes that weren't saved.</summary>
    public string? Unsaved { get; init; }
    public byte[]? SavedHash { get; init; }
    public LineEndingKind LineEnding { get; init; } = LineEndingKind.LF;
}

/// <summary>
/// Remembers the tabs open when markdowny closed, so they open again at the next start, with any
/// changes that weren't saved and any Untitled tabs (hot exit). It is also saved every few seconds
/// while markdowny runs, so the same comes back after a crash or a power cut.
/// session.json lists the tabs; the session folder keeps a copy of each file's saved text (offered
/// if the file can't be found at the next start) and each tab's unsaved text. Those files are named
/// after their contents, so saving again only writes what changed. Nothing here throws: failing to
/// read or write the session must never stop markdowny starting or closing.
/// </summary>
public sealed class SessionStore(string directory)
{
    private string IndexPath => System.IO.Path.Combine(directory, "session.json");
    private string CopiesDirectory => System.IO.Path.Combine(directory, "session");

    /// <summary>The last session; empty if there is none or it can't be read.</summary>
    public Session Load()
    {
        try
        {
            if (!File.Exists(IndexPath)) return Session.Empty;
            using var stream = File.OpenRead(IndexPath);
            var stored = JsonSerializer.Deserialize(stream, SessionJsonContext.Default.StoredSession);
            if (stored?.Files is null) return Session.Empty;
            var files = new List<SessionFile>();
            foreach (var f in stored.Files)
            {
                if (f is null) continue;
                var unsaved = IsCopyName(f.Unsaved) ? f.Unsaved : null;
                var isFile = IsFilePath(f.Path);
                // An Untitled tab is only worth remembering for its text.
                var isUntitled = !isFile && unsaved is not null && !string.IsNullOrWhiteSpace(f.UntitledName);
                if (!isFile && !isUntitled) continue;
                files.Add(new SessionFile(isFile ? f.Path : null, isFile && IsCopyName(f.Copy) ? f.Copy : null)
                {
                    UntitledName = isUntitled ? f.UntitledName!.Trim() : null,
                    Unsaved = unsaved,
                    SavedHash = isFile && IsHash(f.SavedHash) ? f.SavedHash : null,
                    LineEnding = f.LineEnding == "CRLF" ? LineEndingKind.CRLF : LineEndingKind.LF,
                });
            }
            return new Session(files, stored.Selected >= 0 && stored.Selected < files.Count ? stored.Selected : -1);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Session.Empty;
        }
    }

    /// <summary>The saved copy of a file's text; null if none was kept or it can't be read.</summary>
    public byte[]? ReadCopy(SessionFile file) => file.Copy is null ? null : ReadBytes(file.Copy);

    /// <summary>The tab's unsaved text; null if it had none or it can't be read.</summary>
    public string? ReadUnsaved(SessionFile file)
    {
        if (file.Unsaved is null || ReadBytes(file.Unsaved) is not { } bytes) return null;
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null; // Damaged: not what markdowny wrote.
        }
    }

    private byte[]? ReadBytes(string name)
    {
        try
        {
            return File.ReadAllBytes(System.IO.Path.Combine(CopiesDirectory, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Forgets the session and deletes every copy (reopening files was turned off).</summary>
    public void Clear()
    {
        TryDelete(IndexPath);
        try
        {
            if (Directory.Exists(CopiesDirectory)) Directory.Delete(CopiesDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Copies nothing names any more; the next save removes them.
        }
    }

    /// <summary>
    /// Replaces the session with these tabs. Copies and unsaved text are written before the list that
    /// names them, and files no longer named are deleted after it, so a failure (or a crash) part way
    /// leaves the last session as it was. A file whose contents are already stored isn't written
    /// again. Returns false if the session couldn't be saved.
    /// </summary>
    public bool Save(IReadOnlyList<SessionEntry> files, int selected)
    {
        try
        {
            Directory.CreateDirectory(CopiesDirectory);
            var stored = new StoredSession { Selected = selected, Files = [] };
            foreach (var entry in files)
            {
                stored.Files.Add(new StoredFile
                {
                    Path = entry.Path,
                    UntitledName = entry.Path is null ? entry.UntitledName : null,
                    Copy = entry.Copy is null ? null : Store(entry.Copy, ".copy"),
                    Unsaved = entry.Unsaved is null ? null : Store(Encoding.UTF8.GetBytes(entry.Unsaved), ".unsaved"),
                    SavedHash = entry.SavedHash is null ? null : Convert.ToHexString(entry.SavedHash),
                    LineEnding = entry.Unsaved is null ? null : entry.LineEnding == LineEndingKind.CRLF ? "CRLF" : "LF",
                });
            }

            var temp = IndexPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(stored, SessionJsonContext.Default.StoredSession));
            File.Move(temp, IndexPath, overwrite: true);

            var kept = stored.Files.SelectMany(f => new[] { f.Copy, f.Unsaved }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in Directory.EnumerateFiles(CopiesDirectory))
            {
                if (!kept.Contains(System.IO.Path.GetFileName(old))) TryDelete(old);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Stores bytes in the session folder under a name made from their hash, and returns the name.
    /// Written to a temporary file first, so a crash never leaves a partial file under that name.
    /// </summary>
    private string Store(byte[] bytes, string extension)
    {
        var name = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + extension;
        var path = System.IO.Path.Combine(CopiesDirectory, name);
        if (File.Exists(path)) return name;
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
        return name;
    }

    /// <summary>A full path that can be opened, as markdowny writes them (a hand-edited file may hold anything).</summary>
    private static bool IsFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathFullyQualified(path)) return false;
        try
        {
            System.IO.Path.GetFullPath(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>A copy's name is a plain file name in the session folder, never a path out of it.</summary>
    private static bool IsCopyName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(['/', '\\', ':']) < 0 && name is not ("." or "..");

    private static bool IsHash(string? hex) => hex is { Length: 64 } && hex.All(char.IsAsciiHexDigit);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Removed at the next save.
        }
    }

    internal sealed class StoredSession
    {
        public List<StoredFile>? Files { get; set; }
        public int Selected { get; set; } = -1;
    }

    internal sealed class StoredFile
    {
        public string? Path { get; set; }
        public string? UntitledName { get; set; }
        public string? Copy { get; set; }
        public string? Unsaved { get; set; }
        public string? SavedHash { get; set; }
        public string? LineEnding { get; set; }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SessionStore.StoredSession))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;
