namespace AegisSync.Application;

public interface ISetupWorkGate
{
    Task<IAsyncDisposable> EnterAsync(CancellationToken cancellationToken = default);
}
