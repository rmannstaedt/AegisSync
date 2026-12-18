namespace AegisSync.Application;

// Only this pair's own runs can supply positive evidence. Other writers can
// invalidate an older copy, but only on the paths they might have changed.
internal sealed record HistoricalRun(JobSummary Summary, IReadOnlyList<RelativeFilePath>? OtherWrites = null);

public sealed class ReviewHistoryIndex(ReviewHistoryQuery query)
{
    private readonly List<HistoricalRun> _runs = [];
    private readonly HashSet<RelativeFilePath> _gaps = [];

    public int Inspected { get; private set; }
    public IReadOnlySet<RelativeFilePath> Gaps => _gaps;
    internal IReadOnlyList<HistoricalRun> Runs => _runs;

    public void AddSummary(JobSummary job)
    {
        Inspected++;
        if (job.JobDefinitionId == query.Binding.JobDefinitionId && job.FolderPairId == query.Binding.FolderPairId)
            _runs.Add(new(job));
    }

    // Reduce each disputed or foreign plan while reading it. Never retain all
    // of the historical action lists for a large jobs directory.
    public void AddEvidence(ReviewHistoryGap gap, JobSummary? summary, CancellationToken ct)
    {
        Inspected++;
        var scope = HistoricalWriteScope.Resolve(gap, query.Binding, query.EndpointPaths, ct);
        if (scope == WriteScope.Unrelated) return;
        if (scope == WriteScope.Unknown || gap.Plan is not { } plan)
        {
            _gaps.UnionWith(query.Differences);
            return;
        }

        var paths = HistoricalWritePaths.ForDifferences(plan, query.EndpointPaths, scope, query.Differences, ct)
            .Select(write => write.Path).ToArray();
        if (paths.Length == 0) return;

        // A trustworthy interval lets a later verified copy supersede the
        // uncertainty. An undated write can never be ordered out of consideration.
        if (summary is not null && gap.ConfirmsIdentity(summary))
            _runs.Add(new(summary, paths));
        else
            _gaps.UnionWith(paths);
    }
}
