namespace AegisSync.Application;

// Owns wizard operation lifetime, task snapshots and cancellation.
public sealed class WizardTaskService : IWizardTaskActivity
{
    private const int DeepVerificationActivityLimit = 256;
    private readonly WizardEngineService _engine;
    private readonly IWizardTaskStore _store;
    private readonly WizardWorkspaceOptions _workspace;
    private readonly IClock _clock;
    private readonly EndpointDeepVerificationService _deepVerification;
    private readonly IDeepVerificationMarkdownReportWriter _deepMarkdownWriter;
    private readonly IDeepVerificationJsonReportWriter _deepJsonWriter;
    private readonly IDeepVerificationReportStore _deepReportStore;
    private readonly ReviewLifetime? _reviews;
    private readonly RunPreparationDirector? _runPreparationDirector;
    private readonly PreparationControlLedger? _preparationControl;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _serviceStopping = new();
    private readonly Dictionary<string, RunningWizardTask> _running = new(StringComparer.OrdinalIgnoreCase);

    public WizardTaskService(
        WizardEngineService engine,
        IWizardTaskStore store,
        WizardWorkspaceOptions workspace,
        IClock clock,
        EndpointDeepVerificationService deepVerification,
        IDeepVerificationMarkdownReportWriter deepMarkdownWriter,
        IDeepVerificationJsonReportWriter deepJsonWriter,
        IDeepVerificationReportStore deepReportStore,
        ReviewLifetime? reviews = null,
        RunPreparationDirector? runPreparationDirector = null,
        PreparationControlLedger? preparationControl = null)
    {
        _engine = engine;
        _store = store;
        _workspace = workspace;
        _clock = clock;
        _deepVerification = deepVerification;
        _deepMarkdownWriter = deepMarkdownWriter;
        _deepJsonWriter = deepJsonWriter;
        _deepReportStore = deepReportStore;
        _reviews = reviews;
        _runPreparationDirector = runPreparationDirector;
        _preparationControl = preparationControl;
    }

    public WizardTaskDto StartPlan(PlanRequestDto request)
    {
        var task = NewTask("Plan", "Queued plan.");
        StartBackgroundTask(task.TaskId, ct => RunPlanAsync(task.TaskId, request, ct));
        return task;
    }

    public WizardTaskDto StartReviewDirectionChange(PlanApprovalRequestDto request, string? reviewTaskId = null, ReviewDesktop? desktop = null)
    {
        var task = NewTask("ReviewDirectionChange", "Updating Review.", desktop: desktop, rootTaskId: reviewTaskId);
        StartBackgroundTask(task.TaskId, async ct =>
        {
            var plan = await _engine.SaveDirectionChoicesAsync(request, _workspace with { ReviewTaskId = reviewTaskId }, ct);
            return RequireTask(task.TaskId) with
            {
                Progress = new WizardTaskProgressDto("Review updated.", 0, 0, plan.TotalCopyBytes, null),
                PlanResult = plan
            };
        });
        return task;
    }

    public WizardTaskDto StartPreflight(PreflightRequestDto request)
    {
        var task = NewTask("Preflight", "Queued preflight.");
        StartBackgroundTask(task.TaskId, ct => RunPreflightAsync(task.TaskId, request, ct));
        return task;
    }

    public WizardTaskDto StartRunPreparation(RunPreparationRequestDto request, CancellationToken ct = default, ReviewDesktop? desktop = null)
    {
        lock (_gate)
        {
            var jobDefinitionName = NormalizeJobDefinitionName(request);
            RequireAvailable(ct);
            _reviews?.CheckStart(desktop, preparing: true, ct);
            var task = NewTask("RunPreparation", "Queued preparation.", jobDefinitionName, request.JobDefinitionId, desktop);
            StartBackgroundTask(task.TaskId, ct => RunRunPreparationAsync(task.TaskId, request, ct));
            return task;
        }
    }

