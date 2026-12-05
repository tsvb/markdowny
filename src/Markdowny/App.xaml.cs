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

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var arguments = Environment.GetCommandLineArgs().Skip(1).ToList();

        // markdowny.exe --self-test [log path]: exercises the real UI and exits with 0 on success.
        string? selfTestLog = null;
        var selfTestIndex = arguments.IndexOf("--self-test");
        if (selfTestIndex >= 0)
        {
            selfTestLog = arguments.ElementAtOrDefault(selfTestIndex + 1) ?? Path.Combine(DataDirectory, "self-test.log");
            arguments.Clear();
            ExternalLinks.Suppress = true;
        }

        var settingsDirectory = selfTestLog is null ? DataDirectory : Path.Combine(Path.GetTempPath(), $"markdowny-selftest-{Guid.NewGuid():N}");
        s_store = new SettingsStore(Path.Combine(settingsDirectory, "settings.json"));
        Settings = s_store.Load();

        _window = new MainWindow(Settings);
        _window.Activate();

        if (selfTestLog is not null)
        {
            _window.SuppressDialogs = true;
            var exitCode = await SelfTest.RunAsync(_window, selfTestLog);
            try
            {
                Directory.Delete(settingsDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Leave it in the temp folder.
            }
            Environment.Exit(exitCode);
        }

        await _window.OpenStartupFilesAsync(arguments);
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            File.AppendAllText(Path.Combine(DataDirectory, "crash.log"), $"{DateTime.Now:O} {e.Exception}\r\n\r\n");
        }
        catch (IOException)
        {
            // Nothing more we can do.
        }
    }
}
