namespace AegisSync.Application;

public sealed class MasterStagingService
{
    public const string StagingRootFolderName = ".AegisSyncStaging";

    private readonly IFileSystem _fs;
    private readonly IReadyMarkerWriter _markerWriter;
    private readonly IClock _clock;
    private readonly IReadyMarkerTrustService _trustService;

    public MasterStagingService(
        IFileSystem fs,
        IReadyMarkerWriter markerWriter,
        IClock clock,
        IReadyMarkerTrustService? trustService = null)
    {
        _fs = fs;
        _markerWriter = markerWriter;
        _clock = clock;
        _trustService = trustService ?? UnpairedReadyMarkerTrustService.Instance;
    }

    public async Task<StageOutcome> StageFileAsync(
        string sourcePath,
        string finalDestinationPath,
        string endpointJobsFolder,
        RelativeFilePath? relativePath = null,
        string? runId = null,
        string? actionId = null,
        FinalizationMode finalizationMode = FinalizationMode.CreateNew,
        long? expectedDestinationSizeBytes = null,
        DateTimeOffset? expectedDestinationLastModifiedUtc = null,
        string? expectedSourceChecksum = null,
        string? expectedSourceChecksumAlgorithm = null,
        CancellationToken cancellationToken = default,
        IProgress<CopyProgress>? copyProgress = null)
    {
        var resolvedRunId = string.IsNullOrWhiteSpace(runId) ? Guid.NewGuid().ToString("N") : runId;
        var resolvedActionId = string.IsNullOrWhiteSpace(actionId) ? "act-0001" : actionId;

        // Use the caller-supplied relative path when given (preserves subpath like sub/file.bin).
        // Otherwise fall back to deriving from the destination filename — single-file stage paths.
        RelativeFilePath relative;
        if (relativePath is not null)
        {
            relative = relativePath;
        }
        else
        {
            var relativeName = Path.GetFileName(finalDestinationPath);
            if (string.IsNullOrWhiteSpace(relativeName))
                throw new ArgumentException("finalDestinationPath must include a filename.", nameof(finalDestinationPath));
            relative = RelativeFilePath.Parse(relativeName);
        }

        // Staging root = destination-volume\.AegisSyncStaging\incoming\
        var stagingRoot = ResolveStagingRoot(finalDestinationPath);
        var incomingDir = Path.Combine(stagingRoot, "incoming");
        _fs.EnsureDirectory(incomingDir);

        var stagedName = StagedPayloadName.Generate(resolvedRunId, resolvedActionId, relative);
        var stagedPath = Path.Combine(incomingDir, stagedName);

        // Stream + hash.
        var copyOutcome = await _fs.CopyWithHashAsync(sourcePath, stagedPath, cancellationToken, copyProgress);
        if (copyOutcome.Status != FileStatus.Ok || copyOutcome.Hash is null)
        {
            // SR-FILE-003: source drifted; abandon this attempt.
            try { _fs.Delete(stagedPath); } catch { /* best-effort */ }
            throw new InvalidOperationException(
                $"Source file was unstable during streaming; staged payload abandoned (status={copyOutcome.Status}).");
        }

        if (!string.IsNullOrWhiteSpace(expectedSourceChecksum))
        {
            var algorithmMismatch = !string.IsNullOrWhiteSpace(expectedSourceChecksumAlgorithm) &&
                !string.Equals(expectedSourceChecksumAlgorithm, copyOutcome.AlgorithmName, StringComparison.OrdinalIgnoreCase);
            var checksumMismatch = !string.Equals(expectedSourceChecksum, copyOutcome.Hash, StringComparison.OrdinalIgnoreCase);
            if (algorithmMismatch || checksumMismatch)
            {
                // SR-FILE-003/SR-VERIFY-001: do not publish a ready marker for bytes that
                // differ from the checksum approved in the plan.
                try { _fs.Delete(stagedPath); } catch { /* best-effort */ }
                throw new PlannedSourceChecksumMismatchException(
                    expectedSourceChecksum,
                    copyOutcome.Hash,
                    string.IsNullOrWhiteSpace(expectedSourceChecksumAlgorithm)
                        ? copyOutcome.AlgorithmName
                        : expectedSourceChecksumAlgorithm,
                    copyOutcome.AlgorithmName);
            }
        }

        var marker = new ReadyMarker
        {
            RunId = resolvedRunId,
            ActionId = resolvedActionId,
            Operation = finalizationMode == FinalizationMode.Overwrite
                ? ReadyMarkerOperation.CopyOverwrite
                : ReadyMarkerOperation.CopyNew,
            RelativePath = relative,
            StagedPayloadPath = stagedPath,
            FinalDestinationPath = finalDestinationPath,
            ExpectedSizeBytes = copyOutcome.SizeBytes,
            ExpectedChecksum = copyOutcome.Hash,
            ExpectedChecksumAlgorithm = copyOutcome.AlgorithmName,
            ExpectedDestinationSizeBytes = expectedDestinationSizeBytes,
            ExpectedDestinationLastModifiedUtc = expectedDestinationLastModifiedUtc,
            FinalizationMode = finalizationMode,
            WrittenAt = _clock.UtcNow
        };
        marker = _trustService.Sign(marker);

        var markerDir = EndpointJobLayout.Incoming(endpointJobsFolder);
        _fs.EnsureDirectory(markerDir);
        var markerPath = await _markerWriter.WriteAsync(marker, markerDir, cancellationToken);

        return new StageOutcome(marker, stagedPath, markerPath);
    }

    public static string ResolveStagingRoot(string finalDestinationPath)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(finalDestinationPath));
        if (string.IsNullOrEmpty(root))
            throw new InvalidOperationException(
                $"Cannot determine volume root from '{finalDestinationPath}'.");
        return Path.Combine(root, StagingRootFolderName);
    }
}

public sealed record StageOutcome(ReadyMarker Marker, string StagedPayloadPath, string MarkerPath);

public sealed class PlannedSourceChecksumMismatchException : InvalidOperationException
{
    public PlannedSourceChecksumMismatchException(
        string expectedChecksum,
        string? actualChecksum,
        string expectedAlgorithm,
        string? actualAlgorithm)
        : base("Staged source checksum did not match the checksum approved in the plan.")
    {
        ExpectedChecksum = expectedChecksum;
        ActualChecksum = actualChecksum;
        ExpectedAlgorithm = expectedAlgorithm;
        ActualAlgorithm = actualAlgorithm;
    }

    public string ExpectedChecksum { get; }
    public string? ActualChecksum { get; }
    public string ExpectedAlgorithm { get; }
    public string? ActualAlgorithm { get; }
}
