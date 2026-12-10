using System.Text;
using Markdowny.Core.Markdown;

namespace Markdowny.Core.Tests;

public class MarkdownSnapshotTests
{
    /// <summary>Blocks the random documents are made of, chosen for the ways Markdown reaches between blocks.</summary>
    private static readonly string[] Blocks =
    [
        "# Title",
        "## Section",
        "Setext\n===",
        "Another\n---",
        "A paragraph with *emphasis* and `code`.",
        "A paragraph\nthat goes on\nfor lines.",
        "- one\n- two\n- three",
        "- loose\n\n- list",
        "1. first\n2. second",
        "* [ ] task\n* [x] done",
        "> quote\n> more",
        "> - list in a quote",
        "```\ncode\n\nmore code\n```",
        "```js\nlet a = [1];\n```",
        "~~~\ntilde\n~~~",
        "    indented code",
        "| a | b |\n|---|---|\n| 1 | 2 |",
        "<div>\n\nInside a div.\n\n</div>",
        "<details>",
        "</details>",
        "<!-- a comment -->",
        "<!--\nopen comment",
        "$$\nx^2\n$$",
        ":::note\ncontainer\n:::",
        "Term\n:   Definition",
        "***",
        "A [link](https://example.com) and ![img](a.png).",
        "Text with <span>html</span>.",
        "| x |\n|---|",
        "Line with trailing  \nbreak",
    ];

    /// <summary>Pieces an edit types, deletes or replaces with.</summary>
    private static readonly string[] Pieces =
    [
        "\n", "\n\n", "```", "~~~", "- ", "1. ", "# ", "===", "---", "> ", "|", "    ", "<div>", "</div>",
        "<!--", "-->", "$$", ":::", "text", "*", "`", "[x]", "[ref]", "[^1]", "[a]: https://x", "*[A]: b",
        "\r", "  ", ":   ", "<details>", "---\ntitle: x\n---", "\t", "a",
    ];

    /// <summary>
    /// Random documents, each edited at random 25 times; every version must render as the whole
    /// text does. Set MARKDOWNY_FUZZ_DOCUMENTS (and MARKDOWNY_FUZZ_SEED) for a longer run.
    /// </summary>
    [Fact]
    public void RandomEditsRenderAsTheWholeDocumentDoes()
    {
        var documents = int.TryParse(Environment.GetEnvironmentVariable("MARKDOWNY_FUZZ_DOCUMENTS"), out var n) ? n : 120;
        var seed = int.TryParse(Environment.GetEnvironmentVariable("MARKDOWNY_FUZZ_SEED"), out var s) ? s : 1209;
        var random = new Random(seed);
        var incremental = 0;
        var updates = 0;
        for (var doc = 0; doc < documents; doc++)
        {
            var text = RandomDocument(random, random.Next(3, 40));
            var snapshot = MarkdownSnapshot.Update(null, text, 0, CancellationToken.None);
            AssertSameAsFullRender(text, snapshot, "the first render");
            for (var edit = 0; edit < 25; edit++)
            {
                var edited = RandomEdit(random, text);
                snapshot = MarkdownSnapshot.Update(snapshot, edited, 0, CancellationToken.None);
                AssertSameAsFullRender(edited, snapshot, $"document {doc}, edit {edit}");
                if (snapshot.WasIncremental) incremental++;
                updates++;
                text = edited;
            }
        }
        // Many edits must take the incremental path, or this test proves little. (Some pieces, a
        // definition or a lone "\r", make every later edit of that document a whole render.)
        Assert.True(incremental > updates / 5, $"Only {incremental} of {updates} updates were incremental.");
    }

    [Fact]
    public void TypingInALongDocumentReparsesOnlyAroundTheCaret()
    {
        var text = string.Join("\n\n", Enumerable.Range(0, 2000).Select(i => i % 10 == 0 ? $"## Section {i}" : $"Paragraph {i} with some words."));
        var snapshot = MarkdownSnapshot.Create(text);
        var at = text.IndexOf("Paragraph 1001", StringComparison.Ordinal);
        foreach (var c in "typed text")
        {
            at += 1;
            text = text.Insert(at, c.ToString());
            snapshot = MarkdownSnapshot.Update(snapshot, text);
            Assert.True(snapshot.WasIncremental);
        }
        AssertSameAsFullRender(text, snapshot, "after typing");
    }

    [Fact]
    public void AFenceOpenedMidDocumentRunsToTheEnd()
    {
        var text = string.Join("\n\n", Enumerable.Range(0, 50).Select(i => $"Paragraph {i}"));
        var snapshot = MarkdownSnapshot.Update(null, text, 0, CancellationToken.None);
        var edited = text.Insert(text.IndexOf("Paragraph 20", StringComparison.Ordinal), "```\n");
        snapshot = MarkdownSnapshot.Update(snapshot, edited, 0, CancellationToken.None);
        AssertSameAsFullRender(edited, snapshot, "after opening a fence");
        Assert.False(snapshot.WasIncremental);
    }

