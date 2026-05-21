namespace AegisSync.Application;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
