namespace AegisSync.Application;

public interface IDeepVerificationReportStore
{
    Task<DeepVerificationReportArtifacts> WriteAsync(
        string outputFolder,
        string markdown,
        string json,
        CancellationToken cancellationToken = default);
}

public sealed record DeepVerificationReportArtifacts(
    string OutputFolder,
    string MarkdownReportPath,
    string JsonReportPath);
