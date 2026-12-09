namespace Markdowny.Core.Editing;

/// <summary>
/// What a screen reader should say when the caret or selection moves in the editor. The editor
/// control doesn't expose its text to UI Automation, so markdowny says what the caret lands on:
/// the line after moving up or down, the character after moving one step left or right, the word
/// after a longer move along the line, and the selected text when the selection changes.
/// </summary>
public static class CaretAnnouncement
{
    /// <summary>Selections longer than this are counted, not read out.</summary>
    public const int MaxSpokenSelection = 300;

    /// <summary>
    /// What to say after the selection moved from <paramref name="before"/> to <paramref name="after"/>
    /// (start and end, in either order). Null when there is nothing to say: nothing moved, or the move
    /// came from typing, which the screen reader echoes itself (<paramref name="textChanged"/>).
    /// </summary>
    public static string? Describe(IReadOnlyList<string> lines, (TextPos Start, TextPos End) before, (TextPos Start, TextPos End) after, bool textChanged)
    {
        if (textChanged || lines.Count == 0 || before == after) return null;
        var (start, end) = Ordered(after);
        if (start != end) return DescribeSelection(lines, start, end);

        var caret = Clamp(lines, after.End);
        var line = lines[caret.Line];
        var previous = before.End;
        if (caret.Line != previous.Line) return line.Trim().Length == 0 ? "blank" : line;
        if (caret.Col >= line.Length) return "end of line";
        if (Math.Abs(caret.Col - previous.Col) == 1) return CharacterName(line[caret.Col]);
        return WordAt(line, caret.Col);
    }

    /// <summary>What to say when the editor gets focus: the line number and the caret's line.</summary>
    public static string DescribeLine(IReadOnlyList<string> lines, TextPos caret)
    {
        if (lines.Count == 0) return "line 1, blank";
        caret = Clamp(lines, caret);
        var line = lines[caret.Line];
        return $"line {caret.Line + 1}, {(line.Trim().Length == 0 ? "blank" : line)}";
    }

    private static string DescribeSelection(IReadOnlyList<string> lines, TextPos start, TextPos end)
    {
        start = Clamp(lines, start);
        end = Clamp(lines, end);
        var count = CountSelected(lines, start, end);
        if (count > MaxSpokenSelection)
        {
            var lineCount = end.Line - start.Line + 1;
            return lineCount > 1 ? $"{count:N0} characters selected, {lineCount:N0} lines" : $"{count:N0} characters selected";
        }
        var text = new System.Text.StringBuilder(count);
        for (var i = start.Line; i <= end.Line; i++)
        {
            if (i > start.Line) text.Append('\n');
            var from = i == start.Line ? start.Col : 0;
            var to = i == end.Line ? end.Col : lines[i].Length;
            text.Append(lines[i], from, to - from);
        }
        var spoken = text.ToString();
        return spoken.Trim().Length == 0 ? "blank selected" : $"{spoken}, selected";
    }

    private static int CountSelected(IReadOnlyList<string> lines, TextPos start, TextPos end)
    {
        if (start.Line == end.Line) return end.Col - start.Col;
        var count = lines[start.Line].Length - start.Col + end.Col + (end.Line - start.Line);
        for (var i = start.Line + 1; i < end.Line; i++) count += lines[i].Length;
        return count;
    }

    /// <summary>The word the caret is on, whole even when the caret is inside it, with its trailing punctuation.</summary>
    internal static string WordAt(string line, int col)
    {
        if (char.IsWhiteSpace(line[col])) return CharacterName(line[col]);
        // The whole word, as screen readers say it, even when the caret lands inside it.
        var start = col;
        while (start > 0 && !char.IsWhiteSpace(line[start - 1])) start--;
        var end = col;
        while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
        return line[start..end];
    }

    internal static string CharacterName(char c) => c switch
    {
        ' ' => "space",
        '\t' => "tab",
        ' ' => "no-break space",
        _ when char.IsWhiteSpace(c) => "space",
        _ => c.ToString(),
    };

    private static (TextPos, TextPos) Ordered((TextPos Start, TextPos End) selection) =>
        Before(selection.End, selection.Start) ? (selection.End, selection.Start) : (selection.Start, selection.End);

    private static bool Before(TextPos a, TextPos b) => a.Line < b.Line || (a.Line == b.Line && a.Col < b.Col);

    private static TextPos Clamp(IReadOnlyList<string> lines, TextPos pos)
    {
        var line = Math.Clamp(pos.Line, 0, lines.Count - 1);
        return new TextPos(line, Math.Clamp(pos.Col, 0, lines[line].Length));
    }
}
