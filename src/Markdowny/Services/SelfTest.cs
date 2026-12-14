using System.Text;
using Markdowny.Core.Editing;
using Markdowny.Core.Preview;
using Markdowny.Editor;
using Markdowny.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TextControlBoxNS;

namespace Markdowny.Services;

/// <summary>
/// End-to-end checks against the real window and controls, run with
/// <c>markdowny.exe --self-test [log]</c>. Used by CI and for verifying release builds.
/// </summary>
public static class SelfTest
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    public static async Task<int> RunAsync(MainWindow window, string logPath, string? screenshots = null)
    {
        var log = new StringBuilder();
        var failures = 0;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
        void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failures++;
            log.Append(ok ? "PASS " : "FAIL ").Append(name);
            if (detail.Length > 0) log.Append(" :: ").Append(detail);
            log.AppendLine();
            // Saved as it goes, so a run that hangs or crashes shows how far it got.
            WriteLog(log, logPath);
        }
        // Checks that need what an earlier part made, when that part failed (and was counted then).
        void Skip(string name, string why)
        {
            log.Append("SKIP ").Append(name).Append(" :: ").AppendLine(why);
            WriteLog(log, logPath);
        }

        var folder = Path.Combine(Path.GetTempPath(), $"markdowny-selftest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        // Shared by the parts below: the first file opened, and the document the preview is checked with.
        var crlfPath = Path.Combine(folder, "crlf.md");
        var markdownPath = Path.Combine(folder, "preview.md");
        DocumentView? doc = null, previewDoc = null;

        // Each part runs on its own: an exception fails that part, and the run goes on with the next
        // one once what the failed part left open is closed (see RecoverAsync).
        var parts = new List<(string Name, Func<Task> Run)>
        {
            ("files open and save byte for byte", async () =>
            {
                // The window's content is loaded before anything is opened in it.
                await WaitUntil(() => window.Content is FrameworkElement { IsLoaded: true, XamlRoot: not null }, TimeSpan.FromSeconds(10));

                // 1. Files round-trip byte for byte (BOM + CRLF, and LF without a final newline).
                var crlfBytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("# Tïtle\r\n\r\n- item\r\nlast line\r\n")).ToArray();
                await File.WriteAllBytesAsync(crlfPath, crlfBytes);
                doc = await window.OpenFileAsync(crlfPath);
                Check("open file", doc is not null);
                if (doc is null) return;
                Check("detects BOM and CRLF", doc.Format.HasBom && doc.LineEnding == Core.Documents.LineEndingKind.CRLF, $"{doc.Format.EncodingName} {doc.LineEnding}");
                Check("not dirty after open", !doc.IsDirty);
                await window.SaveAsync(doc);
                var saved = await File.ReadAllBytesAsync(crlfPath);
                Check("BOM+CRLF file saves unchanged", saved.SequenceEqual(crlfBytes), Convert.ToHexString(saved));

                var lfPath = Path.Combine(folder, "lf.md");
                var lfBytes = Encoding.UTF8.GetBytes("line one\nline two");
                await File.WriteAllBytesAsync(lfPath, lfBytes);
                var lfDoc = await window.OpenFileAsync(lfPath);
                await window.SaveAsync(lfDoc!);
                var lfSaved = await File.ReadAllBytesAsync(lfPath);
                Check("LF file without final newline saves unchanged", lfSaved.SequenceEqual(lfBytes), Encoding.UTF8.GetString(lfSaved).Replace("\n", "\\n"));

                var mixedPath = Path.Combine(folder, "mixed.md");
                await File.WriteAllBytesAsync(mixedPath, Encoding.UTF8.GetBytes("one\r\ntwo\nthree\r\n"));
                var mixedDoc = await window.OpenFileAsync(mixedPath);
                Check("mixed line endings detected (most common wins)", mixedDoc!.Format.HadMixedLineEndings && mixedDoc.LineEnding == Core.Documents.LineEndingKind.CRLF, $"{mixedDoc.LineEnding}");
                // The editor keeps one line ending, so saving converts the file; the status bar says so.
                await window.SaveAsync(mixedDoc);
                var mixedSaved = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(mixedPath));
                Check("mixed line endings save as the most common one", mixedSaved == "one\r\ntwo\r\nthree\r\n", Escape(mixedSaved));
                Check("saving clears the mixed line endings flag", !mixedDoc.Format.HadMixedLineEndings);
                await window.CloseDocumentAsync(mixedDoc);

                // After opening, analysis compares the editor's text with the file's text: a file nobody
                // edited must stay clean, whatever its line endings or unusual separators.
                foreach (var (name, content) in new[]
                {
                    ("clean-crlf.md", "# A\r\n\r\nb\r\n"),
                    ("clean-cr.md", "# A\r\rb\r"),
                    ("clean-lf-no-final.md", "# A\n\nb"),
                    ("clean-separators.md", "a\fb\u2028c\u0085d\u2029e\u000Bf\n\tg\n"),
                })
                {
                    var cleanPath = Path.Combine(folder, name);
                    await File.WriteAllTextAsync(cleanPath, content, new UTF8Encoding(false));
                    var cleanDoc = (await window.OpenFileAsync(cleanPath))!;
                    var openedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    var analyzed = await WaitUntil(() => cleanDoc.AnalysisWorkerDoneAt > openedAt, TimeSpan.FromSeconds(5));
                    Check($"not dirty after open and analysis: {name}", analyzed && !cleanDoc.IsDirty, $"analyzed={analyzed} dirty={cleanDoc.IsDirty}");
                    await window.CloseDocumentAsync(cleanDoc);
                }
            }),
            ("editing commands", async () =>
            {
                // 2. Editing commands through the adapter.
                var view = window.NewDocument();
                await WaitUntil(() => view.IsLoaded && view.TextEditor.ActualHeight > 0, TimeSpan.FromSeconds(5));
                var editor = view.TextEditor;
                // TabView's default style aligns it to the top, which once let it shrink to one line.
                Check("editor fills the tab area", view.ActualHeight > 200 && editor.ActualHeight > 200, $"{view.ActualHeight:0} / {editor.ActualHeight:0}");
                var pairs = string.Join(" ", (editor.SyntaxHighlighting?.AutoPairingPair ?? []).Select(p => $"{p.Value}{p.Pair}"));
                Check("selection wrapping pairs configured", pairs.Contains("**") && pairs.Contains("[]"), pairs);
                Check("new document uses LF", view.LineEnding == Core.Documents.LineEndingKind.LF);
                Check("first untitled tab is named Untitled", view.DisplayName == "Untitled", view.DisplayName);

                editor.LoadText("hello world\nsecond");
                editor.LineEnding = LineEnding.LF;
                editor.SetSelection(0, 5);
                view.Run(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Bold));
                Check("bold wraps selection", editor.GetText() == "**hello** world\nsecond", Escape(editor.GetText()));
                Check("bold keeps text selected", editor.SelectedText == "hello", editor.SelectedText);

                editor.LoadText("- one");
                editor.LineEnding = LineEnding.LF;
                editor.SetCursorPosition(0, 5);
                view.Run(ListContinuation.OnEnter);
                Check("enter continues list", editor.GetText() == "- one\n- ", Escape(editor.GetText()));
                Check("caret after new marker", editor.CursorPosition.LineNumber == 1 && editor.CursorPosition.CharacterPosition == 2,
                    $"{editor.CursorPosition.LineNumber}:{editor.CursorPosition.CharacterPosition}");
                editor.Undo();
                Check("list continuation undoes in one step", editor.GetText() == "- one", Escape(editor.GetText()));

                editor.LoadText("a\r\nb\r\nc");
                editor.LineEnding = LineEnding.CRLF;
                EditorAdapter.Select(editor, new TextPos(1, 0), new TextPos(2, 1));
                view.Run(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.BulletList));
                Check("bullet list on CRLF lines", editor.GetText() == "a\r\n- b\r\n- c", Escape(editor.GetText()));
                Check("selection maps CRLF indexes", editor.SelectedText.Replace("\r", "") == "- b\n- c", Escape(editor.SelectedText));

                // Line commands through the editor, on CRLF lines.
                editor.LoadText("one\r\ntwo\r\nthree");
                editor.LineEnding = LineEnding.CRLF;
                editor.SetCursorPosition(1, 1);
                view.Run(s => LineCommands.Move(s, up: true));
                Check("move line up", editor.GetText() == "two\r\none\r\nthree" && view.Caret == new TextPos(0, 1), $"{Escape(editor.GetText())} caret {view.Caret}");
                editor.Undo();
                Check("moving a line undoes in one step", editor.GetText() == "one\r\ntwo\r\nthree", Escape(editor.GetText()));
                editor.SetCursorPosition(2, 0);
                view.Run(LineCommands.Duplicate);
                Check("duplicate the last line", editor.GetText() == "one\r\ntwo\r\nthree\r\nthree" && view.Caret == new TextPos(3, 0), $"{Escape(editor.GetText())} caret {view.Caret}");
                view.Run(LineCommands.Delete);
                Check("delete the last line", editor.GetText() == "one\r\ntwo\r\nthree" && view.Caret.Line == 2, $"{Escape(editor.GetText())} caret {view.Caret}");
                EditorAdapter.Select(editor, new TextPos(0, 0), new TextPos(2, 5));
                view.Run(s => LineCommands.Sort(s));
                Check("sort lines", editor.GetText() == "one\r\nthree\r\ntwo", Escape(editor.GetText()));

                editor.LoadText("Title");
                editor.SetCursorPosition(0, 2);
                view.Run(s => MarkdownFormatter.SetHeading(s, 2));
                Check("heading", editor.GetText() == "## Title", editor.GetText());

                editor.SetCursorPosition(0, 4);
                await WaitUntil(() => view.Caret == new TextPos(0, 4), TimeSpan.FromSeconds(2));
                Check("caret position reported 0-based", view.Caret == new TextPos(0, 4), view.Caret.ToString());

                // Accessibility: the editor's hidden input box is what a screen reader reads, so it is
                // named, and caret moves are announced while it has the focus.
                Check("editor input box is named for screen readers",
                    view.InputBox is { } inputBox && AutomationProperties.GetName(inputBox) == $"{view.DisplayName}, Markdown editor",
                    view.InputBox is null ? "no input box" : AutomationProperties.GetName(view.InputBox));
                view.FocusEditor();
                if (await WaitUntil(() => view.InputBox?.FocusState is not (null or FocusState.Unfocused), TimeSpan.FromSeconds(3)))
                {
                    editor.SetCursorPosition(0, 0);
                    view.AnnounceSelection();
                    editor.SetCursorPosition(0, 4);
                    view.AnnounceSelection();
                    Check("moving the caret announces the word", view.LastAnnouncement?.Contains("Title") == true, view.LastAnnouncement ?? "nothing");
                    editor.SetSelection(3, 5);
                    view.AnnounceSelection();
                    Check("selecting announces the selection", view.LastAnnouncement == "Title, selected", view.LastAnnouncement ?? "nothing");
                }
                else
                {
                    Check("editor takes the focus for announcements", false, view.InputBox?.FocusState.ToString() ?? "no input box");
                }
                var unkeyed = new List<string>();
                foreach (var top in window.Menu.Items)
                {
                    if (string.IsNullOrEmpty(top.AccessKey)) unkeyed.Add(top.Title);
                    foreach (var item in top.Items.OfType<MenuFlyoutItemBase>().Where(i => i is not MenuFlyoutSeparator))
                    {
                        if (string.IsNullOrEmpty(item.AccessKey)) unkeyed.Add($"{top.Title} > {(item as MenuFlyoutItem)?.Text ?? (item as MenuFlyoutSubItem)?.Text}");
                    }
                }
                Check("every menu item has an access key", unkeyed.Count == 0, string.Join(", ", unkeyed));

                // Find and replace through the find bar, on CRLF lines.
                editor.LoadText("# One\r\ntext  \r\n## Two\r\nlast");
                editor.LineEnding = LineEnding.CRLF;
                editor.SetCursorPosition(0, 0);
                view.ShowFind(replace: true);
                view.SetFind("two");
                Check("find plain text, any case", editor.SelectedText == "Two" && view.FindStatusText == "1 of 1", $"'{editor.SelectedText}' {view.FindStatusText}");
                view.SetFind("two", matchCase: true);
                Check("find with match case", view.FindStatusText == "No results", view.FindStatusText);
                // Placing the caret doesn't clear the selection: the search would start from "Two".
                editor.ClearSelection();
                editor.SetCursorPosition(0, 0);
                view.SetFind("^#+ ", regex: true);
                Check("regex finds the first heading marker", editor.SelectedText == "# " && view.FindStatusText == "1 of 2", $"'{Escape(editor.SelectedText)}' {view.FindStatusText}");
                view.FindNext();
                Check("find next goes to the second", editor.SelectedText == "## " && view.Caret.Line == 2 && view.FindStatusText == "2 of 2", $"'{Escape(editor.SelectedText)}' line {view.Caret.Line} {view.FindStatusText}");
                view.FindNext();
                Check("find next goes round to the top", editor.SelectedText == "# " && view.FindStatusText == "1 of 2, from the top", $"'{Escape(editor.SelectedText)}' {view.FindStatusText}");
                view.FindNext(backwards: true);
                Check("find previous goes round to the end", editor.SelectedText == "## " && view.FindStatusText == "2 of 2, from the end", $"'{Escape(editor.SelectedText)}' {view.FindStatusText}");
                view.SetFind("(", regex: true);
                Check("an invalid pattern says why", view.FindStatusText.StartsWith("Not a valid pattern", StringComparison.Ordinal), view.FindStatusText);
                view.SetFind(" +$", regex: true);
                view.ReplaceAll();
                Check("replace all with a regex", editor.GetText() == "# One\r\ntext\r\n## Two\r\nlast" && view.FindStatusText == "Replaced 1 match", $"{Escape(editor.GetText())} {view.FindStatusText}");
                editor.Undo();
                Check("replace all undoes in one step", editor.GetText() == "# One\r\ntext  \r\n## Two\r\nlast", Escape(editor.GetText()));
                editor.ClearSelection();
                editor.SetCursorPosition(0, 0);
                view.SetFind(@"^(#+) (\w+)", regex: true, replacement: "$2 $1");
                view.ReplaceNext();
                Check("replace with groups selects the next match", editor.GetText() == "One #\r\ntext  \r\n## Two\r\nlast" && editor.SelectedText == "## Two" && view.FindStatusText == "1 of 1",
                    $"{Escape(editor.GetText())} '{Escape(editor.SelectedText)}' {view.FindStatusText}");
                view.SetFind(@"\n", regex: true, replacement: " ");
                view.ReplaceAll();
                Check("replace all joins lines", editor.GetText() == "One # text   ## Two last" && view.FindStatusText == "Replaced 3 matches", $"{Escape(editor.GetText())} {view.FindStatusText}");
                view.SetFind(string.Empty);
            }),
            ("copy as HTML", async () =>
            {
                var view = window.NewDocument();
                await WaitUntil(() => view.IsLoaded, TimeSpan.FromSeconds(5));
                var editor = view.TextEditor;
                const string Line = "See [the site][site], *café* \U0001F642.";
                editor.LoadText($"# Title\n\n{Line}\n\n[site]: https://example.com\n");
                editor.LineEnding = LineEnding.LF;
                const string Paragraph = "<p>See <a href=\"https://example.com\">the site</a>, <em>café</em> \U0001F642.</p>\n";
                await window.CopyAsHtmlAsync();
                var (html, text) = await ReadClipboardHtmlAsync();
                var whole = "<h1 id=\"title\">Title</h1>\n" + Paragraph;
                Check("copy as HTML: the whole document, formatted and as source", SameHtml(html, whole) && text == whole, $"{Escape(html ?? "no HTML")} :: {Escape(text ?? "no text")}");
                // A selection keeps its reference link, defined elsewhere in the document.
                EditorAdapter.Select(editor, new TextPos(2, 0), new TextPos(2, Line.Length));
                await window.CopyAsHtmlAsync();
                (html, text) = await ReadClipboardHtmlAsync();
                Check("copy as HTML: only the selection, with its reference link", SameHtml(html, Paragraph) && text == Paragraph, $"{Escape(html ?? "no HTML")} :: {Escape(text ?? "no text")}");
                await window.CloseDocumentAsync(view);
            }),
            ("highlighting", async () =>
            {
                // Highlighting: scrolled into a long code block, its opening fence is out of view.
                // (A fresh tab: in the self-test, the tab used above isn't drawn, so it can't scroll.)
                var codeView = window.NewDocument();
                await WaitUntil(() => codeView.IsLoaded && codeView.TextEditor.ActualHeight > 0, TimeSpan.FromSeconds(5));
                var codeEditor = codeView.TextEditor;
                var code = Enumerable.Range(0, 200).Select(i => $"**not bold** {i}");
                codeEditor.LoadText(string.Join("\n", ["# Code", "```", .. code, "```", "after *it*"]));
                codeEditor.LineEnding = LineEnding.LF;
                foreach (var wrap in new[] { true, false })
                {
                    codeEditor.WordWrap = wrap;
                    // Scrolled again until it sticks: a scroll before the new wrapping is laid out is undone.
                    await WaitUntil(() =>
                    {
                        codeEditor.ScrollLineToCenter(150);
                        return codeEditor.GetLineFromPoint(new Windows.Foundation.Point(0, 0)) > 50;
                    }, TimeSpan.FromSeconds(5));
                    var (top, kind) = VisibleFirstLineKind(codeEditor);
                    Check($"highlighting: code block scrolled past its fence (wrap {wrap})", top > 50 && kind == Core.Markdown.MarkdownTokenKind.Code, $"top {top}, {kind}");
                }
                codeEditor.SetLineText(1, "not a fence");
                var (topAfter, kindAfter) = VisibleFirstLineKind(codeEditor);
                Check("highlighting: removing the fence updates lines below", kindAfter == Core.Markdown.MarkdownTokenKind.Syntax, $"top {topAfter}, {kindAfter}");
                await window.CloseDocumentAsync(codeView);
            }),
            ("outline and preview", async () =>
            {
                // 3. Outline and preview.
                await File.WriteAllBytesAsync(Path.Combine(folder, "pixel.png"), Convert.FromBase64String(OnePixelPng));
                await File.WriteAllTextAsync(markdownPath,
                    "# Preview test\n\n![pixel](pixel.png)\n\n<img src=\"missing.png\" onerror=\"document.title='script-ran'\">\n\n## Second\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n[other](other.md)\n");
                await File.WriteAllTextAsync(Path.Combine(folder, "other.md"), "# Other\n");
                previewDoc = (await window.OpenFileAsync(markdownPath))!;
                App.Settings.ShowOutline = true;
                App.Settings.ShowPreview = true;
                window.ApplySettingsToAll();

                var ready = await WaitUntil(() => previewDoc.Preview.IsReady, TimeSpan.FromSeconds(20));
                Check("preview initializes WebView2", ready);
                await WaitUntil(() => previewDoc.Outline.Count == 2 && previewDoc.OutlineRowNames.Count == 2, TimeSpan.FromSeconds(5));
                Check("outline lists headings", previewDoc.Outline.Count == 2, string.Join(" | ", previewDoc.Outline.Select(o => $"{o.Level}:{o.Title}@{o.Line}")));
                var rowNames = previewDoc.OutlineRowNames;
                Check("outline rows name their heading level", rowNames.SequenceEqual((string[])["Preview test, heading level 1", "Second, heading level 2"]), string.Join(" | ", rowNames));
                if (ready)
                {
                    var hasContent = await WaitUntilAsync(async () => await previewDoc.Preview.EvaluateAsync("document.querySelectorAll('#content h1, #content table').length") == "2", TimeSpan.FromSeconds(5));
                    Check("preview renders heading and table", hasContent);
                    // F6 goes round the panes that are shown: editor, preview, outline, editor.
                    previewDoc.FocusEditor();
                    await WaitUntil(() => previewDoc.FocusedPane == "editor", TimeSpan.FromSeconds(2));
                    var visited = new List<string?>();
                    for (var i = 0; i < 3; i++)
                    {
                        previewDoc.FocusNextPane(backwards: false);
                        var expected = i switch { 0 => "preview", 1 => "outline", _ => "editor" };
                        await WaitUntil(() => previewDoc.FocusedPane == expected, TimeSpan.FromSeconds(2));
                        visited.Add(previewDoc.FocusedPane);
                    }
                    Check("F6 cycles editor, preview, outline", visited.SequenceEqual((string?[])["preview", "outline", "editor"]), string.Join(" > ", visited.Select(v => v ?? "none")));
                    previewDoc.FocusNextPane(backwards: true);
                    await WaitUntil(() => previewDoc.FocusedPane == "outline", TimeSpan.FromSeconds(2));
                    Check("Shift+F6 goes back", previewDoc.FocusedPane == "outline", previewDoc.FocusedPane ?? "none");

                    // Shortcuts while the preview has the focus: a real key press, through Windows' input
                    // queue, reaches the WebView2's browser process first. Ctrl+Tab runs once, not twice.
                    var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                    var foregroundBefore = NativeKeys.GetForegroundWindow();
                    window.Activate();
                    NativeKeys.BringToFront(hwnd);
                    previewDoc.Preview.FocusTarget?.Focus(FocusState.Keyboard);
                    var previewFocused = await WaitUntil(
                        () => Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(previewDoc.XamlRoot) is WebView2, TimeSpan.FromSeconds(3));
                    var foreground = NativeKeys.GetForegroundWindow() == hwnd;
                    if (previewFocused && foreground)
                    {
                        var tabs = window.Documents.ToList();
                        var from = tabs.IndexOf(previewDoc);
                        var runBefore = window.ShortcutsRun;
                        var sent = NativeKeys.Press(Windows.System.VirtualKey.Tab, Windows.System.VirtualKey.Control);
                        var moved = await WaitUntil(() => !ReferenceEquals(window.ActiveDocument, previewDoc), TimeSpan.FromSeconds(3));
                        await QuietPeriod(TimeSpan.FromMilliseconds(300)); // A second run would come right after.
                        var to = window.ActiveDocument is { } active ? tabs.IndexOf(active) : -1;
                        Check("Ctrl+Tab works while the preview has the focus, once per press",
                            sent && moved && to == (from + 1) % tabs.Count && window.ShortcutsRun == runBefore + 1,
                            $"sent={sent} tab {from} -> {to} of {tabs.Count}, shortcuts run {window.ShortcutsRun - runBefore}");
                        window.Select(previewDoc);
                        await WaitUntil(() => ReferenceEquals(window.ActiveDocument, previewDoc), TimeSpan.FromSeconds(3));
                    }
                    else if (previewFocused)
                    {
                        // CI's desktop keeps another program in front, so keys from the keyboard go there.
                        // F3 is posted to the preview's browser window instead, which takes it as typed.
                        var children = NativeKeys.Descendants(hwnd);
                        // The browser's window in the app's; the key goes to whichever of the browser's
                        // windows has its thread's focus, as a typed key would.
                        var browser = children.FirstOrDefault(c => c.Class.StartsWith("Chrome_", StringComparison.Ordinal)).Window;
                        var target = browser == 0 ? 0 : NativeKeys.FocusOnThreadOf(browser) is var focus and not 0 ? focus : browser;
                        var runBefore = window.ShortcutsRun;
                        var posted = target != 0 && NativeKeys.PostPress(target, Windows.System.VirtualKey.F3);
                        await WaitUntil(() => window.ShortcutsRun > runBefore, TimeSpan.FromSeconds(3));
                        await QuietPeriod(TimeSpan.FromMilliseconds(300)); // A second run would come right after.
                        Check("F3 works while the preview has the focus, once per press",
                            posted && window.ShortcutsRun == runBefore + 1,
                            $"posted={posted} to {(target == 0 ? "nothing" : NativeKeys.ClassOf(target))}, shortcuts run {window.ShortcutsRun - runBefore}; windows: {string.Join(", ", children.Select(c => c.Class).Distinct())}");
                    }
                    else
                    {
                        Check("preview takes the keyboard focus", false,
                            $"foreground={foreground} (window {hwnd:X}, foreground was {foregroundBefore:X}, is {NativeKeys.GetForegroundWindow():X}) focus is {Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(previewDoc.XamlRoot)?.GetType().Name ?? "nothing"}");
                    }

                    // The page says what language it is in: here, the one Windows displays.
                    // ExecuteScriptAsync returns JSON: a quoted string (a valid tag needs no escaping).
                    var expectedLang = $"\"{Core.Markdown.DocumentLanguage.Default}\"";
                    var lang = await previewDoc.Preview.EvaluateAsync("document.documentElement.lang");
                    Check("preview page has the display language", lang == expectedLang, $"{lang}, expected {expectedLang}");
                    var exported = await previewDoc.BuildExportHtmlAsync();
                    var exportLang = Core.Markdown.DocumentLanguage.Default is { } shown ? $"<html lang=\"{shown}\">" : "<html>";
                    Check("exported page has the display language", exported.Contains(exportLang), exported[..Math.Min(80, exported.Length)].Replace("\n", " "));
                    var imageLoaded = await WaitUntilAsync(async () => await previewDoc.Preview.EvaluateAsync("(function(){var i=document.images[0];return !!(i && i.complete && i.naturalWidth > 0);})()") == "true", TimeSpan.FromSeconds(5));
                    Check("preview loads relative image", imageLoaded, await previewDoc.Preview.EvaluateAsync("(function(){var i=document.images[0];return i ? i.src + ' complete=' + i.complete + ' w=' + i.naturalWidth + ' base=' + document.baseURI : 'no image';})()"));
                    var title = await previewDoc.Preview.EvaluateAsync("document.title");
                    Check("preview blocks inline scripts", title != "\"script-ran\"", title);

                    // Turning off web images switches to a page whose policy allows only local images.
                    const string PolicyScript = "document.querySelector('meta[http-equiv]').content";
                    App.Settings.LoadRemoteImages = false;
                    window.ApplySettingsToAll();
                    var localOnly = await WaitUntilAsync(async () => !(await previewDoc.Preview.EvaluateAsync(PolicyScript)).Contains(" https:;"), TimeSpan.FromSeconds(5));
                    var stillLoads = await WaitUntilAsync(async () => await previewDoc.Preview.EvaluateAsync("(function(){var i=document.images[0];return !!(i && i.complete && i.naturalWidth > 0);})()") == "true", TimeSpan.FromSeconds(5));
                    Check("web images can be turned off; local images still load", localOnly && stillLoads, await previewDoc.Preview.EvaluateAsync(PolicyScript));
                    App.Settings.LoadRemoteImages = true;
                    window.ApplySettingsToAll();
                    var remoteAgain = await WaitUntilAsync(async () => (await previewDoc.Preview.EvaluateAsync(PolicyScript)).Contains(" https:;"), TimeSpan.FromSeconds(5));
                    Check("web images can be turned back on", remoteAgain, await previewDoc.Preview.EvaluateAsync(PolicyScript));

                    // Switching the setting loaded a new page, which shows the document again a moment later:
                    // wait for the link before clicking it.
                    const string LinkScript = "document.querySelector('a[href=\"other.md\"]')";
                    var linkShown = await WaitUntilAsync(async () => await previewDoc.Preview.EvaluateAsync($"!!{LinkScript}") == "true", TimeSpan.FromSeconds(5));
                    await previewDoc.Preview.EvaluateAsync($"{LinkScript}.click()");
                    var opened = await WaitUntil(() => window.Documents.Any(d => d.DisplayName == "other.md"), TimeSpan.FromSeconds(5));
                    Check("relative .md link opens in a new tab", opened, linkShown ? "clicked" : "the link never appeared");
                    if (opened)
                    {
                        var other = window.Documents.First(d => d.DisplayName == "other.md");
                        var closed = await window.CloseDocumentAsync(other);
                        await WaitUntil(() => !window.Documents.Contains(other), TimeSpan.FromSeconds(3));
                        Check("closing a tab releases it", closed && !window.Documents.Contains(other));
                    }
                }
            }),
            ("links in the editor", async () =>
            {
                if (previewDoc is null)
                {
                    Skip("links in the editor", "the preview part opened no document");
                    return;
                }
                // Ctrl+click on links in the editor (the click itself places the caret; this starts from there).
                var linkLine = Enumerable.Range(0, previewDoc.TextEditor.NumberOfLines).First(i => previewDoc.TextEditor.GetLineText(i).StartsWith("[other]"));
                Check("editor finds the link under the caret", previewDoc.OpenLinkAt(new TextPos(linkLine, 3)) == "other.md");
                var linkOpened = await WaitUntil(() => window.Documents.Any(d => d.DisplayName == "other.md"), TimeSpan.FromSeconds(5));
                Check("editor link to a .md file opens it in a tab", linkOpened);
                if (linkOpened) await window.CloseDocumentAsync(window.Documents.First(d => d.DisplayName == "other.md"));
                // A Ctrl+click happens in an editor on screen: wait for the new tab to be shown first.
                var jumpView = window.NewDocument();
                await WaitUntil(() => jumpView.IsLoaded, TimeSpan.FromSeconds(5));
                jumpView.TextEditor.LoadText("# Top\n\n[down](#second-part)\n\n## Second part\n");
                // An edit (LoadText alone raises no change) makes the text newer than any analysis, so the
                // outline is built on a worker thread first. The link is now on line 3, the heading on line 5.
                jumpView.TextEditor.AddLine(0, "intro");
                // The editor leaves the caret at the end of the text, which is the heading's line: start at the top.
                jumpView.TextEditor.SetCursorPosition(0, 0);
                jumpView.OpenLinkAt(new TextPos(3, 2));
                Check("editor #heading link moves to the heading", await WaitUntil(() => jumpView.Caret.Line == 5, TimeSpan.FromSeconds(5)), jumpView.Caret.ToString());
                // That outline is kept, so the next jump needs no new one and moves right away.
                jumpView.TextEditor.SetCursorPosition(0, 0);
                jumpView.OpenLinkAt(new TextPos(3, 2));
                Check("editor #heading link reuses the outline it built", jumpView.Caret.Line == 5, jumpView.Caret.ToString());
                await window.CloseDocumentAsync(jumpView);

                // Closed right away, before the tab is shown: this used to crash the app.
                var unshown = window.NewDocument();
                unshown.TextEditor.LoadText("# Closed at once\n");
                await window.CloseDocumentAsync(unshown);
                await WaitUntil(() => !window.Documents.Contains(unshown) && !window.Documents.Contains(jumpView), TimeSpan.FromSeconds(3));
                Check("tab closed right after opening is released", !window.Documents.Contains(unshown) && !window.Documents.Contains(jumpView));
            }),
            ("a hostile document", async () =>
            {
                // 3b. A document from someone else can't make the preview reach other computers or open
                // the browser by itself. (localhost stands in for a remote host.)
                var hostilePath = Path.Combine(folder, "hostile.md");
                await File.WriteAllTextAsync(hostilePath,
                    "# Hostile\n\n![unc](https://doc.markdowny/UNC/localhost/markdowny-selftest-share/a.png)\n\n" +
                    "![relative unc](" + string.Concat(Enumerable.Repeat("../", 16)) + "UNC/localhost/markdowny-selftest-share/b.png)\n\n" +
                    "<meta http-equiv=\"refresh\" content=\"0;url=https://example.invalid/\">\n\n" +
                    "[share link](" + string.Concat(Enumerable.Repeat("../", 16)) + "UNC/localhost/markdowny-selftest-share/c.md)\n\n" +
                    "[editor share link](\\\\localhost\\markdowny-selftest-share\\d.md)\n");
                var launchesBefore = ExternalLinks.RequestCount;
                var probes = new System.Collections.Concurrent.ConcurrentQueue<string>();
                PreviewHost.ProbedPaths = probes;
                var hostile = (await window.OpenFileAsync(hostilePath))!;
                if (await WaitUntil(() => hostile.Preview.IsReady, TimeSpan.FromSeconds(20)))
                {
                    await WaitUntilAsync(async () => await hostile.Preview.EvaluateAsync("document.querySelectorAll('#content h1').length") == "1", TimeSpan.FromSeconds(5));
                    // Every image has been asked for (and failed) once its load is over.
                    await WaitUntilAsync(async () => await hostile.Preview.EvaluateAsync("Array.prototype.every.call(document.images, function (i) { return i.complete; })") == "true", TimeSpan.FromSeconds(5));
                    await QuietPeriod(TimeSpan.FromSeconds(1)); // For the meta refresh, which would act at once.
                    var uncProbes = probes.Where(p => p.StartsWith(@"\\", StringComparison.Ordinal)).ToList();
                    Check("preview doesn't look up UNC paths a document names", uncProbes.Count == 0, string.Join(" | ", uncProbes));
                    Check("meta refresh in a document opens nothing", ExternalLinks.RequestCount == launchesBefore, $"{ExternalLinks.RequestCount - launchesBefore} launch requests");
                    var metas = await hostile.Preview.EvaluateAsync("document.querySelectorAll('#content meta').length");
                    Check("meta elements are removed from previewed content", metas == "0", metas);

                    // Clicking a link to another computer isn't followed, and says so (the message is suppressed here).
                    var blocked = new List<string>();
                    hostile.BlockedLinkClicked += (_, p) => blocked.Add(p);
                    var tabsBefore = window.Documents.Count();
                    await hostile.Preview.EvaluateAsync("document.querySelector('a').click()");
                    var shareLine = Enumerable.Range(0, hostile.TextEditor.NumberOfLines).First(i => hostile.TextEditor.GetLineText(i).StartsWith("[editor share link]"));
                    hostile.OpenLinkAt(new TextPos(shareLine, 3));
                    await WaitUntil(() => blocked.Count >= 2, TimeSpan.FromSeconds(5));
                    var shareProbes = probes.Where(p => p.StartsWith(@"\\", StringComparison.Ordinal)).ToList();
                    Check("links to another computer aren't followed, in the preview or the editor",
                        blocked.Count == 2 && blocked.All(p => p.StartsWith(@"\\localhost\", StringComparison.OrdinalIgnoreCase)) && window.Documents.Count() == tabsBefore && shareProbes.Count == 0,
                        string.Join(" | ", blocked));
                }
                else
                {
                    Check("hostile document preview initializes", false);
                }
                PreviewHost.ProbedPaths = null;
                await window.CloseDocumentAsync(hostile);
            }),
            ("dirty tracking and settings", async () =>
            {
                if (doc is null || previewDoc is null)
                {
                    Skip("dirty tracking and settings", "an earlier part opened no document");
                    return;
                }
                // 4. Dirty tracking and settings persistence.
                previewDoc.TextEditor.AddLine(0, "changed");
                Check("edit marks document dirty", await WaitUntil(() => previewDoc.IsDirty, TimeSpan.FromSeconds(3)));
                previewDoc.TextEditor.Undo();
                var clean = await WaitUntil(() => !previewDoc.IsDirty, TimeSpan.FromSeconds(3));
                Check("undo back to saved text clears dirty", clean, Escape(previewDoc.GetText()[..Math.Min(40, previewDoc.GetText().Length)]));
                // A file changed on disk reloads, even in a tab that isn't selected.
                window.ActiveDocument?.FocusEditor();
                Check("first document is in a background tab", !ReferenceEquals(window.ActiveDocument, doc));
                await File.WriteAllTextAsync(crlfPath, "# Changed on disk\r\n");
                var reloaded = await WaitUntil(() => doc.GetText().Contains("Changed on disk"), TimeSpan.FromSeconds(5));
                Check("background tab reloads file changed on disk", reloaded, Escape(doc.GetText()));

                App.SaveSettings();
                Check("recent files recorded", App.Settings.RecentFiles.Contains(markdownPath, StringComparer.OrdinalIgnoreCase));
            }),
            ("saving", async () =>
            {
                // Saving a file another program holds open fails without damaging it or leaving a temporary file.
                var lockedPath = Path.Combine(folder, "locked.md");
                await File.WriteAllTextAsync(lockedPath, "# Locked\n");
                var lockedDoc = (await window.OpenFileAsync(lockedPath))!;
                lockedDoc.TextEditor.AddLine(0, "edit");
                await WaitUntil(() => lockedDoc.IsDirty, TimeSpan.FromSeconds(3));
                bool lockedSaved;
                using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    lockedSaved = await window.SaveAsync(lockedDoc);
                }
                await QuietPeriod(TimeSpan.FromSeconds(1.2)); // For a changed-on-disk bar, which mustn't come.
                var lockedText = await File.ReadAllTextAsync(lockedPath);
                Check("save to a locked file fails and leaves it as it was", !lockedSaved && lockedText == "# Locked\n" && lockedDoc.IsDirty, Escape(lockedText));
                var leftovers = Directory.GetFiles(folder, "~*");
                Check("failed save leaves no temporary file or changed-on-disk bar", leftovers.Length == 0 && !lockedDoc.HasDiskConflict,
                    string.Join(" ", leftovers.Select(Path.GetFileName)) + $" bar={lockedDoc.HasDiskConflict}");
                await window.CloseDocumentAsync(lockedDoc);

                // Two saves at once (a manual save during an auto-save) run one after the other.
                var overlapPath = Path.Combine(folder, "overlap.md");
                await File.WriteAllTextAsync(overlapPath, "# Overlap\n");
                var overlapDoc = (await window.OpenFileAsync(overlapPath))!;
                overlapDoc.TextEditor.AddLine(0, "both");
                await WaitUntil(() => overlapDoc.IsDirty, TimeSpan.FromSeconds(3));
                var bothSaved = await Task.WhenAll(window.SaveAsync(overlapDoc), window.SaveAsync(overlapDoc));
                await QuietPeriod(TimeSpan.FromSeconds(1.2)); // For a changed-on-disk bar, which mustn't come.
                var overlapText = await File.ReadAllTextAsync(overlapPath);
                Check("two saves at once both succeed without a changed-on-disk bar",
                    bothSaved.All(ok => ok) && overlapText == "both\n# Overlap\n" && !overlapDoc.IsDirty && !overlapDoc.HasDiskConflict && Directory.GetFiles(folder, "~*").Length == 0,
                    $"{Escape(overlapText)} dirty={overlapDoc.IsDirty} bar={overlapDoc.HasDiskConflict}");
                await window.CloseDocumentAsync(overlapDoc);
            }),
            ("auto-save", async () =>
            {
                // Auto-save writes after a pause in typing, but never over changes another program made.
                var autoPath = Path.Combine(folder, "auto.md");
                await File.WriteAllTextAsync(autoPath, "# Auto\n");
                App.Settings.AutoSave = true;
                try
                {
                    var autoDoc = (await window.OpenFileAsync(autoPath))!;
                    autoDoc.TextEditor.AddLine(0, "typed");
                    var autoSaved = await WaitUntil(() => !autoDoc.IsDirty, TimeSpan.FromSeconds(6));
                    var autoText = await File.ReadAllTextAsync(autoPath);
                    Check("auto-save saves after a pause", autoSaved && autoText.StartsWith("typed"), Escape(autoText));

                    var autoSaves = autoDoc.AutoSavesFinished;
                    autoDoc.TextEditor.AddLine(0, "mine");
                    await File.WriteAllTextAsync(autoPath, "# Theirs\n");
                    var barShown = await WaitUntil(() => autoDoc.HasDiskConflict, TimeSpan.FromSeconds(3));
                    await WaitUntil(() => autoDoc.AutoSavesFinished > autoSaves, TimeSpan.FromSeconds(10)); // The auto-save after the pause.
                    autoText = await File.ReadAllTextAsync(autoPath);
                    Check("auto-save doesn't overwrite a file changed on disk", barShown && autoText == "# Theirs\n" && autoDoc.IsDirty,
                        $"{Escape(autoText)} dirty={autoDoc.IsDirty} bar={barShown}");

                    // Closing the bar keeps the user's version: auto-save goes on, and the bar stays closed.
                    await autoDoc.KeepMyVersionAsync();
                    autoDoc.TextEditor.AddLine(0, "kept");
                    var keptSaved = await WaitUntil(() => !autoDoc.IsDirty, TimeSpan.FromSeconds(6));
                    await QuietPeriod(TimeSpan.FromSeconds(1)); // For a changed-on-disk bar, which mustn't come.
                    autoText = await File.ReadAllTextAsync(autoPath);
                    Check("after keeping my version, auto-save writes it", keptSaved && autoText.StartsWith("kept\nmine\n") && !autoDoc.HasDiskConflict,
                        $"{Escape(autoText)} bar={autoDoc.HasDiskConflict}");

                    // Auto-save checks the disk itself, in case it comes before the watcher reacts.
                    autoSaves = autoDoc.AutoSavesFinished;
                    autoDoc.TextEditor.AddLine(0, "again");
                    await File.WriteAllTextAsync(autoPath, "# Theirs again\n");
                    Check("auto-save sees a change on disk before writing", !await autoDoc.DiskMatchesSavedAsync());
                    await WaitUntil(() => autoDoc.AutoSavesFinished > autoSaves, TimeSpan.FromSeconds(10));
                    autoText = await File.ReadAllTextAsync(autoPath);
                    Check("and leaves that change alone", autoText == "# Theirs again\n", Escape(autoText));
                    await window.CloseDocumentAsync(autoDoc);
                }
                finally
                {
                    App.Settings.AutoSave = false;
                }
            }),
            ("files opened in a row", async () =>
            {
                // Files opened one after another (as from the command line or a multiple selection) each
                // get selected in turn; only the one left selected creates a preview.
                var burst = new List<DocumentView>();
                foreach (var n in new[] { 1, 2, 3 })
                {
                    var burstPath = Path.Combine(folder, $"burst{n}.md");
                    await File.WriteAllTextAsync(burstPath, $"# Burst {n}\n");
                    burst.Add((await window.OpenFileAsync(burstPath))!);
                }
                var lastReady = await WaitUntil(() => burst[^1].Preview.IsReady, TimeSpan.FromSeconds(20));
                await QuietPeriod(TimeSpan.FromSeconds(1.5)); // For a preview in another tab, which mustn't start.
                Check("files opened in a row: only the selected tab creates a preview", lastReady && burst.Count(b => b.Preview.IsReady) == 1,
                    string.Join(" ", burst.Select(b => $"{b.DisplayName}={b.Preview.IsReady}")));
                foreach (var b in burst) await window.CloseDocumentAsync(b);
            }),
                // Saving never loses characters, and files, documents, and dialogs that once crashed the app don't.
            ("saving never loses characters, and what once crashed the app doesn't", () => CheckRecoveryAsync(window, folder, Check, screenshots)),
                // Saving never overwrites another program's changes or a deleted file unasked, and auto-save says when it fails.
            ("saving never overwrites changes unasked", () => CheckSaveSafetyAsync(window, folder, Check)),
                // The files open at closing open again at the next start; one that is gone is offered from its copy.
            ("the session and hot exit", () => CheckSessionAsync(window, folder, Check)),
                // The preview replaces only the blocks an edit changed, and ends up the same as a full render.
            ("incremental preview", () => CheckIncrementalPreviewAsync(window, folder, Check)),
                // A preview is released when its tab closes, and comes back when its browser process ends.
            ("preview lifetime", () => CheckPreviewLifetimeAsync(window, folder, Check, screenshots)),
                // A markdowny started while this one runs hands its files over and exits.
            ("single instance", () => CheckSingleInstanceAsync(window, folder, Check)),
                // 5. Timings with a large document: logged for comparison between builds, not checked.
            ("a large document", () => MeasureLargeDocumentAsync(window, folder, log, Check)),
                // 6. Pictures of dialogs that need a person to look at them, when asked for.
            ("pictures of dialogs", async () =>
            {
                if (screenshots is not null) await SaveDialogPicturesAsync(window, folder, screenshots, Check);
            }),
            ("the error log", async () =>
            {
                // 7. Nothing failed along the way but the preview processes ended on purpose; and an event
                // handler that fails is reported, not fatal.
                var logged = File.Exists(ErrorLog.FilePath) ? await File.ReadAllTextAsync(ErrorLog.FilePath) : "";
                var unexpected = logged.Split("\r\n\r\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(entry => !entry.EndsWith(" process ended.", StringComparison.Ordinal)).ToList();
                Check("no event handler or preview update failed", SafeAsync.FailureCount == 0 && unexpected.Count == 0, string.Join(" | ", unexpected));
                Exception? reported = null;
                void OnFailed(object? sender, Exception ex) => reported = ex;
                SafeAsync.Failed += OnFailed;
                SafeAsync.Run(async () =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("self-test failure");
                });
                await WaitUntil(() => reported is not null, TimeSpan.FromSeconds(5));
                SafeAsync.Failed -= OnFailed;
                Check("a failing event handler is logged and reported, and the app keeps running",
                    reported?.Message == "self-test failure" && SafeAsync.FailureCount == 1 && (await File.ReadAllTextAsync(ErrorLog.FilePath)).Contains("self-test failure"));
            }),
        };

        try
        {
            foreach (var (name, run) in parts)
            {
                if (!await RunPartAsync(window, name, run, Check)) break;
            }
        }
        catch (Exception ex)
        {
            Check("unexpected exception", false, ex.ToString());
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // Temp files may still be open by WebView2; Windows cleans temp later.
            }
        }

        return Finish(log, logPath, failures);
    }

    /// <summary>The longest a part may take; one that takes longer is stuck, and ends the run.</summary>
    private static readonly TimeSpan PartLimit = TimeSpan.FromMinutes(4);

    /// <summary>
    /// Runs one part of the self-test. An exception fails it (logged with the part's name), and what
    /// the part left open is closed so the next part starts as usual. Returns false if the part didn't
    /// finish within <see cref="PartLimit"/>: it may still be using the window, so the run stops there.
    /// </summary>
    private static async Task<bool> RunPartAsync(MainWindow window, string name, Func<Task> run, Action<string, bool, string> check)
    {
        var before = window.Documents.ToHashSet();
        Task running;
        try
        {
            running = run();
        }
        catch (Exception ex)
        {
            running = Task.FromException(ex);
        }
        if (await Task.WhenAny(running, Task.Delay(PartLimit)) != running)
        {
            check($"{name}: finishes within {PartLimit.TotalMinutes:0} minutes", false, "stopped here; later parts didn't run");
            return false;
        }
        if (running.IsCompletedSuccessfully) return true;
        check($"{name}: unexpected exception", false, running.Exception?.InnerException?.ToString() ?? "canceled");
        try
        {
            await RecoverAsync(window, before);
        }
        catch (Exception ex)
        {
            check($"{name}: cleaning up after it", false, ex.ToString());
        }
        return true;
    }

    /// <summary>
    /// Puts back what a part that failed may have left changed: an open dialog, dialogs shown, the
    /// settings parts turn on or off for a while, and the tabs it opened (closed without saving).
    /// </summary>
    private static async Task RecoverAsync(MainWindow window, HashSet<DocumentView> keep)
    {
        if (window.Content.XamlRoot is { } root) OpenDialog(root)?.Hide();
        window.SuppressDialogs = true;
        App.Settings.AutoSave = false;
        App.Settings.ReopenFiles = true;
        App.Settings.LoadRemoteImages = true;
        PreviewHost.ProbedPaths = null;
        window.ApplySettingsToAll();
        foreach (var view in window.Documents.Where(d => !keep.Contains(d)).ToList())
        {
            await window.CloseDocumentAsync(view);
        }
    }

    private static int Finish(StringBuilder log, string logPath, int failures)
    {
        log.AppendLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
        File.WriteAllText(logPath, log.ToString());
        return failures == 0 ? 0 : 1;
    }

    /// <summary>Saves the log so far; a write that fails is retried at the next check.</summary>
    private static void WriteLog(StringBuilder log, string logPath)
    {
        try
        {
            File.WriteAllText(logPath, log.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Finish writes it again at the end.
        }
    }

    /// <summary>
    /// A file's encoding can't store a typed character; a reload fails; a document is nested too
    /// deeply to render; two dialogs are asked for at once. Each used to lose data or end the app.
    /// </summary>
    private static async Task CheckRecoveryAsync(MainWindow window, string folder, Action<string, bool, string> check, string? screenshots)
    {
        // Windows-1252 can't store "→": saving refuses (the convert prompt is declined while dialogs
        // are suppressed) instead of writing "?", and saves every character once converted to UTF-8.
        var ansiPath = Path.Combine(folder, "ansi.md");
        byte[] ansiBytes = [(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n'];
        await File.WriteAllBytesAsync(ansiPath, ansiBytes);
        var ansiDoc = (await window.OpenFileAsync(ansiPath))!;
        ansiDoc.TextEditor.AddLine(1, "arrow →");
        await WaitUntil(() => ansiDoc.IsDirty, TimeSpan.FromSeconds(3));
        var saved = await window.SaveAsync(ansiDoc);
        var autoSaved = await window.SaveAsync(ansiDoc, quiet: true);
        var onDisk = await File.ReadAllBytesAsync(ansiPath);
        check("a character windows-1252 can't store is never saved as '?'", !saved && !autoSaved && onDisk.SequenceEqual(ansiBytes) && ansiDoc.IsDirty,
            $"{ansiDoc.Format.EncodingName} saved={saved} auto={autoSaved} {Convert.ToHexString(onDisk)}");
        var content = (FrameworkElement)window.Content;
        var indicator = (UIElement)content.FindName("AutoSaveIndicator");
        check("the status bar says why auto-save didn't save it",
            ansiDoc.AutoSaveProblem?.Contains("UTF-8", StringComparison.Ordinal) == true && indicator.Visibility == Visibility.Visible,
            $"{indicator.Visibility}: {ansiDoc.AutoSaveProblem ?? "none"}");
        if (screenshots is not null)
        {
            // How the status bar looks with the problem shown, at the usual width and at the narrowest.
            Directory.CreateDirectory(screenshots);
            var statusBar = (FrameworkElement)content.FindName("StatusBar");
            await RenderedAsync(statusBar);
            await SavePictureAsync(statusBar, Path.Combine(screenshots, "status-not-auto-saved.png"));
            var size = window.AppWindow.Size;
            var width = statusBar.ActualWidth;
            window.AppWindow.Resize(new Windows.Graphics.SizeInt32(480, size.Height));
            await WaitUntil(() => statusBar.ActualWidth < width, TimeSpan.FromSeconds(5));
            await RenderedAsync(statusBar);
            await SavePictureAsync(statusBar, Path.Combine(screenshots, "status-not-auto-saved-narrow.png"));
            window.AppWindow.Resize(size);
            await WaitUntil(() => statusBar.ActualWidth >= width, TimeSpan.FromSeconds(5));
        }
        ansiDoc.ConvertToUtf8();
        var converted = await window.SaveAsync(ansiDoc);
        var utf8Text = new UTF8Encoding(false, true).GetString(await File.ReadAllBytesAsync(ansiPath));
        check("converted to UTF-8, it saves every character", converted && utf8Text == "café\narrow →\n" && ansiDoc.Format.EncodingName == "UTF-8" && !ansiDoc.IsDirty,
            $"{Escape(utf8Text)} {ansiDoc.Format.EncodingName}");
        check("a save that succeeds clears the auto-save problem", ansiDoc.AutoSaveProblem is null && indicator.Visibility == Visibility.Collapsed,
            $"{indicator.Visibility}: {ansiDoc.AutoSaveProblem ?? ""}");
        await window.CloseDocumentAsync(ansiDoc);

        // Reload after the file was deleted keeps the user's version and says the file is gone,
        // instead of crashing; a file another program holds open says why it couldn't be reloaded.
        var gonePath = Path.Combine(folder, "gone.md");
        await File.WriteAllTextAsync(gonePath, "# Gone\n");
        var goneDoc = (await window.OpenFileAsync(gonePath))!;
        goneDoc.TextEditor.AddLine(0, "mine");
        await File.WriteAllTextAsync(gonePath, "# Theirs\n");
        var barShown = await WaitUntil(() => goneDoc.HasDiskConflict, TimeSpan.FromSeconds(5));
        using (new FileStream(gonePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await goneDoc.ReloadFromDiskAsync();
        }
        var lockedMessage = goneDoc.ChangedOnDiskMessage;
        check("reloading a file another program holds open keeps my version and says why",
            barShown && goneDoc.HasDiskConflict && goneDoc.GetText().StartsWith("mine", StringComparison.Ordinal) && lockedMessage.StartsWith("Couldn't reload", StringComparison.Ordinal),
            $"bar={barShown}/{goneDoc.HasDiskConflict} {lockedMessage}");
        File.Delete(gonePath);
        await goneDoc.ReloadFromDiskAsync();
        check("reloading a deleted file keeps my version and says it was deleted",
            goneDoc.HasDiskConflict && goneDoc.GetText().StartsWith("mine", StringComparison.Ordinal) && goneDoc.ChangedOnDiskMessage.Contains("deleted", StringComparison.Ordinal),
            $"bar={goneDoc.HasDiskConflict} {goneDoc.ChangedOnDiskMessage}");
        await window.CloseDocumentAsync(goneDoc);

        // A byte order mark with bytes that don't match it is a file that can't be read: opening it
        // leaves no tab behind, and a reload that finds it keeps the editor's text and says why.
        var badBomPath = Path.Combine(folder, "bad-bom.md");
        byte[] badBom = [0xEF, 0xBB, 0xBF, (byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n'];
        await File.WriteAllBytesAsync(badBomPath, badBom);
        var tabsBefore = window.Documents.Count();
        var badDoc = await window.OpenFileAsync(badBomPath);
        check("a file whose bytes don't match its byte order mark opens no tab",
            badDoc is null && window.Documents.Count() == tabsBefore && !window.Documents.Any(d => d.FilePath == badBomPath),
            $"opened={badDoc is not null} tabs {tabsBefore}->{window.Documents.Count()}");
        await File.WriteAllBytesAsync(badBomPath, [0xEF, 0xBB, 0xBF, (byte)'o', (byte)'k', (byte)'\n']);
        var bomDoc = (await window.OpenFileAsync(badBomPath))!;
        await File.WriteAllBytesAsync(badBomPath, badBom);
        var refused = await WaitUntil(() => bomDoc.HasDiskConflict, TimeSpan.FromSeconds(5));
        check("a reload that finds bytes not matching the byte order mark keeps the text and says why",
            refused && bomDoc.GetText().StartsWith("ok", StringComparison.Ordinal) && bomDoc.ChangedOnDiskMessage.Contains("marked as UTF-8", StringComparison.Ordinal),
            $"bar={refused} {Escape(bomDoc.GetText())} {bomDoc.ChangedOnDiskMessage}");
        await window.CloseDocumentAsync(bomDoc);

        // Text typed into a tab while a file is being read into it stays: the file doesn't load over it.
        // (If the read finishes before the typing, the file loads and the typing lands on top of it.)
        var typedPath = Path.Combine(folder, "typed-while-reading.md");
        await File.WriteAllTextAsync(typedPath, "# From disk\n");
        var typedDoc = window.NewDocument();
        await WaitUntil(() => typedDoc.IsLoaded, TimeSpan.FromSeconds(5));
        var loading = typedDoc.LoadAsync(typedPath);
        var readFirst = loading.IsCompleted;
        typedDoc.TextEditor.SetLineText(0, "typed");
        var loaded = await loading;
        check("text typed while a file is read into its tab is kept",
            typedDoc.GetText().Contains("typed", StringComparison.Ordinal) && (readFirst || (!loaded && typedDoc.FilePath is null)),
            $"read first={readFirst} loaded={loaded} {Escape(typedDoc.GetText())}");
        await window.CloseDocumentAsync(typedDoc);

        // A document nested too deeply for Markdig: the preview says so, export reports it, and both
        // recover when the nesting is reduced.
        var deepDoc = window.NewDocument();
        await WaitUntil(() => deepDoc.IsLoaded, TimeSpan.FromSeconds(5)); // Edits before the editor loads are lost.
        // Line edits, as typing makes: they raise the editor's TextChanged, which schedules analysis.
        deepDoc.TextEditor.SetLineText(0, "# Deep");
        deepDoc.TextEditor.AddLine(1, string.Empty);
        deepDoc.TextEditor.AddLine(2, new string('>', 300) + " x");
        var deepReady = await WaitUntil(() => deepDoc.Preview.IsReady, TimeSpan.FromSeconds(20));
        var notice = deepReady && await WaitUntilAsync(async () => (await deepDoc.Preview.EvaluateAsync("document.getElementById('content').textContent")).Contains("nested too deeply"), TimeSpan.FromSeconds(5));
        var stats = await WaitUntil(() => deepDoc.Stats.Words == 4, TimeSpan.FromSeconds(5));
        check("too deeply nested: the preview shows a notice and statistics still update", notice && stats, $"ready={deepReady} words={deepDoc.Stats.Words}");
        string? exportError = null;
        try
        {
            await deepDoc.BuildExportHtmlAsync();
        }
        catch (Core.Markdown.MarkdownTooDeepException ex)
        {
            exportError = ex.Message;
        }
        check("too deeply nested: export fails with a message the window shows", exportError is not null, exportError ?? "no exception");
        deepDoc.TextEditor.SetLineText(2, ">> x");
        var recovered = await WaitUntilAsync(async () => await deepDoc.Preview.EvaluateAsync("document.querySelectorAll('#content blockquote blockquote').length") == "1", TimeSpan.FromSeconds(5));
        check("too deeply nested: the preview recovers when the nesting is reduced", recovered,
            recovered ? "" : $"{Escape(deepDoc.GetText())} :: {await deepDoc.Preview.EvaluateAsync("document.getElementById('content').innerHTML")}");
        await window.CloseDocumentAsync(deepDoc);

        // Dialogs asked for while another is open wait their turn (a second ContentDialog throws).
        var root = window.Content.XamlRoot;
        window.SuppressDialogs = false;
        try
        {
            var first = window.ShowMessageAsync("First", "one");
            var second = window.ShowMessageAsync("Second", "two");
            var shownFirst = await WaitUntil(() => OpenDialog(root)?.Title as string == "First", TimeSpan.FromSeconds(5));
            OpenDialog(root)?.Hide();
            var shownSecond = await WaitUntil(() => OpenDialog(root)?.Title as string == "Second", TimeSpan.FromSeconds(5));
            OpenDialog(root)?.Hide();
            await Task.WhenAll(first, second);
            check("two dialogs asked for at once are shown one after the other", shownFirst && shownSecond, $"first={shownFirst} second={shownSecond}");
        }
        finally
        {
            window.SuppressDialogs = true;
        }

        // Closing the window while a dialog is open dismisses that dialog and asks about unsaved
        // changes; canceling the question keeps the window open. Asked only with reopening files
        // turned off: otherwise closing keeps the changes for next time (hot exit) and asks nothing.
        var unsaved = window.NewDocument();
        await WaitUntil(() => unsaved.IsLoaded, TimeSpan.FromSeconds(5));
        unsaved.TextEditor.SetLineText(0, "unsaved");
        var isDirty = await WaitUntil(() => unsaved.IsDirty, TimeSpan.FromSeconds(5));
        window.SuppressDialogs = false;
        App.Settings.ReopenFiles = false;
        try
        {
            var open = window.ShowMessageAsync("Already open", "A dialog that is open when the window is closed.");
            var openShown = await WaitUntil(() => OpenDialog(root)?.Title as string == "Already open", TimeSpan.FromSeconds(5));
            var closing = window.CloseWindowAsync();
            // The save prompt's title is the app's name.
            var asked = await WaitUntil(() => OpenDialog(root)?.Title as string == "markdowny", TimeSpan.FromSeconds(5));
            OpenDialog(root)?.Hide(); // Cancel.
            await Task.WhenAll(open, closing);
            var stillOpen = window.Documents.Contains(unsaved) && !unsaved.IsClosed;
            check("closing with a dialog open dismisses it and asks about unsaved changes", isDirty && openShown && asked && stillOpen,
                $"dirty={isDirty} open={openShown} asked={asked} stillOpen={stillOpen}");
        }
        finally
        {
            window.SuppressDialogs = true;
            App.Settings.ReopenFiles = true;
        }
        await window.CloseDocumentAsync(unsaved);
    }

    /// <summary>
    /// Ctrl+S on a file another program changed asks first; a deleted file is reported and saved
    /// again only by hand; the same file opened twice at once gets one tab; auto-save failures show.
    /// </summary>
    private static async Task CheckSaveSafetyAsync(MainWindow window, string folder, Action<string, bool, string> check)
    {
        var root = window.Content.XamlRoot;

        // Ctrl+S after another program changed the file: the prompt appears, and canceling leaves their version.
        var theirsPath = Path.Combine(folder, "theirs.md");
        await File.WriteAllTextAsync(theirsPath, "# Original\n");
        var doc = (await window.OpenFileAsync(theirsPath))!;
        doc.TextEditor.AddLine(0, "mine");
        await File.WriteAllTextAsync(theirsPath, "# Theirs\n");
        window.SuppressDialogs = false;
        bool asked, savedAfterCancel;
        try
        {
            var saving = window.SaveAsync(doc);
            asked = await WaitUntil(() => OpenDialog(root)?.Title as string == "File changed on disk", TimeSpan.FromSeconds(5));
            OpenDialog(root)?.Hide(); // Cancel.
            savedAfterCancel = await saving;
        }
        finally
        {
            window.SuppressDialogs = true;
        }
        var text = await File.ReadAllTextAsync(theirsPath);
        check("Ctrl+S on a file changed on disk asks first, and canceling keeps their version",
            asked && !savedAfterCancel && text == "# Theirs\n" && doc.IsDirty && doc.HasDiskConflict,
            $"asked={asked} saved={savedAfterCancel} {Escape(text)} bar={doc.HasDiskConflict}");
        // Keeping my version (closing the bar) accepts what is on disk: Ctrl+S then saves without asking.
        await doc.KeepMyVersionAsync();
        var keptSaved = await window.SaveAsync(doc);
        text = await File.ReadAllTextAsync(theirsPath);
        check("after keeping my version, Ctrl+S saves it", keptSaved && text.StartsWith("mine\n", StringComparison.Ordinal) && !doc.IsDirty, Escape(text));

        // A file deleted on disk: the bar says so; the file comes back by saving, or when another program restores it.
        File.Delete(theirsPath);
        var deletedShown = await WaitUntil(() => doc.HasDiskConflict && doc.ChangedOnDiskMessage.Contains("deleted", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
        var content = doc.GetText();
        await File.WriteAllTextAsync(theirsPath, content);
        var barGone = await WaitUntil(() => !doc.HasDiskConflict, TimeSpan.FromSeconds(5));
        check("a file deleted on disk is reported, and the report goes away when the file is back", deletedShown && barGone,
            $"shown={deletedShown} gone={barGone} {doc.ChangedOnDiskMessage}");
        File.Delete(theirsPath);
        await WaitUntil(() => doc.HasDiskConflict, TimeSpan.FromSeconds(5));
        var recreated = await window.SaveAsync(doc);
        check("saving a deleted file creates it again", recreated && File.Exists(theirsPath) && !doc.HasDiskConflict, $"saved={recreated} bar={doc.HasDiskConflict}");

        // Programs (and git) that save by writing a new file and renaming it over the old one, or by
        // deleting the file and writing it again, change the file; they don't delete it.
        var tempPath = Path.Combine(folder, "theirs.tmp");
        await File.WriteAllTextAsync(tempPath, "# Renamed over\n");
        File.Move(tempPath, theirsPath, overwrite: true);
        var renameReloaded = await WaitUntil(() => doc.GetText().StartsWith("# Renamed over", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
        await QuietPeriod(TimeSpan.FromSeconds(1)); // For a changed-on-disk bar, which mustn't come.
        check("a clean tab reloads a file renamed over it, without a bar", renameReloaded && !doc.HasDiskConflict, $"{Escape(doc.GetText())} bar={doc.HasDiskConflict}");
        File.Delete(theirsPath);
        await File.WriteAllTextAsync(theirsPath, "# Written again\n");
        var rewriteReloaded = await WaitUntil(() => doc.GetText().StartsWith("# Written again", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
        await QuietPeriod(TimeSpan.FromSeconds(1)); // For a changed-on-disk bar, which mustn't come.
        check("a clean tab reloads a file deleted and written again, without a bar", rewriteReloaded && !doc.HasDiskConflict, $"{Escape(doc.GetText())} bar={doc.HasDiskConflict}");
        doc.TextEditor.AddLine(0, "mine");
        await File.WriteAllTextAsync(tempPath, "# Theirs, renamed over\n");
        File.Move(tempPath, theirsPath, overwrite: true);
        var changedShown = await WaitUntil(() => doc.HasDiskConflict, TimeSpan.FromSeconds(5));
        await QuietPeriod(TimeSpan.FromSeconds(1)); // For a later look at the file, which mustn't call it deleted.
        check("a dirty tab says a file renamed over it changed, not that it was deleted",
            changedShown && doc.HasDiskConflict && !doc.ChangedOnDiskMessage.Contains("deleted", StringComparison.Ordinal),
            $"bar={doc.HasDiskConflict} {doc.ChangedOnDiskMessage}");
        await doc.ReloadFromDiskAsync();

        // The same file opened twice at once (dropped twice, or a recent file clicked twice) gets one tab.
        // A file that asks before opening (it looks binary), opened twice: the second open waited for
        // the first one's prompt, and used to ask again and open a second tab once the first had loaded.
        var binaryPath = Path.Combine(folder, "binary.md");
        await File.WriteAllBytesAsync(binaryPath, [(byte)'#', (byte)' ', (byte)'x', 0, (byte)'\n']);
        int tabs, prompts = 0;
        DocumentView?[] opens;
        window.SuppressDialogs = false;
        try
        {
            var first = window.OpenFileAsync(binaryPath);
            var second = window.OpenFileAsync(binaryPath);
            // Accept every prompt that comes, whatever the order.
            var deadline = DateTime.UtcNow.AddSeconds(8);
            ContentDialog? accepted = null; // Still in the tree while it closes.
            while (!(first.IsCompleted && second.IsCompleted) && DateTime.UtcNow < deadline)
            {
                if (OpenDialog(root) is { } prompt && prompt != accepted && AcceptDialog(prompt))
                {
                    accepted = prompt;
                    prompts++;
                }
                await Task.Delay(100);
            }
            opens = await Task.WhenAll(first, second);
        }
        finally
        {
            window.SuppressDialogs = true;
        }
        tabs = window.Documents.Count(d => string.Equals(d.FilePath, Path.GetFullPath(binaryPath), StringComparison.OrdinalIgnoreCase));
        check("the same file opened twice at once asks once and gets one tab", tabs == 1 && prompts == 1 && opens[0] is not null && opens[0] == opens[1],
            $"tabs={tabs} prompts={prompts}");
        foreach (var opened in window.Documents.Where(d => string.Equals(d.FilePath, Path.GetFullPath(binaryPath), StringComparison.OrdinalIgnoreCase)).ToList())
        {
            await window.CloseDocumentAsync(opened);
        }

        // Auto-save that fails shows why in the status bar, and the next save that works clears it.
        App.Settings.AutoSave = true;
        try
        {
            File.SetAttributes(theirsPath, FileAttributes.ReadOnly);
            doc.TextEditor.AddLine(0, "read-only");
            var readOnlyShown = await WaitUntil(() => doc.AutoSaveProblem is not null, TimeSpan.FromSeconds(8));
            check("auto-save to a read-only file shows why it didn't save", readOnlyShown && doc.IsDirty, doc.AutoSaveProblem ?? "none");
            File.SetAttributes(theirsPath, FileAttributes.Normal);

            using (new FileStream(theirsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                doc.AutoSaveProblem = null;
                doc.TextEditor.AddLine(0, "locked");
                var lockedShown = await WaitUntil(() => doc.AutoSaveProblem is not null, TimeSpan.FromSeconds(8));
                check("auto-save to a file another program holds open shows why it didn't save",
                    lockedShown && doc.AutoSaveProblem!.Contains("couldn't read the file", StringComparison.Ordinal),
                    doc.AutoSaveProblem ?? "none");
            }

            doc.TextEditor.AddLine(0, "free again");
            var cleared = await WaitUntil(() => !doc.IsDirty && doc.AutoSaveProblem is null, TimeSpan.FromSeconds(8));
            text = await File.ReadAllTextAsync(theirsPath);
            check("once the file can be written, auto-save saves and clears the problem", cleared && text.StartsWith("free again\n", StringComparison.Ordinal),
                $"dirty={doc.IsDirty} problem={doc.AutoSaveProblem ?? "none"} {Escape(text)}");
        }
        finally
        {
            App.Settings.AutoSave = false;
            File.SetAttributes(theirsPath, FileAttributes.Normal);
        }

        await CheckCloseDeletedFileAsync(window, folder, doc, theirsPath, check);
    }

    /// <summary>
    /// A tab whose file was deleted on disk holds the only copy of its text: closing it, or the
    /// window, asks first even with nothing unsaved, and before the watcher has seen the deletion.
    /// A clean tab whose file is still there closes without asking. Closes <paramref name="doc"/>.
    /// </summary>
    private static async Task CheckCloseDeletedFileAsync(MainWindow window, string folder, DocumentView doc, string path, Action<string, bool, string> check)
    {
        var root = window.Content.XamlRoot;
        var keptPath = Path.Combine(folder, "kept.md");
        await File.WriteAllTextAsync(keptPath, "# Kept\n");
        var kept = (await window.OpenFileAsync(keptPath))!;
        var expected = doc.GetText();
        window.SuppressDialogs = false;
        try
        {
            var closingKept = window.CloseDocumentAsync(kept);
            var quiet = await WaitUntil(() => closingKept.IsCompleted, TimeSpan.FromSeconds(3));
            if (!quiet) OpenDialog(root)?.Hide();
            check("a clean tab whose file is still there closes without asking", quiet && await closingKept && kept.IsClosed, $"quiet={quiet}");

            File.Delete(path);
            // With reopening files on, closing asks nothing (hot exit); this is the question asked without it.
            App.Settings.ReopenFiles = false;
            var closingWindow = window.CloseWindowAsync();
            // Other tabs with unsaved changes come first: "Don't save" moves on to the next (it closes nothing yet).
            var questions = new List<string>();
            var askedWindow = false;
            ContentDialog? answered = null; // Still in the tree while it closes.
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (!closingWindow.IsCompleted && DateTime.UtcNow < deadline)
            {
                if (OpenDialog(root) is { Content: string question } prompt && prompt != answered)
                {
                    if (question.Contains(doc.DisplayName, StringComparison.Ordinal) && question.Contains("deleted", StringComparison.Ordinal))
                    {
                        askedWindow = true;
                        prompt.Hide(); // Cancel.
                        answered = prompt;
                    }
                    else if (AcceptDialog(prompt, "SecondaryButton"))
                    {
                        questions.Add(question);
                        answered = prompt;
                    }
                }
                await Task.Delay(100);
            }
            await closingWindow;
            App.Settings.ReopenFiles = true;
            check("closing the window asks about a clean tab whose file was just deleted, and canceling keeps it open",
                askedWindow && !doc.IsDirty && !doc.IsClosed && window.Documents.Contains(doc),
                $"asked={askedWindow} dirty={doc.IsDirty} closed={doc.IsClosed} before: {string.Join(" | ", questions)}");

            var closingTab = window.CloseDocumentAsync(doc);
            var askedTab = await WaitUntil(() => OpenDialog(root) is { Content: string s } d && s.Contains("deleted", StringComparison.Ordinal) && AcceptDialog(d), TimeSpan.FromSeconds(5));
            var closed = await closingTab;
            var text = File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
            check("closing a tab whose file was deleted asks, and Save creates the file again",
                askedTab && closed && doc.IsClosed && text == expected, $"asked={askedTab} closed={closed} {Escape(text ?? "no file")}");
        }
        finally
        {
            OpenDialog(root)?.Hide();
            window.SuppressDialogs = true;
            App.Settings.ReopenFiles = true;
        }
        if (!doc.IsClosed) await window.CloseDocumentAsync(doc);
    }

    /// <summary>
    /// The files open when markdowny closes open again at the next start, through the session file and
    /// its copies (written and read as the app does, so the trimmed build is checked too). A file that
    /// can't be found then is offered from the copy of its saved text: kept, it opens in a tab that
    /// says so and saves to its old path; not kept, the copy is deleted. Hot exit: closing asks
    /// nothing, and unsaved changes and Untitled tabs come back, also after a crash.
    /// </summary>
    private static async Task CheckSessionAsync(MainWindow window, string folder, Action<string, bool, string> check)
    {
        var store = App.Session!;
        var root = window.Content.XamlRoot;
        check("a close that was canceled saved no session", store.Load().Files.Count == 0, $"{store.Load().Files.Count} files");

        var keptPath = Path.GetFullPath(Path.Combine(folder, "session-kept.md"));
        var gonePath = Path.GetFullPath(Path.Combine(folder, "session-gone.md"));
        var droppedPath = Path.GetFullPath(Path.Combine(folder, "session-dropped.md"));
        await File.WriteAllTextAsync(keptPath, "# Kept\n");
        await File.WriteAllTextAsync(gonePath, "# Gone\nlast saved\n");
        await File.WriteAllTextAsync(droppedPath, "# Dropped\n");
        await window.OpenFileAsync(keptPath);
        var gone = (await window.OpenFileAsync(gonePath))!;
        await window.OpenFileAsync(droppedPath);
        gone.TextEditor.AddLine(0, "unsaved"); // Kept apart: the copy is the text as last saved, and the change comes back on top.
        await WaitUntil(() => gone.IsDirty, TimeSpan.FromSeconds(5));
        await window.OpenFileAsync(keptPath); // Selected at closing.
        await window.SaveSessionAsync();

        var session = store.Load();
        var order = new[] { keptPath, gonePath, droppedPath }.Select(p => session.Files.ToList().FindIndex(f => string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase))).ToArray();
        check("the session lists the open files in tab order, and the selected one",
            order[0] >= 0 && order[0] < order[1] && order[1] < order[2] && session.Selected == order[0],
            $"order={string.Join(",", order)} selected={session.Selected}");

        async Task CloseAllAsync()
        {
            foreach (var view in window.Documents.Where(d => d.FilePath is { } p && new[] { keptPath, gonePath, droppedPath }.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                await window.CloseDocumentAsync(view);
            }
        }
        DocumentView? Find(string path) => window.Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));

        // Next start: one file is gone. The question names it, and Escape keeps the copy.
        await CloseAllAsync();
        File.Delete(gonePath);
        string question;
        window.SuppressDialogs = false;
        try
        {
            var restoring = window.RestoreSessionAsync();
            var asked = await WaitUntil(() => OpenDialog(root) is { } d && DialogText(d).Contains("session-gone.md", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
            question = OpenDialog(root) is { } prompt ? DialogText(prompt) : "no dialog";
            OpenDialog(root)?.Hide();
            await restoring;
            if (!asked) question = $"not asked: {question}";
        }
        finally
        {
            OpenDialog(root)?.Hide();
            window.SuppressDialogs = true;
        }
        var restoredGone = Find(gonePath);
        check("a file from last time that can't be found is named, and its copy is kept with its unsaved change unless the user says not to",
            !question.StartsWith("not asked", StringComparison.Ordinal) && restoredGone is not null && restoredGone.GetText().Replace("\r\n", "\n") == "unsaved\n# Gone\nlast saved\n"
                && restoredGone.IsDirty && restoredGone.HasDiskConflict && restoredGone.ChangedOnDiskMessage.Contains("copy", StringComparison.Ordinal),
            $"{question} :: {Escape(restoredGone?.GetText() ?? "no tab")} bar={restoredGone?.HasDiskConflict}");
        var tabs = window.Documents.ToList();
        var restoredOrder = new[] { keptPath, gonePath, droppedPath }.Select(p => tabs.FindIndex(d => string.Equals(d.FilePath, p, StringComparison.OrdinalIgnoreCase))).ToArray();
        check("the files from last time open again, in order, with the selected one selected",
            restoredOrder[0] >= 0 && restoredOrder[0] < restoredOrder[1] && restoredOrder[1] < restoredOrder[2] && window.ActiveDocument?.FilePath == keptPath,
            $"order={string.Join(",", restoredOrder)} active={window.ActiveDocument?.DisplayName}");

        // Closing again still remembers a file that is missing, with its copy: closing asked nothing.
        await window.SaveSessionAsync();
        session = store.Load();
        var stillGone = session.Files.FirstOrDefault(f => string.Equals(f.Path, gonePath, StringComparison.OrdinalIgnoreCase));
        check("a file that can't be found at closing is remembered with its copy",
            stillGone is not null && store.ReadCopy(stillGone) is not null && session.Files.Any(f => string.Equals(f.Path, droppedPath, StringComparison.OrdinalIgnoreCase)),
            string.Join(" ", session.Files.Select(f => Path.GetFileName(f.Path))));
        var recreated = await window.SaveAsync(restoredGone!);
        check("the kept copy saves to the file's old path", recreated && File.Exists(gonePath) && (await File.ReadAllTextAsync(gonePath)).Replace("\r\n", "\n") == "unsaved\n# Gone\nlast saved\n",
            $"saved={recreated}");

        // Next start: another file is gone, and the user doesn't keep its copy.
        await CloseAllAsync();
        File.Delete(droppedPath);
        var droppedEntry = session.Files.First(f => string.Equals(f.Path, droppedPath, StringComparison.OrdinalIgnoreCase));
        var declined = false;
        window.SuppressDialogs = false;
        try
        {
            var restoring = window.RestoreSessionAsync();
            declined = await WaitUntil(() => OpenDialog(root) is { } d && DialogText(d).Contains("session-dropped.md", StringComparison.Ordinal) && AcceptDialog(d, "SecondaryButton"), TimeSpan.FromSeconds(5));
            await restoring;
        }
        finally
        {
            OpenDialog(root)?.Hide();
            window.SuppressDialogs = true;
        }
        // Let go of by the next session save, which leaves it out.
        await window.SaveSessionAsync();
        check("a copy the user doesn't keep opens no tab and is deleted",
            declined && Find(droppedPath) is null && Find(keptPath) is not null && store.ReadCopy(droppedEntry) is null,
            $"declined={declined} tab={Find(droppedPath) is not null} copy={store.ReadCopy(droppedEntry) is not null}");
        await CloseAllAsync();

        // Closing the window at the "File not found" question (Alt+F4, say) answers it as Keep and waits
        // for the restore to finish before saving the session, so the session still lists the file,
        // and its copy isn't deleted. Nothing else is asked, though an Untitled tab has unsaved text.
        await File.WriteAllTextAsync(gonePath, "# Gone\nlast saved\n");
        await window.OpenFileAsync(keptPath);
        await window.OpenFileAsync(gonePath);
        await window.SaveSessionAsync();
        var goneEntry = store.Load().Files.First(f => string.Equals(f.Path, gonePath, StringComparison.OrdinalIgnoreCase));
        await CloseAllAsync();
        File.Delete(gonePath);
        var unsaved = window.NewDocument();
        await WaitUntil(() => unsaved.IsLoaded, TimeSpan.FromSeconds(5));
        unsaved.TextEditor.SetLineText(0, "unsaved");
        await WaitUntil(() => unsaved.IsDirty, TimeSpan.FromSeconds(5));
        bool keepAsked, closeReady = false, tabFirst = false, otherAsked = false;
        window.SuppressDialogs = false;
        try
        {
            var restoring = window.RestoreSessionAsync();
            keepAsked = await WaitUntil(() => OpenDialog(root) is { } d && DialogText(d).Contains("session-gone.md", StringComparison.Ordinal), TimeSpan.FromSeconds(5));
            var keepQuestion = OpenDialog(root);
            var closing = window.PrepareToCloseAsync();
            // Nothing more is asked: the question about the missing file was answered by closing (it
            // may still be in the tree while it closes).
            otherAsked = await WaitUntil(() => OpenDialog(root) is { } d && d != keepQuestion, TimeSpan.FromSeconds(2));
            if (OpenDialog(root) is { } other && other != keepQuestion) other.Hide();
            closeReady = await closing;
            tabFirst = Find(gonePath) is not null;
            await restoring;
        }
        finally
        {
            OpenDialog(root)?.Hide();
            window.SuppressDialogs = true;
        }
        var keptGone = Find(gonePath);
        session = store.Load();
        var savedGone = session.Files.FirstOrDefault(f => string.Equals(f.Path, gonePath, StringComparison.OrdinalIgnoreCase));
        check("closing at the question about a missing file keeps its copy in the session, and asks nothing else",
            keepAsked && closeReady && !otherAsked && tabFirst && keptGone is not null && keptGone.GetText().Replace("\r\n", "\n") == "# Gone\nlast saved\n"
                && savedGone is not null && store.ReadCopy(savedGone) is not null && store.ReadCopy(goneEntry) is not null,
            $"asked={keepAsked} ready={closeReady} other asked={otherAsked} tab first={tabFirst} in session={savedGone is not null} :: {Escape(keptGone?.GetText() ?? "no tab")}");
        await window.CloseDocumentAsync(unsaved);
        await CloseAllAsync();

        await CheckHotExitAsync(window, keptPath, check);
        await CloseAllAsync();

        // Turned off in Settings: nothing reopens, and closing deletes the last session and its copies.
        await window.OpenFileAsync(keptPath);
        await window.SaveSessionAsync();
        var keptEntry = store.Load().Files.First(f => string.Equals(f.Path, keptPath, StringComparison.OrdinalIgnoreCase));
        await CloseAllAsync();
        var settingsDialog = new SettingsDialog(App.Settings);
        var reopenSwitch = (ToggleSwitch)settingsDialog.FindName("ReopenFilesSwitch");
        var shownOn = reopenSwitch.IsOn;
        reopenSwitch.IsOn = false;
        settingsDialog.ApplyTo(App.Settings);
        try
        {
            await window.RestoreSessionAsync();
            var reopened = Find(keptPath) is not null;
            await window.SaveSessionAsync();
            check("with reopening files turned off in Settings, nothing reopens and closing deletes the copies",
                shownOn && !App.Settings.ReopenFiles && !reopened && store.Load().Files.Count == 0 && store.ReadCopy(keptEntry) is null,
                $"shownOn={shownOn} reopened={reopened} files={store.Load().Files.Count} copy={store.ReadCopy(keptEntry) is not null}");
        }
        finally
        {
            App.Settings.ReopenFiles = true;
        }
        await CloseAllAsync();
    }

    /// <summary>
    /// Hot exit: closing asks nothing, and a file's unsaved changes and an Untitled tab come back at the
    /// next start; a file changed on disk meanwhile comes back with the changes and the changed-on-disk
    /// bar. The session is also saved a few seconds after an edit, so a crash loses at most that much.
    /// A restart is stood in for by pausing session saves, closing the tabs, and restoring.
    /// </summary>
    private static async Task CheckHotExitAsync(MainWindow window, string keptPath, Action<string, bool, string> check)
    {
        var store = App.Session!;
        var root = window.Content.XamlRoot;
        DocumentView? Find(string path) => window.Documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        DocumentView? FindDraft() => window.Documents.FirstOrDefault(d => d.FilePath is null && d.GetText().Contains("an untitled draft", StringComparison.Ordinal));
        async Task RestartAsync()
        {
            window.PauseSessionSaves();
            foreach (var view in window.Documents.Where(d => d.FilePath is not null || d.GetText().Length > 0).ToList()) await window.CloseDocumentAsync(view);
            await window.RestoreSessionAsync();
        }

        await File.WriteAllTextAsync(keptPath, "# Kept\n");
        var edited = (await window.OpenFileAsync(keptPath))!;
        edited.TextEditor.AddLine(0, "unsaved edit");
        var dirty = await WaitUntil(() => edited.IsDirty, TimeSpan.FromSeconds(5));
        var draft = window.NewDocument();
        await WaitUntil(() => draft.IsLoaded, TimeSpan.FromSeconds(5));
        draft.TextEditor.SetLineText(0, "an untitled draft");
        await WaitUntil(() => draft.IsDirty, TimeSpan.FromSeconds(5));
        var editedText = edited.GetText();

        bool ready, asked;
        window.SuppressDialogs = false;
        try
        {
            var preparing = window.PrepareToCloseAsync();
            asked = await WaitUntil(() => OpenDialog(root) is not null, TimeSpan.FromSeconds(2));
            OpenDialog(root)?.Hide();
            ready = await preparing;
        }
        finally
        {
            OpenDialog(root)?.Hide();
            window.SuppressDialogs = true;
        }
        await RestartAsync();
        var back = Find(keptPath);
        var draftBack = FindDraft();
        check("hot exit: closing asks nothing, and unsaved changes and Untitled tabs come back at the next start",
            dirty && ready && !asked && back is { IsDirty: true, HasDiskConflict: false } && back.GetText() == editedText && draftBack is { IsDirty: true }
                && await File.ReadAllTextAsync(keptPath) == "# Kept\n",
            $"ready={ready} asked={asked} back={Escape(back?.GetText() ?? "no tab")} dirty={back?.IsDirty} bar={back?.HasDiskConflict} draft={draftBack is not null}");

        // Changed by another program while markdowny was closed: the changes come back, and the bar offers the new version.
        await window.SaveSessionAsync();
        window.PauseSessionSaves();
        foreach (var view in window.Documents.Where(d => d.FilePath is not null || d.GetText().Length > 0).ToList()) await window.CloseDocumentAsync(view);
        await File.WriteAllTextAsync(keptPath, "# Kept\nchanged elsewhere\n");
        await window.RestoreSessionAsync();
        var conflicted = Find(keptPath);
        check("hot exit: a file changed while markdowny was closed comes back with the unsaved changes and the changed-on-disk bar",
            conflicted is { IsDirty: true, HasDiskConflict: true } && conflicted.GetText() == editedText,
            $"{Escape(conflicted?.GetText() ?? "no tab")} dirty={conflicted?.IsDirty} bar={conflicted?.HasDiskConflict}");

        // A crash: nothing is closed, but the session saved a few seconds after the edit has it.
        conflicted?.TextEditor.AddLine(0, "typed just before a crash");
        var savedSoon = await WaitUntil(() => store.Load().Files.Any(f => string.Equals(f.Path, keptPath, StringComparison.OrdinalIgnoreCase)
            && store.ReadUnsaved(f)?.Contains("typed just before a crash", StringComparison.Ordinal) == true), TimeSpan.FromSeconds(15));
        check("hot exit: the session is saved a few seconds after an edit, so a crash keeps it", savedSoon, $"files={store.Load().Files.Count}");

        // Clean up: the file as it was, and no unsaved tabs left for later checks.
        window.PauseSessionSaves();
        foreach (var view in window.Documents.Where(d => d.FilePath is not null || d.GetText().Length > 0).ToList()) await window.CloseDocumentAsync(view);
        await File.WriteAllTextAsync(keptPath, "# Kept\n");
        await window.SaveSessionAsync();
    }

    /// <summary>A dialog's text, whether its content is a string or a text block (scrolled or not).</summary>
    private static string DialogText(ContentDialog dialog) => dialog.Content switch
    {
        string text => text,
        TextBlock block => block.Text,
        ScrollViewer { Content: TextBlock block } => block.Text,
        _ => string.Empty,
    };

    private static ContentDialog? OpenDialog(XamlRoot root) => Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
        .Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault();

    /// <summary>Presses a dialog's primary button (or <paramref name="buttonName"/>), as a click would. Returns false if the button isn't shown yet.</summary>
    private static bool AcceptDialog(ContentDialog dialog, string buttonName = "PrimaryButton")
    {
        if (FindDescendant<Button>(dialog, buttonName) is not { IsEnabled: true } button) return false;
        if (new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button)
            .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is not Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke) return false;
        invoke.Invoke();
        return true;
    }

    private static T? FindDescendant<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match && match.Name == name) return match;
            if (FindDescendant<T>(child, name) is { } found) return found;
        }
        return null;
    }

    /// <summary>
    /// Real markdowny processes, started as File Explorer would, open their files here and exit:
    /// alone, with a relative path, several at once, and while this window refuses (closing).
    /// </summary>
    private static async Task CheckSingleInstanceAsync(MainWindow window, string folder, Action<string, bool, string> check)
    {
        var name = $"markdowny-selftest-{Guid.NewGuid():N}";
        var instance = SingleInstance.TryClaim(name);
        if (instance is null)
        {
            check("single instance: claim a test instance", false, name);
            return;
        }
        var opened = new List<string>();
        instance.Accept(window.DispatcherQueue, paths =>
        {
            opened.AddRange(paths);
            return window.OpenFromOtherInstance(paths);
        });
        int TabsFor(string path) => window.Documents.Count(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        var one = Path.Combine(folder, "sent-one.md");
        var sub = Path.Combine(folder, "sub");
        var relative = Path.Combine(sub, "relative.md");
        var many = Enumerable.Range(1, 5).Select(i => Path.Combine(folder, $"many{i}.md")).ToList();
        try
        {
            await File.WriteAllTextAsync(one, "# One\n");
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var code = await RunMarkdownyAsync(name, folder, one);
            var shown = await WaitUntil(() => TabsFor(one) == 1, TimeSpan.FromSeconds(5));
            check("a file opened in a second markdowny opens as a tab here, and that markdowny exits",
                code == 0 && shown && window.ActiveDocument?.FilePath == one, $"exit {code} after {stopwatch.ElapsedMilliseconds} ms, tabs {TabsFor(one)}");

            // A relative path is resolved in the folder the second markdowny was started in, not this one's.
            Directory.CreateDirectory(sub);
            await File.WriteAllTextAsync(relative, "# Relative\n");
            code = await RunMarkdownyAsync(name, sub, "relative.md");
            check("a relative path is resolved where that markdowny started",
                code == 0 && await WaitUntil(() => TabsFor(relative) == 1, TimeSpan.FromSeconds(5)), $"exit {code}; sent {string.Join(" | ", opened)}");

            // A selection of files opened from File Explorer starts one markdowny per file, all at once.
            foreach (var path in many) await File.WriteAllTextAsync(path, "# Many\n");
            var codes = await Task.WhenAll(many.Append(many[0]).Select(path => RunMarkdownyAsync(name, folder, path)));
            var allOnce = await WaitUntil(() => many.All(path => TabsFor(path) == 1), TimeSpan.FromSeconds(10));
            await QuietPeriod(TimeSpan.FromMilliseconds(500)); // For a second tab of a file, which mustn't open.
            check("six markdowny processes at once: each file opens once, and they all exit",
                codes.All(c => c == 0) && allOnce && many.All(path => TabsFor(path) == 1),
                $"exits {string.Join(",", codes)}; tabs {string.Join(",", many.Select(TabsFor))}");

            // While this window refuses (it is closing), a new markdowny waits rather than open a second
            // window, and takes over once this one lets go.
            instance.Accept(window.DispatcherQueue, _ => false);
            var waiting = RunMarkdownyAsync(name, folder, one);
            await QuietPeriod(TimeSpan.FromSeconds(2)); // For that markdowny to exit, which it mustn't yet.
            var stillWaiting = !waiting.IsCompleted;
            instance.Stop();
            code = await waiting;
            check("while this window closes, a new markdowny waits, then opens its own", stillWaiting && code == 3, $"waited={stillWaiting} exit {code}");
        }
        finally
        {
            instance.Stop();
            var sent = many.Append(one).Append(relative).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var view in window.Documents.Where(d => d.FilePath is { } path && sent.Contains(path)).ToList())
            {
                await window.CloseDocumentAsync(view);
            }
        }
    }

    /// <summary>
    /// Starts markdowny as File Explorer or a command line would, aimed at the test instance, and
    /// returns its exit code: 0 handed over, 3 would have opened a window as the first markdowny,
    /// 2 couldn't reach this one, -1 killed after 30 seconds.
    /// </summary>
    private static async Task<int> RunMarkdownyAsync(string instanceName, string workingDirectory, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment[SingleInstance.TestNameVariable] = instanceName;
        using var process = System.Diagnostics.Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            // The CI script waits for every process the self-test started.
            process.Kill(entireProcessTree: true);
            return -1;
        }
    }

    /// <summary>
    /// A preview lets its page go when its tab closes, even in the background. It comes back by
    /// itself when its page or browser process ends, and says so instead when that keeps happening.
    /// </summary>
    private static async Task CheckPreviewLifetimeAsync(MainWindow window, string folder, Action<string, bool, string> check, string? screenshots)
    {
        check("WebView2 Runtime found, and a missing one recognized",
            PreviewHost.IsRuntimeInstalled() && !PreviewHost.IsRuntimeInstalled(Path.Combine(folder, "no-runtime-here")), "");

        // Each opened in turn, so each is selected and shows its preview.
        var views = new Dictionary<string, DocumentView>();
        foreach (var name in new[] { "back", "side", "front" })
        {
            var path = Path.Combine(folder, $"{name}.md");
            await File.WriteAllTextAsync(path, $"# {name}\n");
            var view = (await window.OpenFileAsync(path))!;
            if (!await ShowsHeadingAsync(view))
            {
                check($"preview lifetime: {name} preview ready", false, view.Preview.Message ?? "");
                return;
            }
            views[name] = view;
        }
        var (back, side, front) = (views["back"], views["side"], views["front"]);

        var backCore = back.Preview.Core!;
        var wasLoaded = back.IsLoaded;
        await window.CloseDocumentAsync(back);
        var afterClose = await TryEvaluateAsync(backCore, "1");
        check("closing a background tab releases its preview", !wasLoaded && afterClose != "1",
            $"loaded when closed={wasLoaded} script after close={afterClose}");

        // Only a new page counts: the old one may still answer for a moment.
        async Task<bool> ComesBack(DocumentView view, Microsoft.Web.WebView2.Core.CoreWebView2 old) =>
            await ShowsHeadingAsync(view, () => view.Preview.Core is { } core && core != old);

        var frontCore = front.Preview.Core!;
        _ = frontCore.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
        check("preview comes back after its page process ends", await ComesBack(front, frontCore), front.Preview.Message ?? "");

        // Every preview shares the browser process: the selected tab's comes back at once, another's once selected.
        frontCore = front.Preview.Core!;
        var sideCore = side.Preview.Core!;
        System.Diagnostics.Process.GetProcessById((int)frontCore.BrowserProcessId).Kill();
        check("preview comes back after its browser process ends", await ComesBack(front, frontCore), front.Preview.Message ?? "");
        // The background tab lets its page go, and doesn't start a new one until it is selected.
        await WaitUntil(() => side.Preview.Core is null, TimeSpan.FromSeconds(5));
        await QuietPeriod(TimeSpan.FromSeconds(1));
        var sideWaited = side.Preview.Core is null;
        await window.OpenFileAsync(side.FilePath!);
        check("a background tab's preview comes back when it is selected", sideWaited && await ComesBack(side, sideCore),
            $"waited={sideWaited} {side.Preview.Message}");

        // A third failure within a minute: the preview stops, says so, and starts again when asked.
        await window.OpenFileAsync(front.FilePath!);
        frontCore = front.Preview.Core!;
        _ = frontCore.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
        var stopped = await WaitUntil(() => front.Preview.Message is not null && front.Preview.Core is null, TimeSpan.FromSeconds(10));
        check("a preview that keeps failing stops and says why", stopped && front.Preview.Core is null, front.Preview.Message ?? "no message");
        if (screenshots is not null)
        {
            Directory.CreateDirectory(screenshots);
            await SavePictureAsync(front, Path.Combine(screenshots, "preview-stopped.png"));
        }
        front.TextEditor.AddLine(0, "edited");
        await QuietPeriod(TimeSpan.FromSeconds(1)); // For the preview to start by itself, which it mustn't.
        check("and doesn't start again by itself", front.Preview.Core is null && front.Preview.Message is not null, "");
        front.TextEditor.Undo();
        front.Preview.Reload();
        check("then starts again when asked", await ComesBack(front, frontCore), front.Preview.Message ?? "");

        await window.CloseDocumentAsync(side);
        await window.CloseDocumentAsync(front);
    }

    /// <summary>Waits until the preview shows one heading (and any other condition holds).</summary>
    private static Task<bool> ShowsHeadingAsync(DocumentView view, Func<bool>? also = null) =>
        WaitUntilAsync(async () => view.Preview.IsReady && (also?.Invoke() ?? true) && view.Preview.Core is { } core
            && await TryEvaluateAsync(core, "document.querySelectorAll('#content h1').length") == "1", TimeSpan.FromSeconds(20));

    /// <summary>Runs a script, returning the exception's name instead if it fails (a closed or failed page).</summary>
    private static async Task<string> TryEvaluateAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core, string script)
    {
        try
        {
            return await core.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }

    private static async Task CheckIncrementalPreviewAsync(MainWindow window, string folder, Action<string, bool, string> check)
    {
        var path = Path.Combine(folder, "diff.md");
        const string Start = "# A\n\npara one\n\n- x\n- y\n\npara two\n\n## B\n\nsame\n\nsame\n\nSee [the ref][r] and a note[^n].\n\nend\n\n[r]: https://example.com/one\n[^n]: The note.\n";
        await File.WriteAllTextAsync(path, Start);
        var view = (await window.OpenFileAsync(path))!;
        if (!await WaitUntil(() => view.Preview.IsReady, TimeSpan.FromSeconds(20)))
        {
            check("incremental preview: preview ready", false, "");
            return;
        }

        // Whether the preview shows exactly what a full render of the text would show (apart from
        // the markers between groups of blocks).
        async Task<bool> MatchesFullRender(string text)
        {
            var expected = PreviewScripts.JsString(Core.Markdown.MarkdownRenderer.ToHtml(text));
            var script = "(function () { var t = document.createElement('template'); t.innerHTML = " + expected + ";" +
                " t.content.querySelectorAll('meta, base, link').forEach(function (e) { e.remove(); });" +
                " var c = document.getElementById('content').cloneNode(true), mark = " + PreviewScripts.JsString(view.Preview.Marker) + ";" +
                " Array.prototype.slice.call(c.childNodes).forEach(function (x) { if (x.nodeType === 8 && x.data === mark) x.remove(); });" +
                " return t.innerHTML === c.innerHTML; })()";
            return await WaitUntilAsync(async () => await view.Preview.EvaluateAsync(script) == "true", TimeSpan.FromSeconds(5));
        }

        check("incremental preview: first render", await MatchesFullRender(Start), "");
        await view.Preview.EvaluateAsync("document.querySelector('#content h2').__kept = true");
        var editor = view.TextEditor;
        int Find(string line) => Enumerable.Range(0, editor.NumberOfLines).First(i => editor.GetLineText(i) == line);
        void Insert(int at, params string[] lines)
        {
            foreach (var (i, line) in lines.Index()) editor.AddLine(at + i, line);
        }
        Action[] steps =
        [
            () => Insert(0, "intro", ""),
            () => editor.SetLineText(Find("para two"), "para *2*"),
            () => editor.DeleteLine(Find("end")),
            () => { var i = Find("same"); editor.DeleteLine(i); editor.DeleteLine(i); },
            () => Insert(0, "<div class=\"box\">", "", "inside", "", "</div>", ""),
            () => editor.SetLineText(Find("inside"), "inside, edited"),
            () => editor.DeleteLine(Find("</div>")),
            () => editor.DeleteLine(0),
            // A <details> element around Markdown blocks, edited inside, then closed.
            () => Insert(Find("## B"), "<details>", "<summary>More</summary>", "", "hidden **one**", "", "</details>", ""),
            () => editor.SetLineText(Find("hidden **one**"), "hidden **two**"),
            () => editor.DeleteLine(Find("</details>")),
            () => Insert(Find("hidden **two**") + 1, "", "</details>"),
            // A reference definition and a footnote change blocks elsewhere in the document.
            () => editor.SetLineText(Find("[r]: https://example.com/one"), "[r]: https://example.com/two"),
            () => editor.SetLineText(Find("[^n]: The note."), "[^n]: The changed note."),
            // HTML closed in the wrong order isn't split into groups; the whole document is shown.
            () => Insert(0, "<div>", "", "<span>", "", "</div>", ""),
            () => editor.SetLineText(Find("para *2*"), "para two again"),
            () => { var i = Find("<span>"); editor.DeleteLine(i); editor.DeleteLine(i); },
            // Content at the very end, then deleted again.
            () => Insert(editor.NumberOfLines - 1, "", "a last paragraph"),
            () => editor.DeleteLine(Find("a last paragraph")),
        ];
        var failed = new List<string>();
        var kinds = new List<string>();
        for (var i = 0; i < steps.Length; i++)
        {
            steps[i]();
            if (!await MatchesFullRender(view.GetText())) failed.Add($"{i + 1}");
            kinds.Add(view.Preview.LastUpdate.Split(':')[0]);
            // Edits above the heading, and one below it, keep the heading's node.
            if (i == 2 && await view.Preview.EvaluateAsync("document.querySelector('#content h2').__kept === true") != "true") failed.Add("kept");
        }
        check("incremental preview: same as a full render after each edit, unchanged blocks kept", failed.Count == 0,
            (failed.Count == 0 ? "" : "failed steps: " + string.Join(", ", failed) + "; ") + "updates: " + string.Join(", ", kinds));
        check("incremental preview: edits send only the changed blocks", kinds.Take(14).All(k => k == "partial"), string.Join(", ", kinds));
        check("incremental preview: misnested HTML shows the whole document", kinds[15] == "whole document", string.Join(", ", kinds));
        check("incremental preview: back to changed blocks once the HTML is fixed", kinds[^1] == "partial", string.Join(", ", kinds));

        // Content that could redirect the page is removed from changed blocks too.
        var launchesBefore = ExternalLinks.RequestCount;
        Insert(Find("## B"), "<meta http-equiv=\"refresh\" content=\"0;url=https://example.invalid/\">", "", "<base href=\"https://example.invalid/\">", "");
        var sanitized = await MatchesFullRender(view.GetText());
        await QuietPeriod(TimeSpan.FromSeconds(1)); // For the refresh, which mustn't open anything.
        var hostile = await view.Preview.EvaluateAsync("document.querySelectorAll('#content meta, #content base').length + '/' + document.baseURI");
        check("incremental preview: meta and base in an edit are removed and open nothing",
            sanitized && view.Preview.LastUpdate.StartsWith("partial", StringComparison.Ordinal) && hostile.StartsWith("\"0/https://doc.markdowny/", StringComparison.Ordinal)
                && ExternalLinks.RequestCount == launchesBefore,
            $"{view.Preview.LastUpdate}; {hostile}; {ExternalLinks.RequestCount - launchesBefore} launches");

        // An image that couldn't load (its file didn't exist yet) is tried again at the next edit.
        editor.AddLine(0, "![late](late.png)");
        editor.AddLine(1, "");
        await MatchesFullRender(view.GetText());
        // The first try is over (and failed: there is no file yet) before the file is written.
        await WaitUntilAsync(async () => await view.Preview.EvaluateAsync(
            "(function(){var i=document.querySelector('#content img[src=\"late.png\"]');return !!(i && i.complete);})()") == "true", TimeSpan.FromSeconds(5));
        await File.WriteAllBytesAsync(Path.Combine(folder, "late.png"), Convert.FromBase64String(OnePixelPng));
        editor.AddLine(editor.NumberOfLines - 1, "a new last paragraph");
        var lateLoaded = await WaitUntilAsync(async () => await view.Preview.EvaluateAsync(
            "(function(){var i=document.querySelector('#content img[src=\"late.png\"]');return !!(i && i.complete && i.naturalWidth > 0);})()") == "true", TimeSpan.FromSeconds(5));
        check("incremental preview: an image that failed to load is tried again at the next edit", lateLoaded, "");

        // Saved into another folder (which has no late.png): relative images now resolve there.
        var subfolder = Directory.CreateDirectory(Path.Combine(folder, "moved")).FullName;
        await view.SaveAsync(Path.Combine(subfolder, "diff.md"));
        editor.AddLine(editor.NumberOfLines - 1, "after the move");
        await MatchesFullRender(view.GetText());
        var movedBroken = await WaitUntilAsync(async () => await view.Preview.EvaluateAsync(
            "(function(){var i=document.querySelector('#content img[src=\"late.png\"]');return !!(i && i.complete && i.naturalWidth === 0 && i.src.indexOf('/moved/') > 0);})()") == "true", TimeSpan.FromSeconds(5));
        check("incremental preview: after saving to another folder, images resolve against it", movedBroken, "");
        await window.CloseDocumentAsync(view);
    }

    /// <summary>
    /// Shows the open-file prompt for a binary file and the settings dialog, saves a picture of each
    /// in <paramref name="target"/>, and closes them. Uses the self-test's temporary settings.
    /// </summary>
    private static async Task SaveDialogPicturesAsync(MainWindow window, string folder, string target, Action<string, bool, string> check)
    {
        Directory.CreateDirectory(target);
        var root = window.Content.XamlRoot;
        ContentDialog? OpenDialog() => Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
            .Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault();

        // The prompt before opening a file that doesn't look like text; closing it cancels the open.
        var binaryPath = Path.Combine(folder, "picture.bin");
        await File.WriteAllBytesAsync(binaryPath, [0x50, 0x4B, 0x03, 0x04, 0x00, 0x00, 0x01, 0x02]);
        window.SuppressDialogs = false;
        try
        {
            var opening = window.OpenFileAsync(binaryPath);
            var shown = await WaitUntil(() => OpenDialog() is not null, TimeSpan.FromSeconds(5));
            if (shown)
            {
                await Task.Delay(DialogAnimation);
                await SavePictureAsync(OpenDialog()!, Path.Combine(target, "open-binary-prompt.png"));
                OpenDialog()!.Hide();
            }
            var opened = await opening;
            check("picture: open-file prompt for a binary file", shown && opened is null, "");
        }
        finally
        {
            window.SuppressDialogs = true;
        }

        // The settings dialog, at the top and scrolled to the web images switch.
        var settings = new SettingsDialog(App.Settings) { XamlRoot = root, RequestedTheme = ((FrameworkElement)window.Content).RequestedTheme };
        var showing = settings.ShowAsync();
        await WaitUntil(() => settings.IsLoaded && settings.ActualHeight > 0, TimeSpan.FromSeconds(5));
        await Task.Delay(DialogAnimation);
        await SavePictureAsync(settings, Path.Combine(target, "settings-top.png"));
        if (settings.FindName("RemoteImagesSwitch") is FrameworkElement remote)
        {
            remote.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });
            await RenderedAsync(settings);
            await SavePictureAsync(settings, Path.Combine(target, "settings-web-images.png"));
        }
        settings.Hide();
        await showing;
        check("picture: settings dialog", File.Exists(Path.Combine(target, "settings-web-images.png")), target);
    }

    private static async Task SavePictureAsync(UIElement element, string path)
    {
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        var pixels = await bitmap.GetPixelsAsync();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(pixels));
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
        {
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(bytes);
        }
        await File.WriteAllBytesAsync(path, bytes);
    }

    /// <summary>
    /// Opens a ~2 MB document with 50 images, then edits it, and logs how long the UI thread was
    /// blocked, how long the preview took, and how many image requests each render made. Also
    /// checks that an edit while the Markdown is rendered cancels that render.
    /// </summary>
    private static async Task MeasureLargeDocumentAsync(MainWindow window, string folder, StringBuilder log, Action<string, bool, string> check)
    {
        void Perf(string name, string value) => log.Append("PERF ").Append(name).Append(": ").AppendLine(value);

        var perfFolder = Path.Combine(folder, "perf");
        Directory.CreateDirectory(perfFolder);
        var pixel = Convert.FromBase64String(OnePixelPng);
        for (var i = 0; i < 50; i++) await File.WriteAllBytesAsync(Path.Combine(perfFolder, $"img{i}.png"), pixel);

        var sb = new StringBuilder();
        var section = 0;
        var images = 0;
        while (sb.Length < 2_000_000)
        {
            sb.Append("## Section ").Append(section).Append("\n\nSome *emphasis*, **bold** text, a [link](other.md) and `code`. ")
              .Append("Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore.\n\n")
              .Append("- item one\n- item two\n  - nested item\n\n| a | b | c |\n|---|---|---|\n| 1 | 2 | 3 |\n\n```cs\nvar x = 1;\n```\n\n");
            if (section % 100 == 0 && images < 50) sb.Append("![img](img").Append(images++).Append(".png)\n\n");
            section++;
        }
        var lastHeadingId = $"section-{section - 1}";
        var path = Path.Combine(perfFolder, "large.md");
        await File.WriteAllTextAsync(path, sb.ToString());
        Perf("document", $"{sb.Length / 1024} KB, {section} sections, {images} images");

        Perf("memory before opening", MemoryUse());
        var requestsBefore = PreviewHost.ResourceRequestCount;
        var stall = new UiStallMeter();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var view = (await window.OpenFileAsync(path))!;
        Perf("open (OpenFileAsync)", $"{stopwatch.ElapsedMilliseconds} ms");
        Perf("open: UI thread after reading", $"{view.LastLoadUiTime.TotalMilliseconds:0} ms");
        var shown = await WaitUntilAsync(async () => view.Preview.IsReady &&
            (await view.Preview.EvaluateAsync($"!!document.getElementById('{lastHeadingId}')")) == "true", TimeSpan.FromSeconds(60));
        Perf("open to preview complete", shown ? $"{stopwatch.ElapsedMilliseconds} ms" : "timed out");
        if (!shown) return;
        await Task.Delay(StallWindow);
        Perf("open: longest UI stall", $"{stall.Stop():0} ms");
        Perf("open: image requests", $"{PreviewHost.ResourceRequestCount - requestsBefore}");
        Perf("open: preview update sent", view.Preview.LastUpdate);

        // An edit at the top re-renders the whole document.
        requestsBefore = PreviewHost.ResourceRequestCount;
        var gcPauseBefore = GC.GetTotalPauseDuration();
        var gen2Before = GC.CollectionCount(2);
        var blockingBefore = GC.GetGCMemoryInfo(GCKind.FullBlocking).Index;
        var backgroundBefore = GC.GetGCMemoryInfo(GCKind.Background).Index;
        stall = new UiStallMeter();
        stopwatch.Restart();
        var editAt = System.Diagnostics.Stopwatch.GetTimestamp();
        view.TextEditor.AddLine(0, "# Edited marker");
        Perf("edit: the editor's own change", $"{stopwatch.ElapsedMilliseconds} ms");
        var updated = await WaitUntilAsync(async () =>
            (await view.Preview.EvaluateAsync("!!document.getElementById('edited-marker')")) == "true", TimeSpan.FromSeconds(60));
        Perf("edit to preview updated", updated ? $"{stopwatch.ElapsedMilliseconds} ms" : "timed out");
        if (!updated) return;
        string At(long t) => $"{System.Diagnostics.Stopwatch.GetElapsedTime(editAt, t).TotalMilliseconds:0} ms";
        Perf("edit: stages after the edit", $"analysis starts {At(view.AnalysisStartedAt)}, Markdown rendered {At(view.AnalysisWorkerDoneAt)}, " +
            $"script built {At(view.Preview.ScriptBuiltAt)}, page updated {At(view.Preview.RenderDoneAt)}");
        await Task.Delay(StallWindow);
        var longest = stall.Stop();
        Perf("edit: longest UI stall", $"{longest:0} ms, from {System.Diagnostics.Stopwatch.GetElapsedTime(editAt, stall.LongestEndedAt).TotalMilliseconds - longest:0} ms after the edit");
        Perf("edit: analysis time on the UI thread", $"{view.LastAnalysisUiTime.TotalMilliseconds:0} ms");
        Perf("edit: Markdown parse, render", $"{view.LastMarkdownTimes.Parse.TotalMilliseconds:0} ms, {view.LastMarkdownTimes.Render.TotalMilliseconds:0} ms");
        Perf("edit: preview update sent", view.Preview.LastUpdate);
        Perf("edit: preview content update", $"{view.Preview.LastRenderTime.TotalMilliseconds:0} ms");
        Perf("edit: image requests", $"{PreviewHost.ResourceRequestCount - requestsBefore}");
        Perf("edit: garbage collection pauses", $"{(GC.GetTotalPauseDuration() - gcPauseBefore).TotalMilliseconds:0} ms, {GC.CollectionCount(2) - gen2Before} full collections");
        var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var background = GC.GetGCMemoryInfo(GCKind.Background);
        Perf("edit: full collections by kind", $"blocking {(blocking.Index > blockingBefore ? $"yes, last paused {blocking.PauseDurations[0].TotalMilliseconds:0} ms, {blocking.Generation}" : "none")}; " +
            $"background {(background.Index > backgroundBefore ? $"yes, paused {background.PauseDurations[0].TotalMilliseconds:0}+{background.PauseDurations[1].TotalMilliseconds:0} ms" : "none")}; " +
            $"heap {GC.GetGCMemoryInfo().HeapSizeBytes / 1048576} MB, LOH {GC.GetGCMemoryInfo().GenerationInfo[3].SizeAfterBytes / 1048576} MB");
        Perf("memory after the edit", MemoryUse());
        var html = Core.Markdown.MarkdownRenderer.ToHtml(view.GetText());
        var encode = System.Diagnostics.Stopwatch.StartNew();
        _ = PreviewScripts.JsString(html);
        Perf("edit: encoding the HTML for the page", $"{encode.ElapsedMilliseconds} ms ({html.Length / 1024} KB of HTML)");

        // Typing in a paragraph halfway down parses only the blocks around the edit (MarkdownSnapshot).
        var paragraph = view.TextEditor.NumberOfLines / 2;
        while (paragraph < view.TextEditor.NumberOfLines - 1 && !view.TextEditor.GetLineText(paragraph).StartsWith("Some *emphasis*", StringComparison.Ordinal)) paragraph++;
        await Task.Delay(1000); // Past the pause that follows a whole-document parse.
        stall = new UiStallMeter();
        gcPauseBefore = GC.GetTotalPauseDuration();
        stopwatch.Restart();
        editAt = System.Diagnostics.Stopwatch.GetTimestamp();
        view.TextEditor.SetLineText(paragraph, view.TextEditor.GetLineText(paragraph) + " zqxtyped");
        var typed = await WaitUntilAsync(async () =>
            (await view.Preview.EvaluateAsync("document.getElementById('content').textContent.indexOf('zqxtyped') >= 0")) == "true", TimeSpan.FromSeconds(60));
        Perf("typing: edit to preview updated", typed ? $"{stopwatch.ElapsedMilliseconds} ms" : "timed out");
        if (typed)
        {
            Perf("typing: stages after the edit", $"analysis starts {At(view.AnalysisStartedAt)}, Markdown rendered {At(view.AnalysisWorkerDoneAt)}, " +
                $"script built {At(view.Preview.ScriptBuiltAt)}, page updated {At(view.Preview.RenderDoneAt)}");
            await Task.Delay(StallWindow);
            longest = stall.Stop();
            Perf("typing: longest UI stall", $"{longest:0} ms");
            Perf("typing: Markdown parse, render", $"{view.LastMarkdownTimes.Parse.TotalMilliseconds:0} ms, {view.LastMarkdownTimes.Render.TotalMilliseconds:0} ms");
            Perf("typing: preview update sent", view.Preview.LastUpdate);
            Perf("typing: garbage collection pauses", $"{(GC.GetTotalPauseDuration() - gcPauseBefore).TotalMilliseconds:0} ms");
        }
        check("typing in a paragraph of a large document parses only around the edit", typed && view.LastAnalysisWasIncremental,
            $"line {paragraph}, shown={typed}, incremental={view.LastAnalysisWasIncremental}");

        // Typing again while the worker renders cancels that render; the preview shows the newer text.
        var cancelledBefore = view.CancelledAnalysisCount;
        var startedBefore = view.AnalysisStartedAt;
        view.TextEditor.AddLine(0, "# First rewrite");
        await WaitUntil(() => view.AnalysisStartedAt != startedBefore, TimeSpan.FromSeconds(10));
        view.TextEditor.AddLine(0, "# Second rewrite");
        var newest = await WaitUntilAsync(async () =>
            (await view.Preview.EvaluateAsync("!!document.getElementById('second-rewrite')")) == "true", TimeSpan.FromSeconds(60));
        check("an edit during a render cancels it; the preview shows the newer text", newest && view.CancelledAnalysisCount > cancelledBefore,
            $"shown={newest} cancelled={view.CancelledAnalysisCount - cancelledBefore}");

        // Previews created for tabs, with the preview on: hidden tabs need none.
        var untitled = window.NewDocument();
        await WaitUntil(() => untitled.IsLoaded, TimeSpan.FromSeconds(5));
        var other = await window.OpenFileAsync(Path.Combine(folder, "other.md"));
        window.ApplySettingsToAll();
        await WaitUntil(() => other?.Preview.IsReady == true, TimeSpan.FromSeconds(20));
        await QuietPeriod(TimeSpan.FromSeconds(1)); // For previews in other tabs, which needn't start.
        var documents = window.Documents.ToList();
        Perf("tabs with an initialized preview", $"{documents.Count(d => d.Preview.IsReady)} of {documents.Count}");

        view.TextEditor.Undo();
        await window.CloseDocumentAsync(view);
    }

    /// <summary>The process's private memory and the GC heap's committed memory, and which GC is used.</summary>
    private static string MemoryUse()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var info = GC.GetGCMemoryInfo();
        return $"private {process.PrivateMemorySize64 / 1048576} MB, GC heap {info.HeapSizeBytes / 1048576} MB, committed {info.TotalCommittedBytes / 1048576} MB " +
            $"({(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")} GC)";
    }

    /// <summary>Measures the longest gap between UI-thread ticks, which is how long the UI froze.</summary>
    private sealed class UiStallMeter
    {
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private readonly Task _loop;
        private bool _stopped;
        private double _longest;

        /// <summary>When the longest stall ended (a <see cref="System.Diagnostics.Stopwatch"/> timestamp).</summary>
        public long LongestEndedAt { get; private set; }

        public UiStallMeter() => _loop = RunAsync();

        private async Task RunAsync()
        {
            var last = _clock.Elapsed;
            while (!_stopped)
            {
                await Task.Delay(1);
                var now = _clock.Elapsed;
                if ((now - last).TotalMilliseconds > _longest)
                {
                    _longest = (now - last).TotalMilliseconds;
                    LongestEndedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                last = now;
            }
        }

        public double Stop()
        {
            _stopped = true;
            return _longest;
        }
    }

    /// <summary>The fragment of the clipboard's HTML format and its text, line breaks as "\n"; null for a format it doesn't hold.</summary>
    private static async Task<(string? Html, string? Text)> ReadClipboardHtmlAsync()
    {
        var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
        var html = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Html)
            ? Windows.ApplicationModel.DataTransfer.HtmlFormatHelper.GetStaticFragment(await content.GetHtmlFormatAsync())
            : null;
        var text = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text) ? await content.GetTextAsync() : null;
        return (html?.Replace("\r\n", "\n"), text?.Replace("\r\n", "\n"));
    }

    /// <summary>
    /// Whether HTML read back from the clipboard is <paramref name="expected"/>. Windows writes the
    /// fragment out again, with quotes left off some attribute values and characters outside the
    /// Basic Multilingual Plane as entities, so both are compared with those differences removed.
    /// </summary>
    private static bool SameHtml(string? actual, string expected)
    {
        static string Normalize(string html) => System.Net.WebUtility.HtmlDecode(html).Replace("\"", "");
        return actual is not null && Normalize(actual) == Normalize(expected);
    }

    private static string Escape(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n");

    /// <summary>Runs the highlight rule the way the editor does for the visible lines; returns the first line's first kind.</summary>
    private static (int Top, Core.Markdown.MarkdownTokenKind? Kind) VisibleFirstLineKind(TextControlBox editor)
    {
        var top = editor.GetLineFromPoint(new Windows.Foundation.Point(0, 0));
        var lines = Enumerable.Range(top, Math.Min(20, editor.NumberOfLines - top)).Select(editor.GetLineText).ToArray();
        var rule = (MarkdownHighlightRule)editor.SyntaxHighlighting.HighlightRules[0];
        var spans = rule.GetHighlights(lines, string.Join("\n", lines), "\n");
        var first = spans.FirstOrDefault(s => s.Start == 0);
        return (top, spans.Count == 0 ? null : MarkdownHighlightRule.KindOf(first.ColorLight));
    }

    /// <summary>
    /// How long the large-document timings go on measuring UI stalls after the preview has updated, to
    /// catch work that follows it (garbage collection, the page's layout). A measurement, not a wait.
    /// </summary>
    private static readonly TimeSpan StallWindow = TimeSpan.FromMilliseconds(1500);

    /// <summary>How long a ContentDialog's opening animation takes, for its picture.</summary>
    private static readonly TimeSpan DialogAnimation = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// Gives something that mustn't happen (a second run of a shortcut, a launch, a bar) time to
    /// happen. Unlike a wait for something that must happen, which uses <see cref="WaitUntil"/>, a
    /// slow machine can only make such a check pass when it shouldn't; it never makes it fail.
    /// </summary>
    private static Task QuietPeriod(TimeSpan time) => Task.Delay(time);

    /// <summary>Lays out <paramref name="element"/> and waits for the next two frames, so a picture of it shows the change.</summary>
    private static async Task RenderedAsync(UIElement element)
    {
        element.UpdateLayout();
        for (var i = 0; i < 2; i++)
        {
            var frame = new TaskCompletionSource();
            void OnRendering(object? sender, object e) => frame.TrySetResult();
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
            try
            {
                await Task.WhenAny(frame.Task, Task.Delay(1000));
            }
            finally
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
            }
        }
    }

    private static Task<bool> WaitUntil(Func<bool> condition, TimeSpan timeout) =>
        WaitUntilAsync(() => Task.FromResult(condition()), timeout);

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return true;
            await Task.Delay(100);
        }
        return false;
    }
}
