namespace AegisSync.Application;

public sealed class LocalEndpointPreparationWorker : IEndpointPreparationWorker
{
    private readonly ScanService _scanService;
    private readonly IClock _clock;
    private readonly IFileSystem? _fileSystem;

    public LocalEndpointPreparationWorker(
        ScanService scanService,
        IClock clock,
        IFileSystem? fileSystem = null)
    {
        _scanService = scanService;
        _clock = clock;
        _fileSystem = fileSystem;
    }

    public async Task<EndpointManifestResult> PrepareAsync(
        EndpointPreparationRequest request,
        string manifestPath,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);

        var startedAt = _clock.UtcNow;
        ReportProgress(
            progress,
            request,
            EndpointOperationStatus.Running,
            filesDiscovered: 0,
            filesHashed: 0,
            bytesHashed: 0,
            startedAt,
            startedAt);

        try
        {
            var scanRequest = new ScanRequest(
                RootPath: request.RootPath,
                OutputPath: manifestPath,
                FolderPairId: request.FolderPairId,
                RunId: request.OperationId.Value,
                ComputeHash: request.Hash);
            var summary = request.AllowMissingAsEmpty &&
                          _fileSystem is not null &&
                          !_fileSystem.DirectoryExists(request.RootPath)
                ? await _scanService.WriteEmptyManifestAsync(scanRequest, cancellationToken)
                : await _scanService.ScanAsync(
                    scanRequest,
                    cancellationToken,
                    progress is null
                        ? null
                        : new ScanToEndpointProgressAdapter(request, startedAt, _clock, progress));

            var completedAt = _clock.UtcNow;
            ReportProgress(
                progress,
                request,
                EndpointOperationStatus.Succeeded,
                summary.FileCount,
                request.Hash ? summary.FileCount : 0,
                summary.TotalBytes,
                startedAt,
                completedAt);

            return new EndpointManifestResult(
                request.OperationId,
                request.EndpointId,
                request.Side,
                request.FolderPairId,
                request.RootPath,
                manifestPath,
                summary.FileCount,
                summary.ErrorCount,
                summary.TotalBytes,
                completedAt);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportProgress(
                progress,
                request,
                EndpointOperationStatus.Failed,
                filesDiscovered: 0,
                filesHashed: 0,
                bytesHashed: 0,
                startedAt,
                _clock.UtcNow,
                new EndpointFailureClassification(EndpointFailureKind.EndpointReturnedError, ex.Message));
            throw;
        }
    }

    private static void ReportProgress(
        IProgress<EndpointPreparationProgress>? progress,
        EndpointPreparationRequest request,
        EndpointOperationStatus status,
        long filesDiscovered,
        long filesHashed,
        long bytesHashed,
        DateTimeOffset startedAt,
        DateTimeOffset updatedAt,
        EndpointFailureClassification? failure = null)
    {
        progress?.Report(new EndpointPreparationProgress(
            request.OperationId,
            request.EndpointId,
            request.Side,
            status,
            filesDiscovered,
            filesHashed,
            bytesHashed,
            startedAt,
            updatedAt,
            failure));
    }

    private sealed class ScanToEndpointProgressAdapter(
        EndpointPreparationRequest request,
        DateTimeOffset startedAt,
        IClock clock,
        IProgress<EndpointPreparationProgress> progress) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value)
        {
            progress.Report(new EndpointPreparationProgress(
                request.OperationId,
                request.EndpointId,
                request.Side,
                EndpointOperationStatus.Running,
                value.TotalFilesExpected ?? value.FilesProcessed,
                request.Hash ? value.FilesProcessed : 0,
                value.BytesProcessed,
                startedAt,
                clock.UtcNow));
        }
    }
}

public sealed class LocalEndpointRunPreparationWorker : IEndpointRunPreparationWorker
{
    private readonly IEndpointPreparationWorker _rootWorker;

    public LocalEndpointRunPreparationWorker(IEndpointPreparationWorker rootWorker)
    {
        _rootWorker = rootWorker;
    }

    public async Task<EndpointPreparationResult> PrepareAsync(
        EndpointRunPreparationRequest request,
        IProgress<EndpointPreparationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        request = request.Validate();

        var manifests = new List<EndpointManifestResult>(request.Roots.Count);
        foreach (var root in request.Roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var manifest = await _rootWorker.PrepareAsync(
                new EndpointPreparationRequest(
                    request.OperationId,
                    request.EndpointId,
                    request.Side,
                    root.FolderPairId,
                    root.RootPath,
                    request.Hash,
                    root.AllowMissingAsEmpty),
                root.ManifestPath,
                progress,
                cancellationToken);
            manifests.Add(manifest);
        }

        return new EndpointPreparationResult(
            request.OperationId,
            request.EndpointId,
            request.Side,
            EndpointOperationStatus.Succeeded,
            manifests);
    }
}
