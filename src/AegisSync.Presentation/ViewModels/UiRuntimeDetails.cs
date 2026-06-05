namespace AegisSync.Presentation;

public sealed record UiRuntimeDetails(
    string OrchestratorUrl,
    string LayoutFilePath,
    string CrashLogFilePath,
    string CommandLine)
{
    public static UiRuntimeDetails Unknown { get; } = new(
        OrchestratorUrl: "Unknown",
        LayoutFilePath: "Unknown",
        CrashLogFilePath: "Unknown",
        CommandLine: "Unknown");
}
