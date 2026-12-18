namespace AegisSync.Application;

// Loads a persisted plan as the input to review or admission.
public interface ISyncPlanReader
{
    Task<SyncPlan> ReadAsync(string sourcePath, CancellationToken cancellationToken = default);
}

// Admission owns the per-path timer and publishes its retry activity to the caller.
// A sharing violation must surface as FileBusyException without an internal delay.
public interface IAdmissionPlanReader
{
    Task<SyncPlan> ReadForAdmissionAsync(string sourcePath, CancellationToken cancellationToken);
}
