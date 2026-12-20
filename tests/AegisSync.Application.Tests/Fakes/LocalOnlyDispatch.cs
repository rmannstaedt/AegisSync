namespace AegisSync.Application.Tests;

// Unit-test executors run inline and never publish work to a real endpoint spool.
internal sealed class LocalOnlyDispatch : IEndpointDispatchLifetime
{
    public Task<EndpointDispatchState> InspectAsync(string folder, JobEndpointOperation route, CancellationToken ct) =>
        Task.FromResult(EndpointDispatchState.NotPublished);

    public void ReleaseSettledRun(string runId) { }
}
