namespace AegisSync.Application;

public sealed class WizardTaskService
{
    private readonly WizardEngineService _engine;
    private readonly IWizardTaskStore _store;
    private readonly WizardWorkspaceOptions _workspace;
    private readonly IFileSystem _fileSystem;
    private readonly IClock _clock;
    private readonly IProfileRepository _profiles;
    private readonly DeepVerificationService _deepVerification;
    private readonly IDeepVerificationMarkdownReportWriter _deepMarkdownWriter;
    private readonly IDeepVerificationJsonReportWriter _deepJsonWriter;
    private readonly IDeepVerificationReportStore _deepReportStore;
    private readonly ISubmitPlanReferenceReader _submitPlanReferences;
    private readonly RunPreparationDirector? _runPreparationDirector;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _serviceStopping = new();
    private readonly Dictionary<string, RunningWizardTask> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cleared = new(StringComparer.OrdinalIgnoreCase);

    public WizardTaskService(
        WizardEngineService engine,
        IWizardTaskStore store,
        WizardWorkspaceOptions workspace,
        IFileSystem fileSystem,
        IClock clock,
        IProfileRepository profiles,
        DeepVerificationService deepVerification,
        IDeepVerificationMarkdownReportWriter deepMarkdownWriter,
        IDeepVerificationJsonReportWriter deepJsonWriter,
        IDeepVerificationReportStore deepReportStore,
        ISubmitPlanReferenceReader? submitPlanReferences = null,
        RunPreparationDirector? runPreparationDirector = null)
    {
        _engine = engine;
        _store = store;
        _workspace = workspace;
        _fileSystem = fileSystem;
        _clock = clock;
        _profiles = profiles;
        _deepVerification = deepVerification;
        _deepMarkdownWriter = deepMarkdownWriter;
        _deepJsonWriter = deepJsonWriter;
        _deepReportStore = deepReportStore;
        _submitPlanReferences = submitPlanReferences ?? EmptySubmitPlanReferenceReader.Instance;
        _runPreparationDirector = runPreparationDirector;
    }

    public WizardTaskDto StartPlan(PlanRequestDto request)
    {
        var task = NewTask("Plan", "Queued plan.");
        StartBackgroundTask(task.TaskId, ct => RunPlanAsync(task.TaskId, request, ct));
        return task;
    }

    public WizardTaskDto StartPreflight(PreflightRequestDto request)
    {
        var task = NewTask("Preflight", "Queued preflight.");
        StartBackgroundTask(task.TaskId, ct => RunPreflightAsync(task.TaskId, request, ct));
        return task;
    }

    public WizardTaskDto StartRunPreparation(RunPreparationRequestDto request)
    {
        var jobDefinitionName = NormalizeJobDefinitionName(request);
        if (!string.IsNullOrWhiteSpace(jobDefinitionName) &&
            FindActiveRunPreparationTask(jobDefinitionName) is { } activeTask)
        {
            var status = ToJobPreparationStatus(activeTask.Status);
            throw new WizardTaskStartBlockedException(
                "job-not-ready",
                status,
                activeTask.TaskId,
                $"Job '{jobDefinitionName}' is {status.ToLowerInvariant()} and cannot start yet.");
        }

        var task = NewTask(
            "RunPreparation",
            "Queued preparation.",
            jobDefinitionName: jobDefinitionName);
        StartBackgroundTask(task.TaskId, ct => RunRunPreparationAsync(task.TaskId, request, ct));
        return task;
    }

    public WizardTaskDto StartDeepVerification(DeepVerificationRequestDto request)
    {
        var task = NewTask(
            "DeepVerification",
            "Queued deep verification.",
            jobDefinitionName: request.ProfileName);
        StartBackgroundTask(task.TaskId, ct => RunDeepVerificationAsync(task.TaskId, request, ct));
        return task;
    }

    public WizardTaskDto? Get(string taskId) => _store.Read(taskId);

    public IReadOnlyList<WizardTaskDto> List() => _store.List();

    public string? GetRunPreparationJobStatus(string? jobDefinitionName)
    {
        if (string.IsNullOrWhiteSpace(jobDefinitionName))
            return null;

        return FindActiveRunPreparationTask(jobDefinitionName) is { } task
            ? ToJobPreparationStatus(task.Status)
            : null;
    }

