using System.Collections;
using Markdowny.Core.Documents;
using Markdowny.Core.Editing;
using TextControlBoxNS;

namespace Markdowny.Editor;

/// <summary>Bridges the UI-free editing commands in Markdowny.Core to a <see cref="TextControlBox"/>.</summary>
public static class EditorAdapter
{
    /// <summary>Snapshot of the editor's lines (read on demand) and ordered selection.</summary>
    public static EditorState GetState(TextControlBox editor)
    {
        var lines = new LinesView(editor);
        if (editor.CurrentSelectionOrdered is not { } selection)
        {
            var caret = editor.CursorPosition;
            var pos = new TextPos(caret.LineNumber, caret.CharacterPosition);
            return new EditorState(lines, pos, pos);
        }
        return new EditorState(lines,
            new TextPos(selection.StartLinePos, selection.StartCharacterPos),
            new TextPos(selection.EndLinePos, selection.EndCharacterPos));
    }

    /// <summary>Applies an edit as a single undo step and sets the resulting selection.</summary>
    public static void Apply(TextControlBox editor, LineEdit edit)
    {
        editor.ExecuteActionGroup(() =>
        {
            var replaced = Math.Min(edit.RemoveCount, edit.NewLines.Count);
            for (var i = 0; i < replaced; i++)
            {
                if (editor.GetLineText(edit.StartLine + i) != edit.NewLines[i])
                {
                    editor.SetLineText(edit.StartLine + i, edit.NewLines[i]);
                }
            }

            if (edit.NewLines.Count > edit.RemoveCount)
            {
                var added = edit.NewLines.Skip(edit.RemoveCount).ToArray();
                editor.AddLines(edit.StartLine + edit.RemoveCount, added);
            }
            else
            {
                for (var i = edit.NewLines.Count; i < edit.RemoveCount; i++)
                {
                    editor.DeleteLine(edit.StartLine + edit.NewLines.Count);
                }
            }
        });

        Select(editor, edit.SelectionStart, edit.SelectionEnd);
    }

    public static void Select(TextControlBox editor, TextPos start, TextPos end)
    {
        if (start == end)
        {
            // Placing the caret alone keeps any selection the control has.
            editor.ClearSelection();
            editor.SetCursorPosition(start.Line, start.Col);
            return;
        }

        var startIndex = ToIndex(editor, start);
        var endIndex = ToIndex(editor, end);
        editor.SetSelection(startIndex, endIndex - startIndex);
    }

    /// <summary>
    /// Converts a line/column to the control's character index, which counts each line break
    /// with the document's line-ending length (2 for CRLF).
    /// </summary>
    private static int ToIndex(TextControlBox editor, TextPos pos)
    {
        var lineBreak = editor.LineEnding == LineEnding.CRLF ? 2 : 1;
        var index = 0;
        for (var i = 0; i < pos.Line; i++) index += editor.GetLineText(i).Length + lineBreak;
        return index + pos.Col;
    }

    public static LineEndingKind ToKind(LineEnding ending) => ending switch
    {
        LineEnding.CRLF => LineEndingKind.CRLF,
        LineEnding.CR => LineEndingKind.CR,
        _ => LineEndingKind.LF,
    };

    public static LineEnding FromKind(LineEndingKind kind) => kind switch
    {
        LineEndingKind.CRLF => LineEnding.CRLF,
        LineEndingKind.CR => LineEnding.CR,
        _ => LineEnding.LF,
    };

    /// <summary>Reads lines from the control only when a command asks for them.</summary>
    private sealed class LinesView(TextControlBox editor) : IReadOnlyList<string>
    {
        public string this[int index] => editor.GetLineText(index);
        public int Count => editor.NumberOfLines;

        public IEnumerator<string> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
