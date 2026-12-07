using Markdowny.Core.Settings;
using Microsoft.UI.Xaml.Controls;

namespace Markdowny.Views;

/// <summary>Edits the settings that are not toggled from the View menu.</summary>
public sealed partial class SettingsDialog : ContentDialog
{
    private static readonly string[] SuggestedFonts =
    [
        "Cascadia Mono", "Cascadia Code", "Consolas", "Segoe UI Variable Text", "Segoe UI", "Georgia", "Courier New",
    ];

    public SettingsDialog(AppSettings settings)
    {
        InitializeComponent();

        ThemeBox.SelectedIndex = (int)settings.Theme;
        foreach (var font in SuggestedFonts) FontBox.Items.Add(font);
        if (!SuggestedFonts.Contains(settings.FontFamily)) FontBox.Items.Add(settings.FontFamily);
        FontBox.SelectedItem = settings.FontFamily;
        FontSizeBox.Value = settings.FontSize;
        TabSizeBox.Value = settings.TabSize;
        SpacesSwitch.IsOn = settings.UseSpacesForTabs;
        HighlightLineSwitch.IsOn = settings.HighlightCurrentLine;
        AutoSaveSwitch.IsOn = settings.AutoSave;
        ReopenFilesSwitch.IsOn = settings.ReopenFiles;
        RemoteImagesSwitch.IsOn = settings.LoadRemoteImages;
    }

    public void ApplyTo(AppSettings settings)
    {
        settings.Theme = ThemeBox.SelectedIndex switch
        {
            1 => AppTheme.Light,
            2 => AppTheme.Dark,
            _ => AppTheme.System,
        };
        var font = (FontBox.SelectedItem as string ?? FontBox.Text)?.Trim();
        if (!string.IsNullOrEmpty(font)) settings.FontFamily = font;
        if (!double.IsNaN(FontSizeBox.Value)) settings.FontSize = Math.Clamp(FontSizeBox.Value, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        if (!double.IsNaN(TabSizeBox.Value)) settings.TabSize = (int)Math.Clamp(TabSizeBox.Value, AppSettings.MinTabSize, AppSettings.MaxTabSize);
        settings.UseSpacesForTabs = SpacesSwitch.IsOn;
        settings.HighlightCurrentLine = HighlightLineSwitch.IsOn;
        settings.AutoSave = AutoSaveSwitch.IsOn;
        settings.ReopenFiles = ReopenFilesSwitch.IsOn;
        settings.LoadRemoteImages = RemoteImagesSwitch.IsOn;
    }
}
