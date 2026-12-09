using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class MarkdownLinksTests
{
    /// <summary>The caret is where "|" is in the marked line.</summary>
    private static string? At(string marked) => MarkdownLinks.FindAt(marked.Replace("|", ""), marked.IndexOf('|'));

    [Theory]
    [InlineData("see [the |docs](https://x.org/a) here", "https://x.org/a")]
    [InlineData("see [the docs](https://x.org/|a) here", "https://x.org/a")]
    [InlineData("see |[the docs](https://x.org/a) here", "https://x.org/a")]
    [InlineData("see [the docs](https://x.org/a)| here", "https://x.org/a")]
    [InlineData("![lo|go](images/logo.png)", "images/logo.png")]
    [InlineData("[next](other.md#se|tup)", "other.md#setup")]
    [InlineData("[up](#intro|)", "#intro")]
    [InlineData("[t](<my file.md|>)", "my file.md")]
    [InlineData("[wiki](https://en.wikipedia.org/wiki/Foo_(bar)|)", "https://en.wikipedia.org/wiki/Foo_(bar)")]
    [InlineData("[titled](https://x.org \"Ti|tle\")", "https://x.org")]
    [InlineData("<https://exam|ple.com>", "https://example.com")]
    [InlineData("go to https://exam|ple.com.", "https://example.com")]
    [InlineData("go to www.exam|ple.com", "https://www.example.com")]
    [InlineData("see https://en.wikipedia.org/wiki/Foo_(b|ar)", "https://en.wikipedia.org/wiki/Foo_(bar)")]
    [InlineData("see https://en.wikipedia.org/wiki/Foo_(bar)|.","https://en.wikipedia.org/wiki/Foo_(bar)")]
    [InlineData("(see https://exam|ple.com)", "https://example.com")]
    [InlineData("(see https://x.org/Foo_(b|ar))", "https://x.org/Foo_(bar)")]
    public void FindsTheLinkUnderTheCaret(string marked, string? expected) => Assert.Equal(expected, At(marked));

    [Theory]
    [InlineData("pl|ain text")]
    [InlineData("see https://example.com. Then |more")]
    [InlineData("[not a link]| (x)")]
    [InlineData("")]
    public void NoLinkOutsideLinks(string marked) => Assert.Null(At(marked.Length == 0 ? "|" : marked));
}