    public int ClearTerminal()
    {
        var tasks = _store.List();
        var deletedTasks = new List<WizardTaskDto>();
        var deleted = 0;
        foreach (var task in tasks)
        {
            if (!IsTerminal(task.Status))
                continue;

            lock (_gate)
            {
                if (_running.ContainsKey(task.TaskId))
                    continue;
                _cleared.Add(task.TaskId);
            }

            if (_store.Delete(task.TaskId))
            {
                deletedTasks.Add(task);
                deleted++;
            }
        }

        var remainingTasks = _store.List();
        CleanupScratchArtifacts(
            deletedTasks,
            remainingTasks,
            includeOrphans: CanCleanOrphanScratchArtifacts(remainingTasks));

        return deleted;
    }

    public int ClearAll()
    {
        var tasks = _store.List();
        var persistedTaskIds = tasks.Select(t => t.TaskId).ToArray();

        List<RunningWizardTask> running;
        lock (_gate)
        {
            running = _running.Values.ToList();
            foreach (var taskId in _running.Keys)
                _cleared.Add(taskId);
            foreach (var taskId in persistedTaskIds)
                _cleared.Add(taskId);
        }

        foreach (var task in running)
            task.Cancel();

        var deleted = _store.DeleteAll();
        var remainingTasks = _store.List();
        var remainingTaskIds = remainingTasks
            .Select(t => t.TaskId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deletedTasks = tasks
            .Where(t => !remainingTaskIds.Contains(t.TaskId))
            .ToArray();

        CleanupScratchArtifacts(
            deletedTasks,
            remainingTasks,
            includeOrphans: running.Count == 0 && CanCleanOrphanScratchArtifacts(remainingTasks));

        return deleted;
    }

    public WizardTaskDto? Cancel(string taskId)
    {
        lock (_gate)
        {
            if (_running.TryGetValue(taskId, out var running))
                running.Cancel();
        }

        var task = _store.Read(taskId);
        if (task is null)
            return null;

        if (task.Status is "Queued" or "Running")
            Save(task with { Status = "Cancelling", Progress = task.Progress with { Stage = "Cancelling..." } });
        return _store.Read(taskId);
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        List<RunningWizardTask> running;
        lock (_gate)
        {
            running = _running.Values.ToList();
        }

        if (running.Count == 0)
            return;

        await _serviceStopping.CancelAsync();
        foreach (var task in running)
            task.Cancel();

        await Task.WhenAll(running.Select(t => t.Completion)).WaitAsync(cancellationToken);
    }

    private WizardTaskDto NewTask(string kind, string stage, string? jobDefinitionName = null)
    {
        var now = _clock.UtcNow;
        var task = new WizardTaskDto(
            TaskId: $"wiz-{now:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}"[..37],
            Kind: kind,
            Status: "Queued",
            CreatedAt: now,
            StartedAt: null,
            CompletedAt: null,
            Progress: new WizardTaskProgressDto(stage, 0, 0, 0, null),
            PlanResult: null,
            PreflightResult: null,
            ErrorMessage: null,
            JobDefinitionName: jobDefinitionName);
        Save(task);
        return task;
    }

    private WizardTaskDto? FindActiveRunPreparationTask(string jobDefinitionName) =>
        _store.List()
            .Where(task =>
                string.Equals(task.Kind, "RunPreparation", StringComparison.OrdinalIgnoreCase) &&
                !IsTerminal(task.Status) &&
                string.Equals(task.JobDefinitionName, jobDefinitionName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(task => string.Equals(task.Status, "Cancelling", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(task => task.CreatedAt)
            .FirstOrDefault();

    private static string NormalizeJobDefinitionName(RunPreparationRequestDto request) =>
        string.IsNullOrWhiteSpace(request.JobDefinitionName)
            ? (request.JobName ?? "").Trim()
            : request.JobDefinitionName.Trim();

    private static string ToJobPreparationStatus(string status) =>
        string.Equals(status, "Cancelling", StringComparison.OrdinalIgnoreCase)
            ? "Shutting down"
            : "Preparing";

    private void StartBackgroundTask(
        string taskId,
        Func<CancellationToken, Task<WizardTaskDto>> run)
    {
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_serviceStopping.Token);
        var running = new RunningWizardTask(cts);
        running.Completion = Task.Run(async () =>
        {
            await startGate.Task.ConfigureAwait(false);
            await RunAsync(taskId, running, run).ConfigureAwait(false);
        });

        lock (_gate)
        {
            _cleared.Remove(taskId);
            _running[taskId] = running;
        }

        startGate.SetResult();
    }

    private async Task RunAsync(
        string taskId,
        RunningWizardTask running,
        Func<CancellationToken, Task<WizardTaskDto>> run)
    {
        try
        {
            var current = _store.Read(taskId);
            if (current is null)
                return;

            Save(current with
            {
                Status = "Running",
                StartedAt = _clock.UtcNow,
                Progress = current.Progress with { Stage = "Starting..." }
            });

            var completed = await run(running.Token);
            Save(completed with
            {
                Status = "Succeeded",
                CompletedAt = _clock.UtcNow
            });
        }
        catch (OperationCanceledException)
        {
            var current = _store.Read(taskId);
            if (current is not null)
            {
                Save(current with
                {
                    Status = "Cancelled",
                    CompletedAt = _clock.UtcNow,
                    Progress = current.Progress with { Stage = "Cancelled." }
                });
            }
        }
        catch (Exception ex)
        {
            var current = _store.Read(taskId);
            if (current is not null)
            {
                Save(current with
                {
                    Status = "Failed",
                    CompletedAt = _clock.UtcNow,
                    ErrorMessage = FormatTaskFailure(ex, current),
                    Progress = current.Progress with { Stage = "Failed." }
                });
            }
        }
        finally
        {
            lock (_gate)
            {
                if (_running.TryGetValue(taskId, out var current) &&
                    ReferenceEquals(current, running))
                {
                    _running.Remove(taskId);
                }
            }

            running.Dispose();
        }
    }

    private async Task<WizardTaskDto> RunPlanAsync(
        string taskId,
        PlanRequestDto request,
        CancellationToken cancellationToken)
    {
        var stageProgress = new ActionProgress<string>(stage =>
        {
            var current = _store.Read(taskId);
            if (current is null)
                return;

            Save(current with { Progress = current.Progress with { Stage = stage } });
        });

        var result = await _engine.PlanAsync(request, _workspace, cancellationToken, stageProgress);
        return RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto("Plan complete.", 0, 0, result.TotalCopyBytes, null),
            PlanResult = result
        };
    }

    private async Task<WizardTaskDto> RunPreflightAsync(
        string taskId,
        PreflightRequestDto request,
        CancellationToken cancellationToken)
    {
        Save(RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto("Running preflight...", 0, 0, 0, null)
        });

        var result = await _engine.PreflightAsync(request, _workspace, cancellationToken);
        return RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto("Preflight complete.", 0, 0, 0, null),
            PreflightResult = result
        };
    }

    private async Task<WizardTaskDto> RunRunPreparationAsync(
        string taskId,
        RunPreparationRequestDto request,
        CancellationToken cancellationToken)
    {
        if (_runPreparationDirector is null)
        {
            throw new InvalidOperationException(
                "Run-level preparation is not configured in this orchestrator.");
        }

        Save(RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto("Preparing run...", 0, 0, 0, null)
        });

        var progress = new ActionProgress<RunPreparationSnapshotDto>(snapshot =>
        {
            var current = _store.Read(taskId);
            if (current is null)
                return;

            Save(current with
            {
                Progress = BuildRunPreparationProgress(snapshot),
                PreparationSnapshot = snapshot
            });
        });

        var result = await _runPreparationDirector.PrepareAsync(
            request,
            _workspace,
            cancellationToken,
            progress);
        return RequireTask(taskId) with
        {
            Progress = BuildRunPreparationProgress(result.Snapshot),
            PreflightResult = result.Preflight,
            RunPreparationResult = result,
            PreparationSnapshot = result.Snapshot
        };
    }

