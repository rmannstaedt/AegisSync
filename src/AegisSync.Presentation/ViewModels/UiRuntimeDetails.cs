namespace AegisSync.Presentation;

public sealed record UiRuntimeDetails(
    string OrchestratorUrl,
    string LayoutFilePath,
    string CommandLine)
{
    public static UiRuntimeDetails Unknown { get; } = new(
        OrchestratorUrl: "Unknown",
        LayoutFilePath: "Unknown",
        CommandLine: "Unknown");
}
