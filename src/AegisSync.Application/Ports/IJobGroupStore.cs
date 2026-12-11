namespace AegisSync.Application;

public interface IJobGroupStore
{
    Task<JobGroupRecord> CreateAsync(
        IReadOnlyList<JobGroupChildRecord> children,
        CancellationToken cancellationToken = default);

    Task<JobGroupRecord> LoadAsync(
        string groupId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JobGroupRecord>> ListAsync(CancellationToken cancellationToken = default);
}

public sealed record JobGroupRecord(
    string GroupId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUpdatedAt,
    string GroupFolder,
    IReadOnlyList<JobGroupChildRecord> Children);

public sealed record JobGroupChildRecord(
    string RunId,
    string PlanPath,
    string? FolderPairId,
    string? DisplayName,
    string? JobDefinitionName = null);

public static class JobGroupStatus
{
    public static JobStatus Aggregate(IEnumerable<JobStatus> childStatuses)
    {
        var statuses = childStatuses.ToArray();
        if (statuses.Length == 0)
            return JobStatus.Created;
        if (statuses.Any(s => !JobStatuses.IsTerminal(s)))
            return statuses.Any(s => s == JobStatus.Running) ? JobStatus.Running : JobStatus.Created;
        if (statuses.Any(s => s == JobStatus.Failed))
            return JobStatus.Failed;
        return statuses.Any(s => s == JobStatus.Cancelled) ? JobStatus.Cancelled : JobStatus.Completed;
    }
}
