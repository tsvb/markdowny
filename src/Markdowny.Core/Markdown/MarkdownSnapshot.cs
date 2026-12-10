using System.Text.RegularExpressions;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.Footnotes;
using Markdig.Syntax;

namespace Markdowny.Core.Markdown;

/// <summary>
/// A document's rendered HTML and outline, kept with what is needed to render the next version
/// without parsing the whole document again: its top-level blocks, each with its lines, HTML and
/// headings. Immutable, so an analysis that is still running can't disturb a newer one.
/// </summary>
/// <remarks>
/// <para>
/// After an edit, <see cref="Update"/> parses only a window of blocks around the change: the changed
/// blocks, a block before and after them that the edit might join (a list, a setext heading), and a
/// block at each end that must come out exactly as before. If an end block comes out differently
/// (the edit opened a code fence, say, which runs on to later blocks), the window grows, and after a
/// few tries the whole document is parsed. Every block outside the window keeps its HTML.
/// </para>
/// <para>
/// Some Markdown reaches across the document: link reference definitions, footnotes and
/// abbreviations, and headings, which other text can link to as <c>[Heading]</c> and whose ids
/// depend on the headings before them. A document with definitions is always parsed whole; an edit
/// whose window has reference-style brackets, or changes a heading, is too.
/// </para>
/// <para>
/// The result is the same as <see cref="MarkdownRenderer.Render"/> gives for the whole text (a
/// randomized test checks this).
/// </para>
/// </remarks>
public sealed partial class MarkdownSnapshot
{
    /// <summary>Documents shorter than this are always parsed whole: it takes a few milliseconds.</summary>
    internal const int DefaultMinIncrementalLength = 32 * 1024;

    /// <summary>How many times the window grows before the whole document is parsed instead.</summary>
    private const int MaxAttempts = 3;

    private readonly string _text;
    private readonly int[] _lineStarts;
    private readonly BlockInfo[] _blocks;
    private readonly bool _canUpdate;

    private MarkdownSnapshot(string text, int[] lineStarts, BlockInfo[] blocks, bool canUpdate, RenderedMarkdown rendered, bool incremental)
    {
        _text = text;
        _lineStarts = lineStarts;
        _blocks = blocks;
        _canUpdate = canUpdate;
        Rendered = rendered;
        WasIncremental = incremental;
    }

    /// <summary>The rendered HTML and outline.</summary>
    public RenderedMarkdown Rendered { get; }

    /// <summary>Whether this version was rendered from the previous one, not from scratch (for the self-test).</summary>
    public bool WasIncremental { get; }

    /// <summary>A top-level block: where it starts, its HTML, whether that HTML closes everything it opens, and its headings.</summary>
    /// <param name="StartLine">The block's first line; it runs to the next block's first line (blank lines after it included).</param>
    /// <param name="Html">Part of an immutable buffer.</param>
    /// <param name="ClosesOnItsOwn">Read on its own, the HTML leaves nothing open (see <see cref="HtmlNesting"/>).</param>
    /// <param name="Headings">Headings in the block, with lines counted from <paramref name="StartLine"/>; null if none.</param>
    private readonly record struct BlockInfo(int StartLine, ReadOnlyMemory<char> Html, bool ClosesOnItsOwn, OutlineItem[]? Headings);

    /// <summary>Renders <paramref name="text"/> from scratch.</summary>
    public static MarkdownSnapshot Create(string text, CancellationToken cancellationToken = default) =>
        Full(text, cancellationToken);

    /// <summary>
    /// Renders <paramref name="text"/>, reusing <paramref name="previous"/> (a snapshot of an earlier
    /// version of the same document) where the text didn't change.
    /// </summary>
    /// <remarks>
    /// Markdig can't stop partway through a parse, so <paramref name="cancellationToken"/> is checked
    /// before parsing and before rendering.
    /// </remarks>
    public static MarkdownSnapshot Update(MarkdownSnapshot? previous, string text, CancellationToken cancellationToken = default) =>
        Update(previous, text, DefaultMinIncrementalLength, cancellationToken);

    internal static MarkdownSnapshot Update(MarkdownSnapshot? previous, string text, int minIncrementalLength, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();
        if (previous is not null && string.Equals(previous._text, text, StringComparison.Ordinal)) return previous;
        if (previous is { _canUpdate: true } && text.Length >= minIncrementalLength && TryUpdate(previous, text, cancellationToken) is { } updated)
        {
            return updated;
        }
        return Full(text, cancellationToken);
    }

