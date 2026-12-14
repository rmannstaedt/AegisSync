namespace AegisSync.Application;

// Local batch registrations protect active work against duplicate publication. Only durable
// terminal publication allows the process to release them, including all per-file references.
public interface IJobOperationCache
{
    void ReleaseSettledRun(string runId);
}
