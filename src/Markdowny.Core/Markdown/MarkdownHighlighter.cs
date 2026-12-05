using System.Buffers;
using System.Text.RegularExpressions;

namespace Markdowny.Core.Markdown;

/// <summary>What a highlighted piece of Markdown source is; the editor maps each kind to a color.</summary>
public enum MarkdownTokenKind : byte
{
    /// <summary>Plain text (default color; may still carry a style such as bold).</summary>
    Text,
    /// <summary>Markdown punctuation: emphasis markers, brackets, quote markers, fences, table pipes.</summary>
    Syntax,
    Heading,
    ListMarker,
    Quote,
    Code,
    Link,
    Url,
    Html,
    Comment,
    FrontMatter,
    Strikethrough,
}

[Flags]
public enum MarkdownTextStyle : byte
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
}

/// <summary>A highlighted range within one line (columns are 0-based character offsets).</summary>
public readonly record struct MarkdownSpan(int Line, int Start, int Length, MarkdownTokenKind Kind, MarkdownTextStyle Style);

/// <summary>Multi-line constructs that change how the following lines are read.</summary>
public enum MarkdownBlock : byte
{
    None,
    FrontMatter,
    FencedCode,
    HtmlComment,
}

/// <summary>The block a line starts in, carried from one line to the next.</summary>
public readonly record struct MarkdownBlockState(MarkdownBlock Block, char FenceChar = '\0', int FenceLength = 0)
{
    public static MarkdownBlockState Initial => default;
}

/// <summary>
/// A fast, line-based Markdown highlighter for the editor. It is not a full CommonMark parser:
/// it recognizes what matters for reading the source (headings, emphasis, code, links, lists,
/// quotes, tables, front matter) and is cheap enough to run on every redraw of the visible lines.
/// </summary>
public static partial class MarkdownHighlighter
{
    /// <summary>Emphasis matching is skipped on longer lines to keep redraws fast.</summary>
    private const int MaxInlineLength = 4000;

    /// <summary>Replaces emphasis delimiters that already matched.</summary>
    private const char UsedDelimiter = '\u0001';

    private enum LineType : byte { Normal, FrontMatter, Fence, Code, Comment }

    /// <summary>Returns the block state after <paramref name="line"/> (document line <paramref name="lineIndex"/>).</summary>
    public static MarkdownBlockState Advance(MarkdownBlockState state, string line, int lineIndex)
    {
        Classify(ref state, line, lineIndex);
        return state;
    }

