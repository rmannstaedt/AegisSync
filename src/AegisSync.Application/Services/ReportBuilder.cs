namespace AegisSync.Application;

public sealed class ReportBuilder
{
    private readonly IClock _clock;

    public ReportBuilder(IClock clock) => _clock = clock;

    public async Task<RunReport> BuildAsync(JobHandle job, CancellationToken cancellationToken = default)
    {
        var states = await CurrentStateReplay.ReplayAsync(job.Plan, job.EventLog, cancellationToken);
        var stateByActionId = states.ToDictionary(s => s.ActionId);

        // Collect the latest non-empty detail per action — preserves info from earlier transitions
        // (e.g., staging hash recorded at CopiedToStaging) when the final event has no detail.
        var detailByActionId = new Dictionary<string, string?>();
        await foreach (var ev in job.EventLog.ReadAllAsync(cancellationToken))
        {
            if (!string.IsNullOrEmpty(ev.Detail))
                detailByActionId[ev.ActionId] = ev.Detail;
        }

        var entries = new List<ActionReportEntry>();
        foreach (var action in job.Plan.Actions)
        {
            var current = stateByActionId.TryGetValue(action.ActionId, out var s)
                ? s
                : new ActionCurrentState { ActionId = action.ActionId, State = ActionState.Approved };

            var detail = detailByActionId.GetValueOrDefault(action.ActionId);
            var actualHash = ExtractField(detail, "actualHash");
            var failedPayloadPath = ExtractField(detail, "failedPayloadPath");

            entries.Add(new ActionReportEntry
            {
                ActionId = action.ActionId,
                RelativePath = action.RelativePath.Value,
                Type = action.Type,
                Reason = action.Reason,
                FinalState = current.State,
                Message = current.LastMessage,
                ExpectedChecksum = action.ExpectedChecksum,
                ActualChecksum = actualHash,
                FailedPayloadPath = failedPayloadPath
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
            Actions = entries
        };
    }

    private static string? ExtractField(string? detail, string fieldName)
    {
        if (string.IsNullOrEmpty(detail)) return null;
        var key = fieldName + "=";
        var i = detail.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return null;
        var start = i + key.Length;
        var end = detail.IndexOf(';', start);
        var raw = end < 0 ? detail[start..] : detail[start..end];
        var trimmed = raw.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
