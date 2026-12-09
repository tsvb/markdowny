namespace Markdowny.Core.Markdown;

/// <summary>
/// The editor's colors, as 0xRRGGBB. Every color text is drawn in reads at 4.5:1 or better against
/// the editor's surface in its theme (WCAG AA for normal text), checked by unit tests, so Markdown's
/// receding marks stay readable. Whitespace markers are decoration and need only 3:1.
/// </summary>
public static class SyntaxPalette
{
    /// <summary>The surface behind the editor: Windows' SolidBackgroundFillColorTertiary in each theme.</summary>
    public const int LightSurface = 0xF9F9F9, DarkSurface = 0x282828;

    /// <summary>
    /// Text is ink, Markdown's own marks recede, and headings carry the brand indigo. Links are teal
    /// so they don't read as headings. Struck-through text is muted but readable; only its "~~" marks
    /// recede as far as other syntax.
    /// </summary>
    public static IReadOnlyDictionary<MarkdownTokenKind, (int Light, int Dark)> Tokens { get; } = new Dictionary<MarkdownTokenKind, (int, int)>
    {
        [MarkdownTokenKind.Text] = (0x1F2130, 0xE4E4EE),
        [MarkdownTokenKind.Syntax] = (0x6B6E8C, 0x9497AE),
        [MarkdownTokenKind.Heading] = (0x3D41B8, 0xA9ADFF),
        [MarkdownTokenKind.ListMarker] = (0xB4530F, 0xF0A560),
        [MarkdownTokenKind.Quote] = (0x5B5F7A, 0xA3A6BD),
        [MarkdownTokenKind.Code] = (0x2B6B47, 0x8FD6A8),
        [MarkdownTokenKind.Link] = (0x0E7086, 0x67CFE0),
        [MarkdownTokenKind.Url] = (0x6E7190, 0x8B8EA6),
        [MarkdownTokenKind.Html] = (0x8B3FB0, 0xD7A6F5),
        [MarkdownTokenKind.Comment] = (0x6E7190, 0x8B8EA6),
        [MarkdownTokenKind.FrontMatter] = (0x6E7190, 0x8B8EA6),
        [MarkdownTokenKind.Strikethrough] = (0x5B5F7A, 0xA3A6BD),
    };

    /// <summary>Line numbers: text, so 4.5:1, but quieter than the document.</summary>
    public static (int Light, int Dark) LineNumber { get; } = (0x6E7190, 0x8B8EA6);

    /// <summary>Visible spaces and tabs: decoration, so 3:1 (WCAG non-text contrast).</summary>
    public static (int Light, int Dark) Whitespace { get; } = (0x8A8DA8, 0x6E7190);

    /// <summary>The WCAG contrast ratio of two colors (1 to 21).</summary>
    public static double Contrast(int a, int b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(int rgb)
    {
        static double Channel(int value)
        {
            var c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel((rgb >> 16) & 0xFF) + 0.7152 * Channel((rgb >> 8) & 0xFF) + 0.0722 * Channel(rgb & 0xFF);
    }
}
