using System.Runtime.InteropServices;
using System.Text;
using Markdowny.Core.Markdown;
using Markdowny.Core.Preview;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Markdowny.Services;

/// <summary>
/// Renders the Markdown preview in a WebView2. The page is loaded once and its content replaced
/// on each update, so the scroll position survives re-rendering.
/// </summary>
/// <remarks>
/// A document may come from anyone, so the preview treats it as untrusted: the page's
/// Content-Security-Policy blocks scripts, the page never navigates (links are handed to
/// <see cref="HandleLink"/>), and only image files the document may reach are served
/// (see <see cref="PreviewPaths.IsAllowedPath"/>).
/// </remarks>
public sealed class PreviewHost
{
    /// <summary>Serves the preview page itself from %LOCALAPPDATA%\markdowny\preview.</summary>
    private const string ShellHost = "app.markdowny";

    /// <summary>The preview page that allows remote (https) images, and the one that doesn't.</summary>
    private const string RemotePage = "index.html";
    private const string LocalPage = "index-local.html";

    /// <summary>Larger image files are not shown in the preview.</summary>
    private const long MaxImageBytes = 50L * 1024 * 1024;

    /// <summary>After this many failures within <see cref="FailureWindow"/>, the preview stops starting again by itself.</summary>
    private const int MaxFailures = 3;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(1);

