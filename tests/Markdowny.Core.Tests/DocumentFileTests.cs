using System.Text;
using Markdowny.Core.Documents;

namespace Markdowny.Core.Tests;

public class DocumentFileTests
{
    [Fact]
    public void TextIsNotBinary()
    {
        Assert.False(DocumentFile.LooksBinary(Encoding.UTF8.GetBytes("# Title\r\n\r\nText with ünïcode.\n")));
        Assert.False(DocumentFile.LooksBinary([]));
    }

    [Fact]
    public void Utf16AndUtf32WithByteOrderMarksAreText()
    {
        Assert.False(DocumentFile.LooksBinary([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("# Title")]));
        Assert.False(DocumentFile.LooksBinary([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes("# Title")]));
        Assert.False(DocumentFile.LooksBinary([.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes("# Title")]));
        Assert.False(DocumentFile.LooksBinary([0x00, 0x00, 0xFE, 0xFF, 0x00, 0x00, 0x00, 0x41]));
    }

    [Fact]
    public void NulBytesWithoutByteOrderMarkAreBinary()
    {
        Assert.True(DocumentFile.LooksBinary([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00]));
        Assert.True(DocumentFile.LooksBinary([(byte)'M', (byte)'Z', 0x90, 0x00]));
    }
}
