namespace AegisSync.Presentation;

public sealed record UiRuntimeDetails(
    string OrchestratorUrl,
    string LayoutFilePath,
    string CrashLogFilePath,
    string RuntimeLogFilePath,
    string CommandLine)
{
    public static UiRuntimeDetails Unknown { get; } = new(
        OrchestratorUrl: "Unknown",
        LayoutFilePath: "Unknown",
        CrashLogFilePath: "Unknown",
        RuntimeLogFilePath: "Unknown",
        CommandLine: "Unknown");
}
