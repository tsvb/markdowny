using System.Runtime.InteropServices;
using System.Text;
using Markdowny.Core.Markdown;
using Markdowny.Core.Preview;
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
public sealed class PreviewHost(WebView2 webView)
{
    /// <summary>Serves the preview page itself from %LOCALAPPDATA%\markdowny\preview.</summary>
    private const string ShellHost = "app.markdowny";

    /// <summary>The preview page that allows remote (https) images, and the one that doesn't.</summary>
    private const string RemotePage = "index.html";
    private const string LocalPage = "index-local.html";

    /// <summary>Larger image files are not shown in the preview.</summary>
    private const long MaxImageBytes = 50L * 1024 * 1024;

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

    /// <summary>
    /// Marks where each group of blocks starts in the page (an HTML comment); random, so a
    /// document's own comments are never taken for one.
    /// </summary>
    private readonly string _marker = "md" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));

    private Task? _initialization;
    private string? _documentPath;
    private string? _page;
    private string? _expectedNavigation;
    // The newest content not yet shown, and whether a loop is showing content now (see RenderAsync).
    private RenderedHtml? _pending;
    private bool _rendering;
    // The grouped content the page shows, with a marker before each group; null if the page shows
    // anything else (nothing yet, ungrouped content, or an update that failed partway).
    private RenderedHtml? _shown;
    // The ungrouped content last shown, to skip showing it again.
    private string _shownText = string.Empty;
    // The base URL of the content shown.
    private string _shownBase = string.Empty;
    // The page didn't keep the markers where they were put; show whole documents until it is reloaded.
    private bool _markersFailed;

    public bool IsReady { get; private set; }

    /// <summary>Whether the preview may load https images from the web (the default).</summary>
    public bool LoadRemoteImages { get; set; } = true;

    /// <summary>Requests for document files the preview has handled, in all previews (used by the self-test).</summary>
    internal static int ResourceRequestCount => Volatile.Read(ref s_resourceRequests);

    /// <summary>When set (by the self-test), records each file path the preview looks up.</summary>
    internal static System.Collections.Concurrent.ConcurrentQueue<string>? ProbedPaths { get; set; }

    /// <summary>A link to a local file or folder was clicked (the path, not yet checked to exist).</summary>
    public event EventHandler<string>? LocalLinkClicked;

    /// <summary>A link to a file the document may not reach (on another computer, for example) was clicked; it isn't followed (see <see cref="PreviewPaths.IsAllowedPath"/>).</summary>
    public event EventHandler<string>? BlockedLinkClicked;

    /// <summary>WebView2 keeps its profile in %LOCALAPPDATA%\markdowny\WebView2 (not beside the exe, which may be read-only).</summary>
    public static Task<CoreWebView2Environment> GetEnvironmentAsync() =>
        s_environment ??= CoreWebView2Environment.CreateWithOptionsAsync(
            null, Path.Combine(App.DataDirectory, "WebView2"), new CoreWebView2EnvironmentOptions()).AsTask();

    public static string Css => s_css ??= LoadCss();

    public Task EnsureInitializedAsync() => _initialization ??= InitializeAsync();

    private async Task InitializeAsync()
    {
        var environment = await GetEnvironmentAsync();
        await webView.EnsureCoreWebView2Async(environment);
        var core = webView.CoreWebView2;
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
            if (_expectedNavigation is not null && e.Uri == _expectedNavigation)
            {
                _expectedNavigation = null;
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

        core.AddWebResourceRequestedFilter($"https://{PreviewPaths.DocumentHost}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.SetVirtualHostNameToFolderMapping(ShellHost, GetShellFolder(), CoreWebView2HostResourceAccessKind.DenyCors);
        await LoadPageAsync();
        IsReady = true;
    }

    /// <summary>Loads the preview page for the <see cref="LoadRemoteImages"/> setting, unless it is already loaded.</summary>
    private async Task LoadPageAsync()
    {
        var page = LoadRemoteImages ? RemotePage : LocalPage;
        if (page == _page) return;
        var core = webView.CoreWebView2;
        var loaded = new TaskCompletionSource();
        void OnCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            core.NavigationCompleted -= OnCompleted;
            loaded.TrySetResult();
        }
        core.NavigationCompleted += OnCompleted;
        _expectedNavigation = $"https://{ShellHost}/{page}";
        _page = page;
        _shown = null;
        _shownText = string.Empty;
        _shownBase = string.Empty;
        _markersFailed = false;
        core.Navigate(_expectedNavigation);
        await loaded.Task;
    }

    public void SetColorScheme(Microsoft.UI.Xaml.ElementTheme theme)
    {
        if (webView.CoreWebView2 is null) return;
        webView.CoreWebView2.Profile.PreferredColorScheme = theme switch
        {
            Microsoft.UI.Xaml.ElementTheme.Light => CoreWebView2PreferredColorScheme.Light,
            Microsoft.UI.Xaml.ElementTheme.Dark => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto,
        };
    }

    /// <summary>Relative image paths and links resolve against the document's folder.</summary>
    public void SetDocumentPath(string? filePath) => _documentPath = filePath;

    /// <summary>
    /// Shows rendered Markdown (<see cref="MarkdownRenderer.Render"/>'s HTML body). Updates run one
    /// at a time, each against what the page shows: content that arrives while one runs waits, and
    /// only the newest waiting content is shown next.
    /// </summary>
    public async Task RenderAsync(RenderedHtml html)
    {
        await EnsureInitializedAsync();
        _pending = html;
        if (_rendering) return;
        _rendering = true;
        try
        {
            while (_pending is { } next)
            {
                _pending = null;
                await ShowAsync(next);
            }
        }
        finally
        {
            _rendering = false;
        }
    }

    private async Task ShowAsync(RenderedHtml html)
    {
        await LoadPageAsync();
        var baseHref = PreviewPaths.BaseHrefFor(_documentPath is null ? null : Path.GetDirectoryName(_documentPath));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        // Relative links and images resolve differently against a new folder, so every node is replaced.
        var sameBase = baseHref == _shownBase;
        var shown = _shown;
        // Whether the page may show markers or another base: then ungrouped content replaces every node.
        var replaceAll = !sameBase || shown is not null;
        try
        {
            if (html.IsGrouped && !_markersFailed)
            {
                // Only the groups that changed are sent; the page keeps the rest, and their layout.
                if (shown is not null && sameBase)
                {
                    var (change, partial) = await Task.Run(() =>
                    {
                        var change = RenderedHtml.Compare(shown, html);
                        return (change, change.IsEmpty ? null : PartialScript(html, change, shown.GroupCount, baseHref, _marker));
                    });
                    if (partial is null)
                    {
                        _shown = html;
                        return;
                    }
                    _shown = null; // Until the page confirms the update.
                    ScriptBuiltAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    LastUpdate = $"partial: {change.NewEnd - change.Start} of {html.GroupCount} groups, {partial.Length / 1024} KB script";
                    if (await RunCountingScriptAsync(partial) == html.GroupCount)
                    {
                        Finish(html, null);
                        return;
                    }
                    // The page didn't have the expected groups: replace them all.
                }

                _shown = null;
                var full = await Task.Run(() => FullScript(html, baseHref, _marker));
                ScriptBuiltAt = System.Diagnostics.Stopwatch.GetTimestamp();
                LastUpdate = $"full: {html.GroupCount} groups, {full.Length / 1024} KB script";
                if (await RunCountingScriptAsync(full) == html.GroupCount)
                {
                    Finish(html, null);
                    return;
                }
                // The page's parser nested a marker inside an element: show whole documents from now on.
                _markersFailed = true;
                replaceAll = true;
            }

            var text = html.ToString();
            if (!replaceAll && text == _shownText) return;
            _shown = null;
            _shownText = string.Empty;
            var script = await Task.Run(() => RenderScript(text, baseHref, replaceAll));
            ScriptBuiltAt = System.Diagnostics.Stopwatch.GetTimestamp();
            LastUpdate = $"whole document: {script.Length / 1024} KB script";
            await webView.CoreWebView2.ExecuteScriptAsync(script);
            Finish(null, text);
        }
        catch
        {
            _shown = null;
            _shownText = string.Empty;
            throw;
        }

        void Finish(RenderedHtml? grouped, string? text)
        {
            _shown = grouped;
            _shownText = text ?? string.Empty;
            _shownBase = baseHref;
            LastRenderTime = stopwatch.Elapsed;
            RenderDoneAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Runs a script that returns the number of markers in the page; -1 if it returned something else.</summary>
    private async Task<int> RunCountingScriptAsync(string script)
    {
        var result = await webView.CoreWebView2.ExecuteScriptAsync(script);
        return int.TryParse(result, out var count) ? count : -1;
    }

    /// <summary>
    /// Parses HTML in an inert &lt;template&gt; (nothing in it loads or runs) and removes elements that
    /// could redirect the page or change how its URLs resolve. Leaves the template in <c>t</c>.
    /// </summary>
    private const string ParseSafely =
        " var t = document.createElement('template'); t.innerHTML = html;" +
        " t.content.querySelectorAll('meta, base, link').forEach(function (e) { e.remove(); });";

    /// <summary>Images that failed to load are tried again at each update (the file may exist now).</summary>
    private const string RetryImages =
        " c.querySelectorAll('img').forEach(function (i) { var s = i.getAttribute('src'); if (s && i.complete && i.naturalWidth === 0) i.setAttribute('src', s); });";

    /// <summary>Collects the top-level markers into <c>m</c>.</summary>
    private const string FindMarkers =
        " var m = []; for (var x = c.firstChild; x; x = x.nextSibling) if (x.nodeType === 8 && x.data === mark) m.push(x);";

    /// <summary>
    /// The script that replaces all content with every group, each after a marker comment.
    /// Returns the number of markers that ended up at the top level, which is the number of groups
    /// unless the page's parser nested one inside an element.
    /// </summary>
    internal static string FullScript(RenderedHtml html, string baseHref, string marker)
    {
        var sb = new StringBuilder(html.Length + (html.GroupCount * (marker.Length + 16)) + 1024);
        sb.Append("(function (html, base, mark) {")
          .Append(" document.querySelector('base').href = base;")
          .Append(ParseSafely)
          .Append(" var c = document.getElementById('content'); c.replaceChildren(t.content);")
          .Append(FindMarkers)
          .Append(" return m.length;")
          .Append("})(");
        AppendGroups(sb, html, 0, html.GroupCount, marker);
        sb.Append(", ").Append(JsString(baseHref)).Append(", ").Append(JsString(marker)).Append(");");
        return sb.ToString();
    }

    /// <summary>
    /// The script that replaces the changed groups: the nodes from the marker of old group
    /// <c>Start</c> up to the marker of old group <c>OldEnd</c> are replaced by the new groups.
    /// The page checks first that it has <paramref name="oldCount"/> markers (it returns -1 and
    /// changes nothing if not), and returns the number of markers afterwards.
    /// </summary>
    internal static string PartialScript(RenderedHtml html, GroupChange change, int oldCount, string baseHref, string marker)
    {
        var sb = new StringBuilder(html.Groups(change.Start, change.NewEnd).Length + ((change.NewEnd - change.Start) * (marker.Length + 16)) + 2048);
        sb.Append("(function (html, base, mark, from, to, total) {")
          .Append(" var c = document.getElementById('content');")
          .Append(FindMarkers)
          .Append(" if (m.length !== total) return -1;")
          .Append(" document.querySelector('base').href = base;")
          .Append(ParseSafely)
          .Append(" var stop = to < total ? m[to] : null;")
          .Append(" if (from < to) { var r = document.createRange(); r.setStartBefore(m[from]);")
          .Append(" if (stop) r.setEndBefore(stop); else r.setEndAfter(c.lastChild); r.deleteContents(); }")
          .Append(" c.insertBefore(t.content, stop);")
          .Append(RetryImages)
          .Append(" var k = 0; for (var y = c.firstChild; y; y = y.nextSibling) if (y.nodeType === 8 && y.data === mark) k++;")
          .Append(" return k;")
          .Append("})(");
        AppendGroups(sb, html, change.Start, change.NewEnd, marker);
        sb.Append(", ").Append(JsString(baseHref)).Append(", ").Append(JsString(marker))
          .Append(", ").Append(change.Start).Append(", ").Append(change.OldEnd).Append(", ").Append(oldCount).Append(");");
        return sb.ToString();
    }

    /// <summary>Appends groups <paramref name="start"/> to <paramref name="end"/> as one JavaScript string, each after its marker.</summary>
    private static void AppendGroups(StringBuilder sb, RenderedHtml html, int start, int end, string marker)
    {
        sb.Append('"');
        for (var i = start; i < end; i++)
        {
            sb.Append("\\u003c!--").Append(marker).Append("--\\u003e");
            AppendJsEscaped(sb, html.Group(i));
        }
        sb.Append('"');
    }

    /// <summary>
    /// The script that shows a whole document that isn't grouped. The HTML is parsed safely (see
    /// <see cref="ParseSafely"/>), then only the top-level nodes that differ from what is shown are
    /// replaced: the nodes that match at the start and at the end stay, so the page keeps their
    /// layout. <paramref name="replaceAll"/> replaces everything, for a new base URL or when the
    /// page shows grouped content.
    /// </summary>
    internal static string RenderScript(string html, string baseHref, bool replaceAll = false) =>
        "(function (html, base, all) {" +
        " document.querySelector('base').href = base;" +
        ParseSafely +
        " var c = document.getElementById('content');" +
        " if (all) { c.replaceChildren(t.content); return; }" +
        " var o = c.childNodes, n = t.content.childNodes, ol = o.length, nl = n.length, s = 0, e = 0;" +
        " while (s < ol && s < nl && o[s].isEqualNode(n[s])) s++;" +
        " while (e < ol - s && e < nl - s && o[ol - 1 - e].isEqualNode(n[nl - 1 - e])) e++;" +
        " var before = e > 0 ? o[ol - e] : null;" +
        " var add = Array.prototype.slice.call(n, s, nl - e);" +
        " for (var i = ol - e - 1; i >= s; i--) c.removeChild(o[i]);" +
        " var f = document.createDocumentFragment(); add.forEach(function (x) { f.appendChild(x); });" +
        " c.insertBefore(f, before);" +
        RetryImages +
        $"}})({JsString(html)}, {JsString(baseHref)}, {(replaceAll ? "true" : "false")});";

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
        if (!IsReady) return;
        var script = id is null
            ? "window.scrollTo(0, 0);"
            : $"(function(){{ var e = document.getElementById({JsString(id)}); if (e) e.scrollIntoView({{ block: 'start' }}); }})();";
        await webView.CoreWebView2.ExecuteScriptAsync(script);
    }

    /// <summary>Runs a script and returns its JSON result (used by the self-test).</summary>
    public Task<string> EvaluateAsync(string script) => webView.CoreWebView2.ExecuteScriptAsync(script).AsTask();

    /// <summary>
    /// Serves image files the document may reach. The file is read on a worker thread, so a slow
    /// disk or network share never blocks the UI.
    /// </summary>
    private async void OnWebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs e)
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
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return;
        if (!uri.Host.Equals(PreviewPaths.DocumentHost, StringComparison.OrdinalIgnoreCase))
        {
            ExternalLinks.Open(uri);
            return;
        }

        var fragment = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : null;
        var path = PreviewPaths.FilePathFor(uri);
        var target = path is null ? null : Path.TrimEndingDirectorySeparator(path);
        var folder = _documentPath is null ? null : Path.GetDirectoryName(_documentPath);
        var samePage = target is null
            ? uri.AbsolutePath == "/"
            : string.Equals(target, _documentPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(target, folder, StringComparison.OrdinalIgnoreCase);
        if (samePage)
        {
            if (fragment is not null) _ = ScrollToHeadingAsync(fragment);
            return;
        }
        if (path is null) return;
        if (PreviewPaths.IsAllowedPath(path, _documentPath))
        {
            LocalLinkClicked?.Invoke(this, path);
        }
        else
        {
            BlockedLinkClicked?.Invoke(this, path);
        }
    }

    private static string LoadCss()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "preview.css");
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    /// <summary>Encodes a string as a JavaScript string literal.</summary>
    public static string JsString(string value)
    {
        var sb = new StringBuilder(value.Length + 16);
        sb.Append('"');
        AppendJsEscaped(sb, value);
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>The characters <see cref="AppendJsEscaped"/> replaces with escapes.</summary>
    private static readonly System.Buffers.SearchValues<char> JsSpecial = System.Buffers.SearchValues.Create(
        string.Concat(Enumerable.Range(0, 0x20).Select(i => (char)i)) + "\"\\<\u2028\u2029");

    /// <summary>
    /// Appends text for the inside of a JavaScript string literal. "&lt;" is escaped too, so the
    /// text can never end a script element.
    /// </summary>
    private static void AppendJsEscaped(StringBuilder sb, ReadOnlySpan<char> value)
    {
        while (true)
        {
            var next = value.IndexOfAny(JsSpecial);
            if (next < 0)
            {
                sb.Append(value);
                return;
            }
            sb.Append(value[..next]);
            var c = value[next];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '<': sb.Append("\\u003c"); break;
                default: sb.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture)); break;
            }
            value = value[(next + 1)..];
        }
    }
}
