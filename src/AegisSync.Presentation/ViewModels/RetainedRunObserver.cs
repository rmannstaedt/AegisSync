namespace AegisSync.Presentation;

// Identifies one child whose journal the retained review observes.
internal sealed record RetainedReviewLiveChild(int PlanIndex, string RunId);

// Keeps each observed child and its bounded journal page together.
internal sealed record RetainedRunRows(int PlanIndex, string RunId, ActionEventPageDto Page, bool Reset);

// Carries a retained run's status and bounded journal observations together.
internal sealed record RetainedRunSnapshot(
    IReadOnlyList<RetainedRunRows> Rows, JobExecutionProgressDto? Progress, JobStatus? Status, int Failures,
    int VerificationFailures, string? ControlPhase);

// A submitted run's observation lifetime is independent of the draft that prepared it.
internal sealed class RetainedRunObserver(
    IOrchestratorControlClient client, string runId, bool isGroup, IReadOnlyList<RetainedReviewLiveChild> children) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, long> _positions = new(StringComparer.Ordinal);
    private bool _reading;
    private bool _disposed;
    private bool _drained;
    public bool CanRefresh => !_disposed && !_drained;
    public bool TerminalAnnounced { get; set; }

    // Read terminal status before the event pages so the final journal bytes are visible to a drained observer.
    public async Task<RetainedRunSnapshot?> ReadAsync(CancellationToken cancellationToken)
    {
        if (!CanRefresh || _reading)
            return null;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var ct = request.Token;
        _reading = true;
        try
        {
            var rows = new List<RetainedRunRows>(children.Count);
            RetainedRunSnapshot result;
            // Terminal state is published after the final journal events. Read that state
            // before deciding that a short event page represents the end of the run.
            if (isGroup)
            {
                var group = await client.GetJobGroupAsync(runId, ct, includeExecutionProgress: true);
                result = new(rows, group?.ExecutionProgress, group?.Status,
                    group?.Children.Count(child => child.Status == JobStatus.Failed) ?? 0, 0, group?.ControlPhase);
            }
            else
            {
                var status = await client.GetJobAsync(runId, ct);
                result = new(rows, status?.ExecutionProgress, status?.Status,
                    status?.Failed ?? 0, status?.VerificationFailed ?? 0, status?.ControlPhase);
            }

            foreach (var child in children)
            {
                try
                {
                    var page = await client.GetEventPageAsync(child.RunId, _positions.GetValueOrDefault(child.RunId), 128, ct);
                    var reset = page.ResetRequired;
                    if (reset)
                        page = await client.GetEventPageAsync(child.RunId, 0, 128, ct);
                    ct.ThrowIfCancellationRequested();
                    rows.Add(new(child.PlanIndex, child.RunId, page, reset));
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // A queued group child can materialize on a later refresh.
                }
            }

            ct.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (_disposed && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _reading = false;
        }
    }

    public void Accept(RetainedRunSnapshot result)
    {
        foreach (var row in result.Rows)
            _positions[row.RunId] = row.Page.NextPosition;

        _drained = result.Status is { } status && JobStatuses.IsTerminal(status) &&
            result.Rows.All(row => !row.Page.HasMore);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
