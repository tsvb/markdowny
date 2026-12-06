using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class RenderedHtmlTests
{
    private const string Rich =
        "---\ntitle: x\n---\n\n# Title\n\nA [reference link][ref] and a footnote[^1].\n\n" +
        "- tight\n- list\n  - nested\n\n1. loose\n\n2. list\n\n- [ ] task\n- [x] done\n\n" +
        "| a | b |\n|---|:-:|\n| 1 | 2 |\n\n```cs\nvar x = 1 < 2;\n```\n\n    indented code\n\n" +
        "> quote\n> more\n\n<div class=\"box\">\n\n*inside*\n\n</div>\n\n<details>\n<summary>More</summary>\n\nHidden **text**\n\n</details>\n\n" +
        "<!-- a comment -->\n\nInline <span>html</span> and <br> a break.\n\nTerm\n: Definition\n\n$$\nx^2\n$$\n\n" +
        "Setext\n---\n\n***\n\n[ref]: https://example.com \"Title\"\n[^1]: The footnote.\n";

    [Theory]
    [InlineData(Rich)]
    [InlineData("")]
    [InlineData("just text")]
    [InlineData("<div>\n\nunclosed at the end\n")]
    [InlineData("<div>\n\n<span>\n\n</div>\n\nmisnested\n")]
    public void Groups_concatenate_to_the_same_html_as_ToHtml(string markdown)
    {
        var html = MarkdownRenderer.Render(markdown).Html;
        Assert.Equal(MarkdownRenderer.ToHtml(markdown), html.ToString());
        if (html.IsGrouped) Assert.Equal(html.ToString(), html.Groups(0, html.GroupCount).ToString());
    }

    [Fact]
    public void Each_markdown_block_is_a_group()
    {
        var html = MarkdownRenderer.Render("# A\n\npara\n\n- x\n- y\n\n```\ncode\n```\n").Html;
        Assert.True(html.IsGrouped);
        Assert.Equal(new[] { "<h1 id=\"a\">A</h1>\n", "<p>para</p>\n", "<ul>\n<li>x</li>\n<li>y</li>\n</ul>\n", "<pre><code>code\n</code></pre>\n" },
            Enumerable.Range(0, html.GroupCount).Select(i => html.Group(i).ToString()));
    }

    [Fact]
    public void Raw_html_open_across_blocks_is_one_group()
    {
        var html = MarkdownRenderer.Render("before\n\n<details>\n<summary>S</summary>\n\nHidden\n\n</details>\n\nafter\n").Html;
        Assert.True(html.IsGrouped);
        Assert.Equal(3, html.GroupCount);
        Assert.StartsWith("<details>", html.Group(1).ToString());
        Assert.EndsWith("</details>\n", html.Group(1).ToString());
        Assert.Equal("<p>after</p>\n", html.Group(2).ToString());
    }

    [Fact]
    public void Blocks_that_render_nothing_join_the_next_group()
    {
        var html = MarkdownRenderer.Render("[ref]: https://example.com\n\n[x][ref]\n").Html;
        Assert.Equal(1, html.GroupCount);
    }

    [Fact]
    public void Elements_left_open_make_the_rest_one_group()
    {
        var html = MarkdownRenderer.Render("para\n\n<div>\n\nx\n\ny\n").Html;
        Assert.True(html.IsGrouped);
        Assert.Equal(2, html.GroupCount);
        Assert.Equal("<p>para</p>\n", html.Group(0).ToString());
    }

    [Fact]
    public void Misnested_raw_html_is_not_grouped()
    {
        var html = MarkdownRenderer.Render("<div>\n\n<span>\n\n</div>\n\nafter\n").Html;
        Assert.False(html.IsGrouped);
        Assert.Equal(0, html.GroupCount);
    }

    [Theory]
    [InlineData("<div title=\"a>b\" data-x='c>d'>x</div>", true)]
    [InlineData("<DIV>x</div>", true)]
    [InlineData("<svg><path d=\"M0\"/></svg>", true)]
    [InlineData("<div/>", false)]
    [InlineData("<textarea><b></textarea>", true)]
    [InlineData("<style>a > b { }</style>", true)]
    [InlineData("<!-- <div> -->", true)]
    [InlineData("<!---->", true)]
    [InlineData("<!-->", true)]
    [InlineData("<!-- open", false)]
    [InlineData("<plaintext>", false)]
    [InlineData("<p>a<div>b</div></p>", true)]
    [InlineData("a < b and <3", true)]
    [InlineData("<!DOCTYPE html><?xml x?>", true)]
    [InlineData("<br><img src=x><hr/>", true)]
    [InlineData("<b><i></b></i>", false)]
    public void Nesting_follows_open_elements(string html, bool closed)
    {
        var nesting = new HtmlNesting();
        nesting.Scan(html);
        Assert.Equal(closed, nesting.IsClosed);
    }

    [Theory]
    [InlineData("<b><i></b></i>")]
    [InlineData("<script>x</script>")]
    [InlineData("<div class=\"x")]
    [InlineData("</div>")]
    [InlineData("<")]
    public void Nesting_fails_on_html_it_cannot_follow(string html)
    {
        var nesting = new HtmlNesting();
        nesting.Scan(html);
        Assert.True(nesting.Failed);
    }

    [Fact]
    public void Nesting_carries_over_between_pieces()
    {
        var nesting = new HtmlNesting();
        nesting.Scan("<details>\n");
        Assert.False(nesting.IsClosed);
        nesting.Scan("<p>x</p>\n<!-- a ");
        Assert.False(nesting.IsClosed);
        nesting.Scan("comment -->\n</details>\n");
        Assert.True(nesting.IsClosed);
    }

    [Fact]
    public void Compare_finds_the_changed_groups()
    {
        RenderedHtml Html(string markdown) => MarkdownRenderer.Render(markdown).Html;
        var old = Html("a\n\nb\n\nc\n\nd\n");

        Assert.Equal(new GroupChange(4, 4, 4), RenderedHtml.Compare(old, Html("a\n\nb\n\nc\n\nd\n")));
        Assert.True(RenderedHtml.Compare(old, Html("a\n\nb\n\nc\n\nd\n")).IsEmpty);
        Assert.Equal(new GroupChange(1, 2, 2), RenderedHtml.Compare(old, Html("a\n\nB\n\nc\n\nd\n")));
        Assert.Equal(new GroupChange(0, 0, 1), RenderedHtml.Compare(old, Html("new\n\na\n\nb\n\nc\n\nd\n")));
        Assert.Equal(new GroupChange(4, 4, 5), RenderedHtml.Compare(old, Html("a\n\nb\n\nc\n\nd\n\ne\n")));
        Assert.Equal(new GroupChange(1, 3, 1), RenderedHtml.Compare(old, Html("a\n\nd\n")));
        // A repeated block at the edit: the end match doesn't overlap the start match.
        Assert.Equal(new GroupChange(2, 2, 3), RenderedHtml.Compare(Html("a\n\na\n"), Html("a\n\na\n\na\n")));
    }
}
