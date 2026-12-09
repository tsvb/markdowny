using Markdowny.Core.Settings;
using Markdowny.Services;
using Microsoft.UI.Xaml;

namespace Markdowny;

public partial class App : Application
{
    private static SettingsStore? s_store;
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    /// <summary>%LOCALAPPDATA%\markdowny: settings, WebView2 profile, crash log.</summary>
    public static string DataDirectory => SettingsStore.DefaultDirectory;

    public static AppSettings Settings { get; private set; } = new();

    public static void SaveSettings() => s_store?.Save(Settings);

    /// <summary>The files open when markdowny last closed; kept beside the settings.</summary>
    public static SessionStore? Session { get; private set; }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var arguments = Environment.GetCommandLineArgs().Skip(1).ToList();

        // markdowny.exe --self-test [log path] [--screenshots folder]: exercises the real UI and exits
        // with 0 on success; with --screenshots it also saves pictures of the dialogs it can't check.
        string? selfTestLog = null;
        string? screenshots = null;
        var selfTestIndex = arguments.IndexOf("--self-test");
        if (selfTestIndex >= 0)
        {
            var screenshotsIndex = arguments.IndexOf("--screenshots");
            if (screenshotsIndex >= 0) screenshots = arguments.ElementAtOrDefault(screenshotsIndex + 1);
            selfTestLog = arguments.ElementAtOrDefault(selfTestIndex + 1) is { } log && !log.StartsWith("--", StringComparison.Ordinal)
                ? log
                : Path.Combine(DataDirectory, "self-test.log");
            arguments.Clear();
            ExternalLinks.Suppress = true;
            // A WebView2 profile of its own: the self-test ends browser processes on purpose, and those
            // of the real profile may be showing the previews of a markdowny the user has open.
            PreviewHost.UserDataFolder = Path.Combine(DataDirectory, "WebView2-selftest");
        }

        var settingsDirectory = selfTestLog is null ? DataDirectory : Path.Combine(Path.GetTempPath(), $"markdowny-selftest-{Guid.NewGuid():N}");
        if (selfTestLog is not null)
        {
            // Beside the self-test's log rather than in the settings folder, which is deleted at the
            // end: a run that crashes or hangs leaves it for CI to show. Each run starts it afresh.
            ErrorLog.FilePath = Path.GetFullPath(selfTestLog) + ".crash.log";
            try
            {
                File.Delete(ErrorLog.FilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The self-test reports anything left in it.
            }
        }
        s_store = new SettingsStore(Path.Combine(settingsDirectory, "settings.json"));
        Settings = s_store.Load();
        Session = new SessionStore(settingsDirectory);

        _window = new MainWindow(Settings);
        _window.Activate();
        // Files sent by markdowny processes started meanwhile (they waited for the window) open here.
        SingleInstance.Primary?.Accept(_window.DispatcherQueue, _window.OpenFromOtherInstance);

        if (selfTestLog is not null)
        {
            _window.SuppressDialogs = true;
            var exitCode = await SelfTest.RunAsync(_window, selfTestLog, screenshots);
            try
            {
                Directory.Delete(settingsDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Leave it in the temp folder.
            }
            Environment.Exit(exitCode);
        }

        var window = _window;
        SafeAsync.Run(async () =>
        {
            // The files from last time first, then the ones markdowny was started with (selected last).
            // Those open whatever happens to the restore: they are what the user asked for now.
            try
            {
                await window.RestoreSessionAsync();
            }
            finally
            {
                await window.OpenStartupFilesAsync(arguments);
            }
        });
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e) =>
        ErrorLog.Write(e.Exception);
}
