using System.Globalization;
using Markdowny.Core.Markdown;
using Xunit;

namespace Markdowny.Core.Tests;

public class DocumentLanguageTests
{
    [Theory]
    [InlineData("---\nlang: fr\n---\n# Bonjour", "fr")]
    [InlineData("---\ntitle: Notes\nlanguage: pt-BR\n...\nText", "pt-BR")]
    [InlineData("---\nlang: \"zh-Hant-TW\"\n---\n", "zh-Hant-TW")]
    [InlineData("---\r\nLang: 'de' # German\r\n---\r\n", "de")]
    [InlineData("---\nlang: es\nlanguage: it\n---\n", "es")]
    public void Front_matter_names_the_language(string markdown, string expected) =>
        Assert.Equal(expected, DocumentLanguage.FromFrontMatter(markdown));

    [Theory]
    [InlineData("# No front matter\nlang: fr")]
    [InlineData("---\nlang: fr\nno closing line")]
    [InlineData("\n---\nlang: fr\n---\n")]
    [InlineData("---\nauthor:\n  lang: fr\n---\n")]
    [InlineData("---\nlang: \"><script>alert(1)</script>\n---\n")]
    [InlineData("---\nlang: en US\n---\n")]
    [InlineData("---\nlang:\n---\n")]
    public void Anything_else_names_none(string markdown) =>
        Assert.Null(DocumentLanguage.FromFrontMatter(markdown));

    [Theory]
    [InlineData("en", true)]
    [InlineData("en-US", true)]
    [InlineData("sr-Latn-RS", true)]
    [InlineData("x", false)]
    [InlineData("", false)]
    [InlineData("en_US", false)]
    [InlineData("en-", false)]
    [InlineData("en\" onload=\"x", false)]
    public void Only_language_tags_are_valid(string tag, bool valid) =>
        Assert.Equal(valid ? tag : null, DocumentLanguage.Valid(tag));

    [Fact]
    public void The_default_is_the_display_language()
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("nb-NO");
            Assert.Equal("nb-NO", DocumentLanguage.Default);
            Assert.Equal("nb-NO", DocumentLanguage.For("# Hei"));
            Assert.Equal("en", DocumentLanguage.For("---\nlang: en\n---\n# Hi"));
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            Assert.Null(DocumentLanguage.Default);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void Pages_carry_the_language()
    {
        Assert.StartsWith("<!DOCTYPE html>\n<html lang=\"fr\">\n", MarkdownRenderer.BuildPage("<p>x</p>", "t", "", forExport: true, language: "fr"));
        Assert.StartsWith("<!DOCTYPE html>\n<html lang=\"en-GB\" class=\"in-app\">\n", MarkdownRenderer.BuildPage("<p>x</p>", "t", "", language: "en-GB"));
        // No language, or a value that isn't a tag: no attribute rather than a wrong or unsafe one.
        Assert.StartsWith("<!DOCTYPE html>\n<html>\n", MarkdownRenderer.BuildPage("<p>x</p>", "t", "", forExport: true));
        Assert.StartsWith("<!DOCTYPE html>\n<html class=\"in-app\">\n", MarkdownRenderer.BuildPage("<p>x</p>", "t", "", language: "\"><b>"));
    }

    [Fact]
    public void Rendering_reports_the_front_matter_language()
    {
        Assert.Equal("ja", MarkdownRenderer.Render("---\nlang: ja\n---\n# 見出し").Language);
        Assert.Null(MarkdownRenderer.Render("# Heading").Language);
    }
}
