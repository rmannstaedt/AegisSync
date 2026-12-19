namespace AegisSync.Infrastructure;

// Renders structured run and deep verification reports.
public sealed class JsonReportWriter : IJsonReportWriter, IDeepVerificationJsonReportWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public string Render(RunReport report) => JsonSerializer.Serialize(ReportData(report), Options);

    public Task WriteAsync(RunReport report, Stream output, CancellationToken ct) =>
        JsonSerializer.SerializeAsync(output, ReportData(report), Options, ct);

    private static object ReportData(RunReport report) =>
        new
        {
            schemaVersion = report.SchemaVersion,
            runId = report.RunId,
            generatedAt = report.GeneratedAt,
            completionRevision = report.CompletionRevision,
            terminalStatus = report.TerminalStatus?.ToString(),
            baselineGeneration = report.BaselineGeneration,
            baselineFailure = report.BaselineFailure,
            unverifiedReason = report.UnverifiedReason,
            syncMode = report.SyncMode.ToString(),
            compareMode = report.CompareMode.ToString(),
            leftRoot = report.LeftRoot,
            rightRoot = report.RightRoot,
            topology = report.Topology is null ? null : new
            {
                coordinatorRole = report.Topology.CoordinatorRole,
                executionModel = report.Topology.ExecutionModel,
                sourceEndpointIds = report.Topology.SourceEndpointIds,
                destinationEndpointIds = report.Topology.DestinationEndpointIds
            },
            summary = new
            {
                planned = report.Summary.Planned,
                finalized = report.Summary.Finalized,
                skipped = report.Summary.Skipped,
                failed = report.Summary.Failed,
                verificationFailed = report.Summary.VerificationFailed
            },
            performanceSummary = report.Performance is null ? null : new
            {
                totalElapsedSeconds = report.Performance.TotalElapsedSeconds,
                copyBytes = report.Performance.CopyBytes,
                verifiedBytes = report.Performance.VerifiedBytes,
                filesCompleted = report.Performance.FilesCompleted,
                averageCopyThroughputBytesPerSecond = report.Performance.AverageCopyThroughputBytesPerSecond,
                averageEndpointVerificationThroughputBytesPerSecond = report.Performance.AverageEndpointVerificationThroughputBytesPerSecond,
                averageActionOverheadSeconds = report.Performance.AverageActionOverheadSeconds,
                averageFinalizationOverheadSeconds = report.Performance.AverageFinalizationOverheadSeconds,
                etaConfidenceAtMidpoint = report.Performance.EtaConfidenceAtMidpoint,
                isAnomalous = report.Performance.IsAnomalous,
                historicalComparison = report.Performance.HistoricalComparison is null ? null : new
                {
                    priorSampleCount = report.Performance.HistoricalComparison.PriorSampleCount,
                    copyThroughputDeltaPercent = report.Performance.HistoricalComparison.CopyThroughputDeltaPercent,
                    verifyThroughputDeltaPercent = report.Performance.HistoricalComparison.VerifyThroughputDeltaPercent,
                    actionOverheadDeltaPercent = report.Performance.HistoricalComparison.ActionOverheadDeltaPercent,
                    finalizationOverheadDeltaPercent = report.Performance.HistoricalComparison.FinalizationOverheadDeltaPercent
                }
            },
            actions = report.Actions.Select(a => new
            {
                actionId = a.ActionId,
                timestamp = a.Timestamp,
                relativePath = a.RelativePath,
                type = a.Type.ToString(),
                reason = a.Reason.ToString(),
                approval = a.Approval.ToString(),
                finalState = a.FinalState.ToString(),
                sourceSide = a.SourceSide?.ToString(),
                message = a.Message,
                expectedChecksum = a.ExpectedChecksum,
                actualChecksum = a.ActualChecksum,
                transferProof = a.TransferProof,
                verifiedCopyRoots = a.VerifiedCopyRoots is { } roots ? new
                {
                    left = RootObservation(roots.Left),
                    right = RootObservation(roots.Right)
                } : null,
                failedPayloadPath = a.FailedPayloadPath,
                mirrorHoldingPath = a.MirrorHoldingPath,
                mirrorRetainedParent = a.MirrorRetainedParent
            })
        };

    private static object RootObservation(ObservedSyncRoot root) =>
        new { physicalPath = root.PhysicalPath, volumeIdentity = root.VolumeIdentity, present = root.Present, directoryIdentity = root.DirectoryIdentity };

    public string Render(DeepVerificationReport report)
    {
        var dto = new
        {
            schemaVersion = report.SchemaVersion,
            runId = report.RunId,
            generatedAt = report.GeneratedAt,
            profileId = report.ProfileId,
            profileName = report.ProfileName,
            summary = Summary(report.Summary),
            pairs = report.Pairs.Select(p => new
            {
                pairId = p.PairId,
                displayName = p.DisplayName,
                leftRoot = p.LeftRoot,
                rightRoot = p.RightRoot,
                summary = Summary(p.Summary),
                entries = p.Entries.Select(e => new
                {
                    relativePath = e.RelativePath,
                    status = e.Status.ToString(),
                    side = e.Side?.ToString(),
                    leftSizeBytes = e.LeftSizeBytes,
                    rightSizeBytes = e.RightSizeBytes,
                    leftLastModifiedUtc = e.LeftLastModifiedUtc,
                    rightLastModifiedUtc = e.RightLastModifiedUtc,
                    leftChecksum = e.LeftChecksum,
                    rightChecksum = e.RightChecksum,
                    checksumAlgorithm = e.ChecksumAlgorithm,
                    message = e.Message
                }).ToArray()
            }).ToArray()
        };
        return JsonSerializer.Serialize(dto, Options);
    }

    private static object Summary(DeepVerificationSummary summary) => new
    {
        pairCount = summary.PairCount,
        matched = summary.Matched,
        mismatched = summary.Mismatched,
        onlyInLeft = summary.OnlyInLeft,
        onlyInRight = summary.OnlyInRight,
        unstable = summary.Unstable,
        errors = summary.Errors,
        totalEntries = summary.TotalEntries,
        problems = summary.Problems
    };
}