    [Fact]
    public void ReferenceLinksAreRenderedWithTheWholeDocument()
    {
        var text = "# Intro\n\n" + string.Join("\n\n", Enumerable.Range(0, 50).Select(i => $"Paragraph {i}"));
        var snapshot = MarkdownSnapshot.Update(null, text, 0, CancellationToken.None);
        // "[Intro]" links to the heading, which the window doesn't contain.
        var edited = text.Replace("Paragraph 30", "See [Intro]", StringComparison.Ordinal);
        snapshot = MarkdownSnapshot.Update(snapshot, edited, 0, CancellationToken.None);
        AssertSameAsFullRender(edited, snapshot, "after adding a heading link");
        Assert.Contains("href=\"#intro\"", snapshot.Rendered.Html.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingAHeadingRendersTheWholeDocument()
    {
        var text = "# Same\n\n" + string.Join("\n\n", Enumerable.Range(0, 30).Select(i => $"Paragraph {i}")) + "\n\n# Same\n\n# Other\n";
        var snapshot = MarkdownSnapshot.Update(null, text, 0, CancellationToken.None);
        // The second "Same" is "same-1"; renaming the first changes it to "same".
        var edited = "# Renamed" + text[6..];
        snapshot = MarkdownSnapshot.Update(snapshot, edited, 0, CancellationToken.None);
        AssertSameAsFullRender(edited, snapshot, "after renaming a heading");
        Assert.False(snapshot.WasIncremental);
    }

    [Fact]
    public void ShortDocumentsAreRenderedWhole()
    {
        var snapshot = MarkdownSnapshot.Create("# a\n\nb\n");
        snapshot = MarkdownSnapshot.Update(snapshot, "# a\n\nbc\n");
        Assert.False(snapshot.WasIncremental);
        Assert.Same(snapshot, MarkdownSnapshot.Update(snapshot, "# a\n\nbc\n"));
    }

    [Fact]
    public void ADocumentNestedTooDeeplyGetsTheNotice()
    {
        var snapshot = MarkdownSnapshot.Update(null, "a\n\nb\n", 0, CancellationToken.None);
        var deep = new string('>', 200) + " x\n";
        snapshot = MarkdownSnapshot.Update(snapshot, "a\n\n" + deep, 0, CancellationToken.None);
        Assert.True(snapshot.Rendered.IsTooDeeplyNested);
        snapshot = MarkdownSnapshot.Update(snapshot, "a\n\nb\n", 0, CancellationToken.None);
        AssertSameAsFullRender("a\n\nb\n", snapshot, "after the nesting is removed");
    }

    private static void AssertSameAsFullRender(string text, MarkdownSnapshot snapshot, string when)
    {
        var expected = MarkdownRenderer.Render(text);
        var actual = snapshot.Rendered;
        var context = $"{when}, text:\n{text}";
        Assert.True(expected.Html.Span.SequenceEqual(actual.Html.Span), $"HTML differs {context}\nExpected:\n{expected.Html}\nActual:\n{actual.Html}");
        Assert.True(expected.Html.IsGrouped == actual.Html.IsGrouped, $"Grouping differs {context}");
        Assert.True(expected.Html.GroupCount == actual.Html.GroupCount, $"Group count {expected.Html.GroupCount} vs {actual.Html.GroupCount} {context}");
        for (var i = 0; i < expected.Html.GroupCount; i++)
        {
            Assert.True(expected.Html.Group(i).SequenceEqual(actual.Html.Group(i)), $"Group {i} differs {context}");
        }
        Assert.True(expected.Outline.SequenceEqual(actual.Outline),
            $"Outline differs {context}\nExpected: {string.Join("; ", expected.Outline)}\nActual: {string.Join("; ", actual.Outline)}");
        Assert.Equal(expected.IsTooDeeplyNested, actual.IsTooDeeplyNested);
        Assert.Equal(expected.Language, actual.Language);
    }

    private static string RandomDocument(Random random, int blocks)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < blocks; i++)
        {
            if (i > 0) sb.Append(random.Next(5) == 0 ? "\n" : "\n\n");
            sb.Append(Blocks[random.Next(Blocks.Length)]);
        }
        if (random.Next(2) == 0) sb.Append('\n');
        return random.Next(4) == 0 ? sb.ToString().Replace("\n", "\r\n", StringComparison.Ordinal) : sb.ToString();
    }

    private static string RandomEdit(Random random, string text)
    {
        var at = random.Next(text.Length + 1);
        switch (random.Next(6))
        {
            case 0:
            case 1:
                return text.Insert(at, Pieces[random.Next(Pieces.Length)]);
            case 2:
                return text.Insert(at, ((char)random.Next('a', 'z' + 1)).ToString());
            case 3:
                return at < text.Length ? text.Remove(at, Math.Min(text.Length - at, random.Next(1, 8))) : text + "x";
            case 4:
                return text.Insert(at, Blocks[random.Next(Blocks.Length)] + "\n\n");
            default:
                var length = Math.Min(text.Length - at, random.Next(0, 20));
                return text.Remove(at, length).Insert(at, Pieces[random.Next(Pieces.Length)]);
        }
    }
}
