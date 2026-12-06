using System.Net;
using System.Text;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Markdowny.Core.Preview;

namespace Markdowny.Core.Markdown;

/// <summary>A heading in the document outline. <see cref="Line"/> is zero-based.</summary>
public sealed record OutlineItem(int Level, string Title, int Line, string? Id);

/// <summary>A document's HTML body and outline, from a single parse.</summary>
public sealed record RenderedMarkdown(string Html, IReadOnlyList<OutlineItem> Outline);

/// <summary>Markdig-based rendering, outline extraction, and HTML page building.</summary>
public static class MarkdownRenderer
{
    /// <summary>GitHub-flavored Markdown: tables, task lists, strikethrough, autolinks, footnotes, front matter, etc.</summary>
    public static MarkdownPipeline Pipeline { get; } = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseYamlFrontMatter()
        .Build();

    public static string ToHtml(string markdown) => Markdig.Markdown.ToHtml(markdown, Pipeline);

    public static IReadOnlyList<OutlineItem> BuildOutline(string markdown) =>
        BuildOutline(Markdig.Markdown.Parse(markdown, Pipeline));

    /// <summary>
    /// Renders the HTML body and builds the outline from one parse, about half the work of
    /// calling <see cref="ToHtml"/> and <see cref="BuildOutline(string)"/> separately.
    /// </summary>
    /// <remarks>
    /// Markdig can't stop partway through a parse, so <paramref name="cancellationToken"/> is checked
    /// before parsing and before rendering: newer text skips the rendering half of the work.
    /// </remarks>
    public static RenderedMarkdown Render(string markdown, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var document = Markdig.Markdown.Parse(markdown, Pipeline);
        cancellationToken.ThrowIfCancellationRequested();
        var outline = BuildOutline(document);
        return new RenderedMarkdown(Markdig.Markdown.ToHtml(document, Pipeline), outline);
    }

    private static IReadOnlyList<OutlineItem> BuildOutline(MarkdownDocument document)
    {
        var items = new List<OutlineItem>();
        foreach (var heading in document.Descendants<HeadingBlock>())
        {
            var title = heading.Inline is null ? string.Empty : PlainText(heading.Inline).Trim();
            // Markdig puts a setext heading on its underline row; point at the text instead.
            var line = heading.IsSetext ? Math.Max(0, heading.Line - Math.Max(1, heading.Lines.Count)) : heading.Line;
            items.Add(new OutlineItem(heading.Level, title, line, heading.GetAttributes().Id));
        }
        return items;
    }

    /// <summary>
    /// Builds a complete HTML page with a Content-Security-Policy (see <see cref="ContentSecurityPolicy"/>).
    /// <paramref name="allowRemoteImages"/> lets the preview load https images from the web.
    /// </summary>
    public static string BuildPage(string bodyHtml, string title, string css, string? baseHref = null, bool forExport = false, bool allowRemoteImages = true)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html>\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(ContentSecurityPolicy(forExport, allowRemoteImages)).Append("\">\n");
        if (baseHref is not null) sb.Append("<base href=\"").Append(WebUtility.HtmlEncode(baseHref)).Append("\">\n");
        sb.Append("<title>").Append(WebUtility.HtmlEncode(title)).Append("</title>\n");
        sb.Append("<style>\n").Append(css).Append("\n</style>\n</head>\n<body>\n<article id=\"content\" class=\"markdown-body\">\n");
        sb.Append(bodyHtml);
        sb.Append("</article>\n</body>\n</html>\n");
        return sb.ToString();
    }

    /// <summary>
    /// The preview's policy allows nothing but inline styles and images from the document's
    /// folder (served from doc.markdowny), data: URLs, and, with <paramref name="allowRemoteImages"/>,
    /// https. It blocks scripts, frames, fonts, form posts, and other base URLs. An exported page only
    /// blocks scripts, plugins, and form posts, so its images and styles keep working wherever it is opened.
    /// </summary>
    internal static string ContentSecurityPolicy(bool forExport, bool allowRemoteImages) => forExport
        ? "script-src 'none'; object-src 'none'; form-action 'none'; base-uri 'none'"
        : $"default-src 'none'; img-src https://{PreviewPaths.DocumentHost} data:{(allowRemoteImages ? " https:" : string.Empty)}; style-src 'unsafe-inline'; form-action 'none'; base-uri https://{PreviewPaths.DocumentHost}";

    private static string PlainText(ContainerInline container)
    {
        var sb = new StringBuilder();
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    sb.Append(literal.Content.ToString());
                    break;
                case CodeInline code:
                    sb.Append(code.Content);
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
                case ContainerInline child:
                    sb.Append(PlainText(child));
                    break;
            }
        }
        return sb.ToString();
    }
}

public readonly record struct DocumentStats(int Words, int Characters, int Lines)
{
    /// <summary>Reading time at about 200 words per minute, at least one minute for non-empty text.</summary>
    public int ReadingMinutes => Words == 0 ? 0 : Math.Max(1, (int)Math.Round(Words / 200.0));

    public static DocumentStats Compute(string text)
    {
        var words = 0;
        var inWord = false;
        var lines = 1;
        var characters = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n' || (c == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))) lines++;
            if (c is '\r' or '\n') { inWord = false; continue; }
            if (!char.IsLowSurrogate(c)) characters++;
            if (char.IsWhiteSpace(c))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                words++;
            }
        }
        return new DocumentStats(words, characters, lines);
    }
}
