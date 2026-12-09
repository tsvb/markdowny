using Markdowny.Core.Preview;

namespace Markdowny.Core.Tests;

public class LinkActionTests
{
    // ---------- From the editor ----------

    [Theory]
    [InlineData("#intro", "intro")]
    [InlineData("#my%20heading", "my heading")]
    [InlineData("#", "")]
    public void HashLinksGoToAHeading(string target, string id)
    {
        Assert.Equal(new LinkAction(LinkActionKind.Heading, id), LinkAction.ForEditor(target, null));
        Assert.Equal(new LinkAction(LinkActionKind.Heading, id), LinkAction.ForEditor(target, Saved("readme.md")));
    }

    [Theory]
    [InlineData("https://example.com/a?b#c")]
    [InlineData("http://example.com")]
    [InlineData("mailto:someone@example.com")]
    public void AbsoluteUrlsOpenInTheBrowser(string target)
    {
        var action = LinkAction.ForEditor(target, Saved("readme.md"));
        Assert.Equal(LinkActionKind.Web, action.Kind);
        Assert.Equal(new Uri(target), action.Uri);
    }

    [Theory]
    [InlineData("other.md")]
    [InlineData("?query")]
    [InlineData("")]
    public void RelativeLinksNeedASavedDocument(string target) =>
        Assert.Equal(LinkAction.None, LinkAction.ForEditor(target, null));

    [Theory]
    [InlineData("other.md", "other.md")]
    [InlineData("sub/other.md#part", "sub/other.md")]
    [InlineData("my%20notes.md?x=1", "my notes.md")]
    [InlineData("../up.md", "../up.md")]
    public void RelativeLinksResolveAgainstTheDocumentsFolder(string target, string relative)
    {
        var document = Saved("readme.md");
        var expected = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(document)!, relative.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(new LinkAction(LinkActionKind.File, expected), LinkAction.ForEditor(target, document));
    }

    [Fact]
    public void ALinkWithOnlyAQueryIsNothing() =>
        Assert.Equal(LinkAction.None, LinkAction.ForEditor("?x", Saved("readme.md")));

    [WindowsTheory]
    [InlineData(@"file:///C:/docs/a.md", @"C:\docs\a.md", LinkActionKind.File)]
    [InlineData(@"C:\docs\a.md", @"C:\docs\a.md", LinkActionKind.File)]
    [InlineData(@"\\evil.example\share\a.md", @"\\evil.example\share\a.md", LinkActionKind.BlockedFile)]
    [InlineData(@"file://evil.example/share/a.md", @"\\evil.example\share\a.md", LinkActionKind.BlockedFile)]
    public void FileLinksAreCheckedBeforeTheyAreFollowed(string target, string path, LinkActionKind kind) =>
        Assert.Equal(new LinkAction(kind, path), LinkAction.ForEditor(target, @"C:\docs\readme.md"));

    /// <summary>
    /// Device paths are never opened, however they are written. ("?" also starts a query, so the
    /// path may be cut short first; what is left is blocked or isn't a path at all.)
    /// </summary>
    [WindowsTheory]
    [InlineData(@"\\?\C:\a.md")]
    [InlineData(@"\\.\C:\a.md")]
    [InlineData(@"\\.\pipe\markdowny")]
    [InlineData("//?/C:/a.md")]
    public void DevicePathsAreBlocked(string target) =>
        Assert.NotEqual(LinkActionKind.File, LinkAction.ForEditor(target, @"C:\docs\readme.md").Kind);

    [WindowsFact]
    public void RelativeLinksOnAShareStayOnIt()
    {
        Assert.Equal(new LinkAction(LinkActionKind.File, @"\\server\share\b.md"), LinkAction.ForEditor("b.md", @"\\server\share\a.md"));
        Assert.Equal(new LinkAction(LinkActionKind.File, @"\\server\share\b.md"), LinkAction.ForEditor("../../b.md", @"\\server\share\a.md"));
    }

    // ---------- From the preview ----------

    [Theory]
    [InlineData("https://example.com/")]
    [InlineData("mailto:someone@example.com")]
    public void PreviewLinksElsewhereOpenInTheBrowser(string link) =>
        Assert.Equal(new LinkAction(LinkActionKind.Web, Uri: new Uri(link)), LinkAction.ForPreview(link, null));

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("relative/path.md")]
    public void PreviewLinksThatArentUrlsAreNothing(string link) =>
        Assert.Equal(LinkAction.None, LinkAction.ForPreview(link, null));

    [Theory]
    [InlineData("https://doc.markdowny/#intro", "intro")]
    [InlineData("https://DOC.markdowny/#two%20words", "two words")]
    public void AnUnsavedDocumentsOwnPageScrollsToTheHeading(string link, string id) =>
        Assert.Equal(new LinkAction(LinkActionKind.Heading, id), LinkAction.ForPreview(link, null));

    [Theory]
    [InlineData("https://doc.markdowny/")]
    [InlineData("https://doc.markdowny/#")]
    [InlineData("https://doc.markdowny/not-a-path")]
    public void PreviewLinksToNoFileAreNothing(string link) =>
        Assert.Equal(LinkAction.None, LinkAction.ForPreview(link, null));

    [WindowsTheory]
    [InlineData("https://doc.markdowny/C:/docs/readme.md#part", LinkActionKind.Heading, "part")]
    [InlineData("https://doc.markdowny/c:/DOCS/README.md#part", LinkActionKind.Heading, "part")]
    [InlineData("https://doc.markdowny/C:/docs/#part", LinkActionKind.Heading, "part")]
    [InlineData("https://doc.markdowny/C:/docs/readme.md", LinkActionKind.None, null)]
    [InlineData("https://doc.markdowny/C:/docs/other.md#x", LinkActionKind.File, @"C:\docs\other.md")]
    [InlineData("https://doc.markdowny/C:/docs/my%20notes.md", LinkActionKind.File, @"C:\docs\my notes.md")]
    [InlineData("https://doc.markdowny/UNC/evil.example/share/x.md", LinkActionKind.BlockedFile, @"\\evil.example\share\x.md")]
    public void PreviewLinksToFilesAreCheckedBeforeTheyAreFollowed(string link, LinkActionKind kind, string? target) =>
        Assert.Equal(new LinkAction(kind, target), LinkAction.ForPreview(link, @"C:\docs\readme.md"));

    /// <summary>A path for a saved document, in a folder that exists on any system.</summary>
    private static string Saved(string name) => Path.Combine(Path.GetTempPath(), "markdowny-links", name);
}
