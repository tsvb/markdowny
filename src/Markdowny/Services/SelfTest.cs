using System.Text;
using Markdowny.Core.Editing;
using Markdowny.Editor;
using Markdowny.Views;
using TextControlBoxNS;

namespace Markdowny.Services;

/// <summary>
/// End-to-end checks against the real window and controls, run with
/// <c>markdowny.exe --self-test [log]</c>. Used by CI and for verifying release builds.
/// </summary>
public static class SelfTest
{
    private const string OnePixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    public static async Task<int> RunAsync(MainWindow window, string logPath)
    {
        var log = new StringBuilder();
        var failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failures++;
            log.Append(ok ? "PASS " : "FAIL ").Append(name);
            if (detail.Length > 0) log.Append(" :: ").Append(detail);
            log.AppendLine();
        }

        var folder = Path.Combine(Path.GetTempPath(), $"markdowny-selftest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            await Task.Delay(500);

            // 1. Files round-trip byte for byte (BOM + CRLF, and LF without a final newline).
            var crlfPath = Path.Combine(folder, "crlf.md");
            var crlfBytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("# Tïtle\r\n\r\n- item\r\nlast line\r\n")).ToArray();
            await File.WriteAllBytesAsync(crlfPath, crlfBytes);
            var doc = await window.OpenFileAsync(crlfPath);
            Check("open file", doc is not null);
            if (doc is null) return Finish(log, logPath, failures);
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

            // 2. Editing commands through the adapter.
            var view = window.NewDocument();
            await Task.Delay(300);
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

            editor.LoadText("Title");
            editor.SetCursorPosition(0, 2);
            view.Run(s => MarkdownFormatter.SetHeading(s, 2));
            Check("heading", editor.GetText() == "## Title", editor.GetText());

            editor.SetCursorPosition(0, 4);
            await Task.Delay(100);
            Check("caret position reported 0-based", view.Caret == new TextPos(0, 4), view.Caret.ToString());

            editor.SetCursorPosition(0, 0);
            Check("find", editor.BeginSearch("Title", false, true) == SearchResult.Found);
            editor.EndSearch();

            // Highlighting: scrolled into a long code block, its opening fence is out of view.
            // (A fresh tab: in the self-test, the tab used above isn't drawn, so it can't scroll.)
            var codeView = window.NewDocument();
            await Task.Delay(500);
            var codeEditor = codeView.TextEditor;
            var code = Enumerable.Range(0, 200).Select(i => $"**not bold** {i}");
            codeEditor.LoadText(string.Join("\n", ["# Code", "```", .. code, "```", "after *it*"]));
            codeEditor.LineEnding = LineEnding.LF;
            foreach (var wrap in new[] { true, false })
            {
                codeEditor.WordWrap = wrap;
                await Task.Delay(300);
                codeEditor.ScrollLineToCenter(150);
                await WaitUntil(() => codeEditor.GetLineFromPoint(new Windows.Foundation.Point(0, 0)) > 50, TimeSpan.FromSeconds(3));
                var (top, kind) = VisibleFirstLineKind(codeEditor);
                Check($"highlighting: code block scrolled past its fence (wrap {wrap})", top > 50 && kind == Core.Markdown.MarkdownTokenKind.Code, $"top {top}, {kind}");
            }
            codeEditor.SetLineText(1, "not a fence");
            var (topAfter, kindAfter) = VisibleFirstLineKind(codeEditor);
            Check("highlighting: removing the fence updates lines below", kindAfter == Core.Markdown.MarkdownTokenKind.Syntax, $"top {topAfter}, {kindAfter}");
            await window.CloseDocumentAsync(codeView);

            // 3. Outline and preview.
            var markdownPath = Path.Combine(folder, "preview.md");
            await File.WriteAllBytesAsync(Path.Combine(folder, "pixel.png"), Convert.FromBase64String(OnePixelPng));
            await File.WriteAllTextAsync(markdownPath,
                "# Preview test\n\n![pixel](pixel.png)\n\n<img src=\"missing.png\" onerror=\"document.title='script-ran'\">\n\n## Second\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n[other](other.md)\n");
            await File.WriteAllTextAsync(Path.Combine(folder, "other.md"), "# Other\n");
            var previewDoc = (await window.OpenFileAsync(markdownPath))!;
            App.Settings.ShowOutline = true;
            App.Settings.ShowPreview = true;
            window.ApplySettingsToAll();

