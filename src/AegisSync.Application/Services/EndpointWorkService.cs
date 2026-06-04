namespace AegisSync.Application;

public sealed class EndpointWorkService
{
    private readonly IFileSystem _fs;
    private readonly IHashCalculator _hashCalculator;
    private readonly IEndpointWorkArtifactStore _artifacts;
    private readonly IEndpointWorkTrustService _trustService;
    private readonly IClock _clock;

    public EndpointWorkService(
        IFileSystem fs,
        IHashCalculator hashCalculator,
        IEndpointWorkArtifactStore artifacts,
        IEndpointWorkTrustService trustService,
        IClock clock)
    {
        _fs = fs;
        _hashCalculator = hashCalculator;
        _artifacts = artifacts;
        _trustService = trustService;
        _clock = clock;
    }

    public async Task<ProcessOutcome?> ProcessOneAsync(
        string endpointJobsFolder,
        EndpointIdentity endpointId,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken = default)
    {
        var incoming = EndpointJobLayout.Incoming(endpointJobsFolder);
        if (!_fs.DirectoryExists(incoming))
            return null;

        var requestPath = FindFirstRequest(incoming);
        if (requestPath is null)
            return null;

        var operationId = OperationIdFromRequestPath(requestPath);
        EndpointWorkRequest request;
        try
        {
            request = (await _artifacts.ReadRequestAsync(requestPath, cancellationToken)).Validate();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await RecordResultAsync(
                endpointJobsFolder,
                operationId,
                endpointId,
                EndpointOperationStatus.Failed,
                ex.Message,
                failed: true,
                failureKind: EndpointFailureKind.InvalidOrUntrustedResponse,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, requestPath, operationId, failed: true);
            return new ProcessOutcome(EndpointResultStatus.Failed, null, operationId.Value, ex.Message);
        }

        if (!string.Equals(request.EndpointId.Value, endpointId.Value, StringComparison.Ordinal))
        {
            var message = $"Endpoint work request targets endpoint '{request.EndpointId.Value}', not local endpoint '{endpointId.Value}'.";
            await RecordResultAsync(
                endpointJobsFolder,
                request.OperationId,
                endpointId,
                EndpointOperationStatus.Rejected,
                message,
                failed: true,
                failureKind: EndpointFailureKind.InvalidOrUntrustedResponse,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, requestPath, request.OperationId, failed: true);
            return new ProcessOutcome(EndpointResultStatus.Rejected, null, request.OperationId.Value, message);
        }

        var trust = _trustService.Validate(request);
        if (!trust.IsAuthorized)
        {
            var message = trust.Message ?? "Endpoint work request is not signed by a trusted orchestrator.";
            await RecordResultAsync(
                endpointJobsFolder,
                request.OperationId,
                endpointId,
                EndpointOperationStatus.Rejected,
                message,
                failed: true,
                failureKind: EndpointFailureKind.InvalidOrUntrustedResponse,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, requestPath, request.OperationId, failed: true);
            return new ProcessOutcome(EndpointResultStatus.Rejected, null, request.OperationId.Value, message);
        }

        var workingPath = ClaimRequest(endpointJobsFolder, requestPath, request.OperationId);
        await WriteProgressAsync(endpointJobsFolder, request, EndpointOperationStatus.Running, sequence: 1, cancellationToken);

        try
        {
            return request.OperationKind switch
            {
                EndpointOperationKind.SourceTransfer =>
                    await ProcessSourceTransferAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken),
                EndpointOperationKind.DestinationVerifyFinalize =>
                    await ProcessDestinationVerifyFinalizeAsync(endpointJobsFolder, request, workingPath, pathPolicy, cancellationToken),
                EndpointOperationKind.CancelOperation =>
                    await ProcessCancelAsync(endpointJobsFolder, request, workingPath, cancellationToken),
                _ => await RejectUnsupportedAsync(endpointJobsFolder, request, workingPath, cancellationToken)
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            await RecordResultAsync(
                endpointJobsFolder,
                request.OperationId,
                request.EndpointId,
                EndpointOperationStatus.Failed,
                ex.Message,
                failed: true,
                failureKind: EndpointFailureKind.EndpointReturnedError,
                cancellationToken: cancellationToken);
            MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: true);
            return new ProcessOutcome(EndpointResultStatus.Failed, null, request.OperationId.Value, ex.Message);
        }
    }

    private async Task<ProcessOutcome> ProcessSourceTransferAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(request.SourcePath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Source path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        var stagingRoot = MasterStagingService.ResolveStagingRoot(request.DestinationPath!);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(request.StagedPayloadPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                $"Staged payload is outside expected staging root '{stagingRoot}'.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        var meta = _fs.TryGetMetadata(request.SourcePath!);
        if (meta is null ||
            meta.SizeBytes != request.ExpectedSizeBytes ||
            meta.LastModifiedUtc != request.ExpectedLastModifiedUtc)
        {
            return await FailAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Source metadata changed since the approved plan.",
                actualChecksum: null,
                actualSize: meta?.SizeBytes,
                movePayload: false,
                cancellationToken);
        }

        _fs.EnsureDirectoryFor(request.StagedPayloadPath!);
        var copy = await _fs.CopyWithHashAsync(
            request.SourcePath!,
            request.StagedPayloadPath!,
            cancellationToken);

        if (copy.Status != FileStatus.Ok ||
            string.IsNullOrWhiteSpace(copy.Hash) ||
            (!string.IsNullOrWhiteSpace(request.ExpectedChecksum) &&
             !string.Equals(request.ExpectedChecksum, copy.Hash, StringComparison.OrdinalIgnoreCase)))
        {
            TryDelete(request.StagedPayloadPath!);
            return await FailAsync(
                endpointJobsFolder,
                request,
                workingPath,
                copy.Status == FileStatus.Ok
                    ? "Source endpoint checksum did not match the approved plan."
                    : "Source file was unstable during endpoint source transfer.",
                copy.Hash,
                copy.SizeBytes,
                movePayload: false,
                cancellationToken);
        }

        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Succeeded,
            "Source payload staged.",
            failed: false,
            failureKind: null,
            cancellationToken: cancellationToken,
            expectedChecksum: request.ExpectedChecksum,
            actualChecksum: copy.Hash,
            finalSizeBytes: copy.SizeBytes);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
        return new ProcessOutcome(EndpointResultStatus.Succeeded, null, request.OperationId.Value, "Source payload staged.");
    }

    private async Task<ProcessOutcome> ProcessDestinationVerifyFinalizeAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        IPathAllowlist pathPolicy,
        CancellationToken cancellationToken)
    {
        if (!pathPolicy.IsAllowed(request.DestinationPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Destination path is outside endpoint path policy.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        var stagingRoot = MasterStagingService.ResolveStagingRoot(request.DestinationPath!);
        if (!new PathAllowlist([stagingRoot]).IsAllowed(request.StagedPayloadPath!))
        {
            return await RejectAsync(
                endpointJobsFolder,
                request,
                workingPath,
                $"Staged payload is outside expected staging root '{stagingRoot}'.",
                EndpointFailureKind.PathPolicyRejected,
                cancellationToken);
        }

        var stagedMeta = _fs.TryGetMetadata(request.StagedPayloadPath!);
        if (stagedMeta is null)
        {
            return await FailAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Staged payload was missing.",
                actualChecksum: null,
                actualSize: null,
                movePayload: false,
                cancellationToken);
        }

        if (stagedMeta.SizeBytes != request.ExpectedSizeBytes)
        {
            return await FailAsync(
                endpointJobsFolder,
                request,
                workingPath,
                "Staged payload size did not match expected size.",
                actualChecksum: null,
                actualSize: stagedMeta.SizeBytes,
                movePayload: true,
                cancellationToken);
        }

        var hash = await _hashCalculator.ComputeAsync(request.StagedPayloadPath!, cancellationToken);
        if (hash.Status != FileStatus.Ok ||
            string.IsNullOrWhiteSpace(hash.Hash) ||
            !string.Equals(hash.Hash, request.ExpectedChecksum, StringComparison.OrdinalIgnoreCase))
        {
            return await FailAsync(
                endpointJobsFolder,
                request,
                workingPath,
                hash.Status == FileStatus.Ok
                    ? "Endpoint-local hash did not match expected."
                    : "Staged payload was unstable during endpoint-local hash.",
                hash.Hash,
                stagedMeta.SizeBytes,
                movePayload: true,
                cancellationToken);
        }

        var precondition = CheckDestinationPrecondition(request);
        if (precondition is not null)
        {
            return await FailAsync(
                endpointJobsFolder,
                request,
                workingPath,
                precondition,
                hash.Hash,
                stagedMeta.SizeBytes,
                movePayload: false,
                cancellationToken);
        }

        _fs.EnsureDirectoryFor(request.DestinationPath!);
        _fs.Move(
            request.StagedPayloadPath!,
            request.DestinationPath!,
            overwrite: request.FinalizationMode == FinalizationMode.Overwrite);

        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Succeeded,
            "Destination payload verified and finalized.",
            failed: false,
            failureKind: null,
            cancellationToken: cancellationToken,
            expectedChecksum: request.ExpectedChecksum,
            actualChecksum: hash.Hash,
            finalSizeBytes: stagedMeta.SizeBytes);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
        return new ProcessOutcome(EndpointResultStatus.Succeeded, null, request.OperationId.Value, "Finalized.");
    }

    private async Task<ProcessOutcome> ProcessCancelAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        CancellationToken cancellationToken)
    {
        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Succeeded,
            "Cancellation request recorded.",
            failed: false,
            failureKind: null,
            cancellationToken: cancellationToken);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: false);
        return new ProcessOutcome(EndpointResultStatus.Succeeded, null, request.OperationId.Value, "Cancellation request recorded.");
    }

    private async Task<ProcessOutcome> RejectUnsupportedAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        CancellationToken cancellationToken) =>
        await RejectAsync(
            endpointJobsFolder,
            request,
            workingPath,
            "Endpoint operation kind is not supported by this processor.",
            EndpointFailureKind.UnsupportedOperation,
            cancellationToken);

    private async Task<ProcessOutcome> RejectAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        string message,
        EndpointFailureKind failureKind,
        CancellationToken cancellationToken)
    {
        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Rejected,
            message,
            failed: true,
            failureKind: failureKind,
            cancellationToken: cancellationToken);
        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: true);
        return new ProcessOutcome(EndpointResultStatus.Rejected, null, request.OperationId.Value, message);
    }

    private async Task<ProcessOutcome> FailAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        string workingPath,
        string message,
        string? actualChecksum,
        long? actualSize,
        bool movePayload,
        CancellationToken cancellationToken)
    {
        await RecordResultAsync(
            endpointJobsFolder,
            request.OperationId,
            request.EndpointId,
            EndpointOperationStatus.Failed,
            message,
            failed: true,
            failureKind: EndpointFailureKind.EndpointReturnedError,
            cancellationToken: cancellationToken,
            expectedChecksum: request.ExpectedChecksum,
            actualChecksum: actualChecksum,
            finalSizeBytes: actualSize);

        if (movePayload && _fs.FileExists(request.StagedPayloadPath!))
        {
            var failedPayloadPath = Path.Combine(
                endpointJobsFolder,
                EndpointJobLayout.FailedDir,
                request.OperationId.Value,
                "payload.aegissync-failed");
            _fs.EnsureDirectoryFor(failedPayloadPath);
            _fs.Move(request.StagedPayloadPath!, failedPayloadPath, overwrite: true);
        }

        MoveRequestToTerminalFolder(endpointJobsFolder, workingPath, request.OperationId, failed: true);
        return new ProcessOutcome(EndpointResultStatus.Failed, null, request.OperationId.Value, message);
    }

    private string? CheckDestinationPrecondition(EndpointWorkRequest request)
    {
        var destExists = _fs.FileExists(request.DestinationPath!);
        if (request.FinalizationMode == FinalizationMode.CreateNew && destExists)
            return "Final destination already exists and endpoint requested CreateNew.";
        if (request.FinalizationMode != FinalizationMode.Overwrite)
            return null;

        var meta = _fs.TryGetMetadata(request.DestinationPath!);
        if (meta is null)
            return "Final destination is missing and endpoint requested Overwrite.";
        if (request.ExpectedDestinationSizeBytes is { } expectedSize && expectedSize != meta.SizeBytes)
            return "Final destination changed since planning (size differs).";
        if (request.ExpectedDestinationLastModifiedUtc is { } expectedMtime && expectedMtime != meta.LastModifiedUtc)
            return "Final destination changed since planning (mtime differs).";

        return null;
    }

    private async Task WriteProgressAsync(
        string endpointJobsFolder,
        EndpointWorkRequest request,
        EndpointOperationStatus status,
        long sequence,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(
            EndpointJobLayout.Working(endpointJobsFolder),
            EndpointJobLayout.EndpointWorkProgressFileName(request.OperationId.Value));
        await _artifacts.WriteProgressAsync(new EndpointWorkProgress
        {
            OperationId = request.OperationId,
            EndpointId = request.EndpointId,
            Status = status,
            SequenceNumber = sequence,
            UpdatedAt = _clock.UtcNow
        }, path, cancellationToken);
    }

    private async Task RecordResultAsync(
        string endpointJobsFolder,
        EndpointOperationId operationId,
        EndpointIdentity endpointId,
        EndpointOperationStatus status,
        string message,
        bool failed,
        EndpointFailureKind? failureKind,
        CancellationToken cancellationToken,
        string? expectedChecksum = null,
        string? actualChecksum = null,
        long? finalSizeBytes = null)
    {
        var path = failed
            ? EndpointJobLayout.FailedEndpointWorkFailurePath(endpointJobsFolder, operationId.Value)
            : EndpointJobLayout.CompletedEndpointWorkResultPath(endpointJobsFolder, operationId.Value);
        await _artifacts.WriteResultAsync(new EndpointWorkResult
        {
            OperationId = operationId,
            EndpointId = endpointId,
            Status = status,
            CompletedAt = _clock.UtcNow,
            FailureKind = failed ? failureKind ?? EndpointFailureKind.EndpointReturnedError : null,
            Message = message,
            ExpectedChecksum = expectedChecksum,
            ActualChecksum = actualChecksum,
            FinalSizeBytes = finalSizeBytes
        }, path, cancellationToken);
    }

    private string ClaimRequest(string endpointJobsFolder, string requestPath, EndpointOperationId operationId)
    {
        var workingPath = Path.Combine(
            EndpointJobLayout.Working(endpointJobsFolder),
            EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value));
        _fs.EnsureDirectoryFor(workingPath);
        _fs.Move(requestPath, workingPath, overwrite: true);
        return workingPath;
    }

    private void MoveRequestToTerminalFolder(
        string endpointJobsFolder,
        string requestPath,
        EndpointOperationId operationId,
        bool failed)
    {
        if (!_fs.FileExists(requestPath))
            return;

        var terminalDirectory = failed
            ? Path.Combine(endpointJobsFolder, EndpointJobLayout.FailedDir, operationId.Value)
            : Path.Combine(endpointJobsFolder, EndpointJobLayout.CompletedDir, operationId.Value);
        _fs.EnsureDirectory(terminalDirectory);
        _fs.Move(
            requestPath,
            Path.Combine(terminalDirectory, EndpointJobLayout.EndpointWorkRequestFileName(operationId.Value)),
            overwrite: true);
    }

    private string? FindFirstRequest(string incomingDir)
    {
        foreach (var path in _fs.EnumerateFiles(incomingDir, "*.endpoint-work.json"))
        {
            if (path.EndsWith(".endpoint-work.json", StringComparison.Ordinal))
                return path;
        }

        return null;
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

    private void TryDelete(string path)
    {
        try
        {
            if (_fs.FileExists(path))
                _fs.Delete(path);
        }
        catch
        {
            // Failure result remains the durable evidence.
        }
    }
}
