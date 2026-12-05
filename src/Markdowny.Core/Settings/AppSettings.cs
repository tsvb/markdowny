using System.Text.Json;
using System.Text.Json.Serialization;

namespace Markdowny.Core.Settings;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>User preferences, stored as JSON in %LOCALAPPDATA%\markdowny\settings.json.</summary>
public sealed class AppSettings
{
    public const int MaxRecentFiles = 10;

    public AppTheme Theme { get; set; } = AppTheme.System;
    public string FontFamily { get; set; } = "Cascadia Mono";
    public double FontSize { get; set; } = 15;
    public bool WordWrap { get; set; } = true;
    public bool ShowLineNumbers { get; set; }
    public bool ShowWhitespace { get; set; }
    public bool HighlightCurrentLine { get; set; } = true;
    public bool ReadableLineWidth { get; set; } = true;
    public bool TypewriterMode { get; set; }
    public bool ShowOutline { get; set; }
    public bool ShowPreview { get; set; }
    public bool ShowStatusBar { get; set; } = true;
    public bool AutoSave { get; set; }
    /// <summary>Whether the preview loads https images from the web (a document's author can see when it is opened).</summary>
    public bool LoadRemoteImages { get; set; } = true;
    public bool UseSpacesForTabs { get; set; } = true;
    public int TabSize { get; set; } = 4;
    public List<string> RecentFiles { get; set; } = [];
    public int WindowWidth { get; set; } = 1100;
    public int WindowHeight { get; set; } = 760;

    public void AddRecentFile(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > MaxRecentFiles) RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
    }
}

/// <summary>Loads and saves <see cref="AppSettings"/>; a missing or corrupt file yields defaults.</summary>
public sealed class SettingsStore(string path)
{
    public string Path { get; } = path;

    public static string DefaultDirectory =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "markdowny");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(Path)) return new AppSettings();
            using var stream = File.OpenRead(Path);
            return JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings));
            File.Move(temp, Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience; failing to save them must not break editing.
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;
