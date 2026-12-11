namespace AegisSync.Infrastructure;

public sealed class FileSystemDeepVerificationReportStore : IDeepVerificationReportStore
{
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

        var markdownPath = Path.Combine(fullOutputFolder, "deep-verification.md");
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
