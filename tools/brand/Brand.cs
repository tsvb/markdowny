// markdowny's icon and graphics, drawn in code: the app icon (every size, in Assets/AppIcon.ico),
// the logo, the README banners, and the GitHub social preview.
//
//   dotnet run tools/brand/Brand.cs
//
// Run from the repository root on Windows. SVG is written here; PNG pictures are made from it by
// Microsoft Edge (headless), so the output can differ slightly between Edge versions and fonts.
// The mark: a down feather, the "downy" in markdowny, white on an indigo tile.

using System.Diagnostics;
using System.Globalization;
using System.Text;

var root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root, "markdowny.slnx")))
{
    Console.Error.WriteLine("Run this from the repository root.");
    return 1;
}
var brand = Directory.CreateDirectory(Path.Combine(root, "docs", "brand")).FullName;
var work = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"markdowny-brand-{Guid.NewGuid():N}")).FullName;
try
{
    // The logo, as vector art.
    File.WriteAllText(Path.Combine(brand, "logo.svg"), Mark.Svg(256), Utf8);

    // The app icon: each size drawn for that size, then packed into one .ico.
    int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
    var icons = new List<(int Size, byte[] Png)>();
    foreach (var size in sizes)
    {
        var svg = Path.Combine(work, $"icon-{size}.svg");
        File.WriteAllText(svg, Mark.Svg(size), Utf8);
        icons.Add((size, Edge.Screenshot(svg, Path.Combine(work, $"icon-{size}.png"), size, size, transparent: true)));
    }
    File.WriteAllBytes(Path.Combine(root, "src", "Markdowny", "Assets", "AppIcon.ico"), Ico.Pack(icons));
    File.WriteAllBytes(Path.Combine(brand, "icon-256.png"), icons[^1].Png);

    // The README banner, for light and dark GitHub themes, at twice its shown size.
    foreach (var dark in new[] { false, true })
    {
        var page = Path.Combine(work, $"banner-{(dark ? "dark" : "light")}.html");
        File.WriteAllText(page, Pages.Banner(dark), Utf8);
        var png = Edge.Screenshot(page, Path.Combine(brand, $"banner-{(dark ? "dark" : "light")}.png"), Pages.BannerWidth, Pages.BannerHeight, scale: 2);
        Console.WriteLine($"banner ({(dark ? "dark" : "light")}): {png.Length / 1024} KB");
    }

    // The social preview GitHub shows for links to the repository (uploaded by hand in its settings).
    var social = Path.Combine(work, "social.html");
    File.WriteAllText(social, Pages.Social(), Utf8);
    Edge.Screenshot(social, Path.Combine(brand, "social-preview.png"), 1280, 640);

    Console.WriteLine($"Wrote {brand} and src/Markdowny/Assets/AppIcon.ico ({string.Join(", ", sizes)} px).");
    return 0;
}
finally
{
    try
    {
        Directory.Delete(work, recursive: true);
    }
    catch (IOException)
    {
        // Edge may still hold a file; the temp folder is cleaned later.
    }
}

partial class Program
{
    internal static readonly UTF8Encoding Utf8 = new(false);
}

/// <summary>The feather mark. Drawn in a 256-unit square; smaller sizes drop detail that would only blur.</summary>
static class Mark
{
    public const string Indigo = "#5157E0";
    public const string DeepIndigo = "#26267A";
    public const string Shaft = "#3A3C9E";

    /// <summary>The feather pointing up, centered near (0, 0): narrow leading edge left, wide trailing edge right.</summary>
    const string Vane =
        "M0 58 C-14 50 -26 34 -29 10 C-32 -18 -30 -52 -20 -80 C-14 -94 -6 -104 2 -108 " +
        "C14 -100 30 -82 40 -56 C50 -28 50 6 40 30 C32 48 18 58 0 58 Z";

    /// <summary>Splits in the vane, along the barbs (which run out from the shaft and up toward the tip).</summary>
    static readonly string[] Splits =
    [
        "M50 -30 L44 -20 L14 -4 Z",
        "M48 10 L42 18 L12 26 Z",
        "M-32 -44 L-31 -36 L-8 -22 Z",
    ];

