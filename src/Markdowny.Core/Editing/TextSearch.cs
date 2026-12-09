using System.Text;
using System.Text.RegularExpressions;

namespace Markdowny.Core.Editing;

/// <summary>What the find bar looks for.</summary>
public sealed record SearchQuery(string Pattern, bool MatchCase = false, bool WholeWord = false, bool UseRegex = false);

/// <summary>One match, from <see cref="Start"/> up to (not including) <see cref="End"/>; it can span lines.</summary>
public readonly record struct SearchMatch(TextPos Start, TextPos End);

/// <summary>
/// Every match of a query in a document, in order. <see cref="Error"/> says why there are none when the
/// pattern is not a valid regular expression or took too long.
/// </summary>
public sealed record SearchResults(IReadOnlyList<SearchMatch> Matches, bool Truncated = false, string? Error = null)
{
    public static readonly SearchResults Empty = new([]);

    public int Count => Matches.Count;

    /// <summary>The match the selection is exactly on, or -1.</summary>
    public int IndexOf(TextPos selectionStart, TextPos selectionEnd)
    {
        var i = FirstAtOrAfter(selectionStart);
        return i < Matches.Count && Matches[i].Start == selectionStart && Matches[i].End == selectionEnd ? i : -1;
    }

    /// <summary>
    /// The match to go to from a selection. Forward: the first that starts at or after <paramref name="from"/>.
    /// Backward: the last that starts before it. <paramref name="wrapped"/> says the search went round the
    /// end (or the top) of the document. -1 when there are no matches.
    /// </summary>
    public int Next(TextPos from, bool backwards, out bool wrapped)
    {
        wrapped = false;
        if (Matches.Count == 0) return -1;
        var i = FirstAtOrAfter(from);
        if (!backwards)
        {
            if (i < Matches.Count) return i;
            wrapped = true;
            return 0;
        }
        if (i > 0) return i - 1;
        wrapped = true;
        return Matches.Count - 1;
    }

    /// <summary>Index of the first match that starts at or after <paramref name="pos"/> (binary search).</summary>
    private int FirstAtOrAfter(TextPos pos)
    {
        int lo = 0, hi = Matches.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (Matches[mid].Start < pos) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}

/// <summary>
/// Find and replace over a document's lines: plain text or .NET regular expressions, with match case and
/// whole word. Lines are joined with '\n', so <c>^</c> and <c>$</c> match at each line and a pattern can
/// match across lines with <c>\n</c>. Empty matches (from <c>^</c> or <c>x*</c>) are skipped: there is
/// nothing to select or replace.
/// </summary>
public static class TextSearch
{
    /// <summary>Counting stops here, so a pattern like <c>.</c> on a large file stays quick.</summary>
    public const int MaxMatches = 10_000;

    /// <summary>How long one regular expression step may run before the search gives up.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);

    /// <summary>Builds the regular expression for a query, or says why the pattern is not valid.</summary>
    public static Regex? Build(SearchQuery query, out string? error)
    {
        error = null;
        if (query.Pattern.Length == 0) return null;
        var pattern = query.UseRegex ? query.Pattern : Regex.Escape(query.Pattern);
        // A word character on neither side, which also works for patterns that start or end in punctuation.
        if (query.WholeWord) pattern = $@"(?<!\w)(?:{pattern})(?!\w)";
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!query.MatchCase) options |= RegexOptions.IgnoreCase;
        try
        {
            return new Regex(pattern, options, Timeout);
        }
        catch (ArgumentException e)
        {
            error = Describe(e);
            return null;
        }
    }

