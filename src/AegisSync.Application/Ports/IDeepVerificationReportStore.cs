namespace AegisSync.Application;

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

public sealed record DeepVerificationReportArtifacts(
    string OutputFolder,
    string MarkdownReportPath,
    string JsonReportPath);
