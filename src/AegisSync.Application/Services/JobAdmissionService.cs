namespace AegisSync.Application;

public sealed class JobAdmissionException(
    string code,
    string message,
    string? planPath = null,
    object? findings = null,
    bool isConflict = false) : Exception(message)
{
    public string Code { get; } = code;
    public string? PlanPath { get; } = planPath;
    public object? Findings { get; } = findings;
    public bool IsConflict { get; } = isConflict;
}

public sealed class JobAdmissionService(
    ISyncPlanReader planReader,
    IPlanSafetyGuard safetyGuard,
    DestinationSpaceScheduler destinationSpace,
    IJobGroupStore groups,
    IJobAdmissionQueue queue,
    ISetupWorkGate gate,
    IClock clock)
{
    private readonly PlanExecutionAdmission _admission = new(safetyGuard);

    public async Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken ct)
    {
        await using var lease = await gate.EnterAsync(ct);
        var assessment = request.SafetyOverrideApproved ? request.SafetyAssessmentRevision : null;
        var plan = await ReadApprovedAsync(request.PlanPath, request.PlanRevision, assessment, ct);
        CheckSpace([plan]);

        var runId = Guid.NewGuid().ToString("N");
        await queue.StageAsync(plan, new OrchestratorPlanSubmissionRequest
        {
            RunId = runId,
            PlanPath = queue.ApprovedPlanPath(runId),
            PlanRevision = request.PlanRevision,
            SubmittedAt = clock.UtcNow,
            SafetyOverrideApproved = assessment is not null,
            SafetyAssessmentRevision = assessment,
            JobDefinitionName = request.JobDefinitionName,
            JobName = request.JobName,
            FolderPairId = request.FolderPairId
        }, ct);
        return new SubmitResultDto(runId, queue.SubmitPath(runId, groupChild: false));
    }

    public async Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty)
            throw new JobAdmissionException("request-id-required", "Group submission requires a stable request ID.");
        if (request.Plans is not { Count: > 0 } || request.Plans.Any(plan => plan is null))
            throw new JobAdmissionException("plans-required", "Group submission requires at least one plan.");

        var groupId = $"group-{request.RequestId:N}";
        var fingerprint = PlanRevision.ComputeGroupAdmission(request.Plans);
        await using var lease = await gate.EnterAsync(ct);
        var previous = await groups.FindAdmissionAsync(groupId, ct);
        if (previous is not null)
        {
            if (!string.Equals(previous.Group.AdmissionFingerprint, fingerprint, StringComparison.Ordinal))
                throw new JobAdmissionException("request-content-changed",
                    "This request ID already belongs to different group content.", isConflict: true);
            if (previous.IsCommitted)
                return Receipt(previous.Group);
        }

        var plans = new List<SyncPlan>(request.Plans.Count);
        var children = new List<JobGroupChildRecord>(request.Plans.Count);
        for (var index = 0; index < request.Plans.Count; index++)
        {
            var item = request.Plans[index];
            var assessment = item.SafetyOverrideApproved ? item.SafetyAssessmentRevision : null;
            var plan = await ReadApprovedAsync(item.PlanPath, item.PlanRevision, assessment, ct);
            plans.Add(plan);
            var runId = PlanRevision.GroupChildRunId(groupId, index);
            children.Add(new JobGroupChildRecord(
                runId, queue.ApprovedPlanPath(runId), item.FolderPairId, item.DisplayName,
                item.JobDefinitionName, item.JobName, item.PlanRevision!, assessment,
                new(JobProgressCheckpoint.MeasureBacklog(plan),
                    PerformanceHistoryKeyBuilder.TryBuild(plan, item.JobDefinitionName, item.FolderPairId))));
        }
        if (PlanExecutionAdmission.CheckGroupPaths(plans) is { } pathConflict)
            throw new JobAdmissionException(pathConflict.Code, pathConflict.Message);
        CheckSpace(plans);

        if (previous is not null && !previous.Group.Children.SequenceEqual(children))
            throw new InvalidDataException("Staged group admission does not match the reviewed child plans.");

        var group = previous?.Group ?? await groups.PrepareAdmissionAsync(groupId, fingerprint, children, ct);
        for (var index = 0; index < group.Children.Count; index++)
        {
            var child = group.Children[index];
            await queue.StageAsync(plans[index], new OrchestratorPlanSubmissionRequest
            {
                RunId = child.RunId,
                PlanPath = child.PlanPath,
                PlanRevision = child.PlanRevision,
                SubmittedAt = group.CreatedAt,
                SafetyOverrideApproved = child.SafetyAssessmentRevision is not null,
                SafetyAssessmentRevision = child.SafetyAssessmentRevision,
                JobDefinitionName = child.JobDefinitionName,
                JobName = child.JobName,
                FolderPairId = child.FolderPairId,
                GroupId = groupId
            }, ct);
        }

        await groups.CommitAdmissionAsync(groupId, ct);
        return Receipt(group);
    }

    private SubmitGroupResultDto Receipt(JobGroupRecord group) => new(
        group.GroupId,
        group.GroupFolder,
        group.Children.Select(child => new SubmitResultDto(
            child.RunId, queue.SubmitPath(child.RunId, groupChild: true))).ToArray());

    private async Task<SyncPlan> ReadApprovedAsync(string path, string? revision, string? assessment, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new JobAdmissionException("plan-path-required", "A reviewed plan path is required.");

        SyncPlan plan;
        try
        {
            plan = await planReader.ReadAsync(path, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new JobAdmissionException("plan-read-failed", ex.Message, path);
        }

        if (_admission.CheckReviewed(plan, revision, assessment, endpointExecution: true) is { } rejection)
            throw new JobAdmissionException(rejection.Code, rejection.Message, path, rejection.Findings);
        return plan;
    }

    private void CheckSpace(IReadOnlyList<SyncPlan> plans)
    {
        if (PlanExecutionAdmission.CheckDestinationSpace(destinationSpace, plans) is { } rejection)
            throw new JobAdmissionException(rejection.Code, rejection.Message, findings: rejection.Findings);
    }
}
