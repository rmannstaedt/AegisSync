namespace AegisSync.Application;

// Previews owned artifacts and applies the approved cleanup scope.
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

// Persists cleanup attempts and progress for inspection after partial failure.
public interface ISetupDataCleanupJournal
{
    Task SaveAsync(SetupDataCleanupAttempt attempt, CancellationToken cancellationToken = default);
}
