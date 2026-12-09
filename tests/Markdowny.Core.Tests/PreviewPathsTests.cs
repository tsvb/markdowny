using Markdowny.Core.Preview;

namespace Markdowny.Core.Tests;

public class PreviewPathsTests
{
    [WindowsTheory]
    [InlineData(@"C:\docs", "https://doc.markdowny/C:/docs/")]
    [InlineData(@"C:\docs\", "https://doc.markdowny/C:/docs/")]
    [InlineData(@"\\server\share\docs", "https://doc.markdowny/UNC/server/share/docs/")]
    [InlineData(null, "https://doc.markdowny/")]
    public void BaseHrefMapsTheDocumentFolder(string? folder, string expected) =>
        Assert.Equal(expected, PreviewPaths.BaseHrefFor(folder));

    [WindowsTheory]
    [InlineData("https://doc.markdowny/C:/docs/a.png", @"C:\docs\a.png")]
    [InlineData("https://doc.markdowny/C:/docs/my%20image.png", @"C:\docs\my image.png")]
    [InlineData("https://doc.markdowny/C:/docs/%2e%2e/x.png", @"C:\x.png")]
    [InlineData("https://doc.markdowny/UNC/server/share/a.png", @"\\server\share\a.png")]
    [InlineData("https://doc.markdowny/", null)]
    [InlineData("https://doc.markdowny/docs/a.png", null)]
    [InlineData("https://doc.markdowny/C:", null)]
    public void FilePathMapsUrlsBack(string url, string? expected) =>
        Assert.Equal(expected, PreviewPaths.FilePathFor(new Uri(url)));

    [WindowsFact]
    public void RelativeLinksCanClimbToAnotherComputerButAreNotAllowed()
    {
        var document = @"C:\docs\sub\readme.md";
        var url = new Uri(new Uri(PreviewPaths.BaseHrefFor(@"C:\docs\sub")), "../../../../../UNC/evil.example/share/x.png");
        var path = PreviewPaths.FilePathFor(url);
        Assert.Equal(@"\\evil.example\share\x.png", path);
        Assert.False(PreviewPaths.IsAllowedPath(path!, document));
    }

    [WindowsTheory]
    [InlineData(@"C:\images\a.png", @"C:\docs\readme.md", true)]
    [InlineData(@"D:\images\a.png", null, true)]
    [InlineData(@"\\server\share\images\a.png", @"\\server\share\docs\readme.md", true)]
    [InlineData(@"\\SERVER\Share\a.png", @"\\server\share\readme.md", true)]
    [InlineData(@"\\server\share\..\other\a.png", @"\\server\share\readme.md", true)]
    [InlineData(@"\\evil\share\a.png", @"C:\docs\readme.md", false)]
    [InlineData(@"\\evil\share\a.png", null, false)]
    [InlineData(@"\\evil\share\a.png", @"\\server\share\readme.md", false)]
    [InlineData(@"\\server\other\a.png", @"\\server\share\readme.md", false)]
    [InlineData("//evil/share/a.png", @"C:\docs\readme.md", false)]
    [InlineData(@"\\?\C:\images\a.png", @"C:\docs\readme.md", false)]
    [InlineData(@"\\.\pipe\x", @"C:\docs\readme.md", false)]
    [InlineData(@"\\?\UNC\server\share\a.png", @"\\server\share\readme.md", false)]
    [InlineData(@"images\a.png", @"C:\docs\readme.md", false)]
    [InlineData(@"C:images\a.png", @"C:\docs\readme.md", false)]
    public void OnlyLocalPathsAndTheDocumentsOwnShareAreAllowed(string path, string? document, bool allowed) =>
        Assert.Equal(allowed, PreviewPaths.IsAllowedPath(path, document));
}
