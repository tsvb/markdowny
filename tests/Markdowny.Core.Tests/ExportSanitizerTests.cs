using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class ExportSanitizerTests
{
    [Theory]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">")]
    [InlineData("<META HTTP-EQUIV=refresh CONTENT=0;url=https://evil.example>")]
    [InlineData("<meta/http-equiv=refresh content=0;url=https://evil.example>")]
    [InlineData("<p>text <meta\nhttp-equiv=\"refresh\" content=\"0;url=x\"> more</p>")]
    [InlineData("<link rel=\"stylesheet\" href=\"//host/share/x.css\">")]
    [InlineData("<base href=\"https://evil.example/\">")]
    [InlineData("<div>\n<meta http-equiv=\"refresh\" content=\"0;url=x\">\n</div>")]
    public void Export_removes_meta_base_and_link(string markdown)
    {
        var html = MarkdownRenderer.ToExportHtml(markdown);
        Assert.DoesNotMatch("(?i)<(meta|base|link)[\\s/>]", html);
    }

    [Theory]
    [InlineData("a<meta x=\"1>2\">b", "ab")]
    [InlineData("a<meta x='1>2'>b", "ab")]
    [InlineData("a<meta x=1>b", "ab")]
    [InlineData("a<meta a /=\"x>b", "ab")] // "/" then "=" starts an attribute name ("=\"x"), not a quoted value.
    [InlineData("a<meta", "a<meta")] // Not a tag until something follows the name.
    [InlineData("a<metadata>b", "a<metadata>b")]
    [InlineData("a<meta x=\"never closed", "a")]
    public void Removal_ends_where_a_browser_ends_the_tag(string html, string expected) =>
        Assert.Equal(expected, ExportSanitizer.RemoveHeadElements(html));

    [Theory]
    [InlineData("<<meta >meta http-equiv=refresh content=0>")]
    [InlineData("<li<link >nk rel=stylesheet href=x.css>")]
    public void Tags_joined_by_a_removal_are_escaped(string html)
    {
        var result = ExportSanitizer.RemoveHeadElements(html);
        Assert.DoesNotMatch("(?i)<(meta|base|link)[\\s/>]", result);
        Assert.Contains("&lt;", result);
    }

    [Theory]
    [InlineData("//host/share/x.png")]
    [InlineData("\\\\\\\\host\\share\\x.png")] // Markdown backslash escapes: \\host\share\x.png
    [InlineData("file://host/share/x.png")]
    [InlineData("FILE:///C:/x.png")]
    public void Export_drops_markdown_images_on_other_computers(string url)
    {
        var html = MarkdownRenderer.ToExportHtml($"![x]({url})\n\n![y][ref]\n\n[ref]: {url}");
        Assert.DoesNotContain("host", html);
        Assert.DoesNotContain("file:", html, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, html.Split("<img src=\"\"").Length - 1);
    }

    [Fact]
    public void Export_keeps_ordinary_images_and_links()
    {
        var html = MarkdownRenderer.ToExportHtml("![a](images/a.png) ![b](https://x.org/b.png) [share](//host/share/doc.md)");
        Assert.Contains("src=\"images/a.png\"", html);
        Assert.Contains("src=\"https://x.org/b.png\"", html);
        Assert.Contains("href=\"//host/share/doc.md\"", html);
    }

    [Theory]
    [InlineData(" //host/x", true)]
    [InlineData("\t\\/host/x", true)]
    [InlineData("/\n/host/x", true)]
    [InlineData("fi\tle:x", true)]
    [InlineData("/images/x.png", false)]
    [InlineData("https://x.org/a.png", false)]
    [InlineData("profile:x", false)]
    [InlineData("", false)]
    public void Network_and_file_urls_are_recognized_as_a_browser_reads_them(string url, bool expected) =>
        Assert.Equal(expected, ExportSanitizer.IsNetworkOrFileUrl(url));

    [Fact]
    public void Export_of_ordinary_documents_matches_the_preview()
    {
        const string markdown = "# Title\n\nSome *text* with <span>html</span> and `<meta>` in code.\n\n```html\n<meta charset=\"utf-8\">\n```\n";
        Assert.Equal(MarkdownRenderer.ToHtml(markdown), MarkdownRenderer.ToExportHtml(markdown));
    }
}
