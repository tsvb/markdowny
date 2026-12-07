using System.Text.Json;
using System.Text.Json.Serialization;

namespace Markdowny.Core.Settings;

/// <summary>A file that was open when markdowny last closed. <see cref="Copy"/> names the copy of its saved text, if one was kept.</summary>
public sealed record SessionFile(string Path, string? Copy);

/// <summary>The files open when markdowny last closed, in tab order, and the index of the selected one (-1 for none).</summary>
public sealed record Session(IReadOnlyList<SessionFile> Files, int Selected)
{
    public static Session Empty { get; } = new([], -1);
}

/// <summary>
/// Remembers which files were open when markdowny closed, so they open again at the next start.
/// session.json lists them; the session folder keeps a copy of each one's saved text, offered if the
/// file can't be found at the next start. Nothing here throws: the session is a convenience, and
/// failing to read or write it must never stop markdowny starting or closing.
/// </summary>
public sealed class SessionStore(string directory)
{
    private string IndexPath => Path.Combine(directory, "session.json");
    private string CopiesDirectory => Path.Combine(directory, "session");

    /// <summary>The last session; empty if there is none or it can't be read.</summary>
    public Session Load()
    {
        try
        {
            if (!File.Exists(IndexPath)) return Session.Empty;
            using var stream = File.OpenRead(IndexPath);
            var stored = JsonSerializer.Deserialize(stream, SessionJsonContext.Default.StoredSession);
            if (stored?.Files is null) return Session.Empty;
            var files = stored.Files
                .Where(f => IsFilePath(f?.Path))
                .Select(f => new SessionFile(f!.Path!, IsCopyName(f.Copy) ? f.Copy : null))
                .ToList();
            return new Session(files, stored.Selected >= 0 && stored.Selected < files.Count ? stored.Selected : -1);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Session.Empty;
        }
    }

    /// <summary>The saved copy of a file's text; null if none was kept or it can't be read.</summary>
    public byte[]? ReadCopy(SessionFile file)
    {
        if (file.Copy is null) return null;
        try
        {
            return File.ReadAllBytes(Path.Combine(CopiesDirectory, file.Copy));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Deletes the saved copy of a file's text (the user chose not to keep it).</summary>
    public void DeleteCopy(SessionFile file)
    {
        if (file.Copy is null) return;
        TryDelete(Path.Combine(CopiesDirectory, file.Copy));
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
    /// Replaces the session with these files, each with a copy of its saved text (null keeps no
    /// copy). The new copies are written before the list that names them, and the old ones are
    /// deleted after it, so a failure part way leaves the last session as it was.
    /// </summary>
    public void Save(IReadOnlyList<(string Path, byte[]? Copy)> files, int selected)
    {
        try
        {
            Directory.CreateDirectory(CopiesDirectory);
            var stored = new StoredSession { Selected = selected, Files = [] };
            foreach (var (path, copy) in files)
            {
                string? name = null;
                if (copy is not null)
                {
                    name = $"{Guid.NewGuid():N}.copy";
                    File.WriteAllBytes(Path.Combine(CopiesDirectory, name), copy);
                }
                stored.Files.Add(new StoredFile { Path = path, Copy = name });
            }

            var temp = IndexPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(stored, SessionJsonContext.Default.StoredSession));
            File.Move(temp, IndexPath, overwrite: true);

            var kept = stored.Files.Select(f => f.Copy).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var old in Directory.EnumerateFiles(CopiesDirectory))
            {
                if (!kept.Contains(Path.GetFileName(old))) TryDelete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The session is a convenience; markdowny closes all the same.
        }
    }

    /// <summary>A full path that can be opened, as markdowny writes them (a hand-edited file may hold anything).</summary>
    private static bool IsFilePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            Path.GetFullPath(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>A copy's name is a plain file name in the session folder, never a path out of it.</summary>
    private static bool IsCopyName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or "..");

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
        public string? Copy { get; set; }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(SessionStore.StoredSession))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;
