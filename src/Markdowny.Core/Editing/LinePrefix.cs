namespace Markdowny.Core.Editing;

public enum ListMarkerKind
{
    None,
    Bullet,
    Numbered,
    Task,
}

/// <summary>
/// The block prefix of a Markdown line: indentation, blockquote markers, and a list marker,
/// e.g. <c>"  > - [ ] "</c>.
/// </summary>
public sealed record LinePrefix(
    string Indent,
    string Quote,
    string ListIndent,
    ListMarkerKind Kind,
    string Marker,
    char Bullet,
    int Number,
    char Delimiter,
    bool Checked)
{
    /// <summary>Length of the whole prefix (everything before the item's content).</summary>
    public int Length => Indent.Length + Quote.Length + ListIndent.Length + Marker.Length;

    public bool IsList => Kind != ListMarkerKind.None;
    public bool IsQuote => Quote.Length > 0;

    /// <summary>The prefix text for the next item when continuing this list/quote on Enter.</summary>
    public string NextPrefix()
    {
        var marker = Kind switch
        {
            ListMarkerKind.Bullet => $"{Bullet} ",
            ListMarkerKind.Task => $"{Bullet} [ ] ",
            ListMarkerKind.Numbered => $"{Number + 1}{Delimiter} ",
            _ => string.Empty,
        };
        return Indent + Quote + ListIndent + marker;
    }

    /// <summary>The prefix without the list marker (keeps indentation and quotes).</summary>
    public string WithoutMarker => Indent + Quote + ListIndent;

    public static LinePrefix Parse(string line)
    {
        var i = 0;
        i = SkipSpaces(line, i);
        var indent = line[..i];

        // Blockquote markers: ">" optionally followed by a space, possibly repeated ("> > ").
        var quoteStart = i;
        while (i < line.Length && line[i] == '>')
        {
            i++;
            if (i < line.Length && line[i] == ' ') i++;
            var next = SkipSpaces(line, i);
            if (next < line.Length && line[next] == '>') i = next;
        }
        var quote = line[quoteStart..i];

        var listIndentStart = i;
        if (quote.Length > 0) i = SkipSpaces(line, i);
        var listIndent = line[listIndentStart..i];

        // Bullet or task: "- ", "* ", "+ ", optionally followed by "[ ] " / "[x] ".
        if (i + 1 < line.Length && line[i] is '-' or '*' or '+' && line[i + 1] == ' ')
        {
            var bullet = line[i];
            var markerEnd = i + 2;
            if (markerEnd + 3 <= line.Length && line[markerEnd] == '[' && line[markerEnd + 2] == ']'
                && line[markerEnd + 1] is ' ' or 'x' or 'X'
                && (markerEnd + 3 == line.Length || line[markerEnd + 3] == ' '))
            {
                var isChecked = line[markerEnd + 1] != ' ';
                var end = Math.Min(markerEnd + 4, line.Length);
                return new LinePrefix(indent, quote, listIndent, ListMarkerKind.Task, line[i..end], bullet, 0, '\0', isChecked);
            }
            return new LinePrefix(indent, quote, listIndent, ListMarkerKind.Bullet, line[i..markerEnd], bullet, 0, '\0', false);
        }

        // Numbered: "1. " or "1) " (up to 9 digits, per CommonMark).
        var digitsEnd = i;
        while (digitsEnd < line.Length && digitsEnd - i < 9 && char.IsAsciiDigit(line[digitsEnd])) digitsEnd++;
        if (digitsEnd > i && digitsEnd + 1 < line.Length && line[digitsEnd] is '.' or ')' && line[digitsEnd + 1] == ' ')
        {
            var number = int.Parse(line.AsSpan(i, digitsEnd - i), System.Globalization.CultureInfo.InvariantCulture);
            return new LinePrefix(indent, quote, listIndent, ListMarkerKind.Numbered, line[i..(digitsEnd + 2)], '-', number, line[digitsEnd], false);
        }

        // Not a list item: put any space after a quote back into the content.
        return new LinePrefix(indent, quote, string.Empty, ListMarkerKind.None, string.Empty, '-', 0, '\0', false);
    }

    private static int SkipSpaces(string s, int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t') i++;
        return i;
    }
}
