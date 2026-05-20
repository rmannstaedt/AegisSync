namespace AegisSync.Presentation.Tests;

public sealed class FakeMasterControlClient : IMasterControlClient
{
    public MasterHealth Health { get; set; } = new("ok", "master", "8.0.0");
    public bool ThrowOnHealth { get; set; }

    public List<JobSummaryDto> Jobs { get; } = [];
    public Dictionary<string, JobStatusDto> JobStatuses { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<ActionEventDto>> EventsByRun { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RunReport> ReportsByRun { get; } = new(StringComparer.Ordinal);

    public List<SubmitDto> Submissions { get; } = [];
    public List<string> CancelCalls { get; } = [];
    public List<string> PauseCalls { get; } = [];
    public List<string> ResumeCalls { get; } = [];

    public Task<MasterHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        if (ThrowOnHealth) throw new HttpRequestException("unreachable");
        return Task.FromResult(Health);
    }

    public Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<JobSummaryDto>>(Jobs.ToList());

    public Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JobStatuses.TryGetValue(runId, out var s) ? s : null);

    public Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(
        string runId, int since = 0, CancellationToken cancellationToken = default)
    {
        if (!EventsByRun.TryGetValue(runId, out var list))
            return Task.FromResult<IReadOnlyList<ActionEventDto>>([]);
        return Task.FromResult<IReadOnlyList<ActionEventDto>>(list.Skip(since).ToList());
    }

    public Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ReportsByRun.TryGetValue(runId, out var r) ? r : null);

    public Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default)
    {
        Submissions.Add(request);
        var runId = Guid.NewGuid().ToString("N");
        return Task.FromResult(new SubmitResultDto(runId, $"submit/{runId}.submit.json"));
    }

    public Task<JobControlResult> CancelAsync(string runId, CancellationToken cancellationToken = default)
    {
        CancelCalls.Add(runId);
        return Task.FromResult(new JobControlResult(runId, "cancelling", false, true));
    }

    public Task<JobControlResult> PauseAsync(string runId, CancellationToken cancellationToken = default)
    {
        PauseCalls.Add(runId);
        return Task.FromResult(new JobControlResult(runId, "paused", true, false));
    }

    public Task<JobControlResult> ResumeAsync(string runId, CancellationToken cancellationToken = default)
    {
        ResumeCalls.Add(runId);
        return Task.FromResult(new JobControlResult(runId, "resumed", false, false));
    }
}
