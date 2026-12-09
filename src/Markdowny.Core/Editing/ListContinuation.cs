namespace Markdowny.Core.Editing;

/// <summary>Smart Enter and Tab behavior for Markdown lists and blockquotes.</summary>
public static class ListContinuation
{
    /// <summary>
    /// Handles Enter at the caret. Continues a list item or blockquote on the next line, or ends
    /// the list when the current item is empty. Returns null when default Enter should run.
    /// </summary>
    public static LineEdit? OnEnter(EditorState state)
    {
        if (state.HasSelection) return null;

        var (lineIndex, col) = state.SelectionStart;
        var line = state.Lines[lineIndex];
        var prefix = LinePrefix.Parse(line);
        if (!prefix.IsList && !prefix.IsQuote) return null;
        if (col < prefix.Length) return null;
        // A "list" inside a code block is just code, and "- - -" is a horizontal rule: only a quote
        // around them continues.
        var inFence = IsInCodeFence(state.Lines, lineIndex);
        if (inFence || (prefix.IsList && IsThematicBreak(line)))
        {
            if (!prefix.IsQuote) return null;
            var quote = prefix.Indent + prefix.Quote;
            if (col < quote.Length) return null;
            // In a quoted code block, an empty line keeps the quote so the block isn't cut short.
            if (!inFence && line[quote.Length..].Trim().Length == 0) return null;
            var quoteCaret = new TextPos(lineIndex + 1, quote.Length);
            return LineEdit.ReplaceLines(lineIndex, lineIndex, [line[..col], quote + line[col..].TrimStart()], quoteCaret, quoteCaret);
        }

        var content = line[prefix.Length..];
        if (content.Trim().Length == 0)
        {
            // Empty item: remove its marker. For a nested list item, outdent instead
            // (inside a quote, the nesting is the indent after ">").
            if (prefix.IsList && NestingIndent(prefix).Length > 0)
            {
                var unit = IndentUnit(prefix);
                var outdented = prefix.IsQuote
                    ? prefix.Indent + prefix.Quote + Outdent(prefix.ListIndent, unit) + prefix.Marker
                    : Outdent(prefix.Indent, unit) + prefix.Quote + prefix.ListIndent + prefix.Marker;
                return LineEdit.ReplaceLines(lineIndex, lineIndex, [outdented],
                    new TextPos(lineIndex, outdented.Length), new TextPos(lineIndex, outdented.Length));
            }

            // An empty list item inside a quote stays in the quote; an empty quote line ends the quote.
            var remaining = (prefix.IsList ? prefix.Indent + prefix.Quote : prefix.Indent).TrimEnd();
            return LineEdit.ReplaceLines(lineIndex, lineIndex, [remaining],
                new TextPos(lineIndex, remaining.Length), new TextPos(lineIndex, remaining.Length));
        }

        var before = line[..col];
        var after = line[col..];
        var next = prefix.NextPrefix() + after.TrimStart();
        var caret = new TextPos(lineIndex + 1, prefix.NextPrefix().Length);
        return LineEdit.ReplaceLines(lineIndex, lineIndex, [before, next], caret, caret);
    }

