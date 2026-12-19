using System.Net;

namespace AegisSync.Presentation.Tests;

// Provides a controllable orchestrator control client so the test can exercise its caller in isolation.
public sealed class FakeOrchestratorControlClient : IOrchestratorControlClient
{
    public OrchestratorHealth Health { get; set; } = new(
        Status: "ok",
        Role: "orchestrator",
        Version: "0.94 beta",
        TopologyRole: "orchestrator",
        OrchestratorId: "orchestrator",
        EndpointId: "endpoint",
        KeyId: "default",
        EndpointJobRoots: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["firebird"] = @"C:\Tmp\AegisSync\FirebirdEndpointJobs",
            ["aegis"] = @"C:\Tmp\AegisSync\AegisEndpointJobs"
        });
    public bool ThrowOnHealth { get; set; }
    public Func<Task<OrchestratorHealth>>? ReadHealth { get; set; }

    public List<JobSummaryDto> Jobs { get; } = [];
    public List<JobGroupSummaryDto> JobGroups { get; } = [];
    public List<(string GroupId, bool IncludeExecutionProgress)> JobGroupRequests { get; } = [];
    public Dictionary<string, JobStatusDto> JobStatuses { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, JobRunDefinitionDto> JobDefinitions { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, JobReviewPlansDto> ReviewPlans { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<ActionEventDto>> EventsByRun { get; } = new(StringComparer.Ordinal);
    public bool ThrowOnAnyEventRequest { get; set; }
    public HashSet<string> EventRunsThatThrow { get; } = new(StringComparer.Ordinal);
    public List<(string RunId, long Since)> EventRequests { get; } = [];
    public Dictionary<string, RunReport> ReportsByRun { get; } = new(StringComparer.Ordinal);
    public Dictionary<(string Id, bool Deep), string> MarkdownReports { get; } = [];
    public List<(string Id, bool Deep)> MarkdownRequests { get; } = [];
    public Dictionary<string, TaskCompletionSource> JobStatusDelayGates { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, TaskCompletionSource> JobStatusRequestedSignals { get; } = new(StringComparer.Ordinal);
    public List<string> CancelledJobStatusRequests { get; } = [];
    public HashSet<string> JobStatusRequestsIgnoringCancellation { get; } = new(StringComparer.Ordinal);

    public List<SubmitDto> Submissions { get; } = [];
    public List<SubmitGroupDto> GroupSubmissions { get; } = [];
    public bool DropNextGroupReply { get; set; }
    public List<string> CancelCalls { get; } = [];
    public List<string> PauseCalls { get; } = [];
    public List<string> ResumeCalls { get; } = [];
    public List<string> CancelGroupCalls { get; } = [];
    public List<string> PauseGroupCalls { get; } = [];
    public List<string> ResumeGroupCalls { get; } = [];
    public RuntimeConfigurationDto Configuration { get; set; } = new();
    public int GetConfigurationCalls { get; private set; }
    public List<RuntimeConfigurationDto> UpdateConfigurationCalls { get; } = [];
    public int PreviewClearAllDataCalls { get; private set; }
    public int ClearAllDataCalls { get; private set; }
    public List<IReadOnlyList<string>> PreviewClearAllDataTargetKindCalls { get; } = [];
    public List<IReadOnlyList<string>> ClearAllDataTargetKindCalls { get; } = [];
    public List<string> ClearPreviewRevisions { get; } = [];
    public ClearAllDataPreviewDto ClearAllDataPreview { get; set; } = new(
    [
        new ClearDataPathPreviewDto(
            "Jobs",
            @"C:\jobs",
            "JobsRoot",
            "OwnedRootContents",
            "WouldDelete",
            WasPresent: true,
            [new ClearDataPreviewEntryDto(@"C:\jobs\run-1", "Directory")])
    ], "preview-revision");
    public ClearAllDataResultDto? ClearAllDataResult { get; set; }
    public TaskCompletionSource? ListJobsDelayGate { get; set; }
    public TaskCompletionSource? ListJobsRequestedSignal { get; set; }

    public Task<MaintenanceCheck> CheckMaintenanceAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<OrchestratorHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        if (ThrowOnHealth) throw new HttpRequestException("unreachable");
        return ReadHealth?.Invoke() ?? Task.FromResult(Health);
    }

    public async Task<IReadOnlyList<JobSummaryDto>> ListJobsAsync(CancellationToken cancellationToken = default)
    {
        ListJobsRequestedSignal?.TrySetResult();
        if (ListJobsDelayGate is not null)
            await ListJobsDelayGate.Task.WaitAsync(cancellationToken);

        return Jobs.ToList();
    }

    public async Task<JobStatusDto?> GetJobAsync(string runId, CancellationToken cancellationToken = default)
    {
        if (JobStatusRequestedSignals.TryGetValue(runId, out var requested))
            requested.TrySetResult();
        if (JobStatusDelayGates.TryGetValue(runId, out var gate))
        {
            try
            {
                await gate.Task.WaitAsync(JobStatusRequestsIgnoringCancellation.Contains(runId)
                    ? CancellationToken.None : cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancelledJobStatusRequests.Add(runId);
                throw;
            }
        }

        return JobStatuses.TryGetValue(runId, out var s) ? s : null;
    }

    public Task<JobRunDefinitionDto?> GetJobDefinitionAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JobDefinitions.TryGetValue(runId, out var definition) ? definition : null);

    public Task<IReadOnlyList<JobGroupSummaryDto>> ListJobGroupsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<JobGroupSummaryDto>>(JobGroups.ToList());

    public Task<JobGroupSummaryDto?> GetJobGroupAsync(
        string groupId,
        CancellationToken cancellationToken = default,
        bool includeExecutionProgress = false)
    {
        JobGroupRequests.Add((groupId, includeExecutionProgress));
        return Task.FromResult(JobGroups.FirstOrDefault(g => string.Equals(g.GroupId, groupId, StringComparison.Ordinal)));
    }

    public Task<JobReviewPlansDto?> GetReviewPlansAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ReviewPlans.TryGetValue(runId, out var plans) ? plans : null);

    // Encode the fixture as UTF-8 lines to give observers the same cursor contract as the journal.
    public static long NextPosition(ActionEventDto row) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(row).LongLength + 1;

    public Task<ActionEventPageDto> GetEventPageAsync(
        string runId, long position, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        RecordRead(runId, position);
        var rows = EventsByRun.GetValueOrDefault(runId) ?? [];
        long cursor = 0;
        var index = 0;
        while (cursor < position && index < rows.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cursor += NextPosition(rows[index++]);
        }
        if (cursor != position) return Task.FromResult(new ActionEventPageDto([], 0, false, true));
        var page = rows.Skip(index).Take(limit).ToArray();
        return Task.FromResult(new ActionEventPageDto(page, cursor + page.Sum(NextPosition), index + page.Length < rows.Count));
    }

    public Task<IReadOnlyList<ActionEventDto>> GetEventsAsync(
        string runId, int since = 0, CancellationToken cancellationToken = default)
    {
        RecordRead(runId, since);

        if (!EventsByRun.TryGetValue(runId, out var list))
            return Task.FromResult<IReadOnlyList<ActionEventDto>>([]);
        return Task.FromResult<IReadOnlyList<ActionEventDto>>(list.Skip(since).ToList());
    }

    private void RecordRead(string runId, long since)
    {
        EventRequests.Add((runId, since));
        if (ThrowOnAnyEventRequest || EventRunsThatThrow.Contains(runId))
            throw new HttpRequestException(
                "Response status code does not indicate success: 404 (Not Found).",
                null,
                HttpStatusCode.NotFound);
    }

    public Task<RunReport?> GetReportAsync(string runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ReportsByRun.TryGetValue(runId, out var r) ? r : null);

    public Task DownloadRunMarkdownAsync(string runId, Stream destination, CancellationToken cancellationToken = default) =>
        DownloadMarkdownAsync(runId, false, destination, cancellationToken);

    public Task DownloadDeepVerificationMarkdownAsync(
        string taskId, Stream destination, CancellationToken cancellationToken = default) =>
        DownloadMarkdownAsync(taskId, true, destination, cancellationToken);

    private async Task DownloadMarkdownAsync(string id, bool deep, Stream destination, CancellationToken ct)
    {
        MarkdownRequests.Add((id, deep));
        if (!MarkdownReports.TryGetValue((id, deep), out var content))
            throw new HttpRequestException("Report is unavailable.");
        await destination.WriteAsync(System.Text.Encoding.UTF8.GetBytes(content), ct);
    }

    public bool DropNextSingleReply { get; set; }
    public Func<SubmissionIdentity, Exception>? RefuseRun { get; set; }

    public Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken cancellationToken = default)
    {
        Submissions.Add(request);
        if (RefuseRun is { } reject) throw reject(new(request.RequestId, false));
        if (DropNextSingleReply)
        {
            DropNextSingleReply = false;
            return Task.FromException<SubmitResultDto>(new HttpRequestException("Test dropped the reply."));
        }
        var runId = Guid.NewGuid().ToString("N");
        return Task.FromResult(new SubmitResultDto(runId, $"submit/{runId}.submit.json"));
    }

    public Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken cancellationToken = default)
    {
        GroupSubmissions.Add(request);
        if (RefuseRun is { } reject) throw reject(new(request.RequestId, true));
        if (DropNextGroupReply)
        {
            DropNextGroupReply = false;
            return Task.FromException<SubmitGroupResultDto>(new HttpRequestException("Test dropped the reply."));
        }

        var groupId = $"group-{request.RequestId:N}";
        var children = request.Plans.Select(_ =>
        {
            var runId = Guid.NewGuid().ToString("N");
            return new SubmitResultDto(runId, $"submit/{runId}.submit.json");
        }).ToArray();
        return Task.FromResult(new SubmitGroupResultDto(groupId, $"groups/{groupId}", children));
    }

    public Task<JobControlResult> CancelAsync(string runId, CancellationToken cancellationToken = default)
    {
        CancelCalls.Add(runId);
        return Task.FromResult(new JobControlResult(runId, "cancelling", false, true));
    }

    public Task<JobControlResult> PauseAsync(string runId, CancellationToken cancellationToken = default)
    {
        PauseCalls.Add(runId);
        return Task.FromResult(new JobControlResult(runId, "paused", true, false));
    }

    public Task<JobControlResult> ResumeAsync(string runId, CancellationToken cancellationToken = default)
    {
        ResumeCalls.Add(runId);
        return Task.FromResult(new JobControlResult(runId, "resumed", false, false));
    }

    public Task<JobControlResult> CancelGroupAsync(string groupId, CancellationToken cancellationToken = default)
    {
        CancelGroupCalls.Add(groupId);
        return Task.FromResult(new JobControlResult(groupId, "group-cancel-requested", false, true));
    }

    public Task<JobControlResult> PauseGroupAsync(string groupId, CancellationToken cancellationToken = default)
    {
        PauseGroupCalls.Add(groupId);
        return Task.FromResult(new JobControlResult(groupId, "group-paused", true, false));
    }

    public Task<JobControlResult> ResumeGroupAsync(string groupId, CancellationToken cancellationToken = default)
    {
        ResumeGroupCalls.Add(groupId);
        return Task.FromResult(new JobControlResult(groupId, "group-resumed", false, false));
    }

    public Task<RuntimeConfigurationDto> GetConfigurationAsync(CancellationToken cancellationToken = default)
    {
        GetConfigurationCalls++;
        return Task.FromResult(Configuration);
    }

    public Task<RuntimeConfigurationDto> UpdateConfigurationAsync(
        RuntimeConfigurationDto configuration,
        CancellationToken cancellationToken = default)
    {
        UpdateConfigurationCalls.Add(configuration);
        Configuration = configuration.Validate();
        Health = Health with { Configuration = Configuration };
        return Task.FromResult(Configuration);
    }

    public Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(CancellationToken cancellationToken = default)
    {
        PreviewClearAllDataCalls++;
        return Task.FromResult(ClearAllDataPreview);
    }

    public Task<ClearAllDataPreviewDto> PreviewClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        CancellationToken cancellationToken = default)
    {
        PreviewClearAllDataCalls++;
        PreviewClearAllDataTargetKindCalls.Add(targetKinds.ToArray());
        return Task.FromResult(FilterPreview(targetKinds));
    }

    public Task<ClearAllDataResultDto> ClearAllDataAsync(
        string previewRevision, CancellationToken cancellationToken = default)
    {
        ClearAllDataCalls++;
        ClearPreviewRevisions.Add(previewRevision);
        Jobs.Clear();
        JobGroups.Clear();
        JobStatuses.Clear();
        JobDefinitions.Clear();
        ReviewPlans.Clear();
        EventsByRun.Clear();
        ReportsByRun.Clear();
        Profiles.Clear();
        ProfilesByName.Clear();
        WizardTasks.Clear();
        PlansByPath.Clear();
        return Task.FromResult(ClearAllDataResult ?? new ClearAllDataResultDto(
        [
            new ClearDataPathResultDto("Jobs", @"C:\jobs", WasPresent: true, DeletedEntries: 1)
        ]));
    }

    public Task<ClearAllDataResultDto> ClearAllDataAsync(
        IReadOnlyList<string> targetKinds,
        string previewRevision,
        CancellationToken cancellationToken = default)
    {
        ClearAllDataCalls++;
        ClearPreviewRevisions.Add(previewRevision);
        ClearAllDataTargetKindCalls.Add(targetKinds.ToArray());
        return Task.FromResult(ClearAllDataResult ?? new ClearAllDataResultDto(
            FilterPreview(targetKinds).Paths
                .Select(p => new ClearDataPathResultDto(p.Name, p.Path, p.WasPresent, p.Entries.Count))
                .ToArray()));
    }

    private ClearAllDataPreviewDto FilterPreview(IReadOnlyList<string> targetKinds)
    {
        var selected = targetKinds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (selected.Count == 0)
            return ClearAllDataPreview;

        return ClearAllDataPreview with
        {
            Paths = ClearAllDataPreview.Paths
                .Where(p => selected.Contains(p.Kind))
                .ToArray()
        };
    }

    // ── Phase 8.1 ────────────────────────────────────────────────────────────

    public List<PlanRequestDto> PlanCalls { get; } = [];
    public Func<PlanRequestDto, PlanResultDto>? PlanResultFactory { get; set; }
    public Dictionary<string, PlanResultDto> PlansByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<PreflightRequestDto> PreflightCalls { get; } = [];
    public Func<PreflightRequestDto, PreflightResultDto>? PreflightResultFactory { get; set; }
    public List<RunPreparationRequestDto> RunPreparationCalls { get; } = [];
    public Func<RunPreparationRequestDto, RunPreparationResultDto>? RunPreparationResultFactory { get; set; }
    public List<DestinationSpaceCheckRequestDto> DestinationSpaceCheckCalls { get; } = [];
    public Func<DestinationSpaceCheckRequestDto, PreflightResultDto>? DestinationSpaceCheckResultFactory { get; set; }
    public List<DeepVerificationRequestDto> DeepVerificationCalls { get; } = [];
    public Func<DeepVerificationRequestDto, DeepVerificationResultDto>? DeepVerificationResultFactory { get; set; }
    public List<PlanApprovalRequestDto> PlanApprovalCalls { get; } = [];
    public List<PlanApprovalRequestDto> DirectionChangeCalls { get; } = [];
    public Func<PlanResultDto, PlanResultDto>? SavePlanApprovalRevision { get; set; }
    public List<WizardTaskDto> WizardTasks { get; } = [];
    public List<string> WizardTaskCancelCalls { get; } = [];
    public Func<RunPreparationRequestDto, Task<WizardTaskDto>>? StartRunPreparationTaskFactory { get; set; }
    public TaskCompletionSource? RunPreparationTaskStartedSignal { get; set; }
    public bool CancelWizardTaskLeavesTaskCancelling { get; set; }
    public Exception? CancelWizardFailure { get; set; }
    public int ClearWizardTaskCalls { get; private set; }
    public int ClearCompletedWizardTaskCalls { get; private set; }
    private int _profileLists;
    public TaskCompletionSource? FirstProfileListDelayGate { get; set; }
    public TaskCompletionSource? ClearCompletedWizardTasksDelayGate { get; set; }
    public Func<string, CancellationToken, Task<WizardTaskDto?>>? GetWizardTaskFactory { get; set; }
    public TaskCompletionSource? ClearCompletedWizardTasksRequestedSignal { get; set; }

    public List<ProfileSummaryDto> Profiles { get; } = [];
    public Dictionary<string, ProfileDto> ProfilesByName { get; } = new(StringComparer.Ordinal);
    public List<SaveProfileRequestDto> SaveProfileCalls { get; } = [];
    public List<string> DeleteProfileCalls { get; } = [];
    public TaskCompletionSource? ListProfilesDelayGate { get; set; }
    public TaskCompletionSource? ListProfilesRequestedSignal { get; set; }
    public TaskCompletionSource? GetProfileDelayGate { get; set; }
    public TaskCompletionSource? GetProfileRequestedSignal { get; set; }

    public Task<PlanResultDto> PlanAsync(PlanRequestDto request, CancellationToken cancellationToken = default)
    {
        PlanCalls.Add(request);
        var defaultResult = new PlanResultDto(
            PlanPath: $"scratch/{Guid.NewGuid():N}.plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: request.SyncMode, CompareMode: request.CompareMode,
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 0, Actions: []);
        var result = PlanResultFactory?.Invoke(request) ?? defaultResult;
        PlansByPath[result.PlanPath] = result;
        return Task.FromResult(result);
    }

    public Task<PreflightResultDto> PreflightAsync(PreflightRequestDto request, CancellationToken cancellationToken = default)
    {
        PreflightCalls.Add(request);
        return Task.FromResult(PreflightResultFactory?.Invoke(request) ?? new PreflightResultDto([]));
    }

    public Task<RunPreparationResultDto> PrepareRunAsync(
        RunPreparationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        RunPreparationCalls.Add(request);
        if (RunPreparationResultFactory is not null)
            return Task.FromResult(RunPreparationResultFactory(request));

        var issues = new List<PreflightIssueDto>();
        var plans = new List<PlanResultDto>();
        var pairResults = new List<RunPreparationPairResultDto>();
        foreach (var pair in request.FolderPairs.Where(p => p.IsEnabled))
        {
            var preflightRequest = new PreflightRequestDto(
                ProfilePath: request.JobDefinitionName,
                PlanPath: null,
                FolderPairId: pair.Id);
            PreflightCalls.Add(preflightRequest);
            issues.AddRange((PreflightResultFactory?.Invoke(preflightRequest) ?? new PreflightResultDto([])).Issues);
        }

        if (!issues.Any(issue => string.Equals(issue.Severity, "Error", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var pair in request.FolderPairs.Where(p => p.IsEnabled))
            {
                var planRequest = new PlanRequestDto(
                    $"{pair.Id}.left.manifest.jsonl",
                    $"{pair.Id}.right.manifest.jsonl",
                    pair.SyncMode,
                    pair.CompareMode);
                PlanCalls.Add(planRequest);
                var plan = PlanResultFactory?.Invoke(planRequest) ?? new PlanResultDto(
                    $"scratch/{Guid.NewGuid():N}.plan.json",
                    pair.LeftPath,
                    pair.RightPath,
                    pair.SyncMode,
                    pair.CompareMode,
                    TotalActions: 0,
                    CopyNew: 0,
                    CopyOverwrite: 0,
                    Skipped: 0,
                    TotalCopyBytes: 0,
                    Actions: []);
                PlansByPath[plan.PlanPath] = plan;
                plans.Add(plan);
                pairResults.Add(new RunPreparationPairResultDto(
                    pair.Id,
                    pair.DisplayName,
                    pair.LeftPath,
                    pair.RightPath,
                    "Planned",
                    plan));
            }
        }

        var snapshot = new RunPreparationSnapshotDto(
            RunId: $"prep-{Guid.NewGuid():N}",
            Status: issues.Any(issue => string.Equals(issue.Severity, "Error", StringComparison.OrdinalIgnoreCase))
                ? "PreflightBlocked"
                : "Succeeded",
            TotalPairs: request.FolderPairs.Count(pair => pair.IsEnabled),
            PlansPrepared: plans.Count,
            FilesHashed: 0,
            BytesHashed: plans.Sum(plan => plan.TotalCopyBytes),
            Endpoints:
            [
                new RunPreparationEndpointSnapshotDto(
                    "firebird",
                    "Left",
                    "Succeeded",
                    request.FolderPairs.Count(pair => pair.IsEnabled),
                    request.FolderPairs.Count(pair => pair.IsEnabled),
                    0,
                    0,
                    0),
                new RunPreparationEndpointSnapshotDto(
                    "aegis",
                    "Right",
                    "Succeeded",
                    request.FolderPairs.Count(pair => pair.IsEnabled),
                    request.FolderPairs.Count(pair => pair.IsEnabled),
                    0,
                    0,
                    0)
            ]);

        return Task.FromResult(new RunPreparationResultDto(
            plans,
            new PreflightResultDto(issues),
            snapshot,
            pairResults));
    }

    public Task<PreflightResultDto> CheckDestinationSpaceAsync(
        DestinationSpaceCheckRequestDto request,
        CancellationToken cancellationToken = default)
    {
        DestinationSpaceCheckCalls.Add(request);
        return Task.FromResult(DestinationSpaceCheckResultFactory?.Invoke(request) ?? new PreflightResultDto([]));
    }

    public Task<PlanResultDto> ChangeReviewDirectionsAsync(
        PlanApprovalRequestDto request, CancellationToken cancellationToken = default) =>
        ApplyReviewUpdate(request, DirectionChangeCalls, cancellationToken);

    public Task<PlanResultDto> SavePlanApprovalsAsync(
        PlanApprovalRequestDto request,
        CancellationToken cancellationToken = default) =>
        ApplyReviewUpdate(request, PlanApprovalCalls, cancellationToken);

    private Task<PlanResultDto> ApplyReviewUpdate(
        PlanApprovalRequestDto request, List<PlanApprovalRequestDto> calls, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        calls.Add(request);
        if (PlansByPath.TryGetValue(request.PlanPath, out var original))
        {
            var approvals = request.Actions.ToDictionary(a => a.ActionId, a => a.Approval, StringComparer.Ordinal);
            var updated = original with
            {
                Actions = original.Actions
                    .Select(action => approvals.TryGetValue(action.ActionId, out var approval)
                        ? action with { Approval = approval }
                        : action)
                    .ToArray()
            };
            updated = SavePlanApprovalRevision?.Invoke(updated) ?? updated;
            PlansByPath[updated.PlanPath] = updated;
            return Task.FromResult(updated);
        }

        var actions = request.Actions.Select(a => new PlanActionDto(
            a.ActionId,
            a.ActionId + ".bin",
            "CopyNew",
            "MissingRight",
            1,
            a.Approval)).ToArray();
        return Task.FromResult(new PlanResultDto(
            request.PlanPath,
            "L",
            "R",
            "OneWayLeftToRight",
            "Checksum",
            actions.Length,
            actions.Length,
            0,
            0,
            actions.Length,
            actions,
            PlanRevision: request.PlanRevision));
    }

    public Task<WizardTaskDto> StartPlanTaskAsync(PlanRequestDto request, CancellationToken cancellationToken = default)
    {
        PlanCalls.Add(request);
        var result = PlanResultFactory?.Invoke(request) ?? new PlanResultDto(
            PlanPath: $"scratch/{Guid.NewGuid():N}.plan.json",
            LeftRoot: "L", RightRoot: "R",
            SyncMode: request.SyncMode, CompareMode: request.CompareMode,
            TotalActions: 0, CopyNew: 0, CopyOverwrite: 0, Skipped: 0,
            TotalCopyBytes: 0, Actions: []);
        PlansByPath[result.PlanPath] = result;
        var task = CompletedTask("Plan", planResult: result);
        WizardTasks.Insert(0, task);
        return Task.FromResult(task);
    }

    public Task<WizardTaskDto> StartPreflightTaskAsync(PreflightRequestDto request, CancellationToken cancellationToken = default)
    {
        PreflightCalls.Add(request);
        var result = PreflightResultFactory?.Invoke(request) ?? new PreflightResultDto([]);
        var task = CompletedTask("Preflight", preflightResult: result);
        WizardTasks.Insert(0, task);
        return Task.FromResult(task);
    }

    public async Task<WizardTaskDto> StartRunPreparationTaskAsync(
        RunPreparationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (StartRunPreparationTaskFactory is not null)
        {
            RunPreparationCalls.Add(request);
            var startedTask = await StartRunPreparationTaskFactory(request);
            WizardTasks.Insert(0, startedTask);
            RunPreparationTaskStartedSignal?.TrySetResult();
            return startedTask;
        }

        var result = await PrepareRunAsync(request, cancellationToken);
        var task = CompletedTask("RunPreparation", runPreparationResult: result) with
        {
            PreflightResult = result.Preflight,
            PreparationSnapshot = result.Snapshot
        };
        WizardTasks.Insert(0, task);
        return task;
    }

    public Task<WizardTaskDto> StartDeepVerificationTaskAsync(
        DeepVerificationRequestDto request,
        CancellationToken cancellationToken = default)
    {
        DeepVerificationCalls.Add(request);
        var result = DeepVerificationResultFactory?.Invoke(request) ?? new DeepVerificationResultDto(
            RunId: $"wiz-{Guid.NewGuid():N}",
            OutputFolder: @"C:\verify",
            MarkdownReportPath: @"C:\verify\deep-verification.md",
            JsonReportPath: @"C:\verify\deep-verification.json",
            PairCount: 1,
            TotalEntries: 0,
            Matched: 0,
            Mismatched: 0,
            OnlyInLeft: 0,
            OnlyInRight: 0,
            Unstable: 0,
            Errors: 0,
            Problems: 0);
        var task = CompletedTask("DeepVerification", deepVerificationResult: result) with
        {
            JobDefinitionName = request.ProfileName
        };
        WizardTasks.Insert(0, task);
        return Task.FromResult(task);
    }

    public Task<WizardTaskDto?> GetWizardTaskAsync(string taskId, CancellationToken cancellationToken = default) =>
        GetWizardTaskFactory is not null
            ? GetWizardTaskFactory(taskId, cancellationToken)
            : Task.FromResult(WizardTasks.FirstOrDefault(t => t.TaskId == taskId));

    public Task<IReadOnlyList<WizardTaskDto>> ListWizardTasksAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<WizardTaskDto>>(WizardTasks.ToList());

    public TaskCompletionSource? CancelTaskResponse { get; set; }

    public async Task<WizardTaskDto> CancelWizardTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        WizardTaskCancelCalls.Add(taskId);
        if (CancelWizardFailure is { } failure) throw failure;
        var existing = WizardTasks.FirstOrDefault(t => t.TaskId == taskId);
        var existingIsActive = existing?.Status is "Queued" or "Running" or "Cancelling";
        var status = CancelWizardTaskLeavesTaskCancelling && existingIsActive
            ? "Cancelling"
            : "Cancelled";
        var cancelled = (existing ?? new WizardTaskDto(
            taskId, "Unknown", "Cancelled", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            new WizardTaskProgressDto("Cancelled.", 0, 0, 0, null),
            null, null, null, null)) with
        {
            Status = status,
            CompletedAt = status == "Cancelled" ? DateTimeOffset.UtcNow : null,
            Progress = (existing?.Progress ?? new WizardTaskProgressDto(null, 0, 0, 0, null)) with
            {
                Stage = status == "Cancelled" ? "Cancelled." : "Cancelling..."
            }
        };
        WizardTasks.RemoveAll(t => t.TaskId == taskId);
        WizardTasks.Insert(0, cancelled);
        if (CancelTaskResponse is { } delay)
            await delay.Task.WaitAsync(cancellationToken);
        return cancelled;
    }

    public async Task<int> ClearCompletedWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        ClearCompletedWizardTasksRequestedSignal?.TrySetResult();
        if (ClearCompletedWizardTasksDelayGate is not null)
            await ClearCompletedWizardTasksDelayGate.Task.WaitAsync(cancellationToken);

        ClearCompletedWizardTaskCalls++;
        var deleted = WizardTasks.RemoveAll(t => t.Status is "Succeeded" or "Failed" or "Cancelled");
        return deleted;
    }

    public int DiscardReviewCalls { get; private set; }
    public Exception? DiscardFailure { get; set; }
    public Task DiscardReviewAsync(CancellationToken cancellationToken = default)
    {
        DiscardReviewCalls++;
        return DiscardFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }

    public Task<int> ClearWizardTasksAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ClearWizardTaskCalls++;
        var deleted = WizardTasks.Count;
        WizardTasks.Clear();
        return Task.FromResult(deleted);
    }

    private static WizardTaskDto CompletedTask(
        string kind,
        PlanResultDto? planResult = null,
        PreflightResultDto? preflightResult = null,
        DeepVerificationResultDto? deepVerificationResult = null,
        RunPreparationResultDto? runPreparationResult = null) =>
        new(
            TaskId: $"wiz-{Guid.NewGuid():N}",
            Kind: kind,
            Status: "Succeeded",
            CreatedAt: DateTimeOffset.UtcNow,
            StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: DateTimeOffset.UtcNow,
            Progress: new WizardTaskProgressDto($"{kind} complete.", 0, 0, 0, null),
            PlanResult: planResult,
            PreflightResult: preflightResult,
            ErrorMessage: null,
            DeepVerificationResult: deepVerificationResult,
            RunPreparationResult: runPreparationResult,
            PreparationSnapshot: runPreparationResult?.Snapshot);

    public async Task<IReadOnlyList<ProfileSummaryDto>> ListProfilesAsync(CancellationToken cancellationToken = default)
    {
        ListProfilesRequestedSignal?.TrySetResult();
        if (Interlocked.Increment(ref _profileLists) == 1 && FirstProfileListDelayGate is not null)
            await FirstProfileListDelayGate.Task.WaitAsync(cancellationToken);
        if (ListProfilesDelayGate is not null)
            await ListProfilesDelayGate.Task.WaitAsync(cancellationToken);

        return Profiles.ToList();
    }

    public async Task<ProfileDto?> GetProfileAsync(string name, CancellationToken cancellationToken = default)
    {
        GetProfileRequestedSignal?.TrySetResult();
        if (GetProfileDelayGate is not null)
            await GetProfileDelayGate.Task.WaitAsync(cancellationToken);

        return ProfilesByName.TryGetValue(name, out var p) ? p : null;
    }

    public TaskCompletionSource? SaveDelay { get; set; }
    public async Task<SaveProfileResultDto> SaveProfileAsync(SaveProfileRequestDto request, CancellationToken cancellationToken = default)
    {
        SaveProfileCalls.Add(request);
        if (SaveDelay is not null)
            await SaveDelay.Task.WaitAsync(cancellationToken);
        var path = $@"C:\profiles\{request.Name}.profile.json";
        var revision = Guid.NewGuid().ToString("N");
        ProfilesByName[request.Name] = request.Profile with { Revision = revision };
        Profiles.RemoveAll(p => string.Equals(p.Name, request.Name, StringComparison.Ordinal));
        Profiles.Add(new ProfileSummaryDto(
            request.Name,
            path,
            request.Profile.Id,
            request.Profile.Name,
            request.Profile.FolderPairs.Count,
            revision));
        return new SaveProfileResultDto(request.Name, path, revision);
    }

    public Task DeleteProfileAsync(string name, string? expectedRevision, CancellationToken cancellationToken = default)
    {
        DeleteProfileCalls.Add(name);
        ProfilesByName.Remove(name);
        Profiles.RemoveAll(p => string.Equals(p.Name, name, StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}
