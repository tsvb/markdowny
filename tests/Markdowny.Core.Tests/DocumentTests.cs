using System.Text;
using Markdowny.Core.Documents;
using Markdowny.Core.Markdown;
using Markdowny.Core.Settings;

namespace Markdowny.Core.Tests;

public class TextFileCodecTests
{
    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i', 13, 10, (byte)'x' }, "UTF-8 with BOM", LineEndingKind.CRLF)]
    [InlineData(new byte[] { (byte)'h', (byte)'i', 10, (byte)'x', 10 }, "UTF-8", LineEndingKind.LF)]
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'h', 0, 13, 0, 10, 0 }, "UTF-16 LE", LineEndingKind.CRLF)]
    [InlineData(new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, 13, 10 }, "windows-1252", LineEndingKind.CRLF)]
    [InlineData(new byte[] { 0xFE, 0xFF, 0, (byte)'h', 0, 10 }, "UTF-16 BE", LineEndingKind.LF)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0, 0, (byte)'h', 0, 0, 0 }, "UTF-32 LE", LineEndingKind.LF)]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF }, "UTF-8 with BOM", LineEndingKind.LF)]
    [InlineData(new byte[] { 0xF0, 0x9F, 0x98, 0x80, 10, 0xC3, 0xA9 }, "UTF-8", LineEndingKind.LF)]
    public void Round_trips_bytes_exactly(byte[] bytes, string encodingName, LineEndingKind ending)
    {
        var (text, format) = TextFileCodec.Decode(bytes);
        Assert.Equal(encodingName, format.EncodingName);
        Assert.Equal(ending, format.LineEnding);
        Assert.Equal(bytes, TextFileCodec.Encode(text, format));
    }

    [Fact]
    public void Invalid_utf8_falls_back_to_windows_1252() =>
        Assert.Equal("café\r\n", TextFileCodec.Decode(new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, 13, 10 }).Text);

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'c', (byte)'a', (byte)'f', 0xE9, 10 }, "UTF-8")]
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'h', 0, (byte)'i' }, "UTF-16 LE")]
    [InlineData(new byte[] { 0xFE, 0xFF, 0xDC, 0x00 }, "UTF-16 BE")]
    [InlineData(new byte[] { 0xFF, 0xFE, 0, 0, 0, 0, 0x11, 0 }, "UTF-32 LE")]
    public void Invalid_bytes_after_a_byte_order_mark_are_a_read_error_not_a_guess(byte[] bytes, string encodingName)
    {
        // An IOException, so opening and reloading report it as a file that can't be read.
        IOException ex = Assert.Throws<UndecodableTextException>(() => TextFileCodec.Decode(bytes));
        Assert.Equal(encodingName, ((UndecodableTextException)ex).EncodingName);
        Assert.Contains(encodingName, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("arrow →", "→")]
    [InlineData("emoji \U0001F600 and →", "\U0001F600")]
    [InlineData("kanji 漢", "漢")]
    public void Windows_1252_text_with_characters_it_cannot_store_is_not_encoded(string added, string firstUnstorable)
    {
        var (text, format) = TextFileCodec.Decode(new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, 10 });
        var ex = Assert.Throws<UnencodableTextException>(() => TextFileCodec.Encode(text + added, format));
        Assert.Equal("windows-1252", ex.EncodingName);
        Assert.Equal(firstUnstorable, ex.Character);
    }

    [Fact]
    public void Every_byte_of_an_unedited_windows_1252_file_saves_back_unchanged()
    {
        // All 256 values, starting with 0x80 so it isn't valid UTF-8 (including the five 1252 leaves undefined).
        var bytes = Enumerable.Range(0x80, 0x80).Concat(Enumerable.Range(0, 0x80)).Select(b => (byte)b).ToArray();
        var (text, format) = TextFileCodec.Decode(bytes);
        Assert.Equal("windows-1252", format.EncodingName);
        Assert.Equal(bytes, TextFileCodec.Encode(text, format));
    }

    [Fact]
    public void Windows_1252_text_it_can_store_still_encodes()
    {
        var (text, format) = TextFileCodec.Decode(new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9, 10 });
        var bytes = TextFileCodec.Encode(text + "naïve €5\n", format);
        Assert.Equal(text + "naïve €5\n", TextFileCodec.Decode(bytes).Text);
    }

    [Fact]
    public void Detects_mixed_line_endings()
    {
        var (ending, mixed) = TextFileCodec.DetectLineEnding("a\r\nb\r\nc\nd", LineEndingKind.LF);
        Assert.Equal(LineEndingKind.CRLF, ending);
        Assert.True(mixed);
        Assert.Equal((LineEndingKind.CR, false), TextFileCodec.DetectLineEnding("a", LineEndingKind.CR));
    }

    [Fact]
    public async Task Document_file_round_trip_on_disk()
    {
        var path = Path.Combine(Path.GetTempPath(), $"markdowny-test-{Guid.NewGuid():N}.md");
        try
        {
            var original = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("# Tïtle\r\n\r\n- item\r\n")).ToArray();
            await File.WriteAllBytesAsync(path, original);
            var (text, format) = TextFileCodec.Decode(await File.ReadAllBytesAsync(path));
            await File.WriteAllBytesAsync(path, TextFileCodec.Encode(text, format));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class MarkdownRendererTests
{
    [Fact]
    public void Renders_gfm()
    {
        var html = MarkdownRenderer.ToHtml("# T\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n- [x] done\n\n~~old~~\n");
        Assert.Contains("<table>", html);
        Assert.Contains("type=\"checkbox\"", html);
        Assert.Contains("<del>old</del>", html);
    }

    [Fact]
    public void Outline_lists_headings_with_lines_and_ids()
    {
        var outline = MarkdownRenderer.BuildOutline("---\ntitle: x\n---\n# Intro\ntext\n\n```\n# not a heading\n```\n## Getting `started`\nSetext\n---\n");
        Assert.Collection(outline,
            h => Assert.Equal((1, "Intro", 3, "intro"), (h.Level, h.Title, h.Line, h.Id)),
            h => Assert.Equal((2, "Getting started", 9, "getting-started"), (h.Level, h.Title, h.Line, h.Id)),
            h => Assert.Equal((2, "Setext", 10), (h.Level, h.Title, h.Line)));
    }

    [Fact]
    public void Render_matches_separate_html_and_outline()
    {
        const string markdown = "# Intro\n\nSee [below](#part-two).\n\n## Part two\n\n| a |\n|---|\n| 1 |\n\nSetext\n---\n";
        var rendered = MarkdownRenderer.Render(markdown);
        Assert.Equal(MarkdownRenderer.ToHtml(markdown), rendered.Html.ToString());
        Assert.Equal(MarkdownRenderer.BuildOutline(markdown), rendered.Outline);
        Assert.Contains("id=\"part-two\"", rendered.Html.ToString());
    }

    [Fact]
    public void Render_stops_when_cancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => MarkdownRenderer.Render("# Title\n", cancellation.Token));
    }

    [Theory]
    [InlineData('>', 0)] // Fails while parsing: no headings are known.
    [InlineData('[', 1)] // Fails while rendering: the heading is still in the outline.
    public void Too_deeply_nested_markdown_gives_a_notice_not_an_exception(char repeated, int headings)
    {
        var markdown = "# Title\n\n" + new string(repeated, 200) + " x\n";
        var rendered = MarkdownRenderer.Render(markdown);
        Assert.True(rendered.IsTooDeeplyNested);
        Assert.True(rendered.Html.IsGrouped);
        Assert.Contains("nested too deeply", rendered.Html.ToString());
        Assert.Equal(headings, rendered.Outline.Count);
        Assert.Equal(MarkdownRenderer.BuildOutline(markdown), rendered.Outline);
        Assert.Throws<MarkdownTooDeepException>(() => MarkdownRenderer.ToHtml(markdown));
    }

    [Fact]
    public void Nesting_below_the_limit_renders_normally()
    {
        var rendered = MarkdownRenderer.Render("# Title\n\n" + new string('>', 50) + " x\n");
        Assert.False(rendered.IsTooDeeplyNested);
        Assert.Single(rendered.Outline);
        Assert.Contains("<blockquote>", rendered.Html.ToString());
    }

    [Fact]
    public void Page_has_csp_and_export_blocks_only_scripts()
    {
        Assert.Contains("default-src 'none'", MarkdownRenderer.BuildPage("<p>x</p>", "t", "", "https://doc.markdowny/"));
        var export = MarkdownRenderer.BuildPage("<p>x</p>", "t", "", forExport: true);
        Assert.Contains("script-src 'none'", export);
        Assert.DoesNotContain("default-src", export);
    }

    [Fact]
    public void Stats_count_words_characters_lines()
    {
        var stats = DocumentStats.Compute("Hello **world**\r\n\r\nthree words here");
        Assert.Equal(5, stats.Words);
        Assert.Equal(3, stats.Lines);
        Assert.Equal(31, stats.Characters);
        Assert.Equal(1, stats.ReadingMinutes);
    }
}

public class SettingsTests
{
    [Fact]
    public void Saves_and_loads_settings_and_recent_files()
    {
        var path = Path.Combine(Path.GetTempPath(), $"markdowny-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(path);
            var settings = new AppSettings { Theme = AppTheme.Dark, FontSize = 18 };
            for (var i = 0; i < 12; i++) settings.AddRecentFile($"C:\\f{i}.md");
            settings.AddRecentFile("c:\\F3.md");
            store.Save(settings);

            var loaded = store.Load();
            Assert.Equal(AppTheme.Dark, loaded.Theme);
            Assert.Equal(18, loaded.FontSize);
            Assert.Equal(AppSettings.MaxRecentFiles, loaded.RecentFiles.Count);
            Assert.Equal("c:\\F3.md", loaded.RecentFiles[0]);
            Assert.Single(loaded.RecentFiles, p => p.Equals("c:\\f3.md", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Corrupt_settings_fall_back_to_defaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"markdowny-settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ not json");
        try
        {
            Assert.Equal(AppTheme.System, new SettingsStore(path).Load().Theme);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
