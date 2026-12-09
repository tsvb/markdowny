using System.Text;

namespace Markdowny.Core.Markdown;

/// <summary>
/// A document's rendered HTML body, split into groups of top-level blocks that each parse the same
/// on their own as they do in the whole page. The preview compares groups with the ones it shows and
/// sends only those that changed, instead of the whole document at every edit.
/// </summary>
/// <remarks>
/// Markdig's own HTML closes every element it opens, so each top-level block is a group of its own.
/// Raw HTML may leave elements open (a <c>&lt;details&gt;</c> line, then Markdown, then
/// <c>&lt;/details&gt;</c> are three blocks), and the blocks up to where they close form one group
/// (see <see cref="HtmlNesting"/>). If the raw HTML closes elements in the wrong order, the page's
/// parser decides what they mean, so the HTML isn't split at all (<see cref="IsGrouped"/> is false).
/// </remarks>
public sealed class RenderedHtml
{
    private readonly char[] _buffer;
    // _groupStarts[i] is where group i starts; it ends where the next one starts, or at Length.
    private readonly int[] _groupStarts;

    internal RenderedHtml(char[] buffer, int length, int[]? groupStarts)
    {
        _buffer = buffer;
        Length = length;
        _groupStarts = groupStarts ?? [];
        IsGrouped = groupStarts is not null;
    }

    /// <summary>The length of the HTML, in characters.</summary>
    public int Length { get; }

    /// <summary>Whether the HTML is split into groups that can be replaced one by one.</summary>
    public bool IsGrouped { get; }

    /// <summary>The number of groups (0 if the HTML isn't grouped, or is empty).</summary>
    public int GroupCount => _groupStarts.Length;

    /// <summary>The whole HTML body.</summary>
    public ReadOnlySpan<char> Span => _buffer.AsSpan(0, Length);

    /// <summary>The HTML of group <paramref name="index"/>.</summary>
    public ReadOnlySpan<char> Group(int index)
    {
        var start = _groupStarts[index];
        var end = index + 1 < _groupStarts.Length ? _groupStarts[index + 1] : Length;
        return _buffer.AsSpan(start, end - start);
    }

    /// <summary>The HTML of groups <paramref name="start"/> up to (not including) <paramref name="end"/>.</summary>
    public ReadOnlySpan<char> Groups(int start, int end)
    {
        if (start >= end) return [];
        var from = _groupStarts[start];
        var to = end < _groupStarts.Length ? _groupStarts[end] : Length;
        return _buffer.AsSpan(from, to - from);
    }

    public override string ToString() => new(Span);

    /// <summary>
    /// Which groups differ between <paramref name="old"/> and <paramref name="current"/> (both
    /// grouped): the groups that match at the start and at the end are unchanged.
    /// </summary>
    public static GroupChange Compare(RenderedHtml old, RenderedHtml current)
    {
        if (!old.IsGrouped || !current.IsGrouped) throw new ArgumentException("Only grouped HTML can be compared.");
        var oldCount = old.GroupCount;
        var newCount = current.GroupCount;
        var start = 0;
        while (start < oldCount && start < newCount && old.Group(start).SequenceEqual(current.Group(start))) start++;
        var end = 0;
        while (end < oldCount - start && end < newCount - start
            && old.Group(oldCount - 1 - end).SequenceEqual(current.Group(newCount - 1 - end))) end++;
        return new GroupChange(start, oldCount - end, newCount - end);
    }
}

/// <summary>
/// The groups that changed: old groups <see cref="Start"/> to <see cref="OldEnd"/> (not included)
/// are replaced by new groups <see cref="Start"/> to <see cref="NewEnd"/>.
/// </summary>
public readonly record struct GroupChange(int Start, int OldEnd, int NewEnd)
{
    public bool IsEmpty => Start == OldEnd && Start == NewEnd;
}