    // Capture the loaded definition at acceptance. The profile name can be reused before the task runs.
    public WizardTaskDto StartDeepVerification(string jobDefinitionName, SyncProfile profile, CancellationToken ct = default)
    {
        lock (_gate)
        {
            RequireAvailable(ct);
            _reviews?.CheckStart(null, preparing: false, ct);
            var task = NewTask("DeepVerification", "Queued deep verification.", jobDefinitionName, profile.Id);
            StartBackgroundTask(task.TaskId, ct => RunDeepVerificationAsync(task.TaskId, profile, ct));
            return task;
        }
    }

    public WizardTaskDto? Get(string taskId) =>
        _store.Read(taskId) is { } task ? WithPreparationControlStatus(task) : null;

    private void RequireAvailable(CancellationToken ct)
    {
        var tasks = _store.Inspect(ct);
        var active = tasks.FirstOrDefault(task => !IsTerminal(task.Status));
        var owner = active?.TaskId ?? _running.Keys.FirstOrDefault() ??
            _preparationControl?.RegisteredTaskIds().FirstOrDefault();
        if (owner is null)
            return;

        var status = active is null ? "Shutting down" : ToJobPreparationStatus(WithPreparationControlStatus(active));
        throw new WizardTaskStartBlockedException("job-not-ready", status, owner,
            $"Preparation '{owner}' is {status.ToLowerInvariant()}. Wait for it to finish.");
    }

    public IReadOnlyList<WizardTaskDto> List(CancellationToken ct = default) =>
        _store.Inspect(ct).Select(WithPreparationControlStatus).ToArray();

