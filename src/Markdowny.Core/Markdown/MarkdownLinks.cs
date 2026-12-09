using System.Text.RegularExpressions;

namespace Markdowny.Core.Markdown;

/// <summary>Finds the link under a position in a line of Markdown source (for Ctrl+click in the editor).</summary>
public static partial class MarkdownLinks
{
    /// <summary>
    /// Returns the target of the link that covers <paramref name="column"/> (a caret position, so
    /// the end of a link counts as inside it), or null. Handles inline links and images
    /// (<c>[text](target)</c>), autolinks (<c>&lt;https://…&gt;</c>), and bare URLs.
    /// </summary>
    public static string? FindAt(string line, int column)
    {
        foreach (Match match in InlineLinkRegex().Matches(line))
        {
            if (Covers(match, column)) return match.Groups["target"].Value;
        }
        foreach (Match match in AutolinkRegex().Matches(line))
        {
            if (Covers(match, column)) return match.Groups["target"].Value;
        }
        foreach (Match match in BareUrlRegex().Matches(line))
        {
            var length = TrimmedUrlLength(match.ValueSpan);
            if (column >= match.Index && column <= match.Index + length)
            {
                var url = match.Value[..length];
                return url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : url;
            }
        }
        return null;
    }

    /// <summary>
    /// The length of a bare URL match without trailing punctuation that usually ends the sentence
    /// or closes surrounding Markdown ("see https://example.com." or "**https://example.com**").
    /// A trailing ")" is kept when it closes a "(" in the URL, as GitHub does, so
    /// "https://en.wikipedia.org/wiki/Foo_(bar)" stays whole but "(see https://x.org)" loses the ")".
    /// </summary>
    internal static int TrimmedUrlLength(ReadOnlySpan<char> url)
    {
        var length = url.Length;
        while (length > 0)
        {
            var last = url[length - 1];
            if (last == ')')
            {
                var unbalanced = url[..length].Count(')') - url[..length].Count('(');
                if (unbalanced <= 0) break;
            }
            else if (last is not ('.' or ',' or ':' or ';' or '!' or '?' or '\'' or '"' or '*' or '_' or '~'))
            {
                break;
            }
            length--;
        }
        return length;
    }

    private static bool Covers(Match match, int column) => column >= match.Index && column <= match.Index + match.Length;

    // The target may be wrapped in <...> (then it can contain spaces) and followed by a "title".
    [GeneratedRegex(@"!?\[(?:[^\[\]]|\[[^\]]*\])*\]\(\s*(?:<(?<target>[^<>\r\n]*)>|(?<target>[^\s<>()]+(?:\([^\s()]*\)[^\s<>()]*)*))(?:\s+(?:""[^""]*""|'[^']*'))?\s*\)")]
    private static partial Regex InlineLinkRegex();

    [GeneratedRegex(@"<(?<target>[A-Za-z][A-Za-z0-9+.-]{1,31}:[^\s<>]*)>")]
    private static partial Regex AutolinkRegex();

    /// <summary>A bare http(s) or www. URL; shared with the editor highlighter.</summary>
    [GeneratedRegex(@"(?<![\w/@.])(?:https?://|www\.)[^\s<>]+", RegexOptions.IgnoreCase)]
    internal static partial Regex BareUrlRegex();
}
