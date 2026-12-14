using System.Text;
using Markdowny.Core.Documents;
using Markdowny.Core.Editing;
using Markdowny.Core.Markdown;
using Markdowny.Core.Preview;
using Markdowny.Core.Settings;
using Markdowny.Editor;
using Markdowny.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using TextControlBoxNS;
using Windows.System;
using Windows.UI.Core;

namespace Markdowny.Views;

/// <summary>A row in the outline pane.</summary>
/// <param name="Opacity">Headings below the top two levels are dimmer, so the document's main sections stand out.</param>
public sealed record OutlineRow(string Title, int Line, Thickness Indent, Windows.UI.Text.FontWeight Weight, double Opacity, int Level)
{
    /// <summary>What a screen reader says for the row: "Installation, heading level 2".</summary>
    public string AutomationName => $"{Title}, heading level {Level}";

    public override string ToString() => AutomationName;
}

/// <summary>One open document: the editor plus its optional outline, preview, and find bar.</summary>
public sealed partial class DocumentView : UserControl
{
    private readonly DispatcherTimer _analysisTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _autoSaveTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _diskCheckTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    // In a long document, typing in the find box searches once typing pauses.
    private readonly DispatcherTimer _findTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>Documents with at least this many lines search as you type only after a pause.</summary>
    internal const int SearchPauseLines = 20_000;
    private readonly PreviewHost _preview;
    /// <summary>The changed-on-disk bar's title and message from the XAML, shown again after a deletion or a failed reload replaced them.</summary>
    private readonly string _changedOnDiskTitle;
    private readonly string _changedOnDiskMessage;
    /// <summary>The bar says the file was deleted (see <see cref="ShowDeletedOnDisk"/>).</summary>
    private bool _showingDeleted;
    private AppSettings _settings;
    private string _savedText = string.Empty;
    private byte[]? _savedHash;
    // While a save is writing, the watcher sees our own write: those bytes are expected too.
    private byte[]? _pendingHash;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private FileSystemWatcher? _watcher;
    private IReadOnlyList<OutlineItem> _outline = [];
    private IReadOnlyList<OutlineItem>? _shownOutline;
    private string? _lastSyncedHeading;
    private bool _isDirty;
    private int _caretLine;
    private bool _closed;
    private bool _isActive;
    private bool _analysisStale;
    /// <summary>Changes on every edit or load, so analysis results for older text are dropped.</summary>
    private int _textVersion;
    private int _outlineVersion = -1;
    /// <summary>Cancels the running analysis when the text changes: its result would be dropped anyway.</summary>
    private CancellationTokenSource? _analysis;
    // The last parse, so the next one only parses around the edit (see MarkdownSnapshot).
    private MarkdownSnapshot? _markdown;
    /// <summary>Kept so their change events keep coming: high contrast turned on or off, and Windows' text size.</summary>
    private readonly Windows.UI.ViewManagement.AccessibilitySettings _accessibility = new();
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    /// <summary>The selection when the caret last moved, and whether the text changed since (see <see cref="AnnounceSelection"/>).</summary>
    private (TextPos Start, TextPos End) _lastSelection;
    private bool _editedSinceSelection;
    /// <summary>The editor control's hidden text box, which has keyboard focus while the editor does (see <see cref="InputBox"/>).</summary>
    private TextBox? _inputBox;

    public DocumentView(AppSettings settings, string untitledName)
    {
        _settings = settings;
        UntitledName = untitledName;
        InitializeComponent();
        _preview = new PreviewHost(PreviewBorder);
        _changedOnDiskTitle = ChangedOnDiskBar.Title;
        _changedOnDiskMessage = ChangedOnDiskBar.Message;

        // A language of our own per editor: the highlight rule reads this editor's lines.
        Editor.SyntaxHighlighting = new SyntaxHighlightLanguage
        {
            Name = "Markdown",
            Author = "markdowny",
            Description = "Markdown",
            Filter = [".md"],
            HighlightRules = [new MarkdownHighlightRule(Editor)],
            // Typing one of these with text selected wraps the selection (e.g. select a word, type *).
            AutoPairingPair = [new("*"), new("_"), new("`"), new("~"), new("\""), new("(", ")"), new("[", "]")],
        };
        Editor.EnableSyntaxHighlighting = true;
        ApplyEditorPalette();
        // Windows switching between light and dark, or into high contrast, while the app follows it.
        ActualThemeChanged += (_, _) => ApplyEditorPalette();
        // High contrast turning on or off changes the system colors, without a theme change when the
        // app has a theme of its own; Windows' "Text size" setting enlarges the editor's text too.
        // AccessibilitySettings.HighContrastChanged isn't available to desktop apps, these are.
        // Removed when the tab closes (see Close), so the settings objects don't keep it alive.
        try
        {
            _uiSettings.ColorValuesChanged += OnSystemColorsChanged;
            _uiSettings.TextScaleFactorChanged += OnTextScaleChanged;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Not offered here: the colors and size apply when the tab opens, and on a theme change.
        }
        // The editor control's own Loaded event isn't XAML's; its host's is.
        EditorHost.Loaded += (_, _) => NameInputBox();
        StateChanged += (_, _) => NameInputBox();
        // Loading a file raises StateChanged rather than TextChanged.
        StateChanged += (_, _) => UpdateEmptyHint();
        // The highlight rule marks URLs; the editor's own link underline would also take trailing punctuation.
        Editor.HighlightLinks = false;
        Editor.DoAutoPairing = true;
        Editor.AutoPairOnlyOnSelection = true;
        Editor.ControlW_SelectWord = false;
        Editor.UndoBatching = true;
        Editor.LineEnding = EditorAdapter.FromKind(Format.LineEnding);

        Editor.TextChanged += _ => OnTextChanged();
        Editor.SelectionChanged += (_, _) => OnSelectionChanged();
        _preview.LocalLinkClicked += (_, path) => LocalLinkClicked?.Invoke(this, path);
        _preview.BlockedLinkClicked += (_, path) => BlockedLinkClicked?.Invoke(this, path);
        _preview.NeedsRender += (_, _) => OnPreviewNeedsRender();
        Editor.PreviewKeyDown += Editor_PreviewKeyDown;
        // The editor handles clicks itself (placing the caret), so listen for handled releases too.
        Editor.AddHandler(PointerReleasedEvent, new PointerEventHandler(Editor_PointerReleased), handledEventsToo: true);

        _analysisTimer.Tick += (_, _) => { _analysisTimer.Stop(); Analyze(); };
        _autoSaveTimer.Tick += (_, _) => { _autoSaveTimer.Stop(); AutoSaveRequested?.Invoke(this, EventArgs.Empty); };
        _findTimer.Tick += (_, _) => StartSearch();
        _diskCheckTimer.Tick += (_, _) => { _diskCheckTimer.Stop(); SafeAsync.Run(CheckDiskAsync); };
        ChangedOnDiskBar.CloseButtonClick += (_, _) => SafeAsync.Run(KeepMyVersionAsync);

        ApplySettings(settings);
    }

