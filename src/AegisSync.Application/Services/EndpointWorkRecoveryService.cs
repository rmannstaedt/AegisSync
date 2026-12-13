namespace AegisSync.Application;

// Returns interrupted claims to endpoint processing and preserves already published results.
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

    // The recovered claim passes through normal authorization before any payload work resumes.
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
            if (MoveRequestWithTerminalResultIfPresent(endpointJobsFolder, requestPath, operationId, items))
                continue;

            EndpointWorkRequest request;
            try
            {
                request = (await _artifacts.ReadRequestAsync(requestPath, cancellationToken)).Validate();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                await FailClaimedRequestAsync(
                    endpointJobsFolder,
                    requestPath,
                    operationId,
                    endpointId,
                    "Endpoint restarted with malformed claimed endpoint-work request; request failed closed for operator inspection.",
                    ex.Message,
                    cancellationToken);
                items.Add(new RecoveredEndpointWorkItem(
                    operationId.Value,
                    EndpointWorkRecoveryOutcome.FailedClaimedRequest,
                    "Endpoint restarted with malformed claimed endpoint-work request; request failed closed for operator inspection."));
                continue;
            }

            if (!string.Equals(request.OperationId.Value, operationId.Value, StringComparison.Ordinal) ||
                !string.Equals(request.EndpointId.Value, endpointId.Value, StringComparison.Ordinal))
            {
                var message = !string.Equals(request.OperationId.Value, operationId.Value, StringComparison.Ordinal)
                    ? $"Claimed endpoint-work file name operation '{operationId.Value}' does not match request operation '{request.OperationId.Value}'."
                    : $"Endpoint work request targets endpoint '{request.EndpointId.Value}', not local endpoint '{endpointId.Value}'.";
                await FailClaimedRequestAsync(
                    endpointJobsFolder,
                    requestPath,
                    operationId,
                    endpointId,
                    message,
                    message,
                    cancellationToken);
                items.Add(new RecoveredEndpointWorkItem(
                    operationId.Value,
                    EndpointWorkRecoveryOutcome.FailedClaimedRequest,
                    message));
                continue;
            }

            var recoverMessage = TryMoveRequestToIncoming(endpointJobsFolder, requestPath, operationId);
            if (recoverMessage is not null)
            {
                await FailClaimedRequestAsync(
                    endpointJobsFolder,
                    requestPath,
                    operationId,
                    endpointId,
                    recoverMessage,
                    recoverMessage,
                    cancellationToken);
                items.Add(new RecoveredEndpointWorkItem(
                    operationId.Value,
                    EndpointWorkRecoveryOutcome.FailedClaimedRequest,
                    recoverMessage));
                continue;
            }

            const string recoveredMessage = "Endpoint restarted with a claimed request. Normal processing revalidates authorization and reconciles any finalization intent.";
            var historyMessage = recoveredMessage;
            if (request.Authorization is not null && request.OperationKind is
                (EndpointOperationKind.SourceTransferBatch or EndpointOperationKind.DestinationVerifyFinalizeBatch))
            {
                try
                {
                    await _artifacts.WriteRecoveredClaimAsync(new EndpointRecoveredClaim(
                            operationId.Value, endpointId.Value, request.RunId!),
                        EndpointJobLayout.RecoveredClaimPath(endpointJobsFolder, operationId.Value), cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    historyMessage = $"{recoveredMessage} Recovery evidence could not be recorded: {ex.Message}";
                }
            }

            items.Add(new RecoveredEndpointWorkItem(
                operationId.Value,
                EndpointWorkRecoveryOutcome.RecoveredClaimedRequest,
                historyMessage));
        }

        return new EndpointWorkRecoveryReport(items);
    }

    private bool MoveRequestWithTerminalResultIfPresent(
        string endpointJobsFolder,
        string requestPath,
        EndpointOperationId operationId,
        List<RecoveredEndpointWorkItem> items)
    {
        if (_artifacts.ResultExists(EndpointJobLayout.CompletedEndpointWorkResultPath(endpointJobsFolder, operationId.Value)))
        {
            MoveRequestToTerminalFolder(endpointJobsFolder, requestPath, operationId, failed: false);
            items.Add(new RecoveredEndpointWorkItem(
                operationId.Value,
                EndpointWorkRecoveryOutcome.TerminalResultPreserved,
                "Endpoint restarted with claimed endpoint-work request, but a completed result already exists."));
            return true;
        }

        if (_artifacts.ResultExists(EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsFolder, operationId.Value)))
        {
            MoveRequestToTerminalFolder(endpointJobsFolder, requestPath, operationId, failed: true);
            items.Add(new RecoveredEndpointWorkItem(
                operationId.Value,
                EndpointWorkRecoveryOutcome.TerminalResultPreserved,
                "Endpoint restarted with claimed endpoint-work request, but a failed result already exists."));
            return true;
        }

        return false;
    }

    private async Task FailClaimedRequestAsync(
        string endpointJobsFolder,
        string requestPath,
        EndpointOperationId operationId,
        EndpointIdentity endpointId,
        string message,
        string? detail,
        CancellationToken cancellationToken)
    {
        await _artifacts.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = operationId,
            EndpointId = endpointId,
            Status = EndpointOperationStatus.Failed,
            CompletedAt = _clock.UtcNow,
            FailureKind = EndpointFailureKind.ClaimedRequestRecovered,
            Message = string.IsNullOrWhiteSpace(detail) ? message : $"{message} {detail}"
        }, EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsFolder, operationId.Value), cancellationToken);

        MoveRequestToTerminalFolder(endpointJobsFolder, requestPath, operationId, failed: true);
    }

    private string? TryMoveRequestToIncoming(
        string endpointJobsFolder,
        string requestPath,
        EndpointOperationId operationId)
    {
        if (!_fs.FileExists(requestPath))
            return null;

        var incomingPath = Path.Combine(
            EndpointJobLayout.Incoming(endpointJobsFolder),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        if (_fs.FileExists(incomingPath))
            return $"Endpoint restarted with duplicate incoming and claimed endpoint-work request for operation '{operationId.Value}'; claimed request failed closed for operator inspection.";

        _fs.EnsureDirectoryFor(incomingPath);
        try
        {
            _fs.Move(requestPath, incomingPath, overwrite: false);
        }
        catch (IOException ex)
        {
            return $"Endpoint could not recover claimed endpoint-work request for operation '{operationId.Value}': {ex.Message}";
        }

        return null;
    }

    private void MoveRequestToTerminalFolder(
        string endpointJobsFolder,
        string requestPath,
        EndpointOperationId operationId,
        bool failed)
    {
        if (!_fs.FileExists(requestPath))
            return;

        var terminalDir = Path.Combine(
            endpointJobsFolder,
            failed ? EndpointJobLayout.FailedDir : EndpointJobLayout.CompletedDir,
            operationId.Value);
        _fs.EnsureDirectory(terminalDir);
        _fs.Move(
            requestPath,
            Path.Combine(terminalDir, EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value)),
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

// Defines the terminal outcomes for endpoint work recovery.
public enum EndpointWorkRecoveryOutcome
{
    FailedClaimedRequest,
    RecoveredClaimedRequest,
    TerminalResultPreserved
}

// Records how startup recovery settled one previously claimed operation.
public sealed record RecoveredEndpointWorkItem(
    string OperationId,
    EndpointWorkRecoveryOutcome Outcome,
    string? Message);

// Lists the endpoint claims recovered or failed during startup.
public sealed record EndpointWorkRecoveryReport(IReadOnlyList<RecoveredEndpointWorkItem> Items);
