namespace AegisSync.Infrastructure;

// Publishes deep verification report artifacts and opens report files for streaming.
public sealed class FileSystemDeepVerificationReportStore : IDeepVerificationReportStore
{
    private const string MarkdownName = "deep-verification.md";

    public Stream? OpenMarkdown(string outputFolder) => MarkdownReportFile.TryOpen(Path.Combine(outputFolder, MarkdownName));

    public async Task<DeepVerificationReportArtifacts> WriteAsync(
        string outputFolder,
        string markdown,
        string json,
        CancellationToken cancellationToken = default)
    {
        var fullOutputFolder = Path.GetFullPath(outputFolder);
        var root = Path.GetDirectoryName(fullOutputFolder);
        if (!string.IsNullOrWhiteSpace(root))
        {
            FileSystemSetupDataOwnershipMarkerStore.EnsureCreatedOwnedRoot(
                root,
                SetupDataResetTargetKind.DeepVerificationReports,
                "Deep verification report root.",
                DateTimeOffset.UtcNow);
        }

        Directory.CreateDirectory(fullOutputFolder);

        var markdownPath = Path.Combine(fullOutputFolder, MarkdownName);
        var jsonPath = Path.Combine(fullOutputFolder, "deep-verification.json");

        await WriteAtomicAsync(markdownPath, markdown, cancellationToken);
        await WriteAtomicAsync(jsonPath, json, cancellationToken);

        return new DeepVerificationReportArtifacts(fullOutputFolder, markdownPath, jsonPath);
    }

    private static async Task WriteAtomicAsync(
        string path,
        string content,
        CancellationToken cancellationToken)
    {
        var tempPath = path + ".tmp";
        await File.WriteAllTextAsync(tempPath, content, cancellationToken);
        File.Move(tempPath, path, overwrite: true);
    }
}
