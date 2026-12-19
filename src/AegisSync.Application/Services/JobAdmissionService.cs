namespace AegisSync.Application;

// Carries the rejection code and relevant plan evidence to the control surface.
public sealed class JobAdmissionException(
    string code,
    string message,
    string? planPath = null,
    object? findings = null,
    bool isConflict = false,
    Exception? innerException = null) : Exception(message, innerException)
{
    public string Code { get; } = code;
    public string? PlanPath { get; } = planPath;
    public object? Findings { get; } = findings;
    public bool IsConflict { get; } = isConflict;
    public string? RejectedAdmission { get; internal set; }
}

// Checks exact reviewed revisions and commits the queue receipt that authorizes child submissions.
public sealed class JobAdmissionService(
    IAdmissionPlanReader planReader,
    IPlanSafetyGuard safetyGuard,
    DestinationSpaceScheduler destinationSpace,
    IJobGroupStore groups,
    IJobAdmissionQueue queue,
    ISetupWorkGate gate,
    IReservationSource jobs,
    EndpointPathNamespaces? endpointPaths = null,
    IFileSystem? fileSystem = null,
    EndpointCoordinatedStagedExecutorOptions? endpointOptions = null,
    TwoWayReviewService? twoWayReview = null,
    IProfileRepository? profiles = null,
    WizardWorkspaceOptions? workspace = null,
    IRunTimingProvider? recovery = null,
    ReviewLifetime? reviews = null)
{
    private readonly PlanExecutionAdmission _admission = new(safetyGuard, endpointPaths);
    private readonly AdmissionRecordWait _recordWait = new();

    // A claim can move from the queue to durable execution during inspection.
    public async Task<string?> FindIncumbentAsync(CancellationToken ct) =>
        (await queue.ListAcceptedRunIdsAsync(ct)).FirstOrDefault() ??
        (await jobs.ReservationProbe.InspectActiveJobsAsync(ct)).FirstOrDefault(j => j.Owner == JobOwner.Orchestrator)?.RunId;

    public bool IsRetryingAdmission(Guid requestId, bool group) =>
        _recordWait.IsRetrying(new SubmissionIdentity(requestId, group).AdmissionId);

    public async Task<SubmitResultDto> SubmitAsync(SubmitDto request, CancellationToken ct, ReviewDesktop? desktop = null)
    {
        var plan = new SubmitGroupPlanDto(request.PlanPath, request.FolderPairId, DisplayName: null,
            request.SafetyOverrideApproved, request.JobDefinitionName, request.JobName, request.PlanRevision,
            request.SafetyAssessmentRevision);
        var receipt = await SubmitPlansAsync([plan], new(request.RequestId, false), desktop, ct);
        return receipt.Children.Single();
    }

    // The request identity lets a client recover the committed receipt after losing its response.
    public Task<SubmitGroupResultDto> SubmitGroupAsync(SubmitGroupDto request, CancellationToken ct, ReviewDesktop? desktop = null) =>
        SubmitPlansAsync(request.Plans, new(request.RequestId, true), desktop, ct);

    private async Task<SubmitGroupResultDto> SubmitPlansAsync(
        IReadOnlyList<SubmitGroupPlanDto> items, SubmissionIdentity identity, ReviewDesktop? desktop, CancellationToken ct)
    {
        if (identity.RequestId == Guid.Empty)
            throw new JobAdmissionException("request-id-required", "Submission requires a stable request ID.");
        if (items is not { Count: > 0 } || items.Any(plan => plan is null))
            throw new JobAdmissionException("plans-required", "Submission requires at least one plan.");

        var groupId = identity.AdmissionId;
        var fingerprint = PlanRevision.ComputeGroupAdmission(items);
        return await _recordWait.ShareAsync(groupId, fingerprint,
            () => AdmitOnceAsync(items, identity, fingerprint, desktop, ct), ct);
    }

    private async Task<SubmitGroupResultDto> AdmitOnceAsync(IReadOnlyList<SubmitGroupPlanDto> items,
        SubmissionIdentity identity, string fingerprint, ReviewDesktop? desktop, CancellationToken ct)
    {
        var groupId = identity.AdmissionId;
        var setupRevision = await gate.ReadRevisionAsync(ct);
        var minutes = (recovery?.GetRunTiming().Waits ?? WaitLimits.Defaults).JobRecordMinutes;
        try
        {
            return await _recordWait.RunAsync(groupId, fingerprint, minutes, reserve =>
                TrySubmitAsync(items, identity, fingerprint, setupRevision, reserve, desktop, ct), ct);
        }
        catch (JobAdmissionException rejection) when (rejection.Code != "request-content-changed")
        {
            // A committed receipt always wins. Unknown storage outcomes never release a pending ID.
            if (await FindMatchingAdmissionAsync(groupId, fingerprint, ct) is { IsCommitted: true } committed)
                return Receipt(committed.Group);
            rejection.RejectedAdmission = groupId;
            throw;
        }
    }

    private async Task<SubmitGroupResultDto> TrySubmitAsync(
        IReadOnlyList<SubmitGroupPlanDto> items, SubmissionIdentity identity, string fingerprint, Guid setupRevision, Action reserve, ReviewDesktop? desktop, CancellationToken ct)
    {
        var groupId = identity.AdmissionId;
        var previous = await FindMatchingAdmissionAsync(groupId, fingerprint, ct);
        if (previous is { IsCommitted: true })
            return Receipt(previous.Group);

        _recordWait.CheckOwner(groupId, fingerprint);
        var plans = new List<SyncPlan>(items.Count);
        var children = new List<JobGroupChildRecord>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var assessment = item.SafetyOverrideApproved ? item.SafetyAssessmentRevision : null;
            var plan = await ReadApprovedAsync(item.PlanPath, item.PlanRevision, assessment, ct);
            plans.Add(plan);
            var runId = identity.ChildRunId(index);
            children.Add(new JobGroupChildRecord(
                runId, queue.ApprovedPlanPath(runId), item.FolderPairId, item.DisplayName,
                item.JobDefinitionName, item.JobName, item.PlanRevision!, assessment,
                new(JobProgressCheckpoint.MeasureBacklog(plan),
                    PerformanceHistoryKeyBuilder.TryBuild(plan, item.JobDefinitionName, item.FolderPairId)),
                plan.JobDefinitionId));
        }
        CheckStorage(plans);
        await RequireCompleteTwoWayReviewAsync(plans, items, preflight: true, ct);

        await using var lease = await gate.EnterAsync(ct);
        await RequireSetupRevisionAsync(setupRevision, ct);
        previous = await FindMatchingAdmissionAsync(groupId, fingerprint, ct);
        if (previous is { IsCommitted: true })
            return Receipt(previous.Group);
        // Claim the retry slot before any protected profile read can release this lease.
        reserve();
        // A saved Mirror definition can be checked even while a job is active.
        for (var index = 0; index < plans.Count; index++)
            await RequireCurrentMirrorAsync(plans[index], items[index], ct);
        // An active writer's incomplete results cannot establish that the Review is stale.
        var incumbent = await FindIncumbentAsync(ct);
        if (incumbent is not null)
            throw new JobAdmissionException("job-active",
                $"The Orchestrator already has an active job ({incumbent}). Wait for it to finish.", isConflict: true);
        await RequireCompleteTwoWayReviewAsync(plans, items, preflight: false, ct);
        var reviewed = await RequireReviewOwnerAsync(desktop, items, ct);
        // All pairs share the setting captured at approval. Retrying an existing receipt
        // must not change its policy when Settings has since been edited.
        var saved = previous?.Group.Children[0];
        var (hours, waits) = saved is not null
            ? (saved.RecoveryHours, saved.Waits)
            : recovery?.GetRunTiming() ?? (AutomaticRecovery.DefaultHours, WaitLimits.Defaults);
        AutomaticRecovery.ValidateHours(hours);
        waits.Validate();
        for (var index = 0; index < children.Count; index++)
            children[index] = children[index] with { RecoveryHours = hours, Waits = waits };
        // A staged receipt can outlive an upgrade to performance history attribution.
        if (previous is not null &&
            !previous.Group.Children.Select(IgnoreHistoryKey).SequenceEqual(children.Select(IgnoreHistoryKey)))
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
                RecoveryHours = child.RecoveryHours,
                Waits = child.Waits,
                SafetyOverrideApproved = child.SafetyAssessmentRevision is not null,
                SafetyAssessmentRevision = child.SafetyAssessmentRevision,
                JobDefinitionName = child.JobDefinitionName,
                JobName = child.JobName,
                FolderPairId = child.FolderPairId,
                GroupId = groupId
            }, ct);
        }

        reviews?.BindAdmission(reviewed, groupId);
        await groups.CommitAdmissionAsync(groupId, ct);
        return Receipt(group);
    }

    private async Task<IReadOnlyList<WizardTaskDto>> RequireReviewOwnerAsync(
        ReviewDesktop? desktop, IReadOnlyList<SubmitGroupPlanDto> items, CancellationToken ct)
    {
        if (reviews is null) return [];
        try
        {
            return await reviews.RequireOwnerAsync(desktop, items.Select(item => item.PlanPath), ct,
                includeEarlierRevisions: true);
        }
        catch (WizardTaskStartBlockedException blocked)
        {
            // This check precedes staging. AdmitOnceAsync must still reconcile the receipt
            // before identifying the refused request to the caller.
            throw new JobAdmissionException(blocked.ErrorCode, blocked.Message, isConflict: true, innerException: blocked);
        }
    }

    private static JobGroupChildRecord IgnoreHistoryKey(JobGroupChildRecord child) =>
        child.QueuedProgress is { } progress
            ? child with { QueuedProgress = progress with { HistoryKey = null } }
            : child;

    private async Task<JobGroupAdmission?> FindMatchingAdmissionAsync(string groupId, string fingerprint, CancellationToken ct)
    {
        var existing = await groups.FindAdmissionAsync(groupId, ct);
        if (existing is not null && !string.Equals(
                existing.Group.AdmissionFingerprint, fingerprint, StringComparison.Ordinal))
            throw new JobAdmissionException("request-content-changed",
                "This request ID already belongs to different group content.", isConflict: true);

        return existing;
    }

    private async Task RequireSetupRevisionAsync(Guid expected, CancellationToken ct)
    {
        if (await gate.ReadRevisionAsync(ct) != expected)
            throw new JobAdmissionException("setup-changed",
                "Setup was cleared during admission. Prepare and review the plan again.", isConflict: true);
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
            plan = await planReader.ReadForAdmissionAsync(path, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (FileBusyException) { throw; }
        catch (Exception ex)
        {
            throw new JobAdmissionException("plan-read-failed", ex.Message, path);
        }

        if (_admission.CheckReviewed(plan, revision, assessment, endpointExecution: true) is { } rejection)
            throw new JobAdmissionException(rejection.Code, rejection.Message, path, rejection.Findings);
        return plan;
    }

    private void CheckStorage(IReadOnlyList<SyncPlan> plans)
    {
        var reservationPlans = plans.Select(destinationSpace.ResolveReservationRoots).ToArray();
        foreach (var plan in reservationPlans.Where(PlanExecutionAdmission.HasDestinationWrites))
        {
            if (PlanExecutionAdmission.CheckRootOverlap(plan) is { } overlap)
                throw new JobAdmissionException(overlap.Code, overlap.Message);
        }

        if (PlanExecutionAdmission.CheckGroupPaths(reservationPlans) is { } conflict)
            throw new JobAdmissionException(conflict.Code, conflict.Message);
        if (fileSystem is not null &&
            PlanExecutionAdmission.CheckPhysicalWritePaths(fileSystem, plans, endpointOptions?.StagingRoots,
                endpointExecution: true) is { } writeConflict)
            throw new JobAdmissionException(writeConflict.Code, writeConflict.Message);
        if (PlanExecutionAdmission.CheckDestinationSpace(destinationSpace, plans, endpointBatches: true) is { } rejection)
            throw new JobAdmissionException(rejection.Code, rejection.Message, findings: rejection.Findings);
    }

    private async Task RequireCurrentMirrorAsync(SyncPlan plan, SubmitGroupPlanDto item, CancellationToken ct)
    {
        if (!plan.SyncMode.IsOneWay() || (plan.ReviewedDeletePolicy != DeletePolicy.Delete &&
            !plan.Actions.Any(MirrorActions.IsApproved)))
            return;

        static JobAdmissionException Changed() => new("mirror-definition-changed",
            "The saved Mirror job or folder pair changed. Prepare and review it again.", isConflict: true);

        if (plan.ReviewedDeletePolicy != DeletePolicy.Delete || string.IsNullOrWhiteSpace(plan.ReviewedFolderPairId) ||
            item.FolderPairId != plan.ReviewedFolderPairId || string.IsNullOrWhiteSpace(item.JobDefinitionName) ||
            !EndpointJobLayout.IsSafeSegment(item.JobDefinitionName) || profiles is null ||
            string.IsNullOrWhiteSpace(workspace?.ProfilesFolder))
            throw Changed();

        SyncProfile profile;
        try
        {
            profile = await profiles.ReadAsync(Path.Combine(workspace.ProfilesFolder, item.JobDefinitionName + ".profile.json"), ct);
        }
        catch (FileBusyException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            throw Changed();
        }
        var pairs = profile.FolderPairs.Where(pair => pair.Id == item.FolderPairId).ToArray();
        if (profile.Id != plan.JobDefinitionId ||
            pairs is not [{ DeletePolicy: DeletePolicy.Delete } pair] ||
            pair.SyncMode != plan.SyncMode || !ManagedEndpointRoles.MatchesConfiguredPair(pair) ||
            !SamePath(pair.LeftPath, plan.LeftRoot) || !SamePath(pair.RightPath, plan.RightRoot))
            throw Changed();

        static bool SamePath(string saved, string reviewed) => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(saved)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(reviewed)), StringComparison.OrdinalIgnoreCase);
    }

    private async Task RequireCompleteTwoWayReviewAsync(
        IReadOnlyList<SyncPlan> plans, IReadOnlyList<SubmitGroupPlanDto> items, bool preflight, CancellationToken ct)
    {
        var reviews = plans.Select((plan, index) => (plan, item: items[index]))
            .Where(item => item.plan.SyncMode == SyncMode.TwoWay).ToArray();
        if (reviews.Length == 0)
            return;
        var service = twoWayReview ?? throw new JobAdmissionException("two-way-unavailable", "Two-way execution is unavailable.");
        try
        {
            foreach (var (plan, item) in reviews)
            {
                if (preflight)
                    await service.CheckReviewDefinitionAsync(plan, item.JobDefinitionName, item.FolderPairId, ct);
                else
                    await service.ValidateForAdmissionAsync(plan, item.JobDefinitionName, item.FolderPairId, ct);
            }
            foreach (var definition in reviews.GroupBy(entry => entry.item.JobDefinitionName, StringComparer.OrdinalIgnoreCase))
            {
                var profile = await service.ReadDefinitionAsync(definition.Key, ct);
                var required = profile.FolderPairs.Where(pair => pair.SyncMode == SyncMode.TwoWay)
                    .Select(pair => pair.Id).ToHashSet(StringComparer.Ordinal);
                if (!required.IsSubsetOf(definition.Select(entry => entry.item.FolderPairId!)))
                    throw new JobAdmissionException("two-way-combined-review-required",
                        "Submit the reviewed plans for every two-way pair in the saved job.");
            }
        }
        catch (WizardEngineValidationException ex)
        {
            throw new JobAdmissionException(ex.ErrorCode, ex.Message);
        }
        catch (FileBusyException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new JobAdmissionException("two-way-evidence-unavailable", ex.Message);
        }
    }
}
