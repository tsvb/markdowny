using System.Buffers;
using System.Globalization;
using System.Text;
using Markdowny.Core.Markdown;

namespace Markdowny.Core.Preview;

/// <summary>
/// The scripts the preview runs to show content. Every value is passed as an escaped JavaScript
/// string literal, so no text from a document can end the literal or the script.
/// </summary>
public static class PreviewScripts
{
    /// <summary>
    /// Parses HTML in an inert &lt;template&gt; (nothing in it loads or runs) and removes elements that
    /// could redirect the page or change how its URLs resolve. Leaves the template in <c>t</c>.
    /// </summary>
    private const string ParseSafely =
        " var t = document.createElement('template'); t.innerHTML = html;" +
        " t.content.querySelectorAll('meta, base, link').forEach(function (e) { e.remove(); });";

    /// <summary>Images that failed to load are tried again at each update (the file may exist now).</summary>
    private const string RetryImages =
        " c.querySelectorAll('img').forEach(function (i) { var s = i.getAttribute('src'); if (s && i.complete && i.naturalWidth === 0) i.setAttribute('src', s); });";

    /// <summary>Collects the top-level markers into <c>m</c>.</summary>
    private const string FindMarkers =
        " var m = []; for (var x = c.firstChild; x; x = x.nextSibling) if (x.nodeType === 8 && x.data === mark) m.push(x);";

    /// <summary>
    /// The script that replaces all content with every group, each after a marker comment.
    /// Returns the number of markers that ended up at the top level, which is the number of groups
    /// unless the page's parser nested one inside an element.
    /// </summary>
    public static string FullScript(RenderedHtml html, string baseHref, string marker)
    {
        var sb = new StringBuilder(html.Length + (html.GroupCount * (marker.Length + 16)) + 1024);
        sb.Append("(function (html, base, mark) {")
          .Append(" document.querySelector('base').href = base;")
          .Append(ParseSafely)
          .Append(" var c = document.getElementById('content'); c.replaceChildren(t.content);")
          .Append(FindMarkers)
          .Append(" return m.length;")
          .Append("})(");
        AppendGroups(sb, html, 0, html.GroupCount, marker);
        sb.Append(", ").Append(JsString(baseHref)).Append(", ").Append(JsString(marker)).Append(");");
        return sb.ToString();
    }

    /// <summary>
    /// The script that replaces the changed groups: the nodes from the marker of old group
    /// <c>Start</c> up to the marker of old group <c>OldEnd</c> are replaced by the new groups.
    /// The page checks first that it has <paramref name="oldCount"/> markers (it returns -1 and
    /// changes nothing if not), and returns the number of markers afterwards.
    /// </summary>
    public static string PartialScript(RenderedHtml html, GroupChange change, int oldCount, string baseHref, string marker)
    {
        var sb = new StringBuilder(html.Groups(change.Start, change.NewEnd).Length + ((change.NewEnd - change.Start) * (marker.Length + 16)) + 2048);
        sb.Append("(function (html, base, mark, from, to, total) {")
          .Append(" var c = document.getElementById('content');")
          .Append(FindMarkers)
          .Append(" if (m.length !== total) return -1;")
          .Append(" document.querySelector('base').href = base;")
          .Append(ParseSafely)
          .Append(" var stop = to < total ? m[to] : null;")
          .Append(" if (from < to) { var r = document.createRange(); r.setStartBefore(m[from]);")
          .Append(" if (stop) r.setEndBefore(stop); else r.setEndAfter(c.lastChild); r.deleteContents(); }")
          .Append(" c.insertBefore(t.content, stop);")
          .Append(RetryImages)
          .Append(" var k = 0; for (var y = c.firstChild; y; y = y.nextSibling) if (y.nodeType === 8 && y.data === mark) k++;")
          .Append(" return k;")
          .Append("})(");
        AppendGroups(sb, html, change.Start, change.NewEnd, marker);
        sb.Append(", ").Append(JsString(baseHref)).Append(", ").Append(JsString(marker))
          .Append(", ").Append(change.Start).Append(", ").Append(change.OldEnd).Append(", ").Append(oldCount).Append(");");
        return sb.ToString();
    }

    /// <summary>Appends groups <paramref name="start"/> to <paramref name="end"/> as one JavaScript string, each after its marker.</summary>
    private static void AppendGroups(StringBuilder sb, RenderedHtml html, int start, int end, string marker)
    {
        sb.Append('"');
        for (var i = start; i < end; i++)
        {
            sb.Append("\\u003c!--").Append(marker).Append("--\\u003e");
            AppendJsEscaped(sb, html.Group(i));
        }
        sb.Append('"');
    }

    /// <summary>
    /// The script that shows a whole document that isn't grouped. The HTML is parsed safely (see
    /// <see cref="ParseSafely"/>), then only the top-level nodes that differ from what is shown are
    /// replaced: the nodes that match at the start and at the end stay, so the page keeps their
    /// layout. <paramref name="replaceAll"/> replaces everything, for a new base URL or when the
    /// page shows grouped content.
    /// </summary>
    public static string RenderScript(string html, string baseHref, bool replaceAll = false) =>
        "(function (html, base, all) {" +
        " document.querySelector('base').href = base;" +
        ParseSafely +
        " var c = document.getElementById('content');" +
        " if (all) { c.replaceChildren(t.content); return; }" +
        " var o = c.childNodes, n = t.content.childNodes, ol = o.length, nl = n.length, s = 0, e = 0;" +
        " while (s < ol && s < nl && o[s].isEqualNode(n[s])) s++;" +
        " while (e < ol - s && e < nl - s && o[ol - 1 - e].isEqualNode(n[nl - 1 - e])) e++;" +
        " var before = e > 0 ? o[ol - e] : null;" +
        " var add = Array.prototype.slice.call(n, s, nl - e);" +
        " for (var i = ol - e - 1; i >= s; i--) c.removeChild(o[i]);" +
        " var f = document.createDocumentFragment(); add.forEach(function (x) { f.appendChild(x); });" +
        " c.insertBefore(f, before);" +
        RetryImages +
        $"}})({JsString(html)}, {JsString(baseHref)}, {(replaceAll ? "true" : "false")});";

    /// <summary>The script that scrolls to the element with <paramref name="id"/>, or to the top when it is null.</summary>
    public static string ScrollTo(string? id) =>
        id is null
            ? "window.scrollTo(0, 0);"
            : $"(function(){{ var e = document.getElementById({JsString(id)}); if (e) e.scrollIntoView({{ block: 'start' }}); }})();";

    /// <summary>Encodes a string as a JavaScript string literal.</summary>
    public static string JsString(string value)
    {
        var sb = new StringBuilder(value.Length + 16);
        sb.Append('"');
        AppendJsEscaped(sb, value);
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>The characters <see cref="AppendJsEscaped"/> replaces with escapes.</summary>
    private static readonly SearchValues<char> JsSpecial = SearchValues.Create(
        string.Concat(Enumerable.Range(0, 0x20).Select(i => (char)i)) + "\"\\<\u2028\u2029");

    /// <summary>
    /// Appends text for the inside of a JavaScript string literal. "&lt;" is escaped too, so the
    /// text can never end a script element.
    /// </summary>
    internal static void AppendJsEscaped(StringBuilder sb, ReadOnlySpan<char> value)
    {
        while (true)
        {
            var next = value.IndexOfAny(JsSpecial);
            if (next < 0)
            {
                sb.Append(value);
                return;
            }
            sb.Append(value[..next]);
            var c = value[next];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '<': sb.Append("\\u003c"); break;
                default: sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
            }
            value = value[(next + 1)..];
        }
    }
}