    private async Task<WizardTaskDto> RunDeepVerificationAsync(
        string taskId,
        DeepVerificationRequestDto request,
        CancellationToken cancellationToken)
    {
        Save(RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto("Preparing deep verification...", 0, 0, 0, null)
        });

        var profilePath = ResolveProfilePath(request.ProfileName);
        var profile = await _profiles.ReadAsync(profilePath, cancellationToken);
        var errors = ProfileValidator.Validate(profile)
            .Where(i => i.Severity == PreflightSeverity.Error)
            .ToArray();
        if (errors.Length > 0)
        {
            throw new InvalidDataException(
                "Profile validation failed: " + string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}")));
        }

        var progress = new ActionProgress<DeepVerificationProgress>(p =>
        {
            var current = _store.Read(taskId);
            if (current is null)
                return;

            Save(current with
            {
                Progress = new WizardTaskProgressDto(
                    $"Deep verifying {p.PairId} {p.Side.ToString().ToLowerInvariant()} side...",
                    p.FilesProcessed,
                    p.Errors,
                    p.BytesProcessed,
                    p.CurrentPath)
            });
        });

        var report = await _deepVerification.VerifyAsync(
            profile,
            taskId,
            cancellationToken,
            progress);

        var outputFolder = Path.Combine(_workspace.ResolveDeepVerificationRoot(), taskId);
        var artifacts = await _deepReportStore.WriteAsync(
            outputFolder,
            _deepMarkdownWriter.Render(report),
            _deepJsonWriter.Render(report),
            cancellationToken);

