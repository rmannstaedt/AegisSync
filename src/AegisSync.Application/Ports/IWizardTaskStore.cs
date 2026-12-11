namespace AegisSync.Application;

public interface IWizardTaskStore
{
    WizardTaskDto? Read(string taskId);
    IReadOnlyList<WizardTaskDto> List();
    void Save(WizardTaskDto task);
    bool Delete(string taskId);
    int DeleteAll();
}

public interface IWizardTaskActivity
{
    IReadOnlyList<string> ListActiveTaskIds();
}
