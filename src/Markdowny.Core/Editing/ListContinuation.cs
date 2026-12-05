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

        var content = line[prefix.Length..];
        if (content.Trim().Length == 0)
        {
            // Empty item: remove its marker. For a nested list item, outdent instead.
            if (prefix.IsList && prefix.Indent.Length > 0)
            {
                var outdented = Outdent(prefix.Indent, IndentUnit(prefix)) + prefix.Quote + prefix.ListIndent + prefix.Marker;
                return LineEdit.ReplaceLines(state, lineIndex, lineIndex, [outdented],
                    new TextPos(lineIndex, outdented.Length), new TextPos(lineIndex, outdented.Length));
            }

            // An empty list item inside a quote stays in the quote; an empty quote line ends the quote.
            var remaining = (prefix.IsList ? prefix.Indent + prefix.Quote : prefix.Indent).TrimEnd();
            return LineEdit.ReplaceLines(state, lineIndex, lineIndex, [remaining],
                new TextPos(lineIndex, remaining.Length), new TextPos(lineIndex, remaining.Length));
        }

        var before = line[..col];
        var after = line[col..];
        var next = prefix.NextPrefix() + after.TrimStart();
        var caret = new TextPos(lineIndex + 1, prefix.NextPrefix().Length);
        return LineEdit.ReplaceLines(state, lineIndex, lineIndex, [before, next], caret, caret);
    }

    /// <summary>
    /// Handles Tab / Shift+Tab: indents or outdents list items in the selected lines.
    /// Returns null (default Tab) unless every non-blank selected line is a list item.
    /// </summary>
    public static LineEdit? OnTab(EditorState state, bool outdent)
    {
        var (first, last) = state.SelectedLineRange();
        var prefixes = new LinePrefix[last - first + 1];
        var anyItem = false;
        for (var i = first; i <= last; i++)
        {
            var line = state.Lines[i];
            prefixes[i - first] = LinePrefix.Parse(line);
            if (line.Trim().Length == 0) continue;
            if (!prefixes[i - first].IsList) return null;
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
            var unit = IndentUnit(p);
            var newIndent = outdent ? Outdent(p.Indent, unit) : p.Indent + new string(' ', unit);
            deltas[i - first] = newIndent.Length - p.Indent.Length;
            newLines.Add(newIndent + line[p.Indent.Length..]);
        }

        var start = Shift(state.SelectionStart, first, deltas, state.HasSelection);
        var end = Shift(state.SelectionEnd, first, deltas);
        return LineEdit.ReplaceLines(state, first, last, newLines, start, end);
    }

    private static TextPos Shift(TextPos pos, int first, int[] deltas, bool keepLineStart = false)
    {
        var i = pos.Line - first;
        if (i < 0 || i >= deltas.Length) return pos;
        // A selection that starts at the beginning of a line keeps including the whole line.
        if (keepLineStart && pos.Col == 0) return pos;
        return pos with { Col = Math.Max(0, pos.Col + deltas[i]) };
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
