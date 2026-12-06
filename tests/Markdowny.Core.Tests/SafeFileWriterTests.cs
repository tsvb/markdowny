using System.Text;
using Markdowny.Core.Documents;

namespace Markdowny.Core.Tests;

public sealed class SafeFileWriterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"markdowny-test-{Guid.NewGuid():N}");

    public SafeFileWriterTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string[] OtherFiles(string path) =>
        Directory.GetFiles(_folder).Where(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase)).ToArray();

    [Fact]
    public async Task Replaces_existing_file_and_leaves_no_temp_file()
    {
        var path = Path.Combine(_folder, "a.md");
        await File.WriteAllTextAsync(path, "old contents that are longer");
        await SafeFileWriter.WriteAsync(path, Encoding.UTF8.GetBytes("new"));
        Assert.Equal("new", await File.ReadAllTextAsync(path));
        Assert.Empty(OtherFiles(path));
    }

    [Fact]
    public async Task Creates_missing_file()
    {
        var path = Path.Combine(_folder, "new.md");
        await SafeFileWriter.WriteAsync(path, Encoding.UTF8.GetBytes("hello"));
        Assert.Equal("hello", await File.ReadAllTextAsync(path));
        Assert.Empty(OtherFiles(path));
    }

    [Fact]
    public async Task Keeps_file_attributes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_folder, "hidden.md");
        await File.WriteAllTextAsync(path, "old");
        File.SetAttributes(path, FileAttributes.Hidden);
        await SafeFileWriter.WriteAsync(path, Encoding.UTF8.GetBytes("new"));
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
        Assert.Equal("new", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Falls_back_to_writing_in_place_when_the_file_cannot_be_replaced()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_folder, "open.md");
        await File.WriteAllTextAsync(path, "old");
        // Another program has the file open without delete sharing: it can't be replaced, but it can be written.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            await SafeFileWriter.WriteAsync(path, Encoding.UTF8.GetBytes("new"));
        }
        Assert.Equal("new", await File.ReadAllTextAsync(path));
        Assert.Empty(OtherFiles(path));
    }

    [Fact]
    public async Task Failed_save_leaves_the_original_and_no_temp_file()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_folder, "locked.md");
        await File.WriteAllTextAsync(path, "old");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Assert.ThrowsAsync<IOException>(() => SafeFileWriter.WriteAsync(path, Encoding.UTF8.GetBytes("new")));
        }
        Assert.Equal("old", await File.ReadAllTextAsync(path));
        Assert.Empty(OtherFiles(path));
    }
}
