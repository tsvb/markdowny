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
            var url = match.Value.TrimEnd('.', ',', ':', ';', '!', '?', '\'', '"', ')', '*', '_', '~');
            if (column >= match.Index && column <= match.Index + url.Length)
            {
                return url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : url;
            }
        }
        return null;
    }

    private static bool Covers(Match match, int column) => column >= match.Index && column <= match.Index + match.Length;

    // The target may be wrapped in <...> (then it can contain spaces) and followed by a "title".
    [GeneratedRegex(@"!?\[(?:[^\[\]]|\[[^\]]*\])*\]\(\s*(?:<(?<target>[^<>\r\n]*)>|(?<target>[^\s<>()]+(?:\([^\s()]*\)[^\s<>()]*)*))(?:\s+(?:""[^""]*""|'[^']*'))?\s*\)")]
    private static partial Regex InlineLinkRegex();

    [GeneratedRegex(@"<(?<target>[A-Za-z][A-Za-z0-9+.-]{1,31}:[^\s<>]*)>")]
    private static partial Regex AutolinkRegex();

    [GeneratedRegex(@"(?<![\w/@.])(?:https?://|www\.)[^\s<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex BareUrlRegex();
}
