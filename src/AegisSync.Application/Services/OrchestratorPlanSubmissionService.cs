namespace AegisSync.Application;

// Admits submitted work, reserves storage and coordinates dispatch and report publication.
public sealed class OrchestratorPlanSubmissionService
{
    private readonly IJobStore _jobStore;
    private readonly ISyncPlanReader _planReader;
    private readonly ISetupWorkGate _dispatchGate;
    private readonly IStagedPlanExecutor _executor;
    private readonly IClock _clock;
    private readonly PlanExecutionAdmission _admission;
    private readonly DestinationSpaceScheduler _destinationSpaceScheduler;
    private readonly JobCompletionService _completion;
    private readonly IFileSystem? _fileSystem;
    private readonly DestinationStagingRoots? _stagingRoots;
    private readonly TwoWayReviewService? _twoWayReview;

    public OrchestratorPlanSubmissionService(
        IJobStore jobStore,
        ISyncPlanReader planReader,
        IStagedPlanExecutor executor,
        ReportBuilder reportBuilder,
        IMarkdownReportWriter markdownReportWriter,
        IJsonReportWriter jsonReportWriter,
        DestinationSpaceScheduler destinationSpaceScheduler,
        IClock clock,
        ISetupWorkGate dispatchGate,
        IPlanSafetyGuard? planSafetyGuard = null,
        IPerformanceHistoryStore? performanceHistoryStore = null,
        PerformanceObservationBuilder? performanceObservationBuilder = null,
        EndpointPathNamespaces? endpointPaths = null,
        IFileSystem? fileSystem = null,
        DestinationStagingRoots? stagingRoots = null,
        TwoWayReviewService? twoWayReview = null,
        TwoWayRunVerification? twoWayVerification = null,
        IJobPauseController? control = null,
        IEndpointDispatchLifetime? operations = null)
    {
        _jobStore = jobStore;
        _planReader = planReader;
        _dispatchGate = dispatchGate;
        _executor = executor;
        _clock = clock;
        _destinationSpaceScheduler = destinationSpaceScheduler;
        _fileSystem = fileSystem;
        _stagingRoots = stagingRoots;
        _twoWayReview = twoWayReview;
        _admission = new PlanExecutionAdmission(planSafetyGuard ?? new SuspiciousBatchPlanSafetyGuard(), endpointPaths);
        _completion = new JobCompletionService(jobStore, clock, reportBuilder, markdownReportWriter, jsonReportWriter,
            performanceHistoryStore, performanceObservationBuilder ?? new PerformanceObservationBuilder(), twoWayVerification, control, operations);
    }

