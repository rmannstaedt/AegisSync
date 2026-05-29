namespace AegisSync.Presentation;

public sealed record UiRuntimeDetails(
    string MasterUrl,
    string LayoutFilePath,
    string CommandLine)
{
    public static UiRuntimeDetails Unknown { get; } = new(
        MasterUrl: "Unknown",
        LayoutFilePath: "Unknown",
        CommandLine: "Unknown");
}