    /// <summary>Title, path, or dirty state changed.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Caret position or document statistics changed.</summary>
    public event EventHandler? StatusChanged;

    /// <summary>The text was edited (typed, pasted, formatted, undone).</summary>
    public event EventHandler? Edited;

    /// <summary>Auto-save is on and the user paused typing.</summary>
    public event EventHandler? AutoSaveRequested;

    /// <summary>A link in the preview points to a local file (path).</summary>
    public event EventHandler<string>? LocalLinkClicked;

    /// <summary>A link to a file the document may not reach (on another computer, for example) was clicked, in the editor or the preview; it isn't followed.</summary>
    public event EventHandler<string>? BlockedLinkClicked;

    public string UntitledName { get; }
    public string? FilePath { get; private set; }
    public TextFormat Format { get; private set; } = TextFormat.Default;
    public DocumentStats Stats { get; private set; }
    /// <summary>
    /// The 0-based caret, read from the control: its SelectionChanged event reports a 1-based
    /// column and is not raised for programmatic moves.
    /// </summary>
    public TextPos Caret => new(Editor.CursorPosition.LineNumber, Editor.CursorPosition.CharacterPosition);
    public TextControlBox TextEditor => Editor;
    public PreviewHost Preview => _preview;
    public IReadOnlyList<OutlineItem> Outline => _outline;

    public string DisplayName => FilePath is null ? UntitledName : Path.GetFileName(FilePath);

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (_isDirty == value) return;
            _isDirty = value;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// A new, empty, unchanged document can be replaced when a file is opened; not while a file is
    /// loading into it (two files opened at once would otherwise load into the same tab).
    /// </summary>
    public bool IsPristine => FilePath is null && !IsDirty && !_loading && Editor.CharacterCount() == 0;

    private bool _loading;

    public LineEndingKind LineEnding => EditorAdapter.ToKind(Editor.LineEnding);

    public string GetText() => Editor.GetText();

    // ---------- Files ----------

