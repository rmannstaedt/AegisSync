namespace AegisSync.Application;

public interface ISetupDataCleaner
{
    Task<bool> HasValidOwnershipMarkerAsync(
        string path,
        SetupDataResetTargetKind kind,
        CancellationToken cancellationToken = default);

    Task<SetupDataResetCleanupPreview> PreviewAsync(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken = default);

    Task<SetupDataResetCleanupResult> CleanAsync(
        SetupDataResetCleanupTarget target,
        SetupDataResetCleanupPreview approved,
        CancellationToken cancellationToken = default);
}

public interface ISetupDataCleanupJournal
{
    Task SaveAsync(SetupDataCleanupAttempt attempt, CancellationToken cancellationToken = default);
}
