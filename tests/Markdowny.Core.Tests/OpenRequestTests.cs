using System.Buffers.Binary;
using System.Text;
using Markdowny.Core.Documents;

namespace Markdowny.Core.Tests;

public class OpenRequestTests
{
    [Fact]
    public void TheWireFormatIsACountThenLengthsAndUtf8()
    {
        var message = OpenRequest.Encode([@"C:\a.md", "é"]);
        byte[] expected =
        [
            2, 0, 0, 0,
            7, 0, 0, 0, (byte)'C', (byte)':', (byte)'\\', (byte)'a', (byte)'.', (byte)'m', (byte)'d',
            2, 0, 0, 0, 0xC3, 0xA9,
        ];
        Assert.Equal(expected, message);
    }

    [Fact]
    public async Task AnEmptyListRoundTrips() =>
        Assert.Empty(await OpenRequest.ReadAsync(new MemoryStream(OpenRequest.Encode([]))));

    [Fact]
    public async Task RandomPathListsRoundTrip()
    {
        var random = new Random(1209);
        for (var i = 0; i < 300; i++)
        {
            var paths = Enumerable.Range(0, random.Next(0, 12)).Select(_ => RandomPath(random)).ToList();
            var read = await OpenRequest.ReadAsync(new MemoryStream(OpenRequest.Encode(paths)));
            Assert.Equal(paths, read);
        }
    }

    [Fact]
    public async Task OnlyTheFirstMessageIsRead()
    {
        var stream = new MemoryStream([.. OpenRequest.Encode(["a"]), .. OpenRequest.Encode(["b", "c"])]);
        Assert.Equal(["a"], await OpenRequest.ReadAsync(stream));
        Assert.Equal(["b", "c"], await OpenRequest.ReadAsync(stream));
    }

    [Fact]
    public async Task EveryShortenedMessageIsRefused()
    {
        var message = OpenRequest.Encode([@"C:\docs\one.md", @"D:\two.md"]);
        for (var length = 0; length < message.Length; length++)
        {
            await Assert.ThrowsAsync<EndOfStreamException>(() => OpenRequest.ReadAsync(new MemoryStream(message, 0, length)));
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(OpenRequest.MaxPaths + 1)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public async Task ACountOutOfRangeIsRefusedBeforeReadingOn(int count)
    {
        var message = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(message, count);
        await Assert.ThrowsAsync<InvalidDataException>(() => OpenRequest.ReadAsync(new MemoryStream(message)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(OpenRequest.MaxPathBytes + 1)]
    [InlineData(int.MaxValue)]
    public async Task ALengthOutOfRangeIsRefusedBeforeAllocating(int length)
    {
        var message = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(message, 1);
        BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), length);
        await Assert.ThrowsAsync<InvalidDataException>(() => OpenRequest.ReadAsync(new MemoryStream(message)));
    }

    [Fact]
    public async Task TheLimitsThemselvesAreAccepted()
    {
        var longest = new string('a', OpenRequest.MaxPathBytes);
        Assert.Equal([longest], await OpenRequest.ReadAsync(new MemoryStream(OpenRequest.Encode([longest]))));
        var most = Enumerable.Repeat("x", OpenRequest.MaxPaths).ToList();
        Assert.Equal(OpenRequest.MaxPaths, (await OpenRequest.ReadAsync(new MemoryStream(OpenRequest.Encode(most)))).Count);
    }

    [Fact]
    public void MessagesTheReaderWouldRefuseAreNotSent()
    {
        Assert.Throws<ArgumentException>(() => OpenRequest.Encode(Enumerable.Repeat("x", OpenRequest.MaxPaths + 1).ToList()));
        // Counted in UTF-8 bytes, not characters.
        Assert.Throws<ArgumentException>(() => OpenRequest.Encode([new string('é', (OpenRequest.MaxPathBytes / 2) + 1)]));
    }

    /// <summary>
    /// Fuzz: random bytes, and valid messages with random bytes changed, either read as a list of
    /// paths or are refused with InvalidDataException or EndOfStreamException, and nothing else.
    /// </summary>
    [Fact]
    public async Task RandomBytesAreReadOrRefusedCleanly()
    {
        var random = new Random(2026);
        for (var i = 0; i < 5000; i++)
        {
            byte[] message;
            if (i % 2 == 0)
            {
                message = new byte[random.Next(0, 64)];
                random.NextBytes(message);
            }
            else
            {
                message = OpenRequest.Encode(Enumerable.Range(0, random.Next(1, 4)).Select(_ => RandomPath(random)).ToList());
                for (var flips = random.Next(1, 4); flips > 0; flips--) message[random.Next(message.Length)] = (byte)random.Next(256);
            }

            try
            {
                var paths = await OpenRequest.ReadAsync(new MemoryStream(message));
                Assert.All(paths, Assert.NotNull);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                // Refused, as it should be.
            }
        }
    }

    private static string RandomPath(Random random)
    {
        var sb = new StringBuilder(@"C:\");
        for (var i = random.Next(0, 40); i > 0; i--)
        {
            sb.Append(random.Next(5) switch
            {
                0 => '\\',
                1 => (char)random.Next(0x80, 0x800),
                2 => "😀"[0..2],
                _ => (char)random.Next('a', 'z' + 1),
            });
        }
        return sb.ToString();
    }
}
