namespace AegisSync.Service.Roles;

// Publishes recovery state for health queries while startup reconciliation runs.
public sealed class OrchestratorRecoveryStatus
{
    private readonly object _gate = new();
    private string _status = "not-started";
    private string? _message;

    public OrchestratorRecoverySnapshot Snapshot
    {
        get
        {
            lock (_gate)
                return new OrchestratorRecoverySnapshot(_status, _message);
        }
    }

    public void MarkRecovering(string message)
    {
        lock (_gate)
        {
            _status = "recovering";
            _message = message;
        }
    }

    public void MarkCompleted(string message)
    {
        lock (_gate)
        {
            _status = "complete";
            _message = message;
        }
    }

    public void MarkFailed(string message)
    {
        lock (_gate)
        {
            _status = "failed";
            _message = message;
        }
    }
}

// Reports current startup recovery state independently of endpoint accessibility.
public sealed record OrchestratorRecoverySnapshot(string Status, string? Message);