            var ready = await WaitUntil(() => previewDoc.Preview.IsReady, TimeSpan.FromSeconds(20));
            Check("preview initializes WebView2", ready);
            await Task.Delay(800);
            Check("outline lists headings", previewDoc.Outline.Count == 2, string.Join(" | ", previewDoc.Outline.Select(o => $"{o.Level}:{o.Title}@{o.Line}")));
            if (ready)
            {
                var hasContent = await WaitUntilAsync(async () => await previewDoc.Preview.EvaluateAsync("document.querySelectorAll('#content h1, #content table').length") == "2", TimeSpan.FromSeconds(5));
                Check("preview renders heading and table", hasContent);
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

                await previewDoc.Preview.EvaluateAsync("document.querySelector('a[href=\"other.md\"]').click()");
                var opened = await WaitUntil(() => window.Documents.Any(d => d.DisplayName == "other.md"), TimeSpan.FromSeconds(5));
                Check("relative .md link opens in a new tab", opened);
                if (opened)
                {
                    var other = window.Documents.First(d => d.DisplayName == "other.md");
                    var closed = await window.CloseDocumentAsync(other);
                    await Task.Delay(300);
                    Check("closing a tab releases it", closed && !window.Documents.Contains(other));
                }
            }

            // Ctrl+click on links in the editor (the click itself places the caret; this starts from there).
            var linkLine = Enumerable.Range(0, previewDoc.TextEditor.NumberOfLines).First(i => previewDoc.TextEditor.GetLineText(i).StartsWith("[other]"));
            Check("editor finds the link under the caret", previewDoc.OpenLinkAt(new TextPos(linkLine, 3)) == "other.md");
            var linkOpened = await WaitUntil(() => window.Documents.Any(d => d.DisplayName == "other.md"), TimeSpan.FromSeconds(5));
            Check("editor link to a .md file opens it in a tab", linkOpened);
            if (linkOpened) await window.CloseDocumentAsync(window.Documents.First(d => d.DisplayName == "other.md"));
            var jumpView = window.NewDocument();
            jumpView.TextEditor.LoadText("# Top\n\n[down](#second-part)\n\n## Second part\n");
            jumpView.OpenLinkAt(new TextPos(2, 2));
            Check("editor #heading link moves to the heading", jumpView.Caret.Line == 4, jumpView.Caret.ToString());
            // Closed right away, before the tab is shown: this used to crash the app.
            await window.CloseDocumentAsync(jumpView);
            await Task.Delay(500);
            Check("tab closed right after opening is released", !window.Documents.Contains(jumpView));

            // 3b. A document from someone else can't make the preview reach other computers or open
            // the browser by itself. (localhost stands in for a remote host.)
            var hostilePath = Path.Combine(folder, "hostile.md");
            await File.WriteAllTextAsync(hostilePath,
                "# Hostile\n\n![unc](https://doc.markdowny/UNC/localhost/markdowny-selftest-share/a.png)\n\n" +
                "![relative unc](" + string.Concat(Enumerable.Repeat("../", 16)) + "UNC/localhost/markdowny-selftest-share/b.png)\n\n" +
                "<meta http-equiv=\"refresh\" content=\"0;url=https://example.invalid/\">\n");
            var launchesBefore = ExternalLinks.RequestCount;
            var probes = new System.Collections.Concurrent.ConcurrentQueue<string>();
            PreviewHost.ProbedPaths = probes;
            var hostile = (await window.OpenFileAsync(hostilePath))!;
            if (await WaitUntil(() => hostile.Preview.IsReady, TimeSpan.FromSeconds(20)))
            {
                await WaitUntilAsync(async () => await hostile.Preview.EvaluateAsync("document.querySelectorAll('#content h1').length") == "1", TimeSpan.FromSeconds(5));
                await Task.Delay(1500);
                var uncProbes = probes.Where(p => p.StartsWith(@"\\", StringComparison.Ordinal)).ToList();
                Check("preview doesn't look up UNC paths a document names", uncProbes.Count == 0, string.Join(" | ", uncProbes));
                Check("meta refresh in a document opens nothing", ExternalLinks.RequestCount == launchesBefore, $"{ExternalLinks.RequestCount - launchesBefore} launch requests");
                var metas = await hostile.Preview.EvaluateAsync("document.querySelectorAll('#content meta').length");
                Check("meta elements are removed from previewed content", metas == "0", metas);
            }
            else
            {
                Check("hostile document preview initializes", false);
            }
            PreviewHost.ProbedPaths = null;
            await window.CloseDocumentAsync(hostile);

