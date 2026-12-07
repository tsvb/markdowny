using Markdowny.Core.Settings;

namespace Markdowny.Core.Tests;

public class SettingsNormalizeTests
{
    [Fact]
    public void Adding_the_file_already_at_the_top_of_recent_files_changes_nothing()
    {
        var settings = new AppSettings();
        Assert.True(settings.AddRecentFile(@"C:\a.md"));
        Assert.True(settings.AddRecentFile(@"C:\b.md"));
        Assert.False(settings.AddRecentFile(@"C:\b.md"));
        Assert.True(settings.AddRecentFile(@"c:\B.md")); // A new spelling is recorded.
        Assert.True(settings.AddRecentFile(@"C:\a.md"));
        Assert.Equal([@"C:\a.md", @"c:\B.md"], settings.RecentFiles);
    }

    private static AppSettings LoadJson(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"markdowny-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, json);
            return new SettingsStore(path).Load();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Settings_saved_before_reopening_files_existed_reopen_files()
    {
        Assert.True(LoadJson("""{ "autoSave": true }""").ReopenFiles);
        Assert.False(LoadJson("""{ "reopenFiles": false }""").ReopenFiles);
    }

    [Fact]
    public void Null_values_become_defaults()
    {
        var settings = LoadJson("""{ "fontFamily": null, "recentFiles": null }""");
        Assert.Equal(new AppSettings().FontFamily, settings.FontFamily);
        Assert.NotNull(settings.RecentFiles);
        settings.AddRecentFile(@"C:\a.md");
    }

    [Fact]
    public void Out_of_range_numbers_are_clamped()
    {
        var settings = LoadJson("""{ "fontSize": 4000, "tabSize": -3, "windowWidth": 1, "windowHeight": 900000 }""");
        Assert.Equal(AppSettings.MaxFontSize, settings.FontSize);
        Assert.Equal(AppSettings.MinTabSize, settings.TabSize);
        Assert.Equal(AppSettings.MinWindowWidth, settings.WindowWidth);
        Assert.Equal(AppSettings.MaxWindowSize, settings.WindowHeight);
    }

    [Fact]
    public void Unknown_theme_number_becomes_system()
    {
        Assert.Equal(AppTheme.System, LoadJson("""{ "theme": 7 }""").Theme);
    }

    [Fact]
    public void Recent_files_drop_blanks_and_extras()
    {
        var files = string.Join(", ", Enumerable.Range(0, 15).Select(i => $"\"C:\\\\f{i}.md\""));
        var settings = LoadJson($$"""{ "recentFiles": [null, "", {{files}}] }""");
        Assert.Equal(AppSettings.MaxRecentFiles, settings.RecentFiles.Count);
        Assert.All(settings.RecentFiles, f => Assert.False(string.IsNullOrWhiteSpace(f)));
    }

    [Fact]
    public void Valid_values_are_kept()
    {
        var settings = LoadJson("""{ "fontSize": 18, "tabSize": 2, "fontFamily": "Consolas" }""");
        Assert.Equal(18, settings.FontSize);
        Assert.Equal(2, settings.TabSize);
        Assert.Equal("Consolas", settings.FontFamily);
    }
}
