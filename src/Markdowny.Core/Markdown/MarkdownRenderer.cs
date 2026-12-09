using System.Net;
using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Markdowny.Core.Preview;

namespace Markdowny.Core.Markdown;

/// <summary>A heading in the document outline. <see cref="Line"/> is zero-based.</summary>
public sealed record OutlineItem(int Level, string Title, int Line, string? Id);

/// <summary>A document's HTML body and outline, from a single parse.</summary>
public sealed record RenderedMarkdown(RenderedHtml Html, IReadOnlyList<OutlineItem> Outline)
{
    /// <summary>How long parsing and rendering took (for the self-test's timings).</summary>
    public TimeSpan ParseTime { get; init; }
    public TimeSpan RenderTime { get; init; }

    /// <summary>The language the document names in its front matter, if any (see <see cref="DocumentLanguage"/>).</summary>
    public string? Language { get; init; }

    /// <summary>The document is nested too deeply to render: <see cref="Html"/> is a notice saying so, and the outline is empty.</summary>
    public bool IsTooDeeplyNested { get; init; }
}

/// <summary>
/// Markdig refuses Markdown nested more deeply than it can parse safely (128 quote levels or
/// brackets, for example), and the document can't be rendered.
/// </summary>
public sealed class MarkdownTooDeepException(Exception innerException)
    : Exception("The document has elements nested too deeply to render, such as a long run of \">\" or \"[\" characters.", innerException);

/// <summary>Markdig-based rendering, outline extraction, and HTML page building.</summary>
public static class MarkdownRenderer
{
    /// <summary>GitHub-flavored Markdown: tables, task lists, strikethrough, autolinks, footnotes, front matter, etc.</summary>
    public static MarkdownPipeline Pipeline { get; } = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseYamlFrontMatter()
        .Build();

    /// <summary>
    /// What the preview shows for a document nested too deeply to render. Markdig rejects such input
    /// with an <see cref="ArgumentException"/>; every entry point here turns that into this notice,
    /// an empty outline, or a <see cref="MarkdownTooDeepException"/>.
    /// </summary>
    private static readonly RenderedHtml TooDeeplyNestedNotice = CreateNotice(
        "<p><em>This document has elements nested too deeply to preview, such as a long run of " +
        "&quot;&gt;&quot; or &quot;[&quot; characters. The preview returns when the nesting is reduced.</em></p>\n");

    private static RenderedHtml CreateNotice(string html) => new(html.ToCharArray(), html.Length, [0]);

    /// <summary>The HTML body of a document. Throws <see cref="MarkdownTooDeepException"/> if it is nested too deeply.</summary>
    public static string ToHtml(string markdown)
    {
        try
        {
            return Markdig.Markdown.ToHtml(markdown, Pipeline);
        }
        catch (ArgumentException ex)
        {
            throw new MarkdownTooDeepException(ex);
        }
    }

    /// <summary>
    /// The HTML body of a document for Export as HTML: like <see cref="ToHtml"/>, without the
    /// <c>&lt;meta&gt;</c>, <c>&lt;base&gt;</c> and <c>&lt;link&gt;</c> elements a document could use to
    /// redirect the page or load other files, and without Markdown images on other computers
    /// (see <see cref="ExportSanitizer"/>). Throws <see cref="MarkdownTooDeepException"/> if it is nested too deeply.
    /// </summary>
    public static string ToExportHtml(string markdown)
    {
        string html;
        try
        {
            var document = Markdig.Markdown.Parse(markdown, Pipeline);
            ExportSanitizer.RemoveNetworkImages(document);
            html = document.ToHtml(Pipeline);
        }
        catch (ArgumentException ex)
        {
            throw new MarkdownTooDeepException(ex);
        }
        return ExportSanitizer.RemoveHeadElements(html);
    }

    /// <summary>The document's headings; empty if it is nested too deeply to parse.</summary>
    public static IReadOnlyList<OutlineItem> BuildOutline(string markdown)
    {
        try
        {
            return BuildOutline(Markdig.Markdown.Parse(markdown, Pipeline));
        }
        catch (ArgumentException)
        {
            return [];
        }
    }

