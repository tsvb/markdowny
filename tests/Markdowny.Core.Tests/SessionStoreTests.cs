using System.Text;
using Markdowny.Core.Settings;

namespace Markdowny.Core.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"markdowny-session-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private string CopiesDirectory => Path.Combine(_directory, "session");

    [Fact]
    public void No_session_yet_is_empty()
    {
        var session = new SessionStore(_directory).Load();
        Assert.Empty(session.Files);
        Assert.Equal(-1, session.Selected);
    }

    [Fact]
    public void Files_their_order_the_selection_and_copies_come_back()
    {
        var store = new SessionStore(_directory);
        store.Save([(@"C:\notes\b.md", Encoding.UTF8.GetBytes("# B\n")), (@"C:\notes\a.md", null)], selected: 1);

        var session = new SessionStore(_directory).Load();
        Assert.Equal([@"C:\notes\b.md", @"C:\notes\a.md"], session.Files.Select(f => f.Path));
        Assert.Equal(1, session.Selected);
        Assert.Equal("# B\n", Encoding.UTF8.GetString(store.ReadCopy(session.Files[0])!));
        Assert.Null(store.ReadCopy(session.Files[1]));
    }

    [Fact]
    public void Saving_again_removes_the_old_copies()
    {
        var store = new SessionStore(_directory);
        store.Save([(@"C:\a.md", [1, 2, 3])], selected: 0);
        store.Save([(@"C:\b.md", [4])], selected: 0);

        var copy = Assert.Single(Directory.GetFiles(CopiesDirectory));
        Assert.Equal([4], File.ReadAllBytes(copy));
    }

    [Fact]
    public void A_deleted_copy_reads_as_none()
    {
        var store = new SessionStore(_directory);
        store.Save([(@"C:\a.md", [1])], selected: 0);
        var file = store.Load().Files[0];

        store.DeleteCopy(file);
        Assert.Null(store.ReadCopy(file));
        Assert.Empty(Directory.GetFiles(CopiesDirectory));
    }

    [Fact]
    public void Clearing_forgets_the_files_and_deletes_every_copy()
    {
        var store = new SessionStore(_directory);
        store.Save([(@"C:\a.md", [1]), (@"C:\b.md", [2])], selected: 0);

        store.Clear();
        Assert.Empty(store.Load().Files);
        Assert.False(Directory.Exists(CopiesDirectory));
        store.Clear(); // Nothing left to clear: no error.
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "files": null }""")]
    [InlineData("[]")]
    public void A_damaged_session_file_is_an_empty_session(string json)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "session.json"), json);
        Assert.Empty(new SessionStore(_directory).Load().Files);
    }

    [Fact]
    public void Blank_or_relative_paths_an_out_of_range_selection_and_copy_names_that_leave_the_folder_are_ignored()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "session.json"), """
            { "selected": 5, "files": [
                { "path": "" },
                null,
                { "path": "notes.md" },
                { "path": "C:\\a.md", "copy": "..\\settings.json" },
                { "path": "C:\\b.md", "copy": "C:\\Windows\\win.ini" }
            ] }
            """);

        var store = new SessionStore(_directory);
        var session = store.Load();
        Assert.Equal([@"C:\a.md", @"C:\b.md"], session.Files.Select(f => f.Path));
        Assert.All(session.Files, f => Assert.Null(f.Copy));
        Assert.Equal(-1, session.Selected);
    }
}
