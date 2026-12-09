using Markdowny.Core.Editing;
using static Markdowny.Core.Tests.MarkdownFormatterTests;

namespace Markdowny.Core.Tests;

public class TextSearchTests
{
    private static string[] Lines(string text) => text.Split('\n');

    /// <summary>The matches as "line:col-line:col" ranges, or the error.</summary>
    private static string Find(string text, SearchQuery query)
    {
        var results = TextSearch.FindAll(Lines(text), query);
        if (results.Error is { } error) return error;
        return string.Join(" ", results.Matches.Select(m => $"{m.Start.Line}:{m.Start.Col}-{m.End.Line}:{m.End.Col}"));
    }

    [Theory]
    [InlineData("cat Cat CAT", "cat", false, false, "0:0-0:3 0:4-0:7 0:8-0:11")]
    [InlineData("cat Cat CAT", "cat", true, false, "0:0-0:3")]
    [InlineData("cat concat cats", "cat", false, true, "0:0-0:3")]
    // Plain text: regular-expression characters are just characters.
    [InlineData("a.b axb", "a.b", false, false, "0:0-0:3")]
    [InlineData("(x) x", "(x)", false, true, "0:0-0:3")]
    [InlineData("abc", "", false, false, "")]
    public void Plain_text(string text, string pattern, bool matchCase, bool wholeWord, string expected) =>
        Assert.Equal(expected, Find(text, new SearchQuery(pattern, matchCase, wholeWord)));

    [Theory]
    [InlineData("a.b axb", "a.b", "0:0-0:3 0:4-0:7")]
    [InlineData("# One\ntext\n## Two", "^#+ ", "0:0-0:2 2:0-2:3")]
    [InlineData("a  \nb\nc ", " +$", "0:1-0:3 2:1-2:2")]
    // A pattern can cross lines.
    [InlineData("end\nstart", "d\\ns", "0:2-1:1")]
    // Empty matches are skipped: nothing to select.
    [InlineData("abc", "x*", "")]
    [InlineData("a\nb", "^", "")]
    [InlineData("é É", "é", "0:0-0:1 0:2-0:3")]
    public void Regular_expressions(string text, string pattern, string expected) =>
        Assert.Equal(expected, Find(text, new SearchQuery(pattern, UseRegex: true)));

    [Fact]
    public void Whole_word_wraps_a_regex_with_alternatives() =>
        Assert.Equal("0:0-0:3 0:13-0:16", Find("cat category dog", new SearchQuery("cat|dog", WholeWord: true, UseRegex: true)));

    [Theory]
    [InlineData("(")]
    [InlineData("[a")]
    [InlineData("a{2,1}")]
    public void Invalid_patterns_say_why(string pattern)
    {
        var results = TextSearch.FindAll(["text"], new SearchQuery(pattern, UseRegex: true));
        Assert.Empty(results.Matches);
        Assert.StartsWith("Not a valid pattern: ", results.Error);
        Assert.DoesNotContain("Invalid pattern", results.Error);
    }

    [Fact]
    public void Counting_stops_at_the_limit()
    {
        var results = TextSearch.FindAll([new string('a', TextSearch.MaxMatches + 5)], new SearchQuery("a"));
        Assert.Equal(TextSearch.MaxMatches, results.Count);
        Assert.True(results.Truncated);
    }

    [Fact]
    public void A_slow_pattern_times_out()
    {
        var results = TextSearch.FindAll([new string('a', 40) + "!"], new SearchQuery("(a+)+$", UseRegex: true));
        Assert.Equal("The search took too long", results.Error);
    }

