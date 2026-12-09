using System.Globalization;
using Markdowny.Core.Editing;
using static Markdowny.Core.Tests.MarkdownFormatterTests;

namespace Markdowny.Core.Tests;

public class LineCommandsTests
{
    [Theory]
    [InlineData("a\nb|b\nc", "b|b\na\nc")]
    [InlineData("a\n[b\nc]\nd", "[b\nc]\na\nd")]
    // A selection ending at the start of a line doesn't move that line.
    [InlineData("a\n[b\n]c", "[b\n]a\nc")]
    [InlineData("a|\nb", "(none)")]
    public void Move_up(string input, string expected) =>
        Assert.Equal(expected, Run(input, s => LineCommands.Move(s, up: true)));

    [Theory]
    [InlineData("a\nb|b\nc", "a\nc\nb|b")]
    [InlineData("[a\nb]\nc", "c\n[a\nb]")]
    [InlineData("a\nb|", "(none)")]
    // Moving down the second-to-last line under a selection that ends at the last line's start.
    [InlineData("[a\n]b", "b\n[a]")]
    public void Move_down(string input, string expected) =>
        Assert.Equal(expected, Run(input, s => LineCommands.Move(s, up: false)));

    [Theory]
    [InlineData("a\nb|b\nc", "a\nbb\nb|b\nc")]
    [InlineData("[a\nb]\nc", "a\nb\n[a\nb]\nc")]
    [InlineData("|", "\n|")]
    [InlineData("x\n[y\n]z", "x\ny\n[y\n]z")]
    public void Duplicate(string input, string expected) =>
        Assert.Equal(expected, Run(input, LineCommands.Duplicate));

    [Theory]
    [InlineData("a\nbb|b\nc", "a\nc|")]
    [InlineData("a\nb\nccc|", "a\nb|")]
    [InlineData("[a\nb]\nc", "|c")]
    [InlineData("o|nly", "|")]
    [InlineData("[a\nb]", "|")]
    [InlineData("a\n[b\n]c", "a\n|c")]
    public void Delete(string input, string expected) =>
        Assert.Equal(expected, Run(input, LineCommands.Delete));

    [Theory]
    [InlineData("[pear\nApple\nbanana]", "[Apple\nbanana\npear]")]
    [InlineData("x\n[c\nb\na\n]y", "x\n[a\nb\nc]\ny")]
    [InlineData("[b\na\nB\nA]", "[a\nA\nb\nB]")]
    [InlineData("[a\nb]", "(none)")]
    [InlineData("one|", "(none)")]
    public void Sort(string input, string expected)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Assert.Equal(expected, Run(input, s => LineCommands.Sort(s)));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Sort_descending() =>
        Assert.Equal("[c\nb\na]", Run("[a\nc\nb]", s => LineCommands.Sort(s, descending: true)));
}