    /// <summary>
    /// Renders the HTML body and builds the outline from one parse, about half the work of
    /// calling <see cref="ToHtml"/> and <see cref="BuildOutline(string)"/> separately.
    /// </summary>
    /// <remarks>
    /// Markdig can't stop partway through a parse, so <paramref name="cancellationToken"/> is checked
    /// before parsing and before rendering: newer text skips the rendering half of the work.
    /// A document nested too deeply to render gives a notice instead (<see cref="RenderedMarkdown.IsTooDeeplyNested"/>).
    /// </remarks>
    public static RenderedMarkdown Render(string markdown, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        MarkdownDocument document;
        try
        {
            document = Markdig.Markdown.Parse(markdown, Pipeline);
        }
        catch (ArgumentException)
        {
            return TooDeeplyNested([]);
        }
        var parsed = System.Diagnostics.Stopwatch.GetTimestamp();
        cancellationToken.ThrowIfCancellationRequested();
        var outline = BuildOutline(document);
        RenderedHtml html;
        try
        {
            html = RenderGrouped(document, markdown.Length + (markdown.Length / 2));
        }
        catch (ArgumentException)
        {
            // Some nesting (a long run of "[") only fails while rendering; the headings are still known.
            return TooDeeplyNested(outline);
        }
        return new RenderedMarkdown(html, outline)
        {
            Language = DocumentLanguage.FromFrontMatter(markdown),
            ParseTime = System.Diagnostics.Stopwatch.GetElapsedTime(started, parsed),
            RenderTime = System.Diagnostics.Stopwatch.GetElapsedTime(parsed),
        };
    }

    /// <summary>
    /// Renders the document's HTML once, noting where each top-level block ends, and groups the
    /// blocks so that each group closes every element it opens (see <see cref="RenderedHtml"/>).
    /// </summary>
    private static RenderedHtml RenderGrouped(MarkdownDocument document, int capacity)
    {
        var (buffer, length, blockEnds) = RenderBlocks(document, capacity);
        return Group(buffer, length, blockEnds);
    }

    /// <summary>Renders the document's HTML once, noting where each top-level block's HTML ends.</summary>
    internal static (char[] Buffer, int Length, List<int> BlockEnds) RenderBlocks(MarkdownDocument document, int capacity)
    {
        var writer = new CharBufferWriter(capacity);
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        var blockEnds = new List<int>(document.Count);
        renderer.ObjectWriteAfter += (_, item) =>
        {
            if (item is Block block && ReferenceEquals(block.Parent, document)) blockEnds.Add(writer.Length);
        };
        renderer.Render(document);
        writer.Flush();
        return (writer.Buffer, writer.Length, blockEnds);
    }

    /// <summary>Groups the blocks so that each group closes every element it opens (see <see cref="RenderedHtml"/>).</summary>
    internal static RenderedHtml Group(char[] buffer, int length, List<int> blockEnds)
    {
        var nesting = new HtmlNesting();
        var starts = new List<int>(blockEnds.Count);
        var groupStart = 0;
        var scanned = 0;
        foreach (var end in blockEnds)
        {
            nesting.Scan(buffer.AsSpan(scanned, end - scanned));
            scanned = end;
            if (nesting.Failed) return new RenderedHtml(buffer, length, null);
            // A block that renders nothing (a link reference definition) joins the next group.
            if (nesting.IsClosed && end > groupStart)
            {
                starts.Add(groupStart);
                groupStart = end;
            }
        }
        nesting.Scan(buffer.AsSpan(scanned, length - scanned));
        if (nesting.Failed) return new RenderedHtml(buffer, length, null);
        // Elements still open at the end are closed by the end of the page, so the rest is one group.
        if (length > groupStart) starts.Add(groupStart);
        return new RenderedHtml(buffer, length, [.. starts]);
    }

    private static RenderedMarkdown TooDeeplyNested(IReadOnlyList<OutlineItem> outline) =>
        new(TooDeeplyNestedNotice, outline) { IsTooDeeplyNested = true };

    internal static IReadOnlyList<OutlineItem> BuildOutline(MarkdownDocument document)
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
    /// <paramref name="allowRemoteImages"/> lets the preview load https images from the web, and
    /// <paramref name="language"/> is the page's <c>lang</c> (see <see cref="DocumentLanguage"/>).
    /// </summary>
    public static string BuildPage(string bodyHtml, string title, string css, string? baseHref = null, bool forExport = false, bool allowRemoteImages = true, string? language = null)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html");
        // Screen readers read the page in its language (see DocumentLanguage); a tag that isn't one is left out.
        if (DocumentLanguage.Valid(language) is { } lang) sb.Append(" lang=\"").Append(lang).Append('"');
        // The app's own preview page is marked, so its stylesheet can match the app's document surface;
        // an exported page keeps a background of its own.
        sb.Append(forExport ? ">\n" : " class=\"in-app\">\n");
        sb.Append("<head>\n<meta charset=\"utf-8\">\n");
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
    /// https. It blocks scripts, frames, fonts, form posts, and other base URLs. An exported page
    /// blocks scripts, plugins, frames, workers, form posts, and other base URLs, but not images and
    /// styles, so they keep working wherever it is opened (see also <see cref="ToExportHtml"/>).
    /// </summary>
    internal static string ContentSecurityPolicy(bool forExport, bool allowRemoteImages) => forExport
        ? "script-src 'none'; object-src 'none'; frame-src 'none'; child-src 'none'; worker-src 'none'; form-action 'none'; base-uri 'none'"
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
