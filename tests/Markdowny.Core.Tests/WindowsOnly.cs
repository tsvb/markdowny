namespace Markdowny.Core.Tests;

/// <summary>A fact about Windows paths: skipped elsewhere (the app only runs on Windows; CI tests there).</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Uses Windows paths.";
    }
}

/// <summary>A theory about Windows paths: skipped elsewhere (the app only runs on Windows; CI tests there).</summary>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Uses Windows paths.";
    }
}
