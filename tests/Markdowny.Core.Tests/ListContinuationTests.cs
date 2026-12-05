using Markdowny.Core.Editing;
using static Markdowny.Core.Tests.MarkdownFormatterTests;

namespace Markdowny.Core.Tests;

public class ListContinuationTests
{
    [Theory]
    [InlineData("- one|", "- one\n- |")]
    [InlineData("* one|", "* one\n* |")]
    [InlineData("1. one|", "1. one\n2. |")]
    [InlineData("9) one|", "9) one\n10) |")]
    [InlineData("- [x] done|", "- [x] done\n- [ ] |")]
    [InlineData("> quote|", "> quote\n> |")]
    [InlineData("> - item|", "> - item\n> - |")]
    [InlineData("  - nested|", "  - nested\n  - |")]
    [InlineData("- spl|it", "- spl\n- |it")]
    public void Enter_continues_lists_and_quotes(string input, string expected) =>
        Assert.Equal(expected, Run(input, ListContinuation.OnEnter));

    [Theory]
    [InlineData("- |", "|")]
    [InlineData("1. |", "|")]
    [InlineData("> |", "|")]
    [InlineData("> - |", ">|")]
    [InlineData("  - |", "- |")]
    public void Enter_on_empty_item_ends_or_outdents(string input, string expected) =>
        Assert.Equal(expected, Run(input, ListContinuation.OnEnter));

    [Theory]
    [InlineData("plain text|")]
    [InlineData("-hello|")]
    [InlineData("|- item")]
    public void Enter_outside_lists_uses_default(string input) =>
        Assert.Equal("(none)", Run(input, ListContinuation.OnEnter));

    [Fact]
    public void Tab_indents_and_shift_tab_outdents_list_items()
    {
        Assert.Equal("  - ite|m", Run("- ite|m", s => ListContinuation.OnTab(s, outdent: false)));
        Assert.Equal("- ite|m", Run("  - ite|m", s => ListContinuation.OnTab(s, outdent: true)));
        Assert.Equal("   1. x|", Run("1. x|", s => ListContinuation.OnTab(s, outdent: false)));
    }

    [Fact]
    public void Tab_on_multiple_lines_indents_each_item() =>
        Assert.Equal("[  - a\n  - b]", Run("[- a\n- b]", s => ListContinuation.OnTab(s, outdent: false)));

    [Fact]
    public void Tab_outside_lists_uses_default() =>
        Assert.Equal("(none)", Run("text|", s => ListContinuation.OnTab(s, outdent: false)));

    [Fact]
    public void Prefix_parsing()
    {
        var p = LinePrefix.Parse("  > 12. item");
        Assert.Equal(ListMarkerKind.Numbered, p.Kind);
        Assert.Equal(12, p.Number);
        Assert.Equal("  > 12. ".Length, p.Length);
        Assert.Equal(ListMarkerKind.None, LinePrefix.Parse("---").Kind);
        Assert.True(LinePrefix.Parse("- [X] done").Checked);
    }
}
