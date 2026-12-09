using System.Text;
using System.Text.RegularExpressions;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Markdowny.Core.Markdown;

/// <summary>
/// Makes a document's HTML safe to save as a standalone page. The exported page is opened from
/// disk in any browser, outside the preview's protections, so a hostile document must not be able
/// to redirect it, pull in other pages or stylesheets, or load images from another computer's
/// shared folders (which can send the user's Windows sign-in to that computer).
/// </summary>
/// <remarks>
/// Scripts, plugins, frames and form posts are blocked by the page's policy (see
/// <see cref="MarkdownRenderer.ContentSecurityPolicy"/>). A policy can't stop
/// <c>&lt;meta http-equiv="refresh"&gt;</c> or a <c>&lt;link&gt;</c> to another stylesheet, so those
/// elements are removed here, as the preview removes them.
/// </remarks>
internal static partial class ExportSanitizer
{
    /// <summary>
    /// Points Markdown images at another computer (<c>//host/x.png</c>, <c>\\host\share\x.png</c>,
    /// <c>file:</c> URLs) at nothing instead. Links are left alone: they are only followed when clicked.
    /// </summary>
    public static void RemoveNetworkImages(MarkdownDocument document)
    {
        foreach (var link in document.Descendants<LinkInline>())
        {
            if (link.IsImage && IsNetworkOrFileUrl(link.Url)) link.Url = string.Empty;
        }
    }

    /// <summary>
    /// Whether a URL, as a browser reads it, is a file: URL or starts with two slashes (either
    /// way), which a page opened from disk resolves to a file on another computer.
    /// </summary>
    internal static bool IsNetworkOrFileUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        // Browsers ignore leading and trailing spaces and control characters, and tabs and line breaks anywhere.
        var cleaned = new StringBuilder(url.Length);
        foreach (var c in url.AsSpan().Trim("\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\u000B\f\r\u000E\u000F\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001A\u001B\u001C\u001D\u001E\u001F "))
        {
            if (c is not ('\t' or '\n' or '\r')) cleaned.Append(c);
        }
        var s = cleaned.ToString();
        if (s.Length >= 2 && s[0] is '/' or '\\' && s[1] is '/' or '\\') return true;
        return s.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Removes every <c>&lt;meta&gt;</c>, <c>&lt;base&gt;</c> and <c>&lt;link&gt;</c> start tag from
    /// <paramref name="html"/>, wherever it appears (in raw HTML, comments or attribute values alike).
    /// Pieces that join into a new such tag once one is removed (<c>&lt;&lt;meta&gt;meta …&gt;</c>)
    /// have their "&lt;" escaped instead, so they show as text and nothing new can form.
    /// </summary>
    public static string RemoveHeadElements(string html)
    {
        if (!HeadTagRegex().IsMatch(html)) return html;
        var sb = new StringBuilder(html.Length);
        var copied = 0;
        foreach (Match match in HeadTagRegex().Matches(html))
        {
            if (match.Index < copied) continue; // Inside a tag already removed.
            sb.Append(html, copied, match.Index - copied);
            copied = TagEnd(html, match.Index + match.Length);
        }
        sb.Append(html, copied, html.Length - copied);
        var removed = sb.ToString();
        return HeadTagRegex().Replace(removed, m => "&lt;" + m.Value[1..]);
    }

    /// <summary>
    /// Where a start tag that begins before <paramref name="i"/> (just after its name) ends, the
    /// way a browser's HTML tokenizer reads it: a "&gt;" outside a quoted attribute value, or the
    /// end of the text.
    /// </summary>
    internal static int TagEnd(string html, int i)
    {
        var state = TagState.BeforeAttribute;
        for (; i < html.Length; i++)
        {
            var c = html[i];
            switch (state)
            {
                case TagState.BeforeAttribute:
                    // Here "=" starts an attribute name rather than a value.
                    if (c == '>') return i + 1;
                    if (!IsSpace(c) && c != '/') state = TagState.Name;
                    break;
                case TagState.Name:
                    if (c == '>') return i + 1;
                    if (IsSpace(c)) state = TagState.AfterName;
                    else if (c == '/') state = TagState.BeforeAttribute;
                    else if (c == '=') state = TagState.BeforeValue;
                    break;
                case TagState.AfterName:
                    if (c == '>') return i + 1;
                    if (c == '/') state = TagState.BeforeAttribute;
                    else if (c == '=') state = TagState.BeforeValue;
                    else if (!IsSpace(c)) state = TagState.Name;
                    break;
                case TagState.BeforeValue:
                    if (c == '>') return i + 1;
                    if (c == '"') state = TagState.DoubleQuoted;
                    else if (c == '\'') state = TagState.SingleQuoted;
                    else if (!IsSpace(c)) state = TagState.Unquoted;
                    break;
                case TagState.DoubleQuoted:
                    if (c == '"') state = TagState.BeforeAttribute;
                    break;
                case TagState.SingleQuoted:
                    if (c == '\'') state = TagState.BeforeAttribute;
                    break;
                case TagState.Unquoted:
                    if (c == '>') return i + 1;
                    if (IsSpace(c)) state = TagState.BeforeAttribute;
                    break;
            }
        }
        return html.Length;
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    private enum TagState { BeforeAttribute, Name, AfterName, BeforeValue, DoubleQuoted, SingleQuoted, Unquoted }

    // A tag name ends at a space, "/" or ">"; a browser lowercases only ASCII letters.
    [GeneratedRegex(@"<(?:meta|base|link)(?=[\t\n\f\r />])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadTagRegex();
}