    // ---------- From scratch ----------

    private static MarkdownSnapshot Full(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        MarkdownDocument document;
        (char[] Buffer, int Length, List<int> BlockEnds) output;
        long parsed;
        try
        {
            document = Markdig.Markdown.Parse(text, MarkdownRenderer.Pipeline);
            parsed = System.Diagnostics.Stopwatch.GetTimestamp();
            cancellationToken.ThrowIfCancellationRequested();
            output = MarkdownRenderer.RenderBlocks(document, text.Length + (text.Length / 2));
        }
        catch (ArgumentException)
        {
            // Nested too deeply: Render gives the notice (and the outline, if the parse worked).
            return new MarkdownSnapshot(text, [], [], false, MarkdownRenderer.Render(text, cancellationToken), false);
        }

        var lineStarts = LineStarts(text);
        RenderedMarkdown rendered;
        BlockInfo[]? blocks = null;
        if (!HasLoneCarriageReturn(text) && !HasDefinitions(document))
        {
            blocks = SplitBlocks(document, output, 0, lineStarts.Length);
        }
        if (blocks is not null)
        {
            rendered = Assemble(blocks);
        }
        else
        {
            rendered = new RenderedMarkdown(MarkdownRenderer.Group(output.Buffer, output.Length, output.BlockEnds), MarkdownRenderer.BuildOutline(document));
        }
        return new MarkdownSnapshot(text, blocks is null ? [] : lineStarts, blocks ?? [], blocks is not null, rendered with
        {
            Language = DocumentLanguage.FromFrontMatter(text),
            ParseTime = System.Diagnostics.Stopwatch.GetElapsedTime(started, parsed),
            RenderTime = System.Diagnostics.Stopwatch.GetElapsedTime(parsed),
        }, false);
    }

    // ---------- After an edit ----------

