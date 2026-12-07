using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TextControlBoxNS;
using Windows.UI;

namespace Markdowny.Editor;

/// <summary>
/// The editor's own colors (text, selection, caret, current line). Its background is transparent,
/// so the editor shows the document surface it sits on, the same one the preview uses.
/// </summary>
internal static class EditorPalette
{
    private static readonly TextControlBoxDesign Light = new(
        background: new SolidColorBrush(Colors.Transparent),
        textColor: Hex(0x1F2130),
        selectionColor: Hex(0x5157E0, 0x47),
        cursorColor: Hex(0x1F2130),
        lineHighlighterColor: Hex(0x26267A, 0x0B),
        lineNumberColor: Hex(0x8A8DA8),
        lineNumberBackground: Colors.Transparent,
        searchHighlightColor: Hex(0xF2B33D, 0x66),
        invisibleCharacterColor: Hex(0xB4B6CC));

    private static readonly TextControlBoxDesign Dark = new(
        background: new SolidColorBrush(Colors.Transparent),
        textColor: Hex(0xE4E4EE),
        selectionColor: Hex(0x8F94F5, 0x55),
        cursorColor: Hex(0xE4E4EE),
        lineHighlighterColor: Hex(0xFFFFFF, 0x0A),
        lineNumberColor: Hex(0x6E7190),
        lineNumberBackground: Colors.Transparent,
        searchHighlightColor: Hex(0xF2B33D, 0x4D),
        invisibleCharacterColor: Hex(0x55586E));

    /// <summary>
    /// Colors <paramref name="editor"/> for <paramref name="theme"/>. In high contrast the editor keeps
    /// its own design, which follows the system's colors.
    /// </summary>
    public static void Apply(TextControlBox editor, ElementTheme theme, bool highContrast) =>
        editor.Design = highContrast ? null : theme == ElementTheme.Dark ? Dark : Light;

    private static Color Hex(int rgb, byte alpha = 0xFF) =>
        Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