    /// <summary>
    /// Reads the file and shows its text. Returns false, leaving the editor as it is, if its text was
    /// edited while the file was being read: what was typed then is never overwritten.
    /// </summary>
    public async Task<bool> LoadAsync(string path)
    {
        _loading = true;
        var version = _textVersion;
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            if (version != _textVersion) return false;
            Load(bytes, path);
            return true;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>
    /// Loads the copy of a file's text kept when markdowny last closed, for a file that can't be found
    /// now. The tab keeps the file's path and says it can't be found: saving creates it again.
    /// </summary>
    public void LoadCopy(byte[] copy, string path)
    {
        Load(copy, path);
        ShowDeletedOnDisk(fromLastSession: true);
    }

    /// <summary>
    /// The text as last loaded or saved, in the file's encoding, kept when markdowny closes so it can
    /// be offered if the file is gone at the next start. Null if it can't be encoded.
    /// </summary>
    public byte[]? GetSavedCopy()
    {
        // The session is saved every few seconds while tabs change: encode only when the saved text
        // or the format changed since last time.
        if (_savedCopy is { } cached && ReferenceEquals(cached.Text, _savedText) && cached.Format == Format) return cached.Bytes;
        byte[]? bytes;
        try
        {
            bytes = TextFileCodec.Encode(_savedText, Format);
        }
        catch (UnencodableTextException)
        {
            bytes = null;
        }
        _savedCopy = (_savedText, Format, bytes);
        return bytes;
    }

    private (string Text, TextFormat Format, byte[]? Bytes)? _savedCopy;

    /// <summary>The SHA-256 of the file as last loaded or saved; null for an Untitled tab.</summary>
    public byte[]? SavedHash => _savedHash;

    /// <summary>
    /// Puts back text with unsaved changes kept when markdowny last closed (hot exit), over the file
    /// just loaded (or the kept copy of a file that can't be found, or an empty Untitled tab). The tab
    /// shows the changes as unsaved. If <paramref name="savedHash"/> says the file on disk isn't the
    /// one the changes were made to (another program changed it while markdowny was closed), the
    /// changed-on-disk bar offers to reload it instead.
    /// </summary>
    public void RestoreUnsaved(string text, LineEndingKind lineEnding, string? savedHash)
    {
        Editor.LoadText(text, autodetectTabsSpaces: true);
        _textVersion++;
        _analysis?.Cancel();
        Editor.LineEnding = EditorAdapter.FromKind(lineEnding);
        Editor.SetCursorPosition(0, 0);
        var endingChanged = lineEnding != Format.LineEnding;
        Format = Format with { LineEnding = lineEnding };
        _isDirty = endingChanged || Editor.GetText() != _savedText;
        if (FilePath is not null && !_showingDeleted && savedHash is not null && _savedHash is not null
            && !string.Equals(savedHash, Convert.ToHexString(_savedHash), StringComparison.OrdinalIgnoreCase))
        {
            ShowChangedOnDisk("This file changed on disk while markdowny was closed, and your unsaved changes were made to the earlier version. Reload it and lose your changes, or keep your version.");
        }
        _analysisTimer.Stop();
        _analysisTimer.Start();
        StateChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Load(byte[] bytes, string path)
    {
        // Decoding and hashing stay on the UI thread: at 2 MB they are a small part of LoadText's
        // time, and a worker thread made opening slower overall (self-test timings).
        var uiStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var (text, format) = TextFileCodec.Decode(bytes);
        Editor.LoadText(text, autodetectTabsSpaces: true);
        _textVersion++;
        _analysis?.Cancel();
        Editor.LineEnding = EditorAdapter.FromKind(format.LineEnding);
        Editor.SetCursorPosition(0, 0);
        FilePath = Path.GetFullPath(path);
        Format = format;
        // The editor keeps one line ending, so only a file with mixed endings reads back differently.
        _savedText = format.HadMixedLineEndings ? Editor.GetText() : text;
        _savedHash = DiskCheck.Hash(bytes);
        _isDirty = false;
        ChangedOnDiskBar.IsOpen = false;
        _preview.SetDocumentPath(FilePath);
        StartWatching();
        // After the usual pause, so a tab that several files opened in a row pass through quickly
        // never renders a preview.
        _analysisTimer.Stop();
        _analysisTimer.Start();
        StateChanged?.Invoke(this, EventArgs.Empty);
        LastLoadUiTime = System.Diagnostics.Stopwatch.GetElapsedTime(uiStarted);
    }

    /// <summary>How long the last load held the UI thread after reading the file (used by the self-test).</summary>
    internal TimeSpan LastLoadUiTime { get; private set; }

    /// <summary>The tab was closed; the view must not save or show anything any more.</summary>
    public bool IsClosed => _closed;

    /// <summary>A save is writing the file.</summary>
    public bool IsSaving => _saveLock.CurrentCount == 0;

    /// <summary>The file changed on disk and the user hasn't yet chosen to reload or keep this version.</summary>
    public bool HasDiskConflict => ChangedOnDiskBar.IsOpen;

    /// <summary>
    /// The document's file is gone from disk (deleted or moved), so the editor holds the only copy of
    /// its text even when nothing is unsaved. Looks at the disk itself, on a worker thread: the watcher
    /// may not have reported the deletion yet, and some folders can't be watched at all.
    /// </summary>
    public async Task<bool> IsFileMissingAsync() =>
        FilePath is { } path && !await Task.Run(() => File.Exists(path));

    /// <summary>
    /// Saves one at a time; a crash or full disk can't leave the file half written (<see cref="SafeFileWriter"/>).
    /// With <paramref name="confirmOverwrite"/>, saving over this document's own file first checks
    /// whether another program changed it: if so, the changed-on-disk bar opens and the save goes
    /// ahead only if <paramref name="confirmOverwrite"/> returns true. Returns false if it doesn't.
    /// </summary>
    /// <remarks>The check runs inside the save lock, so a save that is still writing is never taken for another program's change.</remarks>
    public async Task<bool> SaveAsync(string path, Func<Task<bool>>? confirmOverwrite = null)
    {
        await _saveLock.WaitAsync();
        try
        {
            if (confirmOverwrite is not null && FilePath is not null
                && string.Equals(FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
                && await GetDiskStateAsync() == DiskState.Changed)
            {
                ShowChangedOnDisk();
                if (!await confirmOverwrite()) return false;
            }
            await WriteFileAsync(path);
            return true;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async Task WriteFileAsync(string path)
    {
        var text = Editor.GetText();
        var version = _textVersion;
        var format = Format with { LineEnding = LineEnding, HadMixedLineEndings = false };
        // Encoding and hashing run on a worker thread: auto-save does this at every pause in typing.
        var (bytes, hash) = await Task.Run(() =>
        {
            var bytes = TextFileCodec.Encode(text, format);
            return (bytes, DiskCheck.Hash(bytes));
        });
        _pendingHash = hash;
        try
        {
            // On a worker thread too: SafeFileWriter's flush to disk and file replace are synchronous,
            // and slow on a network share.
            await Task.Run(() => SafeFileWriter.WriteAsync(path, bytes));
        }
        finally
        {
            _pendingHash = null;
        }
        _savedHash = hash;

        var pathChanged = !string.Equals(FilePath, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        FilePath = Path.GetFullPath(path);
        Format = format;
        _savedText = text;
        // Edited during the save: the analysis that edit scheduled compares the text again (an undo
        // back to what was saved is clean). A new line ending chosen meanwhile isn't in the file either.
        _isDirty = version != _textVersion || LineEnding != format.LineEnding;
        ChangedOnDiskBar.IsOpen = false;
        if (pathChanged)
        {
            _preview.SetDocumentPath(FilePath);
            StartWatching();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Saves from now on as UTF-8 without a byte order mark, for text the file's own encoding can't
    /// store (see <see cref="UnencodableTextException"/>). The line endings stay as they are.
    /// </summary>
    public void ConvertToUtf8()
    {
        Format = Format with { Encoding = new UTF8Encoding(false), HasBom = false };
        _isDirty = true;
        StateChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetLineEnding(LineEndingKind ending)
    {
        if (LineEnding == ending) return;
        Editor.LineEnding = EditorAdapter.FromKind(ending);
        Format = Format with { LineEnding = ending };
        _isDirty = FilePath is not null || Editor.CharacterCount() > 0;
        StateChanged?.Invoke(this, EventArgs.Empty);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The document as a standalone HTML page, rendered on a worker thread.</summary>
    public Task<string> BuildExportHtmlAsync()
    {
        var text = Editor.GetText();
        var title = Path.GetFileNameWithoutExtension(DisplayName);
        var css = PreviewHost.Css;
        return Task.Run(() => MarkdownRenderer.BuildPage(MarkdownRenderer.ToExportHtml(text), title, css, forExport: true, language: DocumentLanguage.For(text)));
    }

    /// <summary>The selection, or the whole document if nothing is selected, as HTML for the clipboard, rendered on a worker thread.</summary>
    public Task<HtmlClip> BuildClipboardHtmlAsync()
    {
        var text = Editor.GetText();
        var selected = Editor.SelectedText;
        var path = FilePath;
        return Task.Run(() => ClipboardHtml.Create(text, selected, path));
    }

    private void StartWatching()
    {
        StopWatching();
        if (FilePath is null) return;
        try
        {
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(FilePath)!, Path.GetFileName(FilePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            };
            _watcher.Changed += OnFileChangedOnDisk;
            _watcher.Created += OnFileChangedOnDisk;
            _watcher.Renamed += OnFileChangedOnDisk;
            _watcher.Deleted += OnFileChangedOnDisk;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or PlatformNotSupportedException)
        {
            _watcher = null; // Some network or virtual folders cannot be watched.
        }
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    /// <summary>Releases the file watcher, editor, and preview when the tab is closed for good.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        try
        {
            _uiSettings.ColorValuesChanged -= OnSystemColorsChanged;
            _uiSettings.TextScaleFactorChanged -= OnTextScaleChanged;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
        Editor.IsEnabled = false;
        StopWatching();
        _analysis?.Cancel();
        _markdown = null;
        _analysisTimer.Stop();
        _findTimer.Stop();
        _autoSaveTimer.Stop();
        _diskCheckTimer.Stop();

        // TextControlBox still handles focus events after Unload(), so release the editor and
        // preview only once the view has left the visual tree and can no longer get focus.
        void Release()
        {
            Editor.Unload();
            _preview.Close();
        }
        if (!IsLoaded)
        {
            // A view closed before it was ever shown has no drawing resources yet, and releasing the
            // editor then crashes the app (a tab closed right after it was opened); a tab closed in
            // the background left the visual tree when another was selected. Either way the editor
            // is left to the garbage collector, but a preview shown before is let go now: its page
            // would otherwise stay open in the browser process.
            _preview.Close();
            return;
        }
        Unloaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Release);
    }

    private void OnFileChangedOnDisk(object sender, FileSystemEventArgs e) =>
        DispatcherQueue.TryEnqueue(() => { _diskCheckTimer.Stop(); _diskCheckTimer.Start(); });

    /// <summary>
    /// Whether the file on disk is still what was last loaded or saved, so an automatic save won't
    /// overwrite another program's changes. If it changed, shows the changed-on-disk bar.
    /// </summary>
    public async Task<bool> DiskMatchesSavedAsync()
    {
        var state = await GetDiskStateAsync();
        if (state == DiskState.Changed) ShowChangedOnDisk();
        // Unreadable: being written by someone else, perhaps; auto-save tries at the next pause.
        return state == DiskState.Unchanged;
    }

    /// <summary>
    /// Compares the file on disk with what was last loaded or saved. A file that doesn't exist counts
    /// as unchanged: saving creates it again.
    /// </summary>
    private async Task<DiskState> GetDiskStateAsync()
    {
        if (FilePath is not { } path || _savedHash is null) return DiskState.Unchanged;
        byte[]? onDisk;
        try
        {
            onDisk = await DiskCheck.HashFileAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DiskState.Unreadable;
        }
        return DiskCheck.MatchesSaved(onDisk, _savedHash) ? DiskState.Unchanged : DiskState.Changed;
    }

    private enum DiskState
    {
        Unchanged,
        Changed,
        Unreadable,
    }

    /// <summary>Starts the auto-save pause again, for an auto-save that came while a save was running.</summary>
    public void RestartAutoSave()
    {
        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    /// <summary>
    /// The user closed the changed-on-disk bar, keeping their version: accept what is on disk now as
    /// known, so auto-save can go on and the bar doesn't come back until the file changes again.
    /// </summary>
    internal async Task KeepMyVersionAsync()
    {
        ChangedOnDiskBar.IsOpen = false;
        if (FilePath is not { } path) return;
        try
        {
            if (await DiskCheck.HashFileAsync(path) is { } onDisk) _savedHash = onDisk;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave the old hash; the next check shows the bar again.
        }
    }

    private async Task CheckDiskAsync()
    {
        if (FilePath is not { } path || _closed) return;
        if (IsSaving)
        {
            _diskCheckTimer.Start(); // Our own save is writing; look again once it's done.
            return;
        }
        // Checked half a second after the last change, so a program that saves by deleting and
        // writing the file again (or renaming a new file over it) isn't taken for a deletion.
        var exists = File.Exists(path);
        // The file is back (restored, or written again by another program): compare it as usual.
        if (exists && _showingDeleted) ChangedOnDiskBar.IsOpen = false;
        byte[]? hash = null;
        if (exists)
        {
            try
            {
                hash = await DiskCheck.HashFileAsync(path);
            }
            catch (IOException)
            {
                _diskCheckTimer.Start(); // Still being written; try again shortly.
                return;
            }
            catch (UnauthorizedAccessException)
            {
                return; // Can't be read now; the next change on disk checks again.
            }
            if (_closed) return;
        }

        switch (DiskCheck.AfterChange(exists, hash, _savedHash, _pendingHash, IsDirty))
        {
            case DiskResponse.ShowDeleted:
                ShowDeletedOnDisk();
                break;
            case DiskResponse.ShowChanged:
                ShowChangedOnDisk();
                break;
            case DiskResponse.Reload:
                var error = await ReloadKeepingPositionAsync();
                switch (DiskCheck.AfterReloadFailed(error))
                {
                    case DiskResponse.ShowChanged:
                        // Reading it again won't help: say why the editor still has the old text.
                        ShowChangedOnDisk($"Couldn't reload the file, so the version you had is still here. {error!.Message}");
                        break;
                    case DiskResponse.CheckAgain:
                        // Another program has the file open (still writing it, for example): try again shortly.
                        _diskCheckTimer.Start();
                        break;
                }
                break;
        }
    }

    /// <summary>
    /// Opens the changed-on-disk bar with its usual message, or with <paramref name="problem"/> when
    /// a reload failed (the editor then still has the user's version).
    /// </summary>
    private void ShowChangedOnDisk(string? problem = null)
    {
        if (_closed) return;
        ChangedOnDiskBar.Title = _changedOnDiskTitle;
        ChangedOnDiskBar.Message = problem ?? _changedOnDiskMessage;
        ReloadButton.Visibility = Visibility.Visible;
        _showingDeleted = false;
        ChangedOnDiskBar.IsOpen = true;
    }

    /// <summary>
    /// Opens the bar for a file that was deleted or moved: there is nothing to reload. While it is
    /// open auto-save waits, so a file the user deleted on purpose isn't created again behind their
    /// back. Saving by hand creates it again, and so does auto-save once the bar is closed.
    /// </summary>
    private void ShowDeletedOnDisk(bool fromLastSession = false)
    {
        if (_closed) return;
        ChangedOnDiskBar.Title = fromLastSession ? "File not found" : "File deleted";
        ChangedOnDiskBar.Message = fromLastSession
            ? "This file couldn't be found, so this is the copy kept when markdowny last closed. Save it to create the file again."
            : "This file was deleted or moved on disk. Your text is still here: save it to create the file again.";
        ReloadButton.Visibility = Visibility.Collapsed;
        _showingDeleted = true;
        ChangedOnDiskBar.IsOpen = true;
    }

    /// <summary>
    /// Loads the file again and keeps the caret's line. Returns the error if the file couldn't be read
    /// (deleted, moved, or locked by another program since it changed); the editor is then unchanged.
    /// If the text was edited while the file was read, keeps the edits and opens the changed-on-disk bar.
    /// </summary>
    private async Task<Exception?> ReloadKeepingPositionAsync()
    {
        if (FilePath is null) return null;
        var line = Caret.Line;
        try
        {
            if (!await LoadAsync(FilePath))
            {
                ShowChangedOnDisk();
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex;
        }
        var target = Math.Min(line, Editor.NumberOfLines - 1);
        Editor.SetCursorPosition(target, 0);
        Editor.ScrollLineIntoView(target);
        return null;
    }

    private void ReloadFromDisk_Click(object sender, RoutedEventArgs e) => SafeAsync.Run(ReloadFromDiskAsync);

    /// <summary>
    /// The changed-on-disk bar's Reload button. If the file can't be read now, the bar opens again
    /// and says why; the editor keeps the user's version.
    /// </summary>
    internal async Task ReloadFromDiskAsync()
    {
        ChangedOnDiskBar.IsOpen = false;
        var error = await ReloadKeepingPositionAsync();
        switch (DiskCheck.AfterReloadClicked(error))
        {
            case DiskResponse.ShowDeleted:
                ShowDeletedOnDisk();
                break;
            case DiskResponse.ShowChanged:
                ShowChangedOnDisk($"Couldn't reload the file, so your version is still here. {error!.Message}");
                break;
        }
    }

    /// <summary>What the changed-on-disk bar says (used by the self-test).</summary>
    internal string ChangedOnDiskMessage => ChangedOnDiskBar.Message;

    /// <summary>
    /// Why the last auto-save didn't save, for the status bar; null after any save that succeeded.
    /// Set by the window, which runs auto-save.
    /// </summary>
    public string? AutoSaveProblem { get; set; }

    /// <summary>
    /// How many auto-saves of this tab have finished, whether they saved or decided not to. Lets the
    /// self-test wait for one instead of for a guess at how long the pause in typing is.
    /// </summary>
    internal int AutoSavesFinished { get; set; }

    // ---------- Settings ----------

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        // Only a pane turned on, or a preview setting changed, needs analysis (fonts and the like
        // don't), and only in this tab if it is the selected one: other tabs catch up when they are
        // selected. The first time (a new tab), analysis starts after the usual pause.
        var first = !_settingsApplied;
        var needsAnalysis = first
            || (settings.ShowPreview && (!_previewShown || settings.LoadRemoteImages != _remoteImagesShown))
            || (settings.ShowOutline && !_outlineShown);
        _settingsApplied = true;
        _previewShown = settings.ShowPreview;
        _outlineShown = settings.ShowOutline;
        _remoteImagesShown = settings.LoadRemoteImages;
        Editor.FontFamily = new FontFamily(settings.FontFamily);
        var textScale = _uiSettings.TextScaleFactor;
        Editor.FontSize = (int)Math.Round(settings.FontSize * textScale);
        Editor.WordWrap = settings.WordWrap;
        Editor.ShowLineNumbers = settings.ShowLineNumbers;
        Editor.ShowWhitespaceCharacters = settings.ShowWhitespace;
        Editor.ShowLineHighlighter = settings.HighlightCurrentLine;
        Editor.UseSpacesInsteadTabs = settings.UseSpacesForTabs;
        Editor.NumberOfSpacesForTab = settings.TabSize;

        // About 90 characters per line, plus room for line numbers.
        EditorHost.MaxWidth = settings.ReadableLineWidth ? (settings.FontSize * textScale * 0.6 * 90) + 120 : double.PositiveInfinity;

        OutlineColumn.Width = settings.ShowOutline ? new GridLength(240) : new GridLength(0);
        OutlineList.Visibility = settings.ShowOutline ? Visibility.Visible : Visibility.Collapsed;

        PreviewColumn.Width = settings.ShowPreview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        PreviewBorder.Visibility = settings.ShowPreview ? Visibility.Visible : Visibility.Collapsed;

        if (!needsAnalysis) return;
        if (IsActive || first)
        {
            _analysisTimer.Stop();
            _analysisTimer.Start();
        }
        else
        {
            _analysisStale = true;
        }
    }

    // The settings that analysis depends on, as last applied.
    private bool _settingsApplied;
    private bool _previewShown;
    private bool _outlineShown;
    private bool _remoteImagesShown;

    public void ApplyTheme(ElementTheme theme)
    {
        RequestedTheme = theme;
        Editor.RequestedTheme = theme;
        _preview.SetColorScheme(theme);
        ApplyEditorPalette();
    }

    private void UpdateEmptyHint()
    {
        var empty = Editor.NumberOfLines == 1 && Editor.GetLineText(0).Length == 0;
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Colors the editor for the theme it shows (with "Use Windows setting", the one Windows uses).</summary>
    private void OnSystemColorsChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (!_closed) ApplyEditorPalette(); });

    private void OnTextScaleChanged(Windows.UI.ViewManagement.UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (!_closed) ApplySettings(_settings); });

    private void ApplyEditorPalette()
    {
        var highContrast = _accessibility.HighContrast;
        // In high contrast every token is drawn in the system's text color; bold and italic remain.
        MarkdownHighlightRule.HighContrastText = highContrast ? _uiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.WindowText) : null;
        EditorPalette.Apply(Editor, ActualTheme, highContrast);
    }

    /// <summary>Shows rendered Markdown in the preview; if the preview fails, it says so in its place (see <see cref="PreviewHost.RenderAsync"/>).</summary>
    private Task RefreshPreviewAsync(RenderedMarkdown rendered)
    {
        _preview.Language = rendered.Language ?? DocumentLanguage.Default;
        var html = rendered.Html;
        _preview.SetColorScheme(RequestedTheme);
        _preview.SetDocumentPath(FilePath);
        _preview.LoadRemoteImages = _settings.LoadRemoteImages;
        return _preview.RenderAsync(html);
    }

    /// <summary>The preview failed and let its WebView2 go: render it again now if it is on screen, else once it is.</summary>
    private void OnPreviewNeedsRender()
    {
        if (_closed || !_settings.ShowPreview) return;
        if (IsActive)
        {
            Analyze();
        }
        else
        {
            _analysisStale = true;
        }
    }

    // ---------- Editing ----------

    /// <summary>Runs a formatting command on the current selection.</summary>
    public bool Run(Func<EditorState, LineEdit?> command)
    {
        if (Editor.IsReadOnly) return false;
        var edit = command(EditorAdapter.GetState(Editor));
        if (edit is null) return false;
        EditorAdapter.Apply(Editor, edit);
        OnSelectionChanged();
        return true;
    }

    public void FocusEditor()
    {
        if (!_closed) Editor.Focus(FocusState.Programmatic);
    }

    /// <summary>Whether the keyboard focus is in the editor (not the find bar, outline, or preview).</summary>
    public bool EditorHasFocus
    {
        get
        {
            if (_closed || XamlRoot is null) return false;
            for (var e = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; e is not null; e = VisualTreeHelper.GetParent(e))
            {
                if (ReferenceEquals(e, Editor)) return true;
            }
            return false;
        }
    }

    // ---------- Accessibility ----------

    /// <summary>
    /// The editor control draws its text itself and takes keys through a hidden text box, which has
    /// the keyboard focus while the editor does. A screen reader reads that box, not the document, so
    /// it is named here and the editor says what the caret moves onto (see <see cref="AnnounceSelection"/>).
    /// </summary>
    internal TextBox? InputBox => _inputBox ??= FindDescendant<TextBox>(Editor);

    /// <summary>The last thing the editor told a screen reader (used by the self-test).</summary>
    internal string? LastAnnouncement { get; private set; }

    private void NameInputBox()
    {
        if (InputBox is not { } box) return;
        AutomationProperties.SetName(box, $"{DisplayName}, Markdown editor");
        AutomationProperties.SetHelpText(box, "Press F6 to move to the outline or the preview, and Ctrl+Tab to switch tabs.");
        if (!_inputBoxHooked)
        {
            _inputBoxHooked = true;
            // Arriving in the editor: which line the caret is on, and that line.
            box.GotFocus += (_, _) =>
            {
                var state = EditorAdapter.GetState(Editor);
                _lastSelection = (state.SelectionStart, state.SelectionEnd);
                _editedSinceSelection = false;
                Announce(CaretAnnouncement.DescribeLine(state.Lines, Caret), AutomationNotificationProcessing.All);
            };
        }
    }

    private bool _inputBoxHooked;

    /// <summary>
    /// Says what the caret or selection moved onto (see <see cref="CaretAnnouncement"/>), while the
    /// editor has the focus. Moves made by typing are left to the screen reader's own echo.
    /// </summary>
    internal void AnnounceSelection()
    {
        var state = EditorAdapter.GetState(Editor);
        var selection = (state.SelectionStart, state.SelectionEnd);
        var before = _lastSelection;
        var edited = _editedSinceSelection;
        _lastSelection = selection;
        _editedSinceSelection = false;
        if (InputBox is not { FocusState: not FocusState.Unfocused }) return;
        if (CaretAnnouncement.Describe(state.Lines, before, selection, edited) is { } text)
        {
            Announce(text, AutomationNotificationProcessing.ImportantMostRecent);
        }
    }

    private void Announce(string text, AutomationNotificationProcessing processing)
    {
        LastAnnouncement = text;
        if (InputBox is not { } box) return;
        var peer = FrameworkElementAutomationPeer.FromElement(box) ?? FrameworkElementAutomationPeer.CreatePeerForElement(box);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, processing, text, "markdowny.caret");
    }

    /// <summary>
    /// Moves the focus to the next pane that is shown (F6), or the previous one (Shift+F6): the
    /// outline, the editor, and the preview, in that order, then round again. The way out of the
    /// editor from the keyboard, where Tab indents. Returns false if there is nowhere else to go.
    /// </summary>
    public bool FocusNextPane(bool backwards)
    {
        if (_closed) return false;
        var panes = new List<(DependencyObject Target, Func<bool> Focus)>();
        if (_settings.ShowOutline && OutlineList.Items.Count > 0) panes.Add((OutlineList, FocusOutline));
        panes.Add((Editor, () =>
        {
            // The editor control's Focus returns nothing: its input box says whether it took the focus.
            Editor.Focus(FocusState.Keyboard);
            return InputBox?.Focus(FocusState.Keyboard) ?? true;
        }));
        if (_settings.ShowPreview && _preview.FocusTarget is { } preview) panes.Add((preview, () => preview.Focus(FocusState.Keyboard)));
        if (panes.Count < 2) return false;

        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        var current = panes.FindIndex(p => IsWithin(focused, p.Target));
        // From outside every pane (the find bar, say), F6 starts at the editor.
        var next = current < 0
            ? panes.FindIndex(p => ReferenceEquals(p.Target, Editor))
            : (current + (backwards ? panes.Count - 1 : 1)) % panes.Count;
        return panes[next].Focus();
    }

    /// <summary>Which pane has the keyboard focus: "outline", "editor", "preview", or null (used by the self-test).</summary>
    internal string? FocusedPane =>
        FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused ? null
        : IsWithin(focused, OutlineList) ? "outline"
        : IsWithin(focused, Editor) ? "editor"
        : IsWithin(focused, PreviewBorder) ? "preview"
        : null;

    /// <summary>What a screen reader says for each outline row on screen (used by the self-test).</summary>
    internal IReadOnlyList<string> OutlineRowNames =>
        OutlineList.Items.Select(i => OutlineList.ContainerFromItem(i)).OfType<ListViewItem>().Select(AutomationProperties.GetName).ToList();

    private bool FocusOutline()
    {
        // The row of the caret's section, so the outline reads from where the user is.
        var line = Caret.Line;
        var rows = OutlineList.Items.OfType<OutlineRow>().ToList();
        var row = rows.LastOrDefault(r => r.Line <= line) ?? rows.FirstOrDefault();
        if (row is not null && OutlineList.ContainerFromItem(row) is ListViewItem item) return item.Focus(FocusState.Keyboard);
        return OutlineList.Focus(FocusState.Keyboard);
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject ancestor)
    {
        for (var e = element; e is not null; e = VisualTreeHelper.GetParent(e))
        {
            if (ReferenceEquals(e, ancestor)) return true;
        }
        return false;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>Names each outline row for a screen reader ("Installation, heading level 2").</summary>
    private void OutlineList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is OutlineRow row) AutomationProperties.SetName(args.ItemContainer, row.AutomationName);
    }

    private void Editor_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = IsDown(VirtualKey.Control);
        var alt = IsDown(VirtualKey.Menu);
        var shift = IsDown(VirtualKey.Shift);
        if (ctrl || alt) return;

        e.Handled = e.Key switch
        {
            VirtualKey.Enter when !shift => Run(ListContinuation.OnEnter),
            VirtualKey.Tab => Run(state => ListContinuation.OnTab(state, outdent: shift)),
            _ => false,
        };
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void OnTextChanged()
    {
        UpdateEmptyHint();
        _textVersion++;
        _analysis?.Cancel();
        IsDirty = true;
        Edited?.Invoke(this, EventArgs.Empty);
        _editedSinceSelection = true;
        _analysisTimer.Stop();
        _analysisTimer.Start();
        if (_settings.AutoSave && FilePath is not null)
        {
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }
    }

    private void OnSelectionChanged()
    {
        AnnounceSelection();
        var line = Caret.Line;
        var lineChanged = line != _caretLine;
        _caretLine = line;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        if (lineChanged && _settings.TypewriterMode) Editor.ScrollLineToCenter(line);
        if (lineChanged && _settings.ShowPreview) _ = SyncPreviewScrollAsync();
    }

    /// <summary>
    /// Recomputes statistics, dirty state, outline, and preview after edits pause. Parsing and
    /// rendering run on a worker thread; results are dropped if the text changed in the meantime
    /// (the edit has already scheduled another analysis). Only the selected tab renders its preview:
    /// the others render when they are selected.
    /// </summary>
    private void Analyze() => _ = AnalyzeAsync();

    /// <summary>Time the last analysis held the UI thread (used by the self-test).</summary>
    internal TimeSpan LastAnalysisUiTime { get; private set; }

    /// <summary>How long Markdig took to parse and to render in the last analysis that rendered (used by the self-test).</summary>
    internal (TimeSpan Parse, TimeSpan Render) LastMarkdownTimes { get; private set; }

    /// <summary>Analyses stopped because the text changed while they ran (used by the self-test).</summary>
    internal int CancelledAnalysisCount { get; private set; }

    private async Task AnalyzeAsync()
    {
        if (_closed) return;
        AnalysisStartedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var version = _textVersion;
        var text = Editor.GetText();
        var render = _settings.ShowPreview && IsActive;
        // The outline is also needed with only the preview shown: it scrolls the preview to the caret's heading.
        var outline = _settings.ShowPreview || _settings.ShowOutline;
        _analysis?.Cancel();
        var cancellation = _analysis = new CancellationTokenSource();
        var token = cancellation.Token;
        var previous = _markdown;
        var uiTime = stopwatch.Elapsed;
        var workStarted = System.Diagnostics.Stopwatch.GetTimestamp();

        DocumentStats stats;
        MarkdownSnapshot? snapshot;
        try
        {
            (stats, snapshot) = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var stats = DocumentStats.Compute(text);
                // Parsed only around the edit when it can be (see MarkdownSnapshot), so the outline
                // comes from the same parse as the preview, even with the preview hidden.
                return (stats, render || outline ? MarkdownSnapshot.Update(previous, text, token) : null);
            }, token);
        }
        catch (OperationCanceledException)
        {
            CancelledAnalysisCount++;
            return; // The text changed (or the tab closed); the next analysis is already scheduled.
        }
        finally
        {
            if (_analysis == cancellation) _analysis = null;
            cancellation.Dispose();
        }
        if (_closed) return;
        // Kept even if the text changed meanwhile: the next analysis starts from the closest version.
        if (snapshot is not null) _markdown = snapshot;
        // The pause before the next analysis: longer when analysis takes long, so a large document
        // that has to be parsed whole isn't parsed again at every short pause in typing.
        _analysisTimer.Interval = AnalysisDelayFor(System.Diagnostics.Stopwatch.GetElapsedTime(workStarted));
        if (version != _textVersion) return;
        AnalysisWorkerDoneAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var rendered = render ? snapshot?.Rendered : null;
        var headings = snapshot?.Rendered.Outline;
        if (rendered is not null)
        {
            LastMarkdownTimes = (rendered.ParseTime, rendered.RenderTime);
            LastAnalysisWasIncremental = snapshot!.WasIncremental;
        }

        stopwatch.Restart();
        Stats = stats;
        IsDirty = text != _savedText;
        if (headings is not null)
        {
            _outline = headings;
            _outlineVersion = version;
            UpdateOutlineList();
        }
        // The tab may have lost the selection while the text was rendered (several files opened in a row).
        var show = rendered is not null && IsActive;
        _analysisStale = _settings.ShowPreview && !show;
        if (show) _ = RefreshPreviewAsync(rendered!);
        StatusChanged?.Invoke(this, EventArgs.Empty);
        LastAnalysisUiTime = uiTime + stopwatch.Elapsed;
    }

    /// <summary>Timestamps of the last analysis, for the self-test's timings.</summary>
    internal long AnalysisStartedAt { get; private set; }
    internal long AnalysisWorkerDoneAt { get; private set; }

    /// <summary>Whether the last analysis that rendered parsed only around the edit (used by the self-test).</summary>
    internal bool LastAnalysisWasIncremental { get; private set; }

    /// <summary>
    /// The pause in typing before analysis, from how long the last analysis took: 350 ms, and up to
    /// 1 second when it took over 150 ms, so a document that must be parsed whole isn't parsed
    /// again at every short pause.
    /// </summary>
    internal static TimeSpan AnalysisDelayFor(TimeSpan lastAnalysis) =>
        TimeSpan.FromMilliseconds(Math.Clamp(200 + lastAnalysis.TotalMilliseconds, 350, 1000));

    /// <summary>
    /// Whether this is the selected tab. A tab that isn't selected doesn't render its preview (or
    /// create a WebView2 for it) until it is.
    /// </summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            if (value && _analysisStale) Analyze();
        }
    }

    /// <summary>Shows <see cref="_outline"/> in the outline pane, unless the pane already shows the same headings.</summary>
    private void UpdateOutlineList()
    {
        if (!_settings.ShowOutline) return;
        if (_shownOutline is not null && _shownOutline.SequenceEqual(_outline)) return;
        _shownOutline = _outline;
        var minLevel = _outline.Count == 0 ? 1 : _outline.Min(h => h.Level);
        OutlineList.ItemsSource = _outline
            .Select(h => new OutlineRow(
                h.Title.Length == 0 ? "(untitled)" : h.Title,
                h.Line,
                new Thickness(4 + ((h.Level - minLevel) * 14), 0, 0, 0),
                h.Level == minLevel ? FontWeights.SemiBold : FontWeights.Normal,
                h.Level - minLevel >= 2 ? 0.72 : 1,
                h.Level))
            .ToList();
    }

    private void OutlineList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not OutlineRow row) return;
        GoToLine(row.Line);
    }

