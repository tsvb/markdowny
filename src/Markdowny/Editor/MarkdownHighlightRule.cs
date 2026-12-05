using Markdowny.Core.Markdown;
using TextControlBoxNS;
using Windows.Foundation;
using Windows.UI;

namespace Markdowny.Editor;

/// <summary>
/// Colors the editor's visible lines with <see cref="MarkdownHighlighter"/>. One instance per editor:
/// it reads that editor's lines to know whether the first visible line is inside a code block or
/// front matter that started above it.
/// </summary>
internal sealed class MarkdownHighlightRule(TextControlBox editor) : IHighlightRule
{
    private static readonly Dictionary<MarkdownTokenKind, (Color Light, Color Dark)> Colors = new()
    {
        [MarkdownTokenKind.Text] = (Hex(0x323232), Hex(0xFFFFFF)),
        [MarkdownTokenKind.Syntax] = (Hex(0x8C959F), Hex(0x7D8590)),
        [MarkdownTokenKind.Heading] = (Hex(0x0B57D0), Hex(0x7CACF8)),
        [MarkdownTokenKind.ListMarker] = (Hex(0xBC4C00), Hex(0xFFA657)),
        [MarkdownTokenKind.Quote] = (Hex(0x57606A), Hex(0x9DA7B3)),
        [MarkdownTokenKind.Code] = (Hex(0x116329), Hex(0x7EE787)),
        [MarkdownTokenKind.Link] = (Hex(0x0969DA), Hex(0x58A6FF)),
        [MarkdownTokenKind.Url] = (Hex(0x6E7781), Hex(0x8B949E)),
        [MarkdownTokenKind.Html] = (Hex(0x8250DF), Hex(0xD2A8FF)),
        [MarkdownTokenKind.Comment] = (Hex(0x6E7781), Hex(0x8B949E)),
        [MarkdownTokenKind.FrontMatter] = (Hex(0x6E7781), Hex(0x8B949E)),
        [MarkdownTokenKind.Strikethrough] = (Hex(0x8C959F), Hex(0x7D8590)),
    };

    /// <summary>One shared font style per combination of bold, italic, and underline.</summary>
    private static readonly CodeFontStyle?[] Styles = Enumerable.Range(0, 8)
        .Select(i => i == 0 ? null : new CodeFontStyle(underlined: (i & 4) != 0, italic: (i & 2) != 0, bold: (i & 1) != 0))
        .ToArray();

    // _states[i] is the block state at the start of line i, computed from the line strings in _lines.
    // Lines are immutable strings, so a line whose string object is unchanged needs no new scan.
    private readonly List<MarkdownBlockState> _states = [MarkdownBlockState.Initial];
    private readonly List<string> _lines = [];
    private readonly List<MarkdownSpan> _spans = [];

    public List<HighlightSpan> GetHighlights(ReadOnlySpan<string> lines, string text, string newLineCharacter)
    {
        var result = new List<HighlightSpan>();
        if (lines.IsEmpty || !IsWholeLines(lines, text, newLineCharacter)) return result;

        _spans.Clear();
        try
        {
            var first = FindFirstLine(lines);
            var state = first >= 0 ? StateAt(first) : MarkdownBlockState.Initial;
            MarkdownHighlighter.Highlight(lines, first, state, _spans);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            // The editor drops a frame's text if a rule throws; showing it uncolored is better.
            _states.RemoveRange(1, _states.Count - 1);
            _lines.Clear();
            return result;
        }

        var offsets = new int[lines.Length];
        for (var i = 1; i < lines.Length; i++) offsets[i] = offsets[i - 1] + lines[i - 1].Length + newLineCharacter.Length;

        foreach (var span in _spans)
        {
            var (light, dark) = Colors[span.Kind];
            result.Add(new HighlightSpan
            {
                Start = offsets[span.Line] + span.Start,
                Length = span.Length,
                ColorLight = light,
                ColorDark = dark,
                Style = Styles[(int)span.Style & 7],
            });
        }
        return result;
    }

    /// <summary>
    /// For very long lines the editor draws only a slice of a line; highlighting that would put
    /// colors in the wrong places, so it's skipped.
    /// </summary>
    private static bool IsWholeLines(ReadOnlySpan<string> lines, string text, string newLine)
    {
        var length = (lines.Length - 1) * newLine.Length;
        foreach (var line in lines) length += line.Length;
        return length == text.Length;
    }

    /// <summary>The document line of <c>lines[0]</c>, or -1 if it can't be determined.</summary>
    private int FindFirstLine(ReadOnlySpan<string> lines)
    {
        var count = editor.NumberOfLines;
        if (lines.Length >= count) return Matches(lines, 0, count) ? 0 : -1;

        // The editor draws from the line at the top of the view; check the neighbors too in case
        // the top line is only partly visible.
        var hint = editor.GetLineFromPoint(new Point(0, 0));
        for (var distance = 0; distance <= 4; distance++)
        {
            if (Matches(lines, hint - distance, count)) return hint - distance;
            if (distance > 0 && Matches(lines, hint + distance, count)) return hint + distance;
        }
        return -1;
    }

    private bool Matches(ReadOnlySpan<string> lines, int start, int count)
    {
        if (start < 0 || start + lines.Length > count) return false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (!ReferenceEquals(editor.GetLineText(start + i), lines[i])) return false;
        }
        return true;
    }

    private MarkdownBlockState StateAt(int line)
    {
        // Keep the cached states for the lines that are unchanged from the top.
        var valid = 0;
        var limit = Math.Min(line, _lines.Count);
        while (valid < limit && ReferenceEquals(_lines[valid], editor.GetLineText(valid))) valid++;
        if (valid < _lines.Count)
        {
            _lines.RemoveRange(valid, _lines.Count - valid);
            _states.RemoveRange(valid + 1, _states.Count - valid - 1);
        }

        var state = _states[valid];
        for (var i = valid; i < line; i++)
        {
            var text = editor.GetLineText(i);
            state = MarkdownHighlighter.Advance(state, text, i);
            _lines.Add(text);
            _states.Add(state);
        }
        return state;
    }

    /// <summary>The token kind drawn in this light-theme color (used by the self-test).</summary>
    internal static MarkdownTokenKind? KindOf(Color light) =>
        Colors.Where(c => c.Value.Light == light).Select(c => (MarkdownTokenKind?)c.Key).FirstOrDefault();

    private static Color Hex(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