    /// <summary>
    /// Highlights consecutive document lines. <paramref name="firstLineIndex"/> is the document
    /// line of <c>lines[0]</c> (or -1 if unknown), and <paramref name="state"/> the block state
    /// that line starts in. Spans are added to <paramref name="output"/> in order and do not overlap.
    /// </summary>
    public static void Highlight(ReadOnlySpan<string> lines, int firstLineIndex, MarkdownBlockState state, List<MarkdownSpan> output)
    {
        if (lines.IsEmpty) return;

        var types = new LineType[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            types[i] = Classify(ref state, lines[i], firstLineIndex < 0 ? -1 : firstLineIndex + i);
        }

        var tableRows = FindTableRows(lines, types);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;
            switch (types[i])
            {
                case LineType.FrontMatter:
                    output.Add(new MarkdownSpan(i, 0, line.Length, MarkdownTokenKind.FrontMatter, MarkdownTextStyle.None));
                    continue;
                case LineType.Fence:
                    output.Add(new MarkdownSpan(i, 0, line.Length, MarkdownTokenKind.Syntax, MarkdownTextStyle.None));
                    continue;
                case LineType.Code:
                    output.Add(new MarkdownSpan(i, 0, line.Length, MarkdownTokenKind.Code, MarkdownTextStyle.None));
                    continue;
                case LineType.Comment:
                    output.Add(new MarkdownSpan(i, 0, line.Length, MarkdownTokenKind.Comment, MarkdownTextStyle.None));
                    continue;
            }

            var previous = i > 0 && types[i - 1] == LineType.Normal ? lines[i - 1] : null;
            var next = i + 1 < lines.Length && types[i + 1] == LineType.Normal ? lines[i + 1] : null;
            HighlightLine(i, line, previous, next, tableRows[i], output);
        }
    }

    // ---------- Blocks ----------

    private static LineType Classify(ref MarkdownBlockState state, string line, int lineIndex)
    {
        switch (state.Block)
        {
            case MarkdownBlock.FrontMatter:
                var trimmed = line.TrimEnd();
                if (trimmed is "---" or "...") state = MarkdownBlockState.Initial;
                return LineType.FrontMatter;

            case MarkdownBlock.FencedCode:
                if (IsClosingFence(line, state)) state = MarkdownBlockState.Initial;
                return state.Block == MarkdownBlock.FencedCode ? LineType.Code : LineType.Fence;

            case MarkdownBlock.HtmlComment:
                if (line.Contains("-->", StringComparison.Ordinal)) state = MarkdownBlockState.Initial;
                return LineType.Comment;
        }

        if (lineIndex == 0 && line.TrimEnd() == "---")
        {
            state = new MarkdownBlockState(MarkdownBlock.FrontMatter);
            return LineType.FrontMatter;
        }

        var content = StripQuotePrefix(line).TrimStart(" \t");
        if (TryOpenFence(content, out var fenceChar, out var fenceLength))
        {
            state = new MarkdownBlockState(MarkdownBlock.FencedCode, fenceChar, fenceLength);
            return LineType.Fence;
        }

        if (content.StartsWith("<!--", StringComparison.Ordinal))
        {
            if (!content[4..].Contains("-->", StringComparison.Ordinal))
            {
                state = new MarkdownBlockState(MarkdownBlock.HtmlComment);
            }
            return LineType.Comment;
        }
        return LineType.Normal;
    }

    private static ReadOnlySpan<char> StripQuotePrefix(ReadOnlySpan<char> line)
    {
        while (true)
        {
            var trimmed = line.TrimStart(' ');
            if (trimmed.IsEmpty || trimmed[0] != '>') return line;
            line = trimmed[1..];
        }
    }

    private static bool TryOpenFence(ReadOnlySpan<char> content, out char fenceChar, out int length)
    {
        fenceChar = '\0';
        length = 0;
        if (content.IsEmpty || (content[0] != '`' && content[0] != '~')) return false;
        var c = content[0];
        var n = 0;
        while (n < content.Length && content[n] == c) n++;
        if (n < 3) return false;
        // A backtick fence's info string can't contain backticks (that would be inline code).
        if (c == '`' && content[n..].Contains('`')) return false;
        fenceChar = c;
        length = n;
        return true;
    }

    private static bool IsClosingFence(string line, MarkdownBlockState state)
    {
        var content = StripQuotePrefix(line).Trim();
        if (content.Length < state.FenceLength) return false;
        foreach (var c in content)
        {
            if (c != state.FenceChar) return false;
        }
        return true;
    }

    /// <summary>Marks the lines that belong to a table: a header, a delimiter row, and the rows below it.</summary>
    private static bool[] FindTableRows(ReadOnlySpan<string> lines, LineType[] types)
    {
        var rows = new bool[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            if (types[i] != LineType.Normal) continue;
            // Rows written with a leading pipe count even when the delimiter row is scrolled out of view.
            if (lines[i].AsSpan().TrimStart().StartsWith("|")) rows[i] = true;
            if (!IsDelimiterRow(lines[i])) continue;
            rows[i] = true;
            if (i > 0 && types[i - 1] == LineType.Normal && lines[i - 1].Contains('|')) rows[i - 1] = true;
            for (var j = i + 1; j < lines.Length && types[j] == LineType.Normal && lines[j].Contains('|') && !string.IsNullOrWhiteSpace(lines[j]); j++)
            {
                rows[j] = true;
            }
        }
        return rows;
    }

    private static bool IsDelimiterRow(string line) => line.Contains('|') && line.Contains('-') && DelimiterRowRegex().IsMatch(line);

    // ---------- One line ----------

    private static void HighlightLine(int lineNumber, string line, string? previous, string? next, bool isTableRow, List<MarkdownSpan> output)
    {
        var kinds = ArrayPool<MarkdownTokenKind>.Shared.Rent(line.Length);
        var styles = ArrayPool<MarkdownTextStyle>.Shared.Rent(line.Length);
        var claimed = ArrayPool<bool>.Shared.Rent(line.Length);
        try
        {
            Array.Clear(kinds, 0, line.Length);
            Array.Clear(styles, 0, line.Length);
            Array.Clear(claimed, 0, line.Length);
            var buffer = new LineBuffer(line, kinds, styles, claimed);
            ParseBlockLine(ref buffer, line, previous, next, isTableRow);
            EmitRuns(lineNumber, line.Length, kinds, styles, output);
        }
        finally
        {
            ArrayPool<MarkdownTokenKind>.Shared.Return(kinds);
            ArrayPool<MarkdownTextStyle>.Shared.Return(styles);
            ArrayPool<bool>.Shared.Return(claimed);
        }
    }

    private static void ParseBlockLine(ref LineBuffer b, string line, string? previous, string? next, bool isTableRow)
    {
        var pos = 0;
        var baseKind = MarkdownTokenKind.Text;

        // Quote markers, possibly nested: "> > text".
        while (true)
        {
            var p = SkipSpaces(line, pos, 3);
            if (p >= line.Length || line[p] != '>') break;
            b.Set(p, 1, MarkdownTokenKind.Syntax);
            pos = p + 1;
            if (pos < line.Length && line[pos] == ' ') pos++;
            baseKind = MarkdownTokenKind.Quote;
        }
        var rest = line.AsSpan(pos);

        // Horizontal rule ("---", "* * *"), or the underline of a setext heading.
        if (ThematicBreakRegex().IsMatch(rest) || (SetextEqualsRegex().IsMatch(rest) && IsParagraphLine(previous)))
        {
            b.Set(pos, line.Length - pos, MarkdownTokenKind.Syntax);
            return;
        }

        // ATX heading: "## Title ##".
        var hashStart = SkipSpaces(line, pos, 3);
        var hashes = 0;
        while (hashStart + hashes < line.Length && line[hashStart + hashes] == '#') hashes++;
        if (hashes is >= 1 and <= 6 && (hashStart + hashes == line.Length || line[hashStart + hashes] is ' ' or '\t'))
        {
            b.Set(hashStart, hashes, MarkdownTokenKind.Syntax);
            var end = line.Length;
            var closing = line.AsSpan(0, end).TrimEnd();
            var c = closing.Length;
            while (c > hashStart + hashes && closing[c - 1] == '#') c--;
            if (c < closing.Length && c > hashStart + hashes && closing[c - 1] is ' ' or '\t')
            {
                b.Set(c, closing.Length - c, MarkdownTokenKind.Syntax);
                end = c;
            }
            b.Fill(hashStart + hashes, end, MarkdownTokenKind.Heading, MarkdownTextStyle.Bold);
            ParseInline(ref b, hashStart + hashes, end);
            return;
        }

        // Link reference definition: "[label]: https://example.com".
        // Footnote definitions ("[^1]: text") keep their text as ordinary Markdown.
        var definition = LinkDefinitionRegex().Match(line, pos);
        if (definition.Success)
        {
            var label = definition.Groups["label"];
            b.Set(label.Index - 1, 1, MarkdownTokenKind.Syntax);
            b.Set(label.Index, label.Length, MarkdownTokenKind.Link);
            b.Set(label.Index + label.Length, 2, MarkdownTokenKind.Syntax);
            b.Claim(label.Index - 1, label.Length + 3);
            if (!label.Value.StartsWith('^'))
            {
                var url = definition.Groups["url"];
                b.Set(url.Index, url.Length, MarkdownTokenKind.Url);
                return;
            }
            pos = label.Index + label.Length + 2;
        }

        // List item marker, then an optional task box.
        var list = definition.Success ? Match.Empty : ListMarkerRegex().Match(line, pos);
        if (list.Success)
        {
            var marker = list.Groups["marker"];
            b.Set(marker.Index, marker.Length, MarkdownTokenKind.ListMarker);
            pos = list.Index + list.Length;
            var task = TaskBoxRegex().Match(line, pos);
            if (task.Success)
            {
                b.Set(task.Index, 3, MarkdownTokenKind.ListMarker);
                pos = task.Index + task.Length;
            }
        }
        else if (baseKind == MarkdownTokenKind.Text && !isTableRow && IsParagraphLine(line) && next is not null && IsSetextUnderline(next))
        {
            // The text line above a setext underline is a heading.
            baseKind = MarkdownTokenKind.Heading;
            b.Fill(pos, line.Length, baseKind, MarkdownTextStyle.Bold);
        }

        if (baseKind != MarkdownTokenKind.Heading) b.Fill(pos, line.Length, baseKind, MarkdownTextStyle.None);

        if (isTableRow)
        {
            if (IsDelimiterRow(line))
            {
                b.Set(pos, line.Length - pos, MarkdownTokenKind.Syntax);
                return;
            }
            for (var i = pos; i < line.Length; i++)
            {
                if (line[i] == '\\') { i++; continue; }
                if (line[i] == '|')
                {
                    b.Set(i, 1, MarkdownTokenKind.Syntax);
                    b.Claimed[i] = true;
                }
            }
        }

        ParseInline(ref b, pos, line.Length);
    }

    /// <summary>A line that could be the text of a setext heading (not a list, quote, heading, or rule).</summary>
    private static bool IsParagraphLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;
        var span = line.AsSpan();
        var indent = span.Length - span.TrimStart(' ').Length;
        if (indent > 3) return false;
        var t = span.TrimStart(' ');
        if (t[0] is '>' or '#' or '|' or '<') return false;
        if (ListMarkerRegex().IsMatch(line)) return false;
        if (ThematicBreakRegex().IsMatch(span) || SetextEqualsRegex().IsMatch(span)) return false;
        return !t.StartsWith("```") && !t.StartsWith("~~~");
    }

    private static bool IsSetextUnderline(string line) =>
        SetextEqualsRegex().IsMatch(line) || SetextDashesRegex().IsMatch(line);

    // ---------- Inline ----------

    private static void ParseInline(ref LineBuffer b, int start, int end)
    {
        if (start >= end) return;
        var line = b.Line;

        // 1. Backslash escapes and code spans, left to right (code spans take precedence).
        for (var i = start; i < end;)
        {
            if (b.Claimed[i]) { i++; continue; }
            var c = line[i];
            if (c == '\\' && i + 1 < end && IsAsciiPunctuation(line[i + 1]))
            {
                b.Set(i, 1, MarkdownTokenKind.Syntax);
                b.Claim(i, 2);
                i += 2;
                continue;
            }
            if (c == '`')
            {
                var n = Run(line, i, end, '`');
                var close = FindBacktickRun(line, i + n, end, n);
                if (close >= 0)
                {
                    b.Set(i, n, MarkdownTokenKind.Syntax);
                    b.Set(i + n, close - (i + n), MarkdownTokenKind.Code);
                    b.Set(close, n, MarkdownTokenKind.Syntax);
                    b.Claim(i, close + n - i);
                    i = close + n;
                    continue;
                }
                i += n;
                continue;
            }
            i++;
        }

        // 2. HTML comments, autolinks, and tags.
        foreach (var match in InlineHtmlRegex().EnumerateMatches(line.AsSpan(start, end - start)))
        {
            var index = start + match.Index;
            if (b.AnyClaimed(index, match.Length)) continue;
            var html = line.AsSpan(index, match.Length);
            if (html.StartsWith("<!--"))
            {
                b.Set(index, match.Length, MarkdownTokenKind.Comment);
            }
            else if (AutolinkRegex().IsMatch(html))
            {
                b.Set(index, 1, MarkdownTokenKind.Syntax);
                b.Set(index + 1, match.Length - 2, MarkdownTokenKind.Url, MarkdownTextStyle.Underline);
                b.Set(index + match.Length - 1, 1, MarkdownTokenKind.Syntax);
            }
            else
            {
                b.Set(index, match.Length, MarkdownTokenKind.Html);
            }
            b.Claim(index, match.Length);
        }

        // 3. Links, images, and footnote references.
        for (var i = start; i < end; i++)
        {
            if (line[i] != '[' || b.Claimed[i]) continue;
            var close = FindClosing(b, i, end, '[', ']');
            if (close < 0) continue;

            var bang = i > start && line[i - 1] == '!' && !b.Claimed[i - 1] ? i - 1 : -1;
            if (close > i + 1 && line[i + 1] == '^')
            {
                b.Set(i, close - i + 1, MarkdownTokenKind.Link);
                b.Claim(i, close - i + 1);
                i = close;
                continue;
            }
            if (close + 1 < end && line[close + 1] == '(')
            {
                var paren = FindClosing(b, close + 1, end, '(', ')');
                if (paren < 0) continue;
                if (bang >= 0) { b.Set(bang, 1, MarkdownTokenKind.Syntax); b.Claim(bang, 1); }
                MarkLinkText(ref b, i, close);
                b.Set(close + 1, 1, MarkdownTokenKind.Syntax);
                b.Set(close + 2, paren - close - 2, MarkdownTokenKind.Url);
                b.Set(paren, 1, MarkdownTokenKind.Syntax);
                b.Claim(close + 1, paren - close);
                i = paren;
                continue;
            }
            if (close + 1 < end && line[close + 1] == '[')
            {
                var refClose = FindClosing(b, close + 1, end, '[', ']');
                if (refClose < 0) continue;
                if (bang >= 0) { b.Set(bang, 1, MarkdownTokenKind.Syntax); b.Claim(bang, 1); }
                MarkLinkText(ref b, i, close);
                b.Set(close + 1, 1, MarkdownTokenKind.Syntax);
                b.Set(close + 2, refClose - close - 2, MarkdownTokenKind.Url);
                b.Set(refClose, 1, MarkdownTokenKind.Syntax);
                b.Claim(close + 1, refClose - close);
                i = refClose;
            }
        }

        // 4. Bare URLs.
        foreach (var match in BareUrlRegex().EnumerateMatches(line.AsSpan(start, end - start)))
        {
            var index = start + match.Index;
            var length = match.Length;
            while (length > 0 && line[index + length - 1] is '.' or ',' or ':' or ';' or '!' or '?' or '\'' or '"' or ')' or '*' or '_' or '~')
            {
                length--;
            }
            if (length == 0 || b.AnyClaimed(index, length)) continue;
            b.Set(index, length, MarkdownTokenKind.Link, MarkdownTextStyle.Underline);
            b.Claim(index, length);
        }

        // 5. Emphasis and strikethrough, matched on a copy where claimed text can't act as a delimiter.
        if (end - start > MaxInlineLength) return;
        var masked = new char[end - start];
        for (var i = start; i < end; i++) masked[i - start] = b.Claimed[i] ? 'a' : line[i];
        var text = new string(masked);
        ApplyDelimited(ref b, ref text, start, TripleStarRegex(), 3, MarkdownTextStyle.Bold | MarkdownTextStyle.Italic, null);
        ApplyDelimited(ref b, ref text, start, DoubleStarRegex(), 2, MarkdownTextStyle.Bold, null);
        ApplyDelimited(ref b, ref text, start, DoubleUnderscoreRegex(), 2, MarkdownTextStyle.Bold, null);
        ApplyDelimited(ref b, ref text, start, SingleStarRegex(), 1, MarkdownTextStyle.Italic, null);
        ApplyDelimited(ref b, ref text, start, SingleUnderscoreRegex(), 1, MarkdownTextStyle.Italic, null);
        ApplyDelimited(ref b, ref text, start, StrikethroughRegex(), 2, MarkdownTextStyle.None, MarkdownTokenKind.Strikethrough);
    }

    private static void MarkLinkText(ref LineBuffer b, int open, int close)
    {
        b.Set(open, 1, MarkdownTokenKind.Syntax);
        b.Claim(open, 1);
        for (var k = open + 1; k < close; k++)
        {
            if (!b.Claimed[k]) b.Kinds[k] = MarkdownTokenKind.Link;
        }
        b.Set(close, 1, MarkdownTokenKind.Syntax);
        b.Claim(close, 1);
    }

    private static void ApplyDelimited(ref LineBuffer b, ref string text, int offset, Regex regex, int delimiter, MarkdownTextStyle style, MarkdownTokenKind? kind)
    {
        var chars = text.ToCharArray();
        var changed = false;
        foreach (var match in regex.EnumerateMatches(text))
        {
            var open = offset + match.Index;
            var close = open + match.Length - delimiter;
            b.Set(open, delimiter, MarkdownTokenKind.Syntax);
            b.Set(close, delimiter, MarkdownTokenKind.Syntax);
            for (var k = open + delimiter; k < close; k++)
            {
                b.Styles[k] |= style;
                if (kind is { } k2 && !b.Claimed[k]) b.Kinds[k] = k2;
            }
            // Used delimiters must not pair up again with the next pattern. The mask is punctuation-like
            // (not a letter), so "**_x_**" still sees the underscores at word boundaries.
            for (var k = 0; k < delimiter; k++)
            {
                chars[match.Index + k] = UsedDelimiter;
                chars[match.Index + match.Length - 1 - k] = UsedDelimiter;
            }
            changed = true;
        }
        if (changed) text = new string(chars);
    }

    private static int FindClosing(in LineBuffer b, int open, int end, char openChar, char closeChar)
    {
        var depth = 0;
        for (var i = open; i < end; i++)
        {
            if (b.Claimed[i]) continue;
            var c = b.Line[i];
            if (c == '\\') { i++; continue; }
            if (c == openChar) depth++;
            else if (c == closeChar && --depth == 0) return i;
        }
        return -1;
    }

    private static int FindBacktickRun(string line, int from, int end, int length)
    {
        for (var i = from; i < end;)
        {
            if (line[i] != '`') { i++; continue; }
            var n = Run(line, i, end, '`');
            if (n == length) return i;
            i += n;
        }
        return -1;
    }

    private static int Run(string line, int from, int end, char c)
    {
        var n = 0;
        while (from + n < end && line[from + n] == c) n++;
        return n;
    }

    private static int SkipSpaces(string line, int pos, int max)
    {
        var n = 0;
        while (pos < line.Length && line[pos] == ' ' && n < max) { pos++; n++; }
        return pos;
    }

    private static bool IsAsciiPunctuation(char c) => c is >= '!' and <= '/' or >= ':' and <= '@' or >= '[' and <= '`' or >= '{' and <= '~';

    private static void EmitRuns(int lineNumber, int length, MarkdownTokenKind[] kinds, MarkdownTextStyle[] styles, List<MarkdownSpan> output)
    {
        var runStart = 0;
        for (var i = 1; i <= length; i++)
        {
            if (i < length && kinds[i] == kinds[runStart] && styles[i] == styles[runStart]) continue;
            if (kinds[runStart] != MarkdownTokenKind.Text || styles[runStart] != MarkdownTextStyle.None)
            {
                output.Add(new MarkdownSpan(lineNumber, runStart, i - runStart, kinds[runStart], styles[runStart]));
            }
            runStart = i;
        }
    }

    /// <summary>Per-character kinds and styles for one line, plus which characters are taken.</summary>
    private readonly ref struct LineBuffer(string line, MarkdownTokenKind[] kinds, MarkdownTextStyle[] styles, bool[] claimed)
    {
        public string Line { get; } = line;
        public MarkdownTokenKind[] Kinds { get; } = kinds;
        public MarkdownTextStyle[] Styles { get; } = styles;
        public bool[] Claimed { get; } = claimed;

        public void Set(int start, int length, MarkdownTokenKind kind, MarkdownTextStyle style = MarkdownTextStyle.None)
        {
            var end = Math.Min(Line.Length, start + length);
            for (var i = Math.Max(0, start); i < end; i++)
            {
                Kinds[i] = kind;
                Styles[i] |= style;
            }
        }

        /// <summary>Sets the kind and style of characters not yet claimed by an earlier rule.</summary>
        public void Fill(int start, int end, MarkdownTokenKind kind, MarkdownTextStyle style)
        {
            for (var i = start; i < end; i++)
            {
                if (Claimed[i] || Kinds[i] == MarkdownTokenKind.Syntax) continue;
                Kinds[i] = kind;
                Styles[i] |= style;
            }
        }

        public void Claim(int start, int length)
        {
            var end = Math.Min(Line.Length, start + length);
            for (var i = Math.Max(0, start); i < end; i++) Claimed[i] = true;
        }

        public bool AnyClaimed(int start, int length)
        {
            for (var i = start; i < start + length; i++)
            {
                if (Claimed[i]) return true;
            }
            return false;
        }
    }

    // ---------- Patterns ----------

    [GeneratedRegex(@"^ {0,3}([-*_])(?:[ \t]*\1){2,}[ \t]*$")]
    private static partial Regex ThematicBreakRegex();

    [GeneratedRegex(@"^ {0,3}=+[ \t]*$")]
    private static partial Regex SetextEqualsRegex();

    [GeneratedRegex(@"^ {0,3}-+[ \t]*$")]
    private static partial Regex SetextDashesRegex();

    [GeneratedRegex(@"^[ \t]*\|?[ \t]*:?-+:?[ \t]*(\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$")]
    private static partial Regex DelimiterRowRegex();

    [GeneratedRegex(@"\G {0,3}\[(?<label>[^\]]+)\]:[ \t]*(?<url>\S+)")]
    private static partial Regex LinkDefinitionRegex();

    [GeneratedRegex(@"\G[ \t]*(?<marker>[-+*]|\d{1,9}[.)])(?:[ \t]+|$)")]
    private static partial Regex ListMarkerRegex();

    [GeneratedRegex(@"\G\[[ xX]\](?=[ \t]|$)")]
    private static partial Regex TaskBoxRegex();

    [GeneratedRegex(@"<!--.*?-->|</?[A-Za-z][A-Za-z0-9-]*(?:\s[^<>]*)?/?>|<[A-Za-z][A-Za-z0-9+.-]{1,31}:[^\s<>]*>")]
    private static partial Regex InlineHtmlRegex();

    [GeneratedRegex(@"^<[A-Za-z][A-Za-z0-9+.-]{1,31}:[^\s<>]*>$")]
    private static partial Regex AutolinkRegex();

    [GeneratedRegex(@"(?<![\w/@.])(?:https?://|www\.)[^\s<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex BareUrlRegex();

    [GeneratedRegex(@"\*\*\*(?!\s)(.+?)(?<!\s)\*\*\*")]
    private static partial Regex TripleStarRegex();

    [GeneratedRegex(@"\*\*(?![\s*])(.+?)(?<![\s*])\*\*")]
    private static partial Regex DoubleStarRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])__(?![\s_])(.+?)(?<![\s_])__(?![\p{L}\p{N}_])")]
    private static partial Regex DoubleUnderscoreRegex();

    [GeneratedRegex(@"(?<!\*)\*(?![\s*])(.+?)(?<![\s*])\*(?!\*)")]
    private static partial Regex SingleStarRegex();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_])_(?![\s_])(.+?)(?<![\s_])_(?![\p{L}\p{N}_])")]
    private static partial Regex SingleUnderscoreRegex();

    [GeneratedRegex(@"~~(?![\s~])(.+?)(?<![\s~])~~")]
    private static partial Regex StrikethroughRegex();
}
