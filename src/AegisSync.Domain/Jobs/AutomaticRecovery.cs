namespace AegisSync.Domain;

// Each approved run retains its own limit, including while its endpoints are offline.
public static class AutomaticRecovery
{
    public const int DefaultHours = 24;

    public static int ValidateHours(int hours)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(hours);
        return hours;
    }

    public static bool Expired(TimeSpan interruption, int hours) =>
        interruption < TimeSpan.Zero || interruption.Ticks / TimeSpan.TicksPerHour >= ValidateHours(hours);
}
