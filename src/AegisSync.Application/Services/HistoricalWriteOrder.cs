namespace AegisSync.Application;

// A launch owns its endpoint exclusively. Overlapping recorded intervals cannot
// establish which run wrote last. Evaluate them together before consuming any path.
internal static class HistoricalWriteOrder
{
    // A plausible interval in job.json alone is not evidence that the copy
    // happened inside it. Check the publication and the actual finalizations.
    internal static bool Corroborates(JobMetadata job, RunReport report, CancellationToken ct)
    {
        if (job.LastUpdatedAt is not { } end || report.GeneratedAt < job.CreatedAt || report.GeneratedAt > end)
            return false;
        foreach (var row in report.Actions)
        {
            ct.ThrowIfCancellationRequested();
            if (row is null || row.FinalState == ActionState.Finalized &&
                (row.Timestamp is not { } time || time < job.CreatedAt || time > report.GeneratedAt))
                return false;
        }
        return true;
    }

    internal static IEnumerable<IReadOnlyList<HistoricalRun>> NewestFirst(
        IReadOnlyList<HistoricalRun> history, JobMetadata? settlement, CancellationToken ct)
    {
        var relevant = history.Where(run => run.Summary.Owner == JobOwner.Orchestrator &&
            run.Summary.RunId != settlement?.RunId);
        var group = new List<HistoricalRun>();
        var earliestStart = DateTimeOffset.MaxValue;
        foreach (var run in relevant.OrderByDescending(run => run.Summary.LastUpdatedAt))
        {
            ct.ThrowIfCancellationRequested();
            if (run.Summary.LastUpdatedAt is not { } end || end < run.Summary.CreatedAt)
                throw new InvalidDataException("A historical write cannot be dated.");
            if (settlement is not null && end < settlement.CreatedAt)
                break;
            if (group.Count > 0 && end < earliestStart)
            {
                yield return group;
                group = [];
                earliestStart = DateTimeOffset.MaxValue;
            }
            group.Add(run);
            if (run.Summary.CreatedAt < earliestStart)
                earliestStart = run.Summary.CreatedAt;
        }
        if (group.Count > 0)
            yield return group;
    }
}
