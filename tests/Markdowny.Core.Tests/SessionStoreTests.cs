using System.Security.Cryptography;
using System.Text;
using Markdowny.Core.Documents;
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

    /// <summary>A full path on this OS (the session only keeps full paths).</summary>
    private static string FullPath(params string[] parts) => Path.Combine([Path.GetTempPath(), .. parts]);

    private static SessionEntry File(string path, byte[]? copy) => new(path, copy);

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
        var b = FullPath("notes", "b.md");
        var a = FullPath("notes", "a.md");
        var store = new SessionStore(_directory);
        Assert.True(store.Save([File(b, Encoding.UTF8.GetBytes("# B\n")), File(a, null)], selected: 1));

        var session = new SessionStore(_directory).Load();
        Assert.Equal([b, a], session.Files.Select(f => f.Path));
        Assert.Equal(1, session.Selected);
        Assert.Equal("# B\n", Encoding.UTF8.GetString(store.ReadCopy(session.Files[0])!));
        Assert.Null(store.ReadCopy(session.Files[1]));
        Assert.All(session.Files, f => Assert.Null(store.ReadUnsaved(f)));
    }

    [Fact]
    public void Unsaved_text_its_line_endings_and_the_saved_hash_come_back()
    {
        var path = FullPath("notes", "a.md");
        var saved = Encoding.UTF8.GetBytes("# A\n");
        var store = new SessionStore(_directory);
        store.Save([new SessionEntry(path, saved)
        {
            Unsaved = "# A\r\nmore ✓\r\n",
            SavedHash = SHA256.HashData(saved),
            LineEnding = LineEndingKind.CRLF,
        }], selected: 0);

        var file = Assert.Single(store.Load().Files);
        Assert.Equal("# A\r\nmore ✓\r\n", store.ReadUnsaved(file));
        Assert.Equal(LineEndingKind.CRLF, file.LineEnding);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(saved)), file.SavedHash);
        Assert.Equal(saved, store.ReadCopy(file));
        Assert.Null(file.UntitledName);
    }

    [Fact]
    public void Untitled_tabs_come_back_with_their_names_and_text()
    {
        var store = new SessionStore(_directory);
        store.Save([new SessionEntry(null, null) { UntitledName = "Untitled 2", Unsaved = "draft" }], selected: 0);

        var file = Assert.Single(store.Load().Files);
        Assert.Null(file.Path);
        Assert.Equal("Untitled 2", file.UntitledName);
        Assert.Equal("draft", store.ReadUnsaved(file));
        Assert.Equal(LineEndingKind.LF, file.LineEnding);
    }

    [Fact]
    public void Saving_again_removes_what_is_no_longer_named()
    {
        var store = new SessionStore(_directory);
        store.Save([File(FullPath("a.md"), [1, 2, 3]) with { Unsaved = "old" }], selected: 0);
        store.Save([File(FullPath("b.md"), [4])], selected: 0);

        var copy = Assert.Single(Directory.GetFiles(CopiesDirectory));
        Assert.Equal([4], System.IO.File.ReadAllBytes(copy));
    }

    [Fact]
    public void Unchanged_contents_are_not_written_again()
    {
        var store = new SessionStore(_directory);
        var entry = File(FullPath("a.md"), [1, 2, 3]) with { Unsaved = "text" };
        store.Save([entry], selected: 0);
        var written = Directory.GetFiles(CopiesDirectory).ToDictionary(f => f, System.IO.File.GetLastWriteTimeUtc);
        foreach (var file in written.Keys) System.IO.File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        store.Save([entry], selected: 0);
        Assert.Equal(written.Keys.Order(), Directory.GetFiles(CopiesDirectory).Order());
        Assert.All(written.Keys, f => Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), System.IO.File.GetLastWriteTimeUtc(f)));
    }

    [Fact]
    public void Tabs_with_the_same_text_share_one_file_and_both_read_it()
    {
        var store = new SessionStore(_directory);
        store.Save([
            new SessionEntry(null, null) { UntitledName = "Untitled", Unsaved = "same" },
            new SessionEntry(null, null) { UntitledName = "Untitled 2", Unsaved = "same" },
        ], selected: 1);

        var files = store.Load().Files;
        Assert.Equal(["same", "same"], files.Select(store.ReadUnsaved));
        Assert.Single(Directory.GetFiles(CopiesDirectory));
    }

    [Fact]
    public void Clearing_forgets_the_files_and_deletes_every_copy()
    {
        var store = new SessionStore(_directory);
        store.Save([File(FullPath("a.md"), [1]), File(FullPath("b.md"), [2]) with { Unsaved = "x" }], selected: 0);

        store.Clear();
        Assert.Empty(store.Load().Files);
        Assert.False(Directory.Exists(CopiesDirectory));
        store.Clear(); // Nothing left to clear: no error.
    }

    [Fact]
    public void A_session_that_cannot_be_written_says_so()
    {
        // The session folder's place is taken by a file.
        Directory.CreateDirectory(_directory);
        System.IO.File.WriteAllText(CopiesDirectory, "in the way");
        Assert.False(new SessionStore(_directory).Save([File(FullPath("a.md"), [1])], selected: 0));
    }

    [Fact]
    public void Damaged_unsaved_text_reads_as_none()
    {
        var store = new SessionStore(_directory);
        store.Save([new SessionEntry(null, null) { UntitledName = "Untitled", Unsaved = "draft" }], selected: 0);
        var file = Assert.Single(store.Load().Files);
        System.IO.File.WriteAllBytes(Path.Combine(CopiesDirectory, file.Unsaved!), [0xFF, 0xFE, 0xC3]);
        Assert.Null(store.ReadUnsaved(file));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "files": null }""")]
    [InlineData("[]")]
    public void A_damaged_session_file_is_an_empty_session(string json)
    {
        Directory.CreateDirectory(_directory);
        System.IO.File.WriteAllText(Path.Combine(_directory, "session.json"), json);
        Assert.Empty(new SessionStore(_directory).Load().Files);
    }

    [Fact]
    public void A_session_from_before_hot_exit_still_loads()
    {
        Directory.CreateDirectory(CopiesDirectory);
        System.IO.File.WriteAllBytes(Path.Combine(CopiesDirectory, "0123abcd.copy"), [7]);
        var path = FullPath("a.md");
        System.IO.File.WriteAllText(Path.Combine(_directory, "session.json"),
            $$"""{ "selected": 0, "files": [ { "path": {{System.Text.Json.JsonSerializer.Serialize(path)}}, "copy": "0123abcd.copy" } ] }""");

        var store = new SessionStore(_directory);
        var file = Assert.Single(store.Load().Files);
        Assert.Equal(path, file.Path);
        Assert.Equal([7], store.ReadCopy(file));
        Assert.Null(file.Unsaved);
        Assert.Null(file.SavedHash);
    }

    [Fact]
    public void Blank_or_relative_paths_an_out_of_range_selection_and_names_that_leave_the_folder_are_ignored()
    {
        var a = FullPath("a.md");
        var b = FullPath("b.md");
        var c = FullPath("c.md");
        string Json(string s) => System.Text.Json.JsonSerializer.Serialize(s);
        Directory.CreateDirectory(_directory);
        System.IO.File.WriteAllText(Path.Combine(_directory, "session.json"), $$"""
            { "selected": 9, "files": [
                { "path": "" },
                null,
                { "path": "notes.md" },
                { "path": {{Json(a)}}, "copy": "../settings.json" },
                { "path": {{Json(b)}}, "copy": "..\\settings.json", "unsaved": "C:\\Windows\\win.ini" },
                { "path": {{Json(c)}}, "unsaved": "x.unsaved:stream", "savedHash": "not a hash" },
                { "untitledName": "Untitled" },
                { "untitledName": "  ", "unsaved": "a.unsaved" }
            ] }
            """);

        var session = new SessionStore(_directory).Load();
        Assert.Equal([a, b, c], session.Files.Select(f => f.Path));
        Assert.All(session.Files, f => Assert.Null(f.Copy));
        Assert.All(session.Files, f => Assert.Null(f.Unsaved));
        Assert.All(session.Files, f => Assert.Null(f.SavedHash));
        Assert.Equal(-1, session.Selected);
    }
}
