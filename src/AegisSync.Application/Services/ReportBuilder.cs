namespace AegisSync.Application;

// Projects per-action history and proof into the run report.
public sealed class ReportBuilder
{
    private readonly IClock _clock;

    public ReportBuilder(IClock clock) => _clock = clock;

    public async Task<RunReport> BuildAsync(JobHandle job, CancellationToken cancellationToken = default)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = states.ToDictionary(s => s.ActionId);

        // Merge every event's Details into a per-action accumulator so a value recorded earlier
        // (e.g., stagingHash on CopiedToStaging) is preserved even when a later event in the
        // same action carries no details.
        var detailsByActionId = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var latestEventByActionId = new Dictionary<string, ActionEvent>(StringComparer.Ordinal);
        await foreach (var ev in job.EventLog.ReadAllAsync(cancellationToken))
        {
            latestEventByActionId[ev.ActionId] = ev;
            if (ev.Details is null) continue;
            if (!detailsByActionId.TryGetValue(ev.ActionId, out var acc))
            {
                acc = new Dictionary<string, string>(StringComparer.Ordinal);
                detailsByActionId[ev.ActionId] = acc;
            }
            foreach (var kv in ev.Details)
                acc[kv.Key] = kv.Value;
        }

        var entries = new List<ActionReportEntry>();
        foreach (var action in job.Plan.Actions)
        {
            var current = stateByActionId.TryGetValue(action.ActionId, out var s)
                ? s
                : new ActionCurrentState { ActionId = action.ActionId, State = ActionState.Approved };

            detailsByActionId.TryGetValue(action.ActionId, out var details);
            latestEventByActionId.TryGetValue(action.ActionId, out var latestEvent);
            string? actualHash = details?.GetValueOrDefault("actualHash");
            string? failedPayloadPath = details?.GetValueOrDefault("failedPayloadPath");
            if (string.IsNullOrEmpty(actualHash)) actualHash = null;
            if (string.IsNullOrEmpty(failedPayloadPath)) failedPayloadPath = null;

            entries.Add(new ActionReportEntry
            {
                ActionId = action.ActionId,
                Timestamp = latestEvent?.Timestamp,
                RelativePath = action.RelativePath.Value,
                Type = action.Type,
                Reason = action.Reason,
                Approval = action.Approval,
                FinalState = current.State,
                SourceSide = action.TwoWayReview?.SourceSide,
                Message = latestEvent?.Message ?? current.LastMessage,
                ExpectedChecksum = action.Type == SyncActionType.Delete ? action.ExpectedDestinationChecksum : action.ExpectedChecksum,
                ActualChecksum = actualHash,
                FailedPayloadPath = failedPayloadPath,
                MirrorHoldingPath = details?.GetValueOrDefault("mirrorHoldingPath"),
                MirrorRetainedParent = details?.ContainsKey("mirrorRetainedParent") == true
            });
        }

        var summary = new RunReportSummary
        {
            Planned = job.Plan.Actions.Count,
            Finalized = entries.Count(e => e.FinalState == ActionState.Finalized && e.Type != SyncActionType.Report),
            Skipped = entries.Count(e => e.FinalState == ActionState.Skipped),
            Failed = entries.Count(e => e.FinalState == ActionState.Failed),
            VerificationFailed = entries.Count(e => e.FinalState == ActionState.DestinationVerificationFailed),
            Reported = entries.Count(e => e.Type == SyncActionType.Report
                                          && e.FinalState == ActionState.Finalized)
        };

        return new RunReport
        {
            RunId = job.Metadata.RunId,
            GeneratedAt = _clock.UtcNow,
            SyncMode = job.Plan.SyncMode,
            CompareMode = job.Plan.CompareMode,
            LeftRoot = job.Plan.LeftRoot,
            RightRoot = job.Plan.RightRoot,
            Summary = summary,
            Topology = BuildTopology(detailsByActionId),
            Actions = entries
        };
    }

    private static RunReportTopology BuildTopology(
        IReadOnlyDictionary<string, Dictionary<string, string>> detailsByActionId)
    {
        var sourceEndpoints = DistinctDetailValues(detailsByActionId, "sourceEndpointId");
        var destinationEndpoints = DistinctDetailValues(detailsByActionId, "destinationEndpointId");
        return new RunReportTopology
        {
            CoordinatorRole = "Orchestrator",
            ExecutionModel = "EndpointCoordinated",
            SourceEndpointIds = sourceEndpoints,
            DestinationEndpointIds = destinationEndpoints
        };
    }

    private static IReadOnlyList<string> DistinctDetailValues(
        IReadOnlyDictionary<string, Dictionary<string, string>> detailsByActionId,
        string key) =>
        detailsByActionId.Values
            .Select(details => details.TryGetValue(key, out var value) ? value : null)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
}
