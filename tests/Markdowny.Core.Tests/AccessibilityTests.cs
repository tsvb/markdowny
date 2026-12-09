using Markdowny.Core.Editing;
using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class AccessibilityTests
{
    public static TheoryData<MarkdownTokenKind> TokenKinds => [.. Enum.GetValues<MarkdownTokenKind>()];

    [Theory]
    [MemberData(nameof(TokenKinds))]
    public void Every_token_color_reads_at_4_5_to_1_in_both_themes(MarkdownTokenKind kind)
    {
        var (light, dark) = SyntaxPalette.Tokens[kind];
        Assert.True(SyntaxPalette.Contrast(light, SyntaxPalette.LightSurface) >= 4.5, $"{kind} light {SyntaxPalette.Contrast(light, SyntaxPalette.LightSurface):F2}");
        Assert.True(SyntaxPalette.Contrast(dark, SyntaxPalette.DarkSurface) >= 4.5, $"{kind} dark {SyntaxPalette.Contrast(dark, SyntaxPalette.DarkSurface):F2}");
    }

    [Fact]
    public void Line_numbers_read_as_text_and_whitespace_markers_as_decoration()
    {
        Assert.True(SyntaxPalette.Contrast(SyntaxPalette.LineNumber.Light, SyntaxPalette.LightSurface) >= 4.5);
        Assert.True(SyntaxPalette.Contrast(SyntaxPalette.LineNumber.Dark, SyntaxPalette.DarkSurface) >= 4.5);
        Assert.True(SyntaxPalette.Contrast(SyntaxPalette.Whitespace.Light, SyntaxPalette.LightSurface) >= 3);
        Assert.True(SyntaxPalette.Contrast(SyntaxPalette.Whitespace.Dark, SyntaxPalette.DarkSurface) >= 3);
    }

    [Fact]
    public void Syntax_still_recedes_from_text()
    {
        var (text, _) = SyntaxPalette.Tokens[MarkdownTokenKind.Text];
        var (syntax, _) = SyntaxPalette.Tokens[MarkdownTokenKind.Syntax];
        Assert.True(SyntaxPalette.Contrast(text, SyntaxPalette.LightSurface) > 2 * SyntaxPalette.Contrast(syntax, SyntaxPalette.LightSurface));
    }

    [Theory]
    [InlineData(0xFFFFFF, 0x000000, 21.0)]
    [InlineData(0x777777, 0xFFFFFF, 4.48)]
    public void Contrast_matches_wcag(int a, int b, double expected) =>
        Assert.Equal(expected, SyntaxPalette.Contrast(a, b), 2);

    private static readonly string[] Lines = ["# Title", "", "Some text, here.", "\tindented"];

    private static (TextPos, TextPos) At(int line, int col) => (new TextPos(line, col), new TextPos(line, col));

    [Theory]
    [InlineData(0, 3, 2, 3, "Some text, here.")] // Down two lines.
    [InlineData(2, 0, 1, 0, "blank")]
    [InlineData(2, 3, 2, 4, "space")] // Right one character.
    [InlineData(2, 5, 2, 4, "space")] // Left one character.
    [InlineData(2, 0, 2, 1, "o")]
    [InlineData(2, 0, 2, 5, "text,")] // Ctrl+Right: the word it lands on.
    [InlineData(2, 5, 2, 16, "end of line")] // End.
    [InlineData(3, 1, 3, 0, "tab")]
    public void Caret_moves_say_what_the_caret_lands_on(int fromLine, int fromCol, int toLine, int toCol, string expected) =>
        Assert.Equal(expected, CaretAnnouncement.Describe(Lines, At(fromLine, fromCol), At(toLine, toCol), textChanged: false));

    [Fact]
    public void A_caret_that_lands_inside_a_word_says_the_whole_word()
    {
        string[] lines = ["## Title"];
        Assert.Equal("Title", CaretAnnouncement.Describe(lines, At(0, 0), At(0, 4), false));
        Assert.Equal("Title", CaretAnnouncement.Describe(lines, At(0, 0), At(0, 3), false));
    }

    [Fact]
    public void Typing_and_standing_still_say_nothing()
    {
        Assert.Null(CaretAnnouncement.Describe(Lines, At(2, 0), At(2, 1), textChanged: true));
        Assert.Null(CaretAnnouncement.Describe(Lines, At(2, 3), At(2, 3), textChanged: false));
    }

    [Fact]
    public void Selections_are_read_out_or_counted()
    {
        Assert.Equal("Some, selected", CaretAnnouncement.Describe(Lines, At(2, 0), (new TextPos(2, 0), new TextPos(2, 4)), false));
        // Selected backwards (Shift+Left), across lines.
        Assert.Equal("Title\n\nSome, selected", CaretAnnouncement.Describe(Lines, At(2, 4), (new TextPos(2, 4), new TextPos(0, 2)), false));
        Assert.Equal("blank selected", CaretAnnouncement.Describe(Lines, At(2, 4), (new TextPos(2, 4), new TextPos(2, 5)), false));

        var big = Enumerable.Repeat(new string('x', 100), 10).ToList();
        Assert.Equal("1,009 characters selected, 10 lines", CaretAnnouncement.Describe(big, At(0, 0), (new TextPos(0, 0), new TextPos(9, 100)), false));
        Assert.Equal("400 characters selected", CaretAnnouncement.Describe([new string('x', 400)], At(0, 0), (new TextPos(0, 0), new TextPos(0, 400)), false));
    }

    [Fact]
    public void Positions_past_the_end_are_clamped()
    {
        Assert.Equal("end of line", CaretAnnouncement.Describe(Lines, At(0, 0), At(0, 99), false));
        Assert.Equal("\tindented", CaretAnnouncement.Describe(Lines, At(0, 0), At(99, 0), false));
    }

    [Theory]
    [InlineData(0, 4, "line 1, # Title")]
    [InlineData(1, 0, "line 2, blank")]
    public void Focus_says_the_line_number_and_line(int line, int col, string expected) =>
        Assert.Equal(expected, CaretAnnouncement.DescribeLine(Lines, new TextPos(line, col)));
}
