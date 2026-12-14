# Contributing to markdowny

Thanks for helping. Bug reports, ideas, and pull requests are welcome.

## Getting started

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.
2. Build and test: `dotnet build` and `dotnet test` from the repository root.
3. Run: `dotnet run --project src/Markdowny -- samples/showcase.md`.

## Where code goes

- Editing behavior (formatting commands, list handling), file encoding, Markdown rendering,
  and settings belong in `src/Markdowny.Core`, which has no UI dependencies. Add xUnit tests in
  `tests/Markdowny.Core.Tests` for every change there; the tests describe text with a `|` caret
  or a `[selection]`, which keeps them readable.
- Rules that decide what the app does, even when the app carries them out, belong there too:
  what a link does (`LinkAction`), how to respond to a file changed on disk (`DiskCheck`), the
  scripts the preview runs (`PreviewScripts`), and the message between markdowny processes
  (`OpenRequest`). Tests that use Windows paths take `[WindowsFact]` or `[WindowsTheory]`, so
  they run in CI and skip elsewhere.
- `src/Markdowny` holds the WinUI 3 app. Keep code-behind thin: translate UI events into calls
  to the core library.
- Behavior that needs the real window (file round-trips, WebView2 preview) is covered by the
  self-test in `src/Markdowny/Services/SelfTest.cs`. Extend it when you change those areas, and
  run it with `Markdowny.exe --self-test <log path>`.
  - Add checks to the part they belong to, or add a part to the list in `RunAsync`. A part that
    throws fails, and the run goes on with the next one.
  - Wait for what must happen with `WaitUntil` (or `WaitUntilAsync`), never with a fixed
    `Task.Delay`: a slow CI machine then only takes longer instead of failing. Use `QuietPeriod`
    only to give something that mustn't happen a chance to happen.

## Icon and graphics

The app icon, logo, README banners, and GitHub social preview are drawn in code by
`tools/brand/Brand.cs`. To change them, edit that file and run, from the repository root:

```powershell
dotnet run tools/brand/Brand.cs
```

It writes `src/Markdowny/Assets/AppIcon.ico` and `docs/brand/`, using Microsoft Edge (headless) to
turn SVG into PNG. Commit what it writes: pictures can differ slightly between Edge versions and
installed fonts, so CI doesn't run it. The social preview is uploaded by hand, in the repository's
settings on GitHub.

## Pull requests

- Keep each pull request focused on one change and describe how you tested it.
- `dotnet build` must pass with no warnings (warnings are errors) and all tests must pass.
- CI runs the unit tests and the UI self-test on Windows.

## Releases

Pushing a tag such as `v1.2.3` runs the Release workflow: it builds and self-tests both platforms,
signs markdowny's own files if signing is set up ([docs/signing.md](docs/signing.md)), and publishes
the zips with their checksums and a build provenance attestation. **Actions > Release > Run workflow**
does a dry run of the same steps without publishing.

Each release also carries `winget-manifests-<version>.zip`, the manifests for the Windows Package
Manager. Submitting them to winget-pkgs is a manual step after the release is published; see
[docs/winget.md](docs/winget.md).
