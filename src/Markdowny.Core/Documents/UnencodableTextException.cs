namespace Markdowny.Core.Documents;

/// <summary>
/// The text has a character the file's encoding can't store (an emoji in a Windows-1252 file, for
/// example). Nothing is written: saving it anyway would turn the character into "?".
/// </summary>
public sealed class UnencodableTextException(string encodingName, string character)
    : Exception($"{encodingName} can't store the character \"{character}\".")
{
    /// <summary>The display name of the encoding, as in <see cref="TextFormat.EncodingName"/>.</summary>
    public string EncodingName { get; } = encodingName;

    /// <summary>The first character that can't be stored (two UTF-16 code units for an emoji).</summary>
    public string Character { get; } = character;
}
