using System.Text;
using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class ClipboardHtmlTests
{
    /// <summary>Reads a CF_HTML string the way a pasting app does: by its header's UTF-8 byte offsets.</summary>
    private static (string Html, string Fragment, string? SourceUrl) Parse(string cfHtml)
    {
        var bytes = Encoding.UTF8.GetBytes(cfHtml);
        int Offset(string name)
        {
            var at = cfHtml.IndexOf(name + ":", StringComparison.Ordinal);
            Assert.True(at >= 0, $"{name} is missing");
            return int.Parse(cfHtml.AsSpan(at + name.Length + 1, 10));
        }
        string Slice(int start, int end) => Encoding.UTF8.GetString(bytes, start, end - start);
        var sourceAt = cfHtml.IndexOf("SourceURL:", StringComparison.Ordinal);
        string? source = null;
        if (sourceAt >= 0)
        {
            var lineEnd = cfHtml.IndexOf("\r\n", sourceAt, StringComparison.Ordinal);
            source = cfHtml[(sourceAt + "SourceURL:".Length)..lineEnd];
        }
        Assert.StartsWith("Version:0.9\r\n", cfHtml, StringComparison.Ordinal);
        var startHtml = Offset("StartHTML");
        var endHtml = Offset("EndHTML");
        Assert.Equal(bytes.Length, endHtml);
        return (Slice(startHtml, endHtml), Slice(Offset("StartFragment"), Offset("EndFragment")), source);
    }

    [Theory]
    [InlineData("<p>plain</p>\n")]
    [InlineData("<p>naïve café — 日本語 🙂</p>\n")]
    [InlineData("")]
    public void Format_offsets_point_at_the_page_and_the_fragment(string fragment)
    {
        var (html, parsed, source) = Parse(ClipboardHtml.Format(fragment, null));
        Assert.Equal(fragment, parsed);
        Assert.StartsWith("<html>", html);
        Assert.EndsWith("</html>", html);
        Assert.Contains("<!--StartFragment-->" + fragment + "<!--EndFragment-->", html);
        Assert.Null(source);
        Assert.DoesNotContain("<base", html);
    }

    [Fact]
    public void Format_with_a_source_url_names_it_as_the_base()
    {
        var (html, fragment, source) = Parse(ClipboardHtml.Format("<p>é</p>", "file:///C:/docs/a&b.md"));
        Assert.Equal("<p>é</p>", fragment);
        Assert.Equal("file:///C:/docs/a&b.md", source);
        Assert.Contains("<base href=\"file:///C:/docs/a&amp;b.md\">", html);
    }

    [Theory]
    [InlineData(@"C:\docs\notes.md", "file:///C:/docs/notes.md")]
    [InlineData(@"D:\My Notes\a#1 100%.md", "file:///D:/My%20Notes/a%231%20100%25.md")]
    [InlineData(@"\\server\share\notes.md", null)] // Another computer: no base pointing there.
    [InlineData("//server/share/notes.md", null)]
    [InlineData("notes.md", null)]
    [InlineData(null, null)]
    public void Source_url_is_given_for_documents_on_a_local_drive(string? path, string? expected) =>
        Assert.Equal(expected, ClipboardHtml.SourceUrl(path));

    [Fact]
    public void Whole_document_is_rendered_when_nothing_is_selected()
    {
        var clip = ClipboardHtml.Create("# Title\n\nSome **bold** text.\n", null, null);
        Assert.Equal("<h1 id=\"title\">Title</h1>\n<p>Some <strong>bold</strong> text.</p>\n", clip.Fragment);
        Assert.Equal(clip.Fragment, Parse(clip.ClipboardFormat).Fragment);
    }

    [Fact]
    public void Only_the_selection_is_rendered()
    {
        var clip = ClipboardHtml.Create("# Title\n\nFirst.\n\nSecond *one*.\n", "Second *one*.", null);
        Assert.Equal("<p>Second <em>one</em>.</p>\n", clip.Fragment);
    }

    [Fact]
    public void Front_matter_is_not_copied()
    {
        var clip = ClipboardHtml.Create("---\ntitle: x\n---\nBody\n", "", null);
        Assert.Equal("<p>Body</p>\n", clip.Fragment);
    }

    [Fact]
    public void Selection_keeps_reference_links_from_the_rest_of_the_document()
    {
        const string doc = "See [the site][site] and [docs].\n\nOther text.\n\n[site]: https://example.com \"Example\"\n> [docs]: <https://example.com/docs>\n";
        var clip = ClipboardHtml.Create(doc, "See [the site][site] and [docs].", null);
        Assert.Equal("<p>See <a href=\"https://example.com\" title=\"Example\">the site</a> and <a href=\"https://example.com/docs\">docs</a>.</p>\n", clip.Fragment);
    }

    [Fact]
    public void Selection_wins_over_a_document_definition_of_the_same_label()
    {
        const string doc = "[a]: https://doc.example\n";
        var clip = ClipboardHtml.Create(doc, "[x][a]\n\n[a]: https://selection.example", null);
        Assert.Equal("<p><a href=\"https://selection.example\">x</a></p>\n", clip.Fragment);
    }

    [Fact]
    public void Reference_definitions_are_single_lines_of_the_document()
    {
        Assert.Equal(string.Empty, ClipboardHtml.ReferenceDefinitions("No links here.\n"));
        Assert.Equal("\n\n[a]: /x\n[b]: /y 'B'\n", ClipboardHtml.ReferenceDefinitions("[a]: /x\n\ntext\n\n- [b]: /y 'B'\n"));
        // A definition over two lines is left out rather than copied in part.
        Assert.Equal(string.Empty, ClipboardHtml.ReferenceDefinitions("[a]:\n/x\n"));
        Assert.Equal(string.Empty, ClipboardHtml.ReferenceDefinitions(new string('>', 200) + " x"));
    }

    [Fact]
    public void Copy_is_sanitized_like_an_export()
    {
        var clip = ClipboardHtml.Create("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">\n\n![x](//host/share/x.png)\n", null, null);
        Assert.DoesNotContain("<meta http-equiv", clip.Fragment);
        Assert.DoesNotContain("//host", clip.Fragment);
    }

    [Fact]
    public void Relative_images_are_left_as_written_with_the_document_as_base()
    {
        var clip = ClipboardHtml.Create("![logo](images/logo.png)\n", null, @"C:\docs\readme.md");
        Assert.Contains("src=\"images/logo.png\"", clip.Fragment);
        var (html, _, source) = Parse(clip.ClipboardFormat);
        Assert.Equal("file:///C:/docs/readme.md", source);
        Assert.Contains("<base href=\"file:///C:/docs/readme.md\">", html);
    }

    [Fact]
    public void Too_deeply_nested_markdown_throws()
    {
        Assert.Throws<MarkdownTooDeepException>(() => ClipboardHtml.Create(new string('>', 200) + " x", null, null));
        Assert.Throws<MarkdownTooDeepException>(() => ClipboardHtml.Create("fine", new string('[', 2000), null));
    }
}
