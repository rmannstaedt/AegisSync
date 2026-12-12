namespace AegisSync.Application;

// Supplies UTC timestamps so workflow decisions and durable records can be tested against a stable clock.
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
