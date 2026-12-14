namespace AegisSync.Application;

// Stages approved plans and submit envelopes before the admission receipt makes them runnable.
public interface IJobAdmissionQueue
{
    string ApprovedPlanPath(string runId);
    string SubmitPath(string runId, bool groupChild);
    bool HasFailedSubmission(string runId) => false;
    bool HasPendingSubmission(string runId);

    Task StageAsync(
        SyncPlan plan,
        OrchestratorPlanSubmissionRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListAcceptedRunIdsAsync(CancellationToken cancellationToken = default);

    async Task<SubmissionActivity> InspectSubmissionsAsync(CancellationToken cancellationToken) =>
        new(await ListAcceptedRunIdsAsync(cancellationToken), 0);
}