    /// <summary>The fluffy barbs at the base: down.</summary>
    const string Down = "M-2 60 C-12 64 -22 62 -28 54 M0 64 C-8 72 -18 76 -26 74 M2 62 C12 66 22 64 28 56 M2 66 C10 74 20 78 28 76";

    const string Quill = "M1 -100 C4 -40 4 30 0 112";

    /// <summary>The tile and feather as an SVG document <paramref name="size"/> pixels square.</summary>
    public static string Svg(int size) =>
        $"""
        <svg xmlns="http://www.w3.org/2000/svg" width="{size}" height="{size}" viewBox="0 0 256 256">
        {Defs("m")}
        {Tile(size)}
        {Feather(size, "m")}
        </svg>
        """;

    /// <summary>The gradients and the mask that cuts the splits; <paramref name="id"/> keeps ids apart when several marks share a page.</summary>
    public static string Defs(string id) =>
        $"""
        <defs>
          <linearGradient id="{id}-tile" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="{Indigo}"/><stop offset="1" stop-color="{DeepIndigo}"/></linearGradient>
          <linearGradient id="{id}-vane" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="#FFFFFF"/><stop offset="1" stop-color="#D6DBFF"/></linearGradient>
          <mask id="{id}-splits" maskUnits="userSpaceOnUse" x="-200" y="-200" width="400" height="400">
            <rect x="-200" y="-200" width="400" height="400" fill="#fff"/>
            {string.Concat(Splits.Select(d => $"""<path d="{d}" fill="#000"/>"""))}
          </mask>
        </defs>
        """;

    /// <summary>The rounded tile; at small sizes it fills more of the square, as Windows icons do.</summary>
    public static string Tile(int size, string id = "m") => size <= 24
        ? $"""<rect x="8" y="8" width="240" height="240" rx="56" fill="url(#{id}-tile)"/>"""
        : $"""<rect x="16" y="16" width="224" height="224" rx="52" fill="url(#{id}-tile)"/>""";

    /// <summary>
    /// The feather. Down from 64 px and splits from 32 px. Below that, a plainer feather: a dark shaft
    /// would cut it in two, so the shaft is a pale line, and the bare quill below the vane (what tells
    /// a feather from a leaf) is drawn white.
    /// </summary>
    public static string Feather(int size, string id = "m")
    {
        var sb = new StringBuilder();
        var small = size < 32;
        sb.Append(F($"""<g transform="translate(128 {(small ? 122 : 124)}) rotate(36) scale({(small ? 1.12 : 1.0)})">"""));
        if (size >= 64) sb.Append($"""<path d="{Down}" stroke="#E4E7FF" stroke-width="4" stroke-linecap="round" fill="none"/>""");
        var mask = size >= 32 ? $""" mask="url(#{id}-splits)" """ : " ";
        sb.Append($"""<path{mask}fill="url(#{id}-vane)" d="{Vane}"/>""");
        if (small)
        {
            sb.Append($"""<path d="M1 -90 C3 -40 3 10 1 56" stroke="#9EA3F0" stroke-width="10" stroke-linecap="round" fill="none"/>""");
            sb.Append("""<path d="M1 50 C1 70 1 90 0 108" stroke="#FFFFFF" stroke-width="14" stroke-linecap="round" fill="none"/>""");
        }
        else
        {
            sb.Append($"""<path d="{Quill}" stroke="{Shaft}" stroke-width="{(size >= 64 ? 5 : 7)}" stroke-linecap="round" fill="none"/>""");
        }
        sb.Append("</g>");
        return sb.ToString();
    }

    public static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The banner and social preview, as HTML pages for Edge to picture.</summary>
static class Pages
{
    public const int BannerWidth = 1280;
    public const int BannerHeight = 320;

    // The README's own words.
    const string Name = "markdowny";
    const string Tagline = "A fast, lightweight, editor-first Markdown app for Windows";

    const string Fonts = "\"Segoe UI Variable Display\", \"Segoe UI\", sans-serif";
    const string Mono = "\"Cascadia Mono\", Consolas, monospace";

    static string Logo(int size, string id) =>
        $"""<svg width="{size}" height="{size}" viewBox="0 0 256 256">{Mark.Defs(id)}{Mark.Tile(size, id)}{Mark.Feather(size, id)}</svg>""";

