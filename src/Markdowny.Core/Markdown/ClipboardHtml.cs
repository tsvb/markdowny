using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig.Syntax;

namespace Markdowny.Core.Markdown;

/// <summary>
/// What Copy as HTML puts on the clipboard: <see cref="Fragment"/>, the rendered HTML, as text for
/// pasting where HTML is typed, and <see cref="ClipboardFormat"/>, the same HTML in the Windows
/// clipboard's HTML format, for pasting as formatted text into mail, word processors and web editors.
/// </summary>
public sealed record HtmlClip(string Fragment, string ClipboardFormat);

/// <summary>Builds what Copy as HTML puts on the clipboard (see <see cref="HtmlClip"/>).</summary>
public static partial class ClipboardHtml
{
    /// <summary>
    /// Renders <paramref name="selectedText"/>, or the whole document when nothing is selected, the way
    /// Export as HTML renders it (see <see cref="MarkdownRenderer.ToExportHtml"/>). A selection keeps
    /// working reference links (<c>[text][label]</c>): the document's link reference definitions are
    /// rendered with it, and they show as nothing. Relative image paths are left as written; the
    /// clipboard format names the document on a local drive as their base, so apps that paste the
    /// formatted text can find the images. Throws <see cref="MarkdownTooDeepException"/> if the
    /// Markdown is nested too deeply to render.
    /// </summary>
    public static HtmlClip Create(string documentText, string? selectedText, string? documentPath)
    {
        var markdown = string.IsNullOrEmpty(selectedText)
            ? documentText
            : selectedText + ReferenceDefinitions(documentText);
        var fragment = MarkdownRenderer.ToExportHtml(markdown);
        return new HtmlClip(fragment, Format(fragment, SourceUrl(documentPath)));
    }

    /// <summary>
    /// The document's single-line link reference definitions, each on a line of its own after a
    /// blank line, so they can follow a selection. Empty if there are none, or the document can't be parsed.
    /// </summary>
    internal static string ReferenceDefinitions(string documentText)
    {
        MarkdownDocument document;
        try
        {
            document = Markdig.Markdown.Parse(documentText, MarkdownRenderer.Pipeline);
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }
        var sb = new StringBuilder();
        foreach (var definition in document.Descendants<LinkReferenceDefinition>())
        {
            if (definition.Span.IsEmpty || definition.Span.End >= documentText.Length) continue;
            // The definition's own text, without any container's markers (such as "> ") before it.
            var source = documentText.AsSpan(definition.Span.Start, definition.Span.Length).Trim();
            if (source.IndexOfAny('\r', '\n') >= 0 || source.Length == 0 || source[0] != '[') continue;
            if (sb.Length == 0) sb.Append("\n\n");
            sb.Append(source).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>The file: URL of a document on a local drive (<c>C:\…</c>), or null for one elsewhere or not saved.</summary>
    internal static string? SourceUrl(string? documentPath)
    {
        if (documentPath is null || !LocalDrivePath().IsMatch(documentPath)) return null;
        // Uri escapes "%", "#", "?" and spaces in a file path, so the URL names the file and nothing after it.
        return Uri.TryCreate(documentPath, UriKind.Absolute, out var uri) && uri.IsFile ? uri.AbsoluteUri : null;
    }

    /// <summary>
    /// The Windows clipboard's HTML format ("CF_HTML"): a header giving the UTF-8 byte offsets of the
    /// page and of <paramref name="fragment"/> in it, then the page. <paramref name="sourceUrl"/>, if
    /// given, is the page's base for relative URLs, as the header's SourceURL and a &lt;base&gt;.
    /// </summary>
    internal static string Format(string fragment, string? sourceUrl)
    {
        const string StartMarker = "<!--StartFragment-->";
        const string EndMarker = "<!--EndFragment-->";
        var head = new StringBuilder("<html>\r\n<head>\r\n<meta charset=\"utf-8\">\r\n");
        if (sourceUrl is not null) head.Append("<base href=\"").Append(WebUtility.HtmlEncode(sourceUrl)).Append("\">\r\n");
        head.Append("</head>\r\n<body>\r\n").Append(StartMarker);
        var before = head.ToString();
        var after = EndMarker + "\r\n</body>\r\n</html>";

        // Every offset is ten digits, so the header's length doesn't depend on them.
        var header = Header(0, 0, 0, 0, sourceUrl);
        var startHtml = Encoding.UTF8.GetByteCount(header);
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(before);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(after);
        return Header(startHtml, endHtml, startFragment, endFragment, sourceUrl) + before + fragment + after;
    }

    private static string Header(int startHtml, int endHtml, int startFragment, int endFragment, string? sourceUrl) =>
        $"Version:0.9\r\nStartHTML:{startHtml:D10}\r\nEndHTML:{endHtml:D10}\r\nStartFragment:{startFragment:D10}\r\nEndFragment:{endFragment:D10}\r\n" +
        (sourceUrl is null ? string.Empty : $"SourceURL:{sourceUrl}\r\n");

    [GeneratedRegex(@"^[A-Za-z]:[\\/]", RegexOptions.CultureInvariant)]
    private static partial Regex LocalDrivePath();
}
