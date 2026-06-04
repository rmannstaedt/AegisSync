namespace AegisSync.Application;

public sealed class EndpointWorkRecoveryService
{
    private readonly IFileSystem _fs;
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IClock _clock;

    public EndpointWorkRecoveryService(
        IFileSystem fs,
        IEndpointWorkArtifactStore artifacts,
        IClock clock)
    {
        _fs = fs;
        _artifacts = artifacts;
        _clock = clock;
    }

    public async Task<EndpointWorkRecoveryReport> RecoverAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        CancellationToken cancellationToken = default)
    {
        var items = new List<RecoveredEndpointWorkItem>();
        var working = EndpointJobLayout.Working(endpointJobsFolder);
        if (!_fs.DirectoryExists(working))
            return new EndpointWorkRecoveryReport(items);

        foreach (var requestPath in _fs.EnumerateFiles(working, "*.endpoint-work.json").ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var operationId = OperationIdFromRequestPath(requestPath);
            var message = "Endpoint restarted with a claimed endpoint-work request; request failed closed for operator inspection.";

            EndpointIdentity resultEndpointId = endpointId;
            try
            {
                var request = await _artifacts.ReadRequestAsync(requestPath, cancellationToken);
                resultEndpointId = request.EndpointId;
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                message = "Endpoint restarted with malformed claimed endpoint-work request; request failed closed for operator inspection.";
            }

            await _artifacts.WriteResultAsync(new EndpointWorkResult
            {
                OperationId = operationId,
                EndpointId = resultEndpointId,
                Status = EndpointOperationStatus.Failed,
                CompletedAt = _clock.UtcNow,
                FailureKind = EndpointFailureKind.ClaimedRequestRecovered,
                Message = message
            }, EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsFolder, operationId.Value), cancellationToken);

            MoveRequestToFailed(endpointJobsFolder, requestPath, operationId);
            items.Add(new RecoveredEndpointWorkItem(
                operationId.Value,
                EndpointWorkRecoveryOutcome.FailedClaimedRequest,
                message));
        }

        return new EndpointWorkRecoveryReport(items);
    }

    private void MoveRequestToFailed(
        string endpointJobsFolder,
        string requestPath,
        EndpointOperationId operationId)
    {
        if (!_fs.FileExists(requestPath))
            return;

        var failedDir = Path.Combine(endpointJobsFolder, EndpointJobLayout.FailedDir, operationId.Value);
        _fs.EnsureDirectory(failedDir);
        _fs.Move(
            requestPath,
            Path.Combine(failedDir, EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value)),
            overwrite: true);
    }

    private static EndpointOperationId OperationIdFromRequestPath(string requestPath)
    {
        var fileName = Path.GetFileName(requestPath);
        const string suffix = ".endpoint-work.json";
        var value = fileName.EndsWith(suffix, StringComparison.Ordinal)
            ? fileName[..^suffix.Length]
            : Path.GetFileNameWithoutExtension(fileName);

        return EndpointJobLayout.IsSafeSegment(value)
            ? EndpointOperationId.Parse(value)
            : EndpointOperationId.Parse("_malformed");
    }
}

public enum EndpointWorkRecoveryOutcome
{
    FailedClaimedRequest
}

public sealed record RecoveredEndpointWorkItem(
    string OperationId,
    EndpointWorkRecoveryOutcome Outcome,
    string? Message);

public sealed record EndpointWorkRecoveryReport(IReadOnlyList<RecoveredEndpointWorkItem> Items);