    /// <summary>
    /// Handles Tab / Shift+Tab: indents or outdents list items in the selected lines.
    /// Returns null (default Tab) unless every non-blank selected line is a list item.
    /// </summary>
    public static LineEdit? OnTab(EditorState state, bool outdent)
    {
        var (first, last) = state.SelectedLineRange();
        if (IsInCodeFence(state.Lines, first)) return null;
        var prefixes = new LinePrefix[last - first + 1];
        var anyItem = false;
        for (var i = first; i <= last; i++)
        {
            var line = state.Lines[i];
            prefixes[i - first] = LinePrefix.Parse(line);
            if (line.Trim().Length == 0) continue;
            if (!prefixes[i - first].IsList || IsThematicBreak(line)) return null;
            anyItem = true;
        }
        if (!anyItem) return null;

        var newLines = new List<string>();
        var deltas = new int[last - first + 1];
        for (var i = first; i <= last; i++)
        {
            var line = state.Lines[i];
            var p = prefixes[i - first];
            if (line.Trim().Length == 0 || !p.IsList)
            {
                newLines.Add(line);
                continue;
            }
            // Inside a quote the item is nested by the indent after ">"; indenting before ">"
            // would only move the quote (and four spaces would turn it into a code block).
            var unit = IndentUnit(p);
            var nesting = NestingIndent(p);
            var newNesting = outdent ? Outdent(nesting, unit) : nesting + new string(' ', unit);
            deltas[i - first] = newNesting.Length - nesting.Length;
            newLines.Add(p.IsQuote
                ? p.Indent + p.Quote + newNesting + line[(p.Indent.Length + p.Quote.Length + p.ListIndent.Length)..]
                : newNesting + line[p.Indent.Length..]);
        }

        var start = LineEdit.ShiftCol(state.SelectionStart, first, deltas, state.HasSelection);
        var end = LineEdit.ShiftCol(state.SelectionEnd, first, deltas);
        return LineEdit.ReplaceLines(first, last, newLines, start, end);
    }

    /// <summary>The indentation that nests a list item: after the quote markers inside a quote, else before the marker.</summary>
    private static string NestingIndent(LinePrefix p) => p.IsQuote ? p.ListIndent : p.Indent;

    /// <summary>
    /// A thematic break (horizontal rule): three or more "-", "*" or "_" alone on the line, with
    /// optional spaces, after any quote markers. "- - -" would otherwise look like a list item.
    /// </summary>
    internal static bool IsThematicBreak(string line)
    {
        var i = SkipQuoteMarkers(line);
        var marker = '\0';
        var count = 0;
        for (; i < line.Length; i++)
        {
            var c = line[i];
            if (c is ' ' or '\t') continue;
            if (c is not ('-' or '*' or '_')) return false;
            if (marker == '\0') marker = c;
            else if (c != marker) return false;
            count++;
        }
        return count >= 3;
    }

    /// <summary>
    /// Whether <paramref name="lineIndex"/> is inside a fenced code block (``` or ~~~) opened on an
    /// earlier line. Fences are recognized after any indentation and quote markers; a fence closes
    /// with at least as many of the same character and nothing else on the line.
    /// </summary>
    internal static bool IsInCodeFence(IReadOnlyList<string> lines, int lineIndex)
    {
        var fenceChar = '\0';
        var fenceLength = 0;
        for (var i = 0; i < lineIndex; i++)
        {
            var line = lines[i];
            var start = SkipQuoteMarkers(line);
            var listPrefix = LinePrefix.Parse(line);
            // A fence can open on a list item's first line ("- ```").
            if (listPrefix.IsList) start = Math.Max(start, listPrefix.Length);
            if (start >= line.Length || line[start] is not ('`' or '~')) continue;
            var c = line[start];
            var run = start;
            while (run < line.Length && line[run] == c) run++;
            var length = run - start;
            if (length < 3) continue;
            if (fenceChar == '\0')
            {
                // A backtick fence's info string can't contain a backtick.
                if (c == '`' && line.AsSpan(run).Contains('`')) continue;
                fenceChar = c;
                fenceLength = length;
            }
            else if (c == fenceChar && length >= fenceLength && line.AsSpan(run).Trim().IsEmpty)
            {
                fenceChar = '\0';
            }
        }
        return fenceChar != '\0';
    }

    private static int SkipQuoteMarkers(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] is ' ' or '\t' or '>') i++;
        return i;
    }

    /// <summary>Nested items must be indented to the parent's content: 2 for "- ", 3 for "1. ".</summary>
    private static int IndentUnit(LinePrefix p) =>
        p.Kind == ListMarkerKind.Numbered ? Math.Max(3, p.Marker.Length) : 2;

    private static string Outdent(string indent, int unit)
    {
        if (indent.StartsWith('\t')) return indent[1..];
        var remove = Math.Min(unit, indent.Length - indent.TrimStart(' ').Length);
        return indent[remove..];
    }
}