    private const string RuntimeMissingMessage =
        "The preview needs the Microsoft Edge WebView2 Runtime. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703, then try again, or restart markdowny.";

    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".svg"] = "image/svg+xml",
    };

    private static int s_resourceRequests;
    private static Task<CoreWebView2Environment>? s_environment;
    private static string? s_css;
    private static string? s_shellFolder;

    /// <summary>Where the WebView2 goes; the preview owns what this shows.</summary>
    private readonly Border _host;

    /// <summary>
    /// Marks where each group of blocks starts in the page (an HTML comment); random, so a
    /// document's own comments are never taken for one.
    /// </summary>
    private readonly string _marker = "md" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));

    /// <summary>Times of recent failures, oldest first (see <see cref="Fail"/>).</summary>
    private readonly Queue<DateTime> _failures = new();

    // The WebView2 and what its page shows: none before the first render, nor after a failure until the next.
    private Session? _session;
    private string? _documentPath;
    private ElementTheme _theme;
    // A message replaced the preview after it failed; it starts again only when asked (see Reload).
    private bool _stopped;
    private bool _closed;

    public PreviewHost(Border host) => _host = host;

    public bool IsReady => _session is { IsReady: true };

    /// <summary>Whether the preview may load https images from the web (the default).</summary>
    public bool LoadRemoteImages { get; set; } = true;

    /// <summary>
    /// Where WebView2 keeps its profile: %LOCALAPPDATA%\markdowny\WebView2, not beside the exe, which
    /// may be read-only. Previews that share a profile share one browser process.
    /// </summary>
    public static string UserDataFolder { get; set; } = Path.Combine(App.DataDirectory, "WebView2");

    /// <summary>Requests for document files the preview has handled, in all previews (used by the self-test).</summary>
    internal static int ResourceRequestCount => Volatile.Read(ref s_resourceRequests);

    /// <summary>When set (by the self-test), records each file path the preview looks up.</summary>
    internal static System.Collections.Concurrent.ConcurrentQueue<string>? ProbedPaths { get; set; }

    /// <summary>The message shown in place of the preview, if it stopped (used by the self-test).</summary>
    internal string? Message { get; private set; }

    /// <summary>
    /// What takes the keyboard focus for the preview: the WebView2, or the message shown in its place;
    /// null when there is neither.
    /// </summary>
    public UIElement? FocusTarget => (UIElement?)_session?.View ?? _host.Child;

    /// <summary>The current page's WebView2 core, if it has one (used by the self-test).</summary>
    internal CoreWebView2? Core => _session?.Core;

    /// <summary>A link to a local file or folder was clicked (the path, not yet checked to exist).</summary>
    public event EventHandler<string>? LocalLinkClicked;

    /// <summary>A link to a file the document may not reach (on another computer, for example) was clicked; it isn't followed (see <see cref="PreviewPaths.IsAllowedPath"/>).</summary>
    public event EventHandler<string>? BlockedLinkClicked;

    /// <summary>
    /// The preview failed and let its WebView2 go: render again (now, if the preview is on screen),
    /// and a new one starts.
    /// </summary>
    public event EventHandler? NeedsRender;

    public static Task<CoreWebView2Environment> GetEnvironmentAsync() =>
        s_environment ??= CoreWebView2Environment.CreateWithOptionsAsync(null, UserDataFolder, new CoreWebView2EnvironmentOptions
        {
            // Windows 11's thin scroll bars, like the editor's, instead of the web's classic ones.
            ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay,
        }).AsTask();

    public static string Css => s_css ??= LoadCss();

    /// <summary>
    /// A WebView2 and the page it shows. When the page or browser fails, the whole session is
    /// ended and a new one started; work still running for an ended session changes nothing.
    /// </summary>
    private sealed class Session(WebView2 view)
    {
        public readonly WebView2 View = view;
        /// <summary>Canceled when the session ends, so nothing waits on its page forever.</summary>
        public readonly CancellationTokenSource EndedSource = new();
        public CoreWebView2? Core;
        public Task<CoreWebView2Environment>? Environment;
        public Task? Initialization;
        public bool IsReady;
        public bool Ended;
        public string? Page;
        public string? ExpectedNavigation;
        // The newest content not yet shown, and whether a loop is showing content now (see RenderAsync).
        public RenderedHtml? Pending;
        public bool Rendering;
        // The grouped content the page shows, with a marker before each group; null if the page shows
        // anything else (nothing yet, ungrouped content, or an update that failed partway).
        public RenderedHtml? Shown;
        // The ungrouped content last shown, to skip showing it again.
        public string ShownText = string.Empty;
        // The base URL of the content shown.
        public string ShownBase = string.Empty;
        // The page's lang attribute as last set (see Language); null until set on this page.
        public string? ShownLanguage;
        // The page didn't keep the markers where they were put; show whole documents until it is reloaded.
        public bool MarkersFailed;
    }

    private Session StartSession()
    {
        // Not white: in dark mode the preview would flash white while its page loads. The page then
        // paints the document surface's color itself (see preview.css).
        var view = new WebView2 { DefaultBackgroundColor = Microsoft.UI.Colors.Transparent };
        _host.Child = view;
        Message = null;
        return new Session(view);
    }

    private async Task InitializeAsync(Session session)
    {
        var environmentTask = session.Environment = GetEnvironmentAsync();
        CoreWebView2Environment environment;
        try
        {
            environment = await environmentTask;
        }
        catch
        {
            // Not kept: the next preview tries again (the runtime may have been installed meanwhile).
            if (s_environment == environmentTask) s_environment = null;
            throw;
        }
        // Keys pressed in the page pass through the app first, so its shortcuts (Ctrl+Tab, Ctrl+S,
        // F3...) work while the preview has the focus, as they do everywhere else in the window.
        var controllerOptions = environment.CreateCoreWebView2ControllerOptions();
        controllerOptions.AllowHostInputProcessing = true;
        await session.View.EnsureCoreWebView2Async(environment, controllerOptions);
        var core = session.Core = session.View.CoreWebView2;
        if (session.Ended)
        {
            // Ended while the WebView2 started (see End): release it now that it can be.
            CloseView(session);
            return;
        }

        var settings = core.Settings;
        settings.AreDevToolsEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        // The page runs no script of its own: content is set with ExecuteScriptAsync, which this
        // setting doesn't affect. Nothing talks back to the app from the page either.
        settings.IsScriptEnabled = false;
        settings.IsWebMessageEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.AreDefaultScriptDialogsEnabled = false;

        // The preview only navigates to its own page: links are handled by HandleLink.
        core.NavigationStarting += (_, e) =>
        {
            if (session.ExpectedNavigation is not null && e.Uri == session.ExpectedNavigation)
            {
                session.ExpectedNavigation = null;
                return;
            }
            e.Cancel = true;
            if (!e.Uri.StartsWith($"https://{ShellHost}/", StringComparison.OrdinalIgnoreCase)) HandleLink(e.Uri);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            HandleLink(e.Uri);
        };
        core.ProcessFailed += (_, e) => OnProcessFailed(session, e.ProcessFailedKind);

        core.AddWebResourceRequestedFilter($"https://{PreviewPaths.DocumentHost}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (sender, e) => SafeAsync.Run(() => ServeFileAsync(sender, e), logOnly: true);
        core.SetVirtualHostNameToFolderMapping(ShellHost, GetShellFolder(), CoreWebView2HostResourceAccessKind.DenyCors);
        ApplyColorScheme(core);
        await LoadPageAsync(session);
        session.IsReady = true;
    }

    /// <summary>Loads the preview page for the <see cref="LoadRemoteImages"/> setting, unless it is already loaded.</summary>
    private async Task LoadPageAsync(Session session)
    {
        var page = LoadRemoteImages ? RemotePage : LocalPage;
        if (page == session.Page) return;
        var core = session.Core!;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            core.NavigationCompleted -= OnCompleted;
            loaded.TrySetResult();
        }
        core.NavigationCompleted += OnCompleted;
        // A page whose process fails may never finish loading.
        using var ended = session.EndedSource.Token.Register(() => loaded.TrySetCanceled());
        session.ExpectedNavigation = $"https://{ShellHost}/{page}";
        session.Page = page;
        session.Shown = null;
        session.ShownText = string.Empty;
        session.ShownBase = string.Empty;
        session.ShownLanguage = null;
        session.MarkersFailed = false;
        core.Navigate(session.ExpectedNavigation);
        await loaded.Task;
    }

    public void SetColorScheme(ElementTheme theme)
    {
        _theme = theme;
        if (_session?.Core is { } core) ApplyColorScheme(core);
    }

    private void ApplyColorScheme(CoreWebView2 core)
    {
        try
        {
            core.Profile.PreferredColorScheme = _theme switch
            {
                ElementTheme.Light => CoreWebView2PreferredColorScheme.Light,
                ElementTheme.Dark => CoreWebView2PreferredColorScheme.Dark,
                _ => CoreWebView2PreferredColorScheme.Auto,
            };
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // Its browser process ended: the next page gets the scheme when it starts.
        }
    }

    /// <summary>Relative image paths and links resolve against the document's folder.</summary>
    public void SetDocumentPath(string? filePath) => _documentPath = filePath;

    /// <summary>
    /// The language of the document shown, for the page's <c>lang</c> attribute (see
    /// <see cref="DocumentLanguage"/>); null for none. Applied with the next render.
    /// </summary>
    public string? Language
    {
        get => _language;
        set => _language = DocumentLanguage.Valid(value);
    }

    private string? _language = DocumentLanguage.Default;

    /// <summary>
    /// Shows rendered Markdown (<see cref="MarkdownRenderer.Render"/>'s HTML body), starting a
    /// WebView2 first if there is none. Updates run one at a time, each against what the page shows:
    /// content that arrives while one runs waits, and only the newest waiting content is shown next.
    /// A failure doesn't throw: the preview starts again, or says why it can't (see <see cref="Fail"/>).
    /// </summary>
    public async Task RenderAsync(RenderedHtml html)
    {
        if (_closed || _stopped) return;
        var session = _session ??= StartSession();
        session.Pending = html;
        if (session.Rendering) return;
        session.Rendering = true;
        try
        {
            await (session.Initialization ??= InitializeAsync(session));
            while (!session.Ended && session.Pending is { } next)
            {
                session.Pending = null;
                await ShowAsync(session, next);
            }
        }
        catch (Exception) when (session.Ended)
        {
            // The tab closed, or the page failed and was let go, while this ran.
        }
        catch (Exception ex)
        {
            // Whatever went wrong, a new WebView2 may work: the preview starts again rather than end the app.
            ErrorLog.Write(ex);
            Fail(session);
        }
        finally
        {
            session.Rendering = false;
        }
    }

    /// <summary>
    /// WebView2 restarts its other processes itself. A page that stops responding is reported again
    /// and again while it does, which a long document can cause, so only processes that ended count.
    /// </summary>
    private void OnProcessFailed(Session session, CoreWebView2ProcessFailedKind kind)
    {
        if (kind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
        ErrorLog.Write($"The preview's {(kind == CoreWebView2ProcessFailedKind.BrowserProcessExited ? "browser" : "page")} process ended.");
        // Every preview used that browser process: the next one starts a new environment (once:
        // another preview may already have).
        if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited && s_environment == session.Environment) s_environment = null;
        // Not from inside WebView2's own event.
        _host.DispatcherQueue.TryEnqueue(() => Fail(session));
    }

    /// <summary>
    /// The session's page or browser failed: its WebView2 is let go, and the preview asks to be
    /// rendered again, which starts a new one. If the WebView2 Runtime is missing, or the preview
    /// keeps failing, a message takes its place until the user tries again.
    /// </summary>
    private void Fail(Session session)
    {
        if (session != _session || _closed) return;
        End(session);
        _session = null;
        _host.Child = null;
        // Its browser process may have ended too (a script can fail before ProcessFailed says so):
        // the next page starts with a new environment, which uses the old browser process if it lives.
        if (s_environment == session.Environment) s_environment = null;

        var now = DateTime.UtcNow;
        while (_failures.Count > 0 && now - _failures.Peek() > FailureWindow) _failures.Dequeue();
        _failures.Enqueue(now);
        if (!IsRuntimeInstalled())
        {
            ShowMessage(RuntimeMissingMessage);
        }
        else if (_failures.Count >= MaxFailures)
        {
            ShowMessage($"The preview stopped working {_failures.Count} times in the last minute, so it won't restart by itself. Details are in {ErrorLog.FilePath}.");
        }
        else
        {
            NeedsRender?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shows a message in place of the preview, with a button to try again.</summary>
    private void ShowMessage(string text)
    {
        _stopped = true;
        Message = text;
        var retry = new Button { Content = "Try again" };
        retry.Click += (_, _) => Reload();
        _host.Child = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                retry,
            },
        };
    }

    /// <summary>Starts the preview again after it stopped (the message's button).</summary>
    internal void Reload()
    {
        if (_closed) return;
        _stopped = false;
        _failures.Clear();
        NeedsRender?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lets the WebView2 go for good: the tab closed.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        if (_session is { } session) End(session);
        _session = null;
    }

    /// <summary>
    /// Ends a session: its WebView2 is closed, or, if it is still starting, closed once it has
    /// started (see <see cref="InitializeAsync"/>). One that never started is left alone.
    /// </summary>
    private static void End(Session session)
    {
        if (session.Ended) return;
        session.Ended = true;
        session.IsReady = false;
        session.EndedSource.Cancel();
        if (session.Core is not null) CloseView(session);
    }

    private static void CloseView(Session session)
    {
        try
        {
            session.View.Close();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // Already gone with its browser process.
        }
    }

    /// <summary>Whether a WebView2 Runtime is installed. A missing one is reported by an exception or by no version.</summary>
    internal static bool IsRuntimeInstalled(string? browserFolder = null)
    {
        try
        {
            return !string.IsNullOrEmpty(browserFolder is null
                ? CoreWebView2Environment.GetAvailableBrowserVersionString()
                : CoreWebView2Environment.GetAvailableBrowserVersionString(browserFolder));
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException or DirectoryNotFoundException or ArgumentException)
        {
            return false;
        }
    }

    private async Task ShowAsync(Session session, RenderedHtml html)
    {
        await LoadPageAsync(session);
        var core = session.Core!;
        // Before the content, so a screen reader reads it in its language from the first word.
        if (Language != session.ShownLanguage)
        {
            // Language is a validated tag (letters, digits, hyphens), or empty to remove the attribute.
            await core.ExecuteScriptAsync(Language is null
                ? "document.documentElement.removeAttribute('lang')"
                : $"document.documentElement.lang = '{Language}'");
            session.ShownLanguage = Language;
        }
        var baseHref = PreviewPaths.BaseHrefFor(_documentPath is null ? null : Path.GetDirectoryName(_documentPath));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        // Relative links and images resolve differently against a new folder, so every node is replaced.
        var sameBase = baseHref == session.ShownBase;
        var shown = session.Shown;
        // Whether the page may show markers or another base: then ungrouped content replaces every node.
        var replaceAll = !sameBase || shown is not null;
        try
        {
            if (html.IsGrouped && !session.MarkersFailed)
            {
                // Only the groups that changed are sent; the page keeps the rest, and their layout.
                if (shown is not null && sameBase)
                {
                    var (change, partial) = await Task.Run(() =>
                    {
                        var change = RenderedHtml.Compare(shown, html);
                        return (change, change.IsEmpty ? null : PreviewScripts.PartialScript(html, change, shown.GroupCount, baseHref, _marker));
                    });
                    if (partial is null)
                    {
                        session.Shown = html;
                        return;
                    }
                    session.Shown = null; // Until the page confirms the update.
                    ScriptBuiltAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    LastUpdate = $"partial: {change.NewEnd - change.Start} of {html.GroupCount} groups, {partial.Length / 1024} KB script";
                    if (await RunCountingScriptAsync(core, partial) == html.GroupCount)
                    {
                        Finish(html, null);
                        return;
                    }
                    // The page didn't have the expected groups: replace them all.
                }

                session.Shown = null;
                var full = await Task.Run(() => PreviewScripts.FullScript(html, baseHref, _marker));
                ScriptBuiltAt = System.Diagnostics.Stopwatch.GetTimestamp();
                LastUpdate = $"full: {html.GroupCount} groups, {full.Length / 1024} KB script";
                if (await RunCountingScriptAsync(core, full) == html.GroupCount)
                {
                    Finish(html, null);
                    return;
                }
                // The page's parser nested a marker inside an element: show whole documents from now on.
                session.MarkersFailed = true;
                replaceAll = true;
            }

            var text = html.ToString();
            if (!replaceAll && text == session.ShownText) return;
            session.Shown = null;
            session.ShownText = string.Empty;
            var script = await Task.Run(() => PreviewScripts.RenderScript(text, baseHref, replaceAll));
            ScriptBuiltAt = System.Diagnostics.Stopwatch.GetTimestamp();
            LastUpdate = $"whole document: {script.Length / 1024} KB script";
            await core.ExecuteScriptAsync(script);
            Finish(null, text);
        }
        catch
        {
            session.Shown = null;
            session.ShownText = string.Empty;
            throw;
        }

        void Finish(RenderedHtml? grouped, string? text)
        {
            session.Shown = grouped;
            session.ShownText = text ?? string.Empty;
            session.ShownBase = baseHref;
            LastRenderTime = stopwatch.Elapsed;
            RenderDoneAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Runs a script that returns the number of markers in the page; -1 if it returned something else.</summary>
    private static async Task<int> RunCountingScriptAsync(CoreWebView2 core, string script)
    {
        var result = await core.ExecuteScriptAsync(script);
        return int.TryParse(result, out var count) ? count : -1;
    }

    /// <summary>The comment text that marks each group in the page (used by the self-test).</summary>
    internal string Marker => _marker;

    /// <summary>What the last update sent (used by the self-test).</summary>
    internal string LastUpdate { get; private set; } = string.Empty;

    /// <summary>How long the last content update took in the page (used by the self-test).</summary>
    internal TimeSpan LastRenderTime { get; private set; }

    /// <summary>Timestamps of the last content update, for the self-test's timings.</summary>
    internal long ScriptBuiltAt { get; private set; }
    internal long RenderDoneAt { get; private set; }

    public async Task ScrollToHeadingAsync(string? id)
    {
        if (_session is not { IsReady: true, Core: { } core }) return;
        var script = PreviewScripts.ScrollTo(id);
        try
        {
            await core.ExecuteScriptAsync(script);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // The page failed meanwhile, and starts again (see OnProcessFailed).
        }
    }

    /// <summary>Runs a script and returns its JSON result (used by the self-test).</summary>
    public Task<string> EvaluateAsync(string script) =>
        (_session?.Core ?? throw new InvalidOperationException("The preview has no page.")).ExecuteScriptAsync(script).AsTask();

    /// <summary>
    /// Serves image files the document may reach. The file is read on a worker thread, so a slow
    /// disk or network share never blocks the UI.
    /// </summary>
    private async Task ServeFileAsync(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        Interlocked.Increment(ref s_resourceRequests);
        var deferral = e.GetDeferral();
        try
        {
            var url = e.Request.Uri;
            var documentPath = _documentPath;
            var image = await Task.Run(() => ReadImage(url, documentPath));
            var environment = sender.Environment;
            e.Response = image is { } found
                ? environment.CreateWebResourceResponse(new MemoryStream(found.Bytes).AsRandomAccessStream(), 200, "OK", $"Content-Type: {found.ContentType}\r\nCache-Control: no-cache")
                : environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // The preview was closed while the file was being read.
        }
        finally
        {
            try
            {
                deferral.Complete();
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException)
            {
                // Closed: nothing is waiting for the response.
            }
        }
    }

    /// <summary>Reads an image file for a doc.markdowny URL, or returns null if it may not or can't be shown.</summary>
    private static (byte[] Bytes, string ContentType)? ReadImage(string url, string? documentPath)
    {
        try
        {
            var path = PreviewPaths.FilePathFor(new Uri(url));
            if (path is null || !PreviewPaths.IsAllowedPath(path, documentPath)) return null;
            if (!ImageTypes.TryGetValue(Path.GetExtension(path), out var contentType)) return null;
            ProbedPaths?.Enqueue(path);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxImageBytes) return null;
            // Read into memory so the image file isn't kept open (and locked) by the preview.
            return (File.ReadAllBytes(path), contentType);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string GetShellFolder()
    {
        if (s_shellFolder is not null) return s_shellFolder;
        var folder = Path.Combine(App.DataDirectory, "preview");
        Directory.CreateDirectory(folder);
        var baseHref = $"https://{PreviewPaths.DocumentHost}/";
        File.WriteAllText(Path.Combine(folder, RemotePage),
            MarkdownRenderer.BuildPage(string.Empty, "Preview", Css, baseHref, allowRemoteImages: true), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(folder, LocalPage),
            MarkdownRenderer.BuildPage(string.Empty, "Preview", Css, baseHref, allowRemoteImages: false), new UTF8Encoding(false));
        return s_shellFolder = folder;
    }

    /// <summary>
    /// Web links open in the browser; "#anchor" links scroll the preview; links to local files
    /// the document may reach raise <see cref="LocalLinkClicked"/>.
    /// </summary>
    private void HandleLink(string link)
    {
        var action = LinkAction.ForPreview(link, _documentPath);
        switch (action.Kind)
        {
            case LinkActionKind.Heading:
                _ = ScrollToHeadingAsync(action.Target);
                break;
            case LinkActionKind.Web:
                ExternalLinks.Open(action.Uri!);
                break;
            case LinkActionKind.File:
                LocalLinkClicked?.Invoke(this, action.Target!);
                break;
            case LinkActionKind.BlockedFile:
                BlockedLinkClicked?.Invoke(this, action.Target!);
                break;
        }
    }

    private static string LoadCss()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "preview.css");
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }
}
