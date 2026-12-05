using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class MarkdownHighlighterTests
{
    /// <summary>Highlights the lines and describes each span as "line:text=Kind" or "line:text=Kind+Style".</summary>
    private static string[] Describe(string[] lines, int firstLine = 0, MarkdownBlockState state = default)
    {
        var spans = new List<MarkdownSpan>();
        MarkdownHighlighter.Highlight(lines, firstLine, state, spans);
        return spans.Select(s =>
        {
            var text = lines[s.Line].Substring(s.Start, s.Length);
            var style = s.Style == MarkdownTextStyle.None ? "" : "+" + s.Style;
            return $"{s.Line}:{text}={s.Kind}{style}";
        }).ToArray();
    }

    private static string[] Describe(string line) => Describe([line], firstLine: 5);

    [Theory]
    [InlineData("GitHub-flavored Markdown")]
    [InlineData("a - b + c * d")]
    [InlineData("snake_case_name and file_name")]
    [InlineData("Price: 5 > 4")]
    public void PlainTextHasNoHighlights(string line) => Assert.Empty(Describe(line));

    [Fact]
    public void CodeSpanHidesMarkdownInside() =>
        Assert.Equal(["0:`=Syntax", "0:Ctrl+Shift+P **x**=Code", "0:`=Syntax"], Describe("`Ctrl+Shift+P **x**`"));

    [Fact]
    public void CodeSpanWithDoubleBackticks() =>
        Assert.Equal(["0:``=Syntax", "0:a ` b=Code", "0:``=Syntax"], Describe("``a ` b``"));

    [Theory]
    [InlineData("- item", "-")]
    [InlineData("  * nested", "*")]
    [InlineData("12. twelfth", "12.")]
    [InlineData("3) third", "3)")]
    public void ListMarkerOnlyAtLineStart(string line, string marker) =>
        Assert.Equal([$"0:{marker}=ListMarker"], Describe(line));

    [Fact]
    public void TaskBoxIsPartOfTheMarker() =>
        Assert.Equal(["0:-=ListMarker", "0:[x]=ListMarker"], Describe("- [x] done"));

    [Fact]
    public void QuoteMarkersAndText() =>
        Assert.Equal(["0:>=Syntax", "0:>=Syntax", "0:nested=Quote"], Describe("> > nested"));

    [Fact]
    public void AtxHeading() =>
        Assert.Equal(["0:##=Syntax", "0: Title=Heading+Bold"], Describe("## Title"));

    [Fact]
    public void AtxHeadingWithClosingHashes() =>
        Assert.Equal(["0:#=Syntax", "0: Title =Heading+Bold", "0:#=Syntax"], Describe("# Title #"));

    [Fact]
    public void HashWithoutSpaceIsNotAHeading() => Assert.Empty(Describe("#hashtag"));

    [Fact]
    public void BoldAndItalic() =>
        Assert.Equal(
            ["0:**=Syntax", "0:bold=Text+Bold", "0:**=Syntax", "0:*=Syntax", "0:it=Text+Italic", "0:*=Syntax"],
            Describe("**bold** and *it*"));

    [Fact]
    public void BoldItalicTogether() =>
        Assert.Equal(["0:***=Syntax", "0:both=Text+Bold, Italic", "0:***=Syntax"], Describe("***both***"));

    [Fact]
    public void UnderscoreEmphasisNeedsWordBoundaries()
    {
        Assert.Equal(["0:_=Syntax", "0:it=Text+Italic", "0:_=Syntax"], Describe("_it_"));
        Assert.Empty(Describe("file_name_here"));
    }

    [Theory]
    [InlineData("**_x_**")]
    [InlineData("*__x__*")]
    public void NestedStarAndUnderscoreEmphasis(string line) =>
        Assert.Contains("0:x=Text+Bold, Italic", Describe(line));

    [Fact]
    public void EscapedMarkersAreNotEmphasis() =>
        Assert.Equal(["0:\\=Syntax", "0:\\=Syntax"], Describe("\\*not italic\\*"));

    [Fact]
    public void Strikethrough() =>
        Assert.Equal(["0:~~=Syntax", "0:gone=Strikethrough", "0:~~=Syntax"], Describe("~~gone~~"));

    [Fact]
    public void InlineLink() =>
        Assert.Equal(["0:[=Syntax", "0:text=Link", "0:](=Syntax", "0:https://x.org=Url", "0:)=Syntax"], Describe("[text](https://x.org)"));

    [Fact]
    public void ImageMarkerIsSyntax() =>
        Assert.Equal(["0:![=Syntax", "0:alt=Link", "0:](=Syntax", "0:a.png=Url", "0:)=Syntax"], Describe("![alt](a.png)"));

    [Fact]
    public void BoldInsideLinkKeepsLinkColor() =>
        Assert.Contains("0:bold=Link+Bold", Describe("[**bold**](u)"));

    [Fact]
    public void BareUrlWithoutTrailingPunctuation() =>
        Assert.Equal(["0:https://example.com=Link+Underline"], Describe("see https://example.com."));

    [Fact]
    public void Autolink() =>
        Assert.Equal(["0:<=Syntax", "0:https://a.b=Url+Underline", "0:>=Syntax"], Describe("<https://a.b>"));

    [Fact]
    public void InlineHtmlTag() =>
        Assert.Equal(["0:<kbd>=Html", "0:</kbd>=Html"], Describe("<kbd>Ctrl</kbd>"));

    [Fact]
    public void FootnoteReferenceAndDefinition()
    {
        Assert.Equal(["0:[^1]=Link"], Describe("Markdig.[^1]"));
        Assert.Equal(["0:[=Syntax", "0:^1=Link", "0:]:=Syntax"], Describe("[^1]: Including tables."));
    }

    [Fact]
    public void LinkReferenceDefinition() =>
        Assert.Equal(["0:[=Syntax", "0:id=Link", "0:]:=Syntax", "0:https://x.org=Url"], Describe("[id]: https://x.org"));

    [Fact]
    public void TablePipesAndDelimiterRowAreSyntax()
    {
        string[] lines = ["| Shortcut | Action |", "| -------- | ------ |", "| Ctrl+B   | Bold   |"];
        Assert.Equal(
            ["0:|=Syntax", "0:|=Syntax", "0:|=Syntax", "1:| -------- | ------ |=Syntax", "2:|=Syntax", "2:|=Syntax", "2:|=Syntax"],
            Describe(lines, firstLine: 3));
    }

    [Fact]
    public void ThematicBreak() => Assert.Equal(["0:---=Syntax"], Describe("---"));

    [Fact]
    public void SetextHeading() =>
        Assert.Equal(["0:Title=Heading+Bold", "1:=====" + "=Syntax"], Describe(["Title", "====="], firstLine: 3));

    [Fact]
    public void ListItemAboveDashesIsNotAHeading() =>
        Assert.Equal(["0:-=ListMarker", "1:---=Syntax"], Describe(["- item", "---"], firstLine: 3));

    [Fact]
    public void FencedCodeBlock()
    {
        string[] lines = ["```csharp", "var x = **1**;", "```", "after *it*"];
        Assert.Equal(
            ["0:```csharp=Syntax", "1:var x = **1**;=Code", "2:```=Syntax", "3:*=Syntax", "3:it=Text+Italic", "3:*=Syntax"],
            Describe(lines, firstLine: 3));
    }

    [Fact]
    public void FenceOpenedAboveTheVisibleLines()
    {
        // The opening fence has scrolled out of view: its state is carried in.
        var state = MarkdownBlockState.Initial;
        string[] document = ["# Code", "```", "line 1", "line 2", "```", "text"];
        for (var i = 0; i < 3; i++) state = MarkdownHighlighter.Advance(state, document[i], i);
        Assert.Equal(MarkdownBlock.FencedCode, state.Block);

        Assert.Equal(["0:line 2=Code", "1:```=Syntax"], Describe(document[3..], firstLine: 3, state: state));
    }

    [Fact]
    public void LongerFenceNeedsLongerClose()
    {
        string[] lines = ["````", "```", "````", "x"];
        Assert.Equal(["0:````=Syntax", "1:```=Code", "2:````=Syntax"], Describe(lines, firstLine: 3));
    }

    [Fact]
    public void FrontMatterOnlyAtDocumentStart()
    {
        string[] lines = ["---", "title: *x*", "---", "# H"];
        Assert.Equal(
            ["0:---=FrontMatter", "1:title: *x*=FrontMatter", "2:---=FrontMatter", "3:#=Syntax", "3: H=Heading+Bold"],
            Describe(lines, firstLine: 0));
        Assert.Contains("1:title: =Heading+Bold", Describe(lines, firstLine: 10)); // setext-style "---" below a line
    }

    [Fact]
    public void RandomMarkdownNeverThrowsAndStaysInRange()
    {
        // Lines built from Markdown punctuation, so every rule sees odd and unbalanced input.
        const string alphabet = "*_`~[]()!<>#-+|:\\^=. ax1\t";
        var random = new Random(1234);
        var spans = new List<MarkdownSpan>();
        for (var round = 0; round < 3000; round++)
        {
            var lines = Enumerable.Range(0, random.Next(1, 6))
                .Select(_ => new string(Enumerable.Range(0, random.Next(0, 30)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray()))
                .ToArray();
            spans.Clear();
            MarkdownHighlighter.Highlight(lines, random.Next(-1, 3), default, spans);
            foreach (var span in spans)
            {
                Assert.InRange(span.Start, 0, lines[span.Line].Length - 1);
                Assert.InRange(span.Start + span.Length, 1, lines[span.Line].Length);
            }
        }
    }

    [Fact]
    public void MultiLineHtmlComment() =>
        Assert.Equal(["0:<!--=Comment", "1:hidden *x*=Comment", "2:-->=Comment"], Describe(["<!--", "hidden *x*", "-->", "text"], firstLine: 3));
}