            // 4. Dirty tracking and settings persistence.
            previewDoc.TextEditor.AddLine(0, "changed");
            await Task.Delay(600);
            Check("edit marks document dirty", previewDoc.IsDirty);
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

            // Saving a file another program holds open fails without damaging it or leaving a temporary file.
            var lockedPath = Path.Combine(folder, "locked.md");
            await File.WriteAllTextAsync(lockedPath, "# Locked\n");
            var lockedDoc = (await window.OpenFileAsync(lockedPath))!;
            lockedDoc.TextEditor.AddLine(0, "edit");
            await Task.Delay(100);
            bool lockedSaved;
            using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                lockedSaved = await window.SaveAsync(lockedDoc);
            }
            await Task.Delay(1200);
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
            await Task.Delay(100);
            var bothSaved = await Task.WhenAll(window.SaveAsync(overlapDoc), window.SaveAsync(overlapDoc));
            await Task.Delay(1200);
            var overlapText = await File.ReadAllTextAsync(overlapPath);
            Check("two saves at once both succeed without a changed-on-disk bar",
                bothSaved.All(ok => ok) && overlapText == "both\n# Overlap\n" && !overlapDoc.IsDirty && !overlapDoc.HasDiskConflict && Directory.GetFiles(folder, "~*").Length == 0,
                $"{Escape(overlapText)} dirty={overlapDoc.IsDirty} bar={overlapDoc.HasDiskConflict}");
            await window.CloseDocumentAsync(overlapDoc);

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

                autoDoc.TextEditor.AddLine(0, "mine");
                await File.WriteAllTextAsync(autoPath, "# Theirs\n");
                var barShown = await WaitUntil(() => autoDoc.HasDiskConflict, TimeSpan.FromSeconds(3));
                await Task.Delay(3000); // Past the auto-save pause.
                autoText = await File.ReadAllTextAsync(autoPath);
                Check("auto-save doesn't overwrite a file changed on disk", barShown && autoText == "# Theirs\n" && autoDoc.IsDirty,
                    $"{Escape(autoText)} dirty={autoDoc.IsDirty} bar={barShown}");

                // Closing the bar keeps the user's version: auto-save goes on, and the bar stays closed.
                await autoDoc.KeepMyVersionAsync();
                autoDoc.TextEditor.AddLine(0, "kept");
                var keptSaved = await WaitUntil(() => !autoDoc.IsDirty, TimeSpan.FromSeconds(6));
                await Task.Delay(1000);
                autoText = await File.ReadAllTextAsync(autoPath);
                Check("after keeping my version, auto-save writes it", keptSaved && autoText.StartsWith("kept\nmine\n") && !autoDoc.HasDiskConflict,
                    $"{Escape(autoText)} bar={autoDoc.HasDiskConflict}");

                // Auto-save checks the disk itself, in case it comes before the watcher reacts.
                autoDoc.TextEditor.AddLine(0, "again");
                await File.WriteAllTextAsync(autoPath, "# Theirs again\n");
                Check("auto-save sees a change on disk before writing", !await autoDoc.DiskMatchesSavedAsync());
                await Task.Delay(3000);
                autoText = await File.ReadAllTextAsync(autoPath);
                Check("and leaves that change alone", autoText == "# Theirs again\n", Escape(autoText));
                await window.CloseDocumentAsync(autoDoc);
            }
            finally
            {
                App.Settings.AutoSave = false;
            }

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
            await Task.Delay(1500);
            Check("files opened in a row: only the selected tab creates a preview", lastReady && burst.Count(b => b.Preview.IsReady) == 1,
                string.Join(" ", burst.Select(b => $"{b.DisplayName}={b.Preview.IsReady}")));
            foreach (var b in burst) await window.CloseDocumentAsync(b);

            // 5. Timings with a large document: logged for comparison between builds, not checked.
            await MeasureLargeDocumentAsync(window, folder, log);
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

    private static int Finish(StringBuilder log, string logPath, int failures)
    {
        log.AppendLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
        File.WriteAllText(logPath, log.ToString());
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// Opens a ~2 MB document with 50 images, then edits it, and logs how long the UI thread was
    /// blocked, how long the preview took, and how many image requests each render made.
    /// </summary>
    private static async Task MeasureLargeDocumentAsync(MainWindow window, string folder, StringBuilder log)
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

        var requestsBefore = PreviewHost.ResourceRequestCount;
        var stall = new UiStallMeter();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var view = (await window.OpenFileAsync(path))!;
        Perf("open (OpenFileAsync)", $"{stopwatch.ElapsedMilliseconds} ms");
        var shown = await WaitUntilAsync(async () => view.Preview.IsReady &&
            (await view.Preview.EvaluateAsync($"!!document.getElementById('{lastHeadingId}')")) == "true", TimeSpan.FromSeconds(60));
        Perf("open to preview complete", shown ? $"{stopwatch.ElapsedMilliseconds} ms" : "timed out");
        if (!shown) return;
        await Task.Delay(1500);
        Perf("open: longest UI stall", $"{stall.Stop():0} ms");
        Perf("open: image requests", $"{PreviewHost.ResourceRequestCount - requestsBefore}");

        // An edit at the top re-renders the whole document.
        requestsBefore = PreviewHost.ResourceRequestCount;
        var gcPauseBefore = GC.GetTotalPauseDuration();
        var gen2Before = GC.CollectionCount(2);
        stall = new UiStallMeter();
        stopwatch.Restart();
        view.TextEditor.AddLine(0, "# Edited marker");
        Perf("edit: the editor's own change", $"{stopwatch.ElapsedMilliseconds} ms");
        var updated = await WaitUntilAsync(async () =>
            (await view.Preview.EvaluateAsync("!!document.getElementById('edited-marker')")) == "true", TimeSpan.FromSeconds(60));
        Perf("edit to preview updated", updated ? $"{stopwatch.ElapsedMilliseconds} ms" : "timed out");
        if (!updated) return;
        await Task.Delay(1500);
        Perf("edit: longest UI stall", $"{stall.Stop():0} ms");
        Perf("edit: analysis time on the UI thread", $"{view.LastAnalysisUiTime.TotalMilliseconds:0} ms");
        Perf("edit: preview content update", $"{view.Preview.LastRenderTime.TotalMilliseconds:0} ms");
        Perf("edit: image requests", $"{PreviewHost.ResourceRequestCount - requestsBefore}");
        Perf("edit: garbage collection pauses", $"{(GC.GetTotalPauseDuration() - gcPauseBefore).TotalMilliseconds:0} ms, {GC.CollectionCount(2) - gen2Before} full collections");
        var html = Core.Markdown.MarkdownRenderer.ToHtml(view.GetText());
        var encode = System.Diagnostics.Stopwatch.StartNew();
        _ = PreviewHost.JsString(html);
        Perf("edit: encoding the HTML for the page", $"{encode.ElapsedMilliseconds} ms ({html.Length / 1024} KB of HTML)");

        // Previews created for tabs, with the preview on: hidden tabs need none.
        window.NewDocument();
        await Task.Delay(300);
        await window.OpenFileAsync(Path.Combine(folder, "other.md"));
        window.ApplySettingsToAll();
        await Task.Delay(2000);
        var documents = window.Documents.ToList();
        Perf("tabs with an initialized preview", $"{documents.Count(d => d.Preview.IsReady)} of {documents.Count}");

        view.TextEditor.Undo();
        await window.CloseDocumentAsync(view);
    }

    /// <summary>Measures the longest gap between UI-thread ticks, which is how long the UI froze.</summary>
    private sealed class UiStallMeter
    {
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private readonly Task _loop;
        private bool _stopped;
        private double _longest;

        public UiStallMeter() => _loop = RunAsync();

        private async Task RunAsync()
        {
            var last = _clock.Elapsed;
            while (!_stopped)
            {
                await Task.Delay(1);
                var now = _clock.Elapsed;
                _longest = Math.Max(_longest, (now - last).TotalMilliseconds);
                last = now;
            }
        }

        public double Stop()
        {
            _stopped = true;
            return _longest;
        }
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