    [Fact]
    public void Cancellation_stops_the_search()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TextSearch.FindAll(["a a a"], new SearchQuery("a"), cancelled.Token));
    }

    [Theory]
    // Forward from a caret: the match at or after it; from the end of the last match: round to the top.
    [InlineData(0, 0, false, 0, false)]
    [InlineData(0, 1, false, 1, false)]
    [InlineData(0, 7, false, 2, false)]
    [InlineData(0, 11, false, 0, true)]
    // Backward: the last match that starts before the selection.
    [InlineData(0, 4, true, 0, false)]
    [InlineData(0, 5, true, 1, false)]
    [InlineData(0, 0, true, 2, true)]
    public void Next_and_previous(int line, int col, bool backwards, int expected, bool expectWrapped)
    {
        var results = TextSearch.FindAll(["cat cat cat"], new SearchQuery("cat"));
        Assert.Equal(expected, results.Next(new TextPos(line, col), backwards, out var wrapped));
        Assert.Equal(expectWrapped, wrapped);
    }

    [Fact]
    public void Index_of_the_selected_match()
    {
        var results = TextSearch.FindAll(["x", "cat cat"], new SearchQuery("cat"));
        Assert.Equal(1, results.IndexOf(new TextPos(1, 4), new TextPos(1, 7)));
        Assert.Equal(-1, results.IndexOf(new TextPos(1, 4), new TextPos(1, 6)));
        Assert.Equal(-1, results.IndexOf(new TextPos(0, 0), new TextPos(0, 0)));
        Assert.Equal(-1, SearchResults.Empty.Next(new TextPos(0, 0), false, out _));
    }

    [Theory]
    // The selected match is replaced and the next one selected.
    [InlineData("[cat] cat", "cat", "dog", false, "dog [cat]")]
    // After the last, round to the top.
    [InlineData("cat x [cat]", "cat", "dog", false, "[cat] x dog")]
    // The only match: the caret is left after the replacement.
    [InlineData("a [cat] b", "cat", "dog", false, "a dog| b")]
    // The selection is not a match: nothing is replaced.
    [InlineData("[ca]t", "cat", "dog", false, "(none)")]
    [InlineData("c|at", "cat", "dog", false, "(none)")]
    // Groups, and a replacement that adds a line.
    [InlineData("[2026-12-09] x", @"(\d+)-(\d+)-(\d+)", "$2/$3/$1", true, "12/09/2026| x")]
    [InlineData("[a,b] c", "(\\w),(\\w)", "$1\\n$2", true, "a\nb| c")]
    [InlineData("[ab]", "(?<first>a)b", "${first}$$", true, "a$|")]
    [InlineData("[a.b]", "a.b", "$1", false, "$1|")]
    public void Replace_next(string input, string pattern, string replacement, bool regex, string expected) =>
        Assert.Equal(expected, Run(input, s => TextSearch.ReplaceNext(s, new SearchQuery(pattern, UseRegex: regex), replacement)));

    [Fact]
    public void Replace_next_matches_with_look_behind_into_earlier_text() =>
        Assert.Equal("xc|b", Run("x[b]b", s => TextSearch.ReplaceNext(s, new SearchQuery("(?<=x)b", UseRegex: true), "c")));

    [Theory]
    [InlineData("cat| Cat cat", "cat", "dog", false, false, "dog| dog dog", 3)]
    [InlineData("cat| Cat cat", "cat", "dog", true, false, "dog| Cat dog", 2)]
    // The caret keeps its place: after a shorter replacement it moves back.
    [InlineData("long long |x", "long", "s", false, false, "s s |x", 2)]
    // A caret inside a match ends up after its replacement.
    [InlineData("lo|ng x", "long", "s", false, false, "s| x", 1)]
    [InlineData("a  \nb |\nc ", " +$", "", false, true, "a\nb|\nc", 3)]
    [InlineData("- [ ] one\n- [x] two|", @"^- \[( |x)\] ", "* ", false, true, "* one\n* two|", 2)]
    [InlineData("x|", "y", "z", false, false, "(none)", 0)]
    public void Replace_all(string input, string pattern, string replacement, bool matchCase, bool regex, string expected, int expectedCount)
    {
        var count = -1;
        Assert.Equal(expected, Run(input, s => TextSearch.ReplaceAll(s, new SearchQuery(pattern, matchCase, UseRegex: regex), replacement, out count)));
        Assert.Equal(expectedCount, count);
    }

    [Fact]
    public void Replace_all_joins_lines()
    {
        var state = EditorState.FromText("a\nb\nc", 0);
        var edit = TextSearch.ReplaceAll(state, new SearchQuery("\\n", UseRegex: true), " ", out var count);
        Assert.NotNull(edit);
        Assert.Equal(2, count);
        Assert.Equal(["a b c"], edit.ApplyTo(state.Lines));
        Assert.Equal((0, 3), (edit.StartLine, edit.RemoveCount));
    }

    [Fact]
    public void Replace_all_edits_only_the_changed_lines()
    {
        var state = EditorState.FromText("a\nb\ncat\nd", 0);
        var edit = TextSearch.ReplaceAll(state, new SearchQuery("cat"), "dog", out _);
        Assert.NotNull(edit);
        Assert.Equal((2, 1), (edit.StartLine, edit.RemoveCount));
        Assert.Equal(["dog"], edit.NewLines);
    }
}
