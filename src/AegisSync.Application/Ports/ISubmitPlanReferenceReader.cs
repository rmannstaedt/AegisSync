namespace AegisSync.Application;

// Finds plans still referenced by queued work so cleanup can preserve them.
public interface ISubmitPlanReferenceReader
{
    IReadOnlySet<string> ListReferencedPlanPaths();
}

// Supplies an empty reference set for workflows without a submit queue.
public sealed class EmptySubmitPlanReferenceReader : ISubmitPlanReferenceReader
{
    public static EmptySubmitPlanReferenceReader Instance { get; } = new();

    private EmptySubmitPlanReferenceReader()
    {
    }

    public IReadOnlySet<string> ListReferencedPlanPaths() =>
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