    public static SearchResults FindAll(IReadOnlyList<string> lines, SearchQuery query, CancellationToken token = default)
    {
        var regex = Build(query, out var error);
        if (regex is null) return error is null ? SearchResults.Empty : new SearchResults([], Error: error);
        var text = new DocumentText(lines);
        var matches = new List<SearchMatch>();
        try
        {
            for (var m = regex.Match(text.Text); m.Success; m = m.NextMatch())
            {
                token.ThrowIfCancellationRequested();
                if (m.Length == 0) continue;
                if (matches.Count == MaxMatches) return new SearchResults(matches, Truncated: true);
                matches.Add(new SearchMatch(text.PosOf(m.Index), text.PosOf(m.Index + m.Length)));
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new SearchResults([], Error: "The search took too long");
        }
        return new SearchResults(matches);
    }

    /// <summary>
    /// Replace: when the selection is exactly a match, replaces it and selects the next match after it;
    /// null when the selection is not on a match (then the caller goes to the next one instead).
    /// </summary>
    public static LineEdit? ReplaceNext(EditorState state, SearchQuery query, string replacement)
    {
        if (!state.HasSelection) return null;
        var regex = Build(query, out _);
        if (regex is null) return null;
        var text = new DocumentText(state.Lines);
        var start = text.OffsetOf(state.SelectionStart);
        var end = text.OffsetOf(state.SelectionEnd);
        Match m;
        try
        {
            m = regex.Match(text.Text, start);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
        if (!m.Success || m.Index != start || m.Index + m.Length != end) return null;

        var inserted = Expand(m, replacement, query.UseRegex);
        var newText = string.Concat(text.Text.AsSpan(0, start), inserted, text.Text.AsSpan(end));
        var newLines = newText.Split('\n');
        var after = new DocumentText(newLines);
        var afterInsert = after.PosOf(start + inserted.Length);

        // Select the next match after the replacement, going round to the top; else leave the caret after it.
        var (selStart, selEnd) = (afterInsert, afterInsert);
        var next = FindAll(newLines, query);
        if (next.Next(afterInsert, backwards: false, out _) is var i and >= 0)
        {
            (selStart, selEnd) = (next.Matches[i].Start, next.Matches[i].End);
        }
        return Changed(state.Lines, newLines, selStart, selEnd);
    }

    /// <summary>Replaces every match as one edit; null when there is nothing to replace.</summary>
    public static LineEdit? ReplaceAll(EditorState state, SearchQuery query, string replacement, out int count)
    {
        count = 0;
        var regex = Build(query, out _);
        if (regex is null) return null;
        var text = new DocumentText(state.Lines);
        var builder = new StringBuilder(text.Text.Length);
        var copied = 0;
        var caret = text.OffsetOf(state.SelectionStart);
        var newCaret = caret;
        try
        {
            for (var m = regex.Match(text.Text); m.Success; m = m.NextMatch())
            {
                if (m.Length == 0) continue;
                var inserted = Expand(m, replacement, query.UseRegex);
                builder.Append(text.Text, copied, m.Index - copied).Append(inserted);
                copied = m.Index + m.Length;
                // The caret keeps its place in the text around it.
                if (m.Index + m.Length <= caret) newCaret += inserted.Length - m.Length;
                else if (m.Index < caret) newCaret = builder.Length;
                count++;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            count = 0;
            return null;
        }
        if (count == 0) return null;
        builder.Append(text.Text, copied, text.Text.Length - copied);
        var newLines = builder.ToString().Split('\n');
        var pos = new DocumentText(newLines).PosOf(Math.Min(newCaret, builder.Length));
        return Changed(state.Lines, newLines, pos, pos);
    }

    /// <summary>
    /// The text a match is replaced with. With regular expressions, <c>$1</c>, <c>${name}</c> and <c>$0</c>
    /// insert groups, <c>$$</c> a dollar sign, and <c>\n</c>, <c>\t</c> and <c>\\</c> a line break, tab and
    /// backslash. Without, the replacement is used as typed.
    /// </summary>
    public static string Expand(Match match, string replacement, bool useRegex)
    {
        if (!useRegex) return replacement;
        var unescaped = new StringBuilder(replacement.Length);
        for (var i = 0; i < replacement.Length; i++)
        {
            var c = replacement[i];
            if (c == '\\' && i + 1 < replacement.Length)
            {
                var next = replacement[i + 1];
                var mapped = next switch { 'n' => "\n", 't' => "\t", '\\' => "\\", _ => null };
                if (mapped is not null)
                {
                    unescaped.Append(mapped);
                    i++;
                    continue;
                }
            }
            unescaped.Append(c);
        }
        return match.Result(unescaped.ToString());
    }

    /// <summary>The smallest edit that turns <paramref name="before"/> into <paramref name="after"/>.</summary>
    private static LineEdit Changed(IReadOnlyList<string> before, IReadOnlyList<string> after, TextPos selStart, TextPos selEnd)
    {
        var first = 0;
        while (first < before.Count && first < after.Count && before[first] == after[first]) first++;
        int lastBefore = before.Count - 1, lastAfter = after.Count - 1;
        while (lastBefore >= first && lastAfter >= first && before[lastBefore] == after[lastAfter])
        {
            lastBefore--;
            lastAfter--;
        }
        var newLines = new List<string>();
        for (var i = first; i <= lastAfter; i++) newLines.Add(after[i]);
        return new LineEdit(first, lastBefore - first + 1, newLines, selStart, selEnd);
    }

    private static string Describe(ArgumentException e)
    {
        // RegexParseException's message is "Invalid pattern 'x' at offset 3. Not enough )'s."; keep the reason.
        var message = e.Message;
        var dot = message.IndexOf(". ", StringComparison.Ordinal);
        var reason = dot >= 0 ? message[(dot + 2)..].TrimEnd('.') : message.TrimEnd('.');
        return $"Not a valid pattern: {reason}";
    }

    /// <summary>The document as one string, with conversions between offsets in it and line/column.</summary>
    private sealed class DocumentText
    {
        private readonly int[] _lineStarts;

        public DocumentText(IReadOnlyList<string> lines)
        {
            _lineStarts = new int[Math.Max(1, lines.Count)];
            var builder = new StringBuilder();
            for (var i = 0; i < lines.Count; i++)
            {
                if (i > 0) builder.Append('\n');
                _lineStarts[i] = builder.Length;
                builder.Append(lines[i]);
            }
            Text = builder.ToString();
        }

        public string Text { get; }

        public TextPos PosOf(int offset)
        {
            var line = Array.BinarySearch(_lineStarts, offset);
            if (line < 0) line = ~line - 1;
            return new TextPos(line, offset - _lineStarts[line]);
        }

        public int OffsetOf(TextPos pos) =>
            pos.Line >= _lineStarts.Length ? Text.Length : Math.Min(Text.Length, _lineStarts[pos.Line] + pos.Col);
    }
}