    public async Task<OrchestratorPlanSubmissionResult> ProcessAsync(
        OrchestratorPlanSubmissionRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            EndpointJobLayout.EnsureSafeSegment(request.RunId);
        }
        catch (InvalidDataException ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId,
                $"Submitted run id is unsafe: {ex.Message}");
        }

        const string expired = "The automatic recovery window for this interrupted submission has closed. Prepare and review again.";
        if (request.RecoveredClaim && RecoveryWindow.Closed(request.SubmittedAt, _clock.UtcNow, request.RecoveryHours))
            return OrchestratorPlanSubmissionResult.Failure(request.RunId, expired);

        if (string.IsNullOrWhiteSpace(request.PlanRevision))
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId, "This submission has no bound plan approval. Prepare and review the plan again.");

        SyncPlan plan;
        try
        {
            plan = await _planReader.ReadAsync(request.PlanPath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileBusyException ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(request.RunId, ex.Message) with { WaitingForFile = ex.FilePath };
        }
        catch (Exception ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId,
                $"Could not read submitted plan: {ex.Message}");
        }

        var admission = _admission.CheckReviewed(
            plan, request.PlanRevision,
            request.SafetyOverrideApproved ? request.SafetyAssessmentRevision : null,
            endpointExecution: true);
        if (admission is not null && admission.Code != "suspicious-plan")
            return OrchestratorPlanSubmissionResult.Failure(request.RunId, admission.Message);

        if (plan.SyncMode.IsOneWay() && (plan.Actions.Any(MirrorActions.IsApproved) ||
            plan.ReviewedDeletePolicy == DeletePolicy.Delete) && string.IsNullOrWhiteSpace(request.GroupId))
            return OrchestratorPlanSubmissionResult.Failure(request.RunId, "Mirror requires committed saved-job Review admission.");

        plan = plan with { RunIdCandidate = request.RunId };
        if (admission is not null)
        {
            return await FailBeforeExecutionWithJobArtifactAsync(
                request, plan, admission.Message, cancellationToken);
        }

        var observedAt = _clock.UtcNow;
        SyncPlan reservationPlan;
        DestinationSpaceScheduleResult schedule;
        PlanAdmissionRejection? storage;
        try
        {
            reservationPlan = _destinationSpaceScheduler.ResolveReservationRoots(plan);
            schedule = _destinationSpaceScheduler.ScheduleEndpointBatches([plan]);
            storage = PlanExecutionAdmission.CheckDestinationSpace(schedule);
            if (PlanExecutionAdmission.ReservesPaths(plan))
                storage ??= PlanExecutionAdmission.CheckRootOverlap(reservationPlan);
            if (_fileSystem is not null)
                storage ??= PlanExecutionAdmission.CheckPhysicalWritePaths(_fileSystem, [plan], _stagingRoots,
                    endpointExecution: true);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or NotSupportedException or OverflowException)
        {
            return OrchestratorPlanSubmissionResult.Failure(request.RunId, $"Invalid storage evidence: {ex.Message}");
        }
        if (storage is not null)
        {
            return await FailBeforeExecutionWithJobArtifactAsync(
                request, plan, storage.Message, cancellationToken);
        }

        var dispatchPreconditions = new EndpointExecutionDispatchPreconditions(
            DestinationSpaceProofSatisfied: true,
            PlanSafetyProofSatisfied: true,
            ProofId: $"submission-{request.RunId}");

        JobHandle? job = null;
        string? pathConflict;
        try
        {
            await using var lease = await _dispatchGate.EnterAsync(cancellationToken);
            pathConflict = await FindStorageConflictAsync(reservationPlan, plan, schedule.Volumes, observedAt, cancellationToken);
            if (pathConflict is null)
            {
                if (plan.SyncMode == SyncMode.TwoWay)
                {
                    if (_twoWayReview is null || string.IsNullOrWhiteSpace(request.GroupId))
                        return OrchestratorPlanSubmissionResult.Failure(request.RunId, "A two-way run requires committed Review admission.");
                    // A previously active run could settle while capacity and reservations were being checked.
                    await _twoWayReview.ValidateForAdmissionAsync(plan, request.JobDefinitionName, request.FolderPairId, cancellationToken);
                }
                if (request.RecoveredClaim && RecoveryWindow.Closed(request.SubmittedAt, _clock.UtcNow, request.RecoveryHours))
                    return OrchestratorPlanSubmissionResult.Failure(request.RunId, expired);
                job = await _jobStore.CreateJobAsync(
                    plan,
                    profileId: request.JobDefinitionName,
                    displayName: request.JobName,
                    cancellationToken,
                    folderPairId: request.FolderPairId,
                    dispatchProof: BuildExecutionDispatchProof(
                        reservationPlan, dispatchPreconditions, request, schedule.Volumes),
                    recovery: new(request.RecoveryHours, request.RecoveredClaim ? request.SubmittedAt : null, Waits: request.Waits));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileBusyException ex) when (job is null)
        {
            // The gate is released. Recheck all admission conditions on the next attempt.
            return OrchestratorPlanSubmissionResult.Failure(request.RunId, ex.Message) with { WaitingForFile = ex.FilePath };
        }
        catch (Exception ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId,
                $"Could not create submitted job artifact: {ex.Message}");
        }

        if (job is null)
            return await FailBeforeExecutionWithJobArtifactAsync(request, plan, pathConflict!, cancellationToken);

        await using var writer = await _jobStore.TryAcquireRunWriterAsync(job.RunId, cancellationToken);
        if (writer is null)
            return OrchestratorPlanSubmissionResult.Running(job, null, "Another worker owns the run.");

        job = await OrchestratorRunEvents.OpenAsync(await _jobStore.LoadJobAsync(job.RunId, cancellationToken), cancellationToken);
        if (job.Metadata.PendingCompletion is not null || JobStatuses.IsTerminal(job.Metadata.Status))
            return OrchestratorPlanSubmissionResult.Running(job, null, "The run is already being completed.");
        await _jobStore.UpdateStatusAsync(job, JobStatus.Running, cancellationToken);
        if (request.RecoveredClaim && (job.Metadata.InterruptedAt != request.SubmittedAt ||
            RecoveryWindow.Closed(request.SubmittedAt, _clock.UtcNow, request.RecoveryHours)))
        {
            await _completion.MarkUnfinishedActionsFailedAsync(job, expired, "RecoveryWindowClosed", cancellationToken);
            return await CompleteAsync(job, JobStatus.Failed, expired, cancellationToken);
        }

        try
        {
            if (_executor is IEndpointPreconditionedStagedPlanExecutor endpointExecutor)
                await endpointExecutor.ExecuteAsync(job, string.Empty, dispatchPreconditions, cancellationToken);
            else
                await _executor.ExecuteAsync(job, string.Empty, cancellationToken);
        }
        catch (EndpointWorkStillRunningException ex)
        {
            return await WriteInterimAsync(job, ex.Message, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var outcome = await CompleteAsync(job, JobStatus.Cancelled, "Cancelled via control channel.", CancellationToken.None);
            if (outcome.IsDeferred)
                return outcome;
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OrchestratorPlanSubmissionResult.Running(job, null, $"Execution will retry after an I/O failure: {ex.Message}");
        }
        catch (Exception ex)
        {
            var message = $"Execution failed: {ex.Message}";
            if (!await _completion.WritersStoppedAsync(job, cancellationToken))
                return await WriteInterimAsync(job, $"{message} Waiting for endpoint settlement.", cancellationToken);
            if (_executor is not IEndpointPreconditionedStagedPlanExecutor || job.Plan.SyncMode == SyncMode.TwoWay)
                await _completion.MarkUnfinishedActionsFailedAsync(job, message, "ExecutionException", cancellationToken);
            return await CompleteAsync(job, JobStatus.Failed, message, cancellationToken);
        }

        return await CompleteAsync(job, null, null, cancellationToken);
    }

    private async Task<OrchestratorPlanSubmissionResult> CompleteAsync(
        JobHandle job, JobStatus? requestedStatus, string? message, CancellationToken ct)
    {
        try
        {
            var report = await _completion.CompleteAsync(job, requestedStatus, ct);
            if (report is null)
                return await WriteInterimAsync(job, "Work still lacks terminal evidence.", ct);

            if (report.TerminalStatus == JobStatus.Unverified)
                return OrchestratorPlanSubmissionResult.Failure(job.RunId,
                    report.UnverifiedReason ?? "Finished (unverified).", job.JobFolder);
            return requestedStatus == JobStatus.Failed || job.Plan.SyncMode == SyncMode.TwoWay && report.TerminalStatus == JobStatus.Failed
                ? OrchestratorPlanSubmissionResult.Failure(job.RunId, report.BaselineFailure ?? message ?? "An approved two-way action failed.", job.JobFolder)
                : OrchestratorPlanSubmissionResult.Success(job, report);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return OrchestratorPlanSubmissionResult.Running(job, null, $"Completion will retry: {ex.Message}");
        }
    }

    private async Task<OrchestratorPlanSubmissionResult> WriteInterimAsync(JobHandle job, string message, CancellationToken ct)
    {
        try
        {
            var report = await _completion.WriteInterimAsync(job, ct);
            return OrchestratorPlanSubmissionResult.Running(job, report, message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OrchestratorPlanSubmissionResult.Running(job, null, $"{message} Could not write interim reports: {ex.Message}");
        }
    }

    private async Task<OrchestratorPlanSubmissionResult> FailBeforeExecutionWithJobArtifactAsync(
        OrchestratorPlanSubmissionRequest request, SyncPlan plan, string message, CancellationToken ct)
    {
        JobHandle job;
        try
        {
            job = await _jobStore.CreateJobAsync(
                plan, profileId: request.JobDefinitionName, displayName: request.JobName, ct, folderPairId: request.FolderPairId,
                recovery: new(request.RecoveryHours, request.RecoveredClaim ? request.SubmittedAt : null,
                    RejectedBeforeDispatch: true, Waits: request.Waits));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OrchestratorPlanSubmissionResult.Failure(
                request.RunId, $"{message} Could not create a failed job artifact: {ex.Message}");
        }

        await using var writer = await _jobStore.TryAcquireRunWriterAsync(job.RunId, ct);
        if (writer is null)
            return OrchestratorPlanSubmissionResult.Running(job, null, "Another worker owns the run.");

        job = await OrchestratorRunEvents.OpenAsync(await _jobStore.LoadJobAsync(job.RunId, ct), ct);
        await _completion.MarkUnfinishedActionsFailedAsync(job, message, "RejectedSubmission", ct);
        var outcome = await CompleteAsync(job, JobStatus.Failed, message, ct);
        if (!outcome.IsDeferred)
        {
            try
            {
                await _jobStore.WriteReportAsync(job, "failure.md", RenderSubmissionFailure(job.RunId, request.PlanPath, message), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Both final reports already describe the failure.
            }
        }
        return outcome;
    }

    private static string RenderSubmissionFailure(string runId, string planPath, string message) =>
        "# Submission failed" + Environment.NewLine +
        Environment.NewLine +
        $"Run id: {runId}" + Environment.NewLine +
        $"Plan: {planPath}" + Environment.NewLine +
        $"Reason: {message}" + Environment.NewLine;

    private async Task<string?> FindStorageConflictAsync(
        SyncPlan plan, SyncPlan logicalPlan, IReadOnlyList<DestinationSpaceVolumeSchedule> volumes, DateTimeOffset observedAt,
        CancellationToken cancellationToken)
    {
        string? activeJob = null;
        var reservesPaths = PlanExecutionAdmission.ReservesPaths(plan);
        var heldBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var reservations = _jobStore.ReservationProbe;
        foreach (var candidate in await reservations.InspectReservationsAsync(observedAt, cancellationToken))
        {
            if (candidate.Owner != JobOwner.Orchestrator || candidate.RunId == plan.RunIdCandidate)
                continue;
            // A run that settled during the probe can have written bytes after the free-space reading.
            if (JobStatuses.IsTerminal(candidate.Status) && candidate.LastUpdatedAt < observedAt)
                continue;

            var metadata = await reservations.ReadMetadataAsync(candidate.RunId, cancellationToken);
            if (metadata.RunId != candidate.RunId || metadata.Owner != JobOwner.Orchestrator)
                throw new InvalidDataException("The reservation owner changed during admission.");
            var proof = metadata.ExecutionDispatchProof;
            if (!JobStatuses.IsTerminal(metadata.Status))
            {
                if (GroupedRunId.Launch(candidate.RunId) != GroupedRunId.Launch(plan.RunIdCandidate))
                    activeJob ??= candidate.RunId;
                if (!reservesPaths)
                    continue;
                var incumbent = await reservations.LoadJobAsync(candidate.RunId, cancellationToken);
                var reservedPlan = incumbent.Plan;
                if (reservedPlan.RunIdCandidate != candidate.RunId || proof is null ||
                    PlanExecutionAdmission.CheckRevision(reservedPlan, proof.PlanRevision) is not null ||
                    !MatchesDispatch(reservedPlan, proof))
                    throw new InvalidDataException($"Cannot verify active reservations for '{candidate.RunId}'.");
                if (!PlanExecutionAdmission.ReservesPaths(reservedPlan))
                    continue;
                if (proof.PathReservation is { } paths)
                {
                    var sourceIsLeft = reservedPlan.SourceSide == EndpointSide.Left;
                    reservedPlan = reservedPlan with
                    {
                        LeftRoot = sourceIsLeft ? paths.SourceRoot : paths.DestinationRoot,
                        RightRoot = sourceIsLeft ? paths.DestinationRoot : paths.SourceRoot
                    };
                }
                if (PlanExecutionAdmission.CheckGroupPaths([plan, reservedPlan]) is { } conflict)
                    return $"Active run '{candidate.RunId}' has a conflicting path reservation. {conflict.Message}";
                if (_fileSystem is not null &&
                    (plan.SyncMode == SyncMode.TwoWay || reservedPlan.SyncMode == SyncMode.TwoWay) &&
                    PlanExecutionAdmission.CheckPhysicalWritePaths(_fileSystem, [logicalPlan, incumbent.Plan], _stagingRoots, true) is { } physical)
                    return $"Active run '{candidate.RunId}' has a conflicting storage reservation. {physical.Message}";
            }
            else if (metadata.LastUpdatedAt < observedAt)
            {
                continue;
            }

            // A rejected submission may have a terminal report without ever dispatching.
            if (proof is null)
                continue;
            foreach (var reservation in proof.VolumeReservations)
            {
                var held = heldBytes.GetValueOrDefault(reservation.VolumeKey);
                heldBytes[reservation.VolumeKey] = held + Math.Min(reservation.Bytes, long.MaxValue - held);
            }
        }

        foreach (var volume in volumes)
        {
            if (heldBytes.GetValueOrDefault(volume.VolumeKey) is not > 0L)
                continue;

            // Concurrent source batches can stage ahead of verification. Keep their aggregate
            // payload allowance until settlement, including work routed through another run's spool.
            var room = volume.AvailableBytes - volume.MinimumFreeBytes;
            if (volume.TotalActionBytes > room - heldBytes[volume.VolumeKey])
                return $"Destination volume '{volume.VolumeKey}' has insufficient unreserved space while another run owns capacity.";
        }

        return activeJob is null ? null : $"The Orchestrator already has an active job ({activeJob}).";
    }

    private JobExecutionDispatchProof BuildExecutionDispatchProof(
        SyncPlan plan,
        EndpointExecutionDispatchPreconditions dispatchPreconditions,
        OrchestratorPlanSubmissionRequest request,
        IReadOnlyList<DestinationSpaceVolumeSchedule> volumes)
    {
        var routes = plan.SyncMode == SyncMode.TwoWay ? TwoWayOperations.Routes(plan) : [];
        var endpointOperationIds = routes.Count > 0
            ? routes.Select(route => route.OperationId).ToArray() : EndpointOperationIds(plan);
        return new JobExecutionDispatchProof
        {
            ProofId = dispatchPreconditions.ProofId!,
            CreatedAt = _clock.UtcNow,
            DestinationSpaceProofSatisfied = dispatchPreconditions.DestinationSpaceProofSatisfied,
            PlanSafetyProofSatisfied = dispatchPreconditions.PlanSafetyProofSatisfied,
            ExecutorKind = JobExecutionDispatchProof.EndpointPreconditionedExecutorKind,
            PlanRevision = request.PlanRevision,
            SafetyAssessmentRevision = request.SafetyOverrideApproved ? request.SafetyAssessmentRevision : null,
            SourceSide = plan.SourceSide,
            EndpointOperationIds = endpointOperationIds,
            EndpointRoutes = routes,
            PathReservation = endpointOperationIds.Count > 0 ? new JobPathReservation(plan.SourceRoot, plan.DestinationRoot) : null,
            VolumeReservations = volumes.Select(volume =>
                new JobVolumeReservation(volume.VolumeKey, volume.TotalActionBytes)).ToArray()
        }.Validate();
    }

    internal static bool MatchesDispatch(SyncPlan plan, JobExecutionDispatchProof proof)
    {
        if (proof.SourceSide != plan.SourceSide ||
            (PlanExecutionAdmission.ReservesPaths(plan) && proof.PathReservation is null))
            return false;
        if (plan.SyncMode == SyncMode.TwoWay)
        {
            if (!proof.EndpointRoutes.SequenceEqual(TwoWayOperations.Routes(plan)))
                return false;
        }
        else if (proof.EndpointRoutes.Count != 0 || !proof.EndpointOperationIds.SequenceEqual(EndpointOperationIds(plan)))
            return false;

        return proof.VolumeReservations.Sum(volume => volume.Bytes) ==
            plan.Actions.Where(PlanExecutionAdmission.IsApprovedCopy).Sum(action => action.ExpectedSizeBytes ?? 0);
    }

    private static IReadOnlyList<string> EndpointOperationIds(SyncPlan plan)
    {
        var operations = new List<string>(4);
        if (plan.Actions.Any(PlanExecutionAdmission.IsApprovedCopy))
        {
            operations.Add(EndpointCopyBatchOperations.SourceFor(plan.RunIdCandidate).Value);
            operations.Add(EndpointCopyBatchOperations.DestinationFor(plan.RunIdCandidate).Value);
        }
        if (plan.Actions.Any(MirrorActions.IsApproved))
        {
            operations.Add(EndpointMirrorOperations.SourceFor(plan.RunIdCandidate).Value);
            operations.Add(EndpointMirrorOperations.DestinationFor(plan.RunIdCandidate).Value);
        }
        return operations;
    }

}
