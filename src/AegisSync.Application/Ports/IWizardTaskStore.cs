namespace AegisSync.Application;

// Persists wizard task snapshots and their preparation cancellation records.
public interface IWizardTaskStore
{
    WizardTaskDto? Read(string taskId);
    // An incomplete result can never authorize a new start, recovery or deletion.
    // Throw on busy, missing, malformed or mismatched records and honor cancellation.
    IReadOnlyList<WizardTaskDto> Inspect(CancellationToken ct);
    IReadOnlyList<WizardTaskState> ListForMaintenance(CancellationToken ct);
    void Save(WizardTaskDto task);
    bool Delete(string taskId);
    int DeleteAll();
}

// Maintenance does not need the potentially large plans, activity or verification results.
public sealed record WizardTaskState(string TaskId, string Status, string? Kind = null, ReviewLease? Review = null);

// Exposes active wizard task identities to the setup work gate.
public interface IWizardTaskActivity
{
    IReadOnlyList<string> ListActiveTaskIds(CancellationToken ct = default);
}
