namespace AegisSync.Application;

public interface ISetupDataCleaner
{
    Task<SetupDataResetCleanupPreview> PreviewAsync(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken = default);

    Task<SetupDataResetCleanupResult> CleanAsync(
        SetupDataResetCleanupTarget target,
        CancellationToken cancellationToken = default);
}
