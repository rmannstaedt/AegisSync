namespace AegisSync.Application;

// Persists wizard task snapshots and their preparation cancellation records.
public interface IWizardTaskStore
{
    WizardTaskDto? Read(string taskId);
    IReadOnlyList<WizardTaskDto> List();
    void Save(WizardTaskDto task);
    bool Delete(string taskId);
    int DeleteAll();
}

// Exposes active wizard task identities to the setup work gate.
public interface IWizardTaskActivity
{
    IReadOnlyList<string> ListActiveTaskIds();
}
