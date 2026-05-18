namespace AegisSync.Application;

public sealed class MasterStagingService
{
    public const string StagingRootFolderName = ".AegisSyncStaging";

    private readonly IFileSystem _fs;
    private readonly IReadyMarkerWriter _markerWriter;
    private readonly IClock _clock;

    public MasterStagingService(IFileSystem fs, IReadyMarkerWriter markerWriter, IClock clock)
    {
        _fs = fs;
        _markerWriter = markerWriter;
        _clock = clock;
    }

    public async Task<StageOutcome> StageFileAsync(
        string sourcePath,
        string finalDestinationPath,
        string endpointJobsFolder,
        string? runId = null,
        string? actionId = null,
        FinalizationMode finalizationMode = FinalizationMode.CreateNew,
        CancellationToken cancellationToken = default)
    {
        var resolvedRunId = string.IsNullOrWhiteSpace(runId) ? Guid.NewGuid().ToString("N") : runId;
        var resolvedActionId = string.IsNullOrWhiteSpace(actionId) ? "act-0001" : actionId;

        // Derive relative path = filename of the final destination, treated as a single segment.
        // For Phase 4 we stage one file at a time; relative-path discipline is enforced by callers.
        var relativeName = Path.GetFileName(finalDestinationPath);
        if (string.IsNullOrWhiteSpace(relativeName))
            throw new ArgumentException("finalDestinationPath must include a filename.", nameof(finalDestinationPath));
        var relative = RelativeFilePath.Parse(relativeName);

        // Staging root = destination-volume\.AegisSyncStaging\incoming\
        var stagingRoot = ResolveStagingRoot(finalDestinationPath);
        var incomingDir = Path.Combine(stagingRoot, "incoming");
        _fs.EnsureDirectoryFor(Path.Combine(incomingDir, "_"));

        var stagedName = StagedPayloadName.Generate(resolvedRunId, resolvedActionId, relative);
        var stagedPath = Path.Combine(incomingDir, stagedName);

        // Stream + hash.
        var copyOutcome = await _fs.CopyWithHashAsync(sourcePath, stagedPath, cancellationToken);
        if (copyOutcome.Status != FileStatus.Ok || copyOutcome.Hash is null)
        {
            // SR-FILE-003: source drifted; abandon this attempt.
            try { _fs.Delete(stagedPath); } catch { /* best-effort */ }
            throw new InvalidOperationException(
                $"Source file was unstable during streaming; staged payload abandoned (status={copyOutcome.Status}).");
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
            FinalizationMode = finalizationMode,
            WrittenAt = _clock.UtcNow
        };

        var markerDir = EndpointJobLayout.Incoming(endpointJobsFolder);
        _fs.EnsureDirectoryFor(Path.Combine(markerDir, "_"));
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
