namespace AegisSync.Application.Tests;

public sealed class FakeClock : IClock
{
    private readonly DateTimeOffset _now;

    public FakeClock(DateTimeOffset now) => _now = now;

    public DateTimeOffset UtcNow => _now;
}
