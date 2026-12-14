using System.Text;
using Markdowny.Core.Documents;
using Markdowny.Core.Editing;
using Markdowny.Core.Markdown;
using Markdowny.Core.Settings;
using Markdowny.Services;
using Markdowny.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace Markdowny;

/// <summary>The main window: menus, document tabs, status bar, and keyboard shortcuts.</summary>
public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private bool _closeConfirmed;
    private bool _closePending;
    /// <summary>The last <see cref="RestoreSessionAsync"/>; closing waits for it.</summary>
    private Task _restoring = Task.CompletedTask;
    /// <summary>
    /// Saves the session a few seconds after a tab changes, so unsaved work comes back after a crash
    /// (see <see cref="ScheduleSessionSave"/>). Started from the first change, not restarted by later
    /// ones, so steady typing is saved every few seconds too.
    /// </summary>
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    /// <summary>The last session has been restored: saving now can't lose any of it.</summary>
    private bool _sessionReady;
    /// <summary>One session save at a time: each deletes the files the one before it named.</summary>
    private readonly SemaphoreSlim _sessionLock = new(1, 1);
    /// <summary>WinUI shows one ContentDialog at a time; dialogs asked for meanwhile wait their turn (see <see cref="ShowDialogAsync"/>).</summary>
    private readonly SemaphoreSlim _dialogTurn = new(1, 1);
    private ContentDialog? _openDialog;
    /// <summary>Files being opened now, by full path (see <see cref="OpenFileAsync"/>).</summary>
    private readonly Dictionary<string, Task<DocumentView?>> _opening = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        AppWindow.Resize(new SizeInt32(Math.Max(480, settings.WindowWidth), Math.Max(360, settings.WindowHeight)));
        AppWindow.Closing += AppWindow_Closing;
        _sessionTimer.Tick += (_, _) =>
        {
            _sessionTimer.Stop();
            SafeAsync.Run(SaveSessionAsync);
        };
        Activated += MainWindow_Activated;
        SafeAsync.Failed += OnHandlerFailed;

        SyncViewToggles();
        ApplyTheme();
        RebuildRecentMenu();
    }

    /// <summary>Shows <paramref name="view"/>'s tab (used by the self-test).</summary>
    internal void Select(DocumentView view) =>
        Tabs.SelectedItem = Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => ReferenceEquals(t.Content, view)) ?? Tabs.SelectedItem;

    public IEnumerable<DocumentView> Documents => Tabs.TabItems.OfType<TabViewItem>().Select(t => (DocumentView)t.Content);

    public DocumentView? ActiveDocument => (Tabs.SelectedItem as TabViewItem)?.Content as DocumentView;

    /// <summary>A message about a failed handler is open (see <see cref="OnHandlerFailed"/>).</summary>
    private bool _failureShown;

    /// <summary>Set by the self-test so no dialog ever waits for input.</summary>
    public bool SuppressDialogs { get; set; }

    // ---------- Documents and tabs ----------

    /// <summary>
    /// Opens a new Untitled tab, named <paramref name="untitledName"/> if no open tab uses that name
    /// (an Untitled tab from the last session), else the next free "Untitled" name.
    /// </summary>
    public DocumentView NewDocument(string? untitledName = null)
    {
        var name = untitledName is not null && !Documents.Any(d => d.FilePath is null && d.UntitledName == untitledName)
            ? untitledName
            : NextUntitledName();
        var view = new DocumentView(_settings, name);
        // No icon: every tab is a Markdown file, so the name alone tells them apart.
        var tab = new TabViewItem { Content = view };
        view.StateChanged += (_, _) =>
        {
            UpdateTab(tab, view);
            ScheduleSessionSave();
        };
        view.Edited += (_, _) => ScheduleSessionSave();
        view.StatusChanged += (_, _) =>
        {
            if (view == ActiveDocument) UpdateStatus();
        };
        view.AutoSaveRequested += (_, _) => SafeAsync.Run(() => AutoSaveAsync(view));
        view.LocalLinkClicked += (_, path) => SafeAsync.Run(() => OpenLocalLinkAsync(path));
        view.BlockedLinkClicked += (_, path) => SafeAsync.Run(() => ShowMessageAsync("Link not opened",
            "markdowny only follows links to files on this computer or on the same network share as the document. " +
            $"This link points somewhere else:\n\n{path}\n\nIf you trust it, open it from File Explorer."));
        view.ApplyTheme(Root.RequestedTheme);

        Tabs.TabItems.Add(tab);
        SelectTab(tab);
        UpdateTab(tab, view);
        view.Loaded += (_, _) => view.FocusEditor();
        ScheduleSessionSave();
        return view;
    }

    public async Task OpenStartupFilesAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths) await OpenFileAsync(path);
        if (Tabs.TabItems.Count == 0) NewDocument();
    }

    /// <summary>
    /// Files another markdowny was started with (from File Explorer, say) open here, in tabs, and
    /// the window comes to the front. Refused while the window is closing: that markdowny then waits,
    /// and opens its own window once this one has closed.
    /// </summary>
    internal bool OpenFromOtherInstance(IReadOnlyList<string> paths)
    {
        if (_closePending || _closeConfirmed) return false;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Activate();
        SafeAsync.Run(() => OpenStartupFilesAsync(paths));
        return true;
    }

    /// <summary>"Untitled", then "Untitled 2", and so on: the first name no open untitled tab uses.</summary>
    private string NextUntitledName()
    {
        var used = Documents.Where(d => d.FilePath is null).Select(d => d.UntitledName).ToHashSet();
        if (!used.Contains("Untitled")) return "Untitled";
        var n = 2;
        while (used.Contains($"Untitled {n}")) n++;
        return $"Untitled {n}";
    }

    /// <summary>
    /// Opens a file in a tab, or selects the tab that has it open. <paramref name="restoring"/>: a file
    /// from the last session, already opened once, opens without the large or binary file question and
    /// leaves the recent files as they are.
    /// </summary>
    public async Task<DocumentView?> OpenFileAsync(string path, bool restoring = false)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            await ShowMessageAsync("Couldn't open the file", ex.Message);
            return null;
        }

        if (SelectOpenTab(fullPath) is { } open) return open;
        // Already being opened (the same file dropped twice, or a recent file clicked twice in a
        // row): its tab has no file path until the file is read, so wait for that open instead.
        if (_opening.TryGetValue(fullPath, out var pending)) return await pending;
        var opening = OpenInTabAsync(fullPath, restoring);
        _opening[fullPath] = opening;
        try
        {
            return await opening;
        }
        finally
        {
            _opening.Remove(fullPath);
        }
    }

    /// <summary>Asks first if the file looks large or binary, then opens it in a new tab (or the pristine one).</summary>
    private async Task<DocumentView?> OpenInTabAsync(string fullPath, bool restoring)
    {
        if (!restoring && !await ConfirmOpenAsync(fullPath)) return null;

        var reused = ActiveDocument is { IsPristine: true } ? ActiveDocument : null;
        var view = reused ?? NewDocument();
        try
        {
            while (!await view.LoadAsync(fullPath))
            {
                // Typed in while the file was read: that text stays in its tab, and the file opens in a new one.
                reused = null;
                view = NewDocument();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (reused is null) RemoveTab(view);
            _settings.RecentFiles.RemoveAll(p => string.Equals(p, fullPath, StringComparison.OrdinalIgnoreCase));
            RebuildRecentMenu();
            await ShowMessageAsync("Couldn't open the file", ex.Message);
            return null;
        }

        if (!restoring) RecordRecentFile(fullPath);
        UpdateStatus();
        return view;
    }

    // ---------- Session ----------

    /// <summary>
    /// Opens the tabs that were open when markdowny last closed, in their order, with any changes that
    /// weren't saved and any Untitled tabs (hot exit), and selects the one that was selected. For a file
    /// that can't be found now, asks whether to keep the copy kept at closing (in a tab that saves to the
    /// file's old path) or let it go. Nothing, if reopening files is turned off. Closing the window
    /// meanwhile waits for it to finish (see <see cref="CloseWindowAsync"/>). Once it has finished, the
    /// session is saved every few seconds while tabs change.
    /// </summary>
    public Task RestoreSessionAsync()
    {
        var restoring = RestoreSessionCoreAsync();
        _restoring = restoring;
        return restoring;
    }

    private async Task RestoreSessionCoreAsync()
    {
        await RestoreTabsAsync();
        // Not if restoring failed: saving now would forget what wasn't restored. Closing saves anyway.
        _sessionReady = true;
        ScheduleSessionSave();
    }

    private async Task RestoreTabsAsync()
    {
        if (App.Session is not { } store || !_settings.ReopenFiles) return;
        var session = await Task.Run(store.Load);
        if (session.Files.Count == 0) return;

        // Looked for all at once, off the UI thread: a file on a drive that is gone can take seconds.
        var found = await Task.WhenAll(session.Files.Select(f => f.Path is { } path ? Task.Run(() => File.Exists(path)) : Task.FromResult(false)));
        var copies = await Task.WhenAll(session.Files.Select((f, i) => f.Path is null || found[i] ? Task.FromResult<byte[]?>(null) : Task.Run(() => store.ReadCopy(f))));
        var unsaved = await Task.WhenAll(session.Files.Select(f => f.Unsaved is null ? Task.FromResult<string?>(null) : Task.Run(() => store.ReadUnsaved(f))));
        var missing = Enumerable.Range(0, session.Files.Count).Where(i => session.Files[i].Path is not null && !found[i]).ToList();
        var keep = missing.Count == 0 || await ConfirmKeepCopiesAsync(
            missing.Select(i => session.Files[i]).ToList(),
            missing.Select(i => copies[i] is not null || unsaved[i] is not null).ToList());

        DocumentView? selected = null;
        for (var i = 0; i < session.Files.Count; i++)
        {
            var file = session.Files[i];
            var text = unsaved[i];
            DocumentView? view = null;
            if (file.Path is null)
            {
                if (!string.IsNullOrEmpty(text))
                {
                    view = ActiveDocument is { IsPristine: true } pristine ? pristine : NewDocument(file.UntitledName);
                    view.RestoreUnsaved(text, file.LineEnding, null);
                }
            }
            else if (found[i] || Documents.Any(d => SamePath(d, file.Path)))
            {
                // Opened by another markdowny meanwhile (from File Explorer, say), it is found here and
                // not selected in passing.
                view = Documents.FirstOrDefault(d => SamePath(d, file.Path)) ?? await OpenFileAsync(file.Path, restoring: true);
                // Never over changes made in the tab since (typed into while loading, or after another
                // markdowny opened it).
                if (view is { IsDirty: false, IsClosed: false } && text is not null) view.RestoreUnsaved(text, file.LineEnding, file.SavedHash);
            }
            else if (keep && (copies[i] is not null || text is not null))
            {
                view = ActiveDocument is { IsPristine: true } pristine ? pristine : NewDocument();
                view.LoadCopy(copies[i] ?? [], file.Path);
                if (text is not null) view.RestoreUnsaved(text, file.LineEnding, null);
            }
            // A file let go is left out of the next session save, which deletes its copy.
            if (i == session.Selected) selected = view;
        }
        if (selected is not null && !selected.IsClosed
            && Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => ReferenceEquals(t.Content, selected)) is { } tab)
        {
            SelectTab(tab);
        }
        UpdateStatus();
    }

    private static bool SamePath(DocumentView view, string path) =>
        string.Equals(view.FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Says which files from the last session can't be found, and asks whether to keep the copies
    /// kept at closing (<paramref name="hasCopy"/> says which have one). Keeping is the default (also
    /// when dialogs are suppressed): nothing is lost unless the user says so.
    /// </summary>
    private async Task<bool> ConfirmKeepCopiesAsync(IReadOnlyList<SessionFile> missing, IReadOnlyList<bool> hasCopy)
    {
        var withCopy = missing.Where((_, i) => hasCopy[i]).Select(f => f.Path!).ToList();
        if (SuppressDialogs) return true;

        static string List(IEnumerable<string> paths) => string.Join("\n", paths.Select(p => $"• {p}"));
        var notFound = missing.Count == 1
            ? $"{Path.GetFileName(missing[0].Path)} was open when markdowny last closed, but it can't be found now. It may have been deleted or moved, or be on a drive that isn't connected.\n\n{missing[0].Path}"
            : $"These files were open when markdowny last closed, but they can't be found now. They may have been deleted or moved, or be on a drive that isn't connected.\n\n{List(missing.Select(f => f.Path!))}";
        if (withCopy.Count == 0)
        {
            await ShowMessageAsync(missing.Count == 1 ? "File not found" : "Files not found", notFound);
            return false;
        }

        var question = withCopy.Count == missing.Count
            ? (withCopy.Count == 1 ? "Keep the copy markdowny kept when it closed? You can then save it again." : "Keep the copies markdowny kept when it closed? You can then save them again.")
            : $"markdowny kept copies of these when it closed:\n\n{List(withCopy)}\n\nKeep them? You can then save them again. There is no copy of the others.";
        var dialog = new ContentDialog
        {
            Title = missing.Count == 1 ? "File not found" : "Files not found",
            Content = new ScrollViewer
            {
                MaxHeight = 360,
                Content = new TextBlock { Text = $"{notFound}\n\n{question}", TextWrapping = TextWrapping.Wrap },
            },
            PrimaryButtonText = withCopy.Count == 1 ? "Keep copy" : "Keep copies",
            SecondaryButtonText = "Don't keep",
            DefaultButton = ContentDialogButton.Primary,
        };
        // Only "Don't keep" lets the copies go; Escape keeps them.
        return await ShowDialogAsync(dialog) != ContentDialogResult.Secondary;
    }

    /// <summary>
    /// Saves the session a few seconds from now (see <see cref="_sessionTimer"/>): once the last
    /// session is restored, while reopening files is on, and not while the window closes (closing
    /// saves it itself).
    /// </summary>
    private void ScheduleSessionSave()
    {
        if (!_sessionReady || !_settings.ReopenFiles || _closePending || _closeConfirmed || _sessionTimer.IsEnabled) return;
        _sessionTimer.Start();
    }

    /// <summary>
    /// Remembers every open tab, so the next start opens them again: each file with a copy of its saved
    /// text, and any tab with unsaved changes (an Untitled one included) with its text. An empty Untitled
    /// tab isn't remembered. With reopening files turned off, forgets the last session and its copies
    /// instead. Returns false if the session couldn't be written.
    /// </summary>
    internal async Task<bool> SaveSessionAsync()
    {
        if (App.Session is not { } store) return false;
        await _sessionLock.WaitAsync();
        try
        {
            _sessionTimer.Stop();
            if (!_settings.ReopenFiles)
            {
                await Task.Run(store.Clear);
                return true;
            }
            var entries = new List<SessionEntry>();
            var selected = -1;
            foreach (var view in Documents.ToList())
            {
                if (view.IsClosed) continue;
                var unsaved = view.IsDirty ? view.GetText() : null;
                SessionEntry entry;
                if (view.FilePath is null)
                {
                    if (string.IsNullOrEmpty(unsaved)) continue;
                    entry = new SessionEntry(null, null) { UntitledName = view.UntitledName, Unsaved = unsaved, LineEnding = view.LineEnding };
                }
                else
                {
                    entry = new SessionEntry(view.FilePath, view.GetSavedCopy()) { Unsaved = unsaved, SavedHash = view.SavedHash, LineEnding = view.LineEnding };
                }
                if (view == ActiveDocument) selected = entries.Count;
                entries.Add(entry);
            }
            return await Task.Run(() => store.Save(entries, selected));
        }
        finally
        {
            _sessionLock.Release();
        }
    }

    /// <summary>
    /// Selects a tab. While several tabs are added at once (one file each from several markdowny
    /// processes started together by File Explorer), TabView can refuse a tab added a moment ago with
    /// "The parameter is incorrect". The tab is then selected once TabView has caught up; if it still
    /// refuses, the tab stays open and unselected rather than the file failing to open.
    /// </summary>
    private void SelectTab(TabViewItem tab)
    {
        try
        {
            Tabs.SelectedItem = tab;
        }
        catch (ArgumentException)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!Tabs.TabItems.Contains(tab)) return;
                try
                {
                    Tabs.SelectedItem = tab;
                }
                catch (ArgumentException)
                {
                    // Left unselected: the user can still click it.
                }
            });
        }
    }

    /// <summary>Selects the tab that has this file open, if any, and returns its document.</summary>
    private DocumentView? SelectOpenTab(string fullPath)
    {
        var tab = Tabs.TabItems.OfType<TabViewItem>()
            .FirstOrDefault(t => string.Equals(((DocumentView)t.Content).FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
        if (tab is null) return null;
        SelectTab(tab);
        return (DocumentView)tab.Content;
    }

    /// <summary>Puts a file at the top of the recent files; saves the settings only if that changed them.</summary>
    private void RecordRecentFile(string path)
    {
        if (!_settings.AddRecentFile(path)) return;
        App.SaveSettings();
        RebuildRecentMenu();
    }

    /// <summary>
    /// Saves a document that has a file, after a pause in typing or when the window loses focus. It
    /// waits for a save already running, never overwrites changes another program made (the
    /// changed-on-disk bar asks instead), and shows no dialog if the save fails: the tab stays unsaved.
    /// </summary>
    private async Task AutoSaveAsync(DocumentView view)
    {
        try
        {
            await AutoSaveCoreAsync(view);
        }
        finally
        {
            view.AutoSavesFinished++;
        }
    }

    private async Task AutoSaveCoreAsync(DocumentView view)
    {
        if (!view.IsDirty || view.FilePath is null) return;
        if (view.IsSaving)
        {
            view.RestartAutoSave();
            return;
        }
        if (view.HasDiskConflict) return;
        if (!await view.DiskMatchesSavedAsync())
        {
            // Changed on disk: the bar is open now and asks. Otherwise the file couldn't be read.
            if (!view.HasDiskConflict)
            {
                SetAutoSaveProblem(view, "Auto-save couldn't read the file to check it for changes; another program may have it open. It tries again after your next pause in typing.");
            }
            return;
        }
        // The tab may have been closed, or its changes undone, while the file was being read.
        if (view.IsClosed || !view.IsDirty) return;
        await SaveAsync(view, quiet: true);
    }

    public async Task<bool> SaveAsync(DocumentView view, bool saveAs = false, bool quiet = false)
    {
        var path = view.FilePath;
        if (saveAs || path is null)
        {
            var picker = new FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = view.FilePath is null ? view.UntitledName : Path.GetFileNameWithoutExtension(view.FilePath),
                DefaultFileExtension = ".md",
            };
            picker.FileTypeChoices.Add("Markdown", [".md", ".markdown"]);
            picker.FileTypeChoices.Add("Text", [".txt"]);
            var result = await picker.PickSaveFileAsync();
            if (result is null) return false;
            path = result.Path;

            // Two tabs on one file would each save over the other's changes.
            var other = Documents.FirstOrDefault(d => d != view && string.Equals(d.FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            if (other is not null)
            {
                await ShowMessageAsync("Couldn't save the file",
                    $"{other.DisplayName} is open in another tab. Close that tab first, or save under another name.");
                return false;
            }
        }

        // A save the user starts asks before overwriting changes another program made; auto-save
        // has already checked (see AutoSaveAsync), and Save as overwrites the file the user picked.
        Func<Task<bool>>? confirmOverwrite = quiet || saveAs ? null : () => ConfirmOverwriteAsync(view);
        try
        {
            try
            {
                if (!await view.SaveAsync(path, confirmOverwrite)) return false;
            }
            catch (UnencodableTextException ex) when (!quiet)
            {
                if (!await ConfirmConvertToUtf8Async(view, ex)) return false;
                view.ConvertToUtf8();
                await view.SaveAsync(path); // The disk was checked (and any overwrite confirmed) above.
            }
        }
        catch (UnencodableTextException ex)
        {
            // Auto-save never changes a file's encoding on its own: the tab stays unsaved, and the
            // next save the user starts (or closing the tab) asks.
            SetAutoSaveProblem(view, $"{ex.EncodingName} can't store \"{ex.Character}\" and possibly other characters you added. Press Ctrl+S to save the file as UTF-8.");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (quiet)
            {
                SetAutoSaveProblem(view, $"{ex.Message} Auto-save tries again after your next pause in typing.");
            }
            else
            {
                await ShowMessageAsync("Couldn't save the file", ex.Message);
            }
            return false;
        }

        view.AutoSaveProblem = null;
        RecordRecentFile(path);
        UpdateStatus();
        return true;
    }

    /// <summary>Shows in the status bar why an auto-save didn't save (the tab's dot alone is easy to miss).</summary>
    private void SetAutoSaveProblem(DocumentView view, string problem)
    {
        view.AutoSaveProblem = problem;
        if (view == ActiveDocument) UpdateStatus();
    }

    /// <summary>
    /// Asks whether to overwrite a file another program changed since it was opened or saved.
    /// Returns false if the user cancels, and when dialogs are suppressed (nothing is overwritten then).
    /// </summary>
    private async Task<bool> ConfirmOverwriteAsync(DocumentView view)
    {
        if (SuppressDialogs) return false;
        var dialog = new ContentDialog
        {
            Title = "File changed on disk",
            Content = $"Another program changed {view.DisplayName} since you opened or last saved it. " +
                "Overwrite it with your version? Their changes will be lost.",
            PrimaryButtonText = "Overwrite",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>
    /// Closes a document's tab, asking to save unsaved changes, or a file that was deleted or moved
    /// on disk. Returns false if canceled.
    /// </summary>
    public Task<bool> CloseDocumentAsync(DocumentView view) =>
        CloseTabAsync(Tabs.TabItems.OfType<TabViewItem>().First(t => ReferenceEquals(t.Content, view)));

    private async Task<bool> CloseTabAsync(TabViewItem tab)
    {
        var view = (DocumentView)tab.Content;
        var fileMissing = await view.IsFileMissingAsync();
        if (view.IsClosed) return true; // Closed by another request while the disk was checked.
        if ((view.IsDirty || fileMissing) && !await ConfirmSaveAsync(view, fileMissing)) return false;
        RemoveTab(view);
        if (Tabs.TabItems.Count == 0) NewDocument();
        return true;
    }

    private void RemoveTab(DocumentView view)
    {
        var tab = Tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => ReferenceEquals(t.Content, view));
        if (tab is null) return;
        view.Close();
        Tabs.TabItems.Remove(tab);
        ScheduleSessionSave();
    }

    /// <summary>
    /// Markdown files linked from the preview open in a tab. Other local files are shown in
    /// File Explorer rather than run, so a link in a document can't start a program.
    /// </summary>
    private async Task OpenLocalLinkAsync(string path)
    {
        if (File.Exists(path) && DocumentFile.IsMarkdownFile(path))
        {
            await OpenFileAsync(path);
        }
        else if (File.Exists(path) || Directory.Exists(path))
        {
            // The full path, so an explorer.exe in the app or current folder is never the one started.
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using var process = System.Diagnostics.Process.Start(explorer, $"/select,\"{path}\"");
        }
    }

    /// <summary>Asks before opening a file that is very large or doesn't look like text. Returns false if the user cancels.</summary>
    private async Task<bool> ConfirmOpenAsync(string path)
    {
        long length;
        var start = new byte[DocumentFile.SniffBytes];
        int read;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, useAsync: true);
            length = stream.Length;
            read = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // Opening reports the error.
        }

        var name = Path.GetFileName(path);
        var reason = DocumentFile.LooksBinary(start.AsSpan(0, read))
            ? $"{name} doesn't look like a text file."
            : length > DocumentFile.LargeFileBytes
                ? $"{name} is {length / (1024 * 1024)} MB. Large files can make editing and the preview slow."
                : null;
        if (reason is null || SuppressDialogs) return true;
        var dialog = new ContentDialog
        {
            Title = "Open this file?",
            Content = $"{reason} Open it anyway?",
            PrimaryButtonText = "Open",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>
    /// Asks whether to save a document as UTF-8 because its encoding can't store some of the text.
    /// Returns false if the user cancels (and when dialogs are suppressed): nothing is saved then.
    /// </summary>
    private async Task<bool> ConfirmConvertToUtf8Async(DocumentView view, UnencodableTextException problem)
    {
        if (SuppressDialogs) return false;
        var dialog = new ContentDialog
        {
            Title = "Save as UTF-8?",
            Content = $"{view.DisplayName} uses the {problem.EncodingName} encoding, which can't store \"{problem.Character}\" " +
                "and possibly other characters you added. Saving it as is would turn them into question marks.\n\n" +
                "Save it as UTF-8 instead? A few older programs may show its accented letters differently.",
            PrimaryButtonText = "Save as UTF-8",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>
    /// Asks whether to save unsaved changes, or, when <paramref name="fileMissing"/>, whether to save
    /// a file that was deleted or moved on disk (closing it would lose its text). Returns false if the
    /// user cancels.
    /// </summary>
    private async Task<bool> ConfirmSaveAsync(DocumentView view, bool fileMissing = false)
    {
        if (SuppressDialogs) return true;
        SelectTab(Tabs.TabItems.OfType<TabViewItem>().First(t => ReferenceEquals(t.Content, view)));
        var dialog = new ContentDialog
        {
            Title = "markdowny",
            Content = fileMissing
                ? $"{view.DisplayName} was deleted or moved on disk. Do you want to save it to create the file again?"
                : $"Do you want to save changes to {view.DisplayName}?",
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Don't save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await ShowDialogAsync(dialog) switch
        {
            ContentDialogResult.Primary => await SaveAsync(view),
            ContentDialogResult.Secondary => true,
            _ => false,
        };
    }

    private void UpdateTab(TabViewItem tab, DocumentView view)
    {
        tab.Header = view.IsDirty ? $"{view.DisplayName} •" : view.DisplayName;
        // The dot means nothing read aloud: say it.
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tab, view.IsDirty ? $"{view.DisplayName}, unsaved changes" : view.DisplayName);
        ToolTipService.SetToolTip(tab, view.FilePath ?? view.DisplayName);
        if (view == ActiveDocument) UpdateTitle();
    }

    private void UpdateTitle()
    {
        var view = ActiveDocument;
        if (view is null) return;
        // The taskbar shows Title: it carries the unsaved-changes dot too.
        var name = view.IsDirty ? $"{view.DisplayName} •" : view.DisplayName;
        Title = $"{name} - markdowny";
        AppTitleBar.Subtitle = name;
    }

    private void UpdateStatus()
    {
        var view = ActiveDocument;
        if (view is null) return;
        PositionText.Text = $"Ln {view.Caret.Line + 1}, Col {view.Caret.Col + 1}";
        var stats = view.Stats;
        var minutes = stats.ReadingMinutes == 0 ? string.Empty : $" · {stats.ReadingMinutes} min read";
        StatsText.Text = $"{stats.Words:N0} words · {stats.Characters:N0} characters{minutes}";
        var mixed = view.Format.HadMixedLineEndings;
        LineEndingButton.Content = mixed ? $"{view.LineEnding} (mixed)" : view.LineEnding.ToString();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(LineEndingButton, $"Line endings: {LineEndingButton.Content}");
        ToolTipService.SetToolTip(LineEndingButton, mixed
            ? $"This file has mixed line endings. Saving it will use {view.LineEnding} on every line."
            : "Line endings");
        EncodingText.Text = view.Format.EncodingName;
        // Only while there is something unsaved: undoing back to the saved text leaves nothing to save.
        var problem = view.IsDirty ? view.AutoSaveProblem : null;
        var reason = problem is null ? null : $"Auto-save didn't save this file. {problem}";
        AutoSaveIndicator.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(AutoSaveIndicator, reason);
        AutoSaveReasonText.Text = reason ?? string.Empty;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(AutoSaveIndicator, reason ?? string.Empty);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var active = ActiveDocument;
        foreach (var view in Documents) view.IsActive = ReferenceEquals(view, active);
        ScheduleSessionSave();
        UpdateTitle();
        UpdateStatus();
        ActiveDocument?.FocusEditor();
    }

    private void Tabs_AddTabButtonClick(TabView sender, object args) => NewDocument();

    private void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args) =>
        SafeAsync.Run(() => CloseTabAsync(args.Tab));

    // ---------- Window ----------

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed) return;
        args.Cancel = true;
        SafeAsync.Run(CloseWindowAsync);
    }

    /// <summary>
    /// Closes the window. With reopening files on (hot exit), nothing is asked: every tab, with its
    /// unsaved changes, comes back at the next start. Otherwise asks about unsaved changes first. The
    /// title bar, Alt+F4, and File > Exit all come here; a request made while closing is already under
    /// way is ignored. Any other open dialog (settings, go to line, a tab's save prompt) is dismissed
    /// first, as if canceled.
    /// </summary>
    internal async Task CloseWindowAsync()
    {
        if (_closeConfirmed || _closePending) return;
        if (!await PrepareToCloseAsync()) return;

        _closeConfirmed = true;
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
        {
            _settings.WindowWidth = AppWindow.Size.Width;
            _settings.WindowHeight = AppWindow.Size.Height;
        }
        App.SaveSettings();
        // After saving: a markdowny started from now on opens its own window, and reads these settings.
        SingleInstance.Primary?.Stop();
        Close();
    }

    /// <summary>
    /// Everything closing does before the window goes: saves the session (hot exit) or asks about
    /// unsaved changes. Returns false if the user canceled, or if closing is already under way. The
    /// self-test calls it directly, to check closing without ending the app.
    /// </summary>
    internal async Task<bool> PrepareToCloseAsync()
    {
        if (_closePending) return false;
        _closePending = true;
        try
        {
            _openDialog?.Hide();
            // Closed while last session's files are still opening (at the "File not found" question,
            // which hiding it answers as Keep, or while a slow drive is read): wait until each has its
            // tab, so the session saved below still lists them and no kept copy is deleted. A restore
            // that failed was reported where it ran.
            await Task.WhenAny(_restoring);
            _sessionTimer.Stop();
            // Hot exit: unsaved changes, Untitled tabs, and files deleted on disk are all kept in the
            // session. Only if it can't be written are the questions asked, so nothing is lost silently.
            // While closing is still pending, so no file from another markdowny opens meanwhile.
            if (_settings.ReopenFiles && await SaveSessionAsync()) return true;

            // Every file is looked for at once, so files on a slow network share don't wait in turn.
            var documents = Documents.ToList();
            var missing = await Task.WhenAll(documents.Select(d => d.IsFileMissingAsync()));
            foreach (var (view, fileMissing) in documents.Zip(missing))
            {
                if (view.IsClosed || !(view.IsDirty || fileMissing)) continue;
                if (!await ConfirmSaveAsync(view, fileMissing)) return false;
            }
            await SaveSessionAsync();
            return true;
        }
        finally
        {
            _closePending = false;
        }
    }

    /// <summary>
    /// Stops saving the session until the next <see cref="RestoreSessionAsync"/>, as when markdowny ends.
    /// For the self-test, which stands in for a restart by closing the tabs and restoring the session.
    /// </summary>
    internal void PauseSessionSaves()
    {
        _sessionReady = false;
        _sessionTimer.Stop();
    }

    private void MainWindow_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated || !_settings.AutoSave) return;
        SafeAsync.Run(AutoSaveAllAsync);
    }

    private async Task AutoSaveAllAsync()
    {
        foreach (var view in Documents.ToList())
        {
            await AutoSaveAsync(view);
        }
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        SafeAsync.Run(() => OpenDroppedAsync(e.DataView));
    }

    private async Task OpenDroppedAsync(DataPackageView data)
    {
        foreach (var item in await data.GetStorageItemsAsync())
        {
            if (item is IStorageFile file) await OpenFileAsync(file.Path);
        }
    }

    // ---------- Keyboard shortcuts ----------

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var alt = IsDown(VirtualKey.Menu);
        var action = Shortcut(ctrl, shift, alt, e.Key);
        if (action is null) return;
        e.Handled = true;
        // A key pressed in the preview's WebView2 can reach the window twice: as the WebView2
        // forwards it, and as the window's own input. One press runs its shortcut once; a key
        // held down still repeats (WasKeyDown).
        if (!e.KeyStatus.WasKeyDown)
        {
            var now = Environment.TickCount64;
            if (e.Key == _lastShortcutKey && now - _lastShortcutTime < DuplicateKeyWindowMs) return;
            (_lastShortcutKey, _lastShortcutTime) = (e.Key, now);
        }
        ShortcutsRun++;
        action();
    }

    /// <summary>Two presses of one shortcut this close together are one press seen twice (see Root_PreviewKeyDown).</summary>
    private const long DuplicateKeyWindowMs = 50;
    private VirtualKey _lastShortcutKey;
    private long _lastShortcutTime;

    /// <summary>How many keyboard shortcuts have run (used by the self-test).</summary>
    internal int ShortcutsRun { get; private set; }

    private Action? Shortcut(bool ctrl, bool shift, bool alt, VirtualKey key)
    {
        const VirtualKey Comma = (VirtualKey)188, Plus = (VirtualKey)187, Minus = (VirtualKey)189;
        return (ctrl, shift, alt, key) switch
        {
            (true, false, false, VirtualKey.N) => () => NewDocument(),
            (true, false, false, VirtualKey.O) => () => _ = OpenWithPickerAsync(),
            (true, false, false, VirtualKey.S) => () => _ = SaveCurrentAsync(saveAs: false),
            (true, true, false, VirtualKey.S) => () => _ = SaveCurrentAsync(saveAs: true),
            (true, false, false, VirtualKey.W) => () => CloseTab_Click(this, new RoutedEventArgs()),
            (true, false, false, VirtualKey.Tab) => () => CycleTab(1),
            (true, true, false, VirtualKey.Tab) => () => CycleTab(-1),
            (true, false, false, VirtualKey.F) => () => ActiveDocument?.ShowFind(replace: false),
            (true, false, false, VirtualKey.H) => () => ActiveDocument?.ShowFind(replace: true),
            (false, false, false, VirtualKey.F3) => () => ActiveDocument?.FindNext(),
            (false, true, false, VirtualKey.F3) => () => ActiveDocument?.FindNext(backwards: true),
            (true, false, false, VirtualKey.G) => () => GoToLine_Click(this, new RoutedEventArgs()),
            // Line commands act only in the editor: elsewhere these keys are the focused control's
            // (Alt+Down opens a combo box, for one).
            (false, false, true, VirtualKey.Up) when EditorHasFocus => () => Format(s => LineCommands.Move(s, up: true)),
            (false, false, true, VirtualKey.Down) when EditorHasFocus => () => Format(s => LineCommands.Move(s, up: false)),
            (true, false, false, VirtualKey.D) when EditorHasFocus => () => Format(LineCommands.Duplicate),
            (true, true, false, VirtualKey.L) when EditorHasFocus => () => Format(LineCommands.Delete),
            (true, false, false, VirtualKey.B) => () => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Bold)),
            (true, false, false, VirtualKey.I) => () => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Italic)),
            (true, true, false, VirtualKey.X) => () => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Strikethrough)),
            (true, false, false, VirtualKey.E) => () => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Code)),
            (true, false, false, VirtualKey.K) => () => Format(s => MarkdownFormatter.InsertLink(s)),
            (true, true, false, VirtualKey.K) => () => Format(s => MarkdownFormatter.InsertLink(s, image: true)),
            (true, false, false, >= VirtualKey.Number1 and <= VirtualKey.Number6) =>
                () => Format(s => MarkdownFormatter.SetHeading(s, key - VirtualKey.Number0)),
            (true, true, false, VirtualKey.Number8) => () => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.BulletList)),
            (true, true, false, VirtualKey.Number7) => () => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.NumberedList)),
            (true, true, false, VirtualKey.Number9) => () => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.TaskList)),
            (true, true, false, VirtualKey.Q) => () => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.Quote)),
            (true, true, false, VirtualKey.C) => () => Format(MarkdownFormatter.InsertCodeBlock),
            (true, true, false, VirtualKey.O) => () => ToggleSetting(OutlineToggle),
            (true, true, false, VirtualKey.P) => () => ToggleSetting(PreviewToggle),
            (false, false, true, VirtualKey.Z) => () => ToggleSetting(WordWrapToggle),
            (true, false, false, Plus or VirtualKey.Add) => () => Zoom(10),
            (true, false, false, Minus or VirtualKey.Subtract) => () => Zoom(-10),
            (true, false, false, VirtualKey.Number0) => () => Zoom(0),
            (true, false, false, Comma) => () => Settings_Click(this, new RoutedEventArgs()),
            // The way between the outline, the editor, and the preview from the keyboard (Tab indents in the editor).
            (false, false, false, VirtualKey.F6) => () => ActiveDocument?.FocusNextPane(backwards: false),
            (false, true, false, VirtualKey.F6) => () => ActiveDocument?.FocusNextPane(backwards: true),
            // To the menus, as in other Windows apps (Alt shows their access keys).
            (false, false, false, VirtualKey.F10) => () => FocusMenu(),
            _ => null,
        };
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void CycleTab(int step)
    {
        var count = Tabs.TabItems.Count;
        if (count < 2) return;
        Tabs.SelectedIndex = (Tabs.SelectedIndex + step + count) % count;
    }

    /// <summary>The menu bar (used by the self-test).</summary>
    internal MenuBar Menu => AppMenu;

    private void FocusMenu()
    {
        if (AppMenu.Items.FirstOrDefault() is { } first) first.Focus(FocusState.Keyboard);
    }

    private void Format(Func<EditorState, LineEdit?> command)
    {
        if (ActiveDocument is not { } view) return;
        // Ctrl+B in the find box, say, is not for the document behind it.
        if (FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox box && box != view.InputBox) return;
        view.Run(command);
        view.FocusEditor();
    }

    private void Zoom(int step)
    {
        if (ActiveDocument is not { } view) return;
        view.TextEditor.ZoomFactor = step == 0 ? 100 : Math.Clamp(view.TextEditor.ZoomFactor + step, 40, 400);
    }

    // ---------- Menu: File ----------

    private void New_Click(object sender, RoutedEventArgs e) => NewDocument();

    private void Open_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(OpenWithPickerAsync);

    private async Task OpenWithPickerAsync()
    {
        var picker = new FileOpenPicker(AppWindow.Id);
        foreach (var extension in DocumentFile.MarkdownExtensions) picker.FileTypeFilter.Add(extension);
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        if (files is null) return;
        foreach (var file in files) await OpenFileAsync(file.Path);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(() => SaveCurrentAsync(saveAs: false));

    private void SaveAs_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(() => SaveCurrentAsync(saveAs: true));

    private async Task SaveCurrentAsync(bool saveAs)
    {
        if (ActiveDocument is { } view) await SaveAsync(view, saveAs);
    }

    private void SaveAll_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(SaveAllAsync);

    private async Task SaveAllAsync()
    {
        foreach (var view in Documents.Where(d => d.IsDirty).ToList())
        {
            if (!await SaveAsync(view)) return;
        }
    }

    private void ExportHtml_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(ExportHtmlAsync);

    private async Task ExportHtmlAsync()
    {
        if (ActiveDocument is not { } view) return;
        var picker = new FileSavePicker(AppWindow.Id)
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(view.DisplayName),
            DefaultFileExtension = ".html",
        };
        picker.FileTypeChoices.Add("HTML", [".html"]);
        var result = await picker.PickSaveFileAsync();
        if (result is null) return;
        try
        {
            await File.WriteAllTextAsync(result.Path, await view.BuildExportHtmlAsync(), new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MarkdownTooDeepException)
        {
            await ShowMessageAsync("Couldn't export", ex.Message);
        }
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (Tabs.SelectedItem is TabViewItem tab) SafeAsync.Run(() => CloseTabAsync(tab));
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(CloseWindowAsync);

    private void RebuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var path in _settings.RecentFiles)
        {
            var item = new MenuFlyoutItem { Text = path };
            item.Click += (_, _) => SafeAsync.Run(() => OpenFileAsync(path));
            RecentMenu.Items.Add(item);
        }

        if (_settings.RecentFiles.Count == 0)
        {
            RecentMenu.Items.Add(new MenuFlyoutItem { Text = "No recent files", IsEnabled = false });
            return;
        }

        RecentMenu.Items.Add(new MenuFlyoutSeparator());
        var clear = new MenuFlyoutItem { Text = "Clear recent files" };
        clear.Click += (_, _) =>
        {
            _settings.RecentFiles.Clear();
            App.SaveSettings();
            RebuildRecentMenu();
        };
        RecentMenu.Items.Add(clear);
    }

    // ---------- Menu: Edit ----------

    private void Undo_Click(object sender, RoutedEventArgs e) => ActiveDocument?.TextEditor.Undo();

    private void Redo_Click(object sender, RoutedEventArgs e) => ActiveDocument?.TextEditor.Redo();

    private void Cut_Click(object sender, RoutedEventArgs e) => ActiveDocument?.TextEditor.Cut();

    private void Copy_Click(object sender, RoutedEventArgs e) => ActiveDocument?.TextEditor.Copy();

    private void CopyAsHtml_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(CopyAsHtmlAsync);

    /// <summary>
    /// Copies the selection, or the whole document, rendered as HTML: as formatted text for apps that
    /// paste it (mail, word processors, web editors) and as HTML source for those that paste plain text.
    /// </summary>
    internal async Task CopyAsHtmlAsync()
    {
        if (ActiveDocument is not { } view) return;
        try
        {
            var clip = await view.BuildClipboardHtmlAsync();
            var package = new DataPackage();
            package.SetHtmlFormat(clip.ClipboardFormat);
            package.SetText(clip.Fragment);
            Clipboard.SetContent(package);
            // Keeps it on the clipboard after markdowny closes.
            Clipboard.Flush();
        }
        catch (Exception ex) when (ex is MarkdownTooDeepException or System.Runtime.InteropServices.COMException)
        {
            // The clipboard is busy when another app has it open.
            await ShowMessageAsync("Couldn't copy", ex is MarkdownTooDeepException ? ex.Message : "Another app is using the clipboard. Try again.");
        }
    }

    private void Paste_Click(object sender, RoutedEventArgs e) => ActiveDocument?.TextEditor.Paste();

    private void SelectAll_Click(object sender, RoutedEventArgs e) => ActiveDocument?.TextEditor.SelectAll();

    private void Find_Click(object sender, RoutedEventArgs e) => ActiveDocument?.ShowFind(replace: false);

    private void Replace_Click(object sender, RoutedEventArgs e) => ActiveDocument?.ShowFind(replace: true);

    private void FindNext_Click(object sender, RoutedEventArgs e) => ActiveDocument?.FindNext();

    private void FindPrevious_Click(object sender, RoutedEventArgs e) => ActiveDocument?.FindNext(backwards: true);

    private void GoToLine_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(GoToLineAsync);

    private async Task GoToLineAsync()
    {
        if (ActiveDocument is not { } view) return;
        var box = new NumberBox
        {
            Header = $"Line number (1 - {view.TextEditor.NumberOfLines})",
            Minimum = 1,
            Maximum = view.TextEditor.NumberOfLines,
            Value = view.Caret.Line + 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
        };
        var dialog = new ContentDialog
        {
            Title = "Go to line",
            Content = box,
            PrimaryButtonText = "Go",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary && !double.IsNaN(box.Value))
        {
            view.GoToLine((int)box.Value - 1);
        }
    }

    // ---------- Menu: Format ----------

    private bool EditorHasFocus => ActiveDocument?.EditorHasFocus == true;

    private void MoveLineUp_Click(object sender, RoutedEventArgs e) => Format(s => LineCommands.Move(s, up: true));

    private void MoveLineDown_Click(object sender, RoutedEventArgs e) => Format(s => LineCommands.Move(s, up: false));

    private void DuplicateLine_Click(object sender, RoutedEventArgs e) => Format(LineCommands.Duplicate);

    private void DeleteLine_Click(object sender, RoutedEventArgs e) => Format(LineCommands.Delete);

    private void SortLines_Click(object sender, RoutedEventArgs e) =>
        Format(s => LineCommands.Sort(s, descending: (sender as FrameworkElement)?.Tag as string == "descending"));

    private void Bold_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Bold));

    private void Italic_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Italic));

    private void Strikethrough_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Strikethrough));

    private void InlineCode_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleInline(s, InlineStyle.Code));

    private void Link_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.InsertLink(s));

    private void Image_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.InsertLink(s, image: true));

    private void Heading_Click(object sender, RoutedEventArgs e)
    {
        var level = int.Parse((string)((FrameworkElement)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);
        Format(s => MarkdownFormatter.SetHeading(s, level));
    }

    private void BulletList_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.BulletList));

    private void NumberedList_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.NumberedList));

    private void TaskList_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.TaskList));

    private void Quote_Click(object sender, RoutedEventArgs e) => Format(s => MarkdownFormatter.ToggleBlock(s, BlockStyle.Quote));

    private void CodeBlock_Click(object sender, RoutedEventArgs e) => Format(MarkdownFormatter.InsertCodeBlock);

    private void Table_Click(object sender, RoutedEventArgs e) => Format(MarkdownFormatter.InsertTable);

    // ---------- Menu: View ----------

    private void SyncViewToggles()
    {
        OutlineToggle.IsChecked = _settings.ShowOutline;
        PreviewToggle.IsChecked = _settings.ShowPreview;
        StatusBarToggle.IsChecked = _settings.ShowStatusBar;
        WordWrapToggle.IsChecked = _settings.WordWrap;
        LineNumbersToggle.IsChecked = _settings.ShowLineNumbers;
        WhitespaceToggle.IsChecked = _settings.ShowWhitespace;
        ReadableWidthToggle.IsChecked = _settings.ReadableLineWidth;
        TypewriterToggle.IsChecked = _settings.TypewriterMode;
        StatusBar.Visibility = _settings.ShowStatusBar ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleSetting(ToggleMenuFlyoutItem toggle)
    {
        toggle.IsChecked = !toggle.IsChecked;
        ViewToggle_Click(toggle, new RoutedEventArgs());
    }

    private void ViewToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowOutline = OutlineToggle.IsChecked;
        _settings.ShowPreview = PreviewToggle.IsChecked;
        _settings.ShowStatusBar = StatusBarToggle.IsChecked;
        _settings.WordWrap = WordWrapToggle.IsChecked;
        _settings.ShowLineNumbers = LineNumbersToggle.IsChecked;
        _settings.ShowWhitespace = WhitespaceToggle.IsChecked;
        _settings.ReadableLineWidth = ReadableWidthToggle.IsChecked;
        _settings.TypewriterMode = TypewriterToggle.IsChecked;
        ApplySettingsToAll();
    }

    public void ApplySettingsToAll()
    {
        SyncViewToggles();
        ApplyTheme();
        foreach (var view in Documents) view.ApplySettings(_settings);
        App.SaveSettings();
    }

    private void ApplyTheme()
    {
        var theme = _settings.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        Root.RequestedTheme = theme;
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
        foreach (var view in Documents) view.ApplyTheme(theme);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(10);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(-10);

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => Zoom(0);

    private void Settings_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(EditSettingsAsync);

    private async Task EditSettingsAsync()
    {
        var dialog = new SettingsDialog(_settings);
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
        {
            var reopened = _settings.ReopenFiles;
            dialog.ApplyTo(_settings);
            ApplySettingsToAll();
            // Turned off: the copies of the files' text kept for reopening go now, not at closing.
            // Turned on: saved from now on, so a crash doesn't lose unsaved work.
            if (reopened != _settings.ReopenFiles && _sessionReady) await SaveSessionAsync();
        }
    }

    private void LineEnding_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDocument is not { } view) return;
        view.SetLineEnding(Enum.Parse<LineEndingKind>((string)((FrameworkElement)sender).Tag));
        UpdateStatus();
    }

    // ---------- Menu: Help ----------

    private void MarkdownGuide_Click(object sender, RoutedEventArgs e) =>
        _ = Launcher.LaunchUriAsync(new Uri("https://commonmark.org/help/"));

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        SafeAsync.Run(() => ShowMessageAsync("About markdowny",
            $"markdowny {version}\n\nA fast, editor-first Markdown app for Windows, inspired by MarkEdit.\nOpen source under the MIT License."));
    }

    /// <summary>
    /// Something the user did, or a timer, failed unexpectedly: it is logged, and the app keeps
    /// running. One message at a time, so a failure that repeats doesn't stack up dialogs.
    /// </summary>
    private void OnHandlerFailed(object? sender, Exception exception)
    {
        if (SuppressDialogs || _closeConfirmed || _failureShown) return;
        _failureShown = true;
        SafeAsync.Run(async () =>
        {
            try
            {
                await ShowMessageAsync("Something went wrong",
                    $"{exception.Message}\n\nmarkdowny is still running, and your documents are still open. The details were saved to {ErrorLog.FilePath}.");
            }
            finally
            {
                _failureShown = false;
            }
        }, logOnly: true);
    }

    internal async Task ShowMessageAsync(string title, string message)
    {
        if (SuppressDialogs) return;
        await ShowDialogAsync(new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        });
    }

    // ---------- Dialogs ----------

    /// <summary>
    /// Shows a dialog over the window once the window has loaded and no other dialog is open.
    /// Showing a second ContentDialog, or one before the window has a XamlRoot, throws.
    /// </summary>
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await WhenLoadedAsync();
        await _dialogTurn.WaitAsync();
        try
        {
            dialog.XamlRoot = Root.XamlRoot;
            dialog.RequestedTheme = Root.RequestedTheme;
            _openDialog = dialog;
            return await dialog.ShowAsync();
        }
        finally
        {
            _openDialog = null;
            _dialogTurn.Release();
        }
    }

    /// <summary>Completes when the window's content is loaded (at once if it already is).</summary>
    private Task WhenLoadedAsync()
    {
        if (Root.IsLoaded && Root.XamlRoot is not null) return Task.CompletedTask;
        var loaded = new TaskCompletionSource();
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            Root.Loaded -= OnLoaded;
            loaded.TrySetResult();
        }
        Root.Loaded += OnLoaded;
        return loaded.Task;
    }
}