    /// <summary>
    /// A small window: Markdown text on the left, with its syntax dimmed as the editor does, and the
    /// rendered page on the right. Drawn from shapes, so it is the same in every picture.
    /// </summary>
    static string Window(bool dark, double scale)
    {
        var (frame, editor, preview, border, text, dim, heading, accent) = dark
            ? ("#2B2B2B", "#1F1F1F", "#0D1117", "#3A3A3A", "#D4D4D4", "#6E6E6E", "#79B8FF", "#5EB3A1")
            : ("#F3F3F3", "#FFFFFF", "#FFFFFF", "#E0E0E0", "#2B2B2B", "#A0A0A0", "#2F5FD0", "#2F8F7A");
        string Row(string marker, string markerColor, int width, string color, int height = 10) =>
            $"""<div class="row"><span class="mk" style="color:{markerColor}">{marker}</span><i style="width:{width}px;height:{height}px;background:{color}"></i></div>""";
        string Line(int width, string color, int height = 8, int indent = 0) =>
            $"""<div class="row" style="padding-left:{indent}px"><i style="width:{width}px;height:{height}px;background:{color}"></i></div>""";
        var ink = dark ? "rgba(212,212,212,.55)" : "rgba(43,43,43,.45)";
        return $"""
            <div class="win" style="transform:scale({Mark.F($"{scale}")});background:{frame};border-color:{border}">
              <div class="bar"><b style="background:{Mark.Indigo}"></b><span style="color:{text}">notes.md</span></div>
              <div class="panes">
                <div class="pane" style="background:{editor};border-color:{border}">
                  {Row("#", dim, 120, heading, 12)}
                  {Line(150, ink)}{Line(110, ink)}
                  {Row("-", accent, 96, ink, 8)}{Row("-", accent, 124, ink, 8)}
                  {Row("**", dim, 64, text, 8)}
                </div>
                <div class="pane" style="background:{preview};border-color:{border}">
                  {Line(132, text, 16)}
                  <div class="rule" style="background:{border}"></div>
                  {Line(168, ink)}{Line(122, ink)}
                  {Line(104, ink, 8, 18)}{Line(132, ink, 8, 18)}
                  {Line(70, text, 8)}
                </div>
              </div>
            </div>
            """;
    }

    const string WindowCss = """
        .win { width: 520px; border: 1px solid; border-radius: 12px; overflow: hidden; transform-origin: right center;
               box-shadow: 0 18px 48px rgba(20, 20, 60, .18); }
        .bar { height: 34px; display: flex; align-items: center; gap: 10px; padding: 0 14px; font: 500 14px var(--ui); }
        .bar b { width: 14px; height: 14px; border-radius: 4px; }
        .panes { display: flex; height: 196px; }
        .pane { flex: 1; padding: 18px 18px; border-top: 1px solid; }
        .pane + .pane { border-left: 1px solid; }
        .row { display: flex; align-items: center; gap: 8px; height: 22px; }
        .row i { display: block; border-radius: 4px; }
        .mk { font: 600 14px var(--mono); min-width: 12px; }
        .rule { height: 1px; margin: 4px 0 8px; }
        """;

    public static string Banner(bool dark)
    {
        var (background, glow, title, body) = dark
            ? ("#13142A", "rgba(81, 87, 224, .35)", "#F2F3FF", "#B9BCE0")
            : ("#F7F7FF", "rgba(81, 87, 224, .16)", "#1B1C4A", "#4A4C7A");
        return $$"""
            <!doctype html><html><head><meta charset="utf-8"><style>
            :root { --ui: {{Fonts}}; --mono: {{Mono}}; }
            html, body { margin: 0; width: {{BannerWidth}}px; height: {{BannerHeight}}px; overflow: hidden; }
            body { background: radial-gradient(900px 420px at 12% 30%, {{glow}}, transparent 70%), {{background}};
                   display: flex; align-items: center; justify-content: space-between; padding: 0 72px; box-sizing: border-box; font-family: var(--ui); }
            .brand { display: flex; align-items: center; gap: 32px; }
            h1 { margin: 0; font: 600 72px/1 var(--ui); letter-spacing: -1.5px; color: {{title}}; }
            p { margin: 14px 0 0; font: 400 22px/1.35 var(--ui); color: {{body}}; max-width: 420px; }
            {{WindowCss}}
            </style></head><body>
              <div class="brand">{{Logo(144, "b")}}<div><h1>{{Name}}</h1><p>{{Tagline}}</p></div></div>
              {{Window(dark, 1.0)}}
            </body></html>
            """;
    }

