using System.Text;
using Markdowny.Core.Markdown;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Markdowny.Services;

/// <summary>
/// Renders the Markdown preview in a WebView2. The page is loaded once and its content replaced
/// on each update, so the scroll position survives re-rendering.
/// </summary>
public sealed class PreviewHost(WebView2 webView)
{
    /// <summary>Serves the preview page itself from %LOCALAPPDATA%\markdowny\preview.</summary>
    private const string ShellHost = "app.markdowny";

    /// <summary>Serves images referenced by the document: https://doc.markdowny/C:/path/to/image.png.</summary>
    private const string DocumentHost = "doc.markdowny";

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

    private static Task<CoreWebView2Environment>? s_environment;
    private static string? s_css;
    private static string? s_shellFolder;

    private Task? _initialization;
    private string? _documentPath;
    private string _lastHtml = string.Empty;
    private string _lastBase = string.Empty;

    public bool IsReady { get; private set; }

    /// <summary>A link to a local file or folder was clicked (the path, not yet checked to exist).</summary>
    public event EventHandler<string>? LocalLinkClicked;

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
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;

        // The preview never navigates away: links are handled by HandleLink.
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith($"https://{ShellHost}/", StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            HandleLink(e.Uri);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            HandleLink(e.Uri);
        };

        core.AddWebResourceRequestedFilter($"https://{DocumentHost}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;

        var loaded = new TaskCompletionSource();
        void OnCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            core.NavigationCompleted -= OnCompleted;
            loaded.TrySetResult();
        }
        core.NavigationCompleted += OnCompleted;
        core.SetVirtualHostNameToFolderMapping(ShellHost, GetShellFolder(), CoreWebView2HostResourceAccessKind.DenyCors);
        core.Navigate($"https://{ShellHost}/index.html");
        await loaded.Task;
        IsReady = true;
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

    /// <summary>Shows rendered Markdown (<see cref="MarkdownRenderer.Render"/>'s HTML body).</summary>
    public async Task RenderAsync(string html)
    {
        await EnsureInitializedAsync();
        var baseHref = BaseHrefFor(_documentPath is null ? null : Path.GetDirectoryName(_documentPath));
        if (html == _lastHtml && baseHref == _lastBase) return;
        _lastHtml = html;
        _lastBase = baseHref;
        await webView.CoreWebView2.ExecuteScriptAsync(
            $"document.querySelector('base').href = {JsString(baseHref)}; document.getElementById('content').innerHTML = {JsString(html)};");
    }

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

    /// <summary>https://doc.markdowny/C:/docs/ for C:\docs; UNC paths become /UNC/server/share/.</summary>
    internal static string BaseHrefFor(string? folder)
    {
        if (folder is null) return $"https://{DocumentHost}/";
        var uri = new Uri(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar);
        var absolute = uri.AbsolutePath.TrimStart('/');
        var path = uri.IsUnc ? $"/UNC/{uri.Host}/{absolute}" : $"/{absolute}";
        return $"https://{DocumentHost}{path}";
    }

    /// <summary>Maps a doc.markdowny URL back to a local file path, or null.</summary>
    internal static string? FilePathFor(Uri uri)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (path.StartsWith("/UNC/", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[5..].Replace('/', '\\');
        path = path.TrimStart('/');
        return path.Length >= 2 && path[1] == ':' ? Path.GetFullPath(path.Replace('/', '\\')) : null;
    }

    /// <summary>Serves image files only, so a document can't make the preview read other files.</summary>
    private void OnWebResourceRequested(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var environment = sender.Environment;
        try
        {
            var path = FilePathFor(new Uri(e.Request.Uri));
            if (path is not null && ImageTypes.TryGetValue(Path.GetExtension(path), out var contentType) && File.Exists(path))
            {
                // Read into memory so the image file isn't kept open (and locked) by the preview.
                var stream = new MemoryStream(File.ReadAllBytes(path)).AsRandomAccessStream();
                e.Response = environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {contentType}\r\nCache-Control: no-cache");
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UriFormatException or ArgumentException)
        {
            // Fall through to 404.
        }
        e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
    }

    private static string GetShellFolder()
    {
        if (s_shellFolder is not null) return s_shellFolder;
        var folder = Path.Combine(App.DataDirectory, "preview");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "index.html"),
            MarkdownRenderer.BuildPage(string.Empty, "Preview", Css, $"https://{DocumentHost}/"), new UTF8Encoding(false));
        return s_shellFolder = folder;
    }

    /// <summary>
    /// Web links open in the browser; "#anchor" links scroll the preview; links to local files
    /// raise <see cref="LocalLinkClicked"/>.
    /// </summary>
    private void HandleLink(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return;
        if (!uri.Host.Equals(DocumentHost, StringComparison.OrdinalIgnoreCase))
        {
            if (uri.Scheme is "http" or "https" or "mailto") _ = Windows.System.Launcher.LaunchUriAsync(uri);
            return;
        }

        var fragment = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : null;
        var path = FilePathFor(uri);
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
        if (path is not null) LocalLinkClicked?.Invoke(this, path);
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
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '<': sb.Append("\\u003c"); break;
                case (char)0x2028: sb.Append("\\u2028"); break;
                case (char)0x2029: sb.Append("\\u2029"); break;
                default:
                    if (c < ' ') sb.Append($"\\u{(int)c:x4}");
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
