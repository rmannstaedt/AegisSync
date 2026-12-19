using System.Collections.Concurrent;

namespace AegisSync.Application;

// Observational only. Silence measures how long the Orchestrator has seen no new update.
// It does not expire work, release a reservation or prove an endpoint has stopped.
public sealed class EndpointObservations
{
    private readonly ConcurrentDictionary<(string Run, EndpointOperationId Operation), Sample> _samples = new();
    private readonly ConcurrentDictionary<string, byte> _verifying = new(StringComparer.Ordinal);

    internal void Verifying(string run, bool value)
    {
        if (value)
            _verifying[run] = 0;
        else
            _verifying.TryRemove(run, out _);
    }

    internal void Observe(string run, EndpointOperationId operation, EndpointIdentity endpoint,
        DateTimeOffset now, EndpointWorkProgress? update, WaitLimits waits, bool started = true)
    {
        var key = (run, operation);
        if (!started && update is null)
            return;
        var sample = new Sample(endpoint, now, update?.UpdatedAt, update?.SequenceNumber, TimeSpan.FromMinutes(waits.StalledEndpointMinutes));
        _samples.AddOrUpdate(key, sample, (_, prior) =>
            update is null || prior.UpdatedAt == update.UpdatedAt && prior.Sequence == update.SequenceNumber
                ? prior : sample);
    }

    internal void Settled(string run, EndpointOperationId operation) => _samples.TryRemove((run, operation), out _);

    internal void Clear(string run)
    {
        Verifying(run, false);
        foreach (var key in _samples.Keys.Where(key => key.Run == run))
            _samples.TryRemove(key, out _);
    }

    internal EndpointObservationDto? For(string run, JobStatus status, bool paused, DateTimeOffset now)
    {
        if (paused || JobStatuses.IsTerminal(status))
            return null;
        var verifying = _verifying.ContainsKey(run);
        var quiet = _samples.Where(p => p.Key.Run == run && now - p.Value.Since >= p.Value.DisplayAfter)
            .Select(p => p.Value).MinBy(p => p.Since);
        return quiet is not null ? new(verifying, quiet.Endpoint.Value, now - quiet.Since)
            : verifying ? new(true) : null;
    }

    internal static EndpointObservationDto? Combine(IEnumerable<EndpointObservationDto?> children)
    {
        var observed = children.OfType<EndpointObservationDto>().ToArray();
        var longest = observed.MaxBy(value => value.Elapsed);
        return longest is null ? null : longest with { Verifying = observed.Any(value => value.Verifying) };
    }

    private sealed record Sample(EndpointIdentity Endpoint, DateTimeOffset Since, DateTimeOffset? UpdatedAt, long? Sequence, TimeSpan DisplayAfter);
}
