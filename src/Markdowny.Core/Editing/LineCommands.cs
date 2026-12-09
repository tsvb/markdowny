namespace Markdowny.Core.Editing;

/// <summary>
/// Commands on whole lines: the caret's line, or every line the selection touches (see
/// <see cref="EditorState.SelectedLineRange"/>). Each returns the <see cref="LineEdit"/> to apply,
/// or null when there is nothing to do. The selection moves with the lines it was on.
/// </summary>
public static class LineCommands
{
    /// <summary>Moves the lines up or down past the line above or below them (Alt+Up, Alt+Down).</summary>
    public static LineEdit? Move(EditorState state, bool up)
    {
        var (first, last) = state.SelectedLineRange();
        var lines = state.Lines;
        if (up ? first == 0 : last == lines.Count - 1) return null;
        var block = Slice(lines, first, last);
        List<string> replaced;
        int from, to;
        if (up)
        {
            (from, to) = (first - 1, last);
            replaced = [.. block, lines[first - 1]];
        }
        else
        {
            (from, to) = (first, last + 1);
            replaced = [lines[last + 1], .. block];
        }
        var shift = up ? -1 : 1;
        var after = LineEdit.ReplaceLines(from, to, replaced, default, default).ApplyTo(lines);
        return LineEdit.ReplaceLines(from, to, replaced,
            Clamp(after, state.SelectionStart with { Line = state.SelectionStart.Line + shift }),
            Clamp(after, state.SelectionEnd with { Line = state.SelectionEnd.Line + shift }));
    }

    /// <summary>
    /// Copies the lines below themselves (Ctrl+D). The selection moves onto the copy, so pressing
    /// again copies again.
    /// </summary>
    public static LineEdit Duplicate(EditorState state)
    {
        var (first, last) = state.SelectedLineRange();
        var block = Slice(state.Lines, first, last);
        var count = last - first + 1;
        var replaced = new List<string>(block.Count * 2);
        replaced.AddRange(block);
        replaced.AddRange(block);
        var after = LineEdit.ReplaceLines(first, last, replaced, default, default).ApplyTo(state.Lines);
        return LineEdit.ReplaceLines(first, last, replaced,
            Clamp(after, state.SelectionStart with { Line = state.SelectionStart.Line + count }),
            Clamp(after, state.SelectionEnd with { Line = state.SelectionEnd.Line + count }));
    }

    /// <summary>
    /// Deletes the lines (Ctrl+Shift+L). The caret stays in its column on the line that takes
    /// their place, or on the line above when the last lines go. A document always keeps one line.
    /// </summary>
    public static LineEdit Delete(EditorState state)
    {
        var (first, last) = state.SelectedLineRange();
        var lines = state.Lines;
        var col = state.SelectionStart.Col;
        if (first == 0 && last == lines.Count - 1)
        {
            return LineEdit.ReplaceLines(0, last, [string.Empty], new TextPos(0, 0), new TextPos(0, 0));
        }
        var after = LineEdit.ReplaceLines(first, last, [], default, default).ApplyTo(lines);
        var caret = Clamp(after, new TextPos(Math.Min(first, after.Count - 1), col));
        return LineEdit.ReplaceLines(first, last, [], caret, caret);
    }

    /// <summary>
    /// Sorts the selected lines alphabetically, ignoring case, in the order of the display
    /// language; lines that compare equal keep their order. Needs two lines or more to sort.
    /// The sorted lines stay selected.
    /// </summary>
    public static LineEdit? Sort(EditorState state, bool descending = false)
    {
        var (first, last) = state.SelectedLineRange();
        if (last <= first) return null;
        var block = Slice(state.Lines, first, last);
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var sorted = (descending ? block.OrderByDescending(l => l, comparer) : block.OrderBy(l => l, comparer)).ToList();
        if (sorted.SequenceEqual(block, StringComparer.Ordinal)) return null;
        return LineEdit.ReplaceLines(first, last, sorted, new TextPos(first, 0), new TextPos(last, sorted[^1].Length));
    }

    private static List<string> Slice(IReadOnlyList<string> lines, int first, int last)
    {
        var block = new List<string>(last - first + 1);
        for (var i = first; i <= last; i++) block.Add(lines[i]);
        return block;
    }

    private static TextPos Clamp(IReadOnlyList<string> lines, TextPos pos)
    {
        if (pos.Line >= lines.Count) return new TextPos(lines.Count - 1, lines[^1].Length);
        return pos with { Col = Math.Min(pos.Col, lines[pos.Line].Length) };
    }
}
