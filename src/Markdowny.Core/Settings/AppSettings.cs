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
    public const double MinFontSize = 8;
    public const double MaxFontSize = 48;
    public const int MinTabSize = 1;
    public const int MaxTabSize = 8;
    public const int MinWindowWidth = 480;
    public const int MinWindowHeight = 360;
    public const int MaxWindowSize = 16384;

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
    /// <summary>Whether the files open when markdowny closes open again at the next start (see <see cref="SessionStore"/>).</summary>
    public bool ReopenFiles { get; set; } = true;
    /// <summary>Whether the preview loads https images from the web (a document's author can see when it is opened).</summary>
    public bool LoadRemoteImages { get; set; } = true;
    public bool UseSpacesForTabs { get; set; } = true;
    public int TabSize { get; set; } = 4;
    public List<string> RecentFiles { get; set; } = [];
    public int WindowWidth { get; set; } = 1100;
    public int WindowHeight { get; set; } = 760;

    /// <summary>
    /// Replaces values a hand-edited or damaged settings file could hold, such as a null font or list,
    /// an unknown theme, or sizes out of range, with defaults or the nearest allowed value.
    /// </summary>
    public void Normalize()
    {
        var defaults = new AppSettings();
        if (!Enum.IsDefined(Theme)) Theme = defaults.Theme;
        if (string.IsNullOrWhiteSpace(FontFamily)) FontFamily = defaults.FontFamily;
        FontSize = double.IsFinite(FontSize) ? Math.Clamp(FontSize, MinFontSize, MaxFontSize) : defaults.FontSize;
        TabSize = Math.Clamp(TabSize, MinTabSize, MaxTabSize);
        WindowWidth = Math.Clamp(WindowWidth, MinWindowWidth, MaxWindowSize);
        WindowHeight = Math.Clamp(WindowHeight, MinWindowHeight, MaxWindowSize);
        RecentFiles = (RecentFiles ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Take(MaxRecentFiles).ToList();
    }

    /// <summary>
    /// Moves <paramref name="path"/> to the top of the recent files. Returns false if it was already
    /// there with the same spelling, so callers can skip saving the settings and rebuilding the menu
    /// (every save of the current file, auto-saves included, comes here).
    /// </summary>
    public bool AddRecentFile(string path)
    {
        if (RecentFiles.Count > 0 && string.Equals(RecentFiles[0], path, StringComparison.Ordinal)) return false;
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > MaxRecentFiles) RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        return true;
    }
}

/// <summary>
/// Loads and saves <see cref="AppSettings"/>. A missing or corrupt file yields defaults, and values out
/// of range are corrected (<see cref="AppSettings.Normalize"/>).
/// </summary>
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
            var settings = JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings();
            settings.Normalize();
            return settings;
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
