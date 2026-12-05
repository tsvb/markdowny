namespace Markdowny.Core.Editing;

/// <summary>A position in the document as a zero-based line and column.</summary>
public readonly record struct TextPos(int Line, int Col) : IComparable<TextPos>
{
    public int CompareTo(TextPos other) =>
        Line != other.Line ? Line.CompareTo(other.Line) : Col.CompareTo(other.Col);

    public static bool operator <(TextPos a, TextPos b) => a.CompareTo(b) < 0;
    public static bool operator >(TextPos a, TextPos b) => a.CompareTo(b) > 0;
    public static bool operator <=(TextPos a, TextPos b) => a.CompareTo(b) <= 0;
    public static bool operator >=(TextPos a, TextPos b) => a.CompareTo(b) >= 0;
}

/// <summary>
/// A snapshot of the editor: its lines and an ordered selection (start &lt;= end).
/// An empty selection is a caret at <see cref="SelectionStart"/>.
/// </summary>
public sealed record EditorState
{
    public EditorState(IReadOnlyList<string> lines, TextPos selectionStart, TextPos selectionEnd)
    {
        if (lines.Count == 0) lines = [string.Empty];
        Lines = lines;
        (SelectionStart, SelectionEnd) = selectionStart <= selectionEnd
            ? (selectionStart, selectionEnd)
            : (selectionEnd, selectionStart);
    }

    public IReadOnlyList<string> Lines { get; }
    public TextPos SelectionStart { get; }
    public TextPos SelectionEnd { get; }

    public bool HasSelection => SelectionStart != SelectionEnd;
    public bool IsSingleLine => SelectionStart.Line == SelectionEnd.Line;

    public static EditorState Caret(IReadOnlyList<string> lines, int line, int col) =>
        new(lines, new TextPos(line, col), new TextPos(line, col));

    /// <summary>Builds a state from text with a selection given as character offsets ('\n' line breaks).</summary>
    public static EditorState FromText(string text, int selectionStart, int selectionLength = 0)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return new EditorState(lines, OffsetToPos(lines, selectionStart), OffsetToPos(lines, selectionStart + selectionLength));
    }

    /// <summary>
    /// The lines a line-based command acts on. A selection that ends at column 0 of a later line
    /// does not include that line.
    /// </summary>
    public (int First, int Last) SelectedLineRange()
    {
        var last = SelectionEnd.Line;
        if (HasSelection && SelectionEnd.Col == 0 && last > SelectionStart.Line) last--;
        return (SelectionStart.Line, last);
    }

    public static TextPos OffsetToPos(IReadOnlyList<string> lines, int offset)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (offset <= lines[i].Length) return new TextPos(i, offset);
            offset -= lines[i].Length + 1;
        }
        return new TextPos(lines.Count - 1, lines[^1].Length);
    }
}

/// <summary>
/// The result of an editing command: replace <see cref="RemoveCount"/> lines starting at
/// <see cref="StartLine"/> with <see cref="NewLines"/>, then select the given range
/// (positions are in the document after the edit).
/// </summary>
public sealed record LineEdit(
    int StartLine,
    int RemoveCount,
    IReadOnlyList<string> NewLines,
    TextPos SelectionStart,
    TextPos SelectionEnd)
{
    public List<string> ApplyTo(IReadOnlyList<string> lines)
    {
        var result = new List<string>(lines);
        result.RemoveRange(StartLine, RemoveCount);
        result.InsertRange(StartLine, NewLines);
        return result;
    }

    /// <summary>Applies the edit and returns the text joined with '\n' (used by tests).</summary>
    public string ApplyToText(IReadOnlyList<string> lines) => string.Join('\n', ApplyTo(lines));

    internal static LineEdit ReplaceLines(EditorState state, int first, int last, IReadOnlyList<string> newLines, TextPos selStart, TextPos selEnd) =>
        new(first, last - first + 1, newLines, selStart, selEnd);
}
