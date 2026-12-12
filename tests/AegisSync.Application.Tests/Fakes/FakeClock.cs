namespace AegisSync.Application.Tests;

// Provides a controllable clock so the test can exercise its caller in isolation.
public sealed class FakeClock : IClock
{
    private readonly DateTimeOffset _now;

    public FakeClock(DateTimeOffset now) => _now = now;

    public DateTimeOffset UtcNow => _now;
}