    // ---------- Links ----------

    /// <summary>Ctrl+click opens the link under the pointer; the click has already moved the caret there.</summary>
    private void Editor_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) || !string.IsNullOrEmpty(Editor.SelectedText)) return;
        if (OpenLinkAt(Caret) is not null) e.Handled = true;
    }

    /// <summary>Opens the link at <paramref name="position"/>, if there is one, and returns its target.</summary>
    public string? OpenLinkAt(TextPos position)
    {
        if (position.Line < 0 || position.Line >= Editor.NumberOfLines) return null;
        var target = MarkdownLinks.FindAt(Editor.GetLineText(position.Line), position.Col);
        if (target is null) return null;

        var action = LinkAction.ForEditor(target, FilePath);
        switch (action.Kind)
        {
            case LinkActionKind.Heading:
                _ = GoToHeadingAsync(action.Target!);
                break;
            case LinkActionKind.Web:
                ExternalLinks.Open(action.Uri!);
                break;
            case LinkActionKind.File:
                // Markdown files open in a tab; other files are shown in File Explorer, never run.
                LocalLinkClicked?.Invoke(this, action.Target!);
                break;
            case LinkActionKind.BlockedFile:
                BlockedLinkClicked?.Invoke(this, action.Target!);
                break;
        }
        return target;
    }

    public void GoToLine(int line)
    {
        line = Math.Clamp(line, 0, Editor.NumberOfLines - 1);
        Editor.SetCursorPosition(line, 0);
        Editor.ScrollLineToCenter(line);
        OnSelectionChanged();
        FocusEditor();
    }

    /// <summary>
    /// Moves to the heading with this id. If the outline is older than the text (edits since the last
    /// analysis, or neither the outline nor the preview is shown), it is built again on a worker thread
    /// and kept for the next jump.
    /// </summary>
    private async Task GoToHeadingAsync(string id)
    {
        // If the text changes while the outline is built, its line numbers may be out of date: build
        // it again, a few times at most (typing that doesn't stop gives up the jump).
        for (var attempt = 0; _outlineVersion != _textVersion; attempt++)
        {
            if (attempt == 3) return;
            var version = _textVersion;
            var text = Editor.GetText();
            var outline = await Task.Run(() => MarkdownRenderer.BuildOutline(text));
            if (_closed) return;
            if (version != _textVersion) continue;
            _outline = outline;
            _outlineVersion = version;
        }
        var heading = _outline.FirstOrDefault(h => h.Id == id);
        if (heading is not null && !_closed) GoToLine(heading.Line);
    }

    private async Task SyncPreviewScrollAsync()
    {
        var caretLine = Caret.Line;
        var heading = _outline.LastOrDefault(h => h.Line <= caretLine);
        var id = heading?.Id;
        if (id == _lastSyncedHeading) return;
        _lastSyncedHeading = id;
        await _preview.ScrollToHeadingAsync(id);
    }

    // ---------- Find and replace ----------

    // The find bar searches with Markdowny.Core's TextSearch: plain text or regular expressions, with a
    // match count. The editor control's own search is used only to highlight every match of a plain search;
    // it can't highlight a regular expression, so then only the selected match shows.
    private SearchResults? _searchResults;
    private int _searchVersion = -1;

    /// <summary>What the find bar looks for, from its box and toggles.</summary>
    internal SearchQuery CurrentQuery => new(FindBox.Text, MatchCaseToggle.IsChecked == true, WholeWordToggle.IsChecked == true, RegexToggle.IsChecked == true);

    /// <summary>What the find bar's status says (used by the self-test).</summary>
    internal string FindStatusText => FindStatus.Text;

    public void ShowFind(bool replace)
    {
        FindBar.Visibility = Visibility.Visible;
        ReplaceBox.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        ReplaceButtons.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        var selected = Editor.SelectedText;
        if (!string.IsNullOrEmpty(selected) && !selected.Contains('\n') && !selected.Contains('\r'))
        {
            // Selected text is looked for as typed, also with regular expressions on.
            FindBox.Text = RegexToggle.IsChecked == true ? System.Text.RegularExpressions.Regex.Escape(selected) : selected;
        }
        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();
        StartSearch();
    }

    /// <summary>Fills in the find bar and searches (used by the self-test).</summary>
    internal void SetFind(string pattern, bool regex = false, bool matchCase = false, bool wholeWord = false, string replacement = "")
    {
        RegexToggle.IsChecked = regex;
        MatchCaseToggle.IsChecked = matchCase;
        WholeWordToggle.IsChecked = wholeWord;
        ReplaceBox.Text = replacement;
        FindBox.Text = pattern;
        StartSearch();
    }

    public void FindNext(bool backwards = false)
    {
        if (FindBox.Text.Length == 0)
        {
            ShowFind(replace: false);
            return;
        }
        if (_findTimer.IsEnabled)
        {
            // Typed, and the search hasn't run yet: go to the nearest match, as it would have.
            StartSearch();
            return;
        }
        var state = EditorAdapter.GetState(Editor);
        // Forward from the end of the selection, so a selected match moves on; back from its start.
        GoToMatch(backwards ? state.SelectionStart : state.SelectionEnd, backwards);
    }

    /// <summary>Searches again for the find bar's query (typing in it, or a toggle) and selects the nearest match.</summary>
    private void StartSearch()
    {
        _findTimer.Stop();
        _searchResults = null;
        var query = CurrentQuery;
        if (query.Pattern.Length == 0)
        {
            Editor.EndSearch();
            SetFindStatus(string.Empty);
            return;
        }
        if (!query.UseRegex && TextSearch.Build(query, out _) is not null)
        {
            Editor.BeginSearch(query.Pattern, query.WholeWord, query.MatchCase);
        }
        else
        {
            Editor.EndSearch();
        }
        // From the start of the selection: typing more of a word keeps the match it is on.
        GoToMatch(EditorAdapter.GetState(Editor).SelectionStart, backwards: false);
    }

    /// <summary>The matches in the editor's text, searched again only after the text or the query changed.</summary>
    private SearchResults Results()
    {
        if (_searchResults is null || _searchVersion != _textVersion)
        {
            _searchResults = TextSearch.FindAll(EditorAdapter.GetState(Editor).Lines, CurrentQuery);
            _searchVersion = _textVersion;
        }
        return _searchResults;
    }

    private void GoToMatch(TextPos from, bool backwards)
    {
        var results = Results();
        var index = results.Next(from, backwards, out var wrapped);
        if (index >= 0)
        {
            var match = results.Matches[index];
            EditorAdapter.Select(Editor, match.Start, match.End);
            Editor.ScrollLineIntoView(match.Start.Line);
        }
        ShowSearchResult(results, index, wrapped ? (backwards ? "from the end" : "from the top") : null);
    }

    private void ShowSearchResult(SearchResults results, int index, string? note = null)
    {
        var total = results.Truncated ? $"{results.Count:N0}+" : results.Count.ToString("N0");
        var status = results switch
        {
            { Error: { } error } => error,
            { Count: 0 } => "No results",
            _ when index < 0 => results.Count == 1 ? "1 result" : $"{total} results",
            _ => $"{index + 1:N0} of {total}",
        };
        SetFindStatus(note is null || results.Count == 0 ? status : $"{status}, {note}");
    }

    private void SetFindStatus(string text)
    {
        FindStatus.Text = text;
        // A live region: a screen reader says the result without the user moving to it.
        if (text.Length > 0 && (FrameworkElementAutomationPeer.FromElement(FindStatus) ?? FrameworkElementAutomationPeer.CreatePeerForElement(FindStatus)) is { } peer)
        {
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void CloseFind()
    {
        _findTimer.Stop();
        FindBar.Visibility = Visibility.Collapsed;
        Editor.EndSearch();
        _searchResults = null;
        FocusEditor();
    }

    /// <summary>Searches as the query is typed; in a long document, once typing pauses.</summary>
    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (Editor.NumberOfLines < SearchPauseLines || FindBox.Text.Length == 0)
        {
            StartSearch();
            return;
        }
        _findTimer.Stop();
        _findTimer.Start();
    }

    private void FindOptions_Click(object sender, RoutedEventArgs e) => StartSearch();

    private void FindBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                FindNext(backwards: IsDown(VirtualKey.Shift));
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                CloseFind();
                e.Handled = true;
                break;
        }
    }

    private void ReplaceBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                ReplaceNext();
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                CloseFind();
                e.Handled = true;
                break;
        }
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();

    private void FindPrevious_Click(object sender, RoutedEventArgs e) => FindNext(backwards: true);

    private void CloseFind_Click(object sender, RoutedEventArgs e) => CloseFind();

    private void ReplaceNext_Click(object sender, RoutedEventArgs e) => ReplaceNext();

    private void ReplaceAll_Click(object sender, RoutedEventArgs e) => ReplaceAll();

    /// <summary>Replaces the selected match and selects the next; when no match is selected, goes to the next one.</summary>
    internal void ReplaceNext()
    {
        if (_findTimer.IsEnabled) StartSearch(); // The query was typed and not searched for yet.
        var query = CurrentQuery;
        if (query.Pattern.Length == 0) return;
        if (Editor.IsReadOnly)
        {
            SetFindStatus("Read-only");
            return;
        }
        if (!Run(s => TextSearch.ReplaceNext(s, query, ReplaceBox.Text)))
        {
            FindNext();
            return;
        }
        var state = EditorAdapter.GetState(Editor);
        var results = Results();
        var index = results.IndexOf(state.SelectionStart, state.SelectionEnd);
        if (index >= 0) Editor.ScrollLineIntoView(state.SelectionStart.Line);
        ShowSearchResult(results, index);
    }

    /// <summary>Replaces every match as one undo step.</summary>
    internal void ReplaceAll()
    {
        if (_findTimer.IsEnabled) StartSearch(); // The query was typed and not searched for yet.
        var query = CurrentQuery;
        if (query.Pattern.Length == 0) return;
        if (Editor.IsReadOnly)
        {
            SetFindStatus("Read-only");
            return;
        }
        var count = 0;
        if (!Run(s => TextSearch.ReplaceAll(s, query, ReplaceBox.Text, out count)))
        {
            ShowSearchResult(Results(), -1);
            return;
        }
        SetFindStatus(count == 1 ? "Replaced 1 match" : $"Replaced {count:N0} matches");
    }
}