        var currentProgress = RequireTask(taskId).Progress;
        return RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto(
                report.Summary.Problems == 0
                    ? "Deep verification complete: no problems."
                    : $"Deep verification complete: {report.Summary.Problems} problem(s).",
                report.Summary.TotalEntries,
                report.Summary.Errors,
                currentProgress.BytesProcessed,
                artifacts.MarkdownReportPath),
            DeepVerificationResult = ToDeepVerificationResult(report, artifacts)
        };
    }

    private string ResolveProfilePath(string profileName)
    {
        EndpointJobLayout.EnsureSafeSegment(profileName);
        if (string.IsNullOrWhiteSpace(_workspace.ProfilesFolder))
            throw new InvalidOperationException("Profiles folder is not configured.");

        return Path.Combine(_workspace.ProfilesFolder, profileName + ".profile.json");
    }

    private WizardTaskDto RequireTask(string taskId) =>
        _store.Read(taskId) ?? throw new OperationCanceledException();

    private void Save(WizardTaskDto task)
    {
        lock (_gate)
        {
            if (_cleared.Contains(task.TaskId))
                return;
        }

        _store.Save(task);
    }

    private void CleanupScratchArtifacts(
        IReadOnlyCollection<WizardTaskDto> deletedTasks,
        IReadOnlyCollection<WizardTaskDto> remainingTasks,
        bool includeOrphans)
    {
        var scratchRoot = Path.GetFullPath(_workspace.ResolveScratchFolder());
        var protectedPaths = BuildProtectedScratchArtifactPaths(scratchRoot, remainingTasks);
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var task in deletedTasks)
        {
            foreach (var path in EnumerateTaskScratchArtifactPaths(task))
            {
                if (TryNormalizeScratchArtifactPath(path, scratchRoot, out var normalized))
                    candidates.Add(normalized);
            }
        }

        if (includeOrphans)
        {
            AddRootScratchFiles(scratchRoot, "*.manifest.jsonl", candidates);
            AddRootScratchFiles(scratchRoot, "*.plan.json", candidates);
        }

        foreach (var candidate in candidates)
        {
            if (protectedPaths.Contains(candidate))
                continue;

            TryDeleteScratchArtifact(candidate);
        }
    }

    private HashSet<string> BuildProtectedScratchArtifactPaths(
        string scratchRoot,
        IEnumerable<WizardTaskDto> remainingTasks)
    {
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in remainingTasks)
        {
            foreach (var path in EnumerateTaskScratchArtifactPaths(task))
            {
                if (TryNormalizeScratchArtifactPath(path, scratchRoot, out var normalized))
                    protectedPaths.Add(normalized);
            }
        }

        foreach (var planPath in _submitPlanReferences.ListReferencedPlanPaths())
        {
            if (TryNormalizeScratchArtifactPath(planPath, scratchRoot, out var normalized))
                protectedPaths.Add(normalized);
        }

        return protectedPaths;
    }

    private void AddRootScratchFiles(string scratchRoot, string searchPattern, ISet<string> candidates)
    {
        try
        {
            foreach (var path in _fileSystem.EnumerateFiles(scratchRoot, searchPattern))
            {
                if (TryNormalizeScratchArtifactPath(path, scratchRoot, out var normalized))
                    candidates.Add(normalized);
            }
        }
        catch
        {
            // Best effort cleanup; setup reset remains the explicit full preview/clear path.
        }
    }

    private void TryDeleteScratchArtifact(string path)
    {
        try
        {
            if (_fileSystem.FileExists(path))
                _fileSystem.Delete(path);
        }
        catch
        {
            // Best effort cleanup; locked files can be retried on the next cleanup pass.
        }
    }

    private bool CanCleanOrphanScratchArtifacts(IReadOnlyCollection<WizardTaskDto> remainingTasks)
    {
        lock (_gate)
        {
            if (_running.Count > 0)
                return false;
        }

        return remainingTasks.All(t => IsTerminal(t.Status));
    }

    private static IEnumerable<string> EnumerateTaskScratchArtifactPaths(WizardTaskDto task)
    {
        if (!string.IsNullOrWhiteSpace(task.PlanResult?.PlanPath))
            yield return task.PlanResult.PlanPath;
    }

    private static bool TryNormalizeScratchArtifactPath(
        string? path,
        string scratchRoot,
        out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!IsUnderRoot(fullPath, scratchRoot))
                return false;

            var fileName = Path.GetFileName(fullPath);
            if (!fileName.EndsWith(".manifest.jsonl", StringComparison.OrdinalIgnoreCase) &&
                !fileName.EndsWith(".plan.json", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            normalized = fullPath;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnderRoot(string fullPath, string root)
    {
        var rootWithSeparator = EnsureTrailingSeparator(root);
        return fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static bool IsTerminal(string status) =>
        status is "Succeeded" or "Failed" or "Cancelled";

    private static string FormatTaskFailure(Exception ex, WizardTaskDto task)
    {
        var kind = string.IsNullOrWhiteSpace(task.Kind) ? "Wizard task" : task.Kind;
        var lines = new List<string> { $"{kind} failed." };

        if (!string.IsNullOrWhiteSpace(task.Progress.Stage))
            lines.Add($"Stage: {task.Progress.Stage}");

        if (!string.IsNullOrWhiteSpace(task.Progress.CurrentPath))
            lines.Add($"Current item: {task.Progress.CurrentPath}");

        if (task.Progress.FilesProcessed > 0 ||
            task.Progress.ErrorCount > 0 ||
            task.Progress.BytesProcessed > 0)
        {
            lines.Add(
                $"Progress: {FormatCount(task.Progress.FilesProcessed, "file", "files")}, " +
                $"{FormatCount(task.Progress.ErrorCount, "error", "errors")}, " +
                $"{FormatCount(task.Progress.BytesProcessed, "byte", "bytes")}.");
        }

        lines.Add($"{ex.GetType().Name}: {ex.Message}");
        return string.Join(Environment.NewLine, lines);
    }

    private static string FormatCount(long count, string singular, string plural) =>
        $"{count:N0} {(count == 1 ? singular : plural)}";

    private static WizardTaskProgressDto BuildRunPreparationProgress(RunPreparationSnapshotDto snapshot)
    {
        var totalFilesExpected = snapshot.Endpoints.Sum(endpoint => endpoint.FilesDiscovered);
        var totalBytesExpected = snapshot.Endpoints.Sum(endpoint => endpoint.BytesDiscovered ?? 0);

        return new(
            snapshot.Status switch
            {
                "Succeeded" => "Preparation complete.",
                "Failed" => "Preparation failed.",
                "PreflightBlocked" => "Preflight blocked preparation.",
                "Planning" => "Building review plan...",
                _ => "Preparing run..."
            },
            (int)Math.Min(int.MaxValue, snapshot.FilesHashed),
            snapshot.Endpoints.Count(endpoint =>
                string.Equals(endpoint.Status, EndpointOperationStatus.Failed.ToString(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(endpoint.Status, EndpointOperationStatus.Rejected.ToString(), StringComparison.OrdinalIgnoreCase)),
            snapshot.BytesHashed,
            null,
            TotalBytesExpected: totalBytesExpected > 0 ? totalBytesExpected : null,
            TotalFilesExpected: totalFilesExpected > 0
                ? (int)Math.Min(int.MaxValue, totalFilesExpected)
                : null);
    }

    private static DeepVerificationResultDto ToDeepVerificationResult(
        DeepVerificationReport report,
        DeepVerificationReportArtifacts artifacts) =>
        new(
            report.RunId,
            artifacts.OutputFolder,
            artifacts.MarkdownReportPath,
            artifacts.JsonReportPath,
            report.Summary.PairCount,
            report.Summary.TotalEntries,
            report.Summary.Matched,
            report.Summary.Mismatched,
            report.Summary.OnlyInLeft,
            report.Summary.OnlyInRight,
            report.Summary.Unstable,
            report.Summary.Errors,
            report.Summary.Problems);

    private sealed class ActionProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed class RunningWizardTask(CancellationTokenSource cancellation) : IDisposable
    {
        public CancellationToken Token => cancellation.Token;
        public Task Completion { get; set; } = Task.CompletedTask;

        public void Cancel()
        {
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose() => cancellation.Dispose();
    }
}
