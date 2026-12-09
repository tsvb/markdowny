using System.Globalization;
using System.Text;
using Markdowny.Core.Markdown;
using Markdowny.Core.Preview;

namespace Markdowny.Core.Tests;

public class PreviewScriptsTests
{
    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("plain", "\"plain\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("a\\b", "\"a\\\\b\"")]
    [InlineData("a\nb\r\tc", "\"a\\nb\\r\\tc\"")]
    [InlineData("</script>", "\"\\u003c/script>\"")]
    [InlineData("\0\u001f", "\"\\u0000\\u001f\"")]
    [InlineData("\u2028\u2029", "\"\\u2028\\u2029\"")]
    [InlineData("é😀", "\"é😀\"")]
    public void JsStringEscapesWhatMustBeEscaped(string value, string expected) =>
        Assert.Equal(expected, PreviewScripts.JsString(value));

    /// <summary>
    /// Property test: for any string, the literal decodes back to it, and contains nothing that
    /// could end the literal, the line, or a script element.
    /// </summary>
    [Fact]
    public void JsStringRoundTripsAnyText()
    {
        var random = new Random(20261209);
        for (var i = 0; i < 2000; i++)
        {
            var value = RandomText(random, random.Next(0, 64));
            var literal = PreviewScripts.JsString(value);
            AssertSafeLiteral(literal);
            Assert.Equal(value, DecodeJsLiteral(literal));
        }
    }

    [Fact]
    public void EveryCharacterRoundTrips()
    {
        var all = new StringBuilder(0x10000);
        for (var c = 0; c <= 0xFFFF; c++) all.Append((char)c);
        var literal = PreviewScripts.JsString(all.ToString());
        AssertSafeLiteral(literal);
        Assert.Equal(all.ToString(), DecodeJsLiteral(literal));
    }

    [Fact]
    public void FullScriptCarriesEveryGroupSafely()
    {
        var html = Html("# One\n\n<script>alert(1)</script>\n\nText \"quoted\" \\ and \u2028.\n\n## Two\n");
        var script = PreviewScripts.FullScript(html, "https://doc.markdowny/C:/docs/", "md0011");
        Assert.DoesNotContain("</", script, StringComparison.Ordinal);
        var args = Arguments(script);
        Assert.Equal(3, args.Count);
        var expected = new StringBuilder();
        for (var i = 0; i < html.GroupCount; i++) expected.Append("<!--md0011-->").Append(html.Group(i));
        Assert.Equal(expected.ToString(), args[0]);
        Assert.Equal("https://doc.markdowny/C:/docs/", args[1]);
        Assert.Equal("md0011", args[2]);
    }

    [Fact]
    public void PartialScriptCarriesOnlyTheChangedGroups()
    {
        var old = Html("# One\n\nfirst\n\nsecond\n\nthird\n");
        var current = Html("# One\n\nfirst\n\nchanged \"text\" \\ <i>x</i>\n\nthird\n");
        var change = RenderedHtml.Compare(old, current);
        Assert.False(change.IsEmpty);
        var script = PreviewScripts.PartialScript(current, change, old.GroupCount, "https://doc.markdowny/", "mk");
        Assert.DoesNotContain("</", script, StringComparison.Ordinal);
        var expected = new StringBuilder();
        for (var i = change.Start; i < change.NewEnd; i++) expected.Append("<!--mk-->").Append(current.Group(i));
        Assert.Equal(expected.ToString(), Arguments(script)[0]);
        Assert.EndsWith($", {change.Start}, {change.OldEnd}, {old.GroupCount});", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "false")]
    [InlineData(true, "true")]
    public void RenderScriptPassesTheHtmlAndBase(bool replaceAll, string flag)
    {
        var script = PreviewScripts.RenderScript("<p>a</p>\u2029", "https://doc.markdowny/", replaceAll);
        Assert.DoesNotContain("</", script, StringComparison.Ordinal);
        var args = Arguments(script);
        Assert.Equal("<p>a</p>\u2029", args[0]);
        Assert.Equal("https://doc.markdowny/", args[1]);
        Assert.EndsWith($", {flag});", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ScrollToEscapesTheId()
    {
        Assert.Equal("window.scrollTo(0, 0);", PreviewScripts.ScrollTo(null));
        var script = PreviewScripts.ScrollTo("x'); alert(1); ('\"</script>");
        Assert.DoesNotContain("</", script, StringComparison.Ordinal);
        Assert.Equal(["x'); alert(1); ('\"</script>"], Arguments(script));
    }

    private static RenderedHtml Html(string markdown) => MarkdownRenderer.Render(markdown).Html;

    private static void AssertSafeLiteral(string literal)
    {
        Assert.StartsWith("\"", literal, StringComparison.Ordinal);
        Assert.EndsWith("\"", literal, StringComparison.Ordinal);
        foreach (var c in literal)
        {
            Assert.False(c < 0x20 || c is '<' or '\u2028' or '\u2029', $"Unescaped U+{(int)c:X4}");
        }
        // The only quotes that aren't escaped are the two that delimit it.
        var unescaped = 0;
        for (var i = 0; i < literal.Length; i++)
        {
            if (literal[i] == '\\') i++;
            else if (literal[i] == '"') unescaped++;
        }
        Assert.Equal(2, unescaped);
    }

    /// <summary>The string literals in a script, in order (everything else is our own code).</summary>
    private static List<string> Arguments(string script)
    {
        var found = new List<string>();
        for (var i = 0; i < script.Length; i++)
        {
            if (script[i] != '"') continue;
            var end = i + 1;
            while (script[end] != '"') end += script[end] == '\\' ? 2 : 1;
            var literal = script[i..(end + 1)];
            AssertSafeLiteral(literal);
            found.Add(DecodeJsLiteral(literal));
            i = end;
        }
        return found;
    }

    /// <summary>Decodes a double-quoted JavaScript string literal (the escapes JsString writes, and the rest of JSON's).</summary>
    private static string DecodeJsLiteral(string literal)
    {
        var sb = new StringBuilder();
        for (var i = 1; i < literal.Length - 1; i++)
        {
            var c = literal[i];
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }
            var e = literal[++i];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    sb.Append((char)int.Parse(literal.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                case '"' or '\\' or '/': sb.Append(e); break;
                default: throw new FormatException($"Unexpected escape \\{e}");
            }
        }
        return sb.ToString();
    }

    /// <summary>Text weighted toward the characters that need care, including lone surrogates.</summary>
    private static string RandomText(Random random, int length)
    {
        ReadOnlySpan<char> tricky = ['"', '\\', '<', '>', '/', '\n', '\r', '\t', '\0', '\u2028', '\u2029', '\uD800', '\uDFFF', '\u001b', '\'', '`', '$', '{'];
        var sb = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            sb.Append(random.Next(4) switch
            {
                0 => tricky[random.Next(tricky.Length)],
                1 => (char)random.Next(0, 0x80),
                _ => (char)random.Next(0, 0x10000),
            });
        }
        return sb.ToString();
    }
}
