<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/brand/banner-dark.png">
  <img alt="markdowny: a fast, lightweight, editor-first Markdown app for Windows" src="docs/brand/banner-light.png">
</picture>

A fast, lightweight, editor-first Markdown app for Windows, inspired by
[MarkEdit](https://github.com/MarkEdit-app/MarkEdit) for macOS. Open source under the MIT License.

markdowny is a native Windows app built with WinUI 3 and the Windows App SDK. You edit
Markdown as text with syntax highlighting and keyboard-driven formatting; an outline and a
rendered preview are there when you want them.

> markdowny is an independent project and is not affiliated with MarkEdit.

![markdowny with the outline, editor, and preview in the light theme](docs/images/screenshot-light.png)

<details>
<summary>Dark theme</summary>

![markdowny in the dark theme](docs/images/screenshot-dark.png)

</details>

## Features

- **Markdown editing**: highlighting that dims Markdown syntax and understands code blocks, tables,
  and front matter; formatting shortcuts, smart lists (Enter continues
  a list or quote, Tab and Shift+Tab indent items), wrap a selection in `*`, `_`, `` ` `` or brackets.
- **Tabs**, recent files, drag and drop, and opening files from the command line. One window:
  files opened while markdowny runs, from File Explorer or the command line, open as tabs in it.
- **Keeps your files as they were**: encoding, byte order mark, and line endings (LF or CRLF)
  are detected on open and written back unchanged. New files are UTF-8 with LF endings; switch
  endings from the status bar. A file that mixes line endings is marked "mixed" there and is saved
  with its most common one.
- **Find and replace** with match case, whole word, and regular expressions, showing which match
  you're on and how many there are ("3 of 12"). With regular expressions, `^` and `$` match at each
  line, `\n` matches a line break, and a replacement can use groups (`$1`, `${name}`) and `\n`. Every
  match is highlighted in plain-text searches; with regular expressions, the selected one is.
- **Line commands**: move lines up and down, duplicate, delete, and sort them (Edit > Sort lines).
  They act on the caret's line or every line the selection touches.
- **Outline** of the document's headings; click a heading to jump to it.
- **Preview** (optional) rendered with GitHub-flavored Markdown: tables, task lists, footnotes,
  front matter. Local images load from the document's folder; web images can be turned off in
  Settings. Scripts in documents are blocked, and a document can't make the app open a browser or
  reach another computer's shared folders by itself; links open in your browser when clicked.
  **Export as HTML**: scripts and frames in the document stay blocked in the exported page, and
  a document can't make it redirect, load other stylesheets, or load images from another computer's
  shared folders with Markdown image syntax.
  **Copy as HTML** (Edit menu) copies the selection, or the whole document, rendered the same way:
  it pastes as formatted text into mail, word processors and web editors, and as HTML source where
  only plain text goes. A selection's reference links (`[text][label]`) keep working.
  The preview and exported page say what language the document is in, so screen readers read it
  with the right voice: the language Windows displays, or the one a document names in its front
  matter (`lang: fr`).
- **View options**: light, dark, or follow Windows; Mica window; font and size; word wrap; line
  numbers; visible whitespace; readable line width; typewriter mode; zoom.
- **Status bar**: line and column, words, characters, reading time, line endings, encoding.
- **Picks up where you left off**: the tabs open when markdowny closes open again at the next start,
  with their unsaved changes and Untitled tabs, so closing never asks you to save. The same comes back
  after a crash or a power cut (the tabs are saved a few seconds after each change). A file changed by
  another program meanwhile comes back with your changes and an offer to load the new version. Turn
  off "Reopen files from last time" in Settings to be asked about unsaved changes instead.
- **Auto-save** (optional) and reload when a file changes on disk.

## Install

Download the zip for your PC (x64 or ARM64) from the
[Releases](../../releases) page, extract it anywhere, and run `Markdowny.exe`.
Nothing else needs to be installed: the app carries its own .NET and Windows App SDK runtime.

Once markdowny is in the Windows Package Manager, it can also be installed and kept up to date from
a terminal:

```powershell
winget install tsvb.markdowny
```

winget adds the app's folder to your PATH, so `markdowny` (or `markdowny notes.md`) starts it.
Upgrading or uninstalling leaves your settings and open tabs alone.

Requirements: Windows 10 version 2004 (build 19041) or later, or Windows 11. The preview uses the
Microsoft Edge WebView2 Runtime, which is part of Windows 11 and installed on almost all
Windows 10 PCs; if it's missing, the editor still works and the preview shows a link to
[install it](https://go.microsoft.com/fwlink/p/?LinkId=2124703).

### Checking a download

Each release lists the SHA-256 checksum of every zip in `SHA256SUMS.txt`. To compare, in PowerShell:

```powershell
Get-FileHash .\markdowny-1.2.3-win-x64.zip
```

For releases after v0.1.0, GitHub also keeps its own signed record that each zip was built by this
repository's release workflow from the tagged commit, so a zip changed after the build won't match
it. With the [GitHub CLI](https://cli.github.com/):

```powershell
gh attestation verify .\markdowny-1.2.3-win-x64.zip --repo tsvb/markdowny
```

Releases signed with a code-signing certificate show the publisher's name when Windows asks before
running `Markdowny.exe` (Properties > Digital Signatures lists it). Windows SmartScreen may still say
it "prevented an unrecognized app from starting" for a new release that few people have downloaded
yet; **More info > Run anyway** starts it. Releases from before signing was set up show "Unknown
publisher" instead.

## Keyboard shortcuts

| Action | Shortcut |
| --- | --- |
| New, open, save, save as | Ctrl+N, Ctrl+O, Ctrl+S, Ctrl+Shift+S |
| Close tab, next/previous tab | Ctrl+W, Ctrl+Tab, Ctrl+Shift+Tab |
| Bold, italic, strikethrough, inline code | Ctrl+B, Ctrl+I, Ctrl+Shift+X, Ctrl+E |
| Link, image | Ctrl+K, Ctrl+Shift+K |
| Heading 1 to 6 (again to remove) | Ctrl+1 to Ctrl+6 |
| Bulleted, numbered, task list, quote | Ctrl+Shift+8, Ctrl+Shift+7, Ctrl+Shift+9, Ctrl+Shift+Q |
| Code block | Ctrl+Shift+C |
| Find, replace, next, previous | Ctrl+F, Ctrl+H, F3, Shift+F3 |
| Go to line | Ctrl+G |
| Move line up/down, duplicate, delete | Alt+Up, Alt+Down, Ctrl+D, Ctrl+Shift+L |
| Outline, preview, word wrap | Ctrl+Shift+O, Ctrl+Shift+P, Alt+Z |
| Zoom in, out, reset | Ctrl+=, Ctrl+-, Ctrl+0 |
| Settings | Ctrl+, |
| Open the link under the pointer | Ctrl+click |
| Next/previous pane (outline, editor, preview) | F6, Shift+F6 |
| Menus | F10, or Alt and the underlined letter |

## Accessibility

- **Contrast.** Every syntax color, line numbers, and whitespace marks read at 4.5:1 or more on the editor's light and dark surfaces. A test checks each one.
- **High contrast.** In a Windows high-contrast theme the editor draws all text in the system's text color and keeps bold and italic.
- **Text size.** Windows' "Text size" setting (Settings > Accessibility > Text size) enlarges the editor's text, on top of the app's own zoom.
- **Keyboard.** F6 and Shift+F6 move between the outline, the editor, and the preview (Tab indents in the editor). F10 or Alt opens the menus, and every menu item has an access key.
- **Screen readers.** The outline names each heading and its level, find results are announced, and tabs with unsaved changes say so.

**Known limitation:** the editor control draws its own text and doesn't yet expose it to screen readers through UI Automation's text pattern. As a stopgap, markdowny announces the line when you enter the editor, and the word, character, line, or selection the caret moves onto. Reading by sentence or paragraph, and review cursors, don't work in the editor yet. The preview pane is a regular web page and reads normally.

## Build from source

The only prerequisite is the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.
Visual Studio is optional; the Windows App SDK and Windows SDK build tools come from NuGet.

```powershell
git clone https://github.com/tsvb/markdowny.git
cd markdowny
dotnet build
dotnet test
dotnet run --project src/Markdowny -- samples/showcase.md
```

Publish a self-contained build (a folder you can zip and copy anywhere):

```powershell
dotnet publish src/Markdowny -c Release -p:Platform=x64     # or -p:Platform=ARM64
```

Check a build end to end. This starts the app, opens and saves files, runs editing commands,
and renders the preview, then exits with 0 when every check passes:

```powershell
.\Markdowny.exe --self-test "$env:TEMP\markdowny-self-test.log"
```

Add `--screenshots <folder>` to also save pictures of the open-file prompt, the settings
dialog, and the message a failing preview shows, which need a person to look at them. The
self-test uses its own temporary settings and error log, and its own WebView2 profile
(`%LOCALAPPDATA%\markdowny\WebView2-selftest`): it ends preview processes on purpose, and must
not end those of a markdowny you have open.

## Project layout

| Path | Contents |
| --- | --- |
| `src/Markdowny.Core` | UI-free logic: formatting commands, list continuation, find and replace, file encoding and line endings, changed-on-disk rules, Markdown rendering (Markdig; after an edit, only the blocks around it are parsed again), outline, statistics, link handling, preview scripts, the single-instance message format, settings. |
| `src/Markdowny` | The WinUI 3 app: window, tabs, menus, editor host ([TextControlBox](https://github.com/FrozenAssassine/TextControlBox-WinUI)), preview (WebView2), self-test. |
| `tests/Markdowny.Core.Tests` | xUnit tests for the core library. |
| `samples/` | Documents for trying features. |
| `tools/brand` | The icon and graphics, drawn in code (see [CONTRIBUTING.md](CONTRIBUTING.md)); its output is in `docs/brand`. |

Settings, the WebView2 profile, and crash logs are stored in `%LOCALAPPDATA%\markdowny`.

## Ideas for later

- Variable heading sizes in the editor, as MarkEdit does
- Editor color themes (GitHub, Solarized, Dracula)
- Scripts and plugins, spell check, PDF export
- File associations and an installer or Microsoft Store package

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE)
