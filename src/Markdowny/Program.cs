using Markdowny.Services;

namespace Markdowny;

/// <summary>
/// The entry point (the XAML compiler's own is turned off with DISABLE_XAML_GENERATED_MAIN): a
/// markdowny started while another runs hands its files over and exits before any UI starts.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The self-test always runs on its own, in a window of its own.
        if (!args.Contains("--self-test"))
        {
            var testName = Environment.GetEnvironmentVariable(SingleInstance.TestNameVariable);
            var outcome = SingleInstance.Claim(testName ?? SingleInstance.DefaultName, args);
            if (outcome == SingleInstance.Outcome.Forwarded) return 0;
            // Started by the self-test: report what would have happened, and never open a window
            // (it would use the real settings, and keep the self-test waiting).
            if (testName is not null) return outcome == SingleInstance.Outcome.Primary ? 3 : 2;
        }
        XamlGeneratedProgram.XamlGeneratedMain();
        return 0;
    }
}
