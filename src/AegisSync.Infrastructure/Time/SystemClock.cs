namespace AegisSync.Infrastructure;

// Provides production UTC timestamps for workflow records.
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
