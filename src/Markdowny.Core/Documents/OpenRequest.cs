using System.Buffers.Binary;
using System.Text;

namespace Markdowny.Core.Documents;

/// <summary>
/// The message a later markdowny sends to the first one over the single-instance pipe: the files
/// to open. A count, then each path as a length and its UTF-8 bytes; numbers are 32-bit little-endian.
/// </summary>
/// <remarks>
/// Only processes of the same user can connect to the pipe, but the reader still treats the message
/// as untrusted: counts and lengths are checked before anything is allocated, and a short or
/// oversized message is refused with <see cref="InvalidDataException"/>.
/// </remarks>
public static class OpenRequest
{
    /// <summary>The most paths one message may carry.</summary>
    public const int MaxPaths = 10_000;

    /// <summary>The most UTF-8 bytes one path may have.</summary>
    public const int MaxPathBytes = 64 * 1024;

    /// <summary>Encodes <paramref name="paths"/> as one message.</summary>
    /// <exception cref="ArgumentException">There are more than <see cref="MaxPaths"/> paths, or one is longer than <see cref="MaxPathBytes"/>.</exception>
    public static byte[] Encode(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count > MaxPaths) throw new ArgumentException($"At most {MaxPaths} paths can be sent.", nameof(paths));
        var encoded = new byte[paths.Count][];
        var size = 4;
        for (var i = 0; i < paths.Count; i++)
        {
            encoded[i] = Encoding.UTF8.GetBytes(paths[i]);
            if (encoded[i].Length > MaxPathBytes) throw new ArgumentException("A path is too long to send.", nameof(paths));
            size += 4 + encoded[i].Length;
        }

        var message = new byte[size];
        BinaryPrimitives.WriteInt32LittleEndian(message, paths.Count);
        var at = 4;
        foreach (var bytes in encoded)
        {
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(at), bytes.Length);
            bytes.CopyTo(message, at + 4);
            at += 4 + bytes.Length;
        }
        return message;
    }

    /// <summary>Reads one message from <paramref name="stream"/>.</summary>
    /// <exception cref="InvalidDataException">The count or a length is out of range.</exception>
    /// <exception cref="EndOfStreamException">The stream ended before the message did.</exception>
    public static async Task<List<string>> ReadAsync(Stream stream, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var number = new byte[4];
        var count = await ReadInt32Async(stream, number, token).ConfigureAwait(false);
        if (count is < 0 or > MaxPaths) throw new InvalidDataException("Too many paths.");
        var paths = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var length = await ReadInt32Async(stream, number, token).ConfigureAwait(false);
            if (length is < 0 or > MaxPathBytes) throw new InvalidDataException("Path too long.");
            var bytes = new byte[length];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            paths.Add(Encoding.UTF8.GetString(bytes));
        }
        return paths;
    }

    private static async Task<int> ReadInt32Async(Stream stream, byte[] buffer, CancellationToken token)
    {
        await stream.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt32LittleEndian(buffer);
    }
}
