using System.Text;

namespace Markdowny.Core.Documents;

public enum LineEndingKind
{
    LF,
    CRLF,
    CR,
}

/// <summary>How a file was stored, so saving writes it back the same way.</summary>
public sealed record TextFormat(Encoding Encoding, bool HasBom, LineEndingKind LineEnding, bool HadMixedLineEndings = false)
{
    /// <summary>Format for new documents: UTF-8 without BOM, LF line endings (the norm for Markdown in git).</summary>
    public static TextFormat Default { get; } = new(new UTF8Encoding(false), false, LineEndingKind.LF);

    public string EncodingName => Encoding switch
    {
        UTF8Encoding => HasBom ? "UTF-8 with BOM" : "UTF-8",
        UnicodeEncoding { CodePage: 1201 } => "UTF-16 BE",
        UnicodeEncoding => "UTF-16 LE",
        UTF32Encoding { CodePage: 12001 } => "UTF-32 BE",
        UTF32Encoding => "UTF-32 LE",
        _ => Encoding.WebName,
    };
}

/// <summary>Decodes and encodes text files while preserving encoding, BOM, and line endings.</summary>
public static class TextFileCodec
{
    static TextFileCodec() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static (string Text, TextFormat Format) Decode(ReadOnlySpan<byte> bytes)
    {
        Encoding encoding;
        int bomLength;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            (encoding, bomLength) = (new UTF8Encoding(false, true), 3);
        }
        else if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0x00, 0x00]))
        {
            (encoding, bomLength) = (new UTF32Encoding(false, false, true), 4);
        }
        else if (bytes.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0xFE, 0xFF]))
        {
            (encoding, bomLength) = (new UTF32Encoding(true, false, true), 4);
        }
        else if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            (encoding, bomLength) = (new UnicodeEncoding(false, false, true), 2);
        }
        else if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            (encoding, bomLength) = (new UnicodeEncoding(true, false, true), 2);
        }
        else
        {
            (encoding, bomLength) = (new UTF8Encoding(false, true), 0);
        }

        string text;
        try
        {
            text = encoding.GetString(bytes[bomLength..]);
        }
        catch (DecoderFallbackException) when (bomLength == 0)
        {
            // Not valid UTF-8 and no BOM: assume the Windows ANSI code page used by older editors.
            encoding = Encoding.GetEncoding(1252);
            text = encoding.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            // A byte order mark says which encoding the file is in, so guessing another one would be wrong.
            throw new UndecodableTextException(new TextFormat(encoding, false, LineEndingKind.LF).EncodingName, ex);
        }

        var (ending, mixed) = DetectLineEnding(text, LineEndingKind.LF);
        return (text, new TextFormat(WithoutThrowing(encoding), bomLength > 0, ending, mixed));
    }

    /// <summary>
    /// Encodes text (already using the wanted line endings) with the format's encoding and BOM.
    /// Throws <see cref="UnencodableTextException"/> if the encoding can't store every character,
    /// rather than replacing them with "?".
    /// </summary>
    public static byte[] Encode(string text, TextFormat format)
    {
        var encoding = Strict(format.Encoding);
        var preamble = format.HasBom ? Bom(format.Encoding) : [];
        try
        {
            // One array for BOM and body, so a large document isn't encoded into a second array and copied.
            var result = new byte[preamble.Length + encoding.GetByteCount(text)];
            preamble.CopyTo(result, 0);
            encoding.GetBytes(text, result.AsSpan(preamble.Length));
            return result;
        }
        catch (EncoderFallbackException ex)
        {
            var character = ex.IsUnknownSurrogate() ? string.Concat(ex.CharUnknownHigh, ex.CharUnknownLow) : ex.CharUnknown.ToString();
            throw new UnencodableTextException(format.EncodingName, character);
        }
    }

    /// <summary>
    /// The encoding with a fallback that throws for characters it can't store. The Unicode encodings
    /// store every character, so they are used as they are.
    /// </summary>
    private static Encoding Strict(Encoding encoding)
    {
        if (encoding is UTF8Encoding or UnicodeEncoding or UTF32Encoding) return encoding;
        var strict = (Encoding)encoding.Clone();
        strict.EncoderFallback = EncoderFallback.ExceptionFallback;
        return strict;
    }

    /// <summary>Returns the most common line ending, and whether more than one kind is present.</summary>
    public static (LineEndingKind Ending, bool Mixed) DetectLineEnding(string text, LineEndingKind fallback)
    {
        int lf = 0, crlf = 0, cr = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    crlf++;
                    i++;
                }
                else
                {
                    cr++;
                }
            }
            else if (text[i] == '\n')
            {
                lf++;
            }
        }

        var kinds = (lf > 0 ? 1 : 0) + (crlf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0);
        if (kinds == 0) return (fallback, false);
        var ending = crlf >= lf && crlf >= cr ? LineEndingKind.CRLF : lf >= cr ? LineEndingKind.LF : LineEndingKind.CR;
        return (ending, kinds > 1);
    }

    private static byte[] Bom(Encoding encoding) => encoding switch
    {
        UTF8Encoding => [0xEF, 0xBB, 0xBF],
        UnicodeEncoding { CodePage: 1201 } => [0xFE, 0xFF],
        UnicodeEncoding => [0xFF, 0xFE],
        UTF32Encoding { CodePage: 12001 } => [0x00, 0x00, 0xFE, 0xFF],
        UTF32Encoding => [0xFF, 0xFE, 0x00, 0x00],
        _ => encoding.GetPreamble(),
    };

    /// <summary>Strict decoding is only needed to detect invalid UTF-8; saving should never throw.</summary>
    private static Encoding WithoutThrowing(Encoding encoding) => encoding switch
    {
        UTF8Encoding => new UTF8Encoding(false),
        UnicodeEncoding u => new UnicodeEncoding(u.CodePage == 1201, false),
        UTF32Encoding u => new UTF32Encoding(u.CodePage == 12001, false),
        _ => encoding,
    };
}
