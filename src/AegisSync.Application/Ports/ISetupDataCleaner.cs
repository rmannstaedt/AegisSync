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
        CancellationToken cancellationToken = default);
}
