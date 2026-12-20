namespace AegisSync.Application;

// A submission has exactly one durable key. The same GUID on the other route is a different request.
public readonly record struct SubmissionIdentity(Guid RequestId, bool IsGroup)
{
    public string AdmissionId => (IsGroup ? "group-" : JobGroupRecord.SingleSubmissionPrefix) + RequestId.ToString("N");

    public string ChildRunId(int index) => IsGroup
        ? GroupedRunId.Create(RequestId, index)
        : PlanRevision.GroupChildRunId(AdmissionId, index);

    public void RequireReceipt(SubmitResultDto? receipt, int index = 0)
    {
        if (RequestId == Guid.Empty || receipt?.RunId != ChildRunId(index) || string.IsNullOrWhiteSpace(receipt.SubmitFile))
            throw new InvalidDataException("The Orchestrator did not return a matching submission receipt.");
    }

    public void RequireGroupReceipt(SubmitGroupResultDto? receipt, int count)
    {
        if (!IsGroup || count <= 0 || receipt?.GroupId != AdmissionId || string.IsNullOrWhiteSpace(receipt.GroupFolder) ||
            receipt.Children?.Count != count)
            throw new InvalidDataException("The Orchestrator did not return a complete group receipt.");
        for (var index = 0; index < count; index++) RequireReceipt(receipt.Children[index], index);
    }
}

// Only an explicit refusal for this exact admission releases the caller's pending request.
public sealed class SubmissionRejection(SubmissionIdentity identity, string code, string message) : Exception(message)
{
    public SubmissionIdentity Identity { get; } = identity;
    public string Code { get; } = code;

    public static bool Confirmed(Exception failure, SubmissionIdentity expected) =>
        expected.RequestId != Guid.Empty &&
        (failure as SubmissionRejection ?? failure.InnerException as SubmissionRejection)?.Identity == expected;
}
