namespace AegisSync.Application;

// Publishes deep verification reports and opens the Markdown evidence through the report boundary.
public interface IDeepVerificationReportStore
{
    Task<DeepVerificationReportArtifacts> WriteAsync(
        string outputFolder,
        string markdown,
        string json,
        CancellationToken cancellationToken = default);

    /// <summary>Open Markdown from the task's report directory. The caller owns the stream.</summary>
    Stream? OpenMarkdown(string outputFolder) => null;
}

// Identifies the published Markdown and JSON documents for one verification run.
public sealed record DeepVerificationReportArtifacts(
    string OutputFolder,
    string MarkdownReportPath,
    string JsonReportPath);
