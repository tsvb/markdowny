using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class ContentSecurityPolicyTests
{
    private static string Policy(string page)
    {
        const string marker = "http-equiv=\"Content-Security-Policy\" content=\"";
        var start = page.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        return page[start..page.IndexOf('"', start)];
    }

    [Fact]
    public void PreviewPolicyAllowsRemoteHttpsImagesByDefault()
    {
        var policy = Policy(MarkdownRenderer.BuildPage("", "t", "", "https://doc.markdowny/"));
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("img-src https://doc.markdowny data: https:;", policy);
        Assert.DoesNotContain("http:", policy);
        Assert.Contains("form-action 'none'", policy);
        Assert.Contains("base-uri https://doc.markdowny", policy);
        Assert.DoesNotContain("script-src", policy);
    }

    [Fact]
    public void PreviewPolicyCanBlockRemoteImages()
    {
        var policy = Policy(MarkdownRenderer.BuildPage("", "t", "", "https://doc.markdowny/", allowRemoteImages: false));
        Assert.Contains("img-src https://doc.markdowny data:;", policy);
        Assert.DoesNotContain(" https:;", policy);
    }

    [Fact]
    public void ExportBlocksScriptsButNotImages()
    {
        var page = MarkdownRenderer.BuildPage(MarkdownRenderer.ToHtml("<script>alert(1)</script>\n\n![x](x.png)"), "t", "", forExport: true);
        var policy = Policy(page);
        Assert.Contains("script-src 'none'", policy);
        Assert.Contains("object-src 'none'", policy);
        Assert.Contains("frame-src 'none'", policy);
        Assert.Contains("child-src 'none'", policy);
        Assert.DoesNotContain("default-src", policy);
        Assert.DoesNotContain("img-src", policy);
    }

    [Fact]
    public void PolicyComesBeforeDocumentContent()
    {
        var page = MarkdownRenderer.BuildPage("<p>body</p>", "t", "", "https://doc.markdowny/");
        Assert.True(page.IndexOf("Content-Security-Policy", StringComparison.Ordinal) < page.IndexOf("<base", StringComparison.Ordinal));
        Assert.True(page.IndexOf("<base", StringComparison.Ordinal) < page.IndexOf("<p>body", StringComparison.Ordinal));
    }
}
