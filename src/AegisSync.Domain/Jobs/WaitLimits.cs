namespace AegisSync.Domain;

// A work request owns its wait limits. Legacy requests keep the original defaults.
public sealed record WaitLimits(
    int FileLockMinutes = 10,
    int TransferRecordMinutes = 2,
    int JobRecordMinutes = 2,
    int PreparationPickupMinutes = 5,
    int StalledEndpointMinutes = 2)
{
    public static WaitLimits Defaults { get; } = new();

    public WaitLimits Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(FileLockMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(TransferRecordMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(JobRecordMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(PreparationPickupMinutes);
        ArgumentOutOfRangeException.ThrowIfNegative(StalledEndpointMinutes);
        return this;
    }
}

// A blocked proof or rename intent cannot extend a previous payload deadline.
public sealed record TransferRecordWait(DateTimeOffset SinceUtc, DateTimeOffset? PayloadSinceUtc, string? PayloadDetail);
