namespace Markdowny.Core.Editing;

public enum InlineStyle
{
    Bold,
    Italic,
    Strikethrough,
    Code,
}

public enum BlockStyle
{
    Quote,
    BulletList,
    NumberedList,
    TaskList,
}

/// <summary>
/// Markdown formatting commands. Each takes an <see cref="EditorState"/> and returns the
/// <see cref="LineEdit"/> to apply, or null when there is nothing to do.
/// </summary>
public static class MarkdownFormatter
{
    public static string MarkerFor(InlineStyle style) => style switch
    {
        InlineStyle.Bold => "**",
        InlineStyle.Italic => "*",
        InlineStyle.Strikethrough => "~~",
        InlineStyle.Code => "`",
        _ => throw new ArgumentOutOfRangeException(nameof(style)),
    };

    /// <summary>
    /// Toggles bold/italic/strikethrough/code around the selection, or around the word at the
    /// caret. With no word at the caret, inserts an empty marker pair with the caret inside.
    /// </summary>
    public static LineEdit? ToggleInline(EditorState state, InlineStyle style)
    {
        var marker = MarkerFor(style);
        if (!state.IsSingleLine) return WrapMultiLine(state, marker);

        var lineIndex = state.SelectionStart.Line;
        var line = state.Lines[lineIndex];
        var s = state.SelectionStart.Col;
        var e = state.SelectionEnd.Col;

        if (!state.HasSelection)
        {
            (s, e) = WordAt(line, s);
            if (s == e)
            {
                // Inside an empty pair ("**|**"): remove it.
                if (HasMarkerAround(line, s, s, marker, style))
                {
                    var removed = line.Remove(s, marker.Length).Remove(s - marker.Length, marker.Length);
                    var pos = new TextPos(lineIndex, s - marker.Length);
                    return LineEdit.ReplaceLines(state, lineIndex, lineIndex, [removed], pos, pos);
                }
                var inserted = line.Insert(s, marker + marker);
                var caret = new TextPos(lineIndex, s + marker.Length);
                return LineEdit.ReplaceLines(state, lineIndex, lineIndex, [inserted], caret, caret);
            }
        }

        // Already wrapped just outside the range: unwrap.
        if (HasMarkerAround(line, s, e, marker, style))
        {
            var unwrapped = line.Remove(e, marker.Length).Remove(s - marker.Length, marker.Length);
            return Select(state, lineIndex, unwrapped, s - marker.Length, e - marker.Length);
        }

        // Selection includes the markers: unwrap the inside.
        var selected = line[s..e];
        if (selected.Length >= marker.Length * 2 && selected.StartsWith(marker, StringComparison.Ordinal)
            && selected.EndsWith(marker, StringComparison.Ordinal) && IsExactRun(selected, marker, style))
        {
            var inner = selected[marker.Length..^marker.Length];
            var newLine = line[..s] + inner + line[e..];
            return Select(state, lineIndex, newLine, s, s + inner.Length);
        }

        var wrapped = line[..s] + marker + selected + marker + line[e..];
        return Select(state, lineIndex, wrapped, s + marker.Length, e + marker.Length);
    }

