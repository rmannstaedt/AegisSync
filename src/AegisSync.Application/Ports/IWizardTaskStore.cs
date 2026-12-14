namespace AegisSync.Application;

// Persists wizard task snapshots and their preparation cancellation records.
public interface IWizardTaskStore
{
    WizardTaskDto? Read(string taskId);
    IReadOnlyList<WizardTaskDto> List();
    IReadOnlyList<WizardTaskState> ListForMaintenance(CancellationToken ct) =>
        List().Select(task => new WizardTaskState(task.TaskId, task.Status)).ToArray();
    void Save(WizardTaskDto task);
    bool Delete(string taskId);
    int DeleteAll();
}

// Maintenance does not need the potentially large plans, activity or verification results.
public sealed record WizardTaskState(string TaskId, string Status);

// Exposes active wizard task identities to the setup work gate.
public interface IWizardTaskActivity
{
    IReadOnlyList<string> ListActiveTaskIds(CancellationToken ct = default);
}
