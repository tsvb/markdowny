namespace Markdowny.Core.Documents;

/// <summary>
/// The file starts with a byte order mark but has bytes that aren't valid in the encoding it names
/// (a stray Windows-1252 byte in a UTF-8 file, or a UTF-16 file with an odd number of bytes). It
/// isn't opened: replacing those bytes would change the file when it is saved. An
/// <see cref="IOException"/>, so it is reported wherever a file that can't be read is.
/// </summary>
public sealed class UndecodableTextException(string encodingName, Exception innerException)
    : IOException($"This file is marked as {encodingName} but has bytes that aren't valid {encodingName}, so markdowny can't open it without changing it.", innerException)
{
    /// <summary>The display name of the encoding the byte order mark names, as in <see cref="TextFormat.EncodingName"/> without "with BOM".</summary>
    public string EncodingName { get; } = encodingName;
}
