namespace Markdowny.Core.Documents;

/// <summary>Reads and writes Markdown files, keeping their original encoding and line endings.</summary>
public static class DocumentFile
{
    public static readonly string[] MarkdownExtensions = [".md", ".markdown", ".mdown", ".mkd", ".mdx", ".txt"];

    public static async Task<(string Text, TextFormat Format)> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return TextFileCodec.Decode(bytes);
    }

    /// <summary>Writes text that already uses <paramref name="format"/>'s line endings.</summary>
    public static async Task WriteAsync(string path, string text, TextFormat format, CancellationToken cancellationToken = default)
    {
        var bytes = TextFileCodec.Encode(text, format);
        await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
    }

    public static bool IsMarkdownFile(string path) =>
        MarkdownExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
