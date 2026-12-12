using System.Runtime.CompilerServices;

namespace AegisSync.Presentation.Wpf.Tests;

// Gates the opt-in scenario so the standard test run stays isolated.
public sealed class UiFactAttribute : FactAttribute
{
    public UiFactAttribute(
        [CallerFilePath] string? sourceFilePath = null,
        [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "WPF UI automation tests require Windows.";
            return;
        }

        if (!string.Equals(Environment.GetEnvironmentVariable("AEGISSYNC_RUN_UI_TESTS"), "1",
                StringComparison.Ordinal))
        {
            Skip = "Set AEGISSYNC_RUN_UI_TESTS=1 to run WPF UI automation tests.";
        }
    }
}