/// <summary>
/// Follows the elements that HTML leaves open, to find where a run of top-level blocks has closed
/// all of them. It is deliberately strict: anything a browser might read differently from a simple
/// open/close count (a closing tag that doesn't match the open element, a tag cut off at the end
/// of a block, a script) sets <see cref="Failed"/>, and the document isn't split.
/// </summary>
internal sealed class HtmlNesting
{
    private static readonly HashSet<string> VoidElements = new(StringComparer.Ordinal)
    {
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input",
        "keygen", "link", "meta", "param", "source", "track", "wbr",
    };

    /// <summary>Elements whose content is text up to their closing tag (in a page without scripts).</summary>
    private static readonly HashSet<string> RawTextElements = new(StringComparer.Ordinal)
    {
        "iframe", "noembed", "noframes", "style", "textarea", "title", "xmp",
    };

    private readonly List<string> _open = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private string? _rawTextEnd;
    private bool _inComment;
    private bool _plaintext;

    /// <summary>The HTML can't be followed reliably; it must not be split.</summary>
    public bool Failed { get; private set; }

    /// <summary>Everything opened so far has been closed.</summary>
    public bool IsClosed => !Failed && _open.Count == 0 && _rawTextEnd is null && !_inComment && !_plaintext;

    /// <summary>Forgets everything read, to read unrelated HTML.</summary>
    public void Reset()
    {
        _open.Clear();
        _rawTextEnd = null;
        _inComment = false;
        _plaintext = false;
        Failed = false;
    }

    /// <summary>Reads the next piece of HTML, which follows the pieces read before.</summary>
    public void Scan(ReadOnlySpan<char> html)
    {
        var i = 0;
        while (!Failed && !_plaintext && i < html.Length)
        {
            if (_inComment)
            {
                var end = html[i..].IndexOf("-->", StringComparison.Ordinal);
                if (end < 0) return;
                i += end + 3;
                _inComment = false;
                continue;
            }
            if (_rawTextEnd is not null)
            {
                var end = FindEndTag(html, i, _rawTextEnd);
                if (end < 0) return;
                _rawTextEnd = null;
                if (!SkipPast(html, ref i, end, '>')) return;
                continue;
            }

            var lt = html[i..].IndexOf('<');
            if (lt < 0) return;
            i += lt;
            if (i + 1 >= html.Length)
            {
                Failed = true; // A tag cut off at the end of a block.
                return;
            }
            var c = html[i + 1];
            if (c == '!')
            {
                if (html[i..].StartsWith("<!--", StringComparison.Ordinal))
                {
                    i += 4;
                    // "<!-->" and "<!--->" are complete, empty comments.
                    if (html[i..].StartsWith(">", StringComparison.Ordinal)) i += 1;
                    else if (html[i..].StartsWith("->", StringComparison.Ordinal)) i += 2;
                    else _inComment = true;
                    continue;
                }
                // A doctype, CDATA, or other bogus comment ends at the next '>'.
                if (!SkipPast(html, ref i, i, '>')) return;
                continue;
            }
            if (c == '?')
            {
                if (!SkipPast(html, ref i, i, '>')) return;
                continue;
            }
            if (c == '/')
            {
                if (i + 2 < html.Length && char.IsAsciiLetter(html[i + 2]))
                {
                    var name = ReadName(html, i + 2, out var afterName);
                    if (!SkipTag(html, afterName, out i, out _)) return;
                    if (_open.Count == 0 || !ReferenceEquals(_open[^1], name))
                    {
                        Failed = true;
                        return;
                    }
                    _open.RemoveAt(_open.Count - 1);
                    continue;
                }
                if (!SkipPast(html, ref i, i, '>')) return;
                continue;
            }
            if (char.IsAsciiLetter(c))
            {
                var name = ReadName(html, i + 1, out var afterName);
                if (!SkipTag(html, afterName, out i, out var selfClosing)) return;
                if (VoidElements.Contains(name)) continue;
                if (selfClosing && InForeignContent()) continue;
                if (name is "script")
                {
                    Failed = true; // Script content has its own rules for where it ends.
                    return;
                }
                if (name is "plaintext")
                {
                    _plaintext = true; // Everything after it is text.
                    return;
                }
                if (RawTextElements.Contains(name))
                {
                    _rawTextEnd = name;
                    continue;
                }
                _open.Add(name);
                continue;
            }
            i++; // A '<' that starts no tag is text.
        }
    }

