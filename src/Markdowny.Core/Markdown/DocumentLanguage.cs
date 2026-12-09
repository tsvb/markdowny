using System.Globalization;
using System.Text.RegularExpressions;

namespace Markdowny.Core.Markdown;

/// <summary>
/// The language a document is written in, for the <c>lang</c> attribute of its preview and
/// exported page: screen readers pick their voice and pronunciation by it, and browsers their
/// hyphenation and quotes. A document can name it in its front matter (<c>lang: fr</c>, as Pandoc
/// and Jekyll read it); otherwise it is taken to be in the language Windows displays.
/// </summary>
public static partial class DocumentLanguage
{
    /// <summary>The front matter keys that name the language, in the order they are looked for.</summary>
    private static readonly string[] Keys = ["lang", "language"];

    /// <summary>How far into the document front matter is looked for.</summary>
    private const int MaxFrontMatterLines = 200;

    /// <summary>
    /// The language Windows displays its text in ("en-US"), or null if it has none (the invariant
    /// culture), when a page is better without a <c>lang</c> attribute than with a wrong one.
    /// </summary>
    public static string? Default => Valid(CultureInfo.CurrentUICulture.Name);

    /// <summary>The language a document names in its front matter, or null if it names none (or names it wrongly).</summary>
    public static string? FromFrontMatter(string markdown)
    {
        using var reader = new StringReader(markdown);
        // Front matter is a block that starts on the first line with "---" and ends at "---" or "...".
        if (reader.ReadLine()?.TrimEnd() != "---") return null;
        string? found = null;
        for (var i = 0; i < MaxFrontMatterLines && reader.ReadLine() is { } line; i++)
        {
            var trimmed = line.TrimEnd();
            if (trimmed is "---" or "...") return found;
            // Only top-level keys: an indented "lang:" belongs to something else.
            if (found is not null || line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            if (!Keys.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            found = Valid(Unquote(StripComment(line[(colon + 1)..]).Trim()));
        }
        // No closing line: it isn't front matter.
        return null;
    }

    /// <summary>The language for a document's page: the one it names, else <see cref="Default"/>.</summary>
    public static string? For(string markdown) => FromFrontMatter(markdown) ?? Default;

    /// <summary>
    /// <paramref name="tag"/> if it has the shape of a BCP 47 language tag ("en", "pt-BR",
    /// "zh-Hant-TW"), else null. Nothing else reaches a page, so a tag never needs escaping.
    /// </summary>
    public static string? Valid(string? tag) =>
        tag is { Length: > 0 and <= 35 } && TagPattern().IsMatch(tag) ? tag : null;

    private static string StripComment(string value)
    {
        // YAML comments start with " #" (a "#" inside a word is part of it).
        var hash = value.IndexOf(" #", StringComparison.Ordinal);
        return hash < 0 ? value : value[..hash];
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && (value[0] is '"' or '\'') && value[^1] == value[0] ? value[1..^1].Trim() : value;

    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{1,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex TagPattern();
}
