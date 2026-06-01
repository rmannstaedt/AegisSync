namespace AegisSync.Application;

public interface ISubmitPlanReferenceReader
{
    IReadOnlySet<string> ListReferencedPlanPaths();
}

public sealed class EmptySubmitPlanReferenceReader : ISubmitPlanReferenceReader
{
    public static EmptySubmitPlanReferenceReader Instance { get; } = new();

    private EmptySubmitPlanReferenceReader()
    {
    }

    public IReadOnlySet<string> ListReferencedPlanPaths() =>
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