    private bool InForeignContent()
    {
        foreach (var name in _open)
        {
            if (name is "svg" or "math") return true;
        }
        return false;
    }

    /// <summary>The lowercase tag name at <paramref name="start"/>, one string per name.</summary>
    private string ReadName(ReadOnlySpan<char> html, int start, out int end)
    {
        end = start;
        while (end < html.Length && html[end] is not ('>' or '/' or ' ' or '\t' or '\n' or '\r' or '\f')) end++;
        var raw = html[start..end];
        Span<char> lower = raw.Length <= 64 ? stackalloc char[raw.Length] : new char[raw.Length];
        raw.ToLowerInvariant(lower);
        var lookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(lower, out var name)) return name;
        name = new string(lower);
        _names.Add(name);
        return name;
    }

    /// <summary>Skips a tag's attributes to just past its '>'. Fails if the tag doesn't end in this piece.</summary>
    private bool SkipTag(ReadOnlySpan<char> html, int start, out int end, out bool selfClosing)
    {
        selfClosing = false;
        var k = start;
        while (k < html.Length)
        {
            var ch = html[k];
            if (ch == '>')
            {
                selfClosing = k > start && html[k - 1] == '/';
                end = k + 1;
                return true;
            }
            k++;
            if (ch != '=') continue;
            while (k < html.Length && html[k] is ' ' or '\t' or '\n' or '\r' or '\f') k++;
            if (k < html.Length && html[k] is '"' or '\'')
            {
                var close = html[(k + 1)..].IndexOf(html[k]);
                if (close < 0) break;
                k += close + 2;
            }
        }
        end = html.Length;
        Failed = true;
        return false;
    }

    /// <summary>Moves <paramref name="i"/> just past the next <paramref name="c"/> at or after <paramref name="from"/>.</summary>
    private bool SkipPast(ReadOnlySpan<char> html, ref int i, int from, char c)
    {
        var at = html[from..].IndexOf(c);
        if (at < 0)
        {
            Failed = true;
            return false;
        }
        i = from + at + 1;
        return true;
    }

    /// <summary>Where the closing tag of a raw-text element starts, or -1.</summary>
    private static int FindEndTag(ReadOnlySpan<char> html, int from, string name)
    {
        var i = from;
        while (true)
        {
            var at = html[i..].IndexOf("</", StringComparison.Ordinal);
            if (at < 0) return -1;
            i += at;
            var after = i + 2 + name.Length;
            if (after < html.Length
                && html.Slice(i + 2, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)
                && html[after] is '>' or '/' or ' ' or '\t' or '\n' or '\r' or '\f')
            {
                return i;
            }
            i += 2;
        }
    }
}

/// <summary>Writes into one growing array, so the rendered HTML isn't copied into a string.</summary>
internal sealed class CharBufferWriter(int capacity) : TextWriter
{
    private char[] _buffer = new char[Math.Max(256, capacity)];

    public int Length { get; private set; }

    public char[] Buffer => _buffer;

    public override Encoding Encoding => Encoding.Unicode;

    public override void Write(char value)
    {
        Ensure(1);
        _buffer[Length++] = value;
    }

    public override void Write(string? value)
    {
        if (value is not null) Write(value.AsSpan());
    }

    public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

    public override void Write(ReadOnlySpan<char> buffer)
    {
        Ensure(buffer.Length);
        buffer.CopyTo(_buffer.AsSpan(Length));
        Length += buffer.Length;
    }

    private void Ensure(int extra)
    {
        if (Length + extra > _buffer.Length) Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, Length + extra));
    }
}