    /// <summary>Sets the heading level (1-6) of the selected lines; the same level again removes it. 0 removes headings.</summary>
    public static LineEdit SetHeading(EditorState state, int level)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, 6);

        var (first, last) = state.SelectedLineRange();
        var currentLevel = HeadingLevel(state.Lines[first]);
        var newLevel = currentLevel == level ? 0 : level;
        var newPrefix = newLevel > 0 ? new string('#', newLevel) + " " : string.Empty;

        var newLines = new List<string>();
        var deltas = new int[last - first + 1];
        for (var i = first; i <= last; i++)
        {
            var line = state.Lines[i];
            var oldPrefixLength = HeadingPrefixLength(line);
            var content = line[oldPrefixLength..];
            var newLine = content.Length == 0 && newLevel > 0 && first != last ? line : newPrefix + content;
            deltas[i - first] = newLine.Length - line.Length;
            newLines.Add(newLine);
        }

        return LineEdit.ReplaceLines(state, first, last, newLines,
            ShiftCol(state.SelectionStart, first, deltas, state.HasSelection), ShiftCol(state.SelectionEnd, first, deltas));
    }

    /// <summary>Toggles a quote or list marker on the selected lines (numbered lists are renumbered).</summary>
    public static LineEdit ToggleBlock(EditorState state, BlockStyle style)
    {
        var (first, last) = state.SelectedLineRange();
        var prefixes = Enumerable.Range(first, last - first + 1).Select(i => LinePrefix.Parse(state.Lines[i])).ToArray();
        bool IsBlank(int i) => state.Lines[i].Trim().Length == 0;

        var allHave = true;
        var anyNonBlank = false;
        for (var i = first; i <= last; i++)
        {
            if (IsBlank(i) && first != last) continue;
            anyNonBlank = true;
            if (!HasStyle(prefixes[i - first], style)) allHave = false;
        }
        if (!anyNonBlank) allHave = false;

        var newLines = new List<string>();
        var deltas = new int[last - first + 1];
        var number = 1;
        for (var i = first; i <= last; i++)
        {
            var line = state.Lines[i];
            var p = prefixes[i - first];
            string newLine;
            if (IsBlank(i) && first != last)
            {
                newLine = style == BlockStyle.Quote && !allHave ? ">" : line;
            }
            else if (style == BlockStyle.Quote)
            {
                newLine = allHave ? RemoveQuote(line, p) : p.Indent + "> " + line[p.Indent.Length..];
            }
            else
            {
                var content = line[(p.Indent.Length + p.Quote.Length + p.ListIndent.Length + p.Marker.Length)..];
                var keep = p.Indent + p.Quote + p.ListIndent;
                newLine = allHave
                    ? keep + content
                    : keep + style switch
                    {
                        BlockStyle.BulletList => "- ",
                        BlockStyle.TaskList => "- [ ] ",
                        BlockStyle.NumberedList => $"{number++}. ",
                        _ => string.Empty,
                    } + content;
            }
            deltas[i - first] = newLine.Length - line.Length;
            newLines.Add(newLine);
        }

        return LineEdit.ReplaceLines(state, first, last, newLines,
            ShiftCol(state.SelectionStart, first, deltas, state.HasSelection), ShiftCol(state.SelectionEnd, first, deltas));
    }

    /// <summary>
    /// Inserts a link or image. Selected text becomes the label and "url" is selected for typing;
    /// a selected URL becomes the target and the caret goes into the label.
    /// </summary>
    public static LineEdit? InsertLink(EditorState state, bool image = false)
    {
        if (!state.IsSingleLine) return null;
        var lineIndex = state.SelectionStart.Line;
        var line = state.Lines[lineIndex];
        var s = state.SelectionStart.Col;
        var e = state.SelectionEnd.Col;
        var selected = line[s..e];
        var bang = image ? "!" : string.Empty;

        if (LooksLikeUrl(selected))
        {
            var text = $"{bang}[]({selected})";
            var caret = s + bang.Length + 1;
            return Select(state, lineIndex, line[..s] + text + line[e..], caret, caret);
        }

        var label = selected;
        var inserted = $"{bang}[{label}](url)";
        var urlStart = s + bang.Length + 1 + label.Length + 2;
        return Select(state, lineIndex, line[..s] + inserted + line[e..], urlStart, urlStart + 3);
    }

    /// <summary>Wraps the selected lines in a fenced code block, or inserts an empty one.</summary>
    public static LineEdit InsertCodeBlock(EditorState state)
    {
        var (first, last) = state.SelectedLineRange();
        var lineIndex = state.SelectionStart.Line;
        if (!state.HasSelection && state.Lines[lineIndex].Trim().Length == 0)
        {
            var caret = new TextPos(lineIndex + 1, 0);
            return LineEdit.ReplaceLines(state, lineIndex, lineIndex, ["```", string.Empty, "```"], caret, caret);
        }

        var block = new List<string> { "```" };
        for (var i = first; i <= last; i++) block.Add(state.Lines[i]);
        block.Add("```");
        var languagePos = new TextPos(first, 3);
        return LineEdit.ReplaceLines(state, first, last, block, languagePos, languagePos);
    }

    /// <summary>Inserts a 2x2 table and selects the first header cell.</summary>
    public static LineEdit InsertTable(EditorState state)
    {
        string[] table =
        [
            "| Column 1 | Column 2 |",
            "| -------- | -------- |",
            "|          |          |",
        ];
        var lineIndex = state.SelectionEnd.Line;
        var current = state.Lines[lineIndex];
        if (current.Trim().Length == 0)
        {
            return LineEdit.ReplaceLines(state, lineIndex, lineIndex, table,
                new TextPos(lineIndex, 2), new TextPos(lineIndex, 10));
        }

        // Tables need a blank line before them when they follow a paragraph.
        var lines = new List<string> { current, string.Empty };
        lines.AddRange(table);
        return LineEdit.ReplaceLines(state, lineIndex, lineIndex, lines,
            new TextPos(lineIndex + 2, 2), new TextPos(lineIndex + 2, 10));
    }

    public static int HeadingLevel(string line)
    {
        var length = HeadingPrefixLength(line);
        return length == 0 ? 0 : line.TrimStart(' ').TakeWhile(c => c == '#').Count();
    }

    /// <summary>Length of an ATX heading prefix such as "## " (up to 3 leading spaces), or 0.</summary>
    private static int HeadingPrefixLength(string line)
    {
        var i = 0;
        while (i < line.Length && i < 3 && line[i] == ' ') i++;
        var hashes = 0;
        while (i + hashes < line.Length && line[i + hashes] == '#') hashes++;
        if (hashes is 0 or > 6) return 0;
        var end = i + hashes;
        if (end == line.Length) return end;
        if (line[end] != ' ' && line[end] != '\t') return 0;
        while (end < line.Length && line[end] is ' ' or '\t') end++;
        return end;
    }

    private static bool HasStyle(LinePrefix p, BlockStyle style) => style switch
    {
        BlockStyle.Quote => p.IsQuote,
        BlockStyle.BulletList => p.Kind == ListMarkerKind.Bullet,
        BlockStyle.NumberedList => p.Kind == ListMarkerKind.Numbered,
        BlockStyle.TaskList => p.Kind == ListMarkerKind.Task,
        _ => false,
    };

    private static string RemoveQuote(string line, LinePrefix p)
    {
        // Remove one level of "> " (or ">").
        var at = p.Indent.Length;
        if (at >= line.Length || line[at] != '>') return line;
        var remove = at + 1 < line.Length && line[at + 1] == ' ' ? 2 : 1;
        return line.Remove(at, remove);
    }

    private static LineEdit WrapMultiLine(EditorState state, string marker)
    {
        var start = state.SelectionStart;
        var end = state.SelectionEnd;
        var firstLine = state.Lines[start.Line].Insert(start.Col, marker);
        var lastLine = state.Lines[end.Line].Insert(end.Col, marker);
        var newLines = new List<string> { firstLine };
        for (var i = start.Line + 1; i < end.Line; i++) newLines.Add(state.Lines[i]);
        newLines.Add(lastLine);
        return LineEdit.ReplaceLines(state, start.Line, end.Line, newLines,
            start with { Col = start.Col + marker.Length }, end);
    }

    private static LineEdit Select(EditorState state, int lineIndex, string newLine, int selStart, int selEnd) =>
        LineEdit.ReplaceLines(state, lineIndex, lineIndex, [newLine], new TextPos(lineIndex, selStart), new TextPos(lineIndex, selEnd));

    private static (int Start, int End) WordAt(string line, int col)
    {
        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '\'';
        var s = col;
        var e = col;
        while (s > 0 && IsWordChar(line[s - 1])) s--;
        while (e < line.Length && IsWordChar(line[e])) e++;
        return (s, e);
    }

    /// <summary>
    /// True when the range [s, e) is directly surrounded by the marker. For '*' markers, the run
    /// length decides: "*" is italic (run 1 or 3) and "**" is bold (run 2 or more).
    /// </summary>
    private static bool HasMarkerAround(string line, int s, int e, string marker, InlineStyle style)
    {
        var c = marker[0];
        var left = 0;
        while (s - left - 1 >= 0 && line[s - left - 1] == c) left++;
        var right = 0;
        while (e + right < line.Length && line[e + right] == c) right++;
        return RunMatches(Math.Min(left, right), marker, style);
    }

    private static bool IsExactRun(string selected, string marker, InlineStyle style)
    {
        var c = marker[0];
        var left = selected.TakeWhile(x => x == c).Count();
        var right = selected.Reverse().TakeWhile(x => x == c).Count();
        return RunMatches(Math.Min(left, right), marker, style);
    }

    private static bool RunMatches(int run, string marker, InlineStyle style) => style switch
    {
        InlineStyle.Italic => run is 1 or 3,
        InlineStyle.Bold => run >= 2,
        _ => run >= marker.Length,
    };

    private static bool LooksLikeUrl(string text) =>
        !text.Contains(' ') && (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase));

    private static TextPos ShiftCol(TextPos pos, int first, int[] deltas, bool keepLineStart = false)
    {
        var i = pos.Line - first;
        if (i < 0 || i >= deltas.Length) return pos;
        // A selection that starts at the beginning of a line keeps including the whole line.
        if (keepLineStart && pos.Col == 0) return pos;
        return pos with { Col = Math.Max(0, pos.Col + deltas[i]) };
    }
}
