namespace AegisSync.Application;

// Serializes Review transitions under the caller's setup lease. The receipt is authoritative
// even when the service stopped between accepting Run and updating the wizard record.
public sealed class ReviewLifetime(IWizardTaskStore store, IReviewArtifacts artifacts,
    IDesktopProcesses processes, IJobGroupStore groups, IClock clock, ISubmitPlanReferenceReader references,
    PreparationControlLedger? controls = null)
{
    // Only a wake-up hint. Every transition reloads durable records under the setup gate.
    // Avoid reading all historical plan rows every few seconds while the desktop is idle.
    private volatile ReviewDesktop[]? _watch;
    public void Changed() => _watch = null;
    public bool NeedsInspection => _watch is not { } owners || owners.Any(Exited);

    internal static bool Open(WizardTaskDto task) =>
        task.Kind == "RunPreparation" && task.Status == "Succeeded" &&
        task.RunPreparationResult?.Plans.Count > 0 && task.Review?.Closed is null;

    public bool Exited(ReviewDesktop? desktop) => desktop is not null && processes.HasExited(desktop);

    internal static WizardTaskStartBlockedException Blocked(string taskId) =>
        new("job-not-ready", "In Review", taskId,
            $"Preparation '{taskId}' is in Review. Close the owning Review before starting another job.");

    public WizardWorkspaceOptions BindWorkspace(WizardWorkspaceOptions workspace, string? id) =>
        workspace with { ReviewTaskId = id };

    public void CheckStart(ReviewDesktop? caller, bool preparing, CancellationToken ct)
    {
        if (preparing && (caller is null || Exited(caller)))
            throw new WizardTaskStartBlockedException("desktop-required", "Unavailable", "",
                "Start a new Review from the local desktop.");
        foreach (var task in store.Inspect(ct).Where(Open))
        {
            if (preparing && task.Review?.Desktop == caller && caller is not null)
                continue; // Refresh keeps earlier revisions available to this same desktop.
            throw Blocked(task.TaskId);
        }
    }

    // Only the desktop which still holds these exact generated plans may revise or admit them.
    public async Task<IReadOnlyList<WizardTaskDto>> RequireOwnerAsync(ReviewDesktop? caller, IEnumerable<string> plans,
        CancellationToken ct, bool includeEarlierRevisions = false)
    {
        var tasks = store.Inspect(ct);
        var active = tasks.FirstOrDefault(t => t.Status is not ("Succeeded" or "Cancelled" or "Failed"));
        if (active is not null) throw Blocked(active.TaskId);
        if (controls?.RegisteredTaskIds().FirstOrDefault() is { } unsettled) throw Blocked(unsettled);

        // The commit may have outlived its HTTP response or preceded the next background poll.
        // Resolve bindings under the setup gate before edits or admission can reuse these rows.
        if (tasks.Any(task => Open(task) && task.Review?.AdmissionId is not null))
        {
            await ReconcileAsync(null, false, ct);
            tasks = store.Inspect(ct);
        }
        var reviews = tasks.Where(Open).ToArray();
        foreach (var task in reviews)
            if (caller is null || task.Review?.Desktop != caller || Exited(caller))
                throw Blocked(task.TaskId);

        var selected = new List<WizardTaskDto>();
        foreach (var plan in plans)
        {
            if (artifacts.ReviewTask(plan) is not { } id) continue;
            var task = tasks.SingleOrDefault(t => t.TaskId == id);
            if (task is null || task.Kind != "Plan" && !Open(task)) throw Blocked(id);
            if (Open(task) && !selected.Contains(task)) selected.Add(task);
        }
        if (includeEarlierRevisions && selected.Count > 0)
        {
            // Run closes earlier revisions of this desktop's refreshed draft with its receipt.
            var definitions = selected.Select(task => task.JobDefinitionId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            return reviews.Where(task => selected.Contains(task) ||
                task.JobDefinitionId is { } id && definitions.Contains(id)).ToArray();
        }
        return selected;
    }

    public void BindAdmission(IReadOnlyList<WizardTaskDto> reviews, string admission)
    {
        Changed();
        foreach (var task in reviews)
            store.Save(task with { Review = task.Review! with { AdmissionId = admission } });
    }

    public async Task ReconcileAsync(ReviewDesktop? discard, bool clearLegacy, CancellationToken ct)
    {
        var tasks = store.Inspect(ct);
        var expired = new HashSet<string>(StringComparer.Ordinal);
        var owners = new HashSet<ReviewDesktop>();
        var closures = new List<WizardTaskDto>();
        foreach (var task in tasks.Where(t => t.Kind == "RunPreparation" && t.Review?.Closed is null))
        {
            ct.ThrowIfCancellationRequested();
            var lease = task.Review;
            if (lease is null && (!clearLegacy || !Open(task))) continue;
            var reason = await ClosureReasonAsync(lease, discard, ct);
            if (reason is null)
            {
                owners.Add(lease!.Desktop);
                continue;
            }

            // A failed cleanup stays eligible for retry. A committed receipt can never be cancelled.
            artifacts.LogClosure(task.TaskId, reason, clock.UtcNow);
            closures.Add(lease is null
                ? task with { Status = "Cancelled", ErrorMessage = reason }
                : task with { Review = lease with { Closed = reason } });
            if (reason != ReviewLease.Accepted) expired.Add(task.TaskId);
        }

        if (expired.Count != 0) Reclaim(expired, ct);
        foreach (var closed in closures) store.Save(closed);
        _watch = owners.ToArray();
    }

    private async Task<string?> ClosureReasonAsync(ReviewLease? lease, ReviewDesktop? discard, CancellationToken ct)
    {
        if (lease is null) return ReviewLease.LegacyDiscarded;
        if (lease.AdmissionId is { } admission &&
            await groups.FindAdmissionAsync(admission, ct) is { IsCommitted: true }) return ReviewLease.Accepted;
        if (Exited(lease.Desktop)) return ReviewLease.Exited;
        return lease.Desktop == discard ? ReviewLease.Discarded : null;
    }

    internal void Reclaim(IReadOnlySet<string> taskIds, CancellationToken ct)
    {
        if (taskIds.Count == 0) return;
        var protectedPlans = new HashSet<string>(references.ListReferencedPlanPaths(), StringComparer.OrdinalIgnoreCase);
        var tasks = store.Inspect(ct);
        // Keep the audit trail without treating already discarded revisions as live plans.
        // Submission references above and accepted runs remain protected independently.
        var discarded = tasks.Where(task => task.Kind == "RunPreparation" &&
                (task.Review?.IsDiscarded() == true ||
                 task is { Review: null, Status: "Cancelled", ErrorMessage: ReviewLease.LegacyDiscarded }))
            .Select(task => task.TaskId).Concat(taskIds).ToHashSet(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            if (discarded.Contains(task.TaskId) || task.Review?.RootTaskId is { } id && discarded.Contains(id)) continue;
            if (task.PlanResult is { } plan) protectedPlans.Add(Path.GetFullPath(plan.PlanPath));
            if (task.RunPreparationResult is not { } prepared) continue;
            foreach (var item in prepared.Plans) protectedPlans.Add(Path.GetFullPath(item.PlanPath));
            foreach (var pair in prepared.PairResults ?? [])
                if (pair.Plan is { } child) protectedPlans.Add(Path.GetFullPath(child.PlanPath));
        }
        artifacts.Reclaim(taskIds, protectedPlans, ct);
    }
}
