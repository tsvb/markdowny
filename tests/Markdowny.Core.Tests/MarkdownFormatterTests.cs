using Markdowny.Core.Editing;

namespace Markdowny.Core.Tests;

public class MarkdownFormatterTests
{
    /// <summary>Runs a command on text where "|" marks the caret or "[...]" marks the selection.</summary>
    internal static string Run(string marked, Func<EditorState, LineEdit?> command)
    {
        var state = Parse(marked);
        var edit = command(state);
        if (edit is null) return "(none)";
        var lines = edit.ApplyTo(state.Lines);
        return Mark(lines, edit.SelectionStart, edit.SelectionEnd);
    }

    internal static EditorState Parse(string marked)
    {
        marked = marked.Replace("\r\n", "\n");
        int start, end;
        string text;
        if (marked.Contains('|'))
        {
            start = end = marked.IndexOf('|');
            text = marked.Remove(start, 1);
        }
        else
        {
            start = marked.IndexOf('[');
            end = marked.IndexOf(']') - 1;
            text = marked.Remove(end + 1, 1).Remove(start, 1);
        }
        return EditorState.FromText(text, start, end - start);
    }

    internal static string Mark(IReadOnlyList<string> lines, TextPos start, TextPos end)
    {
        var copy = lines.ToList();
        if (start == end)
        {
            copy[start.Line] = copy[start.Line].Insert(start.Col, "|");
        }
        else
        {
            copy[end.Line] = copy[end.Line].Insert(end.Col, "]");
            copy[start.Line] = copy[start.Line].Insert(start.Col, "[");
        }
        return string.Join('\n', copy);
    }

    [Theory]
    [InlineData("say [hello] there", "say **[hello]** there")]
    [InlineData("say **[hello]** there", "say [hello] there")]
    [InlineData("say [**hello**] there", "say [hello] there")]
    [InlineData("say hel|lo there", "say **[hello]** there")]
    [InlineData("say | there", "say **|** there")]
    [InlineData("say **|** there", "say | there")]
    public void Bold_toggles(string input, string expected) =>
        Assert.Equal(expected, Run(input, s => MarkdownFormatter.ToggleInline(s, InlineStyle.Bold)));

    [Theory]
    [InlineData("a [word] b", "a *[word]* b")]
    [InlineData("a *[word]* b", "a [word] b")]
    [InlineData("a **[word]** b", "a ***[word]*** b")]
    [InlineData("a ***[word]*** b", "a **[word]** b")]
    public void Italic_distinguishes_bold_markers(string input, string expected) =>
        Assert.Equal(expected, Run(input, s => MarkdownFormatter.ToggleInline(s, InlineStyle.Italic)));

    [Fact]
    public void Code_and_strikethrough_wrap() =>
        Assert.Equal("~~[gone]~~ `x`", Run("[gone] `x`", s => MarkdownFormatter.ToggleInline(s, InlineStyle.Strikethrough)));

    [Fact]
    public void Inline_style_across_lines_wraps_ends() =>
        Assert.Equal("a **[b\nc]** d", Run("a [b\nc] d", s => MarkdownFormatter.ToggleInline(s, InlineStyle.Bold)));

    [Theory]
    [InlineData("Ti|tle", 2, "## Ti|tle")]
    [InlineData("## Ti|tle", 2, "Ti|tle")]
    [InlineData("## Ti|tle", 1, "# Ti|tle")]
    [InlineData("|", 3, "### |")]
    public void Heading_sets_and_toggles(string input, int level, string expected) =>
        Assert.Equal(expected, Run(input, s => MarkdownFormatter.SetHeading(s, level)));

    [Fact]
    public void Heading_level_parsing()
    {
        Assert.Equal(3, MarkdownFormatter.HeadingLevel("### x"));
        Assert.Equal(0, MarkdownFormatter.HeadingLevel("#hashtag"));
        Assert.Equal(0, MarkdownFormatter.HeadingLevel("####### seven"));
    }

    [Fact]
    public void Bullet_list_adds_and_removes()
    {
        Assert.Equal("[- one\n- two]", Run("[one\ntwo]", s => MarkdownFormatter.ToggleBlock(s, BlockStyle.BulletList)));
        Assert.Equal("[one\ntwo]", Run("[- one\n- two]", s => MarkdownFormatter.ToggleBlock(s, BlockStyle.BulletList)));
    }

    [Fact]
    public void Numbered_list_numbers_lines_and_replaces_bullets() =>
        Assert.Equal("[1. one\n2. two]", Run("[- one\n- two]", s => MarkdownFormatter.ToggleBlock(s, BlockStyle.NumberedList)));

    [Fact]
    public void Task_list_and_quote()
    {
        Assert.Equal("- [ ] bu|y milk", Run("bu|y milk", s => MarkdownFormatter.ToggleBlock(s, BlockStyle.TaskList)));
        Assert.Equal("> qu|ote", Run("qu|ote", s => MarkdownFormatter.ToggleBlock(s, BlockStyle.Quote)));
        Assert.Equal("qu|ote", Run("> qu|ote", s => MarkdownFormatter.ToggleBlock(s, BlockStyle.Quote)));
    }

    [Fact]
    public void Selection_ending_at_column_zero_excludes_that_line() =>
        Assert.Equal("[- one\n]two", Run("[one\n]two", s => MarkdownFormatter.ToggleBlock(s, BlockStyle.BulletList)));

    [Fact]
    public void Link_wraps_selected_text_and_selects_url()
    {
        var state = Parse("see [docs] now");
        var edit = MarkdownFormatter.InsertLink(state)!;
        var line = edit.ApplyTo(state.Lines)[0];
        Assert.Equal("see [docs](url) now", line);
        Assert.Equal("url", line[edit.SelectionStart.Col..edit.SelectionEnd.Col]);
    }

    [Fact]
    public void Link_on_selected_url_puts_caret_in_label()
    {
        var state = Parse("see [https://x.io] now");
        var edit = MarkdownFormatter.InsertLink(state)!;
        Assert.Equal("see [](https://x.io) now", edit.ApplyTo(state.Lines)[0]);
        Assert.Equal(new TextPos(0, 5), edit.SelectionStart);
        Assert.Equal(edit.SelectionStart, edit.SelectionEnd);
    }

    [Fact]
    public void Image_inserts_template()
    {
        var state = Parse("|");
        var edit = MarkdownFormatter.InsertLink(state, image: true)!;
        var line = edit.ApplyTo(state.Lines)[0];
        Assert.Equal("![](url)", line);
        Assert.Equal("url", line[edit.SelectionStart.Col..edit.SelectionEnd.Col]);
    }

    [Fact]
    public void Code_block_wraps_lines_or_inserts_empty()
    {
        Assert.Equal("```|\nvar x = 1;\n```", Run("var x| = 1;", MarkdownFormatter.InsertCodeBlock));
        Assert.Equal("```\n|\n```", Run("|", MarkdownFormatter.InsertCodeBlock));
    }

    [Fact]
    public void Table_inserts_after_paragraph_with_blank_line()
    {
        var result = Run("Intro|", MarkdownFormatter.InsertTable);
        Assert.Equal("Intro\n\n| [Column 1] | Column 2 |\n| -------- | -------- |\n|          |          |", result);
    }
}