    public IReadOnlyList<string> ListActiveTaskIds(CancellationToken ct = default)
    {
        string[] running;
        lock (_gate)
            running = _running.Keys.ToArray();

        return _store.Inspect(ct)
            .Where(task => !IsTerminal(task.Status) || ReviewLifetime.Open(task))
            .Select(task => task.TaskId)
            .Union(running, StringComparer.OrdinalIgnoreCase)
            .Union(_preparationControl?.RegisteredTaskIds() ?? [], StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string? GetRunPreparationJobStatus(string? jobDefinitionName)
    {
        if (string.IsNullOrWhiteSpace(jobDefinitionName))
            return null;

        return FindActiveRunPreparationTask(jobDefinitionName) is { } task
            ? ToJobPreparationStatus(task)
            : null;
    }

    public int ClearTerminal(CancellationToken ct = default)
    {
        lock (_gate)
        {
            var tasks = _store.Inspect(ct);
            var ids = tasks.Where(task => IsTerminal(task.Status) && !ReviewLifetime.Open(task) &&
                    !_running.ContainsKey(task.TaskId) && _preparationControl?.HasPendingTargets(task.TaskId) != true)
                .Select(task => task.TaskId).ToHashSet(StringComparer.Ordinal);
            // Retain a parent as long as any revision survives, even across interrupted
            // cleanup or a directory containing an unrelated file. Its closure is authoritative.
            var count = 0;
            foreach (var revision in tasks.Where(task => task.Review?.RootTaskId is not null))
            {
                ct.ThrowIfCancellationRequested();
                if (ids.Remove(revision.TaskId) && _store.Delete(revision.TaskId))
                    count++;
                else
                    ids.Remove(revision.Review!.RootTaskId!);
            }
            // A terminal record that could not be retired is still a live reference.
            // If interrupted, leave any detached files for identity-checked maintenance.
            var removed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                if (_store.Delete(id)) removed.Add(id);
            }
            _reviews?.Reclaim(removed, ct);
            return count + removed.Count;
        }
    }

    // Cancellation must finish before an operator can clear a task or any of its imports.
    public async Task<int> ClearAllAsync(CancellationToken ct)
    {
        await ReconcileReviewsAsync(null, true, ct);
        if (ListActiveTaskIds(ct).FirstOrDefault() is { } active)
            throw ReviewLifetime.Blocked(active);
        return ClearTerminal(ct);
    }

    public bool NeedsReconciliation => _reviews?.NeedsInspection == true;

    public async Task ReconcileReviewsAsync(ReviewDesktop? discard, bool clearLegacy, CancellationToken ct)
    {
        if (_reviews is null) return;
        var states = _store.ListForMaintenance(ct);
        foreach (var state in states.Where(t => !IsTerminal(t.Status) && _reviews.Exited(t.Review?.Desktop)))
            Cancel(state.TaskId);

        var active = states.FirstOrDefault(t => !IsTerminal(t.Status))?.TaskId ??
            _preparationControl?.RegisteredTaskIds().FirstOrDefault();
        if (active is not null)
        {
            if (discard is not null || clearLegacy) throw ReviewLifetime.Blocked(active);
            return;
        }
        await _reviews.ReconcileAsync(discard, clearLegacy, ct);
    }

    public WizardTaskDto? CancelOwned(string taskId, ReviewDesktop? desktop)
    {
        if (_store.Read(taskId)?.Review is { } lease && desktop != lease.Desktop)
            throw ReviewLifetime.Blocked(taskId);
        return Cancel(taskId);
    }

    public WizardTaskDto? Cancel(string taskId)
    {
        lock (_gate)
        {
            var task = _store.Read(taskId);
            if (task is null || IsTerminal(task.Status))
                return task;

            if (TracksEndpointWork(task))
                _preparationControl!.RequestCancellation(taskId);
            Save(Cancelling(task));

            if (_running.TryGetValue(taskId, out var running))
                running.Cancel();

            FinishPreparationCancellation(taskId);
            return _store.Read(taskId);
        }
    }

    public void FinishPreparationCancellation(string taskId)
    {
        lock (_gate)
        {
            if (_running.ContainsKey(taskId) || _preparationControl?.IsSettled(taskId) != true)
                return;

            var task = _store.Read(taskId);
            if (task is not null && !IsTerminal(task.Status))
                Save(Cancelled(task));
            _preparationControl.Complete(taskId);
        }
    }

    private bool TracksEndpointWork(WizardTaskDto task) =>
        _preparationControl is not null && task.Kind is "RunPreparation" or "DeepVerification" or "ReviewDirectionChange";

    private WizardTaskDto WithPreparationControlStatus(WizardTaskDto task) =>
        !IsTerminal(task.Status) && _preparationControl?.IsCancelling(task.TaskId) == true
            ? Cancelling(task)
            : task;

    private static WizardTaskDto Cancelling(WizardTaskDto task) => task with
    {
        Status = "Cancelling",
        CompletedAt = null,
        Progress = task.Progress with { Stage = "Cancelling..." }
    };

    private WizardTaskDto Cancelled(WizardTaskDto task) => task with
    {
        Status = "Cancelled",
        CompletedAt = _clock.UtcNow,
        Progress = task.Progress with { Stage = "Cancelled." }
    };

    public void RecoverInterruptedTasks(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var tasks = _store.Inspect(cancellationToken);
            var known = tasks.Select(task => task.TaskId).ToHashSet(StringComparer.Ordinal);
            foreach (var id in _preparationControl?.RegisteredTaskIds() ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (known.Contains(id) || _running.ContainsKey(id)) continue;

                // Never forget published work just because its task directory disappeared.
                _preparationControl!.RequestCancellation(id);
                FinishPreparationCancellation(id);
            }
            foreach (var task in tasks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_running.ContainsKey(task.TaskId))
                    continue;

                if (IsTerminal(task.Status))
                {
                    _preparationControl?.Complete(task.TaskId);
                    continue;
                }

                var interrupted = task with { ErrorMessage = task.ErrorMessage ?? "Task was interrupted by an Orchestrator restart." };
                if (TracksEndpointWork(task) &&
                    (_preparationControl!.HasRegisteredTargets(task.TaskId) || _preparationControl.IsCancelling(task.TaskId)))
                {
                    _preparationControl.RequestCancellation(task.TaskId);
                    Save(Cancelling(interrupted));
                    FinishPreparationCancellation(task.TaskId);
                }
                else
                {
                    Save(Cancelled(interrupted));
                }
            }
        }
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

