namespace AegisSync.Application;

// Coordinates revision-bound cleanup preview, exclusion of active work and durable reset outcomes.
public sealed class SetupDataResetService(
    IActiveJobInventory jobs,
    IWizardTaskActivity wizardTasks,
    ISetupDataCleaner cleaner,
    ISetupWorkGate gate,
    IJobAdmissionQueue queue,
    ISetupDataCleanupJournal journal)
{
    // Hold the work gate from the active-work check through the revision update.
    public async Task<SetupDataResetResult> ResetAsync(
        SetupDataResetRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await gate.EnterAsync(cancellationToken);
        var blocker = await FindBlockerAsync(cancellationToken);
        if (blocker is not null)
            return new SetupDataResetResult(blocker.ErrorCode, blocker.ActiveRunIds, blocker.ActiveWizardTaskIds, []);

        var targets = await PrepareAsync(request, cancellationToken);
        var rejected = targets.Where(t => t.Preview.Status == SetupDataResetPreviewPathStatus.Rejected)
            .Select(t => t.Result with
            {
                Status = SetupDataResetPathStatus.Rejected,
                WasPresent = t.Preview.WasPresent,
                Reason = t.Preview.Reason
            })
            .ToArray();
        if (rejected.Length > 0)
            return new SetupDataResetResult("unsafe-clear-target", [], [], rejected);

        if (string.IsNullOrWhiteSpace(request.PreviewRevision))
            return new SetupDataResetResult("clear-preview-required", [], [], []);

        var revision = ComputeRevision(targets);
        if (!string.Equals(revision, request.PreviewRevision, StringComparison.Ordinal))
            return new SetupDataResetResult("stale-clear-preview", [], [], []);

        try
        {
            return await CleanAsync(targets, revision, cancellationToken);
        }
        finally
        {
            // A probe that started during cleanup must also reacquire and review its inputs.
            await gate.AdvanceRevisionAsync(CancellationToken.None);
        }
    }

    public async Task<SetupDataResetPreviewResult> PreviewAsync(
        SetupDataResetRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var lease = await gate.EnterAsync(cancellationToken);
        var blocker = await FindBlockerAsync(cancellationToken);
        if (blocker is not null)
            return new SetupDataResetPreviewResult(blocker.ErrorCode, blocker.ActiveRunIds, blocker.ActiveWizardTaskIds, []);

        var targets = await PrepareAsync(request, cancellationToken);
        var previews = targets.Select(t => new SetupDataResetPathPreview(
                t.Result.Name, t.Result.Path, t.Result.Kind, t.Result.Mode,
                t.Preview.Status, t.Preview.WasPresent, t.Preview.Entries, t.Preview.Reason))
            .ToArray();
        if (previews.Any(p => p.Status == SetupDataResetPreviewPathStatus.Rejected))
            return new SetupDataResetPreviewResult("unsafe-clear-target", [], [], previews);

        return new SetupDataResetPreviewResult(null, [], [], previews, ComputeRevision(targets));
    }

    private async Task<SetupDataResetResult> CleanAsync(
        PreparedResetTarget[] targets,
        string revision,
        CancellationToken cancellationToken)
    {
        var operation = new SetupDataCleanupAttempt(
            Guid.NewGuid(), revision, SetupDataCleanupState.InProgress,
            targets.Select(t => t.Result.Path).ToArray(), []);
        try
        {
            await journal.SaveAsync(operation, cancellationToken);
            await gate.AdvanceRevisionAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SetupDataResetResult("clear-journal-unavailable", [], [], [], operation.OperationId);
        }

        var results = new List<SetupDataResetPathResult>(targets.Length);
        var state = SetupDataCleanupState.Interrupted;
        try
        {
            foreach (var target in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cleanup = await cleaner.CleanAsync(target.CleanupTarget!, target.Preview, cancellationToken);
                results.Add(target.Result with
                {
                    Status = cleanup.Status,
                    WasPresent = cleanup.WasPresent,
                    DeletedEntries = cleanup.DeletedEntries,
                    Reason = cleanup.Reason
                });
                if (cleanup.Status == SetupDataResetPathStatus.Rejected)
                    break;

                await SaveOutcomeAsync(SetupDataCleanupState.InProgress);
            }

            if (results.Count == targets.Length && results.All(r => r.Status != SetupDataResetPathStatus.Rejected))
                state = SetupDataCleanupState.Completed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // The journal still holds the last durable checkpoint if the operation cannot be updated.
        }

        try
        {
            await SaveOutcomeAsync(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            state = SetupDataCleanupState.Interrupted;
        }

        return new SetupDataResetResult(
            state == SetupDataCleanupState.Completed ? null : "clear-interrupted",
            [], [], results, operation.OperationId);

        Task SaveOutcomeAsync(SetupDataCleanupState outcome) =>
            journal.SaveAsync(operation with { State = outcome, Results = results.ToArray() }, CancellationToken.None);
    }

    public async Task<MaintenanceActivity?> CheckActivityAsync(CancellationToken cancellationToken)
    {
        await using var lease = await gate.EnterAsync(cancellationToken);
        var work = await ReadWorkAsync(cancellationToken);
        return work is null ? null : new MaintenanceActivity(
            ActivitySummary.From(work.Jobs), ActivitySummary.From(work.Tasks),
            ActivitySummary.From(work.Submissions.AcceptedRunIds), work.Submissions.AwaitingReceipt);
    }

    private async Task<SetupDataResetBlocker?> FindBlockerAsync(CancellationToken cancellationToken)
    {
        var work = await ReadWorkAsync(cancellationToken);
        if (work is null)
            return new SetupDataResetBlocker("work-state-unavailable", [], []);
        if (work.Jobs.Count > 0)
            return new SetupDataResetBlocker("active-jobs-present", work.Jobs, []);
        if (work.Tasks.Count > 0)
            return new SetupDataResetBlocker("active-wizard-tasks-present", [], work.Tasks);

        var accepted = work.Submissions.AcceptedRunIds;
        return accepted.Count > 0
            ? new SetupDataResetBlocker("accepted-work-present", accepted, [])
            : null;
    }

    // Called only under the work gate. A read failure cannot be interpreted as an empty queue.
    private async Task<WorkRecords?> ReadWorkAsync(CancellationToken ct)
    {
        try
        {
            var active = await jobs.InspectActiveJobsAsync(ct);
            return new WorkRecords(active.Select(job => job.RunId).ToArray(),
                wizardTasks.ListActiveTaskIds(ct), await queue.InspectSubmissionsAsync(ct));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    // Retains full blocker lists for cleanup while the operator snapshot limits its examples.
    private sealed record WorkRecords(
        IReadOnlyList<string> Jobs, IReadOnlyList<string> Tasks, SubmissionActivity Submissions);

    private async Task<PreparedResetTarget[]> PrepareAsync(
        SetupDataResetRequest request,
        CancellationToken cancellationToken)
    {
        var prepared = new List<PreparedResetTarget>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in request.Targets.Where(t => !string.IsNullOrWhiteSpace(t.Path)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryNormalizePath(target.Path, out var path, out var reason))
            {
                prepared.Add(Rejected(target, reason));
                continue;
            }

            if (!paths.Add(path))
                continue;

            try
            {
                var hasMarker = await cleaner.HasValidOwnershipMarkerAsync(path, target.Kind, cancellationToken);
                var mode = hasMarker ? SetupDataResetCleanupMode.OwnedRootContents : SetupDataResetCleanupMode.OwnedArtifactsOnly;
                var cleanupTarget = new SetupDataResetCleanupTarget(target.Name, path, target.Kind, mode);
                var preview = await cleaner.PreviewAsync(cleanupTarget, cancellationToken);
                var result = new SetupDataResetPathResult(
                    target.Name, path, target.Kind, mode, SetupDataResetPathStatus.Skipped, preview.WasPresent, 0);
                prepared.Add(new PreparedResetTarget(cleanupTarget, result, preview));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                prepared.Add(Rejected(target with { Path = path }, ex.Message));
            }
        }

        return prepared.ToArray();
    }

    private static string ComputeRevision(PreparedResetTarget[] targets) =>
        ArtifactRevision.Compute("aegissync/setup-preview/1", writer =>
        {
            writer.Write(targets.Length);
            foreach (var target in targets.OrderBy(t => t.Result.Path, StringComparer.OrdinalIgnoreCase))
            {
                writer.Write(target.Result.Path);
                writer.Write((int)target.Result.Kind);
                writer.Write((int)target.CleanupTarget!.Mode);
                writer.Write((int)target.Preview.Status);
                writer.Write(target.Preview.WasPresent);

                writer.Write(target.Preview.Entries.Count);
                foreach (var entry in target.Preview.Entries.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
                {
                    writer.Write(entry.Path);
                    writer.Write((int)entry.Kind);
                }

                var snapshot = target.Preview.Snapshot ?? [];
                writer.Write(snapshot.Count);
                foreach (var entry in snapshot.OrderBy(e => e.Entry.Path, StringComparer.OrdinalIgnoreCase))
                {
                    writer.Write(entry.Entry.Path);
                    writer.Write((int)entry.Entry.Kind);
                    writer.Write(entry.Identity);
                }
            }
        });

    private static PreparedResetTarget Rejected(SetupDataResetTarget target, string reason) =>
        new(null,
            new SetupDataResetPathResult(
                target.Name, target.Path, target.Kind, null, SetupDataResetPathStatus.Rejected, false, 0, reason),
            new SetupDataResetCleanupPreview(false, [], SetupDataResetPreviewPathStatus.Rejected, reason));

    private static bool TryNormalizePath(string path, out string normalized, out string reason)
    {
        normalized = "";
        reason = "";

        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "Path is empty.";
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            reason = "Path is not fully qualified.";
            return false;
        }

        normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrWhiteSpace(root))
        {
            reason = "Path has no filesystem root.";
            return false;
        }

        if (PathsEqual(normalized, root))
        {
            reason = "Filesystem roots are not reset targets.";
            return false;
        }

        var protectedRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
        };

        foreach (var protectedRoot in protectedRoots)
        {
            if (!string.IsNullOrWhiteSpace(protectedRoot) && PathsEqual(normalized, protectedRoot))
            {
                reason = "Broad system or user roots are not reset targets.";
                return false;
            }
        }

        return true;
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(TrimSeparators(Path.GetFullPath(left)), TrimSeparators(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

    private static string TrimSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // Keeps setup data reset blocker information together while setup data reset service processes it.
    private sealed record SetupDataResetBlocker(
        string ErrorCode,
        IReadOnlyList<string> ActiveRunIds,
        IReadOnlyList<string> ActiveWizardTaskIds);

    // Keeps prepared reset target information together while setup data reset service processes it.
    private sealed record PreparedResetTarget(
        SetupDataResetCleanupTarget? CleanupTarget,
        SetupDataResetPathResult Result,
        SetupDataResetCleanupPreview Preview);
}
