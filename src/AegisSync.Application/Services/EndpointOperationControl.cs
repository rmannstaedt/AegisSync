namespace AegisSync.Application;

// Observes authorized endpoint control and signals active work when it should stop.
internal sealed class EndpointOperationControl(
    IFileSystem fileSystem, IEndpointWorkArtifactStore artifacts, IEndpointWorkTrustService trust)
{
    public async Task<EndpointWorkRequest?> ReadAsync(
        string jobsRoot, EndpointOperationId target, EndpointIdentity endpoint, CancellationToken cancellationToken)
    {
        var path = EndpointJobLayout.ControlRequestPath(jobsRoot, target.Value);
        if (!fileSystem.FileExists(path))
            return null;

        try
        {
            var request = (await artifacts.ReadRequestAsync(path, cancellationToken)).Validate();
            return request.ControlRevision is { } revision && request.ControlMode is not null &&
                request.EndpointId == endpoint && request.RootPath == target.Value &&
                request.OperationId == EndpointJobLayout.ControlTicket(target, revision) &&
                trust.Validate(request).IsAuthorized
                ? request
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return null;
        }
    }

    public async Task<EndpointWorkRequest?> ObserveAsync(
        string jobsRoot, EndpointWorkRequest work, CancellationToken cancellationToken)
    {
        var request = await ReadAsync(jobsRoot, work.OperationId, work.EndpointId, cancellationToken);
        return request is not null && request.OrchestratorId == work.OrchestratorId && request.RunId == work.RunId
            ? request
            : null;
    }

    public static bool StopsWork(EndpointWorkRequest? control, EndpointWorkRequest work) =>
        control?.ControlMode == JobControlMode.Cancel ||
        (control?.ControlMode == JobControlMode.Pause && work.OperationKind != EndpointOperationKind.EnumerateAndHash);

    public async Task WatchAsync(
        string jobsRoot, EndpointWorkRequest request, Action<EndpointWorkRequest> stop, CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                var control = await ObserveAsync(jobsRoot, request, cancellationToken);
                if (control is null || !StopsWork(control, request))
                    continue;

                stop(control);
                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The operation has reached a stable exit.
        }
    }
}