    private WizardTaskDto NewTask(string kind, string stage, string? jobDefinitionName = null, string? jobDefinitionId = null, ReviewDesktop? desktop = null, string? rootTaskId = null)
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
            JobDefinitionName: jobDefinitionName,
            JobDefinitionId: jobDefinitionId,
            Review: desktop is null ? null : new ReviewLease(desktop, RootTaskId: rootTaskId));
        Save(task);
        if (kind == "RunPreparation") _reviews?.Changed();
        return task;
    }

    private WizardTaskDto? FindActiveRunPreparationTask(string jobDefinitionName, string? definitionId = null) =>
        List()
            .Where(task =>
                string.Equals(task.Kind, "RunPreparation", StringComparison.OrdinalIgnoreCase) &&
                (!IsTerminal(task.Status) || _preparationControl?.HasPendingTargets(task.TaskId) == true) &&
                (definitionId is null
                    ? string.Equals(task.JobDefinitionName, jobDefinitionName, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(task.JobDefinitionId, definitionId, StringComparison.Ordinal)))
            .OrderByDescending(task => string.Equals(task.Status, "Cancelling", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(task => task.CreatedAt)
            .FirstOrDefault();

    private static string NormalizeJobDefinitionName(RunPreparationRequestDto request) =>
        string.IsNullOrWhiteSpace(request.JobDefinitionName)
            ? (request.JobName ?? "").Trim()
            : request.JobDefinitionName.Trim();

    private static string ToJobPreparationStatus(WizardTaskDto task) =>
        string.Equals(task.Status, "Cancelling", StringComparison.OrdinalIgnoreCase) || IsTerminal(task.Status)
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

            running.Token.ThrowIfCancellationRequested();
            Save(current with
            {
                Status = "Running",
                StartedAt = _clock.UtcNow,
                Progress = current.Progress with { Stage = "Starting..." }
            });

            var completed = await run(running.Token);
            lock (_gate)
            {
                running.Token.ThrowIfCancellationRequested();
                if (_preparationControl?.IsCancelling(taskId) == true)
                    return;
                Save(completed with { Status = "Succeeded", CompletedAt = _clock.UtcNow });
                _preparationControl?.Complete(taskId);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                var current = _store.Read(taskId);
                if (current is null || IsTerminal(current.Status))
                    return;

                if (TracksEndpointWork(current))
                {
                    _preparationControl!.RequestCancellation(taskId);
                    Save(Cancelling(current));
                }
                else
                {
                    Save(Cancelled(current));
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                var current = _store.Read(taskId);
                if (current is null || IsTerminal(current.Status))
                    return;

                var cancellationWasRequested = _preparationControl?.IsCancelling(taskId) == true;
                if (TracksEndpointWork(current))
                    _preparationControl!.RequestCancellation(taskId);
                var failed = current with { ErrorMessage = FormatTaskFailure(ex, current) };
                Save(cancellationWasRequested ? Cancelling(failed) : failed with
                {
                    Status = "Failed",
                    CompletedAt = _clock.UtcNow,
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
                FinishPreparationCancellation(taskId);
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

        var result = await _engine.PlanAsync(request, _workspace with { ReviewTaskId = taskId }, cancellationToken, stageProgress);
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
                PreparationSnapshot = snapshot,
                RunPreparationProgress = BuildRunPreparationProgressDetails(snapshot)
            });
        });

        var result = await _runPreparationDirector.PrepareAsync(
            request,
            _workspace with { ReviewTaskId = taskId },
            cancellationToken,
            progress,
            wizardTaskId: taskId);
        return RequireTask(taskId) with
        {
            Progress = BuildRunPreparationProgress(result.Snapshot),
            PreflightResult = result.Preflight,
            RunPreparationResult = result,
            PreparationSnapshot = result.Snapshot,
            RunPreparationProgress = BuildRunPreparationProgressDetails(result.Snapshot)
        };
    }

    private async Task<WizardTaskDto> RunDeepVerificationAsync(
        string taskId,
        SyncProfile profile,
        CancellationToken cancellationToken)
    {
        Save(RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto("Preparing deep verification...", 0, 0, 0, null)
        });

        var errors = ProfileValidator.Validate(profile)
            .Where(i => i.Severity == PreflightSeverity.Error)
            .ToArray();
        if (errors.Length > 0)
        {
            throw new InvalidDataException(
                "Profile validation failed: " + string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}")));
        }

        var progressGate = new object();
        var endpointProgress = new Dictionary<string, DeepVerificationProgress>(StringComparer.Ordinal);
        var pairNames = profile.FolderPairs.ToDictionary(pair => pair.Id, pair => pair.DisplayName, StringComparer.Ordinal);
        var progress = new ActionProgress<DeepVerificationProgress>(p =>
        {
            lock (progressGate)
            {
                endpointProgress[DeepVerificationProgressKey(p)] = p with { Activities = null };
                var current = _store.Read(taskId);
                if (current is null)
                    return;

                var snapshots = endpointProgress.Values.ToArray();
                var totalBytesExpected = snapshots.Any(snapshot => snapshot.TotalBytesExpected is not null)
                    ? snapshots.Sum(snapshot => snapshot.TotalBytesExpected ?? 0)
                    : (long?)null;
                var totalFilesExpected = snapshots.Any(snapshot => snapshot.TotalFilesExpected is not null)
                    ? snapshots.Max(snapshot => snapshot.TotalFilesExpected ?? 0)
                    : (int?)null;
                var filesProcessed = snapshots.Max(snapshot => snapshot.FilesProcessed);
                var errors = snapshots.Sum(snapshot => snapshot.Errors);
                var bytesProcessed = snapshots.Sum(snapshot => snapshot.BytesProcessed);
                var stage = $"Deep verifying {p.PairId} {p.Side.ToString().ToLowerInvariant()} side...";
                var updated = current with
                {
                    Progress = new WizardTaskProgressDto(
                        stage,
                        filesProcessed,
                        errors,
                        bytesProcessed,
                        p.CurrentPath,
                        TotalBytesExpected: totalBytesExpected,
                        TotalFilesExpected: totalFilesExpected)
                };

                updated = ApplyDeepVerificationActivity(updated, p, pairNames);
                Save(updated with
                {
                    Progress = updated.Progress with
                    {
                        FilesProcessed = VisibleDeepVerificationFilesProcessed(updated, filesProcessed)
                    }
                });
            }
        });

        var report = await _deepVerification.VerifyAsync(
            profile,
            _workspace,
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
        var completedTask = CompleteDeepVerificationActivity(RequireTask(taskId));
        return RequireTask(taskId) with
        {
            Progress = new WizardTaskProgressDto(
                report.Summary.Problems == 0
                    ? "Deep verification complete: no problems."
                    : $"Deep verification complete: {report.Summary.Problems} problem(s).",
                report.Summary.TotalEntries,
                report.Summary.Errors,
                currentProgress.BytesProcessed,
                artifacts.MarkdownReportPath,
                TotalBytesExpected: currentProgress.TotalBytesExpected,
                TotalFilesExpected: report.Summary.TotalEntries),
            Activity = completedTask.Activity,
            DeepVerificationResult = ToDeepVerificationResult(report, artifacts)
        };
    }

    private static WizardTaskDto ApplyDeepVerificationActivity(
        WizardTaskDto task,
        DeepVerificationProgress progress,
        IReadOnlyDictionary<string, string> pairNames)
    {
        if (progress.Activities is not { Count: > 0 })
            return task;

        var activity = (task.Activity ?? []).ToList();
        var nextIndex = activity.Count == 0 ? 0 : activity.Max(row => row.Index) + 1;
        foreach (var item in progress.Activities)
        {
            var existingIndex = activity.FindIndex(existing =>
                existing.FolderPairId == item.FolderPairId &&
                string.Equals(existing.RelativePath, item.RelativePath, StringComparison.OrdinalIgnoreCase));
            var existing = existingIndex >= 0 ? activity[existingIndex] : null;
            var completedSides = ParseDeepVerificationSides(existing?.CompletedSides);
            if (IsDeepVerificationTerminalSideState(item.State))
                completedSides.Add(item.Side);

            var displayState = item.State;
            if (string.Equals(item.State, "Checked", StringComparison.OrdinalIgnoreCase) &&
                !DeepVerificationBothSidesCompleted(completedSides))
            {
                displayState = "Hashing";
            }

            var row = new WizardTaskActivityDto(
                existing?.Index ?? nextIndex++,
                item.Timestamp,
                item.RelativePath,
                displayState,
                item.Message,
                item.Side.ToString(),
                FormatDeepVerificationSides(completedSides),
                item.FolderPairId,
                item.FolderPairId is { } pairId ? pairNames.GetValueOrDefault(pairId) : null);
            if (existingIndex >= 0)
                activity.RemoveAt(existingIndex);
            activity.Add(row);
            if (activity.Count > DeepVerificationActivityLimit)
                activity.RemoveAt(0);
        }

        return task with { Activity = activity };
    }

    private static bool IsDeepVerificationTerminalSideState(string state) =>
        string.Equals(state, "Checked", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, "Failed", StringComparison.OrdinalIgnoreCase);

    private static bool DeepVerificationBothSidesCompleted(ISet<DeepVerificationSide> sides) =>
        sides.Contains(DeepVerificationSide.Both) ||
        (sides.Contains(DeepVerificationSide.Left) && sides.Contains(DeepVerificationSide.Right));

    private static HashSet<DeepVerificationSide> ParseDeepVerificationSides(string? value)
    {
        var sides = new HashSet<DeepVerificationSide>();
        if (string.IsNullOrWhiteSpace(value))
            return sides;

        foreach (var item in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse<DeepVerificationSide>(item, ignoreCase: true, out var side))
                sides.Add(side);
        }

        return sides;
    }

    private static string FormatDeepVerificationSides(ISet<DeepVerificationSide> sides) =>
        string.Join(",", sides.OrderBy(side => side.ToString()));

    private static int VisibleDeepVerificationFilesProcessed(WizardTaskDto task, int fallback)
    {
        if (task.Activity is { Count: >= DeepVerificationActivityLimit })
            return fallback;

        var checkedRows = task.Activity?.Count(item =>
            string.Equals(item.State, "Checked", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.State, "Failed", StringComparison.OrdinalIgnoreCase)) ?? 0;

        return checkedRows > 0 ? checkedRows : fallback;
    }

    private static WizardTaskDto CompleteDeepVerificationActivity(WizardTaskDto task)
    {
        var activity = task.Activity;
        if (activity is null || activity.Count == 0)
            return task;

        return task with
        {
            Activity = activity
                .Select(item => string.Equals(item.State, "Hashing", StringComparison.OrdinalIgnoreCase)
                    ? item with
                    {
                        State = "Checked",
                        Message = item.Message.Replace(" hashing.", " checked.", StringComparison.Ordinal)
                    }
                    : item)
                .ToArray()
        };
    }

    private static string DeepVerificationProgressKey(DeepVerificationProgress progress) =>
        $"{progress.PairId}\u001F{progress.Side}";

    private WizardTaskDto RequireTask(string taskId) =>
        _store.Read(taskId) ?? throw new OperationCanceledException();

    private void Save(WizardTaskDto task)
    {
        lock (_gate)
        {
            _store.Save(WithPreparationControlStatus(task));
        }
    }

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
        var preparation = BuildRunPreparationProgressDetails(snapshot);
        var hasContentHashWork = preparation.ContentFilesHashed > 0 ||
                                 preparation.ContentBytesHashed > 0 || preparation.ContentBytesExpected is not null;
        var filesProcessed = hasContentHashWork
            ? preparation.ContentFilesHashed
            : preparation.MetadataFilesScanned;
        long? totalFilesExpected = hasContentHashWork
            ? null
            : preparation.MetadataFilesExpected;
        var bytesProcessed = hasContentHashWork
            ? preparation.ContentBytesHashed
            : preparation.MetadataBytesScanned;
        var totalBytesExpected = hasContentHashWork
            ? preparation.ContentBytesExpected
            : preparation.MetadataBytesExpected;

        return new(
            snapshot.Status switch
            {
                "Succeeded" => "Preparation complete.",
                "Failed" => "Preparation failed.",
                "PreflightBlocked" => "Preflight blocked preparation.",
                "Planning" => "Building review plan...",
                _ => "Preparing run..."
            },
            (int)Math.Min(int.MaxValue, filesProcessed),
            snapshot.Endpoints.Count(endpoint =>
                string.Equals(endpoint.Status, EndpointOperationStatus.Failed.ToString(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(endpoint.Status, EndpointOperationStatus.Rejected.ToString(), StringComparison.OrdinalIgnoreCase)),
            bytesProcessed,
            null,
            TotalBytesExpected: totalBytesExpected > 0 ? totalBytesExpected : null,
            TotalFilesExpected: totalFilesExpected is > 0
                ? (int)Math.Min(int.MaxValue, totalFilesExpected.Value)
                : null);
    }

    private static RunPreparationProgressDto BuildRunPreparationProgressDetails(RunPreparationSnapshotDto snapshot) =>
        new(
            snapshot.MetadataFilesScanned,
            snapshot.MetadataBytesScanned,
            snapshot.MetadataFilesExpected,
            snapshot.MetadataBytesExpected,
            snapshot.ContentFilesHashed,
            snapshot.ContentBytesHashed,
            snapshot.ContentBytesExpected);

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
            report.Summary.Problems,
            DeepVerificationIssues(report));

    private static IReadOnlyList<DeepVerificationIssueDto> DeepVerificationIssues(DeepVerificationReport report)
    {
        var issues = new List<DeepVerificationIssueDto>();
        foreach (var pair in report.Pairs)
        {
            foreach (var entry in pair.Entries)
            {
                if (entry.Status == DeepVerificationStatus.Matched)
                    continue;

                issues.Add(new DeepVerificationIssueDto(
                    issues.Count,
                    pair.PairId,
                    pair.DisplayName,
                    entry.RelativePath,
                    entry.Status.ToString(),
                    entry.Side?.ToString(),
                    entry.Message ?? DeepVerificationIssueMessage(entry),
                    entry.LeftSizeBytes,
                    entry.RightSizeBytes));
                if (issues.Count == DeepVerificationActivityLimit)
                    return issues;
            }
        }

        return issues;
    }

    private static string DeepVerificationIssueMessage(DeepVerificationEntry entry) =>
        entry.Status switch
        {
            DeepVerificationStatus.Mismatched => "File content or size differs.",
            DeepVerificationStatus.OnlyInLeft => "File exists only on the left side.",
            DeepVerificationStatus.OnlyInRight => "File exists only on the right side.",
            DeepVerificationStatus.Unstable => "At least one side changed while it was being checked.",
            DeepVerificationStatus.Error => "Unable to read or hash file.",
            _ => "Deep verification issue."
        };

    // Invokes the workflow's progress callback inline so observations stay ordered with the work.
    private sealed class ActionProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    // Keeps running wizard task information together while wizard task service processes it.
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
