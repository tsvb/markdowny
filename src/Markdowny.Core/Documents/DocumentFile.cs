namespace Markdowny.Core.Documents;

/// <summary>
/// Which files markdowny treats as Markdown. Reading and writing go through <see cref="TextFileCodec"/>,
/// which keeps a file's encoding and line endings.
/// </summary>
public static class DocumentFile
{
    public static readonly string[] MarkdownExtensions = [".md", ".markdown", ".mdown", ".mkd", ".mdx", ".txt"];

    /// <summary>Opening a file larger than this asks first: editing and the preview get slow.</summary>
    public const long LargeFileBytes = 20L * 1024 * 1024;

    /// <summary>How much of a file <see cref="LooksBinary"/> needs to see.</summary>
    public const int SniffBytes = 8192;

    public static bool IsMarkdownFile(string path) =>
        MarkdownExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the start of a file looks like binary data rather than text: it contains a NUL byte
    /// and doesn't start with a UTF-16 or UTF-32 byte order mark (text in those has NUL bytes).
    /// </summary>
    public static bool LooksBinary(ReadOnlySpan<byte> start)
    {
        if (start.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) || start.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])
            || start.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF]))
        {
            return false;
        }
        return start.Contains((byte)0);
    }
}
