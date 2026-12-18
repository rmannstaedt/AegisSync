namespace AegisSync.Application;

// Local batch registrations protect active work against duplicate publication. Only durable
// terminal publication allows the process to release them, including all per-file references.
public interface IJobOperationCache
{
    void ReleaseSettledRun(string runId);
}

// Inspect the saved dispatch and the routed spool even after the in-memory registration is lost.
public interface IEndpointDispatchLifetime : IJobOperationCache
{
    Task<EndpointDispatchState> InspectAsync(string folder, JobEndpointOperation route, CancellationToken ct);
}

public enum EndpointDispatchState { Unknown, NotPublished, Stopped }