    /// <summary>1280 by 640, with everything well inside the edges: sites crop it to other shapes.</summary>
    public static string Social() => $$"""
        <!doctype html><html><head><meta charset="utf-8"><style>
        :root { --ui: {{Fonts}}; --mono: {{Mono}}; }
        html, body { margin: 0; width: 1280px; height: 640px; overflow: hidden; }
        body { background: radial-gradient(760px 520px at 50% 0%, rgba(81, 87, 224, .40), transparent 72%), #13142A;
               display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 8px; font-family: var(--ui); }
        .brand { display: flex; align-items: center; gap: 28px; }
        h1 { margin: 0; font: 600 92px/1 var(--ui); letter-spacing: -2px; color: #F2F3FF; }
        p { margin: 10px 0 30px; font: 400 30px var(--ui); color: #B9BCE0; }
        .win { transform-origin: center top; }
        {{WindowCss}}
        </style></head><body>
          <div class="brand">{{Logo(128, "s")}}<h1>{{Name}}</h1></div>
          <p>{{Tagline}}</p>
          {{Window(true, 1.0)}}
        </body></html>
        """;
}

/// <summary>Pictures pages and SVG with Microsoft Edge, headless, in a profile of its own.</summary>
static class Edge
{
    static readonly string Exe = new[]
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
    }.FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("Microsoft Edge wasn't found.");

    // Never the user's own Edge profile, so this never attaches to an Edge they have open.
    static readonly string Profile = Path.Combine(Path.GetTempPath(), "markdowny-brand-edge");

    /// <summary>Saves a picture of <paramref name="source"/> and returns its bytes, after checking its size.</summary>
    public static byte[] Screenshot(string source, string output, int width, int height, int scale = 1, bool transparent = false)
    {
        var start = new ProcessStartInfo(Exe) { UseShellExecute = false };
        foreach (var argument in new[]
        {
            "--headless=new", "--disable-gpu", "--hide-scrollbars", "--no-first-run",
            $"--user-data-dir={Profile}", $"--force-device-scale-factor={scale}", $"--window-size={width},{height}",
            $"--screenshot={output}", new Uri(source).AbsoluteUri,
        })
        {
            start.ArgumentList.Add(argument);
        }
        if (transparent) start.ArgumentList.Insert(0, "--default-background-color=00000000");
        File.Delete(output);
        using (Process.Start(start)!)
        {
            // The msedge.exe started may hand the work to other processes and exit first: wait for the
            // picture, until its size stops changing.
            var deadline = Stopwatch.StartNew();
            long last = -1;
            while (true)
            {
                Thread.Sleep(250);
                var length = File.Exists(output) ? new FileInfo(output).Length : -1;
                if (length > 0 && length == last) break;
                last = length;
                if (deadline.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException($"Edge didn't picture {source}.");
            }
        }
        var png = File.ReadAllBytes(output);
        var (w, h) = (BigEndian(png, 16), BigEndian(png, 20));
        if (w != width * scale || h != height * scale)
        {
            throw new InvalidOperationException($"{Path.GetFileName(output)} is {w}x{h}, not {width * scale}x{height * scale}.");
        }
        return png;
    }

    static int BigEndian(byte[] b, int at) => (b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3];
}

/// <summary>Packs PNG pictures into an .ico file (Windows reads PNG entries at every size since Vista).</summary>
static class Ico
{
    public static byte[] Pack(IReadOnlyList<(int Size, byte[] Png)> images)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0); // Reserved.
        writer.Write((ushort)1); // An icon.
        writer.Write((ushort)images.Count);
        var offset = 6 + (16 * images.Count);
        foreach (var (size, png) in images)
        {
            writer.Write((byte)(size >= 256 ? 0 : size)); // 0 means 256.
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0); // No palette.
            writer.Write((byte)0);
            writer.Write((ushort)1); // Planes.
            writer.Write((ushort)32); // Bits per pixel.
            writer.Write(png.Length);
            writer.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) writer.Write(png);
        writer.Flush();
        return stream.ToArray();
    }
}
