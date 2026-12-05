namespace Markdowny.Core.Documents;

/// <summary>
/// Which files markdowny treats as Markdown. Reading and writing go through <see cref="TextFileCodec"/>,
/// which keeps a file's encoding and line endings.
/// </summary>
public static class DocumentFile
{
    public static readonly string[] MarkdownExtensions = [".md", ".markdown", ".mdown", ".mkd", ".mdx", ".txt"];

    public static bool IsMarkdownFile(string path) =>
        MarkdownExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
