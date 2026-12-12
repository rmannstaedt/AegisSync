namespace AegisSync.Application;

// Serializes cleanup with workload admission and tracks the setup revision seen by callers.
public interface ISetupWorkGate
{
    Task<IAsyncDisposable> EnterAsync(CancellationToken cancellationToken = default);

    // Admission may probe storage outside the gate, then check whether Clear Setup intervened.
    Task<Guid> ReadRevisionAsync(CancellationToken cancellationToken) => Task.FromResult(Guid.Empty);

    Task AdvanceRevisionAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