    private static MarkdownSnapshot? TryUpdate(MarkdownSnapshot old, string text, CancellationToken cancellationToken)
    {
        if (old._blocks.Length == 0 || HasLoneCarriageReturn(text)) return null;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        // The changed characters: everything between the common start and the common end.
        var oldText = old._text;
        var prefix = oldText.AsSpan().CommonPrefixLength(text);
        var suffix = CommonSuffixLength(oldText.AsSpan(prefix), text.AsSpan(prefix));
        // Most of the text changed (another file loaded, say): parsing a window would gain nothing.
        if (text.Length - prefix - suffix > text.Length / 4) return null;
        var lineStarts = LineStarts(text);
        var delta = lineStarts.Length - old._lineStarts.Length;

        // Front matter runs from the first line to a closing line, which an edit anywhere may add.
        var firstChangedLine = LineAt(old._lineStarts, prefix);
        if (!SameFrontMatter(oldText, old._lineStarts, text, lineStarts, firstChangedLine)) return null;

        // The old blocks with changed lines: from the line of the first changed character to the line
        // of the first unchanged one after the change.
        var firstChanged = BlockAt(old, firstChangedLine);
        var lastChanged = BlockAt(old, LineAt(old._lineStarts, oldText.Length - suffix));

        var before = 2; // A block the edit may join, then one that must come out as it was.
        var after = 1;  // The block after the change must come out as it was.
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = Math.Max(0, firstChanged - before);
            var last = Math.Min(old._blocks.Length - 1, lastChanged + after);
            var checkFirst = firstChanged - before >= 0; // Otherwise the window starts the document.
            var checkLast = last > lastChanged;         // Otherwise the window ends the document.
            var result = TryWindow(old, text, lineStarts, delta, first, last, checkFirst, checkLast, out var grow, out var parseTime);
            if (result is not null)
            {
                var (blocks, rendered) = result.Value;
                var total = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                return new MarkdownSnapshot(text, lineStarts, blocks, true, rendered with
                {
                    Language = DocumentLanguage.FromFrontMatter(text),
                    ParseTime = parseTime,
                    RenderTime = total - parseTime,
                }, true);
            }
            if (!grow) return null;
            before *= 2;
            after *= 2;
        }
        return null;
    }

    /// <summary>
    /// Parses old blocks <paramref name="first"/> to <paramref name="last"/> as they are in the new
    /// text and splices them in. Null if the result can't be trusted; <paramref name="grow"/> says
    /// whether a larger window might do.
    /// </summary>
    private static (BlockInfo[] Blocks, RenderedMarkdown Rendered)? TryWindow(
        MarkdownSnapshot old, string text, int[] lineStarts, int delta, int first, int last, bool checkFirst, bool checkLast, out bool grow, out TimeSpan parseTime)
    {
        grow = false;
        parseTime = TimeSpan.Zero;
        var oldBlocks = old._blocks;
        var startLine = oldBlocks[first].StartLine;
        var oldEndLine = last + 1 < oldBlocks.Length ? oldBlocks[last + 1].StartLine : old._lineStarts.Length;
        var endLine = oldEndLine + delta;
        if (endLine <= startLine || endLine > lineStarts.Length) return null;

        var from = lineStarts[startLine];
        var to = endLine < lineStarts.Length ? lineStarts[endLine] : text.Length;
        var window = text.Substring(from, to - from);
        // Text whose meaning depends on the rest of the document: reference links, and definitions.
        if (HasReferenceBrackets(window)) return null;

        var parseStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        MarkdownDocument document;
        (char[] Buffer, int Length, List<int> BlockEnds) output;
        try
        {
            document = Markdig.Markdown.Parse(window, MarkdownRenderer.Pipeline);
            parseTime = System.Diagnostics.Stopwatch.GetElapsedTime(parseStarted);
            if (HasDefinitions(document)) return null;
            output = MarkdownRenderer.RenderBlocks(document, window.Length * 2);
        }
        catch (ArgumentException)
        {
            return null; // Nested too deeply: the whole document gets the notice.
        }
        if (SplitBlocks(document, output, startLine, endLine) is not { } windowBlocks) return null;

        // The end blocks must come out exactly as they were, where they were.
        if (checkFirst && (windowBlocks.Length == 0 || !SameBlock(windowBlocks[0], oldBlocks[first], 0)))
        {
            grow = true;
            return null;
        }
        if (checkLast && (windowBlocks.Length == 0 || !SameBlock(windowBlocks[^1], oldBlocks[last], delta)))
        {
            grow = true;
            return null;
        }
        // Headings are linked to from elsewhere and number each other's ids: they must not change.
        if (!SameHeadings(oldBlocks.AsSpan(first, last - first + 1), windowBlocks)) return null;

        // Splice: the blocks before the window, the window's, then the rest, moved by the lines added.
        var blocks = new BlockInfo[first + windowBlocks.Length + (oldBlocks.Length - last - 1)];
        oldBlocks.AsSpan(0, first).CopyTo(blocks);
        windowBlocks.CopyTo(blocks.AsSpan(first));
        var at = first + windowBlocks.Length;
        for (var i = last + 1; i < oldBlocks.Length; i++)
        {
            blocks[at++] = oldBlocks[i] with { StartLine = oldBlocks[i].StartLine + delta };
        }
        return (blocks, Assemble(blocks));
    }

    /// <summary>
    /// The HTML (grouped as <see cref="MarkdownRenderer.Render"/> groups it) and the outline of
    /// <paramref name="blocks"/>, which are changed to point into the new HTML.
    /// </summary>
    private static RenderedMarkdown Assemble(BlockInfo[] blocks)
    {
        var length = 0;
        foreach (var block in blocks) length += block.Html.Length;
        var buffer = new char[Math.Max(1, length)];
        var ends = new int[blocks.Length];
        var at = 0;
        var outline = new List<OutlineItem>();
        for (var i = 0; i < blocks.Length; i++)
        {
            var block = blocks[i];
            block.Html.Span.CopyTo(buffer.AsSpan(at));
            // From here on the block's HTML is part of the new buffer, so the old buffers can go.
            blocks[i] = block with { Html = buffer.AsMemory(at, block.Html.Length) };
            at += block.Html.Length;
            ends[i] = at;
            if (block.Headings is { } headings)
            {
                foreach (var h in headings) outline.Add(h with { Line = h.Line + block.StartLine });
            }
        }
        return new RenderedMarkdown(new RenderedHtml(buffer, length, GroupStarts(blocks, buffer, ends)), outline);
    }

    /// <summary>
    /// Where each group starts, as <see cref="MarkdownRenderer"/> groups blocks; null if the HTML
    /// can't be split. Blocks whose HTML closes on its own aren't read again: only runs of HTML
    /// that leave elements open are followed.
    /// </summary>
    private static int[]? GroupStarts(BlockInfo[] blocks, char[] buffer, int[] ends)
    {
        var starts = new List<int>(blocks.Length);
        var groupStart = 0;
        HtmlNesting? nesting = null; // Null while everything is closed.
        for (var i = 0; i < blocks.Length; i++)
        {
            var start = i == 0 ? 0 : ends[i - 1];
            var end = ends[i];
            if (nesting is null && !blocks[i].ClosesOnItsOwn) nesting = new HtmlNesting();
            if (nesting is not null)
            {
                nesting.Scan(buffer.AsSpan(start, end - start));
                if (nesting.Failed) return null;
                if (!nesting.IsClosed) continue;
                nesting = null;
            }
            // A block that renders nothing (a link reference definition) joins the next group.
            if (end > groupStart)
            {
                starts.Add(groupStart);
                groupStart = end;
            }
        }
        var length = ends.Length == 0 ? 0 : ends[^1];
        if (length > groupStart) starts.Add(groupStart);
        return [.. starts];
    }

    // ---------- Blocks ----------

    /// <summary>Link reference definitions, footnotes and abbreviations, which apply to the whole document.</summary>
    private static bool HasDefinitions(MarkdownDocument document)
    {
        if (document.HasAbbreviations()) return true;
        foreach (var block in document)
        {
            if (block is LinkReferenceDefinitionGroup { Count: > 0 } or FootnoteGroup) return true;
        }
        return false;
    }

    /// <summary>
    /// Splits the HTML of <paramref name="document"/> (lines <paramref name="startLine"/> to
    /// <paramref name="endLine"/> of the text) at its top-level blocks, and gives each block its
    /// headings. Null if the HTML can't be split that way.
    /// </summary>
    private static BlockInfo[]? SplitBlocks(MarkdownDocument document, (char[] Buffer, int Length, List<int> BlockEnds) output, int startLine, int endLine)
    {
        var (buffer, length, ends) = output;
        // HTML outside the blocks (none is expected) couldn't be kept with one.
        if (ends.Count != document.Count || length != (ends.Count == 0 ? 0 : ends[^1])) return null;

        var result = new BlockInfo[document.Count];
        var nesting = new HtmlNesting();
        var previousStart = -1;
        for (var i = 0; i < document.Count; i++)
        {
            var start = i == 0 ? 0 : StartLineOf(document[i]);
            if (start <= previousStart || start >= endLine - startLine) return null;
            previousStart = start;
            var htmlStart = i == 0 ? 0 : ends[i - 1];
            var html = buffer.AsMemory(htmlStart, ends[i] - htmlStart);
            nesting.Reset();
            nesting.Scan(html.Span);
            result[i] = new BlockInfo(startLine + start, html, nesting.IsClosed, null);
        }

        // Each heading goes with the block whose lines it is on.
        var headings = MarkdownRenderer.BuildOutline(document);
        var next = 0;
        for (var i = 0; i < result.Length && next < headings.Count; i++)
        {
            var blockEnd = i + 1 < result.Length ? result[i + 1].StartLine - startLine : int.MaxValue;
            List<OutlineItem>? mine = null;
            while (next < headings.Count && headings[next].Line < blockEnd)
            {
                var h = headings[next++];
                (mine ??= []).Add(h with { Line = h.Line + startLine - result[i].StartLine });
            }
            if (mine is not null) result[i] = result[i] with { Headings = [.. mine] };
        }
        return result;
    }

    /// <summary>The first line of a top-level block. Markdig puts a setext heading on its underline.</summary>
    private static int StartLineOf(Block block) =>
        block is HeadingBlock { IsSetext: true } heading ? Math.Max(0, heading.Line - Math.Max(1, heading.Lines.Count)) : block.Line;

    private static bool SameBlock(BlockInfo found, BlockInfo expected, int delta) =>
        found.StartLine == expected.StartLine + delta
        && found.Html.Span.SequenceEqual(expected.Html.Span)
        && SameHeadingList(found.Headings, expected.Headings);

    private static bool SameHeadings(ReadOnlySpan<BlockInfo> before, BlockInfo[] after)
    {
        var a = new List<OutlineItem>();
        foreach (var block in before) if (block.Headings is { } h) a.AddRange(h);
        var b = new List<OutlineItem>();
        foreach (var block in after) if (block.Headings is { } h) b.AddRange(h);
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Level != b[i].Level || a[i].Title != b[i].Title || a[i].Id != b[i].Id) return false;
        }
        return true;
    }

    private static bool SameHeadingList(OutlineItem[]? a, OutlineItem[]? b) =>
        a is null || b is null ? a is null && b is null : a.AsSpan().SequenceEqual(b);

    // ---------- Text ----------

    /// <summary>
    /// Square brackets other than inline links and task boxes: a reference link, a footnote, or a
    /// heading link, which the rest of the document decides the meaning of.
    /// </summary>
    private static bool HasReferenceBrackets(string text)
    {
        var at = 0;
        while ((at = text.IndexOf(']', at)) >= 0)
        {
            if (at + 1 >= text.Length || text[at + 1] != '(')
            {
                if (!IsTaskBox(text, at)) return true;
            }
            at++;
        }
        return false;
    }

    /// <summary>Whether the ']' at <paramref name="close"/> ends a task list box ("- [ ]", "1. [x]").</summary>
    private static bool IsTaskBox(string text, int close)
    {
        if (close < 2 || text[close - 2] != '[' || text[close - 1] is not (' ' or 'x' or 'X')) return false;
        var lineStart = text.LastIndexOf('\n', close - 2) + 1;
        return TaskPrefix().IsMatch(text.AsSpan(lineStart, close - 2 - lineStart));
    }

    [GeneratedRegex(@"^[ \t>]*(?:[-*+]|[0-9]{1,9}[.)])[ \t]+$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskPrefix();

    /// <summary>
    /// Whether front matter (a first line of "---" up to a line of "---" or "...") is the same in
    /// both texts and ends before <paramref name="firstChangedLine"/>. Any line starting with
    /// "---" or "..." counts as a possible end, which is stricter than Markdig.
    /// </summary>
    private static bool SameFrontMatter(string oldText, int[] oldLineStarts, string text, int[] lineStarts, int firstChangedLine)
    {
        var oldEnd = FrontMatterEnd(oldText, oldLineStarts);
        var newEnd = FrontMatterEnd(text, lineStarts);
        if (oldEnd == -2 && newEnd == -2) return true; // Neither starts with "---".
        return oldEnd == newEnd && oldEnd >= 0 && oldEnd < firstChangedLine;
    }

    /// <summary>-2 if the text doesn't start with "---"; else the first later line that starts with "---" or "...", or -1.</summary>
    private static int FrontMatterEnd(string text, int[] lineStarts)
    {
        if (!text.StartsWith("---", StringComparison.Ordinal)) return -2;
        for (var line = 1; line < lineStarts.Length; line++)
        {
            var at = lineStarts[line];
            if (string.CompareOrdinal(text, at, "---", 0, 3) == 0 || string.CompareOrdinal(text, at, "...", 0, 3) == 0) return line;
        }
        return -1;
    }

    /// <summary>A '\r' on its own ends a line for Markdig; lines here are split at '\n' only.</summary>
    private static bool HasLoneCarriageReturn(string text)
    {
        var at = 0;
        while ((at = text.IndexOf('\r', at)) >= 0)
        {
            if (at + 1 >= text.Length || text[at + 1] != '\n') return true;
            at++;
        }
        return false;
    }

    /// <summary>Where each line starts.</summary>
    private static int[] LineStarts(string text)
    {
        var starts = new List<int>(Math.Max(16, text.Length / 32)) { 0 };
        var at = 0;
        while ((at = text.IndexOf('\n', at)) >= 0) starts.Add(++at);
        return [.. starts];
    }

    /// <summary>The line that <paramref name="offset"/> is on.</summary>
    private static int LineAt(int[] lineStarts, int offset)
    {
        var found = Array.BinarySearch(lineStarts, offset);
        return found >= 0 ? found : ~found - 1;
    }

    /// <summary>The block that <paramref name="line"/> is in.</summary>
    private static int BlockAt(MarkdownSnapshot snapshot, int line)
    {
        int low = 0, high = snapshot._blocks.Length - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (snapshot._blocks[mid].StartLine <= line) low = mid;
            else high = mid - 1;
        }
        return low;
    }

    private static int CommonSuffixLength(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        var max = Math.Min(a.Length, b.Length);
        var n = 0;
        // Compared in chunks from the end, so the common case (a long common end) runs vectorized.
        const int Chunk = 4096;
        while (n < max)
        {
            var size = Math.Min(Chunk, max - n);
            var x = a.Slice(a.Length - n - size, size);
            var y = b.Slice(b.Length - n - size, size);
            if (x.SequenceEqual(y))
            {
                n += size;
                continue;
            }
            var i = size - 1;
            while (i >= 0 && x[i] == y[i]) i--;
            return n + (size - 1 - i);
        }
        return n;
    }
}
